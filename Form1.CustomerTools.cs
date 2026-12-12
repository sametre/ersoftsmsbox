using System.Security.Cryptography;
using System.Text.Json;
using DevExpress.XtraEditors;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    internal Task CustomerToolsCompletion { get; private set; } = Task.CompletedTask;
    internal Func<DateTime, DateTime?>? CustomerSchedulePromptOverride { get; set; }
    internal Func<IReadOnlyList<CustomerTemplateOption>, string?>? CampaignTemplatePromptOverride { get; set; }

    private SimpleButton CreateCustomerTools(string key, GridControl grid, GridView view, ComboBoxEdit categoryPicker)
    {
        SimpleButton button = new() { Name = key + "Tools", Text = "Araçlar ▾", AutoSize = true, MinimumSize = new Size(110, 30) };
        ContextMenuStrip menu = new() { Name = key + "ToolsMenu" };
        ToolStripMenuItem Add(string name, string text, Func<Task> action)
        {
            ToolStripMenuItem item = new(text) { Name = key + name };
            item.Click += (_, _) => CustomerToolsCompletion = RunCustomerToolAsync(key, action);
            menu.Items.Add(item);
            return item;
        }
        SmsRecipient[] Chosen(bool focused = false) => focused
            ? view.GetFocusedRow() is SmsRecipient row ? [row] : []
            : SelectedRows<SmsRecipient>(gridSearches[key]).ToArray();
        Add("CampaignFocused", "Bu müşteriye kampanya mesajı gönder…", () => SendCustomerActionAsync(key, Chosen(true), "Campaign", false));
        Add("CampaignSelected", "Seçilenlere kampanya mesajı gönder…", () => SendCustomerActionAsync(key, Chosen(), "Campaign", false));
        Add("WhatsAppSelected", "Seçilenlere WhatsApp Business mesajı gönder…", () => ShowWhatsAppAsync(key));
        Add("ReminderSelected", "Seçilenlere gecikmiş taksit hatırlatması gönder…", () => SendCustomerActionAsync(key, Chosen(), "Overdue", false));
        Add("ExecutionSelected", "Seçilen icralık müşterilere hatırlatma gönder…", () => SendCustomerActionAsync(key, Chosen(), "ExecutionOverdue", false));
        ToolStripMenuItem stop = Add("StopSending", "Gönderimi durdur", () => { smsSendOperation?.Cancel(); return Task.CompletedTask; });
        menu.Items.Add(new ToolStripSeparator());
        Add("ScheduleCampaign", "Seçilenlere otomatik kampanya planla…", () => SendCustomerActionAsync(key, Chosen(), "Campaign", true));
        Add("ScheduleExecution", "Seçilen icralıklara otomatik hatırlatma planla…", () => SendCustomerActionAsync(key, Chosen(), "ExecutionOverdue", true));
        Add("AutomaticPlans", "Otomatik gönderim planlarını yönet…", () => ShowBulkAutomationAsync(
            categoryOverride: (categoryPicker.SelectedItem as MessageCategory)?.Key));
        menu.Items.Add(new ToolStripSeparator());
        Add("FilterCampaign", "Filtre: Kampanyaya uygun müşteriler", () => SetCategoryAsync("Campaign"));
        Add("FilterExecution", "Filtre: İcra takibindeki gecikmeler", () => SetCategoryAsync("ExecutionOverdue"));
        Add("FilterLegal", "Filtre: Avukat takibindeki gecikmeler", () => SetCategoryAsync("LegalOverdue"));
        Add("SelectCampaign", "Görünen uygun kampanya müşterilerini seç", () =>
        {
            ClearGridSelection(gridSearches[key]);
            for (int handle = 0; handle < view.DataRowCount; handle++)
                if (view.GetRow(handle) is SmsRecipient customer && customer.CampaignEligible) view.SelectRow(handle);
            return Task.CompletedTask;
        });
        Add("SelectAll", "Görünen müşterilerin tümünü seç", () => { view.SelectAll(); return Task.CompletedTask; });
        Add("ClearSelection", "Seçimi kaldır", () => { ClearGridSelection(gridSearches[key]); return Task.CompletedTask; });
        Add("ClearFilters", "Tüm müşterileri göster / filtreleri temizle", async () =>
        {
            view.ActiveFilter.Clear();
            gridSearches[key].Box.Text = "";
            await SetCategoryAsync("AllCustomers");
        });
        Task SetCategoryAsync(string category)
        {
            categoryPicker.SelectedItem = MessageCategory.Find(category);
            return key == "Customers" ? LoadCustomersAsync() : LoadComposerCustomersAsync(key == "BulkSms" ? bulkSms : singleSms);
        }
        menu.Opening += (_, _) =>
        {
            bool ready = connectedDatabase is not null && !officeBusy && !smsSending && !apiTestInProgress && !updateRestartPending;
            foreach (ToolStripMenuItem item in menu.Items.OfType<ToolStripMenuItem>()) item.Enabled = ready;
            stop.Enabled = smsSending;
        };
        grid.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && view.CalcHitInfo(e.Location).RowHandle is >= 0 and var handle)
                view.FocusedRowHandle = handle;
        };
        grid.ContextMenuStrip = menu;
        button.Click += (_, _) => menu.Show(button, new Point(0, button.Height));
        Disposed += (_, _) => menu.Dispose();
        return button;
    }

    private async Task RunCustomerToolAsync(string key, Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException
            or CryptographicException or JsonException)
        { if (!IsDisposed) tabStatus[key].Text = error.Message; }
    }

    private async Task SendCustomerActionAsync(string key, IReadOnlyList<SmsRecipient> chosen, string categoryKey, bool schedule)
    {
        if (smsSending || officeBusy || updateRestartPending || apiTestInProgress) return;
        if (connectedDatabase is not { } database) throw new InvalidOperationException(GetText("OfficeConnectFirst"));
        if (chosen.Count == 0) throw new ArgumentException("Tablodan en az bir müşteri seçin.");
        await EnsureTemplatesLoadedAsync();
        MessageCategory category = MessageCategory.Find(categoryKey);
        SmsRecipient[] eligible = chosen.Where(customer => MatchesCustomerAction(customer, categoryKey)).ToArray();
        int excluded = chosen.Count - eligible.Length;
        if (eligible.Length == 0) throw new ArgumentException(categoryKey == "Campaign"
            ? "Seçimde kampanyaya uygun müşteri yok. Bakiye 0, gecikmiş taksit 0, ödeme kaydı ve doğrulanmış normal takip durumu gerekir."
            : "Seçimde bu hatırlatma koşullarını karşılayan müşteri yok.");
        string template = templates.GetValueOrDefault(categoryKey) ?? MessageTemplateStore.DefaultFor(category);
        if (key == "Customers" && customerCategory.SelectedItem is MessageCategory current && current.Key == categoryKey)
            template = customerTemplate.Text;
        else if (key is "BulkSms" or "NewSms")
        {
            SmsComposer composer = key == "BulkSms" ? bulkSms : singleSms;
            if (composer.Category.SelectedItem is MessageCategory currentCategory && currentCategory.Key == categoryKey)
                template = composer.Message.Text;
        }
        if (categoryKey == "Campaign")
        {
            List<CustomerTemplateOption> options = [];
            if (!string.IsNullOrWhiteSpace(template)) options.Add(new("Campaign", "Kampanya şablonu", template));
            options.AddRange(customTemplates.Where(item => !string.IsNullOrWhiteSpace(item.Text))
                .Select(item => new CustomerTemplateOption(PlanTemplates.CustomKey(item.Name), item.Name, item.Text)));
            string? selected;
            if (CampaignTemplatePromptOverride is { } prompt) selected = prompt(options);
            else
            {
                using CustomerTemplateDialog dialog = new(options, eligible.Length);
                selected = dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedText : null;
            }
            if (selected is null) return;
            template = selected;
        }
        MessageTemplateStore.ValidateForCategory(category, template);
        if (schedule)
        {
            DateTime? when = PromptCustomerSchedule(eligible.Length, category.Name, OfficeAutomationPolicy.Window(await reminderStore.LoadAsync()));
            if (when is null) return;
            await SaveSelectedCustomerPlanAsync(eligible, categoryKey, template, when.Value);
            tabStatus[key].Text = $"{eligible.Length:n0} müşteri için {when:dd.MM.yyyy HH:mm} tarihinde tek seferlik gönderim planlandı. Kapsam dışı: {excluded:n0}. Program açık ve veritabanı bağlı olmalıdır.";
            return;
        }
        SmsDraftBatch draft = SmsDraftService.Prepare(eligible.Select(customer => customer with { UseOverdueAmount = category.Kind == MessageCategoryKind.DueRange }).ToArray(), template);
        SmsOutgoing[] messages = draft.Messages.Select(item => ToOutgoing(item) with { CategoryKey = categoryKey }).ToArray();
        SmsSendSummary? summary = await RunSmsSendAsync(messages, draft.Skipped.Select(item => SkippedEntry(item, template)).ToArray(), category.Name,
            text => tabStatus[key].Text = text + $" · Kapsam dışı: {excluded:n0}");
        if (!IsDisposed && summary?.Entries.FirstOrDefault(entry => entry.Status is SmsLogStatus.NotSent or SmsLogStatus.Failed) is { } skipped)
            tabStatus[key].Text += Environment.NewLine + skipped.Detail;
    }

    internal static bool MatchesCustomerAction(SmsRecipient customer, string categoryKey)
        => categoryKey == "Campaign" ? CampaignEligibility.Allows(customer)
            : customer.BalanceVerified && customer.OverdueAmount > 0 && customer.DueDate.HasValue
                && (categoryKey != "ExecutionOverdue" || customer.CaseInfoVerified && customer.ExecutionFollowUp)
                && (categoryKey != "LegalOverdue" || customer.CaseInfoVerified && customer.LegalFollowUp);

    private DateTime? PromptCustomerSchedule(int count, string name, (TimeOnly Start, TimeOnly End) window)
    {
        DateTime earliest = AutomaticClock().AddMinutes(5);
        if (TimeOnly.FromDateTime(earliest) >= window.End) earliest = earliest.Date.AddDays(1).Add(window.Start.ToTimeSpan());
        if (TimeOnly.FromDateTime(earliest) < window.Start) earliest = earliest.Date.Add(window.Start.ToTimeSpan());
        if (CustomerSchedulePromptOverride is { } prompt) return prompt(earliest);
        using Form dialog = new() { Name = "customerScheduleDialog", Text = "Otomatik gönderim planla", Size = new Size(470, 240),
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false };
        FlowLayoutPanel fields = new() { Dock = DockStyle.Fill, Padding = new Padding(16), FlowDirection = FlowDirection.TopDown };
        fields.Controls.Add(new Label { AutoSize = true, Text = $"{name} · {count:n0} seçili müşteri · tek sefer" });
        DateTimePicker picker = new() { Name = "customerScheduleAt", Format = DateTimePickerFormat.Custom,
            CustomFormat = "dd.MM.yyyy HH:mm", Value = earliest, Width = 240 };
        fields.Controls.Add(picker);
        fields.Controls.Add(new Label { AutoSize = true, Text = $"Türkiye saati · {window.Start:HH:mm}–{window.End:HH:mm} · Gönderirken koşullar tekrar kontrol edilir." });
        Button save = new() { Text = "Planı kaydet", AutoSize = true, DialogResult = DialogResult.OK };
        fields.Controls.Add(save); dialog.Controls.Add(fields); dialog.AcceptButton = save;
        return dialog.ShowDialog(this) == DialogResult.OK ? picker.Value : null;
    }

    internal async Task SaveSelectedCustomerPlanAsync(IReadOnlyList<SmsRecipient> recipients, string category, string template, DateTime when)
    {
        if (connectedDatabase is not { } database) throw new InvalidOperationException(GetText("OfficeConnectFirst"));
        (TimeOnly start, TimeOnly end) = OfficeAutomationPolicy.Window(await reminderStore.LoadAsync());
        TimeOnly at = TimeOnly.FromDateTime(when);
        if (when <= AutomaticClock() || at < start || at >= end) throw new ArgumentException($"İleri bir tarih ve {start:HH:mm}–{end:HH:mm} arasında saat seçin.");
        if (recipients.Count == 0 || recipients.Any(customer => !MatchesCustomerAction(customer, category)))
            throw new ArgumentException("Otomatik plan için uygun müşterileri seçin.");
        AutomaticSmsPlan plan = new() { Name = $"{MessageCategory.Find(category).Name} · {when:dd.MM HH:mm}",
            DatabaseScope = AutomationDatabaseScope(database), CategoryKey = category, Template = template,
            Recipients = recipients.Select(customer => new SmsCustomerKey(customer.OfficeCode, customer.CustomerCode)).Distinct().ToArray(),
            AllOffices = true, Balance = category == "Campaign" ? SmsBalanceFilter.Zero : SmsBalanceFilter.Positive,
            ScheduledAt = when, SendOnce = true, RepeatDays = 1, StartTime = start, EndTime = end };
        plan.Validate();
        IReadOnlyList<AutomaticSmsPlan> plans = await automaticPlanStore.LoadAsync();
        await automaticPlanStore.SaveAsync([..plans, plan]);
        await reminderStore.UpdateAsync(settings => settings with { Enabled = true, PeriodicPlansEnabled = true });
        StartAutomaticReminders();
        await RefreshBulkAutomationStatusAsync();
    }

    private static bool IsCampaignComposer(SmsComposer composer)
        => composer.Category.SelectedItem is MessageCategory { Kind: MessageCategoryKind.Campaign }
            || composer.AppliedTemplateKey == PlanTemplates.CategoryPrefix + "Campaign";
}
