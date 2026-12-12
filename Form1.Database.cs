using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using DevExpress.XtraBars;
using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using Microsoft.Data.SqlClient;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly PanelControl databasePanel = new();
    private readonly TextEdit databaseServer = new();
    private readonly TextEdit databaseName = new();
    private readonly TextEdit databaseUser = new();
    private readonly TextEdit databasePassword = new();
    private readonly TextEdit databaseOfficeCode = new();
    private readonly CheckEdit databaseWindows = new();
    private readonly CheckEdit databaseTrustCertificate = new();
    private readonly SimpleButton databaseConnect = new();
    private readonly SimpleButton databaseSave = new();
    private readonly SimpleButton databaseAutoSetup = new();
    private readonly SimpleButton databaseCancel = new();
    private readonly LabelControl databaseResult = new();
    private readonly MemoEdit databaseScreenInfo = new();
    private DatabaseSettingsStore databaseStore = new();
    internal void UseDatabaseStore(DatabaseSettingsStore store)=>databaseStore=store;
    private readonly ErSoftRepository repository;
    private System.Windows.Forms.Timer? databaseCacheTimer;
    private readonly CancellationTokenSource databaseCacheLifetime=new();
    private bool databaseCacheBusy;
    private bool financeCacheBusy;
    private string previousSourceDatabase="";
    private TableLayoutPanel? databaseFields;
    private DatabaseSettings? connectedDatabase;
    private ErSoftSourceSettings? screenSettings;
    private IReadOnlyList<OfficeSummary> officeSummaries = [];
    private CancellationTokenSource? databaseOperation;
    // Navigation cancels databaseOperation; the startup connection must survive menu clicks.
    private CancellationTokenSource? startupDatabaseOperation;
    private bool databaseLoaded;
    private bool databasePopulating;
    private bool databaseBusy;

    private PanelControl CreateDatabasePanel()
    {
        databasePanel.Name = "databasePanel";
        databasePanel.Dock = DockStyle.Fill;
        databasePanel.BorderStyle = BorderStyles.NoBorder;
        databasePanel.AutoScroll = true;
        databasePanel.Visible = false;
        databasePanel.AccessibleName = GetText("DatabaseSettings");
        databasePanel.AccessibleDescription = GetText("DatabaseDescription");
        databasePanel.VisibleChanged += DatabaseActionAsync;
        Disposed += DatabaseResourcesDisposed;

        TableLayoutPanel root = new()
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 5
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < root.RowCount; row++)
        {
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        databaseName.Text = "ERSoftSMS";
        databaseWindows.Checked = true;
        databasePassword.Properties.UseSystemPasswordChar = true;
        databaseOfficeCode.Properties.MaxLength = 50;
        databaseWindows.Text = GetText("DatabaseWindows");
        databaseTrustCertificate.Text = GetText("DatabaseTrustCertificate");
        databaseTrustCertificate.ToolTip = GetText("DatabaseTrustCertificateHelp");
        databaseFields = CreateDatabaseFields(
            ("DatabaseServer", databaseServer), ("DatabaseName", databaseName),
            ("DatabaseUser", databaseUser), ("DatabasePassword", databasePassword),
            ("DatabaseOfficeCode", databaseOfficeCode), ("DatabaseAuthentication", databaseWindows),
            ("DatabaseSecurity", databaseTrustCertificate));
        root.Controls.Add(databaseFields, 0, 0);

        FlowLayoutPanel buttons = new()
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, WrapContents = true, TabIndex = 1
        };
        ConfigureIntegrationButton(databaseConnect, "databaseConnect", "DatabaseConnect", "ConnectionSettings", 1);
        ConfigureIntegrationButton(databaseSave, "databaseSave", "DatabaseSave", "Ready", 2);
        ConfigureIntegrationButton(databaseCancel, "databaseCancel", "IntegrationCancel", "Exit", 3);
        ConfigureIntegrationButton(databaseAutoSetup,"databaseAutoSetup","DatabaseAutoSetup","ConnectionSettings",0);
        databaseAutoSetup.Click += DatabaseActionAsync;
        databaseConnect.Click += DatabaseActionAsync;
        databaseSave.Click += DatabaseActionAsync;
        databaseCancel.Click += CancelDatabaseOperation;
        buttons.Controls.AddRange([databaseAutoSetup,databaseConnect,databaseSave,databaseCancel]);
        root.Controls.Add(buttons, 0, 1);

        databaseResult.Name = "databaseResult";
        databaseResult.Text = GetText("DatabaseSafetyNote");
        databaseResult.AutoSizeMode = LabelAutoSizeMode.Vertical;
        databaseResult.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        databaseResult.Margin = new Padding(3, 8, 3, 8);
        root.Controls.Add(databaseResult, 0, 2);

        LabelControl screenTitle = new()
        {
            Text = GetText("DatabaseScreenSettings"), Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(3, 12, 3, 4)
        };
        screenTitle.Appearance.FontStyleDelta = FontStyle.Bold;
        root.Controls.Add(screenTitle, 0, 3);
        databaseScreenInfo.Name = "databaseScreenInfo";
        databaseScreenInfo.Properties.ReadOnly = true;
        databaseScreenInfo.Height = 170;
        databaseScreenInfo.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        databaseScreenInfo.Text = GetText("DatabaseScreenSettingsHelp");
        databaseScreenInfo.AccessibleName = GetText("DatabaseScreenSettings");
        root.Controls.Add(databaseScreenInfo, 0, 4);

        databasePanel.Controls.Add(root);

        foreach (BaseEdit editor in new BaseEdit[] { databaseServer, databaseName, databaseUser, databasePassword, databaseOfficeCode, databaseWindows, databaseTrustCertificate })
        {
            editor.EditValueChanged += DatabaseProfileChanged;
        }
        UpdateDatabaseControls();

        return databasePanel;
    }

    private TableLayoutPanel CreateDatabaseFields(params (string Key, Control Editor)[] fields)
    {
        TableLayoutPanel layout = new()
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, ColumnCount = 4,
            RowCount = (fields.Length + 1) / 2, Margin = new Padding(3, 6, 3, 6)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        for (int index = 0; index < fields.Length; index++)
        {
            (string key, Control editor) = fields[index];
            if (index % 2 == 0)
            {
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }
            LabelControl label = new() { Text = GetText(key), Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(3, 6, 9, 6) };
            editor.Name = key;
            editor.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            editor.Margin = new Padding(3, 6, 9, 6);
            editor.TabIndex = index;
            editor.AccessibleName = GetText(key);
            editor.AccessibleDescription = GetText(key);
            int column = index % 2 * 2;
            layout.Controls.Add(label, column, index / 2);
            layout.Controls.Add(editor, column + 1, index / 2);
        }
        if (fields.Length == 1)
        {
            layout.SetColumnSpan(fields[0].Editor, 3);
        }

        return layout;
    }

    private void DatabaseButtonClick(object sender, ItemClickEventArgs e) => ShowDatabase();

    private void ShowDatabase()
    {
        SelectRibbonPage("OfficesPage");
        ActivateWorkspace(databasePanel);
        sectionTitle.Text = GetText("DatabaseSettings");
        sectionDescription.Text = GetText("DatabaseDescription");
        statusText.Caption = connectedDatabase is null ? GetText("DatabaseDisconnected") : GetText("DatabaseConnectedStatus");
        quickActions.Visible = false;
        databasePanel.Visible = true;
        databasePanel.BringToFront();
    }

    private void HideDatabase()
    {
        databaseOperation?.Cancel();
        databasePanel.Visible = false;
    }

    private DatabaseSettings ReadDatabaseSettings() => new(databaseServer.Text.Trim(), databaseName.Text.Trim(),
        databaseUser.Text.Trim(), databasePassword.Text, databaseWindows.Checked, databaseTrustCertificate.Checked,
        databaseOfficeCode.Text.Trim(),previousSourceDatabase);

    private void PopulateDatabaseSettings(DatabaseSettings settings)
    {
        databasePopulating = true;
        try
        {
            previousSourceDatabase=settings.PreviousDatabase;
            databaseServer.Text = settings.Server;
            databaseName.Text = settings.Database;
            databaseUser.Text = settings.UserName;
            databasePassword.Text = settings.Password;
            databaseOfficeCode.Text = settings.OfficeCode;
            databaseWindows.Checked = settings.WindowsAuthentication;
            databaseTrustCertificate.Checked = settings.TrustServerCertificate;
        }
        finally
        {
            databasePopulating = false;
        }
    }

    private async void DatabaseActionAsync(object? sender, EventArgs e)
    {
        if (databaseBusy || IsDisposed || sender == databasePanel && (!databasePanel.Visible || databaseLoaded))
        {
            return;
        }
        if(sender!=databasePanel && (smsSending || apiTestInProgress || reminderBusy || databaseCacheBusy))
        { SetDatabaseMessage("Devam eden gönderim veya veritabanı işlemi tamamlanınca tekrar deneyin.");return; }
        using CancellationTokenSource cancellation = new(TimeSpan.FromMinutes(sender==databaseAutoSetup ? 15 : 5));
        databaseOperation = cancellation;
        databaseBusy = true;
        UpdateDatabaseControls();
        try
        {
            if (sender == databasePanel)
            {
                DatabaseSettings settings = await databaseStore.LoadAsync(cancellation.Token);
                if (IsDisposed) return;
                PopulateDatabaseSettings(settings);
                databaseLoaded = true;
                databaseResult.Text = GetText("DatabaseSafetyNote");
            }
            else if(sender==databaseAutoSetup)
            {
                DatabaseSettings settings=ReadDatabaseSettings() with { WindowsAuthentication=true,UserName="",Password="" };
                if(string.IsNullOrWhiteSpace(settings.Server))
                {
                    SetDatabaseMessage("Bu bilgisayarda EVDUNYASI bulunan SQL sunucusu aranıyor…");
                    settings=settings with {Server=await ErSoftDatabaseSetup.DiscoverLocalServerAsync(settings,cancellation.Token)};
                }
                settings=settings with {Database=ErSoftDatabaseSetup.IsTarget(settings.Database) ? settings.Database : "ERSoftSMS"};
                PopulateDatabaseSettings(settings);
                SetDatabaseMessage("ERSoftSMS kuruluyor; EVDUNYASI müşteri ve iletişim kayıtları aktarılıyor…");
                await ErSoftDatabaseSetup.SetupAsync(settings,"EVDUNYASI",cancellation.Token);
                string connected=await ConnectDatabaseAsync(settings,cancellation.Token);
                await databaseStore.SaveAsync(settings,cancellation.Token);
                databaseChangesPending=false;
                SetDatabaseMessage(connected+Environment.NewLine+"Windows hesabı ile bağlantı kaydedildi. Program açıkken veriler dakikada bir yenilenir.");
            }
            else if (sender == databaseSave)
            {
                DatabaseSettings settings=ReadDatabaseSettings();
                string connected=await ConnectDatabaseAsync(settings,cancellation.Token);
                await databaseStore.SaveAsync(settings, cancellation.Token);
                databaseChangesPending=false;
                SetDatabaseMessage(connected+Environment.NewLine+GetText("DatabaseSaved"));
            }
            else if (sender == databaseConnect)
            {
                SetDatabaseMessage(GetText("IntegrationBusy"));
                DatabaseSettings settings = ReadDatabaseSettings();
                string connected = await ConnectDatabaseAsync(settings, cancellation.Token);
                if (IsDisposed) return;
                // A working connection is kept permanently so the next start connects by itself.
                await databaseStore.SaveAsync(settings, cancellation.Token);
                databaseChangesPending=false;
                SetDatabaseMessage(connected + Environment.NewLine + GetText("DatabaseConnectionKept"));
            }
        }
        catch (OperationCanceledException) { SetDatabaseMessage(GetText("DatabaseCancelled")); }
        catch (SqlException exception) { SetDatabaseMessage(IntegrationText.Format("DatabaseSqlError", exception.Number, FirstLine(exception.Message))); }
        catch (CryptographicException) { SetDatabaseMessage(GetText("IntegrationDecryptError")); }
        catch (UnauthorizedAccessException) { SetDatabaseMessage(GetText("DatabaseStorageError")); }
        catch (IOException) { SetDatabaseMessage(GetText("DatabaseStorageError")); }
        catch (JsonException) { SetDatabaseMessage(GetText("DatabaseStorageError")); }
        catch (InvalidDataException exception) { SetDatabaseMessage(exception.Message); }
        catch (InvalidCastException) { SetDatabaseMessage(GetText("DatabaseSchemaError")); }
        catch (FormatException) { SetDatabaseMessage(GetText("DatabaseSchemaError")); }
        catch (OverflowException) { SetDatabaseMessage(GetText("DatabaseSchemaError")); }
        catch (ArgumentException exception) { SetDatabaseMessage(exception.Message); }
        catch (InvalidOperationException) { SetDatabaseMessage(GetText("DatabaseSchemaError")); }
        finally
        {
            databaseOperation = null;
            databaseBusy = false;
            if (!IsDisposed) UpdateDatabaseControls();
        }
    }

    /// <summary>
    /// Validates the native ERSoftSMS schema, refreshes the cache and makes the settings the active connection.
    /// Returns the connection summary text.
    /// </summary>
    private async Task<string> ConnectDatabaseAsync(DatabaseSettings settings, CancellationToken cancellationToken)
    {
        await ErSoftDatabaseSetup.UpgradeAsync(settings,cancellationToken);
        ErSoftSourceSettings screen = await repository.ReadScreenSettingsAsync(settings, cancellationToken);
        DateTime serverTime = await repository.ReadServerTimeAsync(settings, cancellationToken);
        await repository.RefreshFinanceAsync(settings,cancellationToken,force:true);
        IReadOnlyList<OfficeSummary> offices = await repository.ReadOfficesAsync(settings, cancellationToken);
        await MigrateLegacyPlansAsync(settings,cancellationToken);
        if (IsDisposed) return "";
        connectedDatabase = settings;
        screenSettings = screen;
        officeSummaries = offices;
        InvalidateDashboard();
        databaseScreenInfo.Text = DescribeScreenSettings(screen);
        statusText.Caption = GetText("DatabaseConnectedStatus");
        OnDatabaseConnected();
        if (dashboardPanel.Visible) ShowDashboard();
        StartDatabaseCacheRefresh();

        return IntegrationText.Format("DatabaseConnected", offices.Count, offices.Sum(office => office.CustomerCount),
            serverTime.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Set by <see cref="Program"/> so the running application reconnects to the saved EVDUNYASI database
    /// on start. Tests create the form without it, so they never open SQL connections by themselves.
    /// </summary>
    internal bool ConnectDatabaseOnStartup { get; set; }

    internal Task StartupDatabaseCompletion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Connects with the saved ERSoftSMS database settings. A new installation is configured from the database page.
    /// Failures only update the status line: the user can still open Veritabanı Ayarları and connect by hand.
    /// </summary>
    private async Task ConnectSavedDatabaseAsync()
    {
        if (databaseBusy || IsDisposed || connectedDatabase is not null) return;
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(60));
        startupDatabaseOperation = cancellation;
        databaseBusy = true;
        UpdateDatabaseControls();
        statusText.Caption = GetText("DatabaseAutoConnecting");
        try
        {
            DatabaseSettings settings = await databaseStore.LoadAsync(cancellation.Token);
            if (string.IsNullOrWhiteSpace(settings.Server))
            {
                statusText.Caption = GetText("DatabaseDisconnected");
                return;
            }
            if (IsDisposed) return;
            if (!databaseLoaded)
            {
                PopulateDatabaseSettings(settings);
                databaseLoaded = true;
            }
            string connected = await ConnectDatabaseAsync(settings, cancellation.Token);
            if (IsDisposed) return;
            await databaseStore.SaveAsync(settings, cancellation.Token);
            SetDatabaseMessage(connected);
            statusText.Caption = GetText("DatabaseAutoConnected");
        }
        catch (Exception exception) when (exception is OperationCanceledException or SqlException or CryptographicException
            or UnauthorizedAccessException or IOException or JsonException or InvalidDataException or InvalidCastException
            or FormatException or OverflowException or ArgumentException or InvalidOperationException)
        {
            if (!IsDisposed)
            {
                statusText.Caption = GetText("DatabaseAutoConnectFailed");
                SetDatabaseMessage(exception is SqlException sql
                    ? IntegrationText.Format("DatabaseSqlError", sql.Number, FirstLine(sql.Message))
                    : GetText("DatabaseAutoConnectFailed"));
            }
        }
        finally
        {
            if (startupDatabaseOperation == cancellation) startupDatabaseOperation = null;
            databaseBusy = false;
            if (!IsDisposed) UpdateDatabaseControls();
        }
    }

    private string DescribeScreenSettings(ErSoftSourceSettings screen)
    {
        return $"Uygulama veritabanı: {screen.NebimDatabase}"+Environment.NewLine
            +"Ödeme ve taksitler: EVDUNYASI canlı görünümleri"+Environment.NewLine
            +"Müşteri / telefon / ofis: program açıkken dakikada bir yenilenir"+Environment.NewLine
            +"Şablonlar ve otomatik gönderim planları: uygulamada kayıtlı ayarlar"+Environment.NewLine
            +(connectedDatabase?.WindowsAuthentication==true ? "Windows kullanıcısı: "+System.Security.Principal.WindowsIdentity.GetCurrent().Name
                +Environment.NewLine+"SQL kullanıcı adı ve parolası kullanılmıyor." : "SQL kullanıcısı: "+connectedDatabase?.UserName);
    }

    private void StartDatabaseCacheRefresh()
    {
        if(databaseCacheTimer is not null || !ConnectDatabaseOnStartup) return;
        databaseCacheTimer=new System.Windows.Forms.Timer(components!){Interval=60_000};
        databaseCacheTimer.Tick+=async (_,_)=>await RefreshDatabaseCacheAsync();
        databaseCacheTimer.Start();
        _=RefreshDatabaseCacheAsync();
    }

    private async Task RefreshDatabaseCacheAsync()
    {
            if(databaseCacheBusy || apiTestInProgress || updateRestartPending || connectedDatabase is not {} settings) return;
            databaseCacheBusy=true;
            using CancellationTokenSource cancellation=CancellationTokenSource.CreateLinkedTokenSource(databaseCacheLifetime.Token);
            cancellation.CancelAfter(TimeSpan.FromMinutes(5));
            try
            {
                await repository.SynchronizeAsync(settings,cancellation.Token);
                await repository.RefreshCollectionStateAsync(settings,cancellation.Token);
                if(!financeCacheBusy)_=RefreshFinanceCacheAsync(settings);
                if(!IsDisposed && connectedDatabase==settings)
                {
                    officeSummaries=await repository.ReadOfficesAsync(settings,cancellation.Token);
                    officePager.Bind(officeSummaries);
                    InvalidateDashboard();
                    if(dashboardPanel.Visible)ShowDashboard();
                }
            }
            catch(Exception e) when(e is SqlException or IOException or OperationCanceledException or InvalidOperationException)
            { if(!IsDisposed && connectedDatabase==settings)SetDatabaseMessage("Veriler yenilenemedi. Bağlantıyı kontrol edin; güncel olmayan alıcılar otomatik gönderime alınmaz."); }
            finally { databaseCacheBusy=false; }
    }

    private async Task RefreshFinanceCacheAsync(DatabaseSettings settings)
    {
        if(financeCacheBusy)return;financeCacheBusy=true;
        using CancellationTokenSource cancellation=CancellationTokenSource.CreateLinkedTokenSource(databaseCacheLifetime.Token);
        cancellation.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            await repository.RefreshFinanceAsync(settings,cancellation.Token);
            if(!IsDisposed&&connectedDatabase==settings)
            {
                officeSummaries=await repository.ReadOfficesAsync(settings,cancellation.Token);
                officePager.Bind(officeSummaries);InvalidateDashboard();
                if(dashboardPanel.Visible)ShowDashboard();
                if(!officeBusy&&!smsSending)
                {
                    if(officePages["Customers"].Visible)await LoadCustomersAsync();
                    else if(officePages["BulkSms"].Visible)await LoadBulkPageAsync();
                }
            }
        }
        catch(Exception e) when(e is SqlException or OperationCanceledException or IOException or InvalidOperationException)
        {if(!IsDisposed&&connectedDatabase==settings)SetDatabaseMessage("Finansal özet yenilenemedi. Müşteri listeleri kullanılabilir; gönderimden önce gerçek ödeme/taksit tekrar doğrulanır.");}
        finally{financeCacheBusy=false;}
    }

    private static string FirstLine(string message)
    {
        int newLine = message.IndexOfAny(['\r', '\n']);

        return newLine < 0 ? message : message[..newLine];
    }

    private void DatabaseProfileChanged(object? sender, EventArgs e)
    {
        if (databasePopulating) return;
        if (databaseLoaded) databaseChangesPending=true;
        connectedDatabase = null;
        screenSettings = null;
        officeSummaries = [];
        databaseScreenInfo.Text = GetText("DatabaseScreenSettingsHelp");
        statusText.Caption = GetText("DatabaseDisconnected");
        InvalidateDashboard();
        OnDatabaseConnected();
        SetDatabaseMessage(GetText("DatabaseFiltersChanged"));
        UpdateDatabaseControls();
    }

    private void UpdateDatabaseControls()
    {
        if (databaseFields is not null) databaseFields.Enabled = !databaseBusy;
        databaseUser.Enabled = databasePassword.Enabled = !databaseBusy && !databaseWindows.Checked;
        databaseAutoSetup.Enabled=!databaseBusy && !updateRestartPending;
        databaseConnect.Enabled=databaseSave.Enabled=!databaseBusy;
        databaseCancel.Enabled = databaseBusy;
    }

    private void SetDatabaseMessage(string text)
    {
        if (!IsDisposed) databaseResult.Text = text;
    }

    private void CancelDatabaseOperation(object? sender, EventArgs e)
    {
        databaseOperation?.Cancel();
        startupDatabaseOperation?.Cancel();
    }

    private void DatabaseResourcesDisposed(object? sender, EventArgs e)
    {
        databaseCacheLifetime.Cancel();
        databaseOperation?.Cancel();
        startupDatabaseOperation?.Cancel();
    }
}
