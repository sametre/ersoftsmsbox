using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    internal Func<DatabaseSettings, CustomerFilter, CustomerPageRequest, CancellationToken, Task<CustomerPage>>? BulkPageReader { get; set; }
    internal Task BulkPageCompletion { get; private set; } = Task.CompletedTask;

    private Control CreateBulkPager()
    {
        SmsComposer composer = bulkSms;
        void Button(SimpleButton button, string name, string text, Func<int> page)
        {
            button.Name = "BulkSms" + name;
            button.Text = text;
            button.AutoSize = true;
            button.MinimumSize = new Size(60, 28);
            button.Click += async (_, _) => await NavigateBulkPageAsync(page());
        }
        Button(composer.FirstPage, "FirstPage", "« İlk", () => 1);
        Button(composer.PreviousPage, "PreviousPage", "‹ Önceki", () => (composer.LoadedPage?.Number ?? 1) - 1);
        Button(composer.NextPage, "NextPage", "Sonraki ›", () => (composer.LoadedPage?.Number ?? 1) + 1);
        Button(composer.LastPage, "LastPage", "Son »", () => composer.LoadedPage?.TotalPages ?? 1);
        composer.PageNumberEdit.Name = "BulkSmsPageNumber";
        composer.PageNumberEdit.Width = 70;
        composer.PageNumberEdit.Properties.IsFloatValue = false;
        composer.PageNumberEdit.Properties.MinValue = composer.PageNumberEdit.Properties.MaxValue = 1;
        composer.PageNumberEdit.EditValue = 1;
        composer.PageNumberEdit.AccessibleName = "Sayfa numarası";
        composer.PageNumberEdit.EditValueChanged += async (_, _) =>
        {
            if (!composer.PagingPopulating) await NavigateBulkPageAsync(decimal.ToInt32(composer.PageNumberEdit.Value));
        };
        composer.PageSize.Name = "BulkSmsPageSize";
        composer.PageSize.Width = 65;
        composer.PageSize.AccessibleName = "Sayfadaki kayıt sayısı";
        composer.PageSize.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        composer.PageSize.Properties.Items.AddRange(CustomerPageRequest.Sizes.Cast<object>().ToArray());
        composer.PageSize.SelectedItem = 100;
        composer.PageSize.SelectedIndexChanged += async (_, _) =>
        {
            if (composer.PagingPopulating) return;
            composer.PageNumber = 1;
            if (connectedDatabase is not null && !officeBusy && !smsSending) await LoadBulkPageAsync();
            else UpdateBulkPager();
        };
        composer.PageInfo.Name = "BulkSmsPageInfo";
        composer.PageInfo.AutoSizeMode = LabelAutoSizeMode.Default;
        composer.PageInfo.Margin = new Padding(6, 8, 3, 6);
        composer.PageInfo.ToolTip = "Toplam kayıt sayısı üstteki arama, ofis ve kategori filtrelerine göredir. Sütun filtresi ve sıralaması açık sayfaya uygulanır.";
        FlowLayoutPanel pager = CreateToolbar(composer.FirstPage, composer.PreviousPage,
            new LabelControl { Text = "Sayfa", Margin = new Padding(6, 8, 3, 3) }, composer.PageNumberEdit,
            composer.NextPage, composer.LastPage,
            new LabelControl { Text = "Kayıt / sayfa", Margin = new Padding(8, 8, 3, 3) }, composer.PageSize, composer.PageInfo);
        pager.Name = "BulkSmsPager";
        pager.Dock = DockStyle.Bottom;
        pager.Padding = new Padding(0, 3, 0, 0);
        UpdateBulkPager();
        return pager;
    }

    private Task NavigateBulkPageAsync(int number)
    {
        if (officeBusy || smsSending || connectedDatabase is null || bulkSms.LoadedPage is not { } page
            || number < 1 || number > page.TotalPages || number == page.Number) return Task.CompletedTask;
        bulkSms.PageNumber = number;
        return LoadBulkPageAsync();
    }

    private void ResetBulkPager()
    {
        bulkSms.PageNumber = 1;
        bulkSms.LoadedPage = null;
        BindBulkPageNumber(1, 1);
        UpdateBulkPager();
    }

    private void BindBulkPageNumber(int number, int totalPages)
    {
        bulkSms.PagingPopulating = true;
        try
        {
            bulkSms.PageNumberEdit.Properties.MaxValue = Math.Max(1, totalPages);
            bulkSms.PageNumberEdit.EditValue = number;
        }
        finally { bulkSms.PagingPopulating = false; }
    }

    private void UpdateBulkPager()
    {
        SmsComposer composer = bulkSms;
        CustomerPage? page = composer.LoadedPage;
        bool current = gridSearches.TryGetValue(composer.Key, out GridSearch? search)
            && search.Loaded is { } loaded && loaded.SameAs(search.Query)
            && page?.Size == (composer.PageSize.SelectedItem as int? ?? 100);
        bool ready = !officeBusy && !smsSending && connectedDatabase is not null && current && page is not null;
        composer.FirstPage.Enabled = composer.PreviousPage.Enabled = ready && page!.Number > 1;
        composer.NextPage.Enabled = composer.LastPage.Enabled = ready && page!.Number < page.TotalPages;
        composer.PageNumberEdit.Enabled = ready && page!.TotalCount > 0;
        composer.PageSize.Enabled = !officeBusy && !smsSending;
        composer.PageInfo.Text = page is null ? "Liste henüz yüklenmedi."
            : !current ? "Arama sonuçları yenileniyor…"
            : $"Sayfa {page.Number:n0} / {page.TotalPages:n0} · {page.FirstRow:n0}–{page.LastRow:n0} / {page.TotalCount:n0} kayıt · {search?.Selection?.Count ?? 0:n0} seçili";
        if (search?.Selection?.Count > SmsSendService.MaxBatchSize)
            composer.PageInfo.Text += $" · Tek gönderimde en fazla {SmsSendService.MaxBatchSize} alıcı seçin.";
    }

    private Task LoadBulkPageAsync() => BulkPageCompletion = LoadBulkPageCoreAsync();

    private async Task LoadBulkPageCoreAsync()
    {
        DatabaseSettings? settings = connectedDatabase;
        GridSearch search = gridSearches[bulkSms.Key];
        await RunSearchLoadAsync(search, async (query, token) =>
        {
            if (settings is null) return;
            // A different query always starts from its first page, even if the previous query fitted on one page.
            if (search.Loaded is null || !query.SameAs(search.Loaded)) bulkSms.PageNumber = 1;
            CustomerPageRequest request = new(bulkSms.PageNumber, bulkSms.PageSize.SelectedItem as int? ?? 100);
            CustomerFilter filter = new(SelectedOfficeCode(bulkSms.Office), query.Text,
                bulkSms.Category.SelectedItem as MessageCategory ?? MessageCategory.All[0], true, screenSettings?.NebimDatabase ?? "");
            request.Validate();
            filter.Validate();
            Task<CustomerPage> Read(CustomerPageRequest wanted) => BulkPageReader?.Invoke(settings, filter, wanted, token)
                ?? repository.ReadCustomerPageAsync(settings, filter, wanted, token);
            CustomerPage page = await Read(request);
            if (page.Number > page.TotalPages)
                page = await Read(request with { Number = 1 }); // Rows may have been removed since the previous request.
            if (IsDisposed || token.IsCancellationRequested || connectedDatabase != settings || !query.SameAs(search.Query)) return;
            // A revisited customer's updated balance/phone replaces the old selected snapshot, never adds a second recipient.
            if (search.Selection is { Count: > 0 } selection)
                foreach (SmsRecipient row in page.Items)
                {
                    SmsRecipient[] previous = selection.OfType<SmsRecipient>().Where(old => old.CustomerCode == row.CustomerCode && old.OfficeCode == row.OfficeCode).ToArray();
                    if (previous.Length == 0) continue;
                    foreach (SmsRecipient old in previous) selection.Remove(old);
                    selection.Add(row);
                }
            bulkSms.LoadedPage = page;
            bulkSms.PageNumber = page.Number;
            bulkSms.Grid.DataSource = page.Items.ToList();
            SpreadsheetGridStyle.FitColumns(bulkSms.View);
            tabLoaded[bulkSms.Key] = true;
            MarkSearchLoaded(search, query, page.TotalPages == 1,
                $"{page.TotalCount:n0} kayıt · Sayfa {page.Number:n0}/{page.TotalPages:n0} · {page.FirstRow:n0}–{page.LastRow:n0}");
            BindBulkPageNumber(page.Number, page.TotalPages);
            InvalidateComposerPreview(bulkSms);
        });
    }
}
