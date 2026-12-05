using System.Net;
using System.Security.Cryptography;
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
    public async Task WhenNothingIsSavedThenBuiltInEyfelsoftIsActiveWithoutAnAddress()
    {
        EyfelSoftProvider provider = new(NewDirectory());

        EyfelSoftSettings settings = await provider.LoadSettingsAsync();
        SmsProviderDraft draft = await provider.LoadAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(settings.IsActive, Is.True);
            Assert.That(settings.UsesBuiltInEndpoint, Is.True);
            Assert.That(settings.EffectiveApiUrl, Is.EqualTo(EyfelSoftSettings.DefaultApiUrl));
            Assert.That(settings.EndpointHost, Is.EqualTo("www.eyfelsoft.com"));
            Assert.That(draft.IsActive, Is.True);
            Assert.That(draft.Identifier, Is.EqualTo(EyfelSoftSettings.DefaultApiUrl));
            Assert.DoesNotThrow(() => provider.ValidateDraft(draft));
            Assert.That(provider.CanCheckAccount(draft), Is.True);
        });
    }

    [Test]
    public async Task WhenAnActiveDraftHasNoAddressThenItIsSavedWithoutAnEmptyUrlError()
    {
        EyfelSoftProvider provider = new(NewDirectory());
        SmsProviderDraft draft = new(true, "", "", "ERSOFT");

        await provider.SaveAsync(draft, CancellationToken.None);

        EyfelSoftSettings saved = await provider.LoadSettingsAsync();
        Assert.That(saved.IsActive, Is.True);
        Assert.That(saved.EffectiveApiUrl, Is.EqualTo(EyfelSoftSettings.DefaultApiUrl));
        Assert.That(saved.SchemaVersion, Is.EqualTo(EyfelSoftSettings.CurrentSchemaVersion));
    }

    [Test]
    public async Task WhenSettingsFromAnOlderVersionWereInactiveThenTheyAreActivatedButALaterChoiceIsKept()
    {
        string directory = NewDirectory();
        Directory.CreateDirectory(directory);
        byte[] plain = Encoding.UTF8.GetBytes(
            """{"IsActive":false,"ApiUrl":"https://sms.example.test/account.send.php","Sender":""}""");
        await File.WriteAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat"),
            ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
        EyfelSoftProvider provider = new(directory);

        SmsProviderDraft migrated = await provider.LoadAsync(CancellationToken.None);
        byte[] migratedPlain = ProtectedData.Unprotect(await File.ReadAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat")),
            null, DataProtectionScope.CurrentUser);
        Assert.That(Encoding.UTF8.GetString(migratedPlain), Does.Contain("\"SchemaVersion\":2").And.Contain("\"IsActive\":true"));
        await provider.SaveAsync(migrated with { IsActive = false }, CancellationToken.None);
        SmsProviderDraft reloaded = await new EyfelSoftProvider(directory).LoadAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(migrated.IsActive, Is.True);
            Assert.That(migrated.Identifier, Is.EqualTo(EyfelSoftSettings.DefaultApiUrl));
            Assert.That(reloaded.IsActive, Is.False);
        });
    }

    [TestCase("not a url")]
    [TestCase("ftp://sms.example.test/send")]
    [TestCase("https://user:pass@sms.example.test/send.php")]
    [TestCase("http://http")]
    public async Task WhenAnOldAddressIsMalformedThenTheProviderUsesEyfelsoftWithoutAUrlError(string url)
    {
        EyfelSoftProvider provider = new(NewDirectory());
        SmsProviderDraft draft = new(true, url);
        Assert.DoesNotThrow(() => provider.ValidateDraft(draft));
        await provider.SaveAsync(draft, CancellationToken.None);
        EyfelSoftSettings saved = await provider.LoadSettingsAsync();
        Assert.That(saved.ApiUrl, Is.EqualTo(EyfelSoftSettings.DefaultApiUrl));
        Assert.That(saved.IsAsmx, Is.False);
    }

    [TestCase("not a url")]
    [TestCase("http://http")]
    [TestCase("https://sms.example.test/sms.asmx/send_sms")]
    public async Task WhenAnExistingCurrentSettingsFileHasAnotherAddressThenItIsRepairedPermanently(string url)
    {
        string directory = NewDirectory();
        Directory.CreateDirectory(directory);
        byte[] plain = Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(
            new EyfelSoftSettings(true, url, "TEST", SchemaVersion: EyfelSoftSettings.CurrentSchemaVersion)));
        await File.WriteAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat"),
            ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
        EyfelSoftSettings loaded = await new EyfelSoftProvider(directory).LoadSettingsAsync();
        byte[] repaired = ProtectedData.Unprotect(await File.ReadAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat")),
            null, DataProtectionScope.CurrentUser);
        EyfelSoftSettings saved = System.Text.Json.JsonSerializer.Deserialize<EyfelSoftSettings>(repaired)!;
        Assert.That(loaded.ApiUrl, Is.EqualTo(EyfelSoftSettings.DefaultApiUrl));
        Assert.That(saved.ApiUrl, Is.EqualTo(EyfelSoftSettings.DefaultApiUrl));
        Assert.That(saved.Sender, Is.EqualTo("TEST"));
    }

    [Test]
    public async Task WhenAddressIsEmptyThenTheBuiltInEndpointReceivesTheMessage()
    {
        using RecordingHandler handler = new("905321234567\"Mesaj basari ile iletildi pencereyi kapatabilirsiniz.\"");
        using HttpClient http = new(handler);

        string response = await new EyfelSoftClient(http).SendAsync(new EyfelSoftSettings(true), "0532 123 45 67", "Merhaba");

        var query = HttpUtility.ParseQueryString(handler.Uri!.Query);
        Assert.Multiple(() =>
        {
            Assert.That(handler.Uri.GetLeftPart(UriPartial.Path), Is.EqualTo(EyfelSoftSettings.DefaultApiUrl));
            Assert.That(query["gsm"], Is.EqualTo("905321234567"));
            Assert.That(query["mesaj"], Is.EqualTo("Merhaba"));
            Assert.That(response, Does.Contain("basari"));
        });
    }

    [Test]
    public void WhenEyfelsoftIsListedThenItIsTheDefaultProvider()
    {
        Assert.That(SmsProvider.Default, Is.InstanceOf<EyfelSoftProvider>());
        Assert.That(SmsProvider.All[0], Is.SameAs(SmsProvider.Default));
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
