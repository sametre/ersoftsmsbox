using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;

namespace ERSoftSMSBox.Integrations;

internal sealed record NetGsmToken(string ApiKey = "", string AccessToken = "", string RefreshToken = "",
    DateTimeOffset ExpiresAt = default)
{
    public override string ToString() => "NetGsmToken { Redacted }";
}

internal sealed class NetGsmTokenStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim gate;
    private readonly IntegrationSettingsStore<NetGsmToken> store;

    internal NetGsmTokenStore(string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ERSoftSMSBox");
        gate = Gates.GetOrAdd(Path.GetFullPath(directory), _ => new(1, 1));
        store = new("netgsm-auth.dat", () => new(), directory);
    }

    internal async Task<string> GetAsync(HttpClient http, string apiKey, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            NetGsmToken saved = await store.LoadAsync(token).ConfigureAwait(false);
            if (saved.ApiKey == apiKey && saved.AccessToken.Length > 0 && saved.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
                return saved.AccessToken;
            string refresh = saved.ApiKey == apiKey && saved.RefreshToken.Length > 0 ? saved.RefreshToken : apiKey;
            using HttpRequestMessage request = new(HttpMethod.Post, "https://ext-api.netgsm.com.tr/auth/v3/token/refresh")
            { Content = JsonContent.Create(new { refresh_token = refresh }) };
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                using HttpResponseMessage response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new InvalidDataException("Netgsm API anahtarıyla yetkilendirme başarısız. API anahtarını ve erişim iznini kontrol edin; SMS gönderilmedi.");
                using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
                JsonElement root = document.RootElement;
                string access = root.GetProperty("access_token").GetString() ?? "";
                string renewed = root.GetProperty("refresh_token").GetString() ?? "";
                int seconds = root.GetProperty("expires_in").GetInt32();
                if (access.Length == 0 || renewed.Length == 0 || seconds <= 0 || seconds > 86400 * 30)
                    throw new JsonException();
                await store.SaveAsync(new(apiKey, access, renewed, DateTimeOffset.UtcNow.AddSeconds(seconds)), token).ConfigureAwait(false);
                return access;
            }
            catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException
                or HttpRequestException || exception is OperationCanceledException && !token.IsCancellationRequested)
            {
                throw new InvalidDataException("Netgsm yetkilendirme tamamlanamadı. SMS gönderilmedi; bağlantıyı kontrol edin.");
            }
        }
        finally { gate.Release(); }
    }

    internal async Task InvalidateAsync(string rejectedToken, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            NetGsmToken saved = await store.LoadAsync(token).ConfigureAwait(false);
            if (saved.AccessToken == rejectedToken)
                await store.SaveAsync(saved with { ExpiresAt = DateTimeOffset.MinValue }, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
