using System.Net;
using System.Text.Json;

namespace ERSoftSMSBox.Updates;

public sealed record VersionInfo(string Version, string ReleaseDate, string ReleaseNotes, long FileSize, string Sha256 = "");

public sealed class UpdateService : IDisposable
{
    private readonly HttpClient http;
    private readonly string baseUrl;

    public UpdateService() : this(AppVersion.UpdateServerBase) { }

    public UpdateService(string baseUrl) : this(baseUrl, new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}) { Timeout = TimeSpan.FromSeconds(60) }) { }

    internal UpdateService(string baseUrl, HttpClient client)
    {
        this.baseUrl = baseUrl.TrimEnd('/');
        http = client;
        http.DefaultRequestHeaders.Add("X-App-Key", AppVersion.AppKey);
    }

    public async Task<VersionInfo?> CheckForUpdateAsync(CancellationToken cancellation)
    {
        using HttpResponseMessage response = await http.GetAsync($"{baseUrl}/version", cancellation);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cancellation);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.TryGetProperty("error", out _)) return null;
        VersionInfo info = new(
            root.GetProperty("version").GetString() ?? "",
            root.TryGetProperty("releaseDate", out JsonElement rd) ? rd.GetString() ?? "" : "",
            root.TryGetProperty("releaseNotes", out JsonElement rn) ? rn.GetString() ?? "" : "",
            root.TryGetProperty("fileSize", out JsonElement fs) ? fs.GetInt64() : 0,
            root.TryGetProperty("sha256", out JsonElement sha) ? sha.GetString() ?? "" : "");
        UpdatePackage.ParseVersion(info.Version);
        if (info.FileSize is < 0 or > UpdatePackage.MaximumBytes || info.Sha256.Length > 0
            && (info.Sha256.Length != 64 || !info.Sha256.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Güncelleme bilgisi geçersiz.");
        return info;
    }

    public async Task DownloadUpdateAsync(string destinationPath, IProgress<int>? progress, CancellationToken cancellation)
    {
        using HttpResponseMessage response = await http.GetAsync(
            $"{baseUrl}/download/latest", HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? -1;
        if (total>UpdatePackage.MaximumBytes) throw new InvalidDataException("Güncelleme paketi izin verilen boyutu aşıyor.");
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellation);
        await using FileStream file = File.Create(destinationPath);
        byte[] buffer = new byte[81920];
        long downloaded = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellation)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, read), cancellation);
            downloaded += read;
            if (downloaded > UpdatePackage.MaximumBytes) throw new InvalidDataException("Güncelleme paketi izin verilen boyutu aşıyor.");
            if (total > 0) progress?.Report((int)(downloaded * 100 / total));
        }
        if (total >= 0 && downloaded != total) throw new InvalidDataException("Güncelleme indirmesi tamamlanamadı.");
    }

    internal async Task<string> DownloadVerifiedAsync(string destinationPath, VersionInfo info, IProgress<int>? progress, CancellationToken token)
    {
        try
        {
            await DownloadUpdateAsync(destinationPath, progress, token).ConfigureAwait(false);
            return await UpdatePackage.ValidateAsync(destinationPath, info, token).ConfigureAwait(false);
        }
        catch
        {
            if (File.Exists(destinationPath)) File.Delete(destinationPath);
            throw;
        }
    }

    public void Dispose() => http.Dispose();
}
