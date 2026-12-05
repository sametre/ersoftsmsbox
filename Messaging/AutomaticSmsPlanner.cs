namespace ERSoftSMSBox.Messaging;

internal static class AutomaticSmsPlanner
{
    internal static bool IsAutomatic(string source) => source is "AutomaticDue" or "AutomaticBulk";
    internal static bool InWindow(AutomaticSmsPlan plan, DateTime now)
        => plan.Enabled && TimeOnly.FromDateTime(now) >= plan.StartTime && TimeOnly.FromDateTime(now) < plan.EndTime;

    internal static ReminderPlan BuildPlan(IReadOnlyList<SmsRecipient> customers, AutomaticSmsPlan plan,
        IReadOnlyList<SmsLogEntry> history, DateTime now, string databaseScope)
    {
        plan.Validate();
        if (!InWindow(plan, now) || plan.DatabaseScope != databaseScope) return new([], 0, 0, 0, 0, 0, 0, 0);
        MessageCategory category = MessageCategory.Find(plan.CategoryKey);
        SmsRecipient[] scoped = customers.Where(customer => plan.AllOffices || plan.OfficeCodes.Contains(customer.OfficeCode, StringComparer.Ordinal)).ToArray();
        HashSet<string> shared = scoped.GroupBy(customer => SmsDraftService.NormalizePhone(customer.Phone))
            .Where(group => group.Key is not null && group.Select(customer => (customer.OfficeCode, customer.CustomerCode)).Distinct().Count() > 1)
            .Select(group => group.Key!).ToHashSet();
        SmsLogEntry[] recent = history.Where(entry => entry.Time > now.AddDays(-plan.RepeatDays)
            && (entry.Status is SmsLogStatus.Sent or SmsLogStatus.Unknown || entry.Status == SmsLogStatus.Failed && IsAutomatic(entry.Source))
            && (entry.Scope == databaseScope || string.IsNullOrEmpty(entry.Scope))
            && (entry.PlanId == plan.Id || entry.Source == "" && entry.Message == plan.Template)).ToArray();
        HashSet<string> phones = recent.Select(entry => entry.Phone).ToHashSet();
        HashSet<(string, string)> contacts = recent.Select(entry => (entry.OfficeCode, entry.CustomerCode)).ToHashSet();
        HashSet<string> planned = [];
        List<SmsOutgoing> messages = [];
        int invalid = 0, conflicts = 0, repeats = 0, ineligible = 0, duplicates = 0;
        foreach (SmsRecipient customer in scoped)
        {
            bool balanceMatches = plan.Balance switch { SmsBalanceFilter.Zero => customer.Debt == 0, SmsBalanceFilter.Positive => customer.Debt > 0, _ => true };
            bool categoryMatches = category.Kind switch
            {
                MessageCategoryKind.All => true,
                MessageCategoryKind.DueRange => !customer.LegalFollowUp && customer.Debt > 0 && customer.DueDate is not null
                    && customer.DaysOverdue >= category.MinDays && (category.MaxDays is null || customer.DaysOverdue <= category.MaxDays),
                MessageCategoryKind.Birthday => customer.DaysToBirthday >= 0 && customer.DaysToBirthday <= category.BirthdayWindowDays,
                _ => false
            };
            if (!balanceMatches || !categoryMatches) { ineligible++; continue; }
            string? phone = SmsDraftService.NormalizePhone(customer.Phone);
            if (phone is null) { invalid++; continue; }
            if (shared.Contains(phone)) { conflicts++; continue; }
            if (phones.Contains(phone) || contacts.Contains((customer.OfficeCode, customer.CustomerCode))) { repeats++; continue; }
            if (!planned.Add(phone)) { duplicates++; continue; }
            string text = SmsDraftService.Render(customer, plan.Template);
            if (text.Length > 1000) throw new ArgumentException(Integrations.IntegrationText.Get("SmsDraftTooLong"));
            messages.Add(new SmsOutgoing(customer.CustomerCode, customer.FullName, customer.OfficeCode, customer.OfficeDescription,
                phone, text, Source: "AutomaticBulk", CategoryKey: category.Key,
                ScheduleWindow: $"{plan.StartTime:HH:mm}–{plan.EndTime:HH:mm} (Türkiye)", Scope: databaseScope, PlanId: plan.Id, PlanName: plan.Name));
        }
        return new(messages, scoped.Length, invalid, conflicts, repeats, 0, ineligible, duplicates);
    }
}
