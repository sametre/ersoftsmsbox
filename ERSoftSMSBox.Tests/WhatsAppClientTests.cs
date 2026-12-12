using System.Net;
using System.Text.Json;
using ERSoftSMSBox.Integrations;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class WhatsAppClientTests
{
    private static readonly NetGsmWhatsAppSettings Active = new(true, "private-user", "private-password");
    private const string Accepted = """{"status":true,"data":{"id":"a7079e68-a71d-4230-a232-762cdd01e261","status":"sending"}}""";

    [Test]
    public async Task TextUsesAuthenticatedPostAndKeepsCredentialsOutOfTheUrlAndBody()
    {
        using Handler handler = new(Accepted); using HttpClient http = new(handler);
        string id = await new NetGsmWhatsAppClient(http).SendTextAsync(Active, "0542 289 57 97", "Türkçe mesaj & kampanya");
        using JsonDocument body = JsonDocument.Parse(handler.Body);
        Assert.That(handler.Url!.AbsoluteUri, Is.EqualTo("https://whatsappapi.netgsm.com.tr/v1/netgsm/whatsapp/messages/text"));
        Assert.That(handler.Auth, Does.StartWith("Basic "));
        Assert.That(handler.Body, Does.Not.Contain("private-password").And.Not.Contain("private-user"));
        Assert.That(body.RootElement.GetProperty("to").GetString(), Is.EqualTo("905422895797"));
        Assert.That(body.RootElement.GetProperty("message").GetString(), Is.EqualTo("Türkçe mesaj & kampanya"));
        Assert.That(id, Is.EqualTo("a7079e68-a71d-4230-a232-762cdd01e261"));
    }

    [Test]
    public async Task ApprovedCloudTemplatesAndVariablesAreLoadedWithoutSending()
    {
        using Handler handler = new("""{"status":true,"data":[{"name":"kampanya","language":"tr","category":"MARKETING","status":"APPROVED","components":[{"type":"BODY","text":"Merhaba {{1}}, {{2}} mağazamıza bekleriz."}]},{"name":"pending","status":"PENDING","components":[]}]}""");
        using HttpClient http = new(handler);
        var templates = await new NetGsmWhatsAppClient(http).GetTemplatesAsync(Active);
        Assert.That(handler.Method, Is.EqualTo(HttpMethod.Get));
        Assert.That(templates, Has.Count.EqualTo(1));
        Assert.That(templates[0].Variables, Is.EqualTo(new[] { "1", "2" }));
        Assert.That(templates[0].Supported, Is.True);
    }

    [Test]
    public async Task MarketingTemplateUsesTheApprovedNameLanguageAndOrderedValues()
    {
        using Handler handler = new(Accepted); using HttpClient http = new(handler);
        WhatsAppTemplate template = new("kampanya", "tr", "MARKETING", "Merhaba {{1}}, {{2}}.", ["1", "2"], false, true);
        await new NetGsmWhatsAppClient(http).SendTemplateAsync(Active, "05446567243", template, new Dictionary<string,string> { ["2"] = "Mağaza", ["1"] = "Ayşe" });
        using JsonDocument body = JsonDocument.Parse(handler.Body);
        Assert.That(body.RootElement.GetProperty("template").GetString(), Is.EqualTo("kampanya"));
        Assert.That(body.RootElement.GetProperty("components")[0].GetProperty("parameters")[0].GetProperty("text").GetString(), Is.EqualTo("Ayşe"));
        Assert.That(handler.Count, Is.EqualTo(1));
    }

    [TestCase("{}")]
    [TestCase("OK")]
    [TestCase("""{"status":true,"data":{}}""")]
    public void AmbiguousAcknowledgementIsUnknownAndNeverRetried(string body)
    {
        using Handler handler = new(body); using HttpClient http = new(handler);
        Assert.ThrowsAsync<SmsSendUnconfirmedException>(async () => await new NetGsmWhatsAppClient(http).SendTextAsync(Active, "05422895797", "Test"));
        Assert.That(handler.Count, Is.EqualTo(1));
    }

    [Test]
    public void UnauthorizedAccountReportsFailureWithoutClaimingThatTheMessageWasSent()
    {
        using Handler handler = new("private-password", HttpStatusCode.Unauthorized); using HttpClient http = new(handler);
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await new NetGsmWhatsAppClient(http).SendTextAsync(Active, "05422895797", "Test"));
        Assert.That(error!.Message, Does.Contain("401").And.Not.Contain("private-password"));
        Assert.That(handler.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task WhatsAppSettingsAreEncryptedAndDoNotReplaceSmsSettings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftWhatsAppSettings", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "netgsm.dat"), "untouched SMS settings");
        var store = new NetGsmWhatsAppSettingsStore(directory); await store.SaveAsync(Active);
        Assert.That(await store.LoadAsync(), Is.EqualTo(Active));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(directory, "netgsm.dat")), Is.EqualTo("untouched SMS settings"));
        Assert.That(System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(directory, "netgsm-whatsapp.dat"))), Does.Not.Contain("private-password"));
    }

    private sealed class Handler(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        internal string Body = "", Auth = ""; internal Uri? Url; internal HttpMethod? Method; internal int Count;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++; Url = request.RequestUri; Method = request.Method; Auth = request.Headers.Authorization?.ToString() ?? "";
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(token);
            return new(status) { Content = new StringContent(response) };
        }
    }
}
