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

    private static readonly IReadOnlyDictionary<string, TemplateSchedule> NoSchedules = new Dictionary<string, TemplateSchedule>();

    /// <summary>
    /// The date and day count that apply to a due group: its own, else those of the general overdue template.
    /// </summary>
    internal static TemplateSchedule ScheduleFor(MessageCategory category, IReadOnlyDictionary<string, TemplateSchedule> schedules)
        => schedules.TryGetValue(category.Key, out TemplateSchedule? own) && own.IsSet ? own
            : schedules.TryGetValue("Overdue", out TemplateSchedule? general) && general.IsSet ? general
            : TemplateSchedule.None;

    /// <summary>Whether a due template has its own date, so it is sent even when due reminders as a whole are off.</summary>
    internal static bool HasDatedDueTemplate(IReadOnlyDictionary<string, TemplateSchedule> schedules)
        => MessageCategory.All.Any(category => category.Kind == MessageCategoryKind.DueRange
            && schedules.TryGetValue(category.Key, out TemplateSchedule? schedule) && schedule.SendDate is not null);

    /// <summary>The earliest log time the planner needs to know who was already messaged.</summary>
    internal static DateTime HistoryStart(ReminderSettings settings, IReadOnlyDictionary<string, TemplateSchedule> schedules, DateTime now)
    {
        DateOnly today = DateOnly.FromDateTime(now);
        int days = schedules.Values.Select(schedule => schedule.RepeatOn(today) ?? 0).Append(settings.RepeatDays).Max();
        return now.AddDays(-days);
    }

    internal static ReminderPlan BuildPlan(IReadOnlyList<SmsRecipient> customers,
        IReadOnlyDictionary<string, string> templates, IReadOnlyList<SmsLogEntry> history,
        ReminderSettings settings, DateTime now, string scope, IReadOnlyDictionary<string, TemplateSchedule>? schedules = null)
    {
        if (!InWindow(settings, now)) return new([], customers.Count, 0, 0, 0, 0, customers.Count, 0);
        schedules ??= NoSchedules;
        DateOnly today = DateOnly.FromDateTime(now);
        DateTime earliest = HistoryStart(settings, schedules, now);
        Dictionary<string, DateTime> lastByPhone = new(StringComparer.Ordinal);
        Dictionary<(string Office, string Customer), DateTime> lastByCustomer = [];
        foreach (SmsLogEntry entry in history.Where(entry => entry.Time > earliest
            && (!settings.OfficeAutomationPolicy || entry.Source == "AutomaticDue" || entry.Source == ""
                || MessageCategory.All.Any(category => category.Key == entry.CategoryKey && category.Kind == MessageCategoryKind.DueRange))
            && (entry.Status is SmsLogStatus.Sent or SmsLogStatus.Unknown
                || entry.Source == "AutomaticDue" && entry.Status == SmsLogStatus.Failed)
            && (entry.Scope == scope || string.IsNullOrEmpty(entry.Scope))))
        {
            if (!lastByPhone.TryGetValue(entry.Phone, out DateTime phoneTime) || entry.Time > phoneTime) lastByPhone[entry.Phone] = entry.Time;
            if (entry.CustomerCode.Length == 0) continue;
            (string, string) customerKey = (entry.OfficeCode, entry.CustomerCode);
            if (!lastByCustomer.TryGetValue(customerKey, out DateTime customerTime) || entry.Time > customerTime) lastByCustomer[customerKey] = entry.Time;
        }
        HashSet<string> shared = customers.Select(customer => (Customer: customer, Phone: SmsDraftService.NormalizePhone(customer.Phone)))
            .Where(item => item.Phone is not null).GroupBy(item => item.Phone!)
            .Where(group => group.Select(item => (item.Customer.OfficeCode, item.Customer.CustomerCode)).Distinct().Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        List<SmsOutgoing> messages = [];
        int invalid = 0, sharedCount = 0, recentCount = 0, deleted = 0, ineligible = 0, duplicate = 0;
        HashSet<string> plannedPhones = [];
        foreach (SmsRecipient customer in customers)
        {
            if(settings.OnlyOverdueBalances&&!OfficeAutomationPolicy.HasOverdueBalance(customer)){ineligible++;continue;}
            if (settings.OfficeAutomationPolicy && !OfficeAutomationPolicy.Allows(customer.OfficeCode, customer.OfficeDescription, settings.CentralOfficeCodes))
            { ineligible++; continue; }
            if (customer.LegalFollowUp && !settings.IncludeLegal || customer.ExecutionFollowUp && !settings.IncludeExecution
                || customer.DueDate is null || customer.OverdueAmount is null or <= 0) { ineligible++; continue; }
            MessageCategory? category = customer.ExecutionFollowUp && customer.CaseInfoVerified ? MessageCategory.Find("ExecutionOverdue")
                : customer.LegalFollowUp && customer.CaseInfoVerified ? MessageCategory.Find("LegalOverdue")
                : MessageCategory.FindDueBucket(customer.DaysOverdue, customer.OverdueAmount.Value);
            string? phone = SmsDraftService.NormalizePhone(customer.Phone);
            if (category is null) { ineligible++; continue; }
            if (phone is null) { invalid++; continue; }
            if (shared.Contains(phone)) { sharedCount++; continue; }
            // A template with its own date sends from that date and every N days, even when due reminders are off.
            TemplateSchedule schedule = ScheduleFor(category, schedules);
            if (!settings.DueRemindersEnabled && schedule.SendDate is null || schedule.Waiting(today)) { ineligible++; continue; }
            int repeat=schedule.RepeatOn(today) ?? settings.RepeatDays;
            DateTime cutoff=repeat==1 ? now.Date : now.AddDays(-repeat);
            bool Recent(DateTime? time)=>time.HasValue&&(repeat==1 ? time.Value>=cutoff : time.Value>cutoff);
            if (lastByPhone.TryGetValue(phone,out DateTime phoneSent)&&Recent(phoneSent)
                || lastByCustomer.TryGetValue((customer.OfficeCode,customer.CustomerCode),out DateTime customerSent)&&Recent(customerSent)
                || Recent(customer.LastReminderDate)||Recent(customer.LastSentDate)) { recentCount++; continue; }
            string template = templates.TryGetValue(category.Key, out string? saved) ? saved : MessageTemplateStore.DefaultFor(category);
            if (template.Length == 0) { deleted++; continue; }
            // A general overdue edit applies to untouched buckets and preserves specialized or deleted templates.
            if (category.Key is not ("LegalOverdue" or "ExecutionOverdue") && template == MessageTemplateStore.DefaultFor(category)
                && templates.TryGetValue("Overdue", out string? general) && general.Length > 0)
                template = general;
            string text = SmsDraftService.Render(customer with { UseOverdueAmount = true }, template);
            if (text.Length > 1000) throw new ArgumentException(Integrations.IntegrationText.Get("SmsDraftTooLong"));
            if (!plannedPhones.Add(phone)) { duplicate++; continue; }
            messages.Add(new SmsOutgoing(customer.CustomerCode, customer.FullName, customer.OfficeCode,
                customer.OfficeDescription, phone, text, Source: "AutomaticDue", CategoryKey: category.Key,
                ScheduleWindow: $"{settings.StartTime:HH:mm}–{settings.EndTime:HH:mm} (Türkiye)", Scope: scope,
                OverdueAmount:customer.OverdueAmount,OverdueCurrency:customer.OverdueCurrency));
        }
        return new(messages, customers.Count, invalid, sharedCount, recentCount, deleted, ineligible, duplicate);
    }
}
