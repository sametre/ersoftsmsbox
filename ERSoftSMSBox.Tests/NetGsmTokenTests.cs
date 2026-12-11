using System.Net;
using System.Text.Json;
using ERSoftSMSBox.Integrations;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class NetGsmTokenTests
{
    private static string DirectoryPath() => Path.Combine(Path.GetTempPath(), "ERSoftNetGsmAuth", Guid.NewGuid().ToString("N"));

    [Test]
    public async Task ConcurrentAndSubsequentRequestsReuseThePersistedAccessToken()
    {
        string directory = DirectoryPath();
        using AuthHandler handler = new();
        using HttpClient http = new(handler);
        NetGsmTokenStore store = new(directory);
        string[] values = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => store.GetAsync(http, "private-key", default)));
        string reloaded = await new NetGsmTokenStore(directory).GetAsync(http, "private-key", default);
        Assert.Multiple(() =>
        {
            Assert.That(values.Distinct(), Is.EqualTo(new[] { "access-1" }));
            Assert.That(reloaded, Is.EqualTo("access-1"));
            Assert.That(handler.Refreshes, Is.EqualTo(1));
            Assert.That(handler.RefreshBodies, Is.EqualTo(new[] { "private-key" }));
            Assert.That(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "netgsm-auth.dat"))),
                Does.Not.Contain("private-key").And.Not.Contain("access-1"));
        });
    }

    [Test]
    public async Task UnauthorizedRequestRefreshesUsingTheRotatedRefreshTokenAndRetriesOnce()
    {
        string directory = DirectoryPath();
        using AuthHandler handler = new() { RejectFirstSms = true };
        using HttpClient http = new(handler);
        NetGsmClient client = new(http, new NetGsmTokenStore(directory));
        string result = await client.SendAsync(new(true, NetGsmSettings.ApiUrl, "private-key", "EvDunyasi"), "05321234567", "Test");
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo("ID: 123456"));
            Assert.That(handler.Sends, Is.EqualTo(2));
            Assert.That(handler.Refreshes, Is.EqualTo(2));
            Assert.That(handler.RefreshBodies, Is.EqualTo(new[] { "private-key", "rotated-1" }));
            Assert.That(handler.Authorizations, Is.EqualTo(new[] { "Bearer access-1", "Bearer access-2" }));
        });
    }

    [Test]
    public void InvalidApiKeyDoesNotSendAnSmsOrExposeTheAuthenticationBody()
    {
        using AuthHandler handler = new() { RejectAuth = true };
        using HttpClient http = new(handler);
        NetGsmClient client = new(http, new NetGsmTokenStore(DirectoryPath()));
        var error = Assert.ThrowsAsync<InvalidDataException>(async () =>
            await client.SendAsync(new(true, NetGsmSettings.ApiUrl, "private-key", "EvDunyasi"), "05321234567", "Test"));
        Assert.That(error!.Message, Does.Contain("SMS gönderilmedi").And.Not.Contain("private-key"));
        Assert.That(handler.Sends, Is.Zero);
        Assert.That(handler.Refreshes, Is.EqualTo(1));
    }

    [Test]
    public async Task UnusableSenderIsNotOfferedAsASuccessfulConnection()
    {
        using AuthHandler handler = new() { UnusableSender = true };
        using HttpClient http = new(handler);
        NetGsmClient client = new(http, new NetGsmTokenStore(DirectoryPath()));
        Assert.ThrowsAsync<InvalidDataException>(async () => await client.CheckAsync(new(true, NetGsmSettings.ApiUrl, "private-key")));
        Assert.That(handler.Sends, Is.Zero);
        await Task.CompletedTask;
    }

    private sealed class AuthHandler : HttpMessageHandler
    {
        internal int Refreshes, Sends;
        internal bool RejectAuth, RejectFirstSms, UnusableSender;
        internal List<string> RefreshBodies { get; } = [];
        internal List<string> Authorizations { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/auth/", StringComparison.Ordinal))
            {
                Refreshes++;
                using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                RefreshBodies.Add(body.RootElement.GetProperty("refresh_token").GetString()!);
                return new(RejectAuth ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)
                {
                    Content = new StringContent(RejectAuth ? "private-key should not be logged" : JsonSerializer.Serialize(new
                    { access_token = "access-" + Refreshes, refresh_token = "rotated-" + Refreshes, expires_in = 86400 }))
                };
            }
            if (request.Method == HttpMethod.Get)
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"count":1,"senders":[{"name":"EvDunyasi","usable":false,"reason":"ROUTING_CODE_MISSING"}]}""") };
            Sends++;
            Authorizations.Add(request.Headers.Authorization!.ToString());
            return new(RejectFirstSms && Sends == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.Accepted)
            { Content = new StringContent("""{"jobId":"123456","status":"QUEUED","accepted":1,"rejected":0}""") };
        }
    }
}
