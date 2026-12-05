using System.Text.RegularExpressions;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// Copies the user's settings and templates aside the first time a different application version starts, so the state
/// before an update can always be restored from %LocalAppData%\ERSoftSMSBox\backups.
/// </summary>
internal static partial class UserDataBackup
{
    /// <summary>The number of version snapshots kept; older ones are removed.</summary>
    internal const int KeptSnapshots = 10;

    private const long MaxFileBytes = 5 * 1024 * 1024;
    private const string MarkerFile = "last-version.txt";

    /// <summary>The folder the application keeps its data in.</summary>
    internal static string DefaultDirectory
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ERSoftSMSBox");

    [GeneratedRegex(@"^\d{8}-\d{6}-")]
    private static partial Regex SnapshotName();

    /// <summary>
    /// Copies the data files when <paramref name="version"/> differs from the version that last started and returns the
    /// snapshot folder, or null when nothing was copied. Never throws: a failed backup must not stop the application.
    /// </summary>
    internal static string? SnapshotOnVersionChange(string dataDirectory, string version, DateTime now)
    {
        try
        {
            if (!Directory.Exists(dataDirectory)) return null;
            string marker = Path.Combine(dataDirectory, MarkerFile);
            string? previous = File.Exists(marker) ? File.ReadAllText(marker).Trim() : null;
            if (previous == version) return null;

            string[] files = Directory.GetFiles(dataDirectory)
                .Where(file => Path.GetExtension(file) is ".json" or ".dat" && new FileInfo(file).Length <= MaxFileBytes)
                .ToArray();
            string? snapshot = null;
            if (files.Length > 0)
            {
                string backups = Path.Combine(dataDirectory, "backups");
                snapshot = Path.Combine(backups, $"{now:yyyyMMdd-HHmmss}-{(string.IsNullOrEmpty(previous) ? "onceki" : previous)}-to-{version}");
                Directory.CreateDirectory(snapshot);
                foreach (string file in files)
                {
                    File.Copy(file, Path.Combine(snapshot, Path.GetFileName(file)), true);
                }
                foreach (string old in Directory.GetDirectories(backups).Where(folder => SnapshotName().IsMatch(Path.GetFileName(folder)))
                    .OrderByDescending(folder => Path.GetFileName(folder), StringComparer.Ordinal).Skip(KeptSnapshots))
                {
                    Directory.Delete(old, true);
                }
            }
            // Written last: an interrupted copy is retried at the next start.
            File.WriteAllText(marker, version);
            return snapshot;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
