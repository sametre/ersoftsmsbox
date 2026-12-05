using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

internal sealed record FinanceDisplayRow(Guid Id, DateTime Time, string CustomerCode, string FullName, string OfficeCode,
    string Document, string Currency, decimal? Debit, decimal? Credit, decimal? Payment, string Kind,
    string Description, string State, string SmsState)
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
    private readonly SimpleButton customerMovements = new();
    private readonly GridControl financeGrid = new();
    private readonly GridView financeView = new();
    private GridPager financePager = null!;
    internal Task FinanceCompletion { get; private set; } = Task.CompletedTask;
    internal Func<DatabaseSettings, string, FinanceFilter, CancellationToken, Task<Page<AccountMovement>>>? FinanceMovementReader { get; set; }

    private Control CreateAccountMovementsTab()
    {
        financeOffice.Properties.TextEditStyle = financeKind.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        financeKind.Properties.Items.AddRange(new object[] { "Cari borç / alacak hareketleri", "Ödeme fişleri ve teşekkür durumu" });
        financeKind.SelectedIndex = 0;
        financeDatabase.Properties.MaxLength = 128;
        financeCustomer.Properties.MaxLength = 50;
        financeFrom.DateTime = DateTime.Today.AddDays(-30);
        financeTo.DateTime = DateTime.Today;
        ConfigureToolbarButton(financeList, "financeList", "DatabaseRead", "Contacts");
        ConfigureToolbarButton(financeThanks, "financeThanks", "ReceiptPlanButton", "NewSms");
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
        AddColumn(financeView, nameof(FinanceDisplayRow.Kind), "FinanceKind").Width = 170;
        AddColumn(financeView, nameof(FinanceDisplayRow.State), "FinanceState").Width = 270;
        AddColumn(financeView, nameof(FinanceDisplayRow.SmsState), "FinanceSmsState").Width = 230;
        AddColumn(financeView, nameof(FinanceDisplayRow.Description), "DeliveryDetail").Width = 260;
        AddColumn(financeView, nameof(FinanceDisplayRow.Id), "FinanceTransactionId").Width = 240;
        LabelControl note = new() { Text = GetText("FinanceNote"), AutoSizeMode = LabelAutoSizeMode.Vertical,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(3, 2, 3, 6) };
        financePager = new GridPager(financeGrid, "finance") { Unit = "hareket" };
        Control layout = CreateTabLayout("AccountMovements", note,
            CreateToolbar(Labeled("FinanceDatabase", financeDatabase, 170), Labeled("FinanceCustomer", financeCustomer, 140),
                Labeled("DatabaseOffice", financeOffice, 160), Labeled("FinanceKind", financeKind, 250)),
            CreateToolbar(Labeled("SentFrom", financeFrom, 120), Labeled("SentTo", financeTo, 120), financeList, financeThanks), financePager.Host);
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
        await RunOfficeOperationAsync("AccountMovements", async token =>
        {
            filter.Validate();
            Page<SmsRecipient> people = await ReadAutomaticCustomersAsync(database,
                new CustomerFilter("", "", MessageCategory.Find("AllCustomers"), false, ""), token);
            var names = people.Items.GroupBy(customer => customer.CustomerCode).ToDictionary(group => group.Key, group => group.First().FullName);
            List<FinanceDisplayRow> rows;
            bool more;
            int unreadable = 0;
            if (payments)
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
            foreach (string field in new[] { nameof(FinanceDisplayRow.Debit), nameof(FinanceDisplayRow.Credit), nameof(FinanceDisplayRow.Difference) }) financeView.Columns[field].Visible = !payments;
            financeView.Columns[nameof(FinanceDisplayRow.Payment)].Visible = financeView.Columns[nameof(FinanceDisplayRow.SmsState)].Visible = payments;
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
        financeKind.SelectedIndex = 0;
        ShowModule("AccountMovements");
    }
}
