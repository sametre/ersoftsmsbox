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
        internal SimpleButton SaveTemplate { get; } = new();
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
        internal SimpleButton Clear { get; } = new();
        internal SimpleButton SelectAll { get; } = new();
        internal SimpleButton DeselectAll { get; } = new();
        internal CheckEdit CampaignOnly { get; } = new();
        internal bool CampaignFilterUpdating { get; set; }
        internal SmsMessageEditor Editor { get; set; } = null!;
        internal bool TemplatePopulating { get; set; }
        /// <summary>The template whose text was last put into the message (see <see cref="PlanTemplates"/>).</summary>
        internal string? AppliedTemplateKey { get; set; }
        /// <summary>That template's text at the time; while the message still equals it, the message follows the template.</summary>
        internal string? AppliedTemplateText { get; set; }
        /// <summary>The template the message still shows unchanged, or null after the user edited the message.</summary>
        internal string? UnchangedTemplateKey => Message.Text == AppliedTemplateText ? AppliedTemplateKey : null;
        internal int PageNumber { get; set; } = 1;
        internal CustomerPage? LoadedPage { get; set; }
        internal LabelControl PageInfo { get; } = new();
    }

    /// <summary>A template the composer picker offers: a category template, one of the user's own, or a preset.</summary>
    private sealed record TemplateChoice(string Key, string Display, string Text)
    {
        public override string ToString() => Display;
    }

    /// <summary>Test hook: answers "replace the current message?" without a dialog.</summary>
    internal Func<string, bool>? ConfirmReplaceOverride { get; set; }

    /// <summary>Test hook: returns the template name instead of showing the name prompt.</summary>
    internal Func<string, string?>? TemplateNamePromptOverride { get; set; }

    /// <summary>Customer shown in the live sample before a recipient is chosen.</summary>
    private static SmsRecipient SampleRecipient { get; } = new("C0001", IntegrationText.Get("SmsSampleName"), "01",
        IntegrationText.Get("SmsSampleOffice"), "05321234567", 1250m, null, 15, BirthDate: new DateTime(1990, 6, 20), OverdueAmount:1250m,OverdueCurrency:"TL",OverdueInstallmentCount:2);

    private Control CreateSmsComposer(SmsComposer composer)
    {
        string prefix = composer.Key;

        // Filters: one search box first, then office, category (bulk) and the list buttons.
        composer.Office.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        composer.Category.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        composer.Category.Properties.Items.AddRange(MessageCategory.All.ToArray());
        composer.Category.SelectedIndex = 0;
        ConfigureToolbarButton(composer.List, prefix + "List", "DatabaseRead", "Contacts");
        composer.List.Click += async (_, _) => await LoadComposerCustomersAsync(composer);
        Control search = Labeled("DatabaseSearch", composer.Search, 300);
        Control office = Labeled("DatabaseOffice", composer.Office, 220);
        Control category = Labeled("CustomerCategory", composer.Category, 200);
        composer.Search.Name = prefix + "Search";
        composer.Office.Name = prefix + "Office";
        composer.Category.Name = prefix + "Category";
        category.Visible = composer.Multiple;

        FlowLayoutPanel filters;
        if (composer.Multiple)
        {
            ConfigureToolbarButton(composer.SelectAll, prefix + "SelectAll", "BulkSelectAll", "Contacts");
            ConfigureToolbarButton(composer.DeselectAll, prefix + "DeselectAll", "BulkDeselectAll", "Ready");
            // Select all checks the rows shown (the search result); clear unchecks every row, also hidden ones.
            composer.SelectAll.Click += (_, _) => { composer.View.SelectAll(); InvalidateComposerPreview(composer); };
            composer.DeselectAll.Click += (_, _) => { ClearGridSelection(gridSearches[composer.Key]); InvalidateComposerPreview(composer); };
            composer.CampaignOnly.Name = prefix + "CampaignOnly";
            composer.CampaignOnly.Text = "Kampanya SMS gönderilecekler";
            composer.CampaignOnly.Properties.AutoWidth = true;
            composer.CampaignOnly.CheckedChanged += (_, _) =>
            {
                if (!composer.CampaignFilterUpdating) composer.Category.SelectedItem = MessageCategory.Find(composer.CampaignOnly.Checked ? "Campaign" : "AllCustomers");
            };
            composer.Category.SelectedIndexChanged += (_, _) =>
            {
                composer.CampaignFilterUpdating = true;
                try { composer.CampaignOnly.Checked = composer.Category.SelectedItem is MessageCategory { Kind: MessageCategoryKind.Campaign }; }
                finally { composer.CampaignFilterUpdating = false; }
            };
            filters = CreateToolbar(search, office, category, composer.CampaignOnly, composer.List, composer.SelectAll, composer.DeselectAll);
        }
        else
        {
            filters = CreateToolbar(search, office, composer.List);
        }
        filters.Name = prefix + "Filters";

        // Grid: takes every pixel the editor panel does not need.
        ConfigureGrid(composer.Grid, composer.View, prefix + "Grid", checkBoxSelect: composer.Multiple, allowGroup: false);
        composer.Grid.AccessibleName = GetText("Customers");
        composer.Grid.AccessibleDescription = GetText(prefix + "Description");
        AddColumn(composer.View, nameof(SmsRecipient.FullName), "DatabaseFullName").Width = 200;
        AddColumn(composer.View, nameof(SmsRecipient.Phone), "DatabasePhone").Width = 120;
        AddColumn(composer.View, nameof(SmsRecipient.CustomerCode), "DatabaseCustomerCode");
        AddColumn(composer.View, nameof(SmsRecipient.OfficeDescription), "DatabaseOffice").Width = 150;
        AddColumn(composer.View, nameof(SmsRecipient.DisplayDebt), "DatabaseDebt", "n2");
        AddColumn(composer.View, nameof(SmsRecipient.DisplayAdvance), "CustomerAdvance", "n2");
        AddColumn(composer.View, nameof(SmsRecipient.OverdueAmount), "OverdueInstallmentAmount", "n2");
        AddColumn(composer.View, nameof(SmsRecipient.OverdueCurrency), "FinanceCurrency");
        AddColumn(composer.View, nameof(SmsRecipient.CampaignStatus), "CampaignStatus");
        AddColumn(composer.View, nameof(SmsRecipient.CaseStatus), "CustomerCaseStatus");
        AddColumn(composer.View, nameof(SmsRecipient.DaysOverdue), "CustomerDaysOverdue", "n0");
        AddColumn(composer.View, nameof(SmsRecipient.Stage), "CustomerStage");
        AddCustomerDateColumns(composer.View);
        composer.View.FocusedRowChanged += (_, _) => InvalidateComposerPreview(composer);
        AttachGridSearch(composer.Key, composer.Search, composer.View, MatchesCustomer,
            () => LoadComposerCustomersAsync(composer), () => InvalidateComposerPreview(composer));
        filters.Controls.Add(CreateCustomerTools(composer.Key, composer.Grid, composer.View, composer.Category));
        SimpleButton whatsApp = new() { Name = prefix + "WhatsApp", Text = "WhatsApp Business…", AutoSize = true, MinimumSize = new Size(120, 30) };
        whatsApp.Click += async (_, _) => await ShowWhatsAppAsync(composer.Key);
        filters.Controls.Add(whatsApp);
        if (composer.Multiple)
        {
            gridSearches[composer.Key].ServerPaging = true;
            composer.Search.EditValueChanged += (_, _) =>
            {
                composer.PageNumber = 1;
                tabLoaded[composer.Key] = false;
                UpdateBulkPager();
            };
            composer.SelectAll.Text = GetText("BulkSelectAll");
            composer.SelectAll.ToolTip = "Filtreye uyan tüm müşterileri seçer.";
        }

        // Service line: which SMS provider and which EVDUNYASI database this screen uses.
        composer.ServiceStatus.Name = prefix + "ServiceStatus";
        composer.ServiceStatus.AutoSizeMode = LabelAutoSizeMode.Vertical;
        composer.ServiceStatus.Appearance.FontStyleDelta = FontStyle.Bold;
        composer.ServiceStatus.Text = GetText("SmsServiceLoading");
        composer.ServiceStatus.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        composer.ServiceStatus.Margin = new Padding(3, 2, 3, 6);

        // Recipient section: a typed number (single SMS only) and who will get the message.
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
        composer.Recipient.Name = prefix + "Recipient";
        composer.Recipient.AutoSizeMode = LabelAutoSizeMode.Vertical;
        composer.Recipient.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        composer.Recipient.Appearance.FontStyleDelta = FontStyle.Bold;
        GroupControl recipientGroup = Section(prefix + "RecipientSection", "SmsSectionRecipient",
            composer.Multiple ? [composer.Recipient] : [manualRow, composer.Recipient]);

        // Message section: one template picker (categories, own templates, presets) and the text editor.
        composer.Template.Name = prefix + "Template";
        composer.Template.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        composer.Template.Width = 300;
        composer.Template.AccessibleName = GetText("Templates");
        composer.Template.AccessibleDescription = GetText("SmsComposerTemplate");
        composer.Template.SelectedIndexChanged += (_, _) => ApplyTemplateChoice(composer);
        ConfigureToolbarButton(composer.SaveTemplate, prefix + "SaveTemplate", "TemplateSaveAs", "Templates");
        composer.SaveTemplate.MinimumSize = new Size(0, 28);
        composer.SaveTemplate.Click += async (_, _) => await SaveComposerAsTemplateAsync(composer);
        LabelControl templateLabel = new() { Text = GetText("SmsComposerTemplate"), Margin = new Padding(3, 9, 6, 3) };
        FlowLayoutPanel templateRow = CreateToolbar(templateLabel, composer.Template, composer.SaveTemplate);

        composer.Message.Name = prefix + "Message";
        composer.Message.Properties.MaxLength = 1000;
        composer.Message.AccessibleName = GetText("SmsComposerMessage");
        composer.Message.AccessibleDescription = GetText("DatabaseTemplateHelp");
        composer.Message.EditValueChanged += (_, _) => InvalidateComposerPreview(composer);
        composer.Editor = new SmsMessageEditor(composer.Message, prefix) { Dock = DockStyle.Fill };
        composer.Editor.Report = text => tabStatus[composer.Key].Text = text;
        GroupControl messageGroup = Section(prefix + "MessageSection", "SmsSectionMessage", [templateRow, composer.Editor]);

        // Preview section: the full batch exactly as it will be sent.
        composer.Preview.Name = prefix + "Preview";
        composer.Preview.Properties.ReadOnly = true;
        composer.Preview.AccessibleName = GetText("DatabasePreview");
        composer.Preview.AccessibleDescription = GetText("SmsComposerUnavailable");
        composer.Preview.MinimumSize = new Size(0, 70);
        LabelControl notice = new() { Text = GetText("SmsComposerUnavailable"), AutoSizeMode = LabelAutoSizeMode.Vertical };
        notice.Appearance.ForeColor = Color.DimGray;
        GroupControl previewGroup = Section(prefix + "PreviewSection", "SmsSectionPreview", [composer.Preview, notice]);

        TableLayoutPanel editor = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(4, 0, 0, 0) };
        editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        editor.RowStyles.Add(new RowStyle(SizeType.Absolute, composer.Multiple ? 64 : 100));
        editor.RowStyles.Add(new RowStyle(SizeType.Percent, 64));
        editor.RowStyles.Add(new RowStyle(SizeType.Percent, 36));
        editor.Controls.Add(recipientGroup, 0, 0);
        editor.Controls.Add(messageGroup, 0, 1);
        editor.Controls.Add(previewGroup, 0, 2);

        // The editor panel keeps a fixed, comfortable width; the grid grows with the window.
        SplitContainerControl split = new()
        {
            Dock = DockStyle.Fill, Horizontal = true, FixedPanel = SplitFixedPanel.Panel2, SplitterPosition = 560,
            MinimumSize = new Size(0, 300), Name = prefix + "Split"
        };
        split.Panel1.Controls.Add(composer.Grid);
        if (composer.Multiple) split.Panel1.Controls.Add(CreateBulkPager());
        // The editor scrolls instead of squeezing the message box on small screens.
        Panel editorHost = new() { Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMinSize = new Size(0, 500) };
        editorHost.Controls.Add(editor);
        split.Panel2.Controls.Add(editorHost);

        // Actions stay visible above the split so no scrolling is needed to send.
        ConfigureToolbarButton(composer.Send, prefix + "Send", "SmsSend", "NewSms");
        composer.Send.Appearance.FontStyleDelta = FontStyle.Bold;
        composer.Send.Appearance.BackColor = Color.FromArgb(0, 120, 212);
        composer.Send.Appearance.ForeColor = Color.White;
        composer.Send.Appearance.Options.UseBackColor = true;
        composer.Send.Appearance.Options.UseForeColor = true;
        composer.Send.MinimumSize = new Size(150, 32);
        composer.Send.Click += async (_, _) => await SendComposerAsync(composer);
        ConfigureToolbarButton(composer.Prepare, prefix + "Prepare", "SmsComposerPreview", "Templates");
        composer.Prepare.Click += (_, _) => PrepareComposerDraft(composer);
        ConfigureToolbarButton(composer.Clear, prefix + "Clear", "SmsComposerClear", "Ready");
        composer.Clear.Click += (_, _) => ClearComposerMessage(composer);
        ConfigureToolbarButton(composer.Stop, prefix + "Stop", "SmsStop", "Exit");
        composer.Stop.Click += (_, _) => smsSendOperation?.Cancel();
        composer.Counter.Name = prefix + "Counter";
        composer.Counter.AutoSizeMode = LabelAutoSizeMode.Default;
        composer.Counter.Margin = new Padding(12, 11, 3, 3);
        composer.Counter.Appearance.FontStyleDelta = FontStyle.Bold;
        FlowLayoutPanel actions = CreateToolbar(composer.Send, composer.Prepare, composer.Clear, composer.Stop, composer.Counter);
        actions.Name = prefix + "Actions";
        if (composer.Multiple)
        {
            ConfigureBulkAutomation();
            actions.Controls.Add(bulkAutomatic);
        }
        actions.Margin = new Padding(0, 0, 0, 4);
        filters.TabIndex = 0;
        split.TabIndex = 1;
        Control layout = composer.Multiple
            ? CreateTabLayout(prefix, filters, composer.ServiceStatus, actions, bulkAutomaticSummary, split)
            : CreateTabLayout(prefix, filters, composer.ServiceStatus, actions, split);

        // A new office or category needs a new list; typing in the search box is handled by the grid search.
        composer.Office.EditValueChanged += (_, _) => ResetComposerList(composer);
        if (composer.Multiple)
        {
            composer.Category.SelectedIndexChanged += (_, _) => ResetComposerList(composer);
        }
        // Until the saved templates load this is the built-in text; the message then follows the saved template.
        MessageCategory first = MessageCategory.WithTemplates.First();
        composer.Message.Text = templates.TryGetValue(first.Key, out string? saved) && saved.Length > 0 ? saved : MessageTemplateStore.DefaultFor(first);
        composer.AppliedTemplateKey = PlanTemplates.CategoryKey(first);
        composer.AppliedTemplateText = composer.Message.Text;
        RefreshTemplatePicker(composer);
        InvalidateComposerPreview(composer);

        return layout;
    }

    /// <summary>
    /// A titled box that stacks its rows; the last row fills the remaining height.
    /// </summary>
    private static GroupControl Section(string name, string titleKey, Control[] rows)
    {
        GroupControl group = new() { Name = name, Text = IntegrationText.Get(titleKey), Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 6) };
        group.AppearanceCaption.FontStyleDelta = FontStyle.Bold;
        TableLayoutPanel body = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows.Length, Padding = new Padding(4) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int index = 0; index < rows.Length; index++)
        {
            bool fill = index == rows.Length - 1 && rows[index] is not LabelControl || rows[index] is MemoEdit;
            body.RowStyles.Add(new RowStyle(fill ? SizeType.Percent : SizeType.AutoSize, fill ? 100 : 0));
            rows[index].Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            if (fill) rows[index].Dock = DockStyle.Fill;
            body.Controls.Add(rows[index], 0, index);
        }
        group.Controls.Add(body);

        return group;
    }

    private void ResetComposerList(SmsComposer composer)
    {
        ClearComposerCustomers(composer);
        GridSearch search = gridSearches[composer.Key];
        ResetSearchLoaded(search);
        search.Timer.Stop();
        if (connectedDatabase is not null) search.Timer.Start();
    }

    private void ClearComposerCustomers(SmsComposer composer)
    {
        composer.Grid.DataSource = null;
        tabLoaded[composer.Key] = false;
        if (gridSearches.TryGetValue(composer.Key, out GridSearch? search)) ResetSearchLoaded(search);
        if (composer.Multiple) ResetBulkPager();
        InvalidateComposerPreview(composer);
    }

    /// <summary>
    /// A typed phone number takes precedence over the grid in the single SMS screen.
    /// </summary>
    private static bool HasManualRecipient(SmsComposer composer)
        => !composer.Multiple && !string.IsNullOrWhiteSpace(composer.ManualPhone.Text);

    private SmsRecipient[] GetComposerRecipients(SmsComposer composer)
    {
        if (IsCampaignComposer(composer))
            return HasManualRecipient(composer) ? [] : (composer.Multiple
                ? SelectedRows<SmsRecipient>(gridSearches[composer.Key])
                : composer.View.GetFocusedRow() is SmsRecipient focused ? [focused] : [])
                .Where(CampaignEligibility.Allows).Select(customer => customer with { UseOverdueAmount = false }).ToArray();
        if (HasManualRecipient(composer))
        {
            return [new SmsRecipient("", composer.ManualName.Text.Trim(), "", "", composer.ManualPhone.Text.Trim(), 0, null)];
        }
        if (!composer.Multiple)
        {
            return composer.View.GetFocusedRow() is SmsRecipient recipient ? [recipient] : [];
        }

        bool due = composer.Category.SelectedItem is MessageCategory { Kind: MessageCategoryKind.DueRange };
        return [.. SelectedRows<SmsRecipient>(gridSearches[composer.Key]).Where(BulkCustomerPolicy.Allows).Select(row=>row with { UseOverdueAmount = due })];
    }

    private bool CanPrepareComposer(SmsComposer composer, SmsRecipient[] recipients)
        => !officeBusy && !smsSending && !updateRestartPending && recipients.Length > 0
            && !string.IsNullOrWhiteSpace(composer.Message.Text)
            && recipients.Any(recipient => SmsDraftService.NormalizePhone(recipient.Phone) is not null);

    private void InvalidateComposerPreview(SmsComposer composer)
    {
        if (!smsSending) composer.Preview.Text = "";
        SmsRecipient[] recipients = GetComposerRecipients(composer);
        string template = composer.Message.Text ?? "";

        // Live sample: the message personalized for the first recipient, or for a sample customer.
        SmsTextInfo info = SmsTextInfo.Analyze(template);
        if (composer.Editor is not null)
        {
            if (template.Trim().Length == 0)
            {
                composer.Editor.ShowSample("");
            }
            else
            {
                try
                {
                    string sample = SmsDraftService.Render(recipients.FirstOrDefault() ?? SampleRecipient, template);
                    info = SmsTextInfo.Analyze(sample);
                    composer.Editor.ShowSample(recipients.Length > 0 ? sample : IntegrationText.Format("SmsSampleWithExample", sample));
                }
                catch (ArgumentException)
                {
                    composer.Editor.ShowSample(GetText("SmsTemplateInvalid"), warning: true);
                }
            }
        }
        composer.Counter.Text = IntegrationText.Format("SmsComposerCounter", recipients.Length, info.Parts, info.Parts * recipients.Length);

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
                : recipients.Length > 0 && composer.Multiple && HiddenSelectionCount(gridSearches[composer.Key]) is > 0 and int hidden
                    ? IntegrationText.Format("SmsComposerSelectionHidden", recipients.Length, info.Characters, hidden)
                : recipients.Length > 0 ? IntegrationText.Format("SmsComposerSelection", recipients.Length, info.Characters)
                : GetText(composer.Multiple ? "SmsComposerNoRecipientBulk" : "SmsComposerNoRecipient");
        }
        bool ready = CanPrepareComposer(composer, recipients);
        composer.Prepare.Enabled = ready;
        composer.Send.Enabled = ready;
        if (composer.Multiple) UpdateBulkPager();
    }

    private async Task LoadComposerCustomersAsync(SmsComposer composer)
    {
        if (composer.Multiple) { await LoadBulkPageAsync(); return; }
        DatabaseSettings? settings = connectedDatabase;
        GridSearch search = gridSearches[composer.Key];
        await RunSearchLoadAsync(search, async (query, token) =>
        {
            if (settings is null) return;
            MessageCategory category = composer.Category.SelectedItem is MessageCategory selected
                ? selected : MessageCategory.All[0];
            CustomerFilter filter = new(SelectedOfficeCode(composer.Office), query.Text, category, false,
                screenSettings?.NebimDatabase ?? "");
            Page<SmsRecipient> page = await repository.ReadCustomersAsync(settings, filter, token, readAll: true);
            if (IsDisposed || connectedDatabase != settings || token.IsCancellationRequested) return;
            composer.Grid.DataSource = page.Items.ToList();
            SpreadsheetGridStyle.FitColumns(composer.View);
            tabLoaded[composer.Key] = true;
            MarkSearchLoaded(search, query, !page.HasMore,
                IntegrationText.Format(page.HasMore ? "SmsComposerResultsLimited" : "SmsComposerResults", page.Items.Count));
            InvalidateComposerPreview(composer);
        });
    }

    /// <summary>
    /// Category templates, the user's own templates and the presets, in that order.
    /// </summary>
    private List<TemplateChoice> BuildTemplateChoices()
    {
        List<TemplateChoice> choices = [];
        foreach (MessageCategory category in MessageCategory.WithTemplates)
        {
            string text = templates.TryGetValue(category.Key, out string? saved) ? saved : MessageTemplateStore.DefaultFor(category);
            if (text.Length == 0 || category.Key=="PaymentThanks") continue;
            choices.Add(new TemplateChoice(PlanTemplates.CategoryKey(category), IntegrationText.Format("TemplateChoiceCategory", category.Name), text));
        }
        choices.AddRange(customTemplates.Select(template => new TemplateChoice(PlanTemplates.CustomKey(template.Name),
            IntegrationText.Format("TemplateChoiceCustom", template.Name), template.Text)));
        choices.AddRange(SmsPresets.All.Where(preset => !templates.ContainsKey(MessageTemplateStore.PresetKey(preset.Name)))
            .Select(preset => new TemplateChoice(PlanTemplates.PresetKey(preset.Name), IntegrationText.Format("TemplateChoicePreset", preset.Name), preset.Text)));

        return choices;
    }

    /// <summary>
    /// Refills the picker with the current templates. A message that still shows a template unchanged is replaced by that
    /// template's current text, so edits saved on the template screen appear here; a message the user changed is kept.
    /// </summary>
    private void RefreshTemplatePicker(SmsComposer composer, IReadOnlyDictionary<string, string>? renames = null)
    {
        renames ??= new Dictionary<string, string>();
        // A template renamed on the template screen stays selected here under its new name.
        string? following = PlanTemplates.Renamed(composer.UnchangedTemplateKey, renames);
        string? selected = PlanTemplates.Renamed((composer.Template.SelectedItem as TemplateChoice)?.Key, renames) ?? following;
        composer.AppliedTemplateKey = PlanTemplates.Renamed(composer.AppliedTemplateKey, renames);
        List<TemplateChoice> choices = BuildTemplateChoices();
        if (following is not null && choices.FirstOrDefault(choice => choice.Key == following) is { } current
            && current.Text != composer.Message.Text)
        {
            composer.Message.Text = current.Text;
            composer.AppliedTemplateText = current.Text;
        }
        composer.TemplatePopulating = true;
        try
        {
            composer.Template.Properties.Items.Clear();
            composer.Template.Properties.Items.Add(GetText("SmsComposerPresetsPlaceholder"));
            composer.Template.Properties.Items.AddRange(choices.ToArray());
            int index = selected is null ? -1 : choices.FindIndex(choice => choice.Key == selected);
            composer.Template.SelectedIndex = index < 0 ? 0 : index + 1;
        }
        finally
        {
            composer.TemplatePopulating = false;
        }
    }

    private void RefreshTemplatePickers(IReadOnlyDictionary<string, string>? renames = null)
    {
        RefreshTemplatePicker(singleSms, renames);
        RefreshTemplatePicker(bulkSms, renames);
    }

    private void ApplyTemplateChoice(SmsComposer composer)
    {
        if (composer.TemplatePopulating || composer.Template.SelectedItem is not TemplateChoice choice) return;
        if (!string.IsNullOrWhiteSpace(composer.Message.Text) && composer.Message.Text != choice.Text
            && !ConfirmReplace(GetText("SmsComposerReplace"), GetText(composer.Key)))
        {
            composer.TemplatePopulating = true;
            try { composer.Template.SelectedIndex = 0; }
            finally { composer.TemplatePopulating = false; }
            return;
        }
        composer.Message.Text = choice.Text;
        composer.AppliedTemplateKey = choice.Key;
        composer.AppliedTemplateText = choice.Text;
    }

    private bool ConfirmReplace(string question, string caption)
        => ConfirmReplaceOverride?.Invoke(question) ?? XtraMessageBox.Show(this, question, caption,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private async Task SaveComposerAsTemplateAsync(SmsComposer composer)
    {
        string text = composer.Message.Text ?? "";
        try
        {
            SmsDraftService.ValidateTemplate(text);
        }
        catch (ArgumentException exception)
        {
            tabStatus[composer.Key].Text = exception.Message;
            return;
        }
        string suggested = composer.Template.SelectedItem is TemplateChoice choice && choice.Text == text
            ? "" : IntegrationText.Format("TemplateNameSuggestion", DateTime.Now);
        string? name = TemplateNamePromptOverride is { } prompt ? prompt(suggested)
            : XtraInputBox.Show(this, GetText("TemplateNamePrompt"), GetText("TemplateSaveAs"), suggested);
        if (string.IsNullOrWhiteSpace(name)) return;
        tabStatus[composer.Key].Text = await SaveCustomTemplateAsync(name.Trim(), text);
    }

    private void ClearComposerMessage(SmsComposer composer)
    {
        if (composer.Message.Text.Length == 0) return;
        if (ConfirmReplace(GetText("SmsComposerClearConfirm"), GetText(composer.Key)))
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
        // The search box and the grid stay usable while a list loads, so typing is never interrupted.
        composer.Office.Enabled = !officeBusy;
        if (composer.Multiple)
        {
            composer.Category.Enabled = !officeBusy;
            composer.SelectAll.Enabled = !officeBusy;
            composer.DeselectAll.Enabled = !officeBusy;
        }
        composer.ManualPhone.Enabled = composer.ManualName.Enabled = !smsSending;
        composer.Editor?.SetReadOnly(smsSending);
        composer.Template.Enabled = !smsSending;
        composer.SaveTemplate.Enabled = !smsSending;
        composer.Clear.Enabled = !smsSending;
        bool ready = CanPrepareComposer(composer, GetComposerRecipients(composer));
        composer.Prepare.Enabled = ready;
        composer.Send.Enabled = ready;
        composer.Stop.Enabled = smsSending;
        if (composer.Multiple) UpdateBulkPager();
    }
}
