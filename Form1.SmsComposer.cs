using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly SmsComposer singleSms = new("NewSms", false);
    private readonly SmsComposer bulkSms = new("BulkSms", true);

    private sealed class SmsComposer(string key, bool multiple)
    {
        internal string Key { get; } = key;
        internal bool Multiple { get; } = multiple;
        internal ComboBoxEdit Office { get; } = new();
        internal ComboBoxEdit Category { get; } = new();
        internal ComboBoxEdit Template { get; } = new();
        internal ComboBoxEdit PresetTemplate { get; } = new();
        internal TextEdit Search { get; } = new();
        internal TextEdit ManualPhone { get; } = new();
        internal TextEdit ManualName { get; } = new();
        internal GridControl Grid { get; } = new();
        internal GridView View { get; } = new();
        internal MemoEdit Message { get; } = new();
        internal MemoEdit Preview { get; } = new();
        internal LabelControl ServiceStatus { get; } = new();
        internal LabelControl Recipient { get; } = new();
        internal LabelControl Counter { get; } = new();
        internal SimpleButton List { get; } = new();
        internal SimpleButton Prepare { get; } = new();
        internal SimpleButton Send { get; } = new();
        internal SimpleButton Stop { get; } = new();
        internal SimpleButton ApplyTemplate { get; } = new();
        internal SimpleButton SelectAll { get; } = new();
        internal SimpleButton DeselectAll { get; } = new();
        internal System.Windows.Forms.Timer SearchTimer { get; } = new() { Interval = 400 };
    }

    private Control CreateSmsComposer(SmsComposer composer)
    {
        string prefix = composer.Key;

        // Filter bar
        composer.Office.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        composer.Category.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        composer.Category.Properties.Items.AddRange(MessageCategory.All.ToArray());
        composer.Category.SelectedIndex = 0;
        composer.Search.Properties.MaxLength = 100;
        ConfigureToolbarButton(composer.List, prefix + "List", "DatabaseRead", "Contacts");
        composer.List.Click += async (_, _) => await LoadComposerCustomersAsync(composer);

        Control office = Labeled("DatabaseOffice", composer.Office, 220);
        Control search = Labeled("DatabaseSearch", composer.Search, 180);
        Control category = Labeled("CustomerCategory", composer.Category, 200);
        composer.Office.Name = prefix + "Office";
        composer.Search.Name = prefix + "Search";
        composer.Category.Name = prefix + "Category";
        category.Visible = composer.Multiple;

        FlowLayoutPanel filters;
        if (composer.Multiple)
        {
            ConfigureToolbarButton(composer.SelectAll, prefix + "SelectAll", "BulkSelectAll", "Contacts");
            ConfigureToolbarButton(composer.DeselectAll, prefix + "DeselectAll", "BulkDeselectAll", "Ready");
            composer.SelectAll.Click += (_, _) => { composer.View.SelectAll(); InvalidateComposerPreview(composer); };
            composer.DeselectAll.Click += (_, _) => { composer.View.ClearSelection(); InvalidateComposerPreview(composer); };
            filters = CreateToolbar(office, category, search, composer.List, composer.SelectAll, composer.DeselectAll);
        }
        else
        {
            filters = CreateToolbar(office, search, composer.List);
        }

        // Grid
        ConfigureGrid(composer.Grid, composer.View, prefix + "Grid", checkBoxSelect: composer.Multiple, allowGroup: false);
        composer.Grid.AccessibleName = GetText("Customers");
        composer.Grid.AccessibleDescription = GetText(prefix + "Description");
        AddColumn(composer.View, nameof(SmsRecipient.FullName), "DatabaseFullName").Width = 180;
        AddColumn(composer.View, nameof(SmsRecipient.CustomerCode), "DatabaseCustomerCode");
        AddColumn(composer.View, nameof(SmsRecipient.Phone), "DatabasePhone");
        AddColumn(composer.View, nameof(SmsRecipient.OfficeDescription), "DatabaseOffice");
        AddColumn(composer.View, nameof(SmsRecipient.Debt), "DatabaseDebt", "n2");
        AddColumn(composer.View, nameof(SmsRecipient.DaysOverdue), "CustomerDaysOverdue", "n0");
        AddColumn(composer.View, nameof(SmsRecipient.Stage), "CustomerStage");
        AddCustomerDateColumns(composer.View);
        composer.View.FocusedRowChanged += (_, _) => InvalidateComposerPreview(composer);
        composer.View.SelectionChanged += (_, _) => InvalidateComposerPreview(composer);

        // Service line: which SMS provider and which Nebim/BBSoft database this screen uses.
        composer.ServiceStatus.Name = prefix + "ServiceStatus";
        composer.ServiceStatus.AutoSizeMode = LabelAutoSizeMode.Vertical;
        composer.ServiceStatus.Appearance.FontStyleDelta = FontStyle.Bold;
        composer.ServiceStatus.Text = GetText("SmsServiceLoading");

        // Manual number: send to anyone without a database connection (single SMS only).
        composer.ManualPhone.Name = prefix + "ManualPhone";
        composer.ManualPhone.Properties.MaxLength = 20;
        composer.ManualPhone.Properties.NullValuePrompt = GetText("SmsManualPhonePrompt");
        composer.ManualPhone.Width = 170;
        composer.ManualPhone.AccessibleName = GetText("SmsManualPhone");
        composer.ManualPhone.EditValueChanged += (_, _) => InvalidateComposerPreview(composer);
        composer.ManualName.Name = prefix + "ManualName";
        composer.ManualName.Properties.MaxLength = 100;
        composer.ManualName.Properties.NullValuePrompt = GetText("SmsManualNamePrompt");
        composer.ManualName.Width = 200;
        composer.ManualName.AccessibleName = GetText("SmsManualName");
        composer.ManualName.EditValueChanged += (_, _) => InvalidateComposerPreview(composer);
        LabelControl manualLabel = new() { Text = GetText("SmsManualPhone"), Margin = new Padding(3, 9, 6, 3) };
        LabelControl manualNameLabel = new() { Text = GetText("SmsManualName"), Margin = new Padding(12, 9, 6, 3) };
        FlowLayoutPanel manualRow = CreateToolbar(manualLabel, composer.ManualPhone, manualNameLabel, composer.ManualName);
        manualRow.Visible = !composer.Multiple;

        // Template row: category templates + apply + preset picker
        composer.Template.Name = prefix + "Template";
        composer.Template.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        composer.Template.Properties.Items.AddRange(MessageCategory.WithTemplates.ToArray());
        composer.Template.SelectedIndex = 0;
        composer.Template.AccessibleName = GetText("Templates");
        composer.Template.AccessibleDescription = GetText("SmsComposerTemplate");
        composer.Template.Width = 200;
        ConfigureToolbarButton(composer.ApplyTemplate, prefix + "ApplyTemplate", "SmsComposerTemplate", "Templates");
        composer.ApplyTemplate.Click += (_, _) => ApplyComposerTemplate(composer);

        composer.PresetTemplate.Name = prefix + "PresetTemplate";
        composer.PresetTemplate.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        composer.PresetTemplate.Properties.Items.Add(GetText("SmsComposerPresetsPlaceholder"));
        foreach (SmsPreset preset in SmsPresets.All)
        {
            composer.PresetTemplate.Properties.Items.Add(preset);
        }
        composer.PresetTemplate.SelectedIndex = 0;
        composer.PresetTemplate.AccessibleName = GetText("SmsComposerPresets");
        composer.PresetTemplate.Width = 220;

        LabelControl presetLabel = new() { Text = GetText("SmsComposerPresets"), Margin = new Padding(20, 9, 6, 3) };
        FlowLayoutPanel templateRow = CreateToolbar(composer.Template, composer.ApplyTemplate, presetLabel, composer.PresetTemplate);

        // Quick placeholder insert buttons (one per placeholder)
        SimpleButton btnName = new();
        SimpleButton btnCode = new();
        SimpleButton btnDebt = new();
        SimpleButton btnDays = new();
        SimpleButton btnOffice = new();
        SimpleButton btnBday = new();
        ConfigureToolbarButton(btnName,   prefix + "InsertName",   "SmsComposerInsertName",      "Contacts");
        ConfigureToolbarButton(btnCode,   prefix + "InsertCode",   "SmsComposerInsertCariKodu",  "Contacts");
        ConfigureToolbarButton(btnDebt,   prefix + "InsertDebt",   "SmsComposerInsertBorc",      "Contacts");
        ConfigureToolbarButton(btnDays,   prefix + "InsertDays",   "SmsComposerInsertGun",       "Contacts");
        ConfigureToolbarButton(btnOffice, prefix + "InsertOffice", "SmsComposerInsertOfis",      "Contacts");
        ConfigureToolbarButton(btnBday,   prefix + "InsertBday",   "SmsComposerInsertDogumGunu", "Contacts");
        btnName.Click   += (_, _) => composer.Message.SelectedText = "{AdSoyad}";
        btnCode.Click   += (_, _) => composer.Message.SelectedText = "{CariKodu}";
        btnDebt.Click   += (_, _) => composer.Message.SelectedText = "{Borc}";
        btnDays.Click   += (_, _) => composer.Message.SelectedText = "{Gun}";
        btnOffice.Click += (_, _) => composer.Message.SelectedText = "{Ofis}";
        btnBday.Click   += (_, _) => composer.Message.SelectedText = "{DogumGunu}";
        LabelControl insertLabel = new() { Text = GetText("SmsComposerInsert"), Margin = new Padding(3, 9, 8, 3) };
        FlowLayoutPanel insertRow = CreateToolbar(insertLabel, btnName, btnCode, btnDebt, btnDays, btnOffice, btnBday);
        foreach (SimpleButton insert in new[] { btnName, btnCode, btnDebt, btnDays, btnOffice, btnBday })
        {
            // Compact placeholder buttons keep the message box tall enough on 1280x800 screens.
            insert.MinimumSize = new Size(0, 26);
            insert.Margin = new Padding(2, 3, 4, 2);
            insert.ImageOptions.SvgImage = null;
        }

        // Message area
        SimpleButton clear = new();
        ConfigureToolbarButton(clear, prefix + "Clear", "SmsComposerClear", "Ready");
        clear.Click += (_, _) => ClearComposerMessage(composer);
        ConfigureToolbarButton(composer.Prepare, prefix + "Prepare", "SmsComposerPreview", "Templates");
        composer.Prepare.Click += (_, _) => PrepareComposerDraft(composer);
        ConfigureToolbarButton(composer.Send, prefix + "Send", "SmsSend", "NewSms");
        composer.Send.Appearance.FontStyleDelta = FontStyle.Bold;
        composer.Send.Click += async (_, _) => await SendComposerAsync(composer);
        ConfigureToolbarButton(composer.Stop, prefix + "Stop", "SmsStop", "Exit");
        composer.Stop.Click += (_, _) => smsSendOperation?.Cancel();

        composer.Message.Name = prefix + "Message";
        composer.Message.Properties.MaxLength = 1000;
        composer.Message.AccessibleName = GetText("SmsComposerMessage");
        composer.Message.AccessibleDescription = GetText("DatabaseTemplateHelp");
        composer.Message.EditValueChanged += (_, _) => InvalidateComposerPreview(composer);
        composer.Preview.Name = prefix + "Preview";
        composer.Preview.Properties.ReadOnly = true;
        composer.Preview.AccessibleName = GetText("DatabasePreview");
        composer.Preview.AccessibleDescription = GetText("SmsComposerUnavailable");
        composer.Recipient.Name = prefix + "Recipient";
        composer.Recipient.AutoSizeMode = LabelAutoSizeMode.Vertical;
        composer.Counter.Name = prefix + "Counter";
        composer.Counter.AutoSizeMode = LabelAutoSizeMode.Default;
        composer.Counter.Margin = new Padding(12, 10, 3, 3);
        LabelControl notice = new() { Text = GetText("SmsComposerUnavailable"), AutoSizeMode = LabelAutoSizeMode.Vertical };

        TableLayoutPanel editor = new() { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(8) };
        editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Control[] rows =
        [
            manualRow,                                                       // elle numara (tekli SMS)
            composer.Recipient,                                              // alıcı bilgisi
            templateRow,                                                     // şablon + hazır şablon
            insertRow,                                                       // hızlı ekle butonları
            new LabelControl { Text = GetText("SmsComposerMessage") },      // "Mesaj metni" başlığı
            composer.Message,                                                // mesaj alanı (stretch)
            new LabelControl { Text = GetText("DatabasePreview") },         // "Önizleme / sonuç" başlığı
            composer.Preview,                                                // önizleme alanı (stretch)
            notice                                                           // bilgi notu
        ];
        editor.RowCount = rows.Length;
        for (int index = 0; index < rows.Length; index++)
        {
            bool stretch = rows[index] == composer.Message || rows[index] == composer.Preview;
            editor.RowStyles.Add(new RowStyle(stretch ? SizeType.Percent : SizeType.AutoSize, stretch ? 50 : 0));
            rows[index].Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            rows[index].Margin = new Padding(3, 4, 3, 4);
            rows[index].TabIndex = index;
            editor.Controls.Add(rows[index], 0, index);
        }

        SplitContainerControl split = new() { Dock = DockStyle.Fill, Horizontal = true, SplitterPosition = 480, MinimumSize = new Size(0, 360) };
        split.Panel1.Controls.Add(composer.Grid);
        // The editor scrolls instead of squeezing the message and preview boxes on small screens.
        Panel editorHost = new() { Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMinSize = new Size(0, 470) };
        editorHost.Controls.Add(editor);
        split.Panel2.Controls.Add(editorHost);
        composer.Grid.TabIndex = 0;
        editor.TabIndex = 1;
        filters.TabIndex = 0;
        split.TabIndex = 1;
        composer.ServiceStatus.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        composer.ServiceStatus.Margin = new Padding(3, 2, 3, 6);
        // Send / preview stay visible above the split so no scrolling is needed to send.
        FlowLayoutPanel actions = CreateToolbar(composer.Send, composer.Prepare, clear, composer.Stop, composer.Counter);
        actions.Name = prefix + "Actions";
        actions.Margin = new Padding(0, 0, 0, 4);
        Control layout = CreateTabLayout(prefix, filters, composer.ServiceStatus, actions, split);

        // Events
        composer.Office.EditValueChanged += (_, _) =>
        {
            composer.SearchTimer.Stop();
            ClearComposerCustomers(composer);
            if (connectedDatabase is not null) composer.SearchTimer.Start();
        };
        composer.SearchTimer.Tick += async (_, _) =>
        {
            composer.SearchTimer.Stop();
            await LoadComposerCustomersAsync(composer);
        };
        composer.Search.EditValueChanged += (_, _) =>
        {
            composer.SearchTimer.Stop();
            ClearComposerCustomers(composer);
            if (connectedDatabase is not null) composer.SearchTimer.Start();
        };
        if (composer.Multiple)
        {
            composer.Category.SelectedIndexChanged += (_, _) =>
            {
                composer.SearchTimer.Stop();
                ClearComposerCustomers(composer);
                if (connectedDatabase is not null) composer.SearchTimer.Start();
            };
        }
        composer.Template.SelectedIndexChanged += (_, _) => ApplyComposerTemplate(composer, confirm: false);
        composer.PresetTemplate.SelectedIndexChanged += (_, _) => ApplyPresetTemplate(composer);
        InvalidateComposerPreview(composer);

        return layout;
    }

    private void ClearComposerCustomers(SmsComposer composer)
    {
        composer.Grid.DataSource = null;
        tabLoaded[composer.Key] = false;
        InvalidateComposerPreview(composer);
    }

    /// <summary>
    /// A typed phone number takes precedence over the grid in the single SMS screen.
    /// </summary>
    private static bool HasManualRecipient(SmsComposer composer)
        => !composer.Multiple && !string.IsNullOrWhiteSpace(composer.ManualPhone.Text);

    private SmsRecipient[] GetComposerRecipients(SmsComposer composer)
    {
        if (HasManualRecipient(composer))
        {
            return [new SmsRecipient("", composer.ManualName.Text.Trim(), "", "", composer.ManualPhone.Text.Trim(), 0, null)];
        }
        if (!composer.Multiple)
        {
            return composer.View.GetFocusedRow() is SmsRecipient recipient ? [recipient] : [];
        }

        return composer.View.GetSelectedRows().Where(handle => handle >= 0)
            .Select(handle => composer.View.GetRow(handle)).OfType<SmsRecipient>().ToArray();
    }

    private bool CanPrepareComposer(SmsComposer composer, SmsRecipient[] recipients)
        => !officeBusy && !smsSending && recipients.Length is > 0 and <= SmsSendService.MaxBatchSize
            && !string.IsNullOrWhiteSpace(composer.Message.Text)
            && recipients.Any(recipient => SmsDraftService.NormalizePhone(recipient.Phone) is not null);

    private void InvalidateComposerPreview(SmsComposer composer)
    {
        if (!smsSending) composer.Preview.Text = "";
        SmsRecipient[] recipients = GetComposerRecipients(composer);
        int chars = composer.Message.Text?.Length ?? 0;
        int parts = chars == 0 ? 0 : chars <= 160 ? 1 : (chars + 152) / 153;
        string smsInfo = chars > 0 ? $" · {parts} SMS parçası" : "";
        composer.Counter.Text = $"{chars}/1000 karakter{smsInfo} · {recipients.Length} alıcı seçili";
        if (HasManualRecipient(composer))
        {
            string? phone = SmsDraftService.NormalizePhone(composer.ManualPhone.Text);
            composer.Recipient.Text = phone is null ? GetText("EyfelSoftInvalidPhone")
                : IntegrationText.Format("SmsManualRecipient", DeliveryReportRow.FormatPhone(phone),
                    string.IsNullOrWhiteSpace(composer.ManualName.Text) ? "—" : composer.ManualName.Text.Trim());
        }
        else
        {
            composer.Recipient.Text = !composer.Multiple && recipients.Length == 1
                ? IntegrationText.Format("SmsComposerRecipient", recipients[0].FullName, recipients[0].CustomerCode, recipients[0].Phone)
                : recipients.Length > 0 ? IntegrationText.Format("SmsComposerSelection", recipients.Length, chars) : GetText(composer.Multiple ? "SmsComposerNoRecipientBulk" : "SmsComposerNoRecipient");
        }
        bool ready = CanPrepareComposer(composer, recipients);
        composer.Prepare.Enabled = ready;
        composer.Send.Enabled = ready;
    }

    private async Task LoadComposerCustomersAsync(SmsComposer composer)
    {
        DatabaseSettings? settings = connectedDatabase;
        await RunOfficeOperationAsync(composer.Key, async token =>
        {
            if (settings is null) return;
            MessageCategory category = composer.Multiple && composer.Category.SelectedItem is MessageCategory selected
                ? selected : MessageCategory.All[0];
            CustomerFilter filter = new(SelectedOfficeCode(composer.Office), composer.Search.Text, category, true,
                screenSettings?.NebimDatabase ?? "");
            ClearComposerCustomers(composer);
            Page<SmsRecipient> page = await repository.ReadCustomersAsync(settings, filter, token);
            if (IsDisposed || connectedDatabase != settings || token.IsCancellationRequested) return;
            composer.Grid.DataSource = page.Items.ToList();
            composer.View.ClearSelection();
            tabLoaded[composer.Key] = true;
            tabStatus[composer.Key].Text = IntegrationText.Format(page.HasMore ? "SmsComposerResultsLimited" : "SmsComposerResults", page.Items.Count);
            InvalidateComposerPreview(composer);
        });
    }

    private void ApplyComposerTemplate(SmsComposer composer, bool confirm = true)
    {
        if (composer.Template.SelectedItem is not MessageCategory category) return;
        string text = templates.TryGetValue(category.Key, out string? template) ? template : MessageTemplateStore.DefaultFor(category);
        if (confirm && !string.IsNullOrWhiteSpace(composer.Message.Text) && composer.Message.Text != text
            && XtraMessageBox.Show(this, GetText("SmsComposerReplace"), GetText(composer.Key),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        composer.Message.Text = text;
    }

    private void ApplyPresetTemplate(SmsComposer composer)
    {
        if (composer.PresetTemplate.SelectedItem is not SmsPreset preset) return;
        if (!string.IsNullOrWhiteSpace(composer.Message.Text) && composer.Message.Text != preset.Text
            && XtraMessageBox.Show(this, GetText("SmsComposerReplace"), GetText(composer.Key),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        composer.Message.Text = preset.Text;
    }

    private void ClearComposerMessage(SmsComposer composer)
    {
        if (composer.Message.Text.Length == 0) return;
        if (XtraMessageBox.Show(this, GetText("SmsComposerClearConfirm"), GetText(composer.Key),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
        {
            composer.Message.Text = "";
        }
    }

    private void PrepareComposerDraft(SmsComposer composer)
    {
        composer.Preview.Text = "";
        try
        {
            ShowComposerPreview(composer, SmsDraftService.Prepare(GetComposerRecipients(composer), composer.Message.Text));
        }
        catch (ArgumentException exception)
        {
            tabStatus[composer.Key].Text = exception.Message;
        }
    }

    private void ShowComposerPreview(SmsComposer composer, SmsDraftBatch batch)
    {
        composer.Preview.Text = string.Join(Environment.NewLine + Environment.NewLine,
            batch.Messages.Select(message => $"{message.Phone}: {message.Text}"));
        tabStatus[composer.Key].Text = IntegrationText.Format("DatabaseDraftSummary", batch.Messages.Count,
            batch.InvalidPhoneCount, batch.ConflictingPhoneCount);
    }

    private void UpdateComposerControls(SmsComposer composer)
    {
        composer.List.Enabled = !officeBusy && connectedDatabase is not null;
        composer.Office.Enabled = composer.Search.Enabled = composer.Grid.Enabled = !officeBusy;
        if (composer.Multiple)
        {
            composer.Category.Enabled = !officeBusy;
            composer.SelectAll.Enabled = !officeBusy;
            composer.DeselectAll.Enabled = !officeBusy;
        }
        composer.ManualPhone.Enabled = composer.ManualName.Enabled = !smsSending;
        composer.Message.Properties.ReadOnly = smsSending;
        composer.ApplyTemplate.Enabled = templatesLoaded && !smsSending;
        bool ready = CanPrepareComposer(composer, GetComposerRecipients(composer));
        composer.Prepare.Enabled = ready;
        composer.Send.Enabled = ready;
        composer.Stop.Enabled = smsSending;
    }
}
