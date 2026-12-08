using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace ERSoftSMSBox.Updates;

internal static class UpdatePackage
{
    internal const long MaximumBytes = 64 * 1024 * 1024;
    internal static IReadOnlyList<string> Files { get; } = ["ERSoftSMSBox.exe", "ERSoftSMSBox.dll", "ERSoftSMSBox.runtimeconfig.json", "ERSoftSMSBox.deps.json"];

    internal static Version ParseVersion(string text)
    {
        if (!Version.TryParse(text, out Version? version) || version.Build < 0)
            throw new InvalidDataException("Güncelleme sürüm bilgisi geçersiz.");
        return new(version.Major, version.Minor, version.Build, Math.Max(0, version.Revision));
    }

    internal static async Task<string> ValidateAsync(string zipPath, VersionInfo info, CancellationToken token)
    {
        Version expected = ParseVersion(info.Version);
        FileInfo file = new(zipPath);
        if (file.Length is <= 0 or > MaximumBytes || info.FileSize > 0 && file.Length != info.FileSize)
            throw new InvalidDataException("Güncelleme dosyası eksik veya beklenen boyutla eşleşmiyor.");
        string digest;
        await using (FileStream stream = File.OpenRead(zipPath))
            digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
        if (info.Sha256.Length > 0 && !digest.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Güncelleme dosyasının doğrulama özeti eşleşmiyor.");
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        HashSet<string> required = new(Files, StringComparer.Ordinal);
        long expanded = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!required.Remove(entry.FullName) || entry.FullName != entry.Name || entry.Length <= 0
                || entry.Length > MaximumBytes || (expanded += entry.Length) > MaximumBytes)
                throw new InvalidDataException("Güncelleme paketinin dosya listesi geçersiz.");
            if (entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                await using Stream contents = entry.Open();
                using JsonDocument document = await JsonDocument.ParseAsync(contents, cancellationToken: token).ConfigureAwait(false);
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Güncelleme yapılandırması geçersiz.");
            }
        }
        if (required.Count != 0) throw new InvalidDataException("Güncelleme paketinde gerekli uygulama dosyaları eksik.");
        // Inspect PE version resources without loading or executing any downloaded assembly.
        foreach (string name in Files.Where(name => name.EndsWith(".dll") || name.EndsWith(".exe")))
        {
            string temporary = Path.Combine(Path.GetTempPath(), "ERSoftVersion-" + Guid.NewGuid().ToString("N") + Path.GetExtension(name));
            try
            {
                await using (FileStream output = File.Create(temporary))
                await using (Stream input = archive.GetEntry(name)!.Open())
                    await input.CopyToAsync(output, token).ConfigureAwait(false);
                string actual = FileVersionInfo.GetVersionInfo(temporary).FileVersion ?? "";
                if (ParseVersion(actual) != expected) throw new InvalidDataException("İndirilen paket duyurulan sürüme ait değil; yeni sürüm yeniden kontrol edilecek.");
            }
            finally { File.Delete(temporary); }
        }
        return digest;
    }
}
