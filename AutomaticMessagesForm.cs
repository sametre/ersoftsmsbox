using DevExpress.XtraEditors;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

internal sealed class AutomaticMessagesForm : XtraForm
{
    private readonly ReminderSettingsStore store;
    private readonly OfficeOption[] offices;
    private readonly CheckBox enabled = new() { Name = "automationEnabled", Text = "Taksit, doğum günü ve kampanya otomasyonu açık", AutoSize = true };
    private readonly CheckBox periodic = new() { Name = "automationPeriodic", Text = "Kaydedilmiş özel ve seçili müşteri planlarını çalıştır", AutoSize = true };
    private readonly CheckBox due = new() { Name = "automationDue", Text = "Geciken taksitler: her gün bir hatırlatma", AutoSize = true };
    private readonly CheckBox legal = new() { Name = "automationLegal", Text = "Avukat takibindeki geciken taksitleri dahil et", AutoSize = true };
    private readonly CheckBox execution = new() { Name = "automationExecution", Text = "İcra takibindeki geciken taksitleri dahil et", AutoSize = true };
    private readonly CheckBox payment = new() { Name = "automationPayment", Text = "Yeni ödeme fişi: ödeme başına bir teşekkür", AutoSize = true };
    private readonly CheckBox birthday = new() { Name = "automationBirthday", Text = "Doğum günü: doğum gününde bir kutlama", AutoSize = true };
    private readonly CheckBox campaign = new() { Name = "automationCampaign", Text = "Salı kampanyası: her salı bir mesaj", AutoSize = true };
    private readonly CheckedListBox central = new() { Name = "automationCentralOffices", Height = 100, CheckOnClick = true };
    private readonly TextBox campaignText = new() { Name = "automationCampaignText", Multiline = true, Height = 75, MaxLength = 1000, ScrollBars = ScrollBars.Vertical };
    private readonly DateTimePicker startTime = new() { Name = "automationStartTime", Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 90, Value = DateTime.Today.AddHours(9) };
    private readonly DateTimePicker endTime = new() { Name = "automationEndTime", Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 90, Value = DateTime.Today.AddHours(21) };
    private readonly Label windowInfo = new() { Name = "automationWindowInfo", AutoSize = true, MaximumSize = new Size(740, 0) };
    private readonly Button save = new() { Name = "automationSave", Text = "Kaydet ve uygula", AutoSize = true, Height = 36, Enabled = false };
    private readonly Label status = new() { Name = "automationStatus", AutoSize = true, MaximumSize = new Size(740, 0) };
    private bool loading = true;
    internal bool HasUnsavedChanges { get; private set; }
    internal event EventHandler? SettingsSaved;
    internal event EventHandler? EditTemplates;
    internal event EventHandler? CheckRequested;

    internal AutomaticMessagesForm(ReminderSettingsStore store, OfficeOption[] offices)
    {
        this.store = store;
        this.offices = offices;
        Name = "AutomaticMessagesWindow";
        Text = "Otomatik Mesajlar · Merkez hariç tüm ofisler";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(680, 660);
        ClientSize = new Size(800, 820);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScroll = true;
        TableLayoutPanel root = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(18) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Add(Control control) { control.Anchor = AnchorStyles.Left | AnchorStyles.Right; control.Margin = new Padding(4, 5, 4, 5); root.Controls.Add(control); }
        void Label(string text) => Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(740, 0) });
        Add(windowInfo);
        FlowLayoutPanel hours = new() { Name = "automationHours", AutoSize = true, WrapContents = false };
        hours.Controls.Add(new Label { Text = "Gönderim saatleri (Türkiye):", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        hours.Controls.Add(startTime);
        hours.Controls.Add(new Label { Text = "–", AutoSize = true, Margin = new Padding(4, 6, 4, 0) });
        hours.Controls.Add(endTime);
        Add(hours);
        ShowWindow(OfficeAutomationPolicy.DefaultStart, OfficeAutomationPolicy.DefaultEnd);
        Add(enabled); Add(due); Add(legal); Add(execution); Add(periodic); Add(payment); Add(birthday); Add(campaign);
        Label("Kampanya: yalnızca bakiyesi 0, gecikmiş taksiti olmayan, ödeme kaydı bulunan ve normal takip durumu doğrulanan müşteriler. Diğer otomatik bildirimlerde kayıtlı gecikmiş bakiye koşulu korunur.");
        Label("Gönderim yapılmayacak merkez ofisleri işaretleyin. Adında MERKEZ geçen ofisler otomatik olarak hariç tutulur.");
        Add(central);
        Label("Salı kampanya mesajı · Kullanılabilir alanlar: {AdSoyad}, {Ofis}");
        Add(campaignText);
        Button templates = new() { Name = "automationTemplates", Text = "Taksit, avukat, doğum günü ve teşekkür şablonlarını düzenle", AutoSize = true };
        templates.Click += (_, _) => EditTemplates?.Invoke(this, EventArgs.Empty);
        Add(templates);
        Label("Aynı ödeme için tekrar teşekkür gönderilmez. Saat dışında gelen ödemeler sonraki gönderim penceresinde işlenir. Pencere kapatılsa da servis arka planda çalışır.");
        Label("Bilgisayar açık, Windows oturumu ve internet/veritabanı bağlantısı kullanılabilir olmalıdır. Windows açılışında başlatma ve program durursa yeniden açma etkinleştirilir.");
        Add(save);
        Button checkNow = new() { Name = "automationCheckNow", Text = "Şimdi kontrol et", AutoSize = true };
        checkNow.Click += (_, _) =>
        {
            if (loading || HasUnsavedChanges) { SetStatus("Önce seçimlerinizi Kaydet ve uygula ile kaydedin."); return; }
            CheckRequested?.Invoke(this, EventArgs.Empty);
        };
        Add(checkNow); Add(status);
        Controls.Add(root);
        save.Click += async (_, _) => await SaveAsync();
        foreach (CheckBox choice in new[] { enabled, due, legal, execution, periodic, payment, birthday, campaign })
            choice.CheckedChanged += (_, _) => { if (!loading) HasUnsavedChanges = true; };
        central.ItemCheck += (_, _) => { if (!loading) HasUnsavedChanges = true; };
        foreach (DateTimePicker time in new[] { startTime, endTime })
            time.ValueChanged += (_, _) => { if (!loading) HasUnsavedChanges = true; };
        campaignText.TextChanged += (_, _) => { if (!loading) HasUnsavedChanges = true; };
        Shown += async (_, _) => await LoadAsync();
    }

    internal void SetStatus(string text)
    {
        if (!IsDisposed && !string.IsNullOrWhiteSpace(text)) status.Text = text;
    }

    private async Task LoadAsync()
    {
        try
        {
            ReminderSettings settings = await store.LoadAsync();
            if (IsDisposed) return;
            enabled.Checked = settings.Enabled;
            periodic.Checked = settings.PeriodicPlansEnabled;
            due.Checked = settings.DueRemindersEnabled;
            legal.Checked = settings.IncludeLegal; execution.Checked = settings.IncludeExecution;
            payment.Checked = settings.PaymentThanksEnabled; birthday.Checked = settings.BirthdayEnabled;
            campaign.Checked = settings.TuesdayCampaignEnabled; campaignText.Text = settings.TuesdayCampaignTemplate;
            (TimeOnly from, TimeOnly to) = OfficeAutomationPolicy.Window(settings);
            startTime.Value = DateTime.Today.Add(from.ToTimeSpan()); endTime.Value = DateTime.Today.Add(to.ToTimeSpan());
            ShowWindow(from, to);
            foreach (OfficeOption office in offices.Concat(settings.CentralOfficeCodes.Where(code => !offices.Any(o => o.Code == code)).Select(code => new OfficeOption(code, code))))
                central.Items.Add(office, settings.CentralOfficeCodes.Contains(office.Code, StringComparer.OrdinalIgnoreCase) || OfficeAutomationPolicy.IsCentral(office.Code, office.Description));
            loading = false; save.Enabled = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        { SetStatus("Kayıtlı ayarlar okunamadı. Pencereyi yeniden açıp tekrar deneyin."); }
    }

    private static TimeOnly SelectedTime(DateTimePicker picker) => new(picker.Value.Hour, picker.Value.Minute);

    private void ShowWindow(TimeOnly from, TimeOnly to)
    {
        windowInfo.Text = $"Servis sürekli kontrol eder. Tüm otomatik SMS'ler yalnızca {from:HH:mm}–{to:HH:mm} arasında (Türkiye saati) gönderilir. Saatleri aşağıdan değiştirip Kaydet ve uygula ile kaydedin. Merkez ofis hariç mevcut ve yeni tüm ofisler kapsamdadır.";
        Text = $"Otomatik Mesajlar · {from:HH:mm}–{to:HH:mm} · Merkez hariç tüm ofisler";
    }

    private async Task SaveAsync()
    {
        if (loading) return;
        save.Enabled = false;
        try
        {
            string[] codes = central.CheckedItems.Cast<OfficeOption>().Select(office => office.Code).ToArray();
            if ((enabled.Checked || payment.Checked) && codes.Length == 0) throw new ArgumentException("Gönderimden önce merkez ofisi işaretleyin. Ofisler yüklenmediyse veritabanına bağlanıp bu pencereyi yeniden açın.");
            SmsDraftService.ValidateTemplate(campaignText.Text);
            TimeOnly from = SelectedTime(startTime), to = SelectedTime(endTime);
            if (from >= to) throw new ArgumentException("Gönderim başlangıç saati bitiş saatinden önce olmalıdır.");
            await store.UpdateAsync(current => current with { OfficeAutomationPolicy = true, ContinuousActivationVersion = 33,
                CentralOfficeCodes = codes, Enabled = enabled.Checked, DueRemindersEnabled = due.Checked, PeriodicPlansEnabled = periodic.Checked,
                IncludeLegal = legal.Checked, IncludeExecution = execution.Checked, PaymentThanksEnabled = payment.Checked,
                BirthdayEnabled = birthday.Checked, TuesdayCampaignEnabled = campaign.Checked, TuesdayCampaignTemplate = campaignText.Text,
                StartTime = from, EndTime = to, CustomSendWindow = true });
            HasUnsavedChanges = false;
            ShowWindow(from, to);
            SetStatus($"Kaydedildi · {from:HH:mm}–{to:HH:mm} · Merkez hariç tüm ofisler · Arka plan kontrolü açık.");
            SettingsSaved?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        { SetStatus(error is ArgumentException ? error.Message : "Ayarlar kaydedilemedi. Tekrar deneyin."); }
        finally { if (!IsDisposed) save.Enabled = true; }
    }
}
