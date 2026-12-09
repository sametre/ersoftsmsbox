using System.Net;
using System.Text;
using System.Web;
using ERSoftSMSBox.Integrations;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
[SetUICulture("tr-TR")]
public class EyfelSoftClientTests
{
    private static readonly EyfelSoftSettings Active = new(true);

    [Test]
    public async Task WhenSmsIsSentThenOnlyTheEvDunyasiEndpointReceivesNumberAndMessage()
    {
        using RecordingHandler handler = new("Mesaj basari ile iletildi.");
        using HttpClient http = new(handler);
        await new EyfelSoftClient(http).SendAsync(Active, "05321234567", "Test");
        var query = HttpUtility.ParseQueryString(handler.Uri!.Query);
        Assert.Multiple(() =>
        {
            Assert.That(handler.Method, Is.EqualTo(HttpMethod.Get));
            Assert.That(handler.Uri.GetLeftPart(UriPartial.Path), Is.EqualTo(EyfelSoftSettings.ApiUrl));
            Assert.That(query.AllKeys, Is.EquivalentTo(new[] { "gsm", "mesaj" }));
            Assert.That(query["gsm"], Is.EqualTo("05321234567"));
            Assert.That(query["mesaj"], Is.EqualTo("Test"));
        });
    }

    [TestCase("05321234567")]
    [TestCase("+90 (532) 123 45 67")]
    [TestCase("905321234567")]
    [TestCase("00905321234567")]
    [TestCase("5321234567")]
    public async Task EvDunyasiAlwaysReceivesDomesticPhoneFormat(string phone)
    {
        using RecordingHandler handler = new("Mesaj basari ile iletildi.");
        using HttpClient http = new(handler);
        await new EyfelSoftClient(http).SendAsync(Active, phone, "Test");
        Assert.That(HttpUtility.ParseQueryString(handler.Uri!.Query)["gsm"], Is.EqualTo("05321234567"));
    }

    [Test]
    public async Task WhenTheMessageHasTurkishAndReservedCharactersThenTheyAreEncodedOnce()
    {
        using RecordingHandler handler = new("Mesaj basari ile iletildi.");
        using HttpClient http = new(handler);
        string message = "ç Ç ğ Ğ ı İ ö Ö ş Ş ü Ü & + % ? # =\r\nİkinci satır";
        await new EyfelSoftClient(http).SendAsync(Active, "05321234567", message);
        Assert.Multiple(() =>
        {
            Assert.That(HttpUtility.ParseQueryString(handler.Uri!.Query)["mesaj"], Is.EqualTo(message));
            Assert.That(handler.Uri.AbsoluteUri, Does.Contain("%C3%A7%20").And.Not.Contain("%25C3"));
        });
    }

    [TestCase("905321234567\"Mesaj basari ile iletildi pencereyi kapatabilirsiniz.\"")]
    [TestCase("\"Mesaj basari ile iletildi.\"")]
    [TestCase("﻿\"Mesaj basari ile iletildi.\"")]
    public async Task WhenTheServiceConfirmsThenItsSentenceIsReturned(string body)
    {
        using RecordingHandler handler = new(body);
        using HttpClient http = new(handler);
        string result = await new EyfelSoftClient(http).SendAsync(Active, "05321234567", "Test");
        Assert.That(result, Does.Contain("Mesaj basari ile iletildi"));
    }

    [TestCase("\"Hata : Yetersiz bakiye.\"")]
    [TestCase("﻿\"Hata : GSM no eksik.\"")]
    [TestCase("Hata : Yanlış parola")]
    public void WhenTheServiceRejectsThenTheMessageIsReportedAsFailedWithItsAnswer(string body)
    {
        using RecordingHandler handler = new(body);
        using HttpClient http = new(handler);
        InvalidDataException? exception = Assert.ThrowsAsync<InvalidDataException>(
            () => new EyfelSoftClient(http).SendAsync(Active, "05321234567", "Test"));
        Assert.That(exception!.Message, Does.StartWith("Eyfelsoft API hatası:"));
        // Culture-aware "contains" ignores U+FEFF, so the byte-order mark is checked ordinally.
        Assert.That(exception.Message.Contains('﻿'), Is.False);
    }

    [TestCase("<html><body>Login</body></html>")]
    [TestCase("905321234567Mesaj iletilemedi lutfen tekrar deneyin.")]
    [TestCase("")]
    [TestCase("OK")]
    [TestCase("\"unterminated")]
    [TestCase("{\"error\":\"quota exceeded\"}")]
    public void WhenTheResponseDoesNotConfirmTheRequestThenItRemainsUnconfirmed(string body)
    {
        using RecordingHandler handler = new(body);
        using HttpClient http = new(handler);
        Assert.ThrowsAsync<SmsSendUnconfirmedException>(() => new EyfelSoftClient(http).SendAsync(Active, "05321234567", "Test"));
    }

    [TestCase("Mesajınız başarı ile iletildi.")]
    [TestCase("SMS'iniz değil",false)]
    [TestCase("Mesajınız başarılı olarak gönderildi.")]
    [TestCase("ID:12345678")]
    [TestCase("<string xmlns=\"http://g.iletimx.com/sms_soap/\">ID:12345678</string>")]
    public void AdditionalAcknowledgementsHaveTheSameMeaningInLiveAndHistoricalResults(string body,bool accepted=true)
        =>Assert.That(EyfelSoftClient.IsSuccessText(body),Is.EqualTo(accepted));

    [Test]
    public void WhenTheServiceAnswersWithAnHttpErrorThenTheStatusIsReported()
    {
        using RecordingHandler handler = new("") { Status = HttpStatusCode.ServiceUnavailable };
        using HttpClient http = new(handler);
        HttpRequestException? exception = Assert.ThrowsAsync<HttpRequestException>(
            () => new EyfelSoftClient(http).SendAsync(Active, "05321234567", "Test"));
        Assert.That(exception!.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(exception.Message, Does.Contain("503"));
    }

    [Test]
    public async Task WhenConnectionIsCheckedThenNoMessageOrRecipientIsSent()
    {
        using RecordingHandler handler = new("﻿\"Hata : GSM no eksik.\"");
        using HttpClient http = new(handler);
        SmsProviderAccount account = await new EyfelSoftClient(http).CheckAsync(Active);
        Assert.Multiple(() =>
        {
            Assert.That(handler.Uri!.AbsoluteUri, Is.EqualTo(EyfelSoftSettings.ApiUrl));
            Assert.That(handler.Uri.Query, Is.Empty);
            Assert.That(account.CredentialsVerified, Is.False);
        });
    }

    [TestCase(false, "05321234567")]
    [TestCase(true, "invalid")]
    public void WhenInactiveOrPhoneIsInvalidThenNetworkIsNotCalled(bool active, string phone)
    {
        using RecordingHandler handler = new("Mesaj basari ile iletildi.");
        using HttpClient http = new(handler);
        Assert.CatchAsync<Exception>(() => new EyfelSoftClient(http).SendAsync(new EyfelSoftSettings(active), phone, "Test"));
        Assert.That(handler.Uri, Is.Null);
    }

    private sealed class RecordingHandler(string body) : HttpMessageHandler
    {
        internal Uri? Uri { get; private set; }
        internal HttpMethod? Method { get; private set; }
        internal HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            Method = request.Method;
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(body, Encoding.UTF8) });
        }
    }
}
