using System.Text.Json;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using ComboBox = System.Windows.Forms.ComboBox;
using Microsoft.Data.SqlClient;

namespace ERSoftSMSBox;

/// <summary>A template an automatic plan can follow; <see cref="FreeText"/> keeps the plan's own text.</summary>
internal sealed record PlanTemplateOption(string? Key, string Display, string Text, DateOnly? SendDate = null, int RepeatDays = 0)
{
    internal static PlanTemplateOption FreeText { get; } = new(null, "Serbest metin (yalnızca bu plan için)", "");

    internal string Describe()
    {
        if (Key is null) return "Metin yalnızca bu plana kaydedilir; Şablonlar ekranındaki değişikliklerden etkilenmez.";
        string text = "Plan bu şablonun güncel metnini kullanır; Şablonlar ekranında yapılan değişiklikler otomatik uygulanır.";
        if (SendDate is { } date) text += $" Gönderim tarihi: {date.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture)}.";
        if (RepeatDays > 0) text += $" Aynı müşteriye {RepeatDays} günde bir gönderilir.";
        else if (SendDate is not null) text += " Her müşteriye bir kez gönderilir.";
        return text;
    }

    public override string ToString() => Display;
}

internal sealed class AutomaticSmsPlanDialog : XtraForm
{
    private readonly AutomaticSmsPlanStore store;
    private readonly ReminderSettingsStore settingsStore;
    private readonly string databaseScope;
    private readonly string initialTemplate;
    private readonly string initialOffice;
    private readonly string initialCategory;
    private readonly string paymentDatabase;
    private readonly Func<string, CancellationToken, Task<DateTime>>? paymentClock;
    private readonly AutomaticSmsMode initialMode;
    private readonly List<AutomaticSmsPlan> plans = [];
    private readonly ListBox list = new() { Name = "automaticPlanList", Dock = DockStyle.Fill };
    private readonly TextBox planName = new() { Name = "automaticPlanName", Dock = DockStyle.Fill, MaxLength = 100 };
    private readonly CheckBox planEnabled = new() { Name = "automaticPlanEnabled", Text = "Bu plan etkin", AutoSize = true };
    private readonly CheckBox masterEnabled = new() { Name = "automaticMasterEnabled", Text = "Otomatik SMS gönderimi açık", AutoSize = true };
    private readonly CheckBox allOffices = new() { Name = "automaticAllOffices", Text = "Tüm ofislere gönder", AutoSize = true };
    private readonly CheckedListBox offices = new() { Name = "automaticPlanOffices", Dock = DockStyle.Fill, CheckOnClick = true, Height = 86 };
    private readonly ComboBox category = new() { Name = "automaticPlanCategory", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox balance = new() { Name = "automaticPlanBalance", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox mode = new() { Name = "automaticPlanMode", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox receiptDatabase = new() { Name = "automaticReceiptDatabase", Dock = DockStyle.Fill, MaxLength = 128 };
    private readonly Label receiptSince = new() { Name = "automaticReceiptSince", AutoSize = true, Dock = DockStyle.Fill };
    private readonly Button receiptTemplate = new() { Name = "automaticReceiptTemplate", Text = "Teşekkür şablonunu kullan", AutoSize = true };
    private readonly DateTimePicker from = new() { Name = "automaticPlanFrom", Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 90 };
    private readonly CheckBox allDay = new() { Name="automaticPlanAllDay",Text="24 saat açık",AutoSize=true };
    private readonly DateTimePicker to = new() { Name = "automaticPlanTo", Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 90 };
    private readonly NumericUpDown repeat = new() { Name = "automaticPlanRepeat", Minimum = 1, Maximum = 365, Width = 65 };
    private readonly MemoEdit message = new() { Name = "automaticPlanMessage", Dock = DockStyle.Fill };
    private readonly ComboBox templateLink = new() { Name = "automaticPlanTemplate", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly Label templateInfo = new() { Name = "automaticPlanTemplateInfo", AutoSize = true, Dock = DockStyle.Fill, ForeColor = Color.DimGray };
    private readonly string? initialTemplateKey;
    private SmsMessageEditor messageEditor = null!;
    private readonly Label status = new() { Name = "automaticPlanStatus", AutoSize = true, Dock = DockStyle.Fill };
    private readonly Button save = new() { Name = "automaticPlanSave", Text = "Kaydet", AutoSize = true, Height = 32 };
    private readonly TableLayoutPanel fields = new() { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Enabled = false };
    private readonly CancellationTokenSource lifetime = new();
    private ReminderSettings settings = new();
    private int currentIndex = -1;
    private bool populating;
    internal Func<bool>? ConfirmDeleteOverride { get; set; }

    internal AutomaticSmsPlanDialog(AutomaticSmsPlanStore store, ReminderSettingsStore settingsStore, string databaseScope,
        IReadOnlyList<OfficeOption> officeChoices, string template, string initialOffice, string initialCategory,
        string paymentDatabase = "", Func<string, CancellationToken, Task<DateTime>>? paymentClock = null,
        AutomaticSmsMode initialMode = AutomaticSmsMode.Periodic,
        IReadOnlyList<PlanTemplateOption>? templateOptions = null, string? initialTemplateKey = null)
    {
        this.store = store;
        this.settingsStore = settingsStore;
        this.databaseScope = databaseScope;
        initialTemplate = template;
        this.initialOffice = initialOffice;
        this.initialCategory = initialCategory;
        this.paymentDatabase = paymentDatabase;
        this.paymentClock = paymentClock;
        this.initialMode = initialMode;
        templateLink.Items.Add(PlanTemplateOption.FreeText);
        templateLink.Items.AddRange((templateOptions ?? []).Where(option => PlanTemplates.CanLink(option.Key)).ToArray());
        this.initialTemplateKey = templateLink.Items.OfType<PlanTemplateOption>().Any(option => option.Key is not null && option.Key == initialTemplateKey)
            ? initialTemplateKey : null;
        templateLink.SelectedIndexChanged += (_, _) => ApplyTemplateLink();
        Text = "Toplu SMS — Otomatik Gönderim Planları";
        Name = "automaticSmsPlanDialog";
        MinimumSize = new Size(920, 700);
        Size = new Size(1100, 850);
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        category.Items.AddRange(MessageCategory.All.Where(item => item.Kind != MessageCategoryKind.MissingPhone).ToArray());
        balance.Items.AddRange(new object[] { "Yalnızca bakiyesi 0 ₺ olanlar", "Yalnızca borcu olanlar (> 0 ₺)", "Tüm bakiyeler" });
        category.SelectedIndexChanged += (_, _) =>
        {
            if (category.SelectedItem is MessageCategory { Kind: MessageCategoryKind.Campaign }) balance.SelectedIndex = (int)SmsBalanceFilter.Zero;
        };
        mode.Items.AddRange(new object[] { "Periyodik toplu SMS", "Yeni ödeme sonrası teşekkür" });
        mode.SelectedIndexChanged += (_, _) => { if (!populating) UpdateModeControls(); };
        receiptTemplate.Click += (_, _) =>
        {
            templateLink.SelectedItem = PlanTemplateOption.FreeText;
            message.Text = PaymentThanksPlanner.DefaultTemplate;
        };
        offices.Items.AddRange(officeChoices.Where(option => option.Code.Length > 0).ToArray());
        allOffices.CheckedChanged += (_, _) => offices.Enabled = !allOffices.Checked;
        message.Properties.MaxLength = 1000;
        SmsMessageEditor editor = messageEditor = new(message, "automaticPlan") { Dock = DockStyle.Fill, MinimumSize = new Size(0, 220) };
        editor.Report = text => status.Text = text;
        message.EditValueChanged += (_, _) => { if (!populating) UpdateMessageSample(); };
        Button add = new() { Name = "automaticPlanAdd", Text = "+ Yeni Plan", AutoSize = true };
        Button delete = new() { Name = "automaticPlanDelete", Text = "− Sil", AutoSize = true };
        add.Click += (_, _) => AddPlan();
        delete.Click += async (_, _) => await DeletePlanAsync();
        list.SelectedIndexChanged += (_, _) => SelectPlan();
        save.Click += async (_, _) => await SaveAsync();
        FlowLayoutPanel listButtons = new() { Dock = DockStyle.Top, AutoSize = true };
        listButtons.Controls.AddRange([add, delete]);
        Panel left = new() { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 10, 0) };
        left.Controls.Add(list);
        left.Controls.Add(listButtons);
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddField("Plan adı", planName);
        AddField("Plan durumu", planEnabled);
        mode.Visible=false;
        AddField("Nebim veritabanı", receiptDatabase);
        AddField("Ödeme izleme", receiptSince, 42);
        AddField("Ödeme şablonu", receiptTemplate);
        AddField("Ofis kapsamı", allOffices);
        AddField("Ofisleri seçin", offices, 92);
        AddField("Mesaj kategorisi", category);
        AddField("Bakiye koşulu", balance);
        AddField("Şablon", templateLink);
        AddField("", templateInfo, 46);
        FlowLayoutPanel timeRow = new() { AutoSize = true, Dock = DockStyle.Fill };
        allDay.CheckedChanged += (_,_)=>from.Enabled=to.Enabled=!allDay.Checked;
        timeRow.Controls.AddRange([allDay,from, new Label { Text = "–", AutoSize = true, Padding = new Padding(3, 6, 3, 0) }, to,
            new Label { Text = "Türkiye saati", AutoSize = true, Padding = new Padding(3, 6, 0, 0) }]);
        AddField("Gönderim saatleri", timeRow);
        FlowLayoutPanel repeatRow = new() { AutoSize = true, Dock = DockStyle.Fill };
        repeatRow.Controls.AddRange([repeat, new Label { Text = "günde bir / müşteri", AutoSize = true, Padding = new Padding(3, 6, 0, 0) }]);
        AddField("Tekrar süresi", repeatRow);
        int messageRow = fields.RowCount++;
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 280));
        fields.Controls.Add(editor, 0, messageRow);
        fields.SetColumnSpan(editor, 2);
        TableLayoutPanel content = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 245));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.Controls.Add(left, 0, 0);
        Panel fieldScroll = new() { Dock = DockStyle.Fill, AutoScroll = true };
        fieldScroll.Controls.Add(fields);
        content.Controls.Add(fieldScroll, 1, 0);
        Button close = new() { Name = "automaticPlanClose", Text = "Kapat", AutoSize = true, DialogResult = DialogResult.Cancel };
        FlowLayoutPanel actions = new() { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.AddRange([close, save]);
        TableLayoutPanel root = new() { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 5 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(masterEnabled, 0, 0);
        root.Controls.Add(new Label { Text = "Her plan için ofisleri, bakiye koşulunu, şablonu ve saatleri ayrı seçin. Kaydet ile plan kalıcı olur. Sonuçlar Teslimat Raporları'na yazılır.", AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 12) }, 0, 1);
        root.Controls.Add(content, 0, 2);
        root.Controls.Add(status, 0, 3);
        root.Controls.Add(actions, 0, 4);
        Controls.Add(root);
        save.Enabled = masterEnabled.Enabled = add.Enabled = delete.Enabled = false;
        Shown += async (_, _) =>
        {
            try
            {
                plans.AddRange((await store.LoadAsync(lifetime.Token)).Where(plan => plan.DatabaseScope == databaseScope&&plan.Mode==AutomaticSmsMode.Periodic));
                settings = await settingsStore.LoadAsync(lifetime.Token);
                if (lifetime.IsCancellationRequested) return;
                masterEnabled.Checked = settings.Enabled&&settings.PeriodicPlansEnabled;
                save.Enabled = masterEnabled.Enabled = add.Enabled = delete.Enabled = true;
                if (plans.Count == 0 || initialMode == AutomaticSmsMode.PaymentThanks && plans.All(plan => plan.Mode != initialMode)) AddPlan();
                else RebuildList(initialMode == AutomaticSmsMode.PaymentThanks ? plans.FindIndex(plan => plan.Mode == initialMode) : 0);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            { status.Text = IntegrationText.Get("AutomaticPlanLoadError"); }
            catch (OperationCanceledException) { }
        };
        FormClosing += (_, _) => lifetime.Cancel();
    }

    private void AddField(string title, Control control, int height = 32)
    {
        int row = fields.RowCount++;
        fields.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        fields.Controls.Add(new Label { Text = title, AutoSize = true, Padding = new Padding(0, 7, 0, 0) }, 0, row);
        fields.Controls.Add(control, 1, row);
    }

    private void CapturePlan()
    {
        if (currentIndex < 0 || populating) return;
        AutomaticSmsMode selectedMode = (AutomaticSmsMode)Math.Max(0, mode.SelectedIndex);
        string source = receiptDatabase.Text.Trim();
        DateTime? since = plans[currentIndex].Mode == selectedMode && plans[currentIndex].ReceiptDatabase == source
            ? plans[currentIndex].ReceiptSince : null;
        plans[currentIndex] = plans[currentIndex] with
        {
            Name = planName.Text.Trim(), Enabled = planEnabled.Checked,
            Mode = selectedMode, ReceiptDatabase = source, ReceiptSince = since,
            AllOffices = allOffices.Checked,
            OfficeCodes = allOffices.Checked ? [] : offices.CheckedItems.Cast<OfficeOption>().Select(option => option.Code).ToArray(),
            CategoryKey = (category.SelectedItem as MessageCategory)?.Key ?? "AllCustomers", Balance = (SmsBalanceFilter)Math.Max(0, balance.SelectedIndex),
            Template = message.Text, StartTime = TimeOnly.FromDateTime(from.Value), EndTime = TimeOnly.FromDateTime(to.Value), RepeatDays = (int)repeat.Value, AllDay=allDay.Checked,
            TemplateKey = (templateLink.SelectedItem as PlanTemplateOption)?.Key
        };
    }

    /// <summary>
    /// A plan tied to a template shows that template's current text read-only; its day count comes from the template when
    /// the template sets one.
    /// </summary>
    private void ApplyTemplateLink()
    {
        bool receipt = mode.SelectedIndex == (int)AutomaticSmsMode.PaymentThanks;
        PlanTemplateOption option = templateLink.SelectedItem as PlanTemplateOption ?? PlanTemplateOption.FreeText;
        if (option.Key == PlanTemplates.CategoryPrefix + "Campaign") category.SelectedItem = MessageCategory.Find("Campaign");
        if (category.SelectedItem is MessageCategory { Kind: MessageCategoryKind.Campaign }) balance.SelectedIndex = (int)SmsBalanceFilter.Zero;
        bool linked = option.Key is not null;
        if (linked) message.Text = option.Text;
        messageEditor.SetReadOnly(linked);
        if (option.RepeatDays > 0) repeat.Value = option.RepeatDays;
        repeat.Enabled = !receipt && !(linked && (option.RepeatDays > 0 || option.SendDate is not null));
        templateInfo.Text = option.Describe();
        if (currentIndex >= 0 && plans[currentIndex] is { ScheduledAt: { } scheduled } saved)
            templateInfo.Text += $" Seçili müşteri: {saved.Recipients.Length:n0} · Planlanan: {scheduled:dd.MM.yyyy HH:mm}"
                + (saved.SendOnce ? " · Tek sefer." : "");
    }

    private void RebuildList(int index)
    {
        populating = true;
        list.Items.Clear();
        list.Items.AddRange(plans.ToArray());
        currentIndex = -1;
        list.SelectedIndex = plans.Count == 0 ? -1 : Math.Clamp(index, 0, plans.Count - 1);
        populating = false;
        SelectPlan();
    }

    private void SelectPlan()
    {
        if (populating) return;
        CapturePlan();
        currentIndex = list.SelectedIndex;
        fields.Enabled = currentIndex >= 0;
        if (currentIndex < 0) return;
        AutomaticSmsPlan plan = plans[currentIndex];
        PlanTemplateOption? linked = plan.TemplateKey is null ? null
            : templateLink.Items.OfType<PlanTemplateOption>().FirstOrDefault(option => option.Key == plan.TemplateKey);
        populating = true;
        try
        {
            planName.Text = plan.Name;
            planEnabled.Checked = plan.Enabled;
            allOffices.Checked = plan.AllOffices;
            for (int index = 0; index < offices.Items.Count; index++)
                offices.SetItemChecked(index, plan.OfficeCodes.Contains(((OfficeOption)offices.Items[index]).Code));
            category.SelectedItem = MessageCategory.Find(plan.CategoryKey);
            balance.SelectedIndex = (int)plan.Balance;
            from.Value = new DateTime(2000, 1, 1).Add(plan.StartTime.ToTimeSpan());
            allDay.Checked=plan.RunsAllDay;
            to.Value = new DateTime(2000, 1, 1).Add(plan.EndTime.ToTimeSpan());
            repeat.Value = plan.RepeatDays;
            mode.SelectedIndex = (int)plan.Mode;
            receiptDatabase.Text = plan.ReceiptDatabase.Length > 0 ? plan.ReceiptDatabase : paymentDatabase;
            message.Text = plan.Template;
            templateLink.SelectedItem = linked ?? PlanTemplateOption.FreeText;
        }
        finally { populating = false; }
        UpdateModeControls();
        if (plan.TemplateKey is not null && linked is null)
            status.Text = "Bu planın bağlı olduğu şablon bulunamadı (silinmiş olabilir). Plan gönderim yapmaz; bir şablon seçip kaydedin.";
    }

    private void UpdateModeControls()
    {
        bool receipt = mode.SelectedIndex == (int)AutomaticSmsMode.PaymentThanks;
        SetFieldVisible(receiptDatabase, receipt);
        SetFieldVisible(receiptSince, receipt);
        SetFieldVisible(receiptTemplate, receipt);
        SetFieldVisible(category, !receipt);
        SetFieldVisible(balance, !receipt);
        category.Enabled = balance.Enabled = repeat.Enabled = !receipt;
        receiptDatabase.Enabled = receiptTemplate.Enabled = receipt;
        repeat.Visible = !receipt;
        if (repeat.Parent is FlowLayoutPanel repeatPanel)
            foreach (Label label in repeatPanel.Controls.OfType<Label>())
                label.Text = receipt ? "Her ödeme fişi için yalnızca bir mesaj." : "günde bir / müşteri";
        if (receipt)
        {
            category.SelectedItem = MessageCategory.Find("AllCustomers");
            balance.SelectedIndex = (int)SmsBalanceFilter.Any;
        }
        DateTime? since = currentIndex >= 0 ? plans[currentIndex].ReceiptSince : null;
        receiptSince.Text = !receipt ? "Ödeme fişi izlenmez; kayıtlı aralıklarla gönderilir."
            : since is { } date ? $"{date:dd.MM.yyyy HH:mm:ss} sonrası oluşturulan fişler; fiş başına bir kez."
            : "Kaydettiğiniz andan sonraki yeni ödemeler izlenir; eski fişler gönderilmez.";
        messageEditor.SetPaymentFields(receipt);
        ApplyTemplateLink();
        UpdateMessageSample();
    }

    private void SetFieldVisible(Control control, bool visible)
    {
        int row = fields.GetRow(control);
        fields.RowStyles[row].Height = !visible ? 0 : control == receiptSince ? 42 : control == templateInfo ? 46 : 32;
        foreach (Control child in fields.Controls.Cast<Control>().Where(child => fields.GetRow(child) == row)) child.Visible = visible;
    }

    private void UpdateMessageSample()
    {
        try
        {
            SmsRecipient sample = new("C0001", "Ayşe Yılmaz", "01", "Merkez mağaza", "05321234567", 0, null);
            string text = mode.SelectedIndex == (int)AutomaticSmsMode.PaymentThanks
                ? SmsDraftService.RenderPayment(sample, message.Text, 1250m, "TL", DateTime.Today.AddHours(12), "ODM-0001")
                : SmsDraftService.Render(sample, message.Text);
            messageEditor.ShowSample(text);
        }
        catch (ArgumentException exception) { messageEditor.ShowSample(exception.Message, warning: true); }
    }

    private void AddPlan()
    {
        CapturePlan();
        if (plans.Count >= 100) { status.Text = "En fazla 100 plan kaydedilebilir."; return; }
        plans.Add(new AutomaticSmsPlan { Name = initialMode == AutomaticSmsMode.PaymentThanks ? $"Ödeme Teşekkürü {plans.Count + 1}" : $"Yeni Plan {plans.Count + 1}", DatabaseScope = databaseScope,
            Template = initialTemplate, OfficeCodes = initialOffice.Length == 0 ? [] : [initialOffice], CategoryKey = initialCategory,
            TemplateKey = initialMode == AutomaticSmsMode.PaymentThanks ? null : initialTemplateKey,
            Mode = initialMode, ReceiptDatabase = paymentDatabase,
            Balance = initialCategory == "Campaign" ? SmsBalanceFilter.Zero : SmsBalanceFilter.Any,
            AllOffices = initialOffice.Length == 0,
            RepeatDays = settings.RepeatDays, StartTime = settings.StartTime, EndTime = settings.EndTime });
        RebuildList(plans.Count - 1);
    }

    private async Task DeletePlanAsync()
    {
        if (currentIndex < 0) return;
        if (!(ConfirmDeleteOverride?.Invoke() ?? XtraMessageBox.Show(this, $"'{plans[currentIndex].Name}' planı silinsin mi?", Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)) return;
        plans.RemoveAt(currentIndex);
        RebuildList(0);
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        CapturePlan();
        if (currentIndex >= 0 && !allOffices.Checked && offices.CheckedItems.Count == 0)
        { status.Text = "En az bir ofis seçin veya Tüm ofisler seçeneğini açın."; return; }
        save.Enabled = Enabled = false;
        try
        {
            IReadOnlyList<AutomaticSmsPlan> all = await store.LoadAsync(lifetime.Token);
            List<AutomaticSmsPlan> saving = plans.ToList();
            if (saving.Any(plan => plan.Mode == AutomaticSmsMode.PaymentThanks && plan.ReceiptSince is null))
            {
                if (saving.Any(plan => plan.Mode == AutomaticSmsMode.PaymentThanks && !ErSoftSql.IsSafeIdentifier(plan.ReceiptDatabase)))
                    throw new ArgumentException("Ödeme teşekkürü için Nebim veritabanı adını girin.");
                if (paymentClock is null) throw new ArgumentException("Ödeme planını bağlı veritabanından açıp kaynak tablolarını doğrulayın.");
                Dictionary<string, DateTime> starts = [];
                for (int index = 0; index < saving.Count; index++)
                    if (saving[index].Mode == AutomaticSmsMode.PaymentThanks && saving[index].ReceiptSince is null)
                    {
                        string source = saving[index].ReceiptDatabase;
                        if (!starts.TryGetValue(source, out DateTime start))
                            starts[source] = start = await paymentClock(source, lifetime.Token);
                        saving[index] = saving[index] with { ReceiptSince = start };
                    }
            }
            await store.SaveAsync([.. all.Where(plan => plan.DatabaseScope != databaseScope||plan.Mode==AutomaticSmsMode.PaymentThanks), .. saving], lifetime.Token);
            plans.Clear();
            plans.AddRange(saving);
            bool master=masterEnabled.Checked;
            await settingsStore.UpdateAsync(current=>current with { Enabled = master, PeriodicPlansEnabled=master,
                DueRemindersEnabled = settings.Enabled && current.DueRemindersEnabled }, lifetime.Token);
            if (!lifetime.IsCancellationRequested)
            {
                status.Text = masterEnabled.Checked ? "Kaydedildi. Etkin planlar belirtilen saatlerde otomatik gönderilecek." : "Planlar kaydedildi. Genel otomatik gönderim kapalı.";
                RebuildList(currentIndex);
                Saved?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (ArgumentException exception) { if (!IsDisposed) status.Text = exception.Message; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        { if (!IsDisposed) status.Text = IntegrationText.Get("AutomaticPlanSaveError"); }
        catch (SqlException) { if (!IsDisposed) status.Text = "Ödeme izleme başlangıcı için sunucu saatine erişilemedi. Veritabanı bağlantısını kontrol edin."; }
        catch (OperationCanceledException) { }
        finally { if (!IsDisposed) save.Enabled = Enabled = true; }
    }

    internal event EventHandler? Saved;
    protected override void Dispose(bool disposing)
    {
        if (disposing) lifetime.Cancel();
        base.Dispose(disposing);
    }
}
