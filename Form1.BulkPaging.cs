using DevExpress.XtraEditors;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    internal Func<DatabaseSettings, CustomerFilter, CustomerPageRequest, CancellationToken, Task<CustomerPage>>? BulkPageReader { get; set; }
    internal Task BulkPageCompletion { get; private set; } = Task.CompletedTask;

    private Control CreateBulkPager()
    {
        bulkSms.PageInfo.Name = "BulkSmsPageInfo";
        bulkSms.PageInfo.AutoSizeMode = LabelAutoSizeMode.Default;
        bulkSms.PageInfo.Margin = new Padding(6, 8, 3, 6);
        bulkSms.PageInfo.ToolTip = "Tüm kayıtlar tek listede yüklenir. Avukat ve icra takibindeki müşteriler bu listeye alınmaz.";
        FlowLayoutPanel summary = CreateToolbar(bulkSms.PageInfo);
        summary.Name = "BulkSmsPager";
        summary.Dock = DockStyle.Bottom;
        UpdateBulkPager();
        return summary;
    }

    private void ResetBulkPager()
    {
        bulkSms.PageNumber = 1;
        bulkSms.LoadedPage = null;
        UpdateBulkPager();
    }

    private void UpdateBulkPager()
    {
        GridSearch? search = gridSearches.GetValueOrDefault(bulkSms.Key);
        CustomerPage? page = bulkSms.LoadedPage;
        bulkSms.PageInfo.Text = page is null ? "Liste henüz yüklenmedi."
            : $"{page.TotalCount:n0} müşteri · Tüm müşteriler · {search?.Selection?.Count ?? 0:n0} seçili · Avukat/icra takibindekiler hariç";
    }

    private Task LoadBulkPageAsync() => BulkPageCompletion = LoadBulkPageCoreAsync();

    private async Task LoadBulkPageCoreAsync()
    {
        DatabaseSettings? settings = connectedDatabase;
        GridSearch search = gridSearches[bulkSms.Key];
        await RunSearchLoadAsync(search, async (query, token) =>
        {
            if (settings is null) return;
            CustomerPageRequest request = new(1, int.MaxValue);
            CustomerFilter filter = new(SelectedOfficeCode(bulkSms.Office), query.Text,
                bulkSms.Category.SelectedItem as MessageCategory ?? MessageCategory.All[0], false,
                screenSettings?.NebimDatabase ?? "", ExcludeLegal: true);
            filter.Validate();
            CustomerPage page = await (BulkPageReader?.Invoke(settings, filter, request, token)
                ?? repository.ReadCustomerPageAsync(settings, filter, request, token));
            if (IsDisposed || token.IsCancellationRequested || connectedDatabase != settings || !query.SameAs(search.Query)) return;
            SmsRecipient[] allowed = page.Items.Where(BulkCustomerPolicy.Allows).ToArray();
            if (filter.Category.Kind == MessageCategoryKind.Campaign) allowed = allowed.Where(CampaignEligibility.Allows).ToArray();
            page = page with { Items = allowed, TotalCount = allowed.LongLength, Number = 1, Size = int.MaxValue };
            if (search.Selection is { } selection)
            {
                selection.RemoveWhere(row => row is SmsRecipient customer && !BulkCustomerPolicy.Allows(customer));
                foreach (SmsRecipient row in allowed)
                {
                    SmsRecipient[] old = selection.OfType<SmsRecipient>().Where(previous => previous.CustomerCode == row.CustomerCode && previous.OfficeCode == row.OfficeCode).ToArray();
                    if (old.Length == 0) continue;
                    foreach (SmsRecipient previous in old) selection.Remove(previous);
                    selection.Add(row);
                }
            }
            bulkSms.LoadedPage = page;
            bulkSms.Grid.DataSource = allowed.ToList();
            SpreadsheetGridStyle.FitColumns(bulkSms.View);
            tabLoaded[bulkSms.Key] = true;
            MarkSearchLoaded(search, query, true, $"{allowed.Length:n0} müşteri · Tüm kayıtlar · Avukat/icra takibindekiler hariç");
            InvalidateComposerPreview(bulkSms);
        });
    }
}
