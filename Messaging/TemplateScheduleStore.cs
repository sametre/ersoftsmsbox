using System.Globalization;
using System.Text.Json;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// When a template starts sending automatically and how many days apart the same customer gets it again.
/// 0 days with a date means once per customer from that date; with neither, the caller's own interval applies.
/// </summary>
public sealed record TemplateSchedule(DateOnly? SendDate, int RepeatDays)
{
    public const int MaxRepeatDays = 365;

    public static TemplateSchedule None { get; } = new(null, 0);

    public bool IsSet => SendDate is not null || RepeatDays > 0;

    public bool IsValid => RepeatDays is >= 0 and <= MaxRepeatDays;

    /// <summary>Whether the template's date is still ahead on <paramref name="today"/>.</summary>
    public bool Waiting(DateOnly today) => SendDate is { } date && date > today;

    /// <summary>
    /// The days within which a customer who already got a message is skipped, or null to keep the caller's own interval.
    /// </summary>
    public int? RepeatOn(DateOnly today) => RepeatDays > 0 ? RepeatDays
        : SendDate is { } start ? Math.Clamp(today.DayNumber - start.DayNumber + 1, 1, MaxRepeatDays) : null;

    internal string WaitingReason(string name)
        => $"'{name}' şablonunun gönderim tarihi {SendDate?.ToString("dd.MM.yyyy", CultureInfo.GetCultureInfo("tr-TR"))}; bekleniyor.";
}

/// <summary>
/// Stores the date and day count of category templates in %LocalAppData%\ERSoftSMSBox\template-schedules.json.
/// The user's own templates keep theirs in custom-templates.json.
/// </summary>
public sealed class TemplateScheduleStore
{
    private readonly string filePath;

    public TemplateScheduleStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ERSoftSMSBox", "template-schedules.json"))
    {
    }

    public TemplateScheduleStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        this.filePath = filePath;
    }

    private static bool IsKnownKey(string key) => MessageCategory.WithTemplates.Any(category => category.Key == key);

    /// <summary>Loads the schedules that are set; a value this version cannot use is skipped without affecting the others.</summary>
    public async Task<IReadOnlyDictionary<string, TemplateSchedule>> LoadAsync(CancellationToken cancellationToken = default)
    {
        Dictionary<string, TemplateSchedule> schedules = new(StringComparer.Ordinal);
        if (await UserDataFile.ReadAsync(filePath, JsonValueKind.Object, cancellationToken).ConfigureAwait(false) is not { } saved)
        {
            return schedules;
        }
        foreach (JsonProperty property in saved.EnumerateObject())
        {
            if (!IsKnownKey(property.Name) || property.Value.ValueKind != JsonValueKind.Object) continue;
            DateOnly? date = null;
            int days = 0;
            if (property.Value.TryGetProperty("SendDate", out JsonElement dateValue) && dateValue.ValueKind != JsonValueKind.Null)
            {
                if (dateValue.ValueKind != JsonValueKind.String || !DateOnly.TryParseExact(dateValue.GetString(), "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed)) continue;
                date = parsed;
            }
            if (property.Value.TryGetProperty("RepeatDays", out JsonElement daysValue)
                && (daysValue.ValueKind != JsonValueKind.Number || !daysValue.TryGetInt32(out days))) continue;
            TemplateSchedule schedule = new(date, days);
            if (schedule.IsValid && schedule.IsSet) schedules[property.Name] = schedule;
        }

        return schedules;
    }

    /// <summary>
    /// Saves the schedules that are set. Entries this version does not know are written back unchanged.
    /// </summary>
    public async Task SaveAsync(IReadOnlyDictionary<string, TemplateSchedule> schedules, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedules);
        foreach ((string key, TemplateSchedule schedule) in schedules)
        {
            MessageCategory category = MessageCategory.Find(key);
            if (!schedule.IsValid)
                throw new ArgumentException(IntegrationText.Format("CustomTemplateRepeatInvalid", category.Name, TemplateSchedule.MaxRepeatDays));
        }
        JsonElement? existing = await UserDataFile.ReadBeforeReplaceAsync(filePath, JsonValueKind.Object, cancellationToken).ConfigureAwait(false);
        await UserDataFile.WriteAsync(filePath, writer =>
        {
            writer.WriteStartObject();
            foreach ((string key, TemplateSchedule schedule) in schedules.Where(pair => pair.Value.IsSet))
            {
                writer.WriteStartObject(key);
                if (schedule.SendDate is { } date) writer.WriteString("SendDate", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                writer.WriteNumber("RepeatDays", schedule.RepeatDays);
                writer.WriteEndObject();
            }
            if (existing is { } previous)
            {
                foreach (JsonProperty property in previous.EnumerateObject())
                {
                    if (!IsKnownKey(property.Name) && !schedules.ContainsKey(property.Name)) property.WriteTo(writer);
                }
            }
            writer.WriteEndObject();
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
    }
}
