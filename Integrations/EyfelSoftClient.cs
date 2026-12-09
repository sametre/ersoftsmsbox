using System.Text;
using System.Text.Json;
using System.Web;
using System.Text.RegularExpressions;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Integrations;

/// <summary>Sends SMS through the Eyfelsoft Ev Dünyası PHP endpoint.</summary>
public sealed class EyfelSoftClient(HttpClient httpClient)
{
    static EyfelSoftClient() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    private readonly HttpClient httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    /// <summary>
    /// Calls the endpoint without a number or message, so nothing is sent. Reachability does not prove balance or delivery.
    /// </summary>
    public async Task<SmsProviderAccount> CheckAsync(EyfelSoftSettings settings,
        CancellationToken cancellationToken = default)
    {
        ValidateActive(settings);
        string body = await RequestAsync(new Uri(EyfelSoftSettings.ApiUrl), cancellationToken).ConfigureAwait(false);
        if (!body.Contains("GSM", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(IntegrationText.Get("EyfelSoftInvalidResponse"));
        return new SmsProviderAccount(0, 0, [], false);
    }

    public async Task<string> SendAsync(EyfelSoftSettings settings, string gsm, string message,
        CancellationToken cancellationToken = default)
    {
        Uri uri = BuildSendUri(settings, gsm, message);
        string body = await RequestAsync(uri, cancellationToken).ConfigureAwait(false);
        string result = body.Trim().TrimStart('﻿').Trim();
        if (result.StartsWith('"'))
        {
            // An oddly quoted answer can still carry the service's own success or failure sentence.
            try { result = JsonSerializer.Deserialize<string>(result) ?? ""; }
            catch (JsonException) { }
        }
        if (string.IsNullOrWhiteSpace(result))
            throw Unconfirmed(body);
        if (IsAmbiguousLegacyReply(result)) throw Unconfirmed(result);
        if (HasFailureText(result))
            throw new InvalidDataException(IntegrationText.Format("EyfelSoftApiError", Shorten(result)));
        // A 200 response or arbitrary text is not a successful send acknowledgement.
        if (!IsSuccessText(result))
            throw Unconfirmed(result);
        // The acknowledgement is not a delivery receipt.
        return Shorten(result);
    }

    private static SmsSendUnconfirmedException Unconfirmed(string response)
        => new(IntegrationText.Format("SmsResponseUnconfirmedDetail", IntegrationText.Get("SmsResponseUnconfirmed"),
            Shorten(response)));

    /// <summary>True when the text holds the service's own "sent successfully" sentence and no failure sentence.</summary>
    internal static bool IsSuccessText(string text)
    {
        string folded = VisibleReply(text);
        if (HasFailureText(text)) return false;
        return ReadMessageId(text).Length>0 || Regex.IsMatch(folded,
            @"(?<!\p{L})(?:mesaj(?:iniz)?|sms(?:iniz)?)\s+(?:basari\s+ile|basariyla|basarili(?:\s+bir\s+sekilde|\s+olarak)?)\s+(?:iletildi|gonderildi)\b",
            RegexOptions.CultureInvariant);
    }

    internal static string ReadMessageId(string result)
        => Regex.Match(VisibleReply(result).Trim(' ','"','\''),@"\AID\s*:\s*([1-9][0-9]{0,31})\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant).Groups[1].Value;

    internal static bool IsAmbiguousLegacyReply(string text)
        => Regex.IsMatch(VisibleReply(text).Trim(' ','"','\''),
            @"\A(?:[+0-9() -]{10,22})?[""']?\s*mesaj iletilemedi lutfen tekrar deneyin[.!]?\s*[""']?\z",RegexOptions.CultureInvariant);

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

    internal static Uri BuildSendUri(EyfelSoftSettings settings, string gsm, string message)
    {
        ValidateActive(settings);
        string phone = SmsDraftService.NormalizePhone(gsm)
            ?? throw new ArgumentException(IntegrationText.Get("EyfelSoftInvalidPhone"));
        if (string.IsNullOrWhiteSpace(message) || message.Length > 1000)
            throw new ArgumentException(IntegrationText.Get("SmsTemplateInvalid"));
        // The Ev Dünyası endpoint takes the domestic 05… form; logs keep the canonical 90… number.
        return new UriBuilder(EyfelSoftSettings.ApiUrl)
        {
            Query = "gsm=" + Uri.EscapeDataString("0" + phone[2..]) + "&mesaj=" + Uri.EscapeDataString(message.Trim())
        }.Uri;
    }

    private static void ValidateActive(EyfelSoftSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.IsActive) throw new InvalidOperationException(IntegrationText.Get("IntegrationDisabledError"));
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

    private static string Shorten(string text) => text.Length > 500 ? text[..500] : text;
}
