using System.Net;
using System.Text;
using System.Web;
using ERSoftSMSBox.Integrations;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
[SetUICulture("tr-TR")]
public class EyfelSoftBuiltInTests
{
    private static string NewDirectory() => Path.Combine(Path.GetTempPath(), "ERSoftBuiltInTests", Guid.NewGuid().ToString("N"));

    [Test]
    public async Task WhenNothingIsSavedThenEvDunyasiIsActive()
    {
        EyfelSoftProvider provider = new(NewDirectory());

        EyfelSoftSettings settings = await provider.LoadSettingsAsync();
        SmsProviderDraft draft = await provider.LoadAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(settings.IsActive, Is.True);
            Assert.That(settings.EndpointHost, Is.EqualTo("www.eyfelsoft.com"));
            Assert.That(settings.ServiceName, Is.EqualTo("Eyfelsoft — Ev Dünyası"));
            Assert.That(draft.IsActive, Is.True);
            Assert.That(draft.Identifier, Is.EqualTo(EyfelSoftSettings.ApiUrl));
            Assert.That(provider.CanCheckAccount(draft), Is.True);
        });
    }

    [Test]
    public async Task WhenSendingIsTurnedOffAndOnThenTheChoiceIsSaved()
    {
        string directory = NewDirectory();
        await new EyfelSoftProvider(directory).SaveAsync(new SmsProviderDraft(false), CancellationToken.None);
        EyfelSoftSettings off = await new EyfelSoftProvider(directory).LoadSettingsAsync();
        await new EyfelSoftProvider(directory).SaveAsync(new SmsProviderDraft(true), CancellationToken.None);
        EyfelSoftSettings on = await new EyfelSoftProvider(directory).LoadSettingsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(off.IsActive, Is.False);
            Assert.That(on.IsActive, Is.True);
            Assert.That(on.SchemaVersion, Is.EqualTo(EyfelSoftSettings.CurrentSchemaVersion));
        });
    }

    [Test]
    public async Task WhenAMessageIsSentThenTheEvDunyasiEndpointReceivesIt()
    {
        using RecordingHandler handler = new("905321234567\"Mesaj basari ile iletildi pencereyi kapatabilirsiniz.\"");
        using HttpClient http = new(handler);

        string response = await new EyfelSoftClient(http).SendAsync(new EyfelSoftSettings(true), "0532 123 45 67", "Merhaba");

        var query = HttpUtility.ParseQueryString(handler.Uri!.Query);
        Assert.Multiple(() =>
        {
            Assert.That(handler.Uri.GetLeftPart(UriPartial.Path),
                Is.EqualTo("https://www.eyfelsoft.com/api2/sms/developer/evdunyasi.send.php"));
            Assert.That(query["gsm"], Is.EqualTo("05321234567"));
            Assert.That(query["mesaj"], Is.EqualTo("Merhaba"));
            Assert.That(response, Does.Contain("basari"));
        });
    }

    [Test]
    public void WhenProvidersAreListedThenNetGsmIsTheOnlyOne()
    {
        Assert.That(SmsProvider.All, Has.Count.EqualTo(1));
        Assert.That(SmsProvider.Default, Is.InstanceOf<NetGsmProvider>());
        Assert.That(SmsProvider.All[0], Is.SameAs(SmsProvider.Default));
        Assert.That(SmsProvider.Find("NetGsm"), Is.SameAs(SmsProvider.Default));
        Assert.That(() => SmsProvider.Find("EyfelSoft"), Throws.ArgumentException);
        Assert.That(() => SmsProvider.Find("IletiMerkezi"), Throws.ArgumentException);
    }

    private sealed class RecordingHandler(string body) : HttpMessageHandler
    {
        internal Uri? Uri { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) });
        }
    }
}
