using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class NetGsmTests
{
    private static readonly SmsProviderDraft Active = new(true, NetGsmSettings.ApiUrl, "test-password", "EV DUNYASI");
    private const string Accepted = """{"jobId":"17377215342605050417149344","accepted":1,"rejected":0,"status":"QUEUED"}""";

    [Test]
    public async Task SendUsesAuthenticatedJsonPostAndPreservesTurkishText()
    {
        using Handler handler = new(Accepted);
        using HttpClient http = new(handler);
        string result = await new NetGsmClient(http, new NetGsmTokenStore(NewDirectory())).SendAsync(Active, "+90 (532) 123 45 67", "Ödeme için teşekkürler. Çağrı: ŞİĞÜ");
        using JsonDocument payload = JsonDocument.Parse(handler.Body!);
        Assert.Multiple(() =>
        {
            Assert.That(handler.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(handler.Url!.AbsoluteUri, Is.EqualTo(NetGsmSettings.ApiUrl));
            Assert.That(handler.Url.Query, Is.Empty);
            Assert.That(handler.Authorization, Is.EqualTo("Bearer test-access"));
            Assert.That(handler.ContentType, Does.StartWith("application/json"));
            Assert.That(payload.RootElement.GetProperty("messages")[0].GetProperty("recipient").GetString(), Is.EqualTo("+905321234567"));
            Assert.That(payload.RootElement.GetProperty("messages")[0].GetProperty("text").GetString(), Is.EqualTo("Ödeme için teşekkürler. Çağrı: ŞİĞÜ"));
            Assert.That(payload.RootElement.GetProperty("encoding").GetString(), Is.EqualTo("TURKISH"));
            Assert.That(payload.RootElement.GetProperty("sender").GetString(), Is.EqualTo("EV DUNYASI"));
            Assert.That(handler.Body, Does.Not.Contain("test-password"));
            Assert.That(NetGsmClient.ReadMessageId(result), Is.EqualTo("17377215342605050417149344"));
            Assert.That(handler.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task ConnectionCheckAuthenticatesAndListsApprovedHeadersWithoutSending()
    {
        using Handler handler = new("""{"count":1,"senders":[{"name":"EV DUNYASI","usable":true}]}""");
        using HttpClient http = new(handler);
        SmsProviderAccount result = await new NetGsmClient(http, new NetGsmTokenStore(NewDirectory())).CheckAsync(Active);
        Assert.Multiple(() =>
        {
            Assert.That(handler.Method, Is.EqualTo(HttpMethod.Get));
            Assert.That(handler.Url!.AbsolutePath, Is.EqualTo("/sms/v3/senders"));
            Assert.That(handler.Body, Is.Empty);
            Assert.That(handler.Authorization, Is.EqualTo("Bearer test-access"));
            Assert.That(result.CredentialsVerified, Is.True);
            Assert.That(result.Senders, Is.EqualTo(new[] { "EV DUNYASI" }));
        });
    }

    [TestCase("Merhaba", "DEFAULT")]
    [TestCase("Teşekkürler", "TURKISH")]
    [TestCase("Merhaba 😊", "UNICODE")]
    public async Task EncodingFollowsTheActualText(string text, string encoding)
    {
        using Handler handler = new(Accepted);
        using HttpClient http = new(handler);
        await new NetGsmClient(http, new NetGsmTokenStore(NewDirectory())).SendAsync(Active, "05321234567", text);
        using JsonDocument body = JsonDocument.Parse(handler.Body!);
        Assert.That(body.RootElement.GetProperty("encoding").GetString(), Is.EqualTo(encoding));
    }

    [Test]
    public void ExplicitRejectionDoesNotCountAsAcceptedEvenWhenAJobIdIsPresent()
    {
        using Handler handler = new("""{"code":"REJECTED_HEADER"}""", HttpStatusCode.UnprocessableEntity);
        using HttpClient http = new(handler);
        Assert.ThrowsAsync<InvalidDataException>(async () => await new NetGsmClient(http, new NetGsmTokenStore(NewDirectory())).SendAsync(Active, "05321234567", "Test"));
        Assert.That(handler.Count, Is.EqualTo(1));
    }

    [TestCase(HttpStatusCode.Forbidden)]
    [TestCase(HttpStatusCode.UnprocessableEntity)]
    public void ApiRejectionsAreReportedWithoutRawResponseDetails(HttpStatusCode status)
    {
        using Handler handler = new("""{"code":"30","description":"secret must not be logged"}""", status);
        using HttpClient http = new(handler);
        var error = Assert.ThrowsAsync<InvalidDataException>(async () => await new NetGsmClient(http, new NetGsmTokenStore(NewDirectory())).CheckAsync(Active));
        Assert.That(error!.Message, Does.Contain("HTTP").And.Contain("API").And.Not.Contain("secret"));
    }

    [TestCase("OK")]
    [TestCase("<html>Error</html>")]
    [TestCase("[]")]
    [TestCase("{}")]
    [TestCase("""{"code":"00"}""")]
    [TestCase("""{"code":"00","jobid":"0"}""")]
    [TestCase("""{"code":"00","jobid":"garbage"}""")]
    [TestCase("""{"code":"100"}""")]
    public void AnAmbiguousSendResponseNeverConfirmsSuccessOrRetries(string body)
    {
        using Handler handler = new(body);
        using HttpClient http = new(handler);
        Assert.ThrowsAsync<SmsSendUnconfirmedException>(async () => await new NetGsmClient(http, new NetGsmTokenStore(NewDirectory())).SendAsync(Active, "05321234567", "Test"));
        Assert.That(handler.Count, Is.EqualTo(1));
    }

    [Test]
    public async Task NetworkFailureIsLoggedAsUnknownAndExcludedFromAutomaticPaymentRetry()
    {
        string directory = NewDirectory();
        NetGsmProvider provider = new(directory);
        await provider.SaveAsync(Active, default);
        using Handler handler = new("") { Failure = new HttpRequestException("connection interrupted") };
        using HttpClient http = new(handler);
        SmsLogStore log = new(Path.Combine(directory, "logs"));
        SmsSendService service = new(provider, http, log) { Pause = TimeSpan.Zero };
        SmsOutgoing message = new("C1", "Test", "01", "Merkez", "905321234567", "Test",
            Source: "AutomaticPayment", PaymentEventId: "receipt-1", Scope: "test");
        SmsSendSummary summary = await service.SendAsync([message], [], null, default);
        SmsLogEntry entry = (await log.ReadAsync(null, null)).Entries.Single();
        SmsSendPlan retry = await service.PlanAsync([message]);
        Assert.Multiple(() =>
        {
            Assert.That(summary.Unknown, Is.EqualTo(1));
            Assert.That(entry.Retryable, Is.False);
            Assert.That(retry.ToSend, Is.Empty);
            Assert.That(handler.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task AcceptedMessagesAreLoggedWithNetGsmTaskId()
    {
        string directory = NewDirectory();
        NetGsmProvider provider = new(directory);
        await provider.SaveAsync(Active, default);
        using Handler handler = new(Accepted);
        using HttpClient http = new(handler);
        SmsLogStore log = new(Path.Combine(directory, "logs"));
        SmsSendService service = new(provider, http, log);
        SmsOutgoing message = new("C1", "Test", "01", "Merkez", "905321234567", "Test");
        await service.SendAsync([message], [], null, default);
        SmsLogEntry entry = (await log.ReadAsync(null, null)).Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(entry.Status, Is.EqualTo(SmsLogStatus.Sent));
            Assert.That(entry.Provider, Is.EqualTo("Netgsm — Ev Dünyası"));
            Assert.That(entry.ProviderMessageId, Is.EqualTo("17377215342605050417149344"));
        });
    }

    [Test]
    public async Task CredentialsAreEncryptedAndEnableTogglePreservesThem()
    {
        string directory = NewDirectory();
        NetGsmProvider provider = new(directory);
        await provider.SaveAsync(Active, default);
        await provider.SaveAsync(new(false), default);
        SmsProviderDraft loaded = await new NetGsmProvider(directory).LoadAsync();
        byte[] stored = await File.ReadAllBytesAsync(Path.Combine(directory, "netgsm.dat"));
        byte[] plain = ProtectedData.Unprotect(stored, null, DataProtectionScope.CurrentUser);
        Assert.Multiple(() =>
        {
            Assert.That(loaded, Is.EqualTo(Active with { IsActive = false }));
            Assert.That(Encoding.UTF8.GetString(stored), Does.Not.Contain("test-password"));
            Assert.That(Encoding.UTF8.GetString(plain), Does.Contain("test-password"));
            Assert.That(loaded.ToString(), Does.Not.Contain("test-password").And.Not.Contain("test-user"));
        });
        CryptographicOperations.ZeroMemory(plain);
    }

    [Test]
    public async Task LegacyProfileCannotRedirectNetGsmOrSupplyOldCredentials()
    {
        string directory = NewDirectory();
        await new EyfelSoftProvider(directory).SaveSettingsAsync(new(false));
        SmsProviderDraft loaded = await new NetGsmProvider(directory).LoadAsync();
        using Handler handler = new(Accepted);
        using HttpClient http = new(handler);
        Assert.ThrowsAsync<ArgumentException>(async () => await new NetGsmClient(http, new NetGsmTokenStore(NewDirectory())).SendAsync(loaded, "05321234567", "Test"));
        Assert.That(handler.Count, Is.Zero);
        Assert.That(loaded.Identifier, Is.EqualTo(NetGsmSettings.ApiUrl));
    }

    private static string NewDirectory() => Path.Combine(Path.GetTempPath(), "ERSoftNetGsmTests", Guid.NewGuid().ToString("N"));

    private sealed class Handler(string body, HttpStatusCode status = HttpStatusCode.Accepted) : HttpMessageHandler
    {
        internal string? Body, ContentType, Authorization;
        internal Uri? Url;
        internal HttpMethod? Method;
        internal int Count;
        internal Exception? Failure;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/auth/")) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"test-access","refresh_token":"test-refresh","expires_in":86400}""") };
            Count++;
            Url = request.RequestUri;
            Method = request.Method;
            Authorization = request.Headers.Authorization?.ToString();
            ContentType = request.Content?.Headers.ContentType?.ToString();
            Body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(token);
            if (Failure is not null) throw Failure;
            return new HttpResponseMessage(status == HttpStatusCode.Accepted && request.Method == HttpMethod.Get ? HttpStatusCode.OK : status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
