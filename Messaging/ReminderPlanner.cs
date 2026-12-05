namespace ERSoftSMSBox.Messaging;

internal sealed record ReminderPlan(IReadOnlyList<SmsOutgoing> Messages, int Scanned, int InvalidPhones,
    int SharedPhones, int RecentContacts, int DeletedTemplates, int Ineligible, int DuplicateRows)
{
    internal string Detail => Integrations.IntegrationText.Format("ReminderExclusions", Scanned, InvalidPhones,
        SharedPhones, RecentContacts, DeletedTemplates, Ineligible, DuplicateRows);
}

/// <summary>Builds non-overlapping due reminders from fresh customer data and persisted outcomes.</summary>
internal static class ReminderPlanner
{
    internal static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow,
        TimeZoneInfo.FindSystemTimeZoneById("Turkey Standard Time"));

    internal static bool InWindow(ReminderSettings settings, DateTime now)
        => settings.Enabled && TimeOnly.FromDateTime(now) >= settings.StartTime
            && TimeOnly.FromDateTime(now) < settings.EndTime;

    internal static IReadOnlyList<SmsOutgoing> Plan(IReadOnlyList<SmsRecipient> customers,
        IReadOnlyDictionary<string, string> templates, IReadOnlyList<SmsLogEntry> history,
        ReminderSettings settings, DateTime now, string scope)
        => BuildPlan(customers, templates, history, settings, now, scope).Messages;

    internal static ReminderPlan BuildPlan(IReadOnlyList<SmsRecipient> customers,
        IReadOnlyDictionary<string, string> templates, IReadOnlyList<SmsLogEntry> history,
        ReminderSettings settings, DateTime now, string scope)
    {
        if (!InWindow(settings, now)) return new([], customers.Count, 0, 0, 0, 0, customers.Count, 0);
        DateTime cutoff = now.AddDays(-settings.RepeatDays);
        SmsLogEntry[] recent = history.Where(entry => entry.Time > cutoff
            && (entry.Status is SmsLogStatus.Sent or SmsLogStatus.Unknown
                || entry.Source == "AutomaticDue" && entry.Status == SmsLogStatus.Failed)
            && (entry.Scope == scope || string.IsNullOrEmpty(entry.Scope))).ToArray();
        HashSet<string> contactedPhones = recent.Select(entry => entry.Phone).ToHashSet(StringComparer.Ordinal);
        HashSet<(string Office, string Customer)> contactedCustomers = recent
            .Where(entry => entry.CustomerCode.Length > 0).Select(entry => (entry.OfficeCode, entry.CustomerCode)).ToHashSet();
        HashSet<string> shared = customers.Select(customer => (Customer: customer, Phone: SmsDraftService.NormalizePhone(customer.Phone)))
            .Where(item => item.Phone is not null).GroupBy(item => item.Phone!)
            .Where(group => group.Select(item => (item.Customer.OfficeCode, item.Customer.CustomerCode)).Distinct().Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        List<SmsOutgoing> messages = [];
        int invalid = 0, sharedCount = 0, recentCount = 0, deleted = 0, ineligible = 0, duplicate = 0;
        HashSet<string> plannedPhones = [];
        foreach (SmsRecipient customer in customers)
        {
            if (customer.LegalFollowUp || customer.DueDate is null || customer.ReferenceDate is null) { ineligible++; continue; }
            MessageCategory? category = MessageCategory.FindDueBucket(customer.DaysOverdue, customer.Debt);
            string? phone = SmsDraftService.NormalizePhone(customer.Phone);
            if (category is null) { ineligible++; continue; }
            if (phone is null) { invalid++; continue; }
            if (shared.Contains(phone)) { sharedCount++; continue; }
            if (contactedPhones.Contains(phone)
                || contactedCustomers.Contains((customer.OfficeCode, customer.CustomerCode))
                || customer.LastReminderDate > cutoff || customer.LastSentDate > cutoff) { recentCount++; continue; }
            string template = templates.TryGetValue(category.Key, out string? saved) ? saved : MessageTemplateStore.DefaultFor(category);
            if (template.Length == 0) { deleted++; continue; }
            // A general overdue edit applies to untouched buckets and preserves specialized or deleted templates.
            if (template == MessageTemplateStore.DefaultFor(category)
                && templates.TryGetValue("Overdue", out string? general) && general.Length > 0)
                template = general;
            string text = SmsDraftService.Render(customer, template);
            if (text.Length > 1000) throw new ArgumentException(Integrations.IntegrationText.Get("SmsDraftTooLong"));
            if (!plannedPhones.Add(phone)) { duplicate++; continue; }
            messages.Add(new SmsOutgoing(customer.CustomerCode, customer.FullName, customer.OfficeCode,
                customer.OfficeDescription, phone, text, Source: "AutomaticDue", CategoryKey: category.Key,
                ScheduleWindow: $"{settings.StartTime:HH:mm}–{settings.EndTime:HH:mm} (Türkiye)", Scope: scope));
        }
        return new(messages, customers.Count, invalid, sharedCount, recentCount, deleted, ineligible, duplicate);
    }
}
