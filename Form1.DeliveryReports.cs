using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DevExpress.Data;
using DevExpress.Utils;
using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Base;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

/// <summary>
/// Grid row of the delivery report: one send attempt and, if it was retried, the latest retry's outcome.
/// </summary>
internal sealed class DeliveryReportRow(SmsLogEntry entry, SmsLogEntry? retry)
{
    public SmsLogEntry Entry { get; } = entry;
    public SmsLogEntry? Retry { get; } = retry;
    public SmsLogEntry Result => SmsLogStore.Settled(Retry ?? Entry);
    public DateTime Time => Result.Time;
    public SmsLogStatus Status => Result.ReportStatus;
    public string StatusText => AutomaticSmsPlanner.IsAutomatic(Result.Source) && Result.RetryOf is null && Status == SmsLogStatus.Sent
        ? IntegrationText.Get("SmsAutomaticSent") : Result.StatusText;
    public string DeliveryText => Result.DeliveryText;
    public DateTimeOffset? DeliveredAt => Result.DeliveredAt;
    public string ProviderMessageId => Result.ProviderMessageId;
    public string FullName => Result.FullName;
    public string CustomerCode => Result.CustomerCode;
    public string Phone => FormatPhone(Result.Phone);
    public string OfficeDescription => Result.OfficeDescription;
    public string Message => Result.Message;
    public int Parts => Result.Source == "WhatsApp" ? 0 : SmsTextInfo.Analyze(Result.Message).Parts;
    private bool LegacyDue => Result.OverdueAmount is null && MessageCategory.All.Any(category=>category.Key==Result.CategoryKey && category.Kind==MessageCategoryKind.DueRange);
    public string Detail => (Retry is null ? Result.Detail : Result.Detail + " · İlk deneme: " + Entry.StatusText + " — " + Entry.Detail)
        + (LegacyDue && Status is SmsLogStatus.Failed or SmsLogStatus.NotSent ? " · Güncel geciken taksit tutarıyla mesajı yeniden hazırlayın." : "");
    public string Provider => Result.Provider;
    public int Attempt => Result.Attempt;
    public string RetryText => Retry is null ? "" : $"{Retry.StatusText} ({Retry.Time:dd.MM.yyyy HH:mm})";
    public string SourceText => IntegrationText.Get(Result.Source switch { "WhatsApp" => "DeliveryWhatsApp", "AutomaticDue" => "DeliveryAutomatic", "AutomaticBulk" => "DeliveryAutomaticBulk", "AutomaticPayment" => "DeliveryAutomaticPayment", "AutomaticReceipt" => "DeliveryReceiptThanks", "Test" => "DeliveryTest", _ => "DeliveryManual" });
    public decimal? PaymentAmount => Result.PaymentAmount;
    public string PaymentCurrency => Result.PaymentCurrency;
    public string PaymentDocument => Result.PaymentDocument;
    public decimal? OverdueAmount => Result.OverdueAmount;
    public string OverdueCurrency => Result.OverdueCurrency;
    public string PlanName => Result.PlanName;
    public string Category => Result.CategoryKey.Length == 0 ? "" : MessageCategory.All.FirstOrDefault(category => category.Key == Result.CategoryKey)?.Name ?? Result.CategoryKey;
    public string ScheduleWindow => Result.ScheduleWindow;
    public string BatchId => Result.BatchId;

    /// <summary>
    /// A row can be resent when it failed or was stopped before sending, and it has not been retried yet.
    /// </summary>
    public bool CanRetry => !LegacyDue && Result.Retryable && Status is SmsLogStatus.Failed or SmsLogStatus.NotSent && Result.Phone.Length > 0;

    internal static string FormatPhone(string phone)
        => phone.Length == 12 && phone.StartsWith("90", StringComparison.Ordinal)
            ? $"0{phone[2..5]} {phone[5..8]} {phone[8..10]} {phone[10..]}" : phone;
}

/// <summary>
/// A status choice of the delivery report filter.
/// </summary>
internal sealed record DeliveryStatusFilter(string Text, SmsLogStatus[] Statuses)
{
    public override string ToString() => Text;
}

public partial class Form1
{
    private readonly PanelControl deliveryPanel = new();
    private readonly DateEdit deliveryFrom = new();
    private readonly DateEdit deliveryTo = new();
    private readonly ComboBoxEdit deliveryStatus = new();
    private readonly ComboBoxEdit deliveryService = new(){Name="deliveryService"};
    private readonly TextEdit deliverySearch = new();
    private readonly SimpleButton deliveryList = new();
    private readonly SimpleButton deliveryRetry = new();
    private readonly SimpleButton deliveryMarkSent = new();
    private readonly SimpleButton deliveryStop = new();
    private readonly SimpleButton deliveryExport = new();
    private readonly SimpleButton deliveryPauseAutomatic = new();
    private readonly GridControl deliveryGrid = new();
    private readonly GridView deliveryView = new();
    private readonly LabelControl deliveryResult = new();
    private readonly LabelControl deliveryAutomaticStatus = new();
    private readonly GridControl deliveryRunsGrid = new();
    private readonly GridView deliveryRunsView = new();
    private readonly LabelControl deliveryTotalTile = new();
    private readonly LabelControl deliverySentTile = new();
    private readonly LabelControl deliveryFailedTile = new();
    private readonly LabelControl deliveryUnknownTile = new();
    private readonly LabelControl deliveryNotSentTile = new();
    private List<DeliveryReportRow> deliveryRows = [];
    private GridPager deliveryPager = null!;
    private GridPager deliveryRunsPager = null!;
    private CancellationTokenSource? deliveryOperation;
    private bool deliveryLoaded;
    private bool deliveryBusy;
    private readonly DevExpress.XtraTab.XtraTabControl deliveryTabs=new(){Dock=DockStyle.Fill,Name="deliveryTabs"};
    private readonly MemoEdit deliveryDetail=new(){Name="deliveryDetail"};
    private List<ReminderRun> deliveryRuns=[];
    private IReadOnlyList<SmsLogEntry> deliveryReportHistory=[];
    private ReportDateRange deliveryRange=new(null,null);

    internal Task DeliveryReportCompletion { get; private set; } = Task.CompletedTask;

    private static readonly Color SentBack = Color.FromArgb(226, 245, 228);
    private static readonly Color SentFore = Color.FromArgb(27, 94, 32);
    private static readonly Color FailedBack = Color.FromArgb(253, 228, 226);
    private static readonly Color FailedFore = Color.FromArgb(183, 28, 28);
    private static readonly Color UnknownBack = Color.FromArgb(255, 243, 205);
    private static readonly Color UnknownFore = Color.FromArgb(133, 77, 14);
    private static readonly Color NotSentBack = Color.FromArgb(236, 238, 241);
    private static readonly Color NotSentFore = Color.FromArgb(66, 72, 82);

    private PanelControl CreateDeliveryReportsPanel()
    {
        deliveryPanel.Name = "deliveryReportsPanel";
        deliveryPanel.Dock = DockStyle.Fill;
        deliveryPanel.BorderStyle = BorderStyles.NoBorder;
        deliveryPanel.Visible = false;
        deliveryPanel.AccessibleName = GetText("DeliveryReports");
        deliveryPanel.AccessibleDescription = GetText("DeliveryReportsDescription");
        Disposed += (_, _) => deliveryOperation?.Cancel();

        deliveryFrom.Properties.AllowNullInput = deliveryTo.Properties.AllowNullInput = DefaultBoolean.True;
        deliveryFrom.EditValue = ReminderPlanner.Now.Date.AddDays(-29);
        deliveryTo.EditValue = ReminderPlanner.Now.Date;
        ConfigureReportDate(deliveryFrom,"deliveryFrom");ConfigureReportDate(deliveryTo,"deliveryTo");
        deliveryStatus.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        deliveryStatus.Properties.Items.AddRange(new object[]
        {
            new DeliveryStatusFilter(GetText("DeliveryFilterAll"),
                [SmsLogStatus.Sent, SmsLogStatus.Failed, SmsLogStatus.Unknown, SmsLogStatus.NotSent,SmsLogStatus.Pending]),
            new DeliveryStatusFilter(GetText("DeliveryFilterSent"), [SmsLogStatus.Sent]),
            new DeliveryStatusFilter(GetText("DeliveryFilterNotDelivered"),
                [SmsLogStatus.Failed, SmsLogStatus.Unknown, SmsLogStatus.NotSent,SmsLogStatus.Pending]),
            new DeliveryStatusFilter(GetText("DeliveryFilterFailed"), [SmsLogStatus.Failed]),
            new DeliveryStatusFilter(GetText("DeliveryFilterUnknown"), [SmsLogStatus.Unknown]),
            new DeliveryStatusFilter(GetText("DeliveryFilterNotSent"), [SmsLogStatus.NotSent]),
            new DeliveryStatusFilter(GetText("DeliveryTilePending"), [SmsLogStatus.Pending])
        });
        deliveryStatus.SelectedIndex = 0;
        deliveryService.Properties.TextEditStyle=TextEditStyles.DisableTextEditor;
        deliveryService.Properties.Items.AddRange(new[]{"Netgsm SMS","Tüm servisler","Eski SMS servisleri","WhatsApp"});
        deliveryService.SelectedIndex=apiSettingsProvider is NetGsmProvider?0:1;
        deliveryService.SelectedIndexChanged+=(_,_)=>BindDeliveryRows();
        deliverySearch.Properties.MaxLength = 100;
        deliverySearch.Properties.NullValuePrompt = GetText("DeliverySearchPrompt");
        ConfigureUnifiedReportFilters();
        ConfigureToolbarButton(deliveryList, "deliveryList", "DatabaseRead", "DeliveryReports");
        ConfigureToolbarButton(deliveryRetry, "deliveryRetry", "DeliveryRetry", "NewSms");
        ConfigureToolbarButton(deliveryMarkSent, "deliveryMarkSent", "DeliveryMarkSent", "SentSms");
        ConfigureToolbarButton(deliveryStop, "deliveryStop", "SmsStop", "Exit");
        ConfigureToolbarButton(deliveryExport, "deliveryExport", "DeliveryExport", "ImportContacts");
        ConfigureToolbarButton(deliveryPauseAutomatic, "deliveryPauseAutomatic", "ReminderPause", "Exit");
        deliveryPauseAutomatic.Click += async (_, _) =>
        {
            deliveryPauseAutomatic.Enabled = false;
            try
            {
                await reminderStore.UpdateAsync(settings=>settings with { Enabled = false,PaymentThanksEnabled=false });
                reminderOperation?.Cancel();
                SetReminderStatus(GetText("ReminderDisabled"));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            { SetReminderStatus(GetText("ReminderSettingsSaveError")); }
            finally { if (!IsDisposed) deliveryPauseAutomatic.Enabled = true; }
        };
        deliveryList.Click += (_, _) => DeliveryReportCompletion = LoadDeliveryReportAsync();
        deliveryRetry.Click += (_, _) => DeliveryReportCompletion = RetryDeliveryAsync();
        deliveryMarkSent.Click += (_, _) => DeliveryReportCompletion = MarkDeliveredAsync();
        deliveryStop.Click += (_, _) => smsSendOperation?.Cancel();
        deliveryExport.Click += ExportDeliveryReport;
        // Status and text filters apply to the loaded rows immediately; dates require reading the log again.
        deliveryStatus.SelectedIndexChanged += (_, _) => BindDeliveryRows();
        deliverySearch.EditValueChanged += (_, _) => BindDeliveryRows();
        deliveryFrom.EditValueChanged += (_, _) => DeliveryDatesChanged();
        deliveryTo.EditValueChanged += (_, _) => DeliveryDatesChanged();
        deliveryFrom.TextChanged += (_, _) => DeliveryDatesChanged();
        deliveryTo.TextChanged += (_, _) => DeliveryDatesChanged();

        SimpleButton portal=new(){Name="deliveryNetGsmPortal",Text="Netgsm portalını aç",AutoSize=true};
        portal.Click+=(_,_)=>
        {
            try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://portal.netgsm.com.tr/webportal/smsislemleri/raporlar/"){UseShellExecute=true});}
            catch(Exception error) when(error is System.ComponentModel.Win32Exception or InvalidOperationException)
            {deliveryResult.Text="Netgsm portalı tarayıcıda açılamadı.";}
        };
        FlowLayoutPanel filters = CreateToolbar(Labeled("DatabaseOffice",deliveryOffice,200),Labeled("ReportPeriod",deliveryDatePreset,160),Labeled("SentFrom", deliveryFrom, 145), Labeled("SentTo", deliveryTo, 145),
            Labeled("DeliveryProvider",deliveryService,175),Labeled("DeliveryStatus", deliveryStatus, 210), Labeled("DatabaseSearch", deliverySearch, 200),
            deliveryList, deliveryExport,deliveryReset,deliveryActionsButton,portal);
        deliveryOffice.Name="deliveryOffice";deliveryDatePreset.Name="deliveryDatePreset";
        deliveryFrom.Name = "deliveryFrom";
        deliveryTo.Name = "deliveryTo";
        deliveryStatus.Name = "deliveryStatus";
        deliveryService.Name="deliveryService";
        deliverySearch.Name = "deliverySearch";

        TableLayoutPanel tiles = new()
        {
            Name = "deliveryTiles", Height=58,ColumnCount=5,RowCount=1,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 6, 0, 6)
        };
        for(int column=0;column<5;column++)tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,20));
        ConfigureDeliveryTile(deliveryTotalTile, "deliveryTotalTile", Color.FromArgb(227, 235, 250), Color.FromArgb(21, 67, 150), 0);
        ConfigureDeliveryTile(deliverySentTile, "deliverySentTile", SentBack, SentFore, 1);
        ConfigureDeliveryTile(deliveryFailedTile, "deliveryFailedTile", FailedBack, FailedFore, 3);
        ConfigureDeliveryTile(deliveryUnknownTile, "deliveryUnknownTile", UnknownBack, UnknownFore, 4);
        ConfigureDeliveryTile(deliveryNotSentTile, "deliveryNotSentTile", NotSentBack, NotSentFore, 5);
        tiles.Controls.AddRange([deliveryTotalTile, deliverySentTile, deliveryFailedTile, deliveryUnknownTile, deliveryNotSentTile]);

        ConfigureGrid(deliveryGrid, deliveryView, "deliveryGrid", checkBoxSelect: true);
        deliveryGrid.AccessibleName = GetText("DeliveryReports");
        AddColumn(deliveryView, nameof(DeliveryReportRow.Time), "DeliveryTime", "dd.MM.yyyy HH:mm:ss").Width = 140;
        AddColumn(deliveryView, nameof(DeliveryReportRow.SourceText), "DeliverySource").Width = 130;
        AddColumn(deliveryView, nameof(DeliveryReportRow.PlanName), "AutomaticPlanName").Width = 180;
        AddColumn(deliveryView, nameof(DeliveryReportRow.PaymentAmount), "ReceiptAmount", "n2").Width = 120;
        AddColumn(deliveryView, nameof(DeliveryReportRow.OverdueAmount), "OverdueInstallmentAmount", "n2").Width=140;
        AddColumn(deliveryView, nameof(DeliveryReportRow.OverdueCurrency), "FinanceCurrency").Width=85;
        AddColumn(deliveryView, nameof(DeliveryReportRow.PaymentCurrency), "FinanceCurrency").Width = 90;
        AddColumn(deliveryView, nameof(DeliveryReportRow.PaymentDocument), "ReceiptDocument").Width = 150;
        AddColumn(deliveryView, nameof(DeliveryReportRow.Category), "CustomerCategory").Width = 150;
        AddColumn(deliveryView, nameof(DeliveryReportRow.ScheduleWindow), "DeliveryWindow").Width = 190;
        AddColumn(deliveryView, nameof(DeliveryReportRow.BatchId), "DeliveryBatchId").Width = 180;
        AddColumn(deliveryView, nameof(DeliveryReportRow.StatusText), "DeliveryStatus", summary: SummaryItemType.Count).Width = 130;
        AddColumn(deliveryView, nameof(DeliveryReportRow.DeliveryText), "DeliveryConfirmation").Width = 150;
        AddColumn(deliveryView, nameof(DeliveryReportRow.DeliveredAt), "DeliveryDeliveredAt","dd.MM.yyyy HH:mm:ss").Width = 180;
        AddColumn(deliveryView, nameof(DeliveryReportRow.ProviderMessageId), "DeliveryMessageId").Width = 120;
        AddColumn(deliveryView, nameof(DeliveryReportRow.FullName), "DatabaseFullName").Width = 180;
        AddColumn(deliveryView, nameof(DeliveryReportRow.Phone), "DatabasePhone").Width = 120;
        AddColumn(deliveryView, nameof(DeliveryReportRow.CustomerCode), "DatabaseCustomerCode");
        AddColumn(deliveryView, nameof(DeliveryReportRow.OfficeDescription), "DatabaseOffice").Width = 150;
        AddColumn(deliveryView, nameof(DeliveryReportRow.Message), "DeliveryMessage").Width = 320;
        AddColumn(deliveryView, nameof(DeliveryReportRow.Parts), "DeliveryParts", "n0", SummaryItemType.Sum).Width = 70;
        deliveryView.Columns[nameof(DeliveryReportRow.Parts)].Summary[0].DisplayFormat = "{0:n0}";
        AddColumn(deliveryView, nameof(DeliveryReportRow.Detail), "DeliveryDetail").Width = 280;
        AddColumn(deliveryView, nameof(DeliveryReportRow.RetryText), "DeliveryRetryStatus").Width = 170;
        AddColumn(deliveryView, nameof(DeliveryReportRow.Attempt), "DeliveryAttempt", "n0").Width = 70;
        AddColumn(deliveryView, nameof(DeliveryReportRow.Provider), "DeliveryProvider").Width = 100;
        deliveryView.RowCellStyle += DeliveryRowCellStyle;
        deliveryView.SelectionChanged += (_, _) => UpdateSmsSendControls();

        deliveryResult.Name = "deliveryResult";
        deliveryResult.AutoSizeMode = LabelAutoSizeMode.Vertical;
        deliveryResult.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        deliveryResult.Margin = new Padding(3, 6, 3, 3);
        deliveryResult.Text = GetText("DeliveryIdle");

        ConfigureGrid(deliveryRunsGrid, deliveryRunsView, "deliveryRunsGrid");
        AddColumn(deliveryRunsView, nameof(ReminderRun.Started), "ReminderRunStarted", "dd.MM.yyyy HH:mm:ss").Width = 150;
        AddColumn(deliveryRunsView, nameof(ReminderRun.Finished), "ReminderRunEnded", "dd.MM.yyyy HH:mm:ss").Width = 150;
        AddColumn(deliveryRunsView, nameof(ReminderRun.Window), "DeliveryWindow").Width = 190;
        AddColumn(deliveryRunsView, nameof(ReminderRun.PlanName), "AutomaticPlanName").Width = 180;
        AddColumn(deliveryRunsView, nameof(ReminderRun.Status), "DeliveryStatus").Width = 150;
        AddColumn(deliveryRunsView, nameof(ReminderRun.Eligible), "ReminderRunEligible", "n0");
        AddColumn(deliveryRunsView, nameof(ReminderRun.Scanned), "ReminderRunScanned", "n0");
        AddColumn(deliveryRunsView, nameof(ReminderRun.Excluded), "ReminderRunExcluded", "n0");
        AddColumn(deliveryRunsView, nameof(ReminderRun.Sent), "DeliveryTileSent", "n0");
        AddColumn(deliveryRunsView, nameof(ReminderRun.Pending), "DeliveryTilePending", "n0");
        AddColumn(deliveryRunsView, nameof(ReminderRun.Failed), "DeliveryTileFailed", "n0");
        AddColumn(deliveryRunsView, nameof(ReminderRun.Unknown), "DeliveryTileUnknown", "n0");
        AddColumn(deliveryRunsView, nameof(ReminderRun.NotSent), "DeliveryTileNotSent", "n0");
        AddColumn(deliveryRunsView, nameof(ReminderRun.Detail), "DeliveryDetail").Width = 420;
        StyleReportGrid(deliveryView);StyleReportGrid(deliveryRunsView);
        ArrangeReportColumns(deliveryView,[("Time",180),("Provider",185),("StatusText",175),("DeliveryText",245),("DeliveredAt",180),("FullName",220),("CustomerCode",140),("Phone",155),("OfficeDescription",210),
            ("SourceText",180),("PaymentAmount",165),("PaymentCurrency",110),("OverdueAmount",170),("OverdueCurrency",110),("Message",440),("Detail",400),("PlanName",220),("PaymentDocument",200),("ProviderMessageId",190),("Parts",110)]);
        ArrangeReportColumns(deliveryRunsView,[("Started",155),("PlanName",190),("Status",165),("Sent",95),("Pending",150),("Failed",95),("Unknown",100),("NotSent",100),("Scanned",110),("Eligible",110),("Excluded",110)]);
        foreach(var column in new[]{("Sent","Gönderildi"),("Failed","Başarısız"),("Unknown","Belirsiz"),("NotSent","Gönderilmedi"),("Scanned","Kontrol"),("Eligible","Planlanan"),("Excluded","Kapsam dışı")})
            deliveryRunsView.Columns[column.Item1].Caption=column.Item2;
        deliveryRunsView.RowCellStyle+=(_,e)=>
        {
            if(e.Column.FieldName!=nameof(ReminderRun.Status)||deliveryRunsView.GetRow(e.RowHandle) is not ReminderRun row)return;
            e.Appearance.ForeColor=row.Failed>0?FailedFore:row.Unknown>0?UnknownFore:row.Sent>0?SentFore:NotSentFore;e.Appearance.FontStyleDelta=FontStyle.Bold;
        };
        deliveryView.FocusedRowChanged+=(_,_)=>ShowDeliveryDetail();deliveryRunsView.FocusedRowChanged+=(_,_)=>ShowDeliveryDetail();
        DevExpress.XtraTab.XtraTabControl tabs=deliveryTabs;
        tabs.SelectedPageChanged+=(_,_)=>{BindDeliveryRows();ShowDeliveryDetail();};
        DevExpress.XtraTab.XtraTabPage messages = new() { Text = GetText("DeliveryMessagesTab") };
        DevExpress.XtraTab.XtraTabPage runs = new() { Text = GetText("DeliveryRunsTab") };
        deliveryPager = new GridPager(deliveryGrid, "delivery") { ShowAll=true, Unit= "SMS" };
        // Retry, mark and export work on the checked rows, or on every page the filters let through.
        deliveryPager.ExtraInfo = () => deliveryView.SelectedRowsCount > 0 ? $" · bu sayfada {deliveryView.SelectedRowsCount:n0} seçili" : "";
        deliveryRunsPager = new GridPager(deliveryRunsGrid, "deliveryRuns") { ShowAll=true, Unit= "çalışma" };
        Panel reportBody=new(){Dock=DockStyle.Fill};reportBody.Controls.Add(tabs);reportBody.Controls.Add(ReportDetail(deliveryDetail,"Seçili kaydın mesajı ve sonucu"));tabs.BringToFront();
        messages.Controls.Add(deliveryPager.Host);runs.Controls.Add(deliveryRunsPager.Host);
        DevExpress.XtraTab.XtraTabPage offices=new(){Text="Ofis özeti"};offices.Controls.Add(CreateOfficeReportTab());
        tabs.TabPages.AddRange([messages,runs,offices]);
        deliveryPager.PageShown+=(_,_)=>
        {
            var filtered=VisibleDeliveryRows();deliveryOfficesPager.Bind(BuildOfficeMessageReport(filtered));
            if(deliveryTabs.SelectedTabPageIndex!=1)UpdateDeliveryTiles(filtered);
        };
        FlowLayoutPanel actions=CreateToolbar(deliveryRetry,deliveryMarkSent,deliveryStop,deliveryPauseAutomatic);
        actions.Dock=DockStyle.Bottom;actions.Visible=false;reportBody.Controls.Add(actions);
        if(deliveryGrid.ContextMenuStrip is {} menu)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Başarısız mesajları yeniden gönder",null,(_,_)=>DeliveryReportCompletion=RetryDeliveryAsync());
            menu.Items.Add("Telefona ulaştığını onayla",null,(_,_)=>DeliveryReportCompletion=MarkDeliveredAsync());
            menu.Items.Add("Excel'e aktar",null,(_,_)=>ExportUnifiedExcel());
        }
        deliveryAutomaticStatus.Name = "deliveryAutomaticStatus";
        deliveryAutomaticStatus.AutoSizeMode = LabelAutoSizeMode.Vertical;
        deliveryAutomaticStatus.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        deliveryAutomaticStatus.Text = reminderStatus.Length == 0 ? GetText("ReminderDisabled") : reminderStatus;
        deliveryAutomaticStatus.Visible=false;

        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(8) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        LabelControl note = new()
        {
            Text = "Tarih ve ofis filtreleri tüm kayıtlara uygulanır. Mesajın tamamı ve servis yanıtı için bir satır seçin.", AutoSizeMode = LabelAutoSizeMode.Vertical,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(3, 0, 3, 6)
        };
        note.Visible=false;
        Control[] rows = [filters, tiles, deliveryAutomaticStatus, note, reportBody, deliveryResult];
        for (int index = 0; index < rows.Length; index++)
        {
            bool fill = rows[index] == reportBody;
            layout.RowStyles.Add(new RowStyle(fill ? SizeType.Percent : SizeType.AutoSize, fill ? 100 : 0));
            layout.Controls.Add(rows[index], 0, index);
        }
        deliveryPanel.Controls.Add(layout);
        UpdateDeliveryTiles([]);
        UpdateSmsSendControls();

        return deliveryPanel;
    }

    private void ConfigureDeliveryTile(LabelControl tile, string name, Color back, Color fore, int filterIndex)
    {
        tile.Name = name;
        tile.AutoSizeMode = LabelAutoSizeMode.None;
        tile.Size = new Size(176, 58);
        tile.Dock=DockStyle.Fill;
        tile.Margin = new Padding(3, 3, 9, 3);
        tile.Padding = new Padding(10, 4, 10, 4);
        tile.Appearance.BackColor = back;
        tile.Appearance.ForeColor = fore;
        tile.Appearance.FontSizeDelta = 1;
        tile.Appearance.Options.UseBackColor = tile.Appearance.Options.UseForeColor = true;
        tile.Appearance.TextOptions.VAlignment = VertAlignment.Center;
        tile.Appearance.TextOptions.WordWrap = WordWrap.Wrap;
        tile.Cursor = Cursors.Hand;
        tile.Click += (_, _) => deliveryStatus.SelectedIndex = filterIndex;
    }

    private void ShowDeliveryReports()
    {
        SelectRibbonPage("ReportsPage");
        ActivateWorkspace(deliveryPanel);
        sectionTitle.Text = GetText("DeliveryReports");
        sectionDescription.Text = GetText("DeliveryReportsDescription");
        statusText.Caption = GetText("DeliveryReports");
        quickActions.Visible = false;
        if (!deliveryLoaded && !deliveryBusy)
            DeliveryReportCompletion = LoadDeliveryReportAsync();
        paymentTrackingPanel.Visible=true;
    }

    private void HideDeliveryReports()
    {
        deliveryOperation?.Cancel();
        deliveryPanel.Visible = false;
    }

    private async Task LoadDeliveryReportAsync()
    {
        if (IsDisposed) return;
        deliveryOperation?.Cancel();
        ReportDateRange range;
        try{range=ReadReportRange(deliveryFrom,deliveryTo);}catch(ArgumentException e){deliveryResult.Text=e.Message;return;}
        deliveryOperation?.Cancel();
        using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(60));
        deliveryOperation = cancellation;
        deliveryBusy = true;
        UpdateSmsSendControls();
        deliveryResult.Text = GetText("IntegrationBusy");
        try
        {
            await RefreshNetGsmDeliveryAsync();
            // Resolve retry chains before applying dates: the effective attempt decides the message's date.
            var history=await repository.ReadReportEntriesAsync(cancellation.Token);
            var threads=SmsHistory.Threads(history);
            var runs=await reminderRuns.ReadAsync(range.From,range.To,cancellation.Token);
            if (IsDisposed || cancellation.IsCancellationRequested || deliveryOperation!=cancellation) return;
            deliveryRange=range;
            deliveryReportHistory=history;
            deliveryRuns=AutomaticRunReport.Reconcile(runs,history).ToList();
            deliveryRows=threads.Select(thread=>new DeliveryReportRow(thread.Original,thread.Result.Id==thread.Original.Id?null:thread.Result))
                .Where(row=>range.Includes(row.Time)).OrderByDescending(row=>row.Time).ToList();
            RefreshReportOfficeChoices();
            deliveryLoaded = true;
            BindDeliveryRows();
            if(deliveryTabs.SelectedTabPageIndex==3)PaymentTrackingCompletion=LoadPaymentTrackingAsync();
            if (repository.ReportUnreadableCount > 0)
                deliveryResult.Text += Environment.NewLine + IntegrationText.Format("DeliveryUnreadable", repository.ReportUnreadableCount);
            if(netGsmDeliveryError.Length>0)deliveryResult.Text+=Environment.NewLine+netGsmDeliveryError;
        }
        catch (OperationCanceledException) { if(deliveryOperation==cancellation)SetDeliveryMessage("Filtre değişti veya işlem iptal edildi. Listele ile yeniden okuyun."); }
        catch (IOException) { if(deliveryOperation==cancellation)SetDeliveryMessage(GetText("IntegrationStorageError")); }
        catch (UnauthorizedAccessException) { if(deliveryOperation==cancellation)SetDeliveryMessage(GetText("IntegrationStorageError")); }
        catch (CryptographicException) { if(deliveryOperation==cancellation)SetDeliveryMessage(GetText("IntegrationDecryptError")); }
        finally
        {
            if (deliveryOperation == cancellation)
            {deliveryOperation = null;deliveryBusy = false;if (!IsDisposed) UpdateSmsSendControls();}
        }
    }

    private void SetDeliveryMessage(string text)
    {
        if (!IsDisposed) deliveryResult.Text = text;
    }

    private void BindDeliveryRows()
    {
        deliveryActionsButton.Enabled=deliveryTabs.SelectedTabPageIndex==0;
        bool runTab=deliveryTabs.SelectedTabPageIndex==1;
        deliverySearch.Properties.NullValuePrompt=runTab?"Plan adı, durum veya açıklama":GetText("DeliverySearchPrompt");
        if(deliverySearch.Parent is FlowLayoutPanel pair&&pair.Controls.OfType<LabelControl>().FirstOrDefault() is {} label)
            label.Text=runTab?"Ara (plan / durum)":GetText("DatabaseSearch");
        SmsLogStatus[] statuses = (deliveryStatus.SelectedItem as DeliveryStatusFilter)?.Statuses
            ?? [SmsLogStatus.Sent, SmsLogStatus.Failed, SmsLogStatus.Unknown, SmsLogStatus.NotSent,SmsLogStatus.Pending];
        SearchQuery search = SearchQuery.Parse(deliverySearch.Text);
        List<DeliveryReportRow> visible = deliveryRows.Where(row => MatchesDeliveryService(row.Result)&&statuses.Contains(row.Status)
            && (SelectedOfficeCode(deliveryOffice).Length==0||row.Result.OfficeCode==SelectedOfficeCode(deliveryOffice))
            && search.Matches($"{row.FullName} {row.CustomerCode} {row.Message} {row.OfficeDescription} {row.PaymentDocument} {row.SourceText} {row.PlanName} {row.Detail}", row.Result.Phone)).ToList();
        deliveryPager.Bind(visible);
        visible=VisibleDeliveryRows();
        deliveryView.ClearSelection();
        deliveryOfficesPager.Bind(BuildOfficeMessageReport(visible));
        var scopedRuns=SelectedOfficeCode(deliveryOffice).Length==0?deliveryRuns:RunsForOffice(SelectedOfficeCode(deliveryOffice));
        if(deliveryService.SelectedIndex!=1)
            scopedRuns=scopedRuns.Where(run=>deliveryReportHistory.Any(entry=>MatchesDeliveryService(entry)
                &&((run.AttemptIds??[]).Contains(entry.Id)||!run.AttemptsTracked&&entry.Time>=run.Started&&entry.Time<=run.Finished&&entry.PlanId==run.PlanId))).ToList();
        var runs=scopedRuns.Where(run=>search.Matches(run.PlanName+" "+run.Status+" "+run.Detail,""))
            .Where(run=>statuses.Length==5||statuses.Contains(SmsLogStatus.Pending)&&run.Pending>0||statuses.Contains(SmsLogStatus.Sent)&&run.Sent>0||statuses.Contains(SmsLogStatus.Failed)&&run.Failed>0
                ||statuses.Contains(SmsLogStatus.Unknown)&&run.Unknown>0||statuses.Contains(SmsLogStatus.NotSent)&&run.NotSent>0).ToList();
        deliveryRunsPager.Bind(runs);
        if(deliveryTabs.SelectedTabPageIndex==1)
        {
            deliveryTotalTile.Text=$"Çalışma{Environment.NewLine}{runs.Count:n0}";
            deliverySentTile.Text=$"Gönderilen SMS{Environment.NewLine}{runs.Sum(r=>r.Sent):n0}";
            deliveryFailedTile.Text=$"Başarısız SMS{Environment.NewLine}{runs.Sum(r=>r.Failed):n0}";
            deliveryUnknownTile.Text=$"Bekleyen / belirsiz SMS{Environment.NewLine}{runs.Sum(r=>r.Unknown+r.Pending):n0}";
            deliveryNotSentTile.Text=$"Gönderilmeyen SMS{Environment.NewLine}{runs.Sum(r=>r.NotSent):n0}";
            deliveryResult.Text=$"{deliveryRange} · {runs.Count:n0} otomatik çalışma · Tarih: çalışma başlangıcı · Ayrıntılar seçili satırın altında.";
        }
        else
        {
            UpdateDeliveryTiles(visible);
            deliveryResult.Text=$"{deliveryRange} · {deliveryService.Text} · {visible.Count:n0} / {deliveryRows.Count:n0} SMS · Tarih: son sonuçlanan deneme · Tekrar gönderilebilir: {visible.Count(r=>r.CanRetry):n0}";
        }
        ShowDeliveryDetail();
        if(deliveryTabs.SelectedTabPageIndex==3)BindPaymentTrackingRows();
        UpdateSmsSendControls();
    }

    private void UpdateDeliveryTiles(IReadOnlyCollection<DeliveryReportRow> rows)
    {
        static string Tile(string caption, int count) => caption + Environment.NewLine + count.ToString("n0", CultureInfo.CurrentCulture);
        deliveryTotalTile.Text = Tile(GetText("DeliveryTileTotal"), rows.Count);
        deliverySentTile.Text = Tile(GetText("DeliveryTileSent"), rows.Count(row => row.Status == SmsLogStatus.Sent));
        deliveryFailedTile.Text = Tile(GetText("DeliveryTileFailed"), rows.Count(row => row.Status == SmsLogStatus.Failed));
        deliveryUnknownTile.Text = Tile("Bekleyen / belirsiz", rows.Count(row => row.Status is SmsLogStatus.Unknown or SmsLogStatus.Pending));
        deliveryNotSentTile.Text = Tile(GetText("DeliveryTileNotSent"), rows.Count(row => row.Status == SmsLogStatus.NotSent));
    }

    private bool MatchesDeliveryService(SmsLogEntry entry)=>deliveryService.SelectedIndex switch
    {
        0=>entry.IsNetGsmSms,
        2=>!entry.IsNetGsmSms&&entry.Source!="WhatsApp",
        3=>entry.Source=="WhatsApp",
        _=>true
    };

    private void DeliveryRowCellStyle(object sender, RowCellStyleEventArgs e)
    {
        if (e.Column.FieldName != nameof(DeliveryReportRow.StatusText) || deliveryView.GetRow(e.RowHandle) is not DeliveryReportRow row)
            return;
        (Color back, Color fore) = row.Status switch
        {
            SmsLogStatus.Sent => (SentBack, SentFore),
            SmsLogStatus.Failed => (FailedBack, FailedFore),
            SmsLogStatus.Unknown or SmsLogStatus.Pending => (UnknownBack, UnknownFore),
            _ => (NotSentBack, NotSentFore)
        };
        e.Appearance.BackColor = back;
        e.Appearance.ForeColor = fore;
        e.Appearance.FontStyleDelta = FontStyle.Bold;
    }

    /// <summary>The rows the status and search filters let through, on every page.</summary>
    private List<DeliveryReportRow> VisibleDeliveryRows() => deliveryPager.Rows<DeliveryReportRow>();

    private async Task RetryDeliveryAsync()
    {
        if (smsSending || deliveryBusy || IsDisposed) return;
        List<DeliveryReportRow> selected = deliveryView.GetSelectedRows().Where(handle => handle >= 0)
            .Select(handle => deliveryView.GetRow(handle)).OfType<DeliveryReportRow>().ToList();
        List<DeliveryReportRow> candidates = (selected.Count > 0 ? selected : VisibleDeliveryRows())
            .Where(row => row.CanRetry).ToList();
        if (candidates.Count == 0)
        {
            deliveryResult.Text = GetText("DeliveryRetryNothing");
            return;
        }
        if (candidates.Count > SmsSendService.MaxBatchSize)
        {
            deliveryResult.Text = IntegrationText.Format("DeliveryRetryLimit", SmsSendService.MaxBatchSize);
            return;
        }
        List<SmsOutgoing> outgoing = candidates.Select(row => new SmsOutgoing(row.Result.CustomerCode, row.Result.FullName,
            row.Result.OfficeCode, row.Result.OfficeDescription, row.Result.Phone, row.Result.Message, row.Result.Id,
            row.Result.Attempt + 1, Source:row.Result.Source, CategoryKey: row.Entry.CategoryKey, ScheduleWindow: row.Entry.ScheduleWindow,
            Scope: row.Entry.Scope, PlanId: row.Entry.PlanId, PlanName: row.Entry.PlanName,
            BalanceAtSend: row.Entry.BalanceAtSend, PaymentDateAtSend: row.Entry.PaymentDateAtSend,
            PaymentEventId: row.Entry.PaymentEventId, PaymentAmount: row.Entry.PaymentAmount, PaymentCurrency: row.Entry.PaymentCurrency,
            PaymentDocument: row.Entry.PaymentDocument, PaymentSourceDatabase: row.Entry.PaymentSourceDatabase,
            OverdueAmount:row.Result.OverdueAmount,OverdueCurrency:row.Result.OverdueCurrency)).ToList();
        SmsSendSummary? summary = await RunSmsSendAsync(outgoing, [], GetText("DeliveryRetry"), SetDeliveryMessage);
        if (summary is not null && !IsDisposed)
        {
            string done = deliveryResult.Text;
            deliveryLoaded = false;
            await LoadDeliveryReportAsync();
            if (!IsDisposed) deliveryResult.Text = done + Environment.NewLine + deliveryResult.Text;
        }
    }

    /// <summary>
    /// Records that the selected uncertain messages did reach the customer. The log stays append-only:
    /// a corrected copy with the same ID is added, and reading keeps the last state of each ID.
    /// </summary>
    private async Task MarkDeliveredAsync()
    {
        if (smsSending || deliveryBusy || IsDisposed) return;
        List<DeliveryReportRow> selected = deliveryView.GetSelectedRows().Where(handle => handle >= 0)
            .Select(handle => deliveryView.GetRow(handle)).OfType<DeliveryReportRow>()
            .Where(row => row.Status is SmsLogStatus.Unknown or SmsLogStatus.Failed).ToList();
        if (selected.Count == 0)
        {
            deliveryResult.Text = GetText("DeliveryMarkSentNothing");
            return;
        }
        if (!ConfirmSms(IntegrationText.Format("DeliveryMarkSentConfirm", selected.Count), GetText("DeliveryMarkSent"))) return;
        string note = IntegrationText.Format("DeliveryMarkedSentNote", DateTime.Now);
        SmsLogEntry[] corrected = selected.Select(row => row.Result with
        {
            Status = SmsLogStatus.Sent,DeliveryState=SmsDeliveryState.Delivered, Retryable = false, Detail = note + " " + row.Result.Detail
        }).ToArray();
        deliveryBusy = true;
        UpdateSmsSendControls();
        string synchronizationWarning="";
        try
        {
            await smsLogStore.AppendAsync(corrected);
            if(connectedDatabase is {} database && screenSettings is {} source && Data.ErSoftDatabaseSetup.IsTarget(database.Database))
            {
                string scope=AutomationDatabaseScope(database with{Database=source.SourceDatabase});
                await paymentQueue.ReconcileConfirmedAsync(database,scope,corrected,CancellationToken.None);
            }
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            synchronizationWarning="Onay gönderim geçmişine kaydedildi; ödeme kuyruğu bağlantısı yenilendiğinde tekrar eşitlenecek.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            deliveryResult.Text = GetText("IntegrationStorageError");
            return;
        }
        finally
        {
            deliveryBusy = false;
            if (!IsDisposed) UpdateSmsSendControls();
        }
        if (IsDisposed) return;
        deliveryLoaded = false;
        await LoadDeliveryReportAsync();
        if (!IsDisposed) deliveryResult.Text = IntegrationText.Format("DeliveryMarkedSentDone", corrected.Length)
            + Environment.NewLine + deliveryResult.Text+(synchronizationWarning.Length>0 ? Environment.NewLine+synchronizationWarning : "");
    }

    private void ExportDeliveryReport(object? sender, EventArgs e) => ExportUnifiedExcel();

    private void ExportAutomaticRuns()
    {
        List<ReminderRun> rows = deliveryRunsPager.Rows<ReminderRun>();
        if (rows.Count == 0) { deliveryResult.Text = GetText("DeliveryEmpty"); return; }
        using SaveFileDialog dialog = new()
        {
            Title = GetText("DeliveryExport"), Filter = GetText("PhoneExportFilter"),
            FileName = $"otomatik_gonderim_raporu_{ReminderPlanner.Now:yyyyMMdd}.csv"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            StringBuilder csv = new();
            csv.AppendLine(string.Join(';', new[] { "ReminderRunStarted", "ReminderRunEnded", "DeliveryWindow", "DeliveryStatus",
                "ReminderRunScanned", "ReminderRunEligible", "ReminderRunExcluded", "DeliveryTileSent", "DeliveryTileFailed",
                "DeliveryTileUnknown", "DeliveryTileNotSent", "DeliveryDetail", "AutomaticPlanName" }.Select(key => Csv(GetText(key)))));
            foreach (ReminderRun row in rows)
                csv.AppendLine(string.Join(';', new[] { row.Started.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture),
                    row.Finished.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture), row.Window, row.Status,
                    row.Scanned.ToString(CultureInfo.InvariantCulture), row.Eligible.ToString(CultureInfo.InvariantCulture),
                    row.Excluded.ToString(CultureInfo.InvariantCulture), row.Sent.ToString(CultureInfo.InvariantCulture),
                    row.Failed.ToString(CultureInfo.InvariantCulture), row.Unknown.ToString(CultureInfo.InvariantCulture),
                    row.NotSent.ToString(CultureInfo.InvariantCulture), row.Detail, row.PlanName }.Select(Csv)));
            File.WriteAllText(dialog.FileName, csv.ToString(), new UTF8Encoding(true));
            deliveryResult.Text = IntegrationText.Format("PhoneExported", rows.Count, Path.GetFileName(dialog.FileName));
        }
        catch (IOException) { deliveryResult.Text = GetText("DatabaseStorageError"); }
        catch (UnauthorizedAccessException) { deliveryResult.Text = GetText("DatabaseStorageError"); }
    }
}
