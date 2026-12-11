using System.Security.Cryptography;
using System.Text.Json;
using DevExpress.XtraBars;
using DevExpress.XtraBars.Ribbon;
using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox;

/// <summary>
/// Shows the current SMS service and checks the saved account without sending a message.
/// </summary>
public partial class Form1
{
    private readonly PanelControl integrationsPanel = new();
    private readonly CheckEdit integrationEnabled = new();
    private readonly TextEdit integrationIdentifier = new();
    private readonly SimpleButton integrationSave = new();
    private readonly SimpleButton integrationTest = new();
    private readonly SimpleButton integrationCancel = new();
    private readonly LabelControl integrationResult = new();
    private readonly HttpClient integrationHttpClient = new(new HttpClientHandler { AllowAutoRedirect = false });
    private CancellationTokenSource? integrationOperation;
    private bool integrationLoaded;
    private bool integrationDirty;
    private bool integrationPopulating;
    private bool integrationBusy;
    private bool reloadIntegrationOnReturn;

    private PanelControl CreateIntegrationsPanel()
    {
        integrationsPanel.Name = "integrationsPanel";
        integrationsPanel.Dock = DockStyle.Fill;
        integrationsPanel.BorderStyle = BorderStyles.NoBorder;
        integrationsPanel.AutoScroll = true;
        integrationsPanel.Visible = false;
        integrationsPanel.AccessibleName = GetText("IntegrationsPage");
        integrationsPanel.AccessibleDescription = GetText(apiSettingsProvider.TextKey("Description"));
        integrationsPanel.VisibleChanged += IntegrationActionClickAsync;
        Disposed += IntegrationResourcesDisposed;

        TableLayoutPanel fields = new()
        {
            Name = "integrationFields",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 5
        };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < fields.RowCount; row++)
        {
            fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        integrationEnabled.Name = "integrationEnabled";
        integrationEnabled.Text = GetText("IntegrationEnabled");
        integrationEnabled.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        integrationEnabled.AccessibleName = GetText("IntegrationEnabled");
        integrationEnabled.AccessibleDescription = GetText("IntegrationSecurityNote");
        integrationEnabled.TabIndex = 0;
        integrationEnabled.CheckedChanged += IntegrationDraftChanged;
        fields.Controls.Add(integrationEnabled, 0, 0);
        fields.SetColumnSpan(integrationEnabled, 2);

        integrationIdentifier.Name = "integrationIdentifier";
        integrationIdentifier.Properties.ReadOnly = true;
        integrationIdentifier.Text = apiSettingsProvider.ApiUrl;
        AddIntegrationField(fields, apiSettingsProvider.TextKey("Identifier"), integrationIdentifier, 1);

        LabelControl securityNote = new()
        {
            Text = GetText("IntegrationSecurityNote"),
            AutoSizeMode = LabelAutoSizeMode.Vertical,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(3, 12, 3, 12)
        };
        fields.Controls.Add(securityNote, 0, 2);
        fields.SetColumnSpan(securityNote, 2);
        if (apiSettingsProvider is NetGsmProvider)
        {
            securityNote.Text += Environment.NewLine + "API anahtarı ve gönderici başlığı Bağlantı Ayarları ekranından düzenlenir.";
            securityNote.Cursor = Cursors.Hand;
            securityNote.Click += (_, _) => ShowApiSettings();
        }

        FlowLayoutPanel buttons = new()
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            WrapContents = true,
            TabIndex = 2
        };
        ConfigureIntegrationButton(integrationSave, "integrationSave", "IntegrationSave", "Ready", 0);
        ConfigureIntegrationButton(integrationTest, "integrationTest", "IntegrationTest", "ConnectionSettings", 1);
        ConfigureIntegrationButton(integrationCancel, "integrationCancel", "IntegrationCancel", "Exit", 2);
        integrationSave.Click += IntegrationActionClickAsync;
        integrationTest.Click += IntegrationActionClickAsync;
        integrationCancel.Click += CancelIntegrationOperation;
        buttons.Controls.Add(integrationSave);
        buttons.Controls.Add(integrationTest);
        buttons.Controls.Add(integrationCancel);
        fields.Controls.Add(buttons, 0, 3);
        fields.SetColumnSpan(buttons, 2);

        integrationResult.Name = "integrationResult";
        integrationResult.AutoSizeMode = LabelAutoSizeMode.Vertical;
        integrationResult.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        integrationResult.Margin = new Padding(3, 12, 3, 16);
        integrationResult.Text = GetText("IntegrationInactive");
        integrationResult.AccessibleName = apiSettingsProvider.Name;
        fields.Controls.Add(integrationResult, 0, 4);
        fields.SetColumnSpan(integrationResult, 2);
        integrationsPanel.Controls.Add(fields);
        UpdateIntegrationControls();

        return integrationsPanel;
    }

    private void AddIntegrationField(TableLayoutPanel layout, string key, Control editor, int row)
    {
        LabelControl label = new()
        {
            Text = GetText(key),
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(3, 8, 16, 8)
        };
        editor.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        editor.Margin = new Padding(3, 8, 3, 8);
        editor.TabIndex = row;
        editor.AccessibleName = GetText(key);
        layout.Controls.Add(label, 0, row);
        layout.Controls.Add(editor, 1, row);
    }

    private void ConfigureIntegrationButton(SimpleButton button, string name, string textKey, string iconKey, int tabIndex)
    {
        button.Name = name;
        button.Text = GetText(textKey);
        button.AutoSize = true;
        button.MinimumSize = new Size(140, 36);
        button.Margin = new Padding(3, 6, 9, 6);
        button.TabIndex = tabIndex;
        button.AccessibleName = GetText(textKey);
        button.AccessibleDescription = GetText(textKey);
        button.ImageOptions.SvgImage = menuImages[iconKey];
        button.ImageOptions.SvgImageSize = new Size(20, 20);
    }

    private void IntegrationsButtonClick(object sender, ItemClickEventArgs e) => ShowIntegrations();

    private void RibbonPageChanged(object? sender, EventArgs e)
    {
        if (selectingRibbonPage) return;
        if (sender is not RibbonControl { SelectedPage: { } page }) return;
        if (page == navigatedRibbonPage) return;
        switch (page.Name)
        {
            case "HomePage": ShowHome(); break;
            case "SmsPage": ShowModule("NewSms"); break;
            case "OfficesPage": ShowModule("Offices"); break;
            case "ReportsPage": ShowModule("DeliveryReports"); break;
            case "SettingsPage": ShowModule("ConnectionSettings"); break;
            case "IntegrationsPage": ShowIntegrations(); break;
            default: ShowModule(page.Name); break;
        }
    }

    private void ShowIntegrations()
    {
        SelectRibbonPage("IntegrationsPage");
        sectionTitle.Text = apiSettingsProvider.Name;
        ActivateWorkspace(integrationsPanel);
        sectionDescription.Text = GetText(apiSettingsProvider.TextKey("Description"));
        statusText.Caption = GetText("IntegrationsPage") + " — " + apiSettingsProvider.Name;
        quickActions.Visible = false;
        integrationsPanel.Visible = true;
        if (integrationBusy && integrationOperation?.IsCancellationRequested == true)
            reloadIntegrationOnReturn = true;
    }

    private void HideIntegrations()
    {
        integrationOperation?.Cancel();
        reloadIntegrationOnReturn = false;
        integrationsPanel.Visible = false;
    }

    private SmsProviderDraft GetIntegrationDraft() => new(integrationEnabled.Checked, apiSettingsProvider.ApiUrl);

    private async void IntegrationActionClickAsync(object? sender, EventArgs e)
    {
        if (integrationBusy || IsDisposed || Disposing || sender == integrationsPanel && (!integrationsPanel.Visible || integrationLoaded))
        {
            return;
        }

        SmsProvider provider = apiSettingsProvider;
        using CancellationTokenSource cancellation = new();
        integrationOperation = cancellation;
        integrationBusy = true;
        UpdateIntegrationControls();
        integrationResult.Text = GetText("IntegrationBusy");
        try
        {
            if (sender == integrationsPanel)
            {
                SmsProviderDraft settings = await provider.LoadAsync(cancellation.Token);
                if (IsDisposed || Disposing || cancellation.IsCancellationRequested)
                {
                    return;
                }
                integrationPopulating = true;
                try
                {
                    integrationEnabled.Checked = settings.IsActive;
                    integrationLoaded = true;
                    integrationDirty = false;
                }
                finally
                {
                    integrationPopulating = false;
                }
                integrationResult.Text = GetText(settings.IsActive ? "IntegrationActive" : "IntegrationInactive");
            }
            else if (sender == integrationSave)
            {
                SmsProviderDraft settings = GetIntegrationDraft();
                await provider.SaveAsync(settings, cancellation.Token);
                if (!IsDisposed && !Disposing)
                {
                    InvalidateApiSettings();
                    _ = RefreshSmsProviderStatusAsync();
                }
                if (!IsDisposed && !Disposing && !cancellation.IsCancellationRequested)
                {
                    integrationLoaded = true;
                    integrationDirty = false;
                    integrationResult.Text = IntegrationText.Format("IntegrationSaved",
                        GetText(settings.IsActive ? "IntegrationActive" : "IntegrationInactive"));
                }
            }
            else if (sender == integrationTest)
            {
                await provider.GetAccountAsync(integrationHttpClient, GetIntegrationDraft(), cancellation.Token);
                if (!IsDisposed && !Disposing && !cancellation.IsCancellationRequested)
                {
                    integrationResult.Text = GetText(apiSettingsProvider.TextKey("ConnectionAvailable"));
                }
            }
        }
        catch (OperationCanceledException)
        {
            ShowIntegrationError("IntegrationCancelled");
        }
        catch (TimeoutException)
        {
            ShowIntegrationError("IntegrationTimeout");
        }
        catch (HttpRequestException)
        {
            ShowIntegrationError("IntegrationNetworkError");
        }
        catch (CryptographicException)
        {
            ShowIntegrationError("IntegrationDecryptError");
        }
        catch (UnauthorizedAccessException)
        {
            ShowIntegrationError("IntegrationStorageError");
        }
        catch (InvalidDataException exception)
        {
            ShowIntegrationMessage(exception.Message);
        }
        catch (IOException)
        {
            ShowIntegrationError("IntegrationStorageError");
        }
        catch (JsonException)
        {
            ShowIntegrationError("IntegrationStorageInvalid");
        }
        catch (InvalidOperationException exception)
        {
            ShowIntegrationMessage(exception.Message);
        }
        catch (ArgumentException exception)
        {
            ShowIntegrationMessage(exception.Message);
        }
        finally
        {
            if (integrationOperation == cancellation)
            {
                integrationOperation = null;
            }
            integrationBusy = false;
            if (!IsDisposed && !Disposing)
            {
                UpdateIntegrationControls();
                if (reloadIntegrationOnReturn && integrationsPanel.Visible && !integrationLoaded)
                {
                    reloadIntegrationOnReturn = false;
                    IntegrationActionClickAsync(integrationsPanel, EventArgs.Empty);
                }
            }
        }
    }

    private void IntegrationDraftChanged(object? sender, EventArgs e)
    {
        if (integrationPopulating)
        {
            return;
        }
        integrationDirty = true;
        if (!integrationEnabled.Checked)
        {
            integrationOperation?.Cancel();
        }
        integrationResult.Text = GetText(integrationEnabled.Checked ? "IntegrationActive" : "IntegrationInactive")
            + Environment.NewLine + GetText("IntegrationUnsaved");
        UpdateIntegrationControls();
    }

    private void UpdateIntegrationControls()
    {
        integrationEnabled.Enabled = !integrationBusy;
        integrationSave.Enabled = !integrationBusy;
        integrationTest.Enabled = !integrationBusy && apiSettingsProvider.CanCheckAccount(GetIntegrationDraft());
        integrationCancel.Enabled = integrationBusy;
    }

    private void CancelIntegrationOperation(object? sender, EventArgs e)
    {
        reloadIntegrationOnReturn = false;
        integrationOperation?.Cancel();
    }

    private void ShowIntegrationError(string key) => ShowIntegrationMessage(GetText(key));

    private void ShowIntegrationMessage(string message)
    {
        if (!IsDisposed && !Disposing)
        {
            integrationResult.Text = message;
        }
    }

    private void IntegrationResourcesDisposed(object? sender, EventArgs e)
    {
        integrationOperation?.Cancel();
        integrationHttpClient.Dispose();
    }
}
