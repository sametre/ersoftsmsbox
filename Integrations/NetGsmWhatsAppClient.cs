using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Integrations;

public sealed record NetGsmWhatsAppSettings(bool IsActive = false, string Username = "", string Password = "", string Sender = "")
{
    public override string ToString() => $"NetGsmWhatsAppSettings {{ IsActive = {IsActive} }}";
}

internal sealed class NetGsmWhatsAppSettingsStore(string? directory = null)
{
    private readonly IntegrationSettingsStore<NetGsmWhatsAppSettings> store = new("netgsm-whatsapp.dat", () => new(), directory);
    internal Task<NetGsmWhatsAppSettings> LoadAsync(CancellationToken token = default) => store.LoadAsync(token);
    internal Task SaveAsync(NetGsmWhatsAppSettings settings, CancellationToken token = default) => store.SaveAsync(settings, token);
}

public sealed record WhatsAppTemplate(string Name, string Language, string Category, string Text,
    string[] Variables, bool NamedParameters, bool Supported)
{
    public override string ToString() => $"{Name} ({Language}) · {Category}" + (Supported ? "" : " · ek bileşen gerekiyor");
}

public sealed class NetGsmWhatsAppClient(HttpClient http)
{
    private const string Root = "https://whatsappapi.netgsm.com.tr/v1/netgsm/whatsapp";
    private static readonly Regex Variable = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.CultureInvariant);

    public async Task<IReadOnlyList<WhatsAppTemplate>> GetTemplatesAsync(NetGsmWhatsAppSettings settings, CancellationToken token = default)
    {
        using JsonDocument document = await RequestAsync(settings, HttpMethod.Get, "/template/list", null, false, token);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("WhatsApp şablon listesi beklenen biçimde değil.");
        List<WhatsAppTemplate> templates = [];
        foreach (JsonElement item in data.EnumerateArray())
        {
            if (Text(item, "status") != "APPROVED" || !item.TryGetProperty("components", out var components) || components.ValueKind != JsonValueKind.Array) continue;
            var body = components.EnumerateArray().FirstOrDefault(component => Text(component, "type").Equals("BODY", StringComparison.OrdinalIgnoreCase));
            string text = Text(body, "text");
            string[] variables = Variable.Matches(text).Select(match => match.Groups[1].Value.Trim()).Distinct().ToArray();
            if (variables.All(value => int.TryParse(value, out _))) variables = variables.OrderBy(value => int.Parse(value)).ToArray();
            bool supported = text.Length > 0 && Text(item, "category") != "AUTHENTICATION"
                && components.EnumerateArray().All(component => Text(component, "type").Equals("BODY", StringComparison.OrdinalIgnoreCase)
                    || Text(component, "type").Equals("FOOTER", StringComparison.OrdinalIgnoreCase));
            templates.Add(new(Text(item, "name"), Text(item, "language"), Text(item, "category"), text,
                variables, Text(item, "parameter_format") == "NAMED", supported));
        }
        return templates;
    }

    public async Task<string> SendTextAsync(NetGsmWhatsAppSettings settings, string phone, string text, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4096) throw new ArgumentException("WhatsApp mesajı boş olamaz ve en fazla 4096 karakter olabilir.");
        using JsonDocument document = await RequestAsync(settings, HttpMethod.Post, "/messages/text",
            new { to = Normalize(phone), message = text, from = Sender(settings) }, true, token);
        return MessageId(document);
    }

    public async Task<string> SendTemplateAsync(NetGsmWhatsAppSettings settings, string phone, WhatsAppTemplate template,
        IReadOnlyDictionary<string, string> parameters, CancellationToken token = default)
    {
        if (!template.Supported || template.Variables.Any(key => !parameters.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value)))
            throw new ArgumentException("Onaylı metin şablonunu seçin ve tüm değişkenleri doldurun.");
        object? components = template.Variables.Length == 0 ? null : new[] { new { type = "body", parameters = template.Variables.Select(key =>
            template.NamedParameters ? (object)new { type = "text", parameter_name = key, text = parameters[key] }
                : new { type = "text", text = parameters[key] }).ToArray() } };
        using JsonDocument document = await RequestAsync(settings, HttpMethod.Post, "/messages/template",
            new { to = Normalize(phone), template = template.Name, language = template.Language, components, from = Sender(settings) }, true, token);
        return MessageId(document);
    }

    public static string Render(WhatsAppTemplate template, IReadOnlyDictionary<string, string> parameters)
        => Variable.Replace(template.Text, match => parameters.GetValueOrDefault(match.Groups[1].Value.Trim()) ?? match.Value);

    private static string Normalize(string phone) => SmsDraftService.NormalizePhone(phone) ?? throw new ArgumentException("Geçerli bir cep telefonu seçin.");
    private static string? Sender(NetGsmWhatsAppSettings settings) => string.IsNullOrWhiteSpace(settings.Sender) ? null : settings.Sender.Trim();
    private static string Text(JsonElement item, string field)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static string MessageId(JsonDocument document)
    {
        if (!document.RootElement.TryGetProperty("data", out var data)) throw Unconfirmed();
        string id = Text(data, "id");
        if (string.IsNullOrWhiteSpace(id) || id.Length > 200) throw Unconfirmed();
        if (Text(data, "status") is "failed" or "error") throw new InvalidDataException("WhatsApp gönderimi servis tarafından reddedildi.");
        return id;
    }

    private async Task<JsonDocument> RequestAsync(NetGsmWhatsAppSettings settings, HttpMethod method, string path,
        object? payload, bool sending, CancellationToken token)
    {
        if (!settings.IsActive) throw new InvalidOperationException("WhatsApp entegrasyonu kapalı. WhatsApp ayarlarından etkinleştirin.");
        if (string.IsNullOrWhiteSpace(settings.Username) || string.IsNullOrWhiteSpace(settings.Password))
            throw new ArgumentException("Netgsm WhatsApp kullanıcı adı ve şifresini girin.");
        using HttpRequestMessage request = new(method, Root + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.Username + ":" + settings.Password)));
        if (payload is not null) request.Content = JsonContent.Create(payload, options: new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 400 and < 500)
                throw new InvalidDataException($"Netgsm WhatsApp HTTP {(int)response.StatusCode}: hesap yetkisini, bağlı WhatsApp numarasını ve şablon onayını kontrol edin. Gönderim kabul edilmedi.");
            if (!response.IsSuccessStatusCode)
            {
                if (sending) throw Unconfirmed();
                throw new HttpRequestException($"Netgsm WhatsApp HTTP {(int)response.StatusCode}.");
            }
            JsonDocument document;
            try { document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false)); }
            catch (JsonException) { if (sending) throw Unconfirmed(); throw new InvalidDataException("WhatsApp yanıtı beklenen biçimde değil."); }
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("status", out var success)
                || success.ValueKind != JsonValueKind.True)
            {
                bool rejected = document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("status", out var rejectedStatus) && rejectedStatus.ValueKind == JsonValueKind.False;
                document.Dispose();
                if (rejected) throw new InvalidDataException("WhatsApp isteği reddedildi. Hesap ve onaylı şablonu kontrol edin; serbest mesaj için son 24 saatte müşteri mesajı gerekir.");
                if (sending) throw Unconfirmed();
                throw new InvalidDataException("WhatsApp hesap erişimi doğrulanamadı.");
            }
            return document;
        }
        catch (HttpRequestException) when (sending) { throw Unconfirmed(); }
        catch (OperationCanceledException) when (sending && !token.IsCancellationRequested) { throw Unconfirmed(); }
    }
    private static SmsSendUnconfirmedException Unconfirmed() => new("WhatsApp gönderim sonucu belirsiz. Yeniden göndermeden önce Netgsm WhatsApp geçmişini kontrol edin.");
}
