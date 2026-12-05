namespace ERSoftSMSBox.Messaging;

/// <summary>
/// Ties screens and automatic plans to a saved template by key, so they use the template's current text instead of an
/// old copy: "Category:Due10" for a category template, "Custom:Name" for one of the user's own templates.
/// </summary>
internal static class PlanTemplates
{
    internal const string CategoryPrefix = "Category:";
    internal const string CustomPrefix = "Custom:";
    internal const string PresetPrefix = "Preset:";

    internal static string CategoryKey(MessageCategory category) => CategoryPrefix + category.Key;

    internal static string CustomKey(string name) => CustomPrefix + name.Trim();

    internal static string PresetKey(string name) => PresetPrefix + name;

    /// <summary>Whether an automatic plan may follow the template with this key.</summary>
    internal static bool CanLink(string? key)
        => key is not null && key.Length <= 200
            && (key.StartsWith(CategoryPrefix, StringComparison.Ordinal) || key.StartsWith(CustomPrefix, StringComparison.Ordinal));

    /// <summary>
    /// Returns the plan as it runs on <paramref name="today"/>: with the linked template's current text, date and day
    /// count. Returns no plan, with the reason, when it must not send.
    /// </summary>
    internal static (AutomaticSmsPlan? Plan, string? Reason) Resolve(AutomaticSmsPlan plan,
        IReadOnlyDictionary<string, string> categoryTemplates, IReadOnlyList<CustomTemplate> customTemplates, DateOnly today,
        IReadOnlyDictionary<string, TemplateSchedule>? categorySchedules = null)
    {
        if (plan.TemplateKey is not { } key)
        {
            return (plan, null);
        }
        if (key.StartsWith(CategoryPrefix, StringComparison.Ordinal))
        {
            string categoryKey = key[CategoryPrefix.Length..];
            if (!categoryTemplates.TryGetValue(categoryKey, out string? text) || text.Length == 0)
            {
                return (null, $"Bağlı şablon bulunamadı veya silinmiş ({categoryKey}); gönderim yapılmadı.");
            }
            TemplateSchedule schedule = categorySchedules?.GetValueOrDefault(categoryKey) ?? TemplateSchedule.None;
            string name = MessageCategory.All.FirstOrDefault(category => category.Key == categoryKey)?.Name ?? categoryKey;
            return Scheduled(plan, text, schedule, name, today);
        }
        if (key.StartsWith(CustomPrefix, StringComparison.Ordinal))
        {
            string name = key[CustomPrefix.Length..];
            CustomTemplate? template = customTemplates.FirstOrDefault(item => CustomTemplateStore.SameName(item.Name, name));
            if (template is null)
            {
                return (null, $"Bağlı şablon bulunamadı veya silinmiş ({name}); gönderim yapılmadı.");
            }
            return Scheduled(plan, template.Text, new TemplateSchedule(template.SendDate, template.RepeatDays), template.Name, today);
        }

        return (null, $"Bağlı şablon tanınmadı ({key}); gönderim yapılmadı.");
    }

    /// <summary>
    /// The key a template link has after the user's own templates were renamed (old saved name → new name), so plans and
    /// screens keep following a template whose name changed. Other keys are returned as they are.
    /// </summary>
    internal static string? Renamed(string? key, IReadOnlyDictionary<string, string> renames)
    {
        if (key is null || !key.StartsWith(CustomPrefix, StringComparison.Ordinal)) return key;
        string name = key[CustomPrefix.Length..];
        foreach ((string from, string to) in renames)
        {
            if (CustomTemplateStore.SameName(from, name)) return CustomKey(to);
        }
        return key;
    }

    /// <summary>Plans whose linked template was renamed, with the new key; null when no plan changes.</summary>
    internal static IReadOnlyList<AutomaticSmsPlan>? Renamed(IReadOnlyList<AutomaticSmsPlan> plans, IReadOnlyDictionary<string, string> renames)
    {
        if (renames.Count == 0) return null;
        bool changed = false;
        AutomaticSmsPlan[] updated = plans.Select(plan =>
        {
            string? key = Renamed(plan.TemplateKey, renames);
            if (key == plan.TemplateKey) return plan;
            changed = true;
            return plan with { TemplateKey = key };
        }).ToArray();
        return changed ? updated : null;
    }

    private static (AutomaticSmsPlan? Plan, string? Reason) Scheduled(AutomaticSmsPlan plan, string text, TemplateSchedule schedule,
        string name, DateOnly today)
        => schedule.Waiting(today) ? (null, schedule.WaitingReason(name))
            : (plan with { Template = text, RepeatDays = schedule.RepeatOn(today) ?? plan.RepeatDays }, null);
}
