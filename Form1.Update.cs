using DevExpress.XtraBars;
using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using ERSoftSMSBox.Updates;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly PanelControl updatePanel = new();
    private readonly LabelControl updateCurrentVersion = new();
    private readonly LabelControl updateStatus = new();
    private readonly MemoEdit updateReleaseNotes = new();
    private readonly SimpleButton updateCheck = new();
    private readonly SimpleButton updateInstall = new();
    private readonly SimpleButton updateCancel = new();
    private readonly DevExpress.XtraEditors.ProgressBarControl updateProgress = new();
    private readonly UpdateService updateService = new();
    private BarButtonItem? updateBadge;
    private CancellationTokenSource? updateOperation;
    private VersionInfo? availableUpdate;
    private bool updateBusy;

    private PanelControl CreateUpdatePanel()
    {
        updatePanel.Name = "updatePanel";
        updatePanel.Dock = DockStyle.Fill;
        updatePanel.BorderStyle = BorderStyles.NoBorder;
        updatePanel.AutoScroll = true;
        updatePanel.Visible = false;
        updatePanel.AccessibleName = GetText("AppUpdate");
        updatePanel.VisibleChanged += UpdatePanelVisibleChanged;
        Disposed += UpdateResourcesDisposed;

        TableLayoutPanel root = new()
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 7
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < root.RowCount; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        updateCurrentVersion.Name = "updateCurrentVersion";
        updateCurrentVersion.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture,
            GetText("UpdateCurrentVersion"), AppVersion.Current);
        updateCurrentVersion.AutoSizeMode = LabelAutoSizeMode.Vertical;
        updateCurrentVersion.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        updateCurrentVersion.Margin = new Padding(3, 8, 3, 8);
        root.Controls.Add(updateCurrentVersion, 0, 0);

        FlowLayoutPanel buttons = new()
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left, WrapContents = false, Margin = new Padding(0, 4, 0, 4)
        };
        ConfigureIntegrationButton(updateCheck, "updateCheck", "UpdateCheck", "ConnectionSettings", 0);
        ConfigureIntegrationButton(updateInstall, "updateInstall", "UpdateInstall", "Ready", 1);
        ConfigureIntegrationButton(updateCancel, "updateCancel", "IntegrationCancel", "Exit", 2);
        updateCheck.Click += CheckUpdateAsync;
        updateInstall.Click += InstallUpdateAsync;
        updateCancel.Click += CancelUpdateOperation;
        buttons.Controls.AddRange([updateCheck, updateInstall, updateCancel]);
        root.Controls.Add(buttons, 0, 1);

        updateProgress.Name = "updateProgress";
        updateProgress.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        updateProgress.Height = 22;
        updateProgress.Margin = new Padding(3, 4, 3, 4);
        updateProgress.Properties.Maximum = 100;
        updateProgress.Visible = false;
        root.Controls.Add(updateProgress, 0, 2);

        updateStatus.Name = "updateStatus";
        updateStatus.Text = GetText("UpdateStatusIdle");
        updateStatus.AutoSizeMode = LabelAutoSizeMode.Vertical;
        updateStatus.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        updateStatus.Margin = new Padding(3, 8, 3, 4);
        root.Controls.Add(updateStatus, 0, 3);

        LabelControl notesTitle = new()
        {
            Text = GetText("UpdateReleaseNotes"), Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(3, 12, 3, 4), AutoSizeMode = LabelAutoSizeMode.Vertical
        };
        notesTitle.Appearance.FontStyleDelta = FontStyle.Bold;
        root.Controls.Add(notesTitle, 0, 4);

        updateReleaseNotes.Name = "updateReleaseNotes";
        updateReleaseNotes.Properties.ReadOnly = true;
        updateReleaseNotes.Height = 150;
        updateReleaseNotes.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        updateReleaseNotes.Text = GetText("UpdateNoNotes");
        root.Controls.Add(updateReleaseNotes, 0, 5);

        updatePanel.Controls.Add(root);
        UpdateUpdateControls();
        return updatePanel;
    }

    private void ShowUpdate()
    {
        SelectRibbonPage("SettingsPage");
        ActivateWorkspace(updatePanel);
        sectionTitle.Text = GetText("AppUpdate");
        sectionDescription.Text = GetText("AppUpdateHint");
        statusText.Caption = GetText("AppUpdate");
        quickActions.Visible = false;
        updatePanel.Visible = true;
        updatePanel.BringToFront();
    }

    private void HideUpdate()
    {
        updatePanel.Visible = false;
    }

    private void UpdatePanelVisibleChanged(object? sender, EventArgs e)
    {
        if (!updatePanel.Visible) return;
        if (availableUpdate is null) updateReleaseNotes.Text = GetText("UpdateNoNotes");
        UpdateUpdateControls();
    }

    private async void CheckUpdateAsync(object? sender, EventArgs e) => await CheckAndDownloadUpdateAsync();

    private async void InstallUpdateAsync(object? sender, EventArgs e)
    {
        if (!updateRestartPending || updateBusy) return;
        updateReadyAt=UpdateClock();
        await AutomaticUpdateTickAsync();
    }

    private async Task ApplyUpdateAsync(string zipPath,string version,string hash)
    {
        string installDir=AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\','/');
        string id=Guid.NewGuid().ToString("N");
        string scriptPath=Path.Combine(Path.GetTempPath(),"ERSoftApplyUpdate_"+id+".ps1");
        string exePath=Path.Combine(installDir,"ERSoftSMSBox.exe");
        string extractDir=Path.Combine(Path.GetTempPath(),"ERSoftExtract_"+id);
        string readyFile=Path.Combine(Path.GetTempPath(),"ERSoftApplyUpdate_"+id+".ready");
        string abortFile=Path.Combine(Path.GetTempPath(),"ERSoftApplyUpdate_"+id+".abort");
        string script=CreateUpdateScript(zipPath,installDir,exePath,extractDir,Environment.ProcessId,version,hash,
            StartInBackground || !Visible || WindowState==FormWindowState.Minimized,ContinuousRunSupport.CooldownFile,readyFile,abortFile);
        File.WriteAllText(scriptPath,script,System.Text.Encoding.UTF8);
        bool elevation=!CanWriteUpdateTo(installDir);
        ContinuousRunSupport.PauseForUpdate();
        try
        {
            using System.Diagnostics.Process? helper=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName="powershell.exe",
                Arguments=$"-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                UseShellExecute=true,Verb=elevation ? "runas" : "",WindowStyle=System.Diagnostics.ProcessWindowStyle.Hidden
            });
            if (helper is null) throw new InvalidOperationException("Güncelleme yardımcısı başlatılamadı.");
            using CancellationTokenSource readyTimeout=CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
            readyTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            while(!File.Exists(readyFile))
            {
                if(helper.HasExited) throw new InvalidOperationException("Güncelleme yardımcısı hazırlanamadı.");
                await Task.Delay(100,readyTimeout.Token);
            }
            readyTimeout.Token.ThrowIfCancellationRequested();
        }
        catch
        {
            try { File.WriteAllText(abortFile,"abort"); } catch(IOException) { } catch(UnauthorizedAccessException) { }
            ContinuousRunSupport.ResumeAfterUpdate(); throw;
        }
        Application.Exit();
    }

    private static bool CanWriteUpdateTo(string directory)
    {
        string probe=Path.Combine(directory,".ersoft-update-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using FileStream stream=new(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
            return true;
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    internal static string CreateUpdateScript(string zipPath,string installDir,string exePath,string extractDir,int pid,
        string version="",string hash="",bool background=false,string cooldown="",string readyFile="",string abortFile="")
        => UpdateInstallerScript.Create(zipPath,installDir,exePath,extractDir,pid,version,hash,background,cooldown,readyFile:readyFile,abortFile:abortFile);

    private BarButtonItem CreateUpdateBadge()
    {
        updateBadge = new BarButtonItem
        {
            Name = "updateBadge",
            Caption = "",
            Alignment = BarItemLinkAlignment.Right,
            Visibility = BarItemVisibility.Never
        };
        updateBadge.ImageOptions.SvgImage = menuImages["Ready"];
        updateBadge.ImageOptions.SvgImageSize = new Size(16, 16);
        updateBadge.ItemClick += (_, _) => ShowUpdate();
        return updateBadge;
    }

    private Task CheckUpdateSilentlyAsync()
    {
        if (ConnectDatabaseOnStartup) StartAutomaticUpdates();
        return Task.CompletedTask;
    }

    internal static bool IsNewerVersion(string remote) =>
        Version.TryParse(remote, out Version? r) && Version.TryParse(AppVersion.Current, out Version? c) && r > c;

    private void ShowUpdateBadge(string version)
    {
        if (IsDisposed || updateBadge is null) return;
        updateBadge.Caption = string.Format(System.Globalization.CultureInfo.CurrentCulture,
            GetText("UpdateBadge"), version);
        updateBadge.Visibility = BarItemVisibility.Always;
    }

    private void CancelUpdateOperation(object? sender, EventArgs e) => PostponeAutomaticUpdate();

    private void UpdateResourcesDisposed(object? sender, EventArgs e) => StopAutomaticUpdates();

    private void UpdateUpdateControls()
    {
        updateCheck.Enabled = !updateBusy && !updateRestartPending && !updateHandoffStarted;
        updateInstall.Enabled = !updateBusy && updateRestartPending && !updateHandoffStarted;
        updateCancel.Enabled = (updateBusy || updateRestartPending) && !updateHandoffStarted;
    }

    private void SetUpdateMessage(string text)
    {
        if (!IsDisposed) updateStatus.Text = text;
    }
}
