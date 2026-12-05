using System.Globalization;
using System.Text.Json;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// A message template the user named and wrote, independent of the customer categories.
/// </summary>
public sealed record CustomTemplate(string Name, string Text)
{
    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>
/// Stores the user's own templates in %LocalAppData%\ERSoftSMSBox\custom-templates.json.
/// </summary>
public sealed class CustomTemplateStore
{
    /// <summary>The most templates kept, so the pickers stay usable.</summary>
    public const int MaxTemplates = 200;

    /// <summary>The longest template name.</summary>
    public const int MaxNameLength = 60;

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private readonly string filePath;

    /// <summary>
    /// Creates a store at the default location.
    /// </summary>
    public CustomTemplateStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ERSoftSMSBox", "custom-templates.json"))
    {
    }

    /// <summary>
    /// Creates a store at a custom path (used by tests).
    /// </summary>
    public CustomTemplateStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        this.filePath = filePath;
    }

    /// <summary>
    /// Loads the saved templates; entries that are no longer valid are skipped instead of failing the whole list.
    /// </summary>
    public async Task<IReadOnlyList<CustomTemplate>> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            return [];
        }
        await using FileStream stream = File.OpenRead(filePath);
        List<CustomTemplate>? saved = await JsonSerializer.DeserializeAsync<List<CustomTemplate>>(stream,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        List<CustomTemplate> valid = [];
        foreach (CustomTemplate? template in saved ?? [])
        {
            if (template is null || valid.Count >= MaxTemplates) continue;
            CustomTemplate trimmed = template with { Name = (template.Name ?? "").Trim() };
            if (IsValid(trimmed) && !valid.Any(other => SameName(other.Name, trimmed.Name)))
            {
                valid.Add(trimmed);
            }
        }

        return valid.AsReadOnly();
    }

    /// <summary>
    /// Validates and saves the templates atomically.
    /// </summary>
    public async Task SaveAsync(IReadOnlyList<CustomTemplate> templates, CancellationToken cancellationToken = default)
    {
        Validate(templates);
        string directory = Path.GetDirectoryName(filePath) ?? throw new InvalidOperationException();
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await using (FileStream stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, templates.Select(template => template with { Name = template.Name.Trim() }),
                    new JsonSerializerOptions { WriteIndented = true }, cancellationToken).ConfigureAwait(false);
            }
            File.Move(temporary, filePath, true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    /// <summary>
    /// Rejects empty or duplicate names, too many templates and texts the SMS composer cannot send.
    /// </summary>
    public static void Validate(IReadOnlyList<CustomTemplate> templates)
    {
        ArgumentNullException.ThrowIfNull(templates);
        if (templates.Count > MaxTemplates)
        {
            throw new ArgumentException(IntegrationText.Format("CustomTemplateLimit", MaxTemplates), nameof(templates));
        }
        for (int index = 0; index < templates.Count; index++)
        {
            CustomTemplate template = templates[index] ?? throw new ArgumentException(IntegrationText.Format("CustomTemplateNameInvalid", MaxNameLength), nameof(templates));
            string name = (template.Name ?? "").Trim();
            if (name.Length is 0 or > MaxNameLength)
            {
                throw new ArgumentException(IntegrationText.Format("CustomTemplateNameInvalid", MaxNameLength), nameof(templates));
            }
            if (templates.Take(index).Any(other => SameName(other.Name, name)))
            {
                throw new ArgumentException(IntegrationText.Format("CustomTemplateNameTaken", name), nameof(templates));
            }
            try
            {
                SmsDraftService.ValidateTemplate(template.Text);
            }
            catch (ArgumentException)
            {
                throw new ArgumentException(IntegrationText.Format("CustomTemplateTextInvalid", name), nameof(templates));
            }
        }
    }

    /// <summary>
    /// Compares names the way a Turkish user reads them, ignoring case.
    /// </summary>
    public static bool SameName(string? left, string? right)
        => string.Compare((left ?? "").Trim(), (right ?? "").Trim(), Turkish, CompareOptions.IgnoreCase) == 0;

    private static bool IsValid(CustomTemplate template)
    {
        if (template.Name.Length is 0 or > MaxNameLength) return false;
        try
        {
            SmsDraftService.ValidateTemplate(template.Text);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
