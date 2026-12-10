namespace ERSoftSMSBox;

public partial class Form1
{
    private NotifyIcon? trayIcon;
    internal bool StartInBackground { get; init; }
    private bool backgroundNoticeShown;
    private FormWindowState restoredWindowState = FormWindowState.Normal;

    private void ConfigureBackgroundMode()
    {
        components ??= new System.ComponentModel.Container();
        ContextMenuStrip menu = new(components);
        ToolStripMenuItem open = new(GetText("TrayOpen"))
        {
            AccessibleName = GetText("TrayOpen"),
            AccessibleDescription = GetText("TrayOpenDescription")
        };
        open.Click += RestoreFromTray;
        menu.Items.Add(open);

        trayIcon = new NotifyIcon(components)
        {
            Text = GetText("AppTitle"),
            Icon = Icon ?? SystemIcons.Application,
            ContextMenuStrip = menu
        };
        trayIcon.DoubleClick += RestoreFromTray;
        trayIcon.BalloonTipClicked += RestoreFromTray;
    }

   
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (trayIcon is not null)
        {
            trayIcon.Visible = true;
        }
        _ = CheckUpdateSilentlyAsync();
        _ = RefreshSmsProviderStatusAsync();
        if (ConnectDatabaseOnStartup)
        {
            StartupDatabaseCompletion = StartSavedContinuousAutomationAsync();
        }
        if (StartInBackground) BeginInvoke(new Action(HideToTray));
    }

    private async Task StartSavedContinuousAutomationAsync()
    {
        try
        {
            var previous=await reminderStore.LoadAsync();
            await reminderStore.EnableContinuousOnUpgradeAsync();
            if(previous.AutomaticTemplateVersion<35)
            {
                await reminderStore.UpdateAsync(current=>current with{OnlyOverdueBalances=true});
                await templateStore.EnsureAutomaticDefaultsAsync();
                await reminderStore.UpdateAsync(current=>current with{OnlyOverdueBalances=true,AutomaticTemplateVersion=35});
            }
            if(previous.ContinuousActivationVersion<33)
            {
                var service=await apiSettingsProvider.LoadSettingsAsync();
                if(!service.IsActive)await apiSettingsProvider.SaveSettingsAsync(service with{IsActive=true});
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException
            or System.Security.Cryptography.CryptographicException)
        {if(!IsDisposed)statusText.Caption="Sürekli otomatik gönderim ayarı kaydedilemedi. Uygulama Ayarları'nı kontrol edin.";}
        if(IsDisposed)return;
        await ConnectSavedDatabaseAsync();
        if(IsDisposed)return;
        StartAutomaticReminders();await ConfigureContinuousRunAsync();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (trayIcon is null || Disposing || IsDisposed)
        {
            return;
        }
        if (WindowState == FormWindowState.Minimized)
        {
            HideToTray();
        }
        else
        {
            restoredWindowState = WindowState;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        // Session shutdown and application exit must still be allowed.
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
        }
    }

    private void HideToTray()
    {
        if (trayIcon is null)
        {
            return;
        }
        trayIcon.Visible = true;
        Hide();
        if (!backgroundNoticeShown)
        {
            backgroundNoticeShown = true;
            trayIcon.ShowBalloonTip(2500, GetText("AppTitle"), GetText("TrayBackground"), ToolTipIcon.Info);
        }
    }

    private void RestoreFromTray(object? sender, EventArgs e)
    {
        ShowInTaskbar = true;
        Show();
        WindowState = restoredWindowState;
        Activate();
    }
    internal void ActivateFromLaunch()=>RestoreFromTray(null,EventArgs.Empty);

    private async Task ConfigureContinuousRunAsync()
    {
        try
        {
            Messaging.ReminderSettings settings = await reminderStore.LoadAsync();
            await ContinuousRunSupport.ConfigureAsync(settings.StartWithWindows, Application.ExecutablePath);
            if (IsDisposed) return;
            ContinuousRunSupport.PreventSleep(settings.Enabled||settings.PaymentThanksEnabled);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or System.Security.SecurityException or System.Text.Json.JsonException or ArgumentException)
        { if (!IsDisposed) statusText.Caption = "7/24 başlangıç ayarı uygulanamadı. Uygulama Ayarları'nı kontrol edin."; }
    }
}
