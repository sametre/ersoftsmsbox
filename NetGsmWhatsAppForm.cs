using System.Security.Cryptography;
using System.Text.Json;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using ComboBox = System.Windows.Forms.ComboBox;

namespace ERSoftSMSBox;

internal sealed class NetGsmWhatsAppForm : XtraForm
{
    private const string Provider = "Netgsm WhatsApp";
    private readonly NetGsmWhatsAppSettingsStore store;
    private readonly HttpClient http;
    private readonly SmsLogStore logs;
    private readonly IReadOnlyList<SmsRecipient> recipients;
    private readonly Func<SmsRecipient, bool, CancellationToken, Task<bool>> validate;
    private readonly CheckBox active = new() { Name = "whatsAppActive", Text = "WhatsApp Business API etkin", AutoSize = true };
    private readonly TextBox username = new() { Name = "whatsAppUsername", Width = 200 };
    private readonly TextBox password = new() { Name = "whatsAppPassword", Width = 200, UseSystemPasswordChar = true };
    private readonly TextBox sender = new() { Name = "whatsAppSender", Width = 180 };
    private readonly ComboBox cloud = new() { Name = "whatsAppCloudTemplate", DropDownStyle = ComboBoxStyle.DropDownList, Width = 450 };
    private readonly ComboBox local = new() { Name = "whatsAppLocalTemplate", DropDownStyle = ComboBoxStyle.DropDownList, Width = 450 };
    private readonly CheckBox freeText = new() { Name = "whatsAppFreeText", Text = "Serbest metin (yalnızca son 24 saatte bize yazan müşteriler)", AutoSize = true };
    private readonly CheckBox campaign = new() { Name = "whatsAppCampaign", Text = "Kampanya: bakiye 0 ve gecikmesi olmayan müşteriler", AutoSize = true, Checked = true };
    private readonly DataGridView parameters = new() { Name = "whatsAppParameters", Height = 130, Dock = DockStyle.Fill,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill };
    private readonly TextBox message = new() { Name = "whatsAppMessage", Multiline = true, Height = 90, MaxLength = 1000, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    private readonly Label status = new() { Name = "whatsAppStatus", AutoSize = true, MaximumSize = new Size(850, 0) };
    private readonly Button check = new() { Name = "whatsAppCheck", Text = "Kaydet ve şablonları getir", AutoSize = true };
    private readonly Button send = new() { Name = "whatsAppSend", Text = "Seçilenlere WhatsApp gönder…", AutoSize = true };
    private readonly Button stop = new() { Text = "Gönderimi durdur", Enabled = false, AutoSize = true };
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? sending;
    private bool busy;
    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal Func<int, bool>? ConfirmSendOverride { get; set; }

    internal NetGsmWhatsAppForm(NetGsmWhatsAppSettingsStore store, HttpClient http, SmsLogStore logs,
        IReadOnlyList<SmsRecipient> recipients, IReadOnlyList<CustomerTemplateOption> templates,
        Func<SmsRecipient, bool, CancellationToken, Task<bool>> validate)
    {
        this.store = store; this.http = http; this.logs = logs; this.recipients = recipients; this.validate = validate;
        Name = "netGsmWhatsAppForm"; Text = "WhatsApp Business · Netgsm";
        Size = new Size(940, 850); MinimumSize = new Size(800, 650); StartPosition = FormStartPosition.CenterParent; AutoScroll = true;
        TableLayoutPanel root = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(14) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void Add(Control control) { control.Anchor = AnchorStyles.Left | AnchorStyles.Right; control.Margin = new Padding(4, 5, 4, 5); root.Controls.Add(control); }
        Add(new Label { AutoSize = true, Text = $"{recipients.Count:n0} seçili müşteri · SMS gönderimleri mevcut Netgsm SMS hesabından devam eder." });
        Add(active);
        FlowLayoutPanel account = new() { AutoSize = true, WrapContents = true };
        account.Controls.AddRange([new Label { Text = "Kullanıcı adı", AutoSize = true }, username, new Label { Text = "Şifre", AutoSize = true }, password,
            new Label { Text = "Gönderen (isteğe bağlı)", AutoSize = true }, sender, check]); Add(account);
        Add(new Label { AutoSize = true, Text = "Toplu kampanya için WhatsApp tarafından onaylanmış MARKETING şablonunu seçin. Bağlantı bilgileri bu Windows kullanıcısı için şifreli saklanır." });
        Add(cloud); Add(campaign);
        parameters.Columns.Add(new DataGridViewTextBoxColumn { Name = "Variable", HeaderText = "Şablon değişkeni", ReadOnly = true, FillWeight = 30 });
        parameters.Columns.Add(new DataGridViewTextBoxColumn { Name = "Value", HeaderText = "Değer / müşteri alanı (örn. {AdSoyad}, {Ofis})", FillWeight = 70 });
        Add(parameters); Add(freeText); Add(local); Add(message);
        local.Items.AddRange(templates.ToArray());
        local.SelectedIndexChanged += (_, _) => { if (local.SelectedItem is CustomerTemplateOption option) message.Text = option.Text; };
        if (local.Items.Count > 0) local.SelectedIndex = 0;
        cloud.SelectedIndexChanged += (_, _) =>
        {
            parameters.Rows.Clear();
            if (cloud.SelectedItem is not WhatsAppTemplate template) return;
            foreach (string variable in template.Variables) parameters.Rows.Add(variable, "");
            campaign.Checked = template.Category == "MARKETING";
            if (!freeText.Checked) message.Text = template.Text;
        };
        freeText.CheckedChanged += (_, _) => UpdateControls();
        Add(new Label { AutoSize = true, Text = "Onaylı şablon içeriği WhatsApp'ta yönetilir. Yerel SMS şablonları serbest metin modunda kullanılabilir. Gönderim kabulü teslim edildiği anlamına gelmez." });
        FlowLayoutPanel actions = new() { AutoSize = true }; actions.Controls.AddRange([send, stop]); Add(actions); Add(status);
        check.Click += (_, _) => Completion = RunAsync(CheckAsync);
        send.Click += (_, _) => Completion = RunAsync(SendAsync);
        stop.Click += (_, _) => sending?.Cancel();
        Controls.Add(root);
        Shown += (_, _) => Completion = RunAsync(async () =>
        {
            NetGsmWhatsAppSettings settings = await store.LoadAsync(lifetime.Token);
            active.Checked = settings.IsActive; username.Text = settings.Username; password.Text = settings.Password; sender.Text = settings.Sender;
            status.Text = "WhatsApp bağlantı bilgilerini girip şablonları getirin. Gönderim için müşteri tablosundan alıcıları seçebilirsiniz.";
        });
        FormClosing += (_, _) => { sending?.Cancel(); lifetime.Cancel(); };
        FormClosed += (_, _) => http.Dispose();
        UpdateControls();
    }

    private NetGsmWhatsAppSettings ReadSettings() => new(active.Checked, username.Text.Trim(), password.Text, sender.Text.Trim());
    private void UpdateControls()
    {
        check.Enabled = !busy; send.Enabled = !busy && recipients.Count > 0;
        username.Enabled = password.Enabled = sender.Enabled = active.Enabled = !busy;
        freeText.Enabled = cloud.Enabled = campaign.Enabled = !busy;
        parameters.Enabled = !busy && !freeText.Checked;
        local.Enabled = !busy && freeText.Checked; message.ReadOnly = !freeText.Checked || busy;
    }
    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return; busy = true; UpdateControls();
        try { await action(); }
        catch (OperationCanceledException) { if (!IsDisposed) status.Text = "WhatsApp işlemi durduruldu. Belirsiz kayıtları tekrar göndermeden önce Netgsm geçmişini kontrol edin."; }
        catch (Microsoft.Data.SqlClient.SqlException)
        { if (!IsDisposed) status.Text = "Müşteri bilgileri doğrulanamadı; WhatsApp gönderimi durduruldu. Veritabanı bağlantısını kontrol edin."; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or HttpRequestException or JsonException or CryptographicException)
        { if (!IsDisposed) status.Text = error.Message; }
        finally { busy = false; if (!IsDisposed) { stop.Enabled = false; UpdateControls(); } }
    }
    private async Task CheckAsync()
    {
        NetGsmWhatsAppSettings settings = ReadSettings();
        await store.SaveAsync(settings, lifetime.Token);
        var templates = await new NetGsmWhatsAppClient(http).GetTemplatesAsync(settings, lifetime.Token);
        if (IsDisposed) return;
        cloud.Items.Clear(); cloud.Items.AddRange(templates.Where(template => template.Supported).ToArray());
        if (cloud.Items.Count > 0) cloud.SelectedIndex = 0;
        status.Text = $"WhatsApp bağlantısı doğrulandı · {cloud.Items.Count:n0} kullanılabilir onaylı metin şablonu.";
    }
    private async Task SendAsync()
    {
        NetGsmWhatsAppSettings settings = ReadSettings();
        if (!settings.IsActive || string.IsNullOrWhiteSpace(settings.Username) || string.IsNullOrWhiteSpace(settings.Password))
            throw new ArgumentException("WhatsApp Business API ayarlarını tamamlayıp etkinleştirin.");
        WhatsAppTemplate? template = freeText.Checked ? null : cloud.SelectedItem as WhatsAppTemplate;
        if (!freeText.Checked && template is null) throw new ArgumentException("Önce bağlantı kontrolü yapıp onaylı WhatsApp şablonunu seçin.");
        if (template?.Category == "MARKETING") campaign.Checked = true;
        bool marketing = campaign.Checked;
        SmsRecipient[] chosen = recipients.Where(BulkCustomerPolicy.Allows).Where(customer => !marketing || CampaignEligibility.Allows(customer)).ToArray();
        if (chosen.Length == 0) throw new ArgumentException("Seçimde bu mesaj için uygun müşteri bulunmuyor.");
        parameters.EndEdit();
        Dictionary<string, string> mappings = template is null ? [] : parameters.Rows.Cast<DataGridViewRow>()
            .ToDictionary(row => Convert.ToString(row.Cells[0].Value)!, row => Convert.ToString(row.Cells[1].Value) ?? "");
        if (template is not null && template.Variables.Any(key => !mappings.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value)))
            throw new ArgumentException("WhatsApp şablonunun tüm değişkenlerine değer veya müşteri alanı girin.");
        if (template is null) SmsDraftService.ValidateTemplate(message.Text);
        foreach (string mapping in mappings.Values) SmsDraftService.ValidateTemplate(mapping);
        if (!(ConfirmSendOverride?.Invoke(chosen.Length) ?? XtraMessageBox.Show(this, $"{chosen.Length:n0} müşteriye WhatsApp mesajı gönderilsin mi?\nKampanya koşulları ve alıcı bilgileri gönderim öncesinde yeniden kontrol edilecek.", Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)) return;
        await store.SaveAsync(settings, lifetime.Token);
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        sending = cancellation; stop.Enabled = true;
        var history = await logs.ReadAsync(DateTime.Now.AddDays(-1), null, cancellation.Token);
        if (history.UnreadableCount > 0) throw new InvalidDataException("Mesaj geçmişi okunamıyor; mükerrer gönderimi önlemek için işlem durdu.");
        HashSet<(string Phone, string Text)> prior = history.Entries.Where(entry => entry.Source == "WhatsApp" && entry.Status is SmsLogStatus.Sent or SmsLogStatus.Unknown)
            .Select(entry => (entry.Phone, entry.Message)).ToHashSet();
        var shared = chosen.GroupBy(customer => SmsDraftService.NormalizePhone(customer.Phone)).Where(group => group.Key is not null && group.Count() > 1).Select(group => group.Key!).ToHashSet();
        NetGsmWhatsAppClient client = new(http); int accepted = 0, failed = 0, unknown = 0, skipped = recipients.Count - chosen.Length;
        string batch = Guid.NewGuid().ToString("N");
        try
        {
            foreach (SmsRecipient customer in chosen)
            {
                if (cancellation.IsCancellationRequested) break;
                string? phone = SmsDraftService.NormalizePhone(customer.Phone);
                if (phone is null || shared.Contains(phone)) { skipped++; continue; }
                var values = mappings.ToDictionary(pair => pair.Key, pair => SmsDraftService.Render(customer, pair.Value));
                string text = template is null ? SmsDraftService.Render(customer, message.Text) : NetGsmWhatsAppClient.Render(template, values);
                if (prior.Contains((phone, text)) || !await validate(customer, marketing, cancellation.Token)) { skipped++; continue; }
                SmsLogEntry entry = new(Guid.NewGuid(), DateTime.Now, batch, Provider, customer.CustomerCode, customer.FullName,
                    customer.OfficeCode, customer.OfficeDescription, phone, text, SmsLogStatus.Unknown, "WhatsApp servis yanıtı bekleniyor.",
                    Source: "WhatsApp", CategoryKey: marketing ? "Campaign" : "", PlanName: template?.Name ?? "Serbest metin");
                await logs.AppendAsync([entry], CancellationToken.None);
                try
                {
                    string id = template is null ? await client.SendTextAsync(settings, phone, text, cancellation.Token)
                        : await client.SendTemplateAsync(settings, phone, template, values, cancellation.Token);
                    entry = entry with { Status = SmsLogStatus.Sent, Detail = "WhatsApp gönderimi kabul edildi; teslim durumu Netgsm WhatsApp geçmişinden izlenir.", ProviderMessageId = id };
                    accepted++; prior.Add((phone, text));
                }
                catch (Exception error) when (error is SmsSendUnconfirmedException or OperationCanceledException or HttpRequestException)
                { entry = entry with { Status = SmsLogStatus.Unknown, Detail = "WhatsApp gönderim sonucu belirsiz; Netgsm geçmişini kontrol edin." }; unknown++; }
                catch (Exception error) when (error is InvalidDataException or ArgumentException or InvalidOperationException)
                { entry = entry with { Status = SmsLogStatus.Failed, Detail = error.Message }; failed++; }
                await logs.AppendAsync([entry], CancellationToken.None);
                if (!IsDisposed) status.Text = $"WhatsApp: {accepted} kabul · {failed} başarısız · {unknown} belirsiz · {skipped} kapsam dışı.";
                if (entry.Status != SmsLogStatus.Sent) break;
                try { await Task.Delay(150, cancellation.Token); } catch (OperationCanceledException) { break; }
            }
        }
        finally { sending = null; }
    }
}
