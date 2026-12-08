using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

internal sealed record FinanceDisplayRow(Guid Id, DateTime Time, string CustomerCode, string FullName, string OfficeCode,
    string Document, string Currency, decimal? Debit, decimal? Credit, decimal? Payment, string Kind,
    string Description, string State, string SmsState, DateTime? DueDate = null, int? DaysOverdue = null,
    decimal? InstallmentAmount = null, decimal? CollectedAmount = null, decimal? OverdueAmount = null)
{
    public decimal? Difference => Debit - Credit;
}

public partial class Form1
{
    private readonly TextEdit financeDatabase = new();
    private readonly TextEdit financeCustomer = new();
    private readonly ComboBoxEdit financeOffice = new();
    private readonly ComboBoxEdit financeKind = new();
    private readonly DateEdit financeFrom = new();
    private readonly DateEdit financeTo = new();
    private readonly SimpleButton financeList = new();
    private readonly SimpleButton financeThanks = new();
    private readonly SimpleButton financeReminder = new();
    private readonly SimpleButton customerMovements = new();
    private readonly GridControl financeGrid = new();
    private readonly GridView financeView = new();
    private GridPager financePager = null!;
    internal Task FinanceCompletion { get; private set; } = Task.CompletedTask;
    internal Func<DatabaseSettings, string, FinanceFilter, CancellationToken, Task<Page<AccountMovement>>>? FinanceMovementReader { get; set; }
    internal Func<DatabaseSettings, string, FinanceFilter, CancellationToken, Task<Page<OverdueInstallment>>>? FinanceInstallmentReader { get; set; }

    private Control CreateAccountMovementsTab()
    {
        financeOffice.Properties.TextEditStyle = financeKind.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        financeKind.Properties.Items.AddRange(new object[] { "Cari borç / alacak hareketleri", "Ödeme fişleri ve teşekkür durumu", "Geciken taksitler — kalan tutar" });
        financeKind.SelectedIndex = 0;
        financeKind.SelectedIndexChanged += (_,_)=>
        {
            if (financeKind.SelectedIndex==2) { financeFrom.EditValue=null; financeTo.EditValue=null; }
        };
        financeDatabase.Properties.MaxLength = 128;
        financeCustomer.Properties.MaxLength = 50;
        financeFrom.DateTime = DateTime.Today.AddDays(-30);
        financeTo.DateTime = DateTime.Today;
        ConfigureToolbarButton(financeList, "financeList", "DatabaseRead", "Contacts");
        ConfigureToolbarButton(financeThanks, "financeThanks", "ReceiptPlanButton", "NewSms");
        ConfigureToolbarButton(financeReminder,"financeReminder","InstallmentReminderPlan","NewSms");
        financeReminder.Click += async (_,_)=>
        {
            string source=financeDatabase.Text.Trim();
            if(!BBSoftRepository.IsSafeIdentifier(source)) {tabStatus["AccountMovements"].Text="Nebim veritabanı adını girin.";return;}
            await EnsureTemplatesLoadedAsync();
            string text=templates.GetValueOrDefault("Overdue") ?? MessageTemplateStore.DefaultFor(MessageCategory.Find("Overdue"));
            await ShowBulkAutomationAsync(AutomaticSmsMode.Periodic,source,"Overdue",text,SelectedOfficeCode(financeOffice),PlanTemplates.CategoryPrefix+"Overdue");
        };
        financeList.Click += (_, _) => FinanceCompletion = LoadAccountMovementsAsync();
        financeThanks.Click += async (_, _) => await ShowBulkAutomationAsync(AutomaticSmsMode.PaymentThanks, financeDatabase.Text.Trim());
        ConfigureGrid(financeGrid, financeView, "financeGrid");
        AddColumn(financeView, nameof(FinanceDisplayRow.Time), "FinanceTime", "dd.MM.yyyy HH:mm:ss").Width = 145;
        AddColumn(financeView, nameof(FinanceDisplayRow.CustomerCode), "DatabaseCustomerCode");
        AddColumn(financeView, nameof(FinanceDisplayRow.FullName), "DatabaseFullName").Width = 180;
        AddColumn(financeView, nameof(FinanceDisplayRow.OfficeCode), "DatabaseOfficeCode");
        AddColumn(financeView, nameof(FinanceDisplayRow.Document), "ReceiptDocument").Width = 150;
        AddColumn(financeView, nameof(FinanceDisplayRow.Currency), "FinanceCurrency").Width = 80;
        AddColumn(financeView, nameof(FinanceDisplayRow.Debit), "FinanceDebit", "n2");
        AddColumn(financeView, nameof(FinanceDisplayRow.Credit), "FinanceCredit", "n2");
        AddColumn(financeView, nameof(FinanceDisplayRow.Difference), "FinanceDifference", "n2");
        AddColumn(financeView, nameof(FinanceDisplayRow.Payment), "ReceiptAmount", "n2");
        AddColumn(financeView, nameof(FinanceDisplayRow.DueDate), "CustomerDueDate", "dd.MM.yyyy");
        AddColumn(financeView, nameof(FinanceDisplayRow.DaysOverdue), "CustomerDaysOverdue", "n0");
        AddColumn(financeView, nameof(FinanceDisplayRow.InstallmentAmount), "InstallmentAmount", "n2");
        AddColumn(financeView, nameof(FinanceDisplayRow.CollectedAmount), "InstallmentCollected", "n2");
        AddColumn(financeView, nameof(FinanceDisplayRow.OverdueAmount), "OverdueInstallmentAmount", "n2");
        AddColumn(financeView, nameof(FinanceDisplayRow.Kind), "FinanceKind").Width = 170;
        AddColumn(financeView, nameof(FinanceDisplayRow.State), "FinanceState").Width = 270;
        AddColumn(financeView, nameof(FinanceDisplayRow.SmsState), "FinanceSmsState").Width = 230;
        AddColumn(financeView, nameof(FinanceDisplayRow.Description), "DeliveryDetail").Width = 260;
        AddColumn(financeView, nameof(FinanceDisplayRow.Id), "FinanceTransactionId").Width = 240;
        LabelControl note = new() { Text = GetText("FinanceNote"), AutoSizeMode = LabelAutoSizeMode.Vertical,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(3, 2, 3, 6) };
        financeKind.SelectedIndexChanged += (_,_)=>note.Text=financeKind.SelectedIndex==2
            ? "Geciken taksitler, vadesi geçmiş ödenmemiş tutarı gösterir; tarih aralığı vade tarihini süzer. Taksitten tamamlanmış tahsilatlar düşülür. Genel cari bakiye bu tutara eklenmez."
            :GetText("FinanceNote");
        financePager = new GridPager(financeGrid, "finance") { Unit = "hareket" };
        Control layout = CreateTabLayout("AccountMovements", note,
            CreateToolbar(Labeled("FinanceDatabase", financeDatabase, 170), Labeled("FinanceCustomer", financeCustomer, 140),
                Labeled("DatabaseOffice", financeOffice, 160), Labeled("FinanceKind", financeKind, 250)),
            CreateToolbar(Labeled("SentFrom", financeFrom, 120), Labeled("SentTo", financeTo, 120), financeList, financeThanks,financeReminder), financePager.Host);
        financeDatabase.Name = "financeDatabase";
        financeCustomer.Name = "financeCustomer";
        financeOffice.Name = "financeOffice";
        financeKind.Name = "financeKind";
        financeFrom.Name = "financeFrom";
        financeTo.Name = "financeTo";
        foreach (BaseEdit editor in new BaseEdit[] { financeDatabase, financeCustomer, financeOffice, financeKind, financeFrom, financeTo })
            editor.EditValueChanged += (_, _) => { financePager.Clear(); tabLoaded["AccountMovements"] = false; };
        return layout;
    }

    private async Task LoadAccountMovementsAsync()
    {
        if (connectedDatabase is not { } database) { tabStatus["AccountMovements"].Text = GetText("OfficeConnectFirst"); return; }
        string source = financeDatabase.Text.Trim();
        if (!BBSoftRepository.IsSafeIdentifier(source)) { tabStatus["AccountMovements"].Text = "Nebim veritabanı adını girin."; return; }
        FinanceFilter filter = new(financeFrom.EditValue as DateTime?, financeTo.EditValue as DateTime?, financeCustomer.Text.Trim(), SelectedOfficeCode(financeOffice));
        bool payments = financeKind.SelectedIndex == 1;
        bool installments = financeKind.SelectedIndex == 2;
        await RunOfficeOperationAsync("AccountMovements", async token =>
        {
            filter.Validate();
            Page<SmsRecipient> people = await ReadAutomaticCustomersAsync(database,
                new CustomerFilter("", "", MessageCategory.Find("AllCustomers"), false, ""), token);
            var names = people.Items.GroupBy(customer => customer.CustomerCode).ToDictionary(group => group.Key, group => group.First().FullName);
            List<FinanceDisplayRow> rows;
            bool more;
            int unreadable = 0;
            if (installments)
            {
                Page<OverdueInstallment> page = FinanceInstallmentReader is { } reader ? await reader(database,source,filter,token)
                    : await financeRepository.ReadOverdueInstallmentsAsync(database,source,filter,token);
                more = page.HasMore;
                rows = page.Items.Select(row=>new FinanceDisplayRow(row.Id,row.Time,row.CustomerCode,names.GetValueOrDefault(row.CustomerCode,""),row.OfficeCode,
                    row.Document,row.Currency,null,null,null,"Geciken taksit",row.Description,row.State,"",
                    row.DueDate,row.DaysOverdue,row.OriginalAmount,row.PaidAmount,row.RemainingAmount)).ToList();
            }
            else if (payments)
            {
                IReadOnlyList<PaymentReceipt> receipts = await ReadPaymentReceiptsAsync(database, source, filter, token);
                SmsLogReadResult history = await smsLogStore.ReadAsync(null, null, token);
                unreadable = history.UnreadableCount;
                string scope = AutomationDatabaseScope(database with { Database = source });
                var sms = history.Entries.Where(entry => entry.Scope == scope && entry.PaymentEventId.Length > 0)
                    .GroupBy(entry => entry.PaymentEventId).ToDictionary(group => group.Key, group => group.OrderByDescending(entry => entry.Time).First());
                more = receipts.Count > BBSoftRepository.PageSize;
                rows = receipts.OrderByDescending(receipt => receipt.Created).ThenBy(receipt => receipt.Id).Take(BBSoftRepository.PageSize).Select(receipt => new FinanceDisplayRow(receipt.Id, receipt.Time, receipt.CustomerCode,
                    names.GetValueOrDefault(receipt.CustomerCode, ""), receipt.OfficeCode,
                    receipt.DocumentNumber.Length > 0 ? receipt.DocumentNumber : receipt.PaymentNumber, receipt.Currency,
                    null, null, receipt.Amount, receipt.PaymentTypes, receipt.Description,
                    receipt.CanThank ? "Tamamlanmış tahsilat" : receipt.ExclusionReason,
                    sms.TryGetValue(receipt.EventKey(source), out SmsLogEntry? entry) ? entry.Status switch
                    {
                        SmsLogStatus.Sent => "Teşekkür gönderildi (servis onayı)",
                        SmsLogStatus.Unknown => "Sonuç belirsiz; otomatik tekrar yok",
                        SmsLogStatus.Failed => "Gönderim reddedildi / başarısız",
                        _ => entry.Detail
                    } : receipt.CanThank ? "Teşekkür kaydı yok; plan kapsamını kontrol edin" : "Teşekkür gönderilmez")).ToList();
            }
            else
            {
                Page<AccountMovement> result = FinanceMovementReader is { } read ? await read(database, source, filter, token)
                    : await financeRepository.ReadMovementsAsync(database, source, filter, token);
                more = result.HasMore;
                rows = result.Items.Select(row => new FinanceDisplayRow(row.Id, row.Time, row.CustomerCode, names.GetValueOrDefault(row.CustomerCode, ""),
                    row.OfficeCode, row.DocumentNumber, row.Currency, row.Debit, row.Credit, null, row.ApplicationCode,
                    row.Description, row.CurrencyState, "")).ToList();
            }
            if (IsDisposed || token.IsCancellationRequested || connectedDatabase != database) return;
            financePager.Bind(rows);
            foreach (string field in new[] { nameof(FinanceDisplayRow.Debit), nameof(FinanceDisplayRow.Credit), nameof(FinanceDisplayRow.Difference) }) financeView.Columns[field].Visible = !payments && !installments;
            foreach (string field in new[] { nameof(FinanceDisplayRow.DueDate),nameof(FinanceDisplayRow.DaysOverdue),nameof(FinanceDisplayRow.InstallmentAmount),nameof(FinanceDisplayRow.CollectedAmount),nameof(FinanceDisplayRow.OverdueAmount) }) financeView.Columns[field].Visible = installments;
            financeView.Columns[nameof(FinanceDisplayRow.Payment)].Visible = financeView.Columns[nameof(FinanceDisplayRow.SmsState)].Visible = payments;
            string[] order=installments
                ? [nameof(FinanceDisplayRow.CustomerCode),nameof(FinanceDisplayRow.FullName),nameof(FinanceDisplayRow.DueDate),nameof(FinanceDisplayRow.DaysOverdue),nameof(FinanceDisplayRow.Currency),nameof(FinanceDisplayRow.InstallmentAmount),nameof(FinanceDisplayRow.CollectedAmount),nameof(FinanceDisplayRow.OverdueAmount),nameof(FinanceDisplayRow.State),nameof(FinanceDisplayRow.OfficeCode),nameof(FinanceDisplayRow.Document),nameof(FinanceDisplayRow.Description),nameof(FinanceDisplayRow.Id),nameof(FinanceDisplayRow.Time)]
                : [nameof(FinanceDisplayRow.Time),nameof(FinanceDisplayRow.CustomerCode),nameof(FinanceDisplayRow.FullName),nameof(FinanceDisplayRow.OfficeCode),nameof(FinanceDisplayRow.Document),nameof(FinanceDisplayRow.Currency),nameof(FinanceDisplayRow.Debit),nameof(FinanceDisplayRow.Credit),nameof(FinanceDisplayRow.Difference),nameof(FinanceDisplayRow.Payment),nameof(FinanceDisplayRow.Kind),nameof(FinanceDisplayRow.State),nameof(FinanceDisplayRow.SmsState),nameof(FinanceDisplayRow.Description),nameof(FinanceDisplayRow.Id)];
            int visibleIndex=0;
            foreach(string field in order) if(financeView.Columns[field].Visible) financeView.Columns[field].VisibleIndex=visibleIndex++;
            tabLoaded["AccountMovements"] = true;
            tabStatus["AccountMovements"].Text = $"{rows.Count:n0} kayıt · Kaynak: {source}" + (more ? " · İlk 2.000 kayıt gösteriliyor; tarih/cari filtresini daraltın." : "")
                + (unreadable > 0 ? $" · {unreadable} SMS kaydı okunamadı; gönderim durumları eksik olabilir." : "");
        });
    }

    private void ShowCustomerMovements()
    {
        if (customerView.GetFocusedRow() is not SmsRecipient customer) { tabStatus["Customers"].Text = "Cari hareketlerini görmek için bir müşteri seçin."; return; }
        financeCustomer.Text = customer.CustomerCode;
        financeOffice.SelectedIndex = 0;
        financeKind.SelectedIndex = 2;
        ShowModule("AccountMovements");
    }
}
