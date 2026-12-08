using System.Web;
using System.Xml;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using System.Text.RegularExpressions;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Integrations;

/// <summary>Supports PHP SMS and AjansWebSMS send_sms without logging authenticated URLs.</summary>
public sealed class EyfelSoftClient(HttpClient httpClient)
{
    static EyfelSoftClient() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    private readonly HttpClient httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    public async Task<SmsProviderAccount> CheckAsync(EyfelSoftSettings settings,
        CancellationToken cancellationToken = default)
    {
        ValidateActive(settings);
        Uri uri = BuildCheckUri(settings);
        string body = await RequestAsync(uri, cancellationToken).ConfigureAwait(false);
        if (settings.IsAsmx)
        {
            XDocument metadata = ParseXml(body);
            if (metadata.Root?.Name.LocalName != "definitions"
                || !metadata.Descendants().Any(node => node.Name.LocalName == "operation"
                    && (string?)node.Attribute("name") == "send_sms"))
                throw new InvalidDataException(IntegrationText.Get("EyfelSoftInvalidResponse"));
        }
        else if (!body.Contains("GSM", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(IntegrationText.Get("EyfelSoftInvalidResponse"));
        }
        // Reachability does not prove authentication, balance or delivery.
        return new SmsProviderAccount(0, 0, settings.Sender.Length > 0 ? [settings.Sender] : [], false);
    }

    public async Task<string> SendAsync(EyfelSoftSettings settings, string gsm, string message,
        CancellationToken cancellationToken = default)
    {
        Uri uri = BuildSendUri(settings, gsm, message);
        string body = await RequestAsync(uri, cancellationToken).ConfigureAwait(false);
        string result;
        try
        {
            result = body.TrimStart().StartsWith('<') ? ReadXmlResult(body) : body.Trim();
            if (result.StartsWith('"')) result = JsonSerializer.Deserialize<string>(result) ?? "";
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            // An oddly wrapped PHP answer can still carry the service's own success or failure sentence.
            if (settings.IsAsmx) throw Unconfirmed(body, settings);
            result = body.Trim();
        }
        if (string.IsNullOrWhiteSpace(result))
            throw Unconfirmed(body, settings);
        if (HasFailureText(result))
            throw new InvalidDataException(IntegrationText.Format("EyfelSoftApiError", Redact(result, settings)));
        // A 200 response or arbitrary text is not a successful send acknowledgement.
        if (!settings.IsAsmx && ReadMessageId(result).Length == 0 && !IsSuccessText(result))
            throw Unconfirmed(result, settings);
        // The raw acknowledgement is not a delivery receipt.
        return Redact(result, settings);
    }

    private static SmsSendUnconfirmedException Unconfirmed(string response, EyfelSoftSettings settings)
        => new(IntegrationText.Format("SmsResponseUnconfirmedDetail", IntegrationText.Get("SmsResponseUnconfirmed"),
            Redact(response, settings)));

    /// <summary>True when the text holds the PHP service's own "sent successfully" sentence and no failure sentence.</summary>
    internal static bool IsSuccessText(string text)
    {
        string folded = VisibleReply(text);
        if (HasFailureText(text)) return false;
        return new[] { "mesaj basari ile iletildi", "mesaj basariyla iletildi", "mesajiniz basariyla iletildi",
            "mesaj basariyla gonderildi", "mesajiniz basariyla gonderildi", "sms basariyla gonderildi",
            "mesaj basarili bir sekilde gonderildi", "mesajiniz basarili bir sekilde gonderildi" }
            .Any(phrase=>folded.Contains(phrase,StringComparison.Ordinal));
    }

    private static string VisibleReply(string text)
    {
        string visible=HttpUtility.HtmlDecode(text);
        visible=Regex.Replace(visible,@"<(script|style)\b[^>]*>.*?</\1\s*>"," ",RegexOptions.IgnoreCase|RegexOptions.Singleline,TimeSpan.FromSeconds(1));
        visible=Regex.Replace(visible,@"<[^>]*>"," ",RegexOptions.Singleline,TimeSpan.FromSeconds(1));
        return Regex.Replace(SearchQuery.Fold(visible),@"\s+"," ").Trim();
    }

    internal static bool HasFailureText(string text)
    {
        string folded=VisibleReply(text);
        if (folded.Contains("iletilemedi",StringComparison.Ordinal) || folded.Contains("gonderilemedi",StringComparison.Ordinal)
            || folded.Contains("gonderilmedi",StringComparison.Ordinal) || folded.Contains("basarisiz",StringComparison.Ordinal)) return true;
        if (Regex.IsMatch(folded,@"(?:^|[\s""'])(?:hata|error|err)\s*:",RegexOptions.CultureInvariant)
            || Regex.IsMatch(folded,@"^(?:hata|error|err)\b",RegexOptions.CultureInvariant)) return true;
        return Regex.IsMatch(folded,@"""(?:success|issuccess|basarili)""\s*:\s*false\b",RegexOptions.CultureInvariant);
    }

    internal static string ReadMessageId(string result)
        => Regex.Match(result.Trim(), @"\AID\s*:\s*([1-9][0-9]{0,31})\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Groups[1].Value;

    internal static Uri BuildSendUri(EyfelSoftSettings settings, string gsm, string message)
    {
        ValidateActive(settings);
        string phone = SmsDraftService.NormalizePhone(gsm)
            ?? throw new ArgumentException(IntegrationText.Get("EyfelSoftInvalidPhone"));
        if (string.IsNullOrWhiteSpace(message) || message.Length > 1000)
            throw new ArgumentException(IntegrationText.Get("SmsTemplateInvalid"));

        UriBuilder builder = Endpoint(settings);
        var query = HttpUtility.ParseQueryString(builder.Query);
        RemoveSendFields(query);
        // The Ev Dünyası PHP bridge uses the domestic 05… form. Keep canonical 90… numbers in logs and other providers.
        query["gsm"] = settings.UsesEvDunyasiEndpoint ? "0" + phone[2..] : phone;
        if (settings.IsAsmx)
        {
            query["username"] = settings.Username;
            query["password"] = settings.Password;
            query["vendor"] = settings.Vendor;
            query["header"] = settings.Sender;
            query["message"] = message.Trim();
            query["charset"] = "turkish";
            query["startdate"] = "";
            query["exdate"] = "";
        }
        else
        {
            query["mesaj"] = message.Trim();
            if (!settings.UsesEvDunyasiEndpoint && !string.IsNullOrWhiteSpace(settings.Sender)) query["baslik"] = settings.Sender;
        }
        builder.Query = EncodeQuery(query);
        return builder.Uri;
    }

    internal static Uri BuildCheckUri(EyfelSoftSettings settings)
    {
        UriBuilder builder = Endpoint(settings);
        if (settings.IsAsmx)
        {
            builder.Path = builder.Path[..^"/send_sms".Length];
            builder.Query = "WSDL";
        }
        else
        {
            var query = HttpUtility.ParseQueryString(builder.Query);
            RemoveSendFields(query);
            builder.Query = EncodeQuery(query);
        }
        return builder.Uri;
    }

    private static UriBuilder Endpoint(EyfelSoftSettings settings)
    {
        settings.Validate();
        UriBuilder builder = new(settings.EffectiveApiUrl);
        if (settings.IsAsmx && builder.Path.EndsWith(".asmx", StringComparison.OrdinalIgnoreCase))
            builder.Path += "/send_sms";
        return builder;
    }

    private static void RemoveSendFields(System.Collections.Specialized.NameValueCollection query)
    {
        foreach (string field in new[] { "gsm", "mesaj", "baslik", "message", "header",
            "charset", "startdate", "exdate" }) query.Remove(field);
    }

    private static string EncodeQuery(System.Collections.Specialized.NameValueCollection query)
        => string.Join("&", query.AllKeys.Where(key => key is not null)
            .Select(key => Uri.EscapeDataString(key!) + "=" + Uri.EscapeDataString(query[key!] ?? "")));

    private static void ValidateActive(EyfelSoftSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.IsActive) throw new InvalidOperationException(IntegrationText.Get("IntegrationDisabledError"));
        settings.Validate();
    }

    private async Task<string> RequestAsync(Uri uri, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(uri, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(IntegrationText.Format("EyfelSoftHttpError", (int)response.StatusCode),
                    null, response.StatusCode);
            return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException(IntegrationText.Get("IntegrationTimeout")); }
        catch (HttpRequestException exception) when (exception.StatusCode is null)
        {
            throw new HttpRequestException(IntegrationText.Format("EyfelSoftHostError", uri.Host));
        }
    }

    private static XDocument ParseXml(string body)
    {
        try
        {
            using XmlReader reader = XmlReader.Create(new StringReader(body),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader);
        }
        catch (XmlException) { throw new InvalidDataException(IntegrationText.Get("EyfelSoftInvalidResponse")); }
    }

    private static string ReadXmlResult(string body)
    {
        XDocument document = ParseXml(body);
        XElement? result = document.Root?.Name.LocalName == "string" ? document.Root
            : document.Descendants().FirstOrDefault(node => node.Name.LocalName == "send_smsResult");
        return result?.Value.Trim() ?? throw new InvalidDataException(IntegrationText.Get("EyfelSoftInvalidResponse"));
    }

    private static string Redact(string text, EyfelSoftSettings settings)
    {
        foreach (string value in new[] { settings.Password, settings.Username })
        {
            if (value.Length > 0)
                text = text.Replace(value, "***", StringComparison.Ordinal)
                    .Replace(Uri.EscapeDataString(value), "***", StringComparison.OrdinalIgnoreCase);
        }
        return text.Length > 500 ? text[..500] : text;
    }
}
