using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;
using Microsoft.Win32;

namespace ERSoftSMSBox;

internal static class ContinuousRunSupport
{
    private static readonly string UserId = WindowsIdentity.GetCurrent().User!.Value;
    internal static string TaskName => "ERSoftSMSBox-" + UserId;
    internal static string CooldownFile => Path.Combine(Messaging.ReminderRunStore.DirectoryPath, "update-cooldown.txt");
    internal static void ResumeAfterUpdate()
    {
        try { File.Delete(CooldownFile); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
    internal static void PreventSleep(bool enabled) => SetThreadExecutionState(enabled ? 0x80000001u : 0x80000000u);

    internal static void PauseForUpdate()
    {
        Directory.CreateDirectory(Messaging.ReminderRunStore.DirectoryPath);
        File.WriteAllText(CooldownFile, DateTime.UtcNow.AddMinutes(10).ToString("O"));
    }

    internal static bool IsUpdatePaused()
    {
        try { return File.Exists(CooldownFile) && DateTime.TryParse(File.ReadAllText(CooldownFile), null,
            System.Globalization.DateTimeStyles.RoundtripKind, out DateTime until) && until > DateTime.UtcNow; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    internal static string CreateTaskXml(string exePath, string userId, DateTime start)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        XElement E(string name, params object[] children) => new(ns + name, children);
        XElement task = E("Task",
            E("RegistrationInfo", E("Description", "ERSoftSMSBox — oturum açılışında başlatır ve program durursa yeniden açar.")),
            E("Triggers", E("LogonTrigger", E("Enabled", "true"), E("UserId", userId)),
                E("TimeTrigger", E("Repetition", E("Interval", "PT1M"), E("StopAtDurationEnd", "false")),
                    E("StartBoundary", start.ToString("yyyy-MM-ddTHH:mm:ss")), E("Enabled", "true"))),
            E("Principals", new XElement(ns + "Principal", new XAttribute("id", "Author"), E("UserId", userId),
                E("LogonType", "InteractiveToken"), E("RunLevel", "LeastPrivilege"))),
            E("Settings", E("MultipleInstancesPolicy", "IgnoreNew"), E("DisallowStartIfOnBatteries", "false"),
                E("StopIfGoingOnBatteries", "false"), E("StartWhenAvailable", "true"), E("ExecutionTimeLimit", "PT0S")),
            new XElement(ns + "Actions", new XAttribute("Context", "Author"), E("Exec", E("Command", exePath),
                E("Arguments", "--background"), E("WorkingDirectory", Path.GetDirectoryName(exePath)!))));
        task.SetAttributeValue("version", "1.4");
        return task.ToString();
    }

    private static async Task<int> RunTaskCommandAsync(params string[] arguments)
    {
        ProcessStartInfo start = new("schtasks.exe") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(); throw new IOException("Windows başlangıç görevi zaman aşımına uğradı."); }
        await Task.WhenAll(output, errors);
        return process.ExitCode;
    }

    internal static async Task ConfigureAsync(bool enabled, string exePath)
    {
        if (!string.Equals(Path.GetFileName(exePath), "ERSoftSMSBox.exe", StringComparison.OrdinalIgnoreCase)) return;
        if (!enabled)
        {
            if (await RunTaskCommandAsync("/Query", "/TN", TaskName) == 0
                && await RunTaskCommandAsync("/Delete", "/TN", TaskName, "/F") != 0)
                throw new IOException("Windows başlangıç görevi kapatılamadı.");
            using RegistryKey? run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            run?.DeleteValue("ERSoftSMSBox", false);
            return;
        }
        string temporary = Path.Combine(Path.GetTempPath(), "ERSoftTask-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            await File.WriteAllTextAsync(temporary, CreateTaskXml(exePath, UserId, DateTime.Now.AddMinutes(1)), System.Text.Encoding.Unicode);
            if (await RunTaskCommandAsync("/Create", "/TN", TaskName, "/XML", temporary, "/F") != 0)
                throw new IOException("Windows başlangıç görevi kaydedilemedi. Uygulama Ayarları'ndan yeniden deneyin.");
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
