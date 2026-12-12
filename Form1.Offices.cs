using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DevExpress.Data;
using DevExpress.Data.Filtering;
using DevExpress.Utils;
using DevExpress.XtraBars;
using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Columns;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using Microsoft.Data.SqlClient;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly PanelControl officesPanel = new();
    private readonly Dictionary<string, Control> officePages = new(StringComparer.Ordinal);
    private string? activeOfficePageKey;
    private readonly Dictionary<string, LabelControl> tabStatus = [];
    private readonly Dictionary<string, bool> tabLoaded = [];
    private CancellationTokenSource? officeOperation;
    private Task officeOperationCompletion = Task.CompletedTask;
    private bool officeBusy;

    private readonly GridControl officeGrid = new();
    private readonly GridView officeView = new();
    private readonly SimpleButton officeRefresh = new();
    private readonly SimpleButton officeShowCustomers = new();

    private readonly ComboBoxEdit customerOffice = new();
    private readonly ComboBoxEdit customerCategory = new();
    private readonly TextEdit customerSearch = new();
    private readonly CheckEdit customerRequirePhone = new();
    private readonly SimpleButton customerList = new();
    private readonly SimpleButton customerPrepare = new();
    private readonly SimpleButton customerReminderSave = new();
    private readonly GridControl customerGrid = new();
    private readonly GridView customerView = new();
    private readonly MemoEdit customerTemplate = new();
    private readonly MemoEdit customerPreview = new();
    private SmsMessageEditor customerTemplateEditor = null!;
    private bool customerTemplateEdited;

    private readonly ComboBoxEdit phoneOffice = new();
    private readonly TextEdit phoneSearch = new();
    private readonly SimpleButton phoneList = new();
    private readonly SimpleButton phoneExport = new();
    private readonly GridControl phoneGrid = new();
    private readonly GridView phoneView = new();

    private readonly ComboBoxEdit sentOffice = new();
    private readonly DateEdit sentFrom = new();
    private readonly DateEdit sentTo = new();
    private readonly TextEdit sentSearch = new();
    private readonly SimpleButton sentList = new();
    private readonly SimpleButton sentClearFilter = new();
    private readonly GridControl sentSummaryGrid = new();
    private readonly GridView sentSummaryView = new();
    private readonly GridControl sentDetailGrid = new();
    private readonly GridView sentDetailView = new();
    private readonly MemoEdit sentMessageDetail=new(){Name="sentMessageDetail"};
    private CancellationTokenSource? sentReportOperation;
    private bool sentReportBusy;
    private bool sentReportPopulating;
    private IReadOnlyList<SentMessage> sentReportRows=[];
    private ReportDateRange sentReportRange=new(null,null);
    internal Task SentReportCompletion {get;private set;}=Task.CompletedTask;

    // Page bars of the tables. Customers are paged by the database; the other lists are read whole and paged here.
    private GridPager officePager = null!;
    private GridPager customerPager = null!;
    private GridPager phonePager = null!;
    private GridPager sentPager = null!;
    private int customerPageNumber = 1;

    /// <summary>Test hook: reads a page of the customer list instead of the database.</summary>
    internal Func<DatabaseSettings, CustomerFilter, CustomerPageRequest, CancellationToken, Task<CustomerPage>>? CustomerPageReader { get; set; }
    internal Task CustomerPageCompletion { get; private set; } = Task.CompletedTask;

    private PanelControl CreateOfficesPanel()
    {
        officesPanel.Name = "officesPanel";
        officesPanel.Dock = DockStyle.Fill;
        officesPanel.BorderStyle = BorderStyles.NoBorder;
        officesPanel.Visible = false;
        officesPanel.AccessibleName = GetText("OfficesPage");
        Disposed += (_, _) => officeOperation?.Cancel();

        AddOfficePage("Offices", CreateOfficesTab());
        AddOfficePage("Customers", CreateCustomersTab());
        AddOfficePage("PhoneBook", CreatePhoneBookTab());
        AddOfficePage("SentSms", CreateSentSmsTab());
        AddOfficePage("Templates", CreateTemplatesTab());
        AddOfficePage("NewSms", CreateSmsComposer(singleSms));
        AddOfficePage("BulkSms", CreateSmsComposer(bulkSms));
        UpdateOfficeControls();

        return officesPanel;
    }

    private void AddOfficePage(string key, Control content)
    {
        content.Name = "page" + key;
        content.Tag = key;
        content.Dock = DockStyle.Fill;
        content.Visible = false;
        content.AccessibleName = GetText(key);
        content.AccessibleDescription = GetText(key + "Description");
        content.VisibleChanged += OfficePageVisibleChangedAsync;
        officePages.Add(key, content);
        tabLoaded[key] = false;
        officesPanel.Controls.Add(content);
    }

    private TableLayoutPanel CreateTabLayout(string key, params Control[] rows)
    {
        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows.Length + 1, Padding = new Padding(8) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int index = 0; index < rows.Length; index++)
        {
            layout.RowStyles.Add(new RowStyle(rows[index].Dock == DockStyle.Fill ? SizeType.Percent : SizeType.AutoSize,
                rows[index].Dock == DockStyle.Fill ? 100 : 0));
            layout.Controls.Add(rows[index], 0, index);
        }
        LabelControl status = new()
        {
            Name = "status" + key, Text = GetText("OfficeConnectFirst"), AutoSizeMode = LabelAutoSizeMode.Vertical,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(3, 6, 3, 3)
        };
        tabStatus[key] = status;
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(status, 0, rows.Length);

        return layout;
    }

    private FlowLayoutPanel CreateToolbar(params Control[] controls)
    {
        FlowLayoutPanel bar = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left | AnchorStyles.Right, WrapContents = true };
        bar.Controls.AddRange(controls);

        return bar;
    }

    private Control Labeled(string key, Control editor, int width)
    {
        FlowLayoutPanel pair = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 0, 12, 0) };
        LabelControl label = new() { Text = GetText(key), Margin = new Padding(3, 9, 6, 3) };
        editor.Name = "edit" + key;
        editor.Width = width;
        if(editor is DateEdit)editor.Width=Math.Max(width,145);
        editor.Margin = new Padding(3, 5, 3, 3);
        editor.AccessibleName = GetText(key);
        pair.Controls.Add(label);
        pair.Controls.Add(editor);

        return pair;
    }

    private void ConfigureToolbarButton(SimpleButton button, string name, string textKey, string iconKey)
    {
        ConfigureIntegrationButton(button, name, textKey, iconKey, 0);
        button.MinimumSize = new Size(120, 30);
        button.Margin = new Padding(3, 4, 9, 3);
    }

    private static GridControl ConfigureGrid(GridControl grid, GridView view, string name, bool checkBoxSelect = false, bool allowGroup = true)
    {
        grid.Name = name;
        grid.Dock = DockStyle.Fill;
        grid.MainView = view;
        grid.MinimumSize = new Size(0, 160);
        view.GridControl = grid;
        view.OptionsBehavior.Editable = false;
        view.OptionsBehavior.ReadOnly = true;
        SpreadsheetGridStyle.Apply(view);
        view.OptionsView.ShowAutoFilterRow = true;
        view.OptionsView.ShowFooter = true;
        view.OptionsView.ShowGroupPanel = allowGroup;
        view.GroupPanelText = IntegrationText.Get("GridGroupPanel");
        view.OptionsView.ColumnAutoWidth = false;
        view.OptionsCustomization.AllowGroup = allowGroup;
        view.OptionsFind.AlwaysVisible = true;
        view.OptionsFind.FindNullPrompt = IntegrationText.Get("OfficeFindPrompt");
        view.OptionsSelection.MultiSelect = checkBoxSelect;
        if (checkBoxSelect)
        {
            view.OptionsSelection.MultiSelectMode = GridMultiSelectMode.CheckBoxRowSelect;
            view.OptionsSelection.ShowCheckBoxSelectorInColumnHeader = DefaultBoolean.True;
        }

        return grid;
    }

    private GridColumn AddColumn(GridView view, string field, string captionKey, string? format = null, SummaryItemType summary = SummaryItemType.None)
    {
        GridColumn column = view.Columns.AddVisible(field, GetText(captionKey));
        column.OptionsColumn.AllowEdit = false;
        column.MinWidth = format is "n2" ? 150 : format is "n0" ? 105 : format is not null ? 145 : 110;
        column.Width = Math.Max(column.MinWidth,format is "n2" ? 150 : 150);
        if (format is not null)
        {
            column.DisplayFormat.FormatType = format == "n2" || format == "n0" ? FormatType.Numeric : FormatType.DateTime;
            column.DisplayFormat.FormatString = format;
        }
        if (summary != SummaryItemType.None)
        {
            column.Summary.Add(summary, field, summary == SummaryItemType.Sum ? "{0:n2}" : "{0:n0}");
        }

        return column;
    }

    private Control CreateOfficesTab()
    {
        ConfigureToolbarButton(officeRefresh, "officeRefresh", "OfficeRefresh", "Ready");
        ConfigureToolbarButton(officeShowCustomers, "officeShowCustomers", "OfficeShowCustomers", "Customers");
        officeRefresh.Click += async (_, _) => await RefreshOfficesAsync();
        officeShowCustomers.Click += ShowCustomersForSelectedOffice;
        ConfigureGrid(officeGrid, officeView, "officeGrid", allowGroup: false);
        AddColumn(officeView, nameof(OfficeSummary.OfficeCode), "DatabaseOfficeCode");
        AddColumn(officeView, nameof(OfficeSummary.OfficeDescription), "DatabaseOffice").Width = 220;
        AddColumn(officeView, nameof(OfficeSummary.CustomerCount), "OfficeCustomerCount", "n0", SummaryItemType.Sum).Summary[0].DisplayFormat = "{0:n0}";
        AddColumn(officeView, nameof(OfficeSummary.WithPhoneCount), "OfficeWithPhoneCount", "n0", SummaryItemType.Sum).Summary[0].DisplayFormat = "{0:n0}";
        AddColumn(officeView, nameof(OfficeSummary.DebtorCount), "OfficeDebtorCount", "n0", SummaryItemType.Sum).Summary[0].DisplayFormat = "{0:n0}";
        AddColumn(officeView, nameof(OfficeSummary.DisplayTotalDebt), "OfficeTotalDebt", "n2", SummaryItemType.Sum);
        AddColumn(officeView, nameof(OfficeSummary.DisplayAdvance), "CustomerAdvance", "n2", SummaryItemType.Sum);
        AddColumn(officeView, nameof(OfficeSummary.LegalCount), "OfficeLegalCount", "n0", SummaryItemType.Sum).Summary[0].DisplayFormat = "{0:n0}";
        AddColumn(officeView, nameof(OfficeSummary.SentCount), "OfficeSentCount", "n0", SummaryItemType.Sum).Summary[0].DisplayFormat = "{0:n0}";
        AddColumn(officeView, nameof(OfficeSummary.LastSentDate), "OfficeLastSentDate", "dd.MM.yyyy");
        officeView.DoubleClick += ShowCustomersForSelectedOffice;
        officeView.FocusedRowChanged += (_, _) => UpdateOfficeControls();
        officePager = new GridPager(officeGrid, "office") { ShowAll=true, Unit= "ofis" };

        return CreateTabLayout("Offices", CreateToolbar(officeRefresh, officeShowCustomers), officePager.Host);
    }

    private void AddCustomerDateColumns(GridView view)
    {
        AddColumn(view, nameof(SmsRecipient.LastPaymentDate), "CustomerLastPaymentDate", "dd.MM.yyyy");
        AddColumn(view, nameof(SmsRecipient.DueDate), "CustomerDueDate", "dd.MM.yyyy");
        AddColumn(view,nameof(SmsRecipient.FinanceUpdatedAt),"FinanceUpdatedAt","dd.MM.yyyy HH:mm");
        AddColumn(view,nameof(SmsRecipient.CaseStatus),"CollectionCaseStatus");
    }

    private Control CreateCustomersTab()
    {
        customerOffice.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        customerCategory.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        customerCategory.Properties.Items.AddRange(MessageCategory.All.ToArray());
        customerCategory.SelectedIndex = 0;
        customerCategory.SelectedIndexChanged += CustomerCategoryChanged;
        customerRequirePhone.Text = GetText("CustomerRequirePhone");
        customerRequirePhone.Properties.AutoWidth = true;
        customerRequirePhone.Checked = false;
        customerRequirePhone.Margin = new Padding(3, 7, 12, 3);
        ConfigureToolbarButton(customerList, "customerList", "DatabaseRead", "Contacts");
        ConfigureToolbarButton(customerPrepare, "customerPrepare", "DatabasePrepare", "NewSms");
        customerList.Click += async (_, _) => await LoadCustomersAsync();
        customerPrepare.Click += PrepareCustomerDraft;
        ConfigureToolbarButton(customerReminderSave, "customerReminderSave", "TemplateSave", "Ready");
        customerReminderSave.Click += async (_, _) => await SaveCustomerReminderAsync();

        ConfigureGrid(customerGrid, customerView, "customerGrid", checkBoxSelect: true);
        AddColumn(customerView, nameof(SmsRecipient.CustomerCode), "DatabaseCustomerCode", summary: SummaryItemType.Count);
        AddColumn(customerView, nameof(SmsRecipient.FullName), "DatabaseFullName").Width = 200;
        AddColumn(customerView, nameof(SmsRecipient.OfficeDescription), "DatabaseOffice").Width = 160;
        AddColumn(customerView, nameof(SmsRecipient.Phone), "DatabasePhone");
        AddColumn(customerView, nameof(SmsRecipient.PhoneCount), "CustomerPhoneCount", "n0").Width = 70;
        AddColumn(customerView, nameof(SmsRecipient.DisplayDebt), "DatabaseDebt", "n2", SummaryItemType.Sum);
        AddColumn(customerView, nameof(SmsRecipient.DisplayAdvance), "CustomerAdvance", "n2", SummaryItemType.Sum);
        AddColumn(customerView, nameof(SmsRecipient.OverdueAmount), "OverdueInstallmentAmount", "n2");
        AddColumn(customerView, nameof(SmsRecipient.OverdueCurrency), "FinanceCurrency");
        AddColumn(customerView, nameof(SmsRecipient.CampaignStatus), "CampaignStatus");
        customerGrid.AccessibleDescription = GetText("CampaignHelp");
        AddColumn(customerView, nameof(SmsRecipient.CaseStatus), "CustomerCaseStatus");
        AddCustomerDateColumns(customerView);
        AddColumn(customerView, nameof(SmsRecipient.DaysOverdue), "CustomerDaysOverdue", "n0").Width = 80;
        AddColumn(customerView, nameof(SmsRecipient.DueBucket), "CustomerDueBucket").Width = 140;
        AddColumn(customerView, nameof(SmsRecipient.LastSentDate), "OfficeLastSentDate", "dd.MM.yyyy");
        AddColumn(customerView, nameof(SmsRecipient.SentCount), "OfficeSentCount", "n0").Width = 80;
        AddColumn(customerView, nameof(SmsRecipient.LegalFollowUp), "CustomerLegal").Width = 80;
        AddColumn(customerView, nameof(SmsRecipient.BirthDate), "CustomerBirthDate", "dd.MM.yyyy");
        AddColumn(customerView, nameof(SmsRecipient.DaysToBirthday), "CustomerDaysToBirthday", "n0").Width = 90;
        AddColumn(customerView, nameof(SmsRecipient.OfficeCode), "DatabaseOfficeCode").Visible = false;
        customerView.RowStyle += CustomerRowStyle;
        Control search = Labeled("DatabaseSearch", customerSearch, 240);
        customerSearch.Name = "customerSearch";
        GridSearch customerSearchState = AttachGridSearch("Customers", customerSearch, customerView, MatchesCustomer, LoadCustomersAsync,
            () => { customerPreview.Text = ""; UpdateCustomerSample(); UpdateOfficeControls(); });
        customerPager = new GridPager(customerGrid, "customer") { ShowAll=true, Unit= "müşteri" };
        customerPager.PageRequested = number =>
        {
            if (officeBusy || connectedDatabase is null) return Task.CompletedTask;
            customerPageNumber = number;
            return LoadCustomersAsync();
        };
        customerPager.ExtraInfo = () => customerSearchState.Selection is { Count: > 0 } checkedRows ? $" · {checkedRows.Count:n0} seçili" : "";
        customerSearchState.Pager = customerPager;
        customerSearchState.ServerPaging = true;
        customerOffice.SelectedIndexChanged += (_, _) => ResetOfficeList("Customers", customerGrid);
        customerCategory.SelectedIndexChanged += (_, _) => ResetOfficeList("Customers", customerGrid);
        customerRequirePhone.CheckedChanged += (_, _) => ResetOfficeList("Customers", customerGrid);

        customerTemplate.Name = "customerTemplate";
        customerTemplate.Properties.MaxLength = 1000;
        customerTemplate.ToolTip = GetText("DatabaseTemplateHelp");
        customerTemplate.AccessibleName = GetText("DatabaseTemplate");
        customerTemplate.EditValueChanged += (_, _) =>
        {
            if (!templatePopulating) { customerTemplateEdited = true; customerPreview.Text = ""; }
            UpdateCustomerSample();
        };
        customerTemplateEditor = new SmsMessageEditor(customerTemplate, "customer") { Dock = DockStyle.Fill };
        customerTemplateEditor.Report = text => tabStatus["Customers"].Text = text;
        customerPreview.Name = "customerPreview";
        customerPreview.Properties.ReadOnly = true;
        customerPreview.Properties.ScrollBars = ScrollBars.Vertical;
        customerPreview.AccessibleName = GetText("DatabasePreview");

        // As in the SMS screens: the list uses the full height, the message panel keeps a fixed width on the right.
        customerPrepare.Margin = new Padding(3, 2, 3, 4);
        TableLayoutPanel draft = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(4, 0, 0, 0) };
        draft.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        draft.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
        draft.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        draft.Controls.Add(Section("customerTemplateSection", "DatabaseTemplate", [customerReminderSave, customerTemplateEditor]), 0, 0);
        draft.Controls.Add(Section("customerPreviewSection", "DatabasePreview", [customerPrepare, customerPreview]), 0, 1);
        Panel draftHost = new() { Dock = DockStyle.Fill, AutoScroll = true, AutoScrollMinSize = new Size(0, 400) };
        draftHost.Controls.Add(draft);
        SplitContainerControl split = new()
        {
            Dock = DockStyle.Fill, Horizontal = true, FixedPanel = SplitFixedPanel.Panel2, SplitterPosition = 480,
            MinimumSize = new Size(0, 300), Name = "customerSplit"
        };
        split.Panel1.Controls.Add(customerPager.Host);
        split.Panel2.Controls.Add(draftHost);

        return CreateTabLayout("Customers",
            CreateToolbar(search, Labeled("DatabaseOffice", customerOffice, 200), Labeled("CustomerCategory", customerCategory, 200),
                customerRequirePhone, customerList, CreateCustomerTools("Customers", customerGrid, customerView, customerCategory)),
            split);
    }

    /// <summary>
    /// Shows the template filled in for the first checked customer, or for a sample customer.
    /// </summary>
    private void UpdateCustomerSample()
    {
        if (customerTemplateEditor is null) return;
        string template = customerTemplate.Text ?? "";
        if (template.Trim().Length == 0)
        {
            customerTemplateEditor.ShowSample("");
            return;
        }
        SmsRecipient? first = gridSearches.TryGetValue("Customers", out GridSearch? search)
            ? SelectedRows<SmsRecipient>(search).FirstOrDefault() : null;
        try
        {
            string sample = SmsDraftService.Render(first ?? SampleRecipient, template);
            customerTemplateEditor.ShowSample(first is null ? IntegrationText.Format("SmsSampleWithExample", sample) : sample);
        }
        catch (ArgumentException)
        {
            customerTemplateEditor.ShowSample(GetText("SmsTemplateInvalid"), warning: true);
        }
    }

    /// <summary>
    /// A filter above the list changed: the rows on screen no longer apply, so they are read again shortly.
    /// </summary>
    private void ResetOfficeList(string key, GridControl grid)
    {
        if (!gridSearches.TryGetValue(key, out GridSearch? search)) return;
        if (search.Pager is { } pager) pager.Clear();
        else grid.DataSource = null;
        tabLoaded[key] = false;
        ResetSearchLoaded(search);
        search.Timer.Stop();
        if (connectedDatabase is not null) search.Timer.Start();
        UpdateOfficeControls();
    }

    private Control CreatePhoneBookTab()
    {
        phoneOffice.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        ConfigureToolbarButton(phoneList, "phoneList", "DatabaseRead", "Contacts");
        ConfigureToolbarButton(phoneExport, "phoneExport", "PhoneExport", "ImportContacts");
        phoneList.Click += async (_, _) => await LoadPhonesAsync();
        phoneExport.Click += ExportPhones;
        ConfigureGrid(phoneGrid, phoneView, "phoneGrid");
        AddColumn(phoneView, nameof(PhoneEntry.OfficeDescription), "DatabaseOffice").GroupIndex = 0;
        AddColumn(phoneView, nameof(PhoneEntry.OfficeCode), "DatabaseOfficeCode").Width = 80;
        AddColumn(phoneView, nameof(PhoneEntry.CustomerCode), "DatabaseCustomerCode");
        AddColumn(phoneView, nameof(PhoneEntry.FullName), "DatabaseFullName").Width = 220;
        AddColumn(phoneView, nameof(PhoneEntry.Description), "PhoneDescription").Width = 140;
        AddColumn(phoneView, nameof(PhoneEntry.Phone), "DatabasePhone", summary: SummaryItemType.Count);
        phoneView.GroupSummary.Add(SummaryItemType.Count, nameof(PhoneEntry.Phone), null, GetText("PhoneGroupCount"));
        phoneView.OptionsBehavior.AutoExpandAllGroups = true;
        Control search = Labeled("DatabaseSearch", phoneSearch, 280);
        phoneSearch.Name = "phoneSearch";
        GridSearch phoneSearchState = AttachGridSearch("PhoneBook", phoneSearch, phoneView, MatchesPhone, LoadPhonesAsync, UpdateOfficeControls);
        phonePager = new GridPager(phoneGrid, "phone") { ShowAll=true, Unit= "telefon" };
        phoneSearchState.Pager = phonePager;
        phoneOffice.SelectedIndexChanged += (_, _) => ResetOfficeList("PhoneBook", phoneGrid);

        return CreateTabLayout("PhoneBook",
            CreateToolbar(search, Labeled("DatabaseOffice", phoneOffice, 220), phoneList, phoneExport),
            phonePager.Host);
    }

    private Control CreateSentSmsTab()
    {
        sentOffice.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        sentOffice.Properties.NullText="Tüm ofisler";
        sentFrom.Properties.AllowNullInput = sentTo.Properties.AllowNullInput = DefaultBoolean.True;
        sentFrom.EditValue = DateTime.Today.AddDays(-30);
        sentTo.EditValue=DateTime.Today;
        ConfigureReportDate(sentFrom,"sentFrom");ConfigureReportDate(sentTo,"sentTo");
        Disposed+=(_,_)=>sentReportOperation?.Cancel();
        foreach(var date in new[]{sentFrom,sentTo})date.EditValueChanged+=(_,_)=>
        {sentReportOperation?.Cancel();tabLoaded["SentSms"]=false;tabStatus["SentSms"].Text="Tarih değişti. Listele ile uygulayın.";};
        sentSearch.Properties.MaxLength = 100;
        ConfigureToolbarButton(sentList, "sentList", "DatabaseRead", "SentMessages");
        ConfigureToolbarButton(sentClearFilter, "sentClearFilter", "SentClearFilter", "Ready");
        sentList.Click += async (_, _) => await LoadSentMessagesAsync();
        sentClearFilter.Click += (_, _) =>
        {
            sentDetailView.ActiveFilterCriteria = null;
            if (gridSearches.TryGetValue("SentSms", out GridSearch? sent))
            {
                sent.ExtraFilter = null;
                RefreshSearchRows(sent);
            }
            tabStatus["SentSms"].Text = IntegrationText.Format("SentDetailCount", sentPager.Rows<SentMessage>().Count);
        };

        ConfigureGrid(sentSummaryGrid, sentSummaryView, "sentSummaryGrid", allowGroup: false);
        sentSummaryView.OptionsView.ShowAutoFilterRow = false;
        sentSummaryView.OptionsFind.AlwaysVisible = false;
        AddColumn(sentSummaryView, nameof(SentMessageSummary.SentDate), "SentDate", "dd.MM.yyyy");
        AddColumn(sentSummaryView, nameof(SentMessageSummary.OfficeCode), "DatabaseOfficeCode").Width = 80;
        AddColumn(sentSummaryView, nameof(SentMessageSummary.OfficeDescription), "DatabaseOffice").Width = 220;
        AddColumn(sentSummaryView, nameof(SentMessageSummary.Count), "SentCount", "n0", SummaryItemType.Sum).Summary[0].DisplayFormat = "{0:n0}";
        sentSummaryView.RowClick += (_,_)=>SentSummaryRowChanged(null,null!);

        ConfigureGrid(sentDetailGrid, sentDetailView, "sentDetailGrid");
        AddColumn(sentDetailView, nameof(SentMessage.SentDate), "SentDate", "dd.MM.yyyy");
        AddColumn(sentDetailView, nameof(SentMessage.SentTime), "SentTime").Width = 80;
        AddColumn(sentDetailView, nameof(SentMessage.OfficeDescription), "DatabaseOffice").Width = 160;
        AddColumn(sentDetailView, nameof(SentMessage.CustomerCode), "DatabaseCustomerCode", summary: SummaryItemType.Count);
        AddColumn(sentDetailView, nameof(SentMessage.FullName), "DatabaseFullName").Width = 200;
        AddColumn(sentDetailView, nameof(SentMessage.Phone), "DatabasePhone");
        AddColumn(sentDetailView, nameof(SentMessage.Debt), "SentRecordedDebt", "n2", SummaryItemType.Sum);
        AddColumn(sentDetailView, nameof(SentMessage.ReferenceDate), "DatabaseReferenceDate", "dd.MM.yyyy");
        AddColumn(sentDetailView, nameof(SentMessage.DaysOverdue), "CustomerDaysOverdue", "n0").Width = 80;
        AddColumn(sentDetailView, nameof(SentMessage.Category), "CustomerCategory").Width = 150;
        AddColumn(sentDetailView, nameof(SentMessage.SentId), "SentId").Width = 140;
        AddColumn(sentDetailView, nameof(SentMessage.OfficeCode), "DatabaseOfficeCode").Visible = false;
        AddColumn(sentDetailView,nameof(SentMessage.Message),"DeliveryMessage");
        AddColumn(sentDetailView,nameof(SentMessage.RecordedAmount),"SentRecordedAmount","n2");
        AddColumn(sentDetailView,nameof(SentMessage.Currency),"FinanceCurrency");
        AddColumn(sentDetailView,nameof(SentMessage.SourceText),"DeliverySource");
        AddColumn(sentDetailView,nameof(SentMessage.Parts),"DeliveryParts");
        StyleReportGrid(sentDetailView);StyleReportGrid(sentSummaryView);
        ArrangeReportColumns(sentSummaryView,[("SentDate",105),("Count",75),("OfficeDescription",145)]);
        ArrangeReportColumns(sentDetailView,[("SentDate",150),("FullName",180),("Phone",130),("OfficeDescription",150),("SourceText",145),("RecordedAmount",110),("Currency",70),("Parts",70)]);
        sentDetailView.Columns[nameof(SentMessage.SentDate)].DisplayFormat.FormatString="dd.MM.yyyy HH:mm:ss";
        sentDetailView.CustomColumnDisplayText+=(_,e)=>{if(e.Column.FieldName==nameof(SentMessage.Phone))e.DisplayText=DeliveryReportRow.FormatPhone(e.Value?.ToString()??"");};
        sentDetailView.FocusedRowChanged+=(_,_)=>sentMessageDetail.Text=sentDetailView.GetFocusedRow() is SentMessage row
            ? row.Message+Environment.NewLine+Environment.NewLine+row.Detail+Environment.NewLine+$"Servis kayıt no: {row.SentId} · Cari: {row.CustomerCode} · Plan: {row.PlanName}":"Bir gönderim seçin.";
        GridSearch sentSearchState = AttachGridSearch("SentSms", sentSearch, sentDetailView,
            (row, query) => row is SentMessage message && query.Matches(
                $"{message.CustomerCode} {message.FullName} {message.OfficeDescription} {message.Message} {message.PlanName} {message.SourceText}", message.Phone), LoadSentMessagesAsync);
        sentPager = new GridPager(sentDetailGrid, "sentDetail") { ShowAll=true, Unit= "gönderim" };
        sentSearchState.Pager = sentPager;

        sentSearch.EditValueChanged+=(_,_)=>UpdateSentReportSummary();
        SplitContainerControl split = new() { Dock = DockStyle.Fill, Horizontal = true, SplitterPosition = 325, MinimumSize = new Size(0, 380) };
        split.Panel1.Controls.Add(sentSummaryGrid);
        split.Panel2.Controls.Add(sentPager.Host);
        Panel detailBody=new(){Dock=DockStyle.Fill};detailBody.Controls.Add(split);detailBody.Controls.Add(ReportDetail(sentMessageDetail,"Gönderilmiş mesaj ve servis kaydı"));split.BringToFront();

        var toolbar=CreateToolbar(Labeled("DatabaseOffice",sentOffice,200),Labeled("SentFrom",sentFrom,120),Labeled("SentTo",sentTo,120),
            Labeled("DatabaseSearch",sentSearch,220),sentList,sentClearFilter);
        sentFrom.Name="sentFrom";sentTo.Name="sentTo";
        sentOffice.SelectedIndexChanged+=(_,_)=>{if(!sentReportPopulating){sentReportOperation?.Cancel();tabLoaded["SentSms"]=false;}};
        return CreateTabLayout("SentSms",toolbar,detailBody);
    }

    private void OfficesButtonClick(object sender, ItemClickEventArgs e)
    {
        if (e.Item.Tag is string key)
        {
            ShowModule(key);
        }
    }

    private void ShowOffices(string pageKey)
    {
        Control page = officePages[pageKey];
        officesPanel.SuspendLayout();
        try
        {
            foreach (Control otherPage in officePages.Values)
            {
                if (otherPage != page) otherPage.Visible = false;
            }
            activeOfficePageKey = pageKey;
            ApplyOfficePageTexts(pageKey);
            // VisibleChanged loads data, so hide stale child pages before showing the parent.
            ActivateWorkspace(officesPanel);
            page.Visible = true;
            page.BringToFront();
            officesPanel.Visible = true;
            officesPanel.BringToFront();
        }
        finally
        {
            officesPanel.ResumeLayout(true);
        }
        if (pageKey is "NewSms" or "BulkSms")
        {
            _ = RefreshSmsProviderStatusAsync();
        }
    }

    private void HideOffices()
    {
        officeOperation?.Cancel();
        officesPanel.Visible = false;
    }

    private void ApplyOfficePageTexts(string key)
    {
        sectionTitle.Text = GetText(key);
        sectionDescription.Text = GetText(key + "Description");
        statusText.Caption = connectedDatabase is null ? GetText("DatabaseDisconnected") : GetText("DatabaseConnectedStatus");
    }

    private async void OfficePageVisibleChangedAsync(object? sender, EventArgs e)
    {
        if (sender is not Control { Visible: true, Tag: string key } page || IsDisposed)
        {
            return;
        }
        try
        {
            await EnsureTemplatesLoadedAsync();
            await officeOperationCompletion;
            if (!IsDisposed && page.Visible && activeOfficePageKey == key)
            {
                await AutoLoadCurrentPageAsync();
            }
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed && page.Visible)
            {
                tabStatus[key].Text = GetText("DatabaseCancelled");
            }
        }
    }

    // Loads only the menu's current screen, preserving data when navigating back.
    private async Task AutoLoadCurrentPageAsync()
    {
        if (!officesPanel.Visible || activeOfficePageKey is not string key || tabLoaded[key])
        {
            return;
        }
        if(key=="SentSms"){await LoadSentMessagesAsync();return;}
        if(connectedDatabase is null)return;
        switch (key)
        {
            case "Offices": await RefreshOfficesAsync(); break;
            case "NewSms": await LoadComposerCustomersAsync(singleSms); break;
            case "BulkSms": await LoadComposerCustomersAsync(bulkSms); break;
            case "Customers": await LoadCustomersAsync(); break;
            case "PhoneBook": await LoadPhonesAsync(); break;
            case "SentSms": await LoadSentMessagesAsync(); break;
        }
    }

    private void OnDatabaseConnected()
    {
        foreach (string tab in officePages.Keys.Where(key => key != "Templates"))
        {
            tabLoaded[tab] = false;
            tabStatus[tab].Text = GetText(connectedDatabase is null ? "OfficeConnectFirst" : "OfficeReady");
        }
        OfficeOption[] options = [new OfficeOption("", GetText("DatabaseAllOffices")),
            .. officeSummaries.Select(office => new OfficeOption(office.OfficeCode, office.OfficeDescription))];
        foreach (ComboBoxEdit combo in new[] { customerOffice, phoneOffice, sentOffice, singleSms.Office, bulkSms.Office })
        {
            combo.Properties.Items.Clear();
            combo.Properties.Items.AddRange(options);
            combo.SelectedIndex = 0;
        }
        string defaultOffice = connectedDatabase?.OfficeCode ?? "";
        if (defaultOffice.Length > 0)
        {
            int index = Array.FindIndex(options, option => option.Code == defaultOffice);
            if (index > 0)
            {
                customerOffice.SelectedIndex = phoneOffice.SelectedIndex = sentOffice.SelectedIndex
                    = singleSms.Office.SelectedIndex = bulkSms.Office.SelectedIndex = index;
            }
        }
        officePager.Bind(officeSummaries);
        tabLoaded["Offices"] = connectedDatabase is not null;
        ClearComposerCustomers(singleSms);
        ClearComposerCustomers(bulkSms);
        UpdateSmsProviderStatus();
        customerPager.Clear();
        customerPageNumber = 1;
        phonePager.Clear();
        sentSummaryGrid.DataSource = null;
        sentPager.Clear();
        if (gridSearches.TryGetValue("SentSms", out GridSearch? sent)) sent.ExtraFilter = null;
        customerPreview.Text = "";
        if (connectedDatabase is not null)
        {
            tabStatus["Offices"].Text = IntegrationText.Format("OfficeCount", officeSummaries.Count, officeSummaries.Sum(office => office.CustomerCount));
        }
        if (officesPanel.Visible && activeOfficePageKey is string key)
        {
            ApplyOfficePageTexts(key);
        }
        UpdateOfficeControls();
    }

    private async Task<bool> RunOfficeOperationAsync(string tabKey, Func<CancellationToken, Task> work)
    {
        if (officeBusy || IsDisposed)
        {
            return false;
        }
        if (connectedDatabase is null)
        {
            tabStatus[tabKey].Text = GetText("OfficeConnectFirst");
            return false;
        }
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(90));
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        officeOperationCompletion = completion.Task;
        officeOperation = cancellation;
        officeOperationKey = tabKey;
        officeOperationSuperseded = false;
        officeBusy = true;
        UpdateOfficeControls();
        tabStatus[tabKey].Text = GetText("IntegrationBusy");
        try
        {
            await work(cancellation.Token);
            return true;
        }
        catch (OperationCanceledException) { tabStatus[tabKey].Text = GetText("DatabaseCancelled"); }
        catch (SqlException exception) { tabStatus[tabKey].Text = IntegrationText.Format("DatabaseSqlError", exception.Number, FirstLine(exception.Message)); }
        catch (InvalidCastException) { tabStatus[tabKey].Text = GetText("DatabaseSchemaError"); }
        catch (FormatException) { tabStatus[tabKey].Text = GetText("DatabaseSchemaError"); }
        catch (OverflowException) { tabStatus[tabKey].Text = GetText("DatabaseSchemaError"); }
        catch (InvalidDataException exception) { tabStatus[tabKey].Text = exception.Message; }
        catch (ArgumentException exception) { tabStatus[tabKey].Text = exception.Message; }
        catch (InvalidOperationException) { tabStatus[tabKey].Text = GetText("DatabaseSchemaError"); }
        catch (IOException) { tabStatus[tabKey].Text = GetText("DatabaseStorageError"); }
        catch (UnauthorizedAccessException) { tabStatus[tabKey].Text = GetText("DatabaseStorageError"); }
        catch (CryptographicException) { tabStatus[tabKey].Text = GetText("IntegrationDecryptError"); }
        finally
        {
            if (officeOperation == cancellation)
            {
                officeOperation = null;
                officeOperationKey = null;
                // Stopped because the search text changed: a new search follows, so do not show "cancelled".
                if (officeOperationSuperseded && !IsDisposed) tabStatus[tabKey].Text = GetText("IntegrationBusy");
                officeOperationSuperseded = false;
            }
            officeBusy = false;
            try
            {
                if (!IsDisposed) UpdateOfficeControls();
            }
            finally
            {
                completion.TrySetResult();
            }
        }

        return false;
    }

    private static string SelectedOfficeCode(ComboBoxEdit combo) => (combo.SelectedItem as OfficeOption)?.Code ?? "";

    private async Task RefreshOfficesAsync()
    {
        DatabaseSettings? settings = connectedDatabase;
        await RunOfficeOperationAsync("Offices", async token =>
        {
            await repository.SynchronizeAsync(settings!,token,true);
            await repository.RefreshFinanceAsync(settings!,token,force:true);
            IReadOnlyList<OfficeSummary> offices = await repository.ReadOfficesAsync(settings!, token);
            if (IsDisposed || connectedDatabase != settings) return;
            officeSummaries = offices;
            OnDatabaseConnected();
        });
    }

    private void ShowCustomersForSelectedOffice(object? sender, EventArgs e)
    {
        if (officeView.GetFocusedRow() is not OfficeSummary office)
        {
            return;
        }
        int index = customerOffice.Properties.Items.Cast<OfficeOption>().ToList().FindIndex(option => option.Code == office.OfficeCode);
        customerOffice.SelectedIndex = Math.Max(index, 0);
        tabLoaded["Customers"] = false;
        ShowModule("Customers");
    }

    private void CustomerCategoryChanged(object? sender, EventArgs e)
    {
        if (customerCategory.SelectedItem is not MessageCategory category)
        {
            return;
        }
        string key = templates.ContainsKey(category.Key) ? category.Key : "AllCustomers";
        customerReminderSave.Visible = category.Kind is MessageCategoryKind.DueRange or MessageCategoryKind.Campaign;
        customerReminderSave.Text = category.Kind == MessageCategoryKind.Campaign ? "Seçilenlere otomatik planla…" : GetText("TemplateSave");
        if (!customerTemplateEdited || string.IsNullOrWhiteSpace(customerTemplate.Text) || category.Kind == MessageCategoryKind.Campaign)
        {
            templatePopulating = true;
            try
            {
                customerTemplate.Text = templates.TryGetValue(key, out string? template) ? template : MessageTemplateStore.DefaultFor(category);
                customerTemplateEdited = false;
            }
            finally
            {
                templatePopulating = false;
            }
        }
        customerPreview.Text = "";
    }

    private Task LoadCustomersAsync() => CustomerPageCompletion = LoadCustomersCoreAsync();

    /// <summary>
    /// Reads one page of the customer list from the database, so every customer can be reached page by page (the list
    /// is no longer cut at the first 2.000 rows).
    /// </summary>
    private async Task LoadCustomersCoreAsync()
    {
        DatabaseSettings? settings = connectedDatabase;
        GridSearch search = gridSearches["Customers"];
        await RunSearchLoadAsync(search, async (query, token) =>
        {
            if (settings is null) return;
            // A different search, office or category always starts from its first page.
            if (search.Loaded is null || !query.SameAs(search.Loaded)) customerPageNumber = 1;
            MessageCategory category = customerCategory.SelectedItem as MessageCategory ?? MessageCategory.All[0];
            bool excludeLegal = category.Key is not ("LegalOverdue" or "ExecutionOverdue");
            CustomerFilter filter = new(SelectedOfficeCode(customerOffice), query.Text, category, customerRequirePhone.Checked,
                screenSettings?.NebimDatabase ?? "", ExcludeLegal: excludeLegal, IncludeBlocked: true);
            CustomerPageRequest request = new(1, int.MaxValue);
            request.Validate();
            filter.Validate();
            customerPreview.Text = "";
            Task<CustomerPage> Read(CustomerPageRequest wanted) => CustomerPageReader?.Invoke(settings, filter, wanted, token)
                ?? repository.ReadCustomerPageAsync(settings, filter, wanted, token);
            CustomerPage page = await Read(request);
            if (page.Number > page.TotalPages)
                page = await Read(request with { Number = 1 }); // Rows may have been removed since the previous page.
            if (IsDisposed || connectedDatabase != settings || token.IsCancellationRequested) return;
            if (excludeLegal)
            {
                SmsRecipient[] allowed = page.Items.Where(BulkCustomerPolicy.Allows).ToArray();
                page = page with { Items = allowed, TotalCount = allowed.LongLength };
                search.Selection?.RemoveWhere(row => row is SmsRecipient customer && !BulkCustomerPolicy.Allows(customer));
            }
            // A checked customer seen again replaces the old copy (newer balance or phone), never adds a second one.
            if (search.Selection is { Count: > 0 } selection)
            {
                foreach (SmsRecipient row in page.Items)
                {
                    SmsRecipient[] previous = selection.OfType<SmsRecipient>()
                        .Where(old => old.CustomerCode == row.CustomerCode && old.OfficeCode == row.OfficeCode).ToArray();
                    if (previous.Length == 0) continue;
                    foreach (SmsRecipient old in previous) selection.Remove(old);
                    selection.Add(row);
                }
            }
            customerPageNumber = page.Number;
            customerPager.ShowServerPage(page.Items, page.Number, page.TotalCount);
            customerView.Columns[nameof(SmsRecipient.BirthDate)].Visible = category.Kind == MessageCategoryKind.Birthday;
            customerView.Columns[nameof(SmsRecipient.DaysToBirthday)].Visible = category.Kind == MessageCategoryKind.Birthday;
            SpreadsheetGridStyle.FitColumns(customerView);
            tabLoaded["Customers"] = true;
            MarkSearchLoaded(search, query, page.TotalPages == 1,
                $"{page.TotalCount:n0} müşteri ({category.Name}) · Tüm kayıtlar · "+(page.Items.Any(c=>!c.BalanceVerified)
                    ? "Finansal özetler arka planda yenileniyor."
                    : $"Gösterilen müşterilerin kalan taksit toplamı: {page.Items.Sum(customer=>customer.DisplayDebt):n2} TL. Tüm müşterilerin toplamı Ofisler ekranındadır."));
        });
    }

    private void CustomerRowStyle(object? sender, RowStyleEventArgs e)
    {
        if (customerView.GetRow(e.RowHandle) is not SmsRecipient customer || customer.Debt <= 0)
        {
            return;
        }
        if (customer.LegalFollowUp)
        {
            e.Appearance.ForeColor = Color.Gray;
        }
        else if (customer.DaysOverdue > 60)
        {
            e.Appearance.BackColor = Color.FromArgb(255, 228, 225);
        }
        else if (customer.DaysOverdue > 20)
        {
            e.Appearance.BackColor = Color.FromArgb(255, 244, 214);
        }
    }

    private void PrepareCustomerDraft(object? sender, EventArgs e)
    {
        try
        {
            SmsRecipient[] selected = [.. SelectedRows<SmsRecipient>(gridSearches["Customers"])];
            bool due = customerCategory.SelectedItem is MessageCategory { Kind: MessageCategoryKind.DueRange };
            SmsDraftBatch batch = SmsDraftService.Prepare(selected.Select(row=>row with { UseOverdueAmount = due }).ToArray(), customerTemplate.Text);
            customerPreview.Text = string.Join(Environment.NewLine + Environment.NewLine,
                batch.Messages.Select(message => $"{message.Phone}: {message.Text}"));
            tabStatus["Customers"].Text = IntegrationText.Format("DatabaseDraftSummary", batch.Messages.Count,
                batch.InvalidPhoneCount, batch.ConflictingPhoneCount);
        }
        catch (ArgumentException exception) { tabStatus["Customers"].Text = exception.Message; }
    }

    private async Task LoadPhonesAsync()
    {
        DatabaseSettings? settings = connectedDatabase;
        GridSearch search = gridSearches["PhoneBook"];
        await RunSearchLoadAsync(search, async (query, token) =>
        {
            Page<PhoneEntry> page = await repository.ReadPhonesAsync(settings!, SelectedOfficeCode(phoneOffice), query.Text, token);
            if (IsDisposed || connectedDatabase != settings || token.IsCancellationRequested) return;
            phonePager.Bind(page.Items);
            SpreadsheetGridStyle.FitColumns(phoneView);
            tabLoaded["PhoneBook"] = true;
            MarkSearchLoaded(search, query, !page.HasMore, IntegrationText.Format(page.HasMore ? "PhoneResultsLimited" : "PhoneResults",
                page.Items.Count, page.Items.Select(phone => phone.CustomerCode).Distinct(StringComparer.Ordinal).Count()));
        });
    }

    private void ExportPhones(object? sender, EventArgs e)
    {
        // Every page the search lets through, not only the open one.
        List<PhoneEntry> phones = phonePager.Rows<PhoneEntry>();
        if (phones.Count == 0)
        {
            tabStatus["PhoneBook"].Text = GetText("PhoneExportEmpty");
            return;
        }
        using SaveFileDialog dialog = new()
        {
            Title = GetText("PhoneExport"), Filter = GetText("PhoneExportFilter"),
            FileName = $"telefonlar_{SelectedOfficeCode(phoneOffice) switch { "" => "tum", string code => code }}_{DateTime.Today:yyyyMMdd}.csv"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        try
        {
            StringBuilder csv = new();
            csv.AppendLine(string.Join(';', GetText("DatabaseOfficeCode"), GetText("DatabaseOffice"), GetText("DatabaseCustomerCode"),
                GetText("DatabaseFullName"), GetText("PhoneDescription"), GetText("DatabasePhone")));
            foreach (PhoneEntry phone in phones)
            {
                csv.AppendLine(string.Join(';', Csv(phone.OfficeCode), Csv(phone.OfficeDescription), Csv(phone.CustomerCode),
                    Csv(phone.FullName), Csv(phone.Description), Csv(phone.Phone)));
            }
            File.WriteAllText(dialog.FileName, csv.ToString(), new UTF8Encoding(true));
            tabStatus["PhoneBook"].Text = IntegrationText.Format("PhoneExported", phones.Count, Path.GetFileName(dialog.FileName));
        }
        catch (IOException) { tabStatus["PhoneBook"].Text = GetText("DatabaseStorageError"); }
        catch (UnauthorizedAccessException) { tabStatus["PhoneBook"].Text = GetText("DatabaseStorageError"); }
    }

    // Prefix formula-like values so spreadsheet software treats exported cells as text.
    private static string Csv(string value)
    {
        string text = value.Replace("\r", " ").Replace("\n", " ");
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@')
        {
            text = "'" + text;
        }

        return text.Contains(';') || text.Contains('"') ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }

    private Task LoadSentMessagesAsync()=>SentReportCompletion=LoadSentReportCoreAsync();
    private async Task LoadSentReportCoreAsync()
    {
        if(IsDisposed)return;
        ReportDateRange range;
        try{range=ReadReportRange(sentFrom,sentTo);}catch(ArgumentException e){tabStatus["SentSms"].Text=e.Message;return;}
        sentReportOperation?.Cancel();using CancellationTokenSource cancellation=new(TimeSpan.FromSeconds(60));sentReportOperation=cancellation;
        sentReportBusy=true;sentList.Enabled=false;
        GridSearch search = gridSearches["SentSms"];
        try
        {
            SentMessageFilter filter = new(SelectedOfficeCode(sentOffice), "",range.From,range.To);
            Page<SentMessage> page = await repository.ReadSentMessagesAsync(connectedDatabase!,filter,cancellation.Token);
            if(IsDisposed||cancellation.IsCancellationRequested||sentReportOperation!=cancellation)return;
            sentDetailView.ActiveFilterCriteria = null;
            search.ExtraFilter = null;
            sentReportRange=range;sentReportRows=page.Items;
            string selectedOffice=SelectedOfficeCode(sentOffice);
            var options=sentOffice.Properties.Items.OfType<OfficeOption>().Concat(page.Items.Select(r=>new OfficeOption(r.OfficeCode,r.OfficeDescription)))
                .Prepend(new OfficeOption("","Tüm ofisler")).DistinctBy(o=>o.Code).ToArray();
            sentReportPopulating=true;
            try{sentOffice.Properties.Items.Clear();sentOffice.Properties.Items.AddRange(options);sentOffice.SelectedItem=options.FirstOrDefault(o=>o.Code==selectedOffice)??options[0];}
            finally{sentReportPopulating=false;}
            sentPager.Bind(page.Items);
            tabLoaded["SentSms"] = true;
            MarkSearchLoaded(search,SearchQuery.Empty,true,$"{range} · Gönderilmiş {page.Items.Count:n0} mesaj · Tarih: gönderim zamanı.");
            UpdateSentReportSummary();
        }
        catch(OperationCanceledException){if(sentReportOperation==cancellation)tabStatus["SentSms"].Text="İşlem iptal edildi; Listele ile güncel filtreleri uygulayın.";}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {if(!IsDisposed&&sentReportOperation==cancellation)tabStatus["SentSms"].Text="Gönderim kayıtları okunamadı: "+e.Message;}
        finally{if(sentReportOperation==cancellation){sentReportOperation=null;sentReportBusy=false;if(!IsDisposed)sentList.Enabled=true;}}
    }

    private void UpdateSentReportSummary()
    {
        var query=SearchQuery.Parse(sentSearch.Text);
        var rows=sentReportRows.Where(r=>query.Matches($"{r.CustomerCode} {r.FullName} {r.OfficeDescription} {r.Message} {r.PlanName} {r.SourceText}",r.Phone));
        sentSummaryGrid.DataSource=rows.GroupBy(r=>(r.OfficeCode,Day:r.SentDate?.Date))
            .Select(g=>new SentMessageSummary(g.Key.OfficeCode,g.First().OfficeDescription,g.Key.Day,g.Count())).OrderByDescending(r=>r.SentDate).ToList();
    }

    private void SentSummaryRowChanged(object? sender, DevExpress.XtraGrid.Views.Base.FocusedRowChangedEventArgs e)
    {
        if (sentSummaryView.GetFocusedRow() is not SentMessageSummary row || sentDetailGrid.DataSource is null
            || !gridSearches.TryGetValue("SentSms", out GridSearch? search))
        {
            return;
        }
        // The office/day picked in the summary filters every page of the details, together with the search.
        string office = row.OfficeCode;
        DateTime? day = row.SentDate?.Date;
        search.ExtraFilter = item => item is SentMessage message && message.OfficeCode == office
            && (day is null || message.SentDate?.Date == day);
        RefreshSearchRows(search);
        tabStatus["SentSms"].Text = IntegrationText.Format("SentDetailCount", sentPager.TotalCount);
    }

    private void UpdateOfficeControls()
    {
        bool ready = !officeBusy && connectedDatabase is not null;
        officeRefresh.Enabled = customerList.Enabled = phoneList.Enabled = ready;
        sentList.Enabled=!sentReportBusy;
        officeShowCustomers.Enabled = ready && officeView.GetFocusedRow() is OfficeSummary;
        customerPrepare.Enabled = !officeBusy && gridSearches.TryGetValue("Customers", out GridSearch? customers) && customers.Selection is { Count: > 0 };
        phoneExport.Enabled = !officeBusy && phoneView.DataRowCount > 0;
        sentClearFilter.Enabled = !officeBusy && sentDetailGrid.DataSource is not null;
        // The pagers are made with their screens; this also runs while the screens are being made.
        foreach (GridPager? pager in new[] { officePager, customerPager, phonePager, sentPager })
            if (pager is not null) pager.Busy = officeBusy;
        // The search boxes stay usable while a list loads, so typing is never interrupted.
        foreach (Control control in new Control[] { customerOffice, customerCategory, customerRequirePhone, phoneOffice, sentOffice, sentFrom, sentTo,
             })
        {
            control.Enabled = !officeBusy;
        }
        UpdateComposerControls(singleSms);
        UpdateComposerControls(bulkSms);
    }
}
