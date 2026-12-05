using System.Text.Json;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// Reads and writes the user's JSON data files so that neither an update nor a failed read can wipe them.
/// </summary>
internal static class UserDataFile
{
    /// <summary>
    /// Reads the file's JSON root, or returns null when there is no file.
    /// </summary>
    /// <exception cref="JsonException">The file is not valid JSON with a root of the expected kind.</exception>
    internal static async Task<JsonElement?> ReadAsync(string path, JsonValueKind expected, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        await using FileStream stream = File.OpenRead(path);
        using JsonDocument document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (document.RootElement.ValueKind != expected)
        {
            throw new JsonException($"Unexpected content in {Path.GetFileName(path)}.");
        }

        return document.RootElement.Clone();
    }

    /// <summary>
    /// Reads the file that is about to be replaced. A file that cannot be understood is copied aside first, so its
    /// content survives; read errors propagate, because a file that could not be read must not be overwritten.
    /// </summary>
    internal static async Task<JsonElement?> ReadBeforeReplaceAsync(string path, JsonValueKind expected, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadAsync(path, expected, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            File.Copy(path, $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.bak", true);
            return null;
        }
    }

    /// <summary>
    /// Writes the file atomically and keeps the previous version as <c>.bak</c>.
    /// </summary>
    internal static async Task WriteAsync(string path, Func<Utf8JsonWriter, Task> write, CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException();
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await using (FileStream stream = File.Create(temporary))
            await using (Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = true }))
            {
                await write(writer).ConfigureAwait(false);
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            if (File.Exists(path))
            {
                File.Copy(path, path + ".bak", true);
            }
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}
