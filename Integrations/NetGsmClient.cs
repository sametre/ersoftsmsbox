using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Integrations;

public sealed partial class NetGsmClient
{
    private readonly HttpClient http;
    private readonly NetGsmTokenStore tokens;
    public NetGsmClient(HttpClient httpClient) : this(httpClient, new NetGsmTokenStore()) { }
    internal NetGsmClient(HttpClient httpClient, NetGsmTokenStore tokens)
    {
        http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.tokens = tokens;
    }

    public async Task<SmsProviderAccount> CheckAsync(SmsProviderDraft settings, CancellationToken cancellationToken = default)
    {
        Validate(settings, requireSender: false);
        using JsonDocument document = await RequestAsync(settings,
            () => new(HttpMethod.Get, "https://ext-api.netgsm.com.tr/sms/v3/senders"), false, cancellationToken).ConfigureAwait(false);
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("senders", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(IntegrationText.Get("NetGsmInvalidResponse"));
        string[] senders = list.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("usable", out var usable) && usable.ValueKind == JsonValueKind.True
                && item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            .Select(item => item.GetProperty("name").GetString()!).Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();
        if (senders.Length == 0) throw new InvalidDataException("Netgsm hesabında kullanılabilir SMS başlığı bulunamadı.");
        if (!string.IsNullOrEmpty(settings.Sender) && !senders.Contains(settings.Sender, StringComparer.Ordinal))
            throw new InvalidDataException("Gönderici başlığı Netgsm hesabındaki kullanılabilir başlıklarla eşleşmiyor: " + string.Join(", ", senders));
        return new SmsProviderAccount(0, 0, senders);
    }

    public async Task<string> SendAsync(SmsProviderDraft settings, string phone, string message,
        CancellationToken cancellationToken = default, bool campaign = false)
    {
        Validate(settings, requireSender: true);
        string normalized = SmsDraftService.NormalizePhone(phone)
            ?? throw new ArgumentException(IntegrationText.Get("EyfelSoftInvalidPhone"));
        if (string.IsNullOrWhiteSpace(message) || message.Length > 1000)
            throw new ArgumentException(IntegrationText.Get("SmsTemplateInvalid"));
        using JsonDocument document = await RequestAsync(settings, () => new(HttpMethod.Post, NetGsmSettings.ApiUrl)
        {
            Content = JsonContent.Create(new
            {
                sender = settings.Sender,
                messages = new[] { new { text = message.Trim(), recipient = "+" + normalized } },
                encoding = SmsTextInfo.Analyze(message).Encoding switch
                {
                    SmsEncoding.Unicode => "UNICODE",
                    SmsEncoding.Turkish => "TURKISH",
                    _ => "DEFAULT"
                },
                appName = "ERSoftSMSBox",
                iysFilter = campaign ? "BRAND" : "NONE"
            })
        }, true, cancellationToken).ConfigureAwait(false);
        JsonElement root = document.RootElement;
        string jobId = root.TryGetProperty("jobId", out JsonElement id) && id.ValueKind == JsonValueKind.String ? id.GetString()! : "";
        bool accepted = root.TryGetProperty("accepted", out JsonElement count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out int number) && number == 1;
        bool rejected = !root.TryGetProperty("rejected", out JsonElement rejectedCount) || rejectedCount.ValueKind != JsonValueKind.Number || !rejectedCount.TryGetInt32(out int failures) || failures != 0;
        string status = root.TryGetProperty("status", out JsonElement state) && state.ValueKind == JsonValueKind.String ? state.GetString()! : "";
        if (!IsTaskId(jobId) || !accepted || rejected || status is not ("QUEUED" or "SCHEDULED")) throw Unconfirmed();
        return "ID: " + jobId;
    }

    internal static string ReadMessageId(string response)
        => response.StartsWith("ID: ", StringComparison.Ordinal) && IsTaskId(response[4..]) ? response[4..] : "";

    private static bool IsTaskId(string value)
        => Regex.IsMatch(value, @"\A[1-9][0-9]{0,63}\z", RegexOptions.CultureInvariant)
            || Guid.TryParseExact(value, "D", out Guid id) && id != Guid.Empty;

    private async Task<JsonDocument> RequestAsync(SmsProviderDraft settings, Func<HttpRequestMessage> create,
        bool sending, CancellationToken cancellationToken)
    {
        // Authentication completes before an SMS request, so a token error is a definite non-send.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            string access = await tokens.GetAsync(http, settings.ApiKey!, cancellationToken).ConfigureAwait(false);
            using HttpRequestMessage request = create();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                using HttpResponseMessage response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    // 401 explicitly rejects the request; refresh and retry only once.
                    await tokens.InvalidateAsync(access, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode is >= 400 and < 500)
                    {
                        string? code = null;
                        try
                        {
                            using JsonDocument error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
                            if (error.RootElement.ValueKind == JsonValueKind.Object && error.RootElement.TryGetProperty("code", out var value)
                                && value.ValueKind == JsonValueKind.String) code = value.GetString();
                        }
                        catch (JsonException) { }
                        if (code == "REJECTED_IYS") throw new InvalidDataException("Netgsm kampanyayı kabul etmedi: gönderici başlığının İYS marka bilgilerini ve ticari gönderim erişimini Netgsm panelinden tamamlayın.");
                        throw new InvalidDataException($"Netgsm HTTP {(int)response.StatusCode}: API erişimi, başlık, alıcı ve mesaj bilgilerini kontrol edin. Gönderim kabul edilmedi.");
                    }
                    if (sending) throw Unconfirmed();
                    throw new HttpRequestException($"Netgsm HTTP {(int)response.StatusCode} hatası.", null, response.StatusCode);
                }
                try
                {
                    JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
                    if (document.RootElement.ValueKind != JsonValueKind.Object || sending && response.StatusCode != HttpStatusCode.Accepted)
                    {
                        document.Dispose();
                        throw new JsonException();
                    }
                    return document;
                }
                catch (JsonException)
                {
                    if (sending) throw Unconfirmed();
                    throw new InvalidDataException(IntegrationText.Get("NetGsmInvalidResponse"));
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { throw new TimeoutException(IntegrationText.Get("IntegrationTimeout")); }
            catch (HttpRequestException) when (sending)
            { throw Unconfirmed(); }
        }
        throw new InvalidDataException("Netgsm API yetkilendirmesi başarısız; SMS gönderilmedi.");
    }

    private static SmsSendUnconfirmedException Unconfirmed()
        => new("Netgsm gönderim sonucu belirsiz. Tekrar göndermeden önce Netgsm panelindeki raporları kontrol edin.");

    private static void Validate(SmsProviderDraft settings, bool requireSender)
    {
        if (!settings.IsActive) throw new InvalidOperationException(IntegrationText.Get("IntegrationDisabledError"));
        if (string.IsNullOrWhiteSpace(settings.ApiKey)) throw new ArgumentException("Netgsm API anahtarını girin.");
        if (requireSender && string.IsNullOrWhiteSpace(settings.Sender))
            throw new ArgumentException("Netgsm onaylı gönderici başlığını girin veya bağlantı kontrolüyle sorgulayın.");
    }
}
