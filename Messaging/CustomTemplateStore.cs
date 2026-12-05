using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// A message template the user named and wrote, independent of the customer categories.
/// </summary>
public sealed record CustomTemplate(string Name, string Text)
{
    /// <summary>
    /// The date (for example a due date) the user chose: automatic plans that use this template send nothing before it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? SendDate { get; init; }

    /// <summary>
    /// Every how many days the same customer may receive this template again; 0 sends it once from <see cref="SendDate"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RepeatDays { get; init; }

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

    /// <summary>The longest repeat interval in days, the same limit automatic plans use.</summary>
    public const int MaxRepeatDays = 365;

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
        JsonElement? saved = await UserDataFile.ReadAsync(filePath, JsonValueKind.Array, cancellationToken).ConfigureAwait(false);
        return saved is { } entries ? Split(entries).Shown.AsReadOnly() : [];
    }

    /// <summary>
    /// Validates and saves the templates atomically. Saved entries this version cannot show, for example because another
    /// version wrote them or a rule changed, are written back unchanged so that they are never lost.
    /// </summary>
    public async Task SaveAsync(IReadOnlyList<CustomTemplate> templates, CancellationToken cancellationToken = default)
    {
        Validate(templates);
        JsonElement? existing = await UserDataFile.ReadBeforeReplaceAsync(filePath, JsonValueKind.Array, cancellationToken).ConfigureAwait(false);
        List<JsonElement> kept = existing is { } entries ? Split(entries).Kept : [];
        await UserDataFile.WriteAsync(filePath, writer =>
        {
            writer.WriteStartArray();
            foreach (CustomTemplate template in templates)
            {
                JsonSerializer.Serialize(writer, template with { Name = template.Name.Trim() });
            }
            foreach (JsonElement entry in kept)
            {
                entry.WriteTo(writer);
            }
            writer.WriteEndArray();
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Separates the saved entries this version shows from those it cannot use and must keep untouched.
    /// </summary>
    private static (List<CustomTemplate> Shown, List<JsonElement> Kept) Split(JsonElement entries)
    {
        List<CustomTemplate> shown = [];
        List<JsonElement> kept = [];
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Null) continue;
            CustomTemplate? template = null;
            try
            {
                template = entry.Deserialize<CustomTemplate>();
            }
            catch (JsonException)
            {
            }
            CustomTemplate? trimmed = template is null ? null : template with { Name = (template.Name ?? "").Trim() };
            if (trimmed is not null && shown.Count < MaxTemplates && IsValid(trimmed)
                && !shown.Any(other => SameName(other.Name, trimmed.Name)))
            {
                shown.Add(trimmed);
            }
            else
            {
                kept.Add(entry);
            }
        }

        return (shown, kept);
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
            if (template.RepeatDays is < 0 or > MaxRepeatDays)
            {
                throw new ArgumentException(IntegrationText.Format("CustomTemplateRepeatInvalid", name, MaxRepeatDays), nameof(templates));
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
        if (template.Name.Length is 0 or > MaxNameLength || template.RepeatDays is < 0 or > MaxRepeatDays) return false;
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
