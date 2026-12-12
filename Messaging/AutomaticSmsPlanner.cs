namespace ERSoftSMSBox.Messaging;

internal static class AutomaticSmsPlanner
{
    internal static bool IsAutomatic(string source) => source is "AutomaticDue" or "AutomaticBulk" or "AutomaticPayment" or "AutomaticReceipt";
    internal static bool InWindow(AutomaticSmsPlan plan, DateTime now)
        => plan.Enabled && (plan.ScheduledAt is null || now >= plan.ScheduledAt)
            && (!plan.SendOnce || now.Date == plan.ScheduledAt!.Value.Date)
            && (!plan.SendDay.HasValue || now.DayOfWeek == plan.SendDay)
            && (plan.RunsAllDay || TimeOnly.FromDateTime(now) >= plan.StartTime && TimeOnly.FromDateTime(now) < plan.EndTime);
    internal static string WindowText(AutomaticSmsPlan plan)=>plan.RunsAllDay ? "24 saat (Türkiye)" : $"{plan.StartTime:HH:mm}–{plan.EndTime:HH:mm} (Türkiye)";

    internal static ReminderPlan BuildPlan(IReadOnlyList<SmsRecipient> customers, AutomaticSmsPlan plan,
        IReadOnlyList<SmsLogEntry> history, DateTime now, string databaseScope)
    {
        plan.Validate();
        if (!InWindow(plan, now) || plan.DatabaseScope != databaseScope) return new([], 0, 0, 0, 0, 0, 0, 0);
        MessageCategory category = MessageCategory.Find(plan.CategoryKey);
        HashSet<SmsCustomerKey> selected = plan.Recipients.ToHashSet();
        SmsRecipient[] scoped = customers.Where(customer => (plan.AllOffices || plan.OfficeCodes.Contains(customer.OfficeCode, StringComparer.Ordinal))
            && (selected.Count == 0 || selected.Contains(new SmsCustomerKey(customer.OfficeCode, customer.CustomerCode)))
            && (!plan.ExcludeCentralOffice || OfficeAutomationPolicy.Allows(customer.OfficeCode, customer.OfficeDescription, plan.ExcludedOfficeCodes))).ToArray();
        HashSet<string> shared = scoped.GroupBy(customer => SmsDraftService.NormalizePhone(customer.Phone))
            .Where(group => group.Key is not null && group.Select(customer => (customer.OfficeCode, customer.CustomerCode)).Distinct().Count() > 1)
            .Select(group => group.Key!).ToHashSet();
        SmsLogEntry[] recent = history.Where(entry => (plan.SendOnce || (plan.CalendarDayRepeat ? entry.Time >= now.Date : entry.Time > now.AddDays(-plan.RepeatDays)))
            && (entry.Status is SmsLogStatus.Sent or SmsLogStatus.Unknown || entry.Status == SmsLogStatus.Failed && IsAutomatic(entry.Source))
            && (entry.Scope == databaseScope || string.IsNullOrEmpty(entry.Scope))
            && (entry.PlanId == plan.Id || entry.Source == "" && entry.Message == plan.Template)).ToArray();
        var byPhone = recent.ToLookup(entry => entry.Phone);
        var byCustomer = recent.ToLookup(entry => (entry.OfficeCode, entry.CustomerCode));
        HashSet<string> planned = [];
        List<SmsOutgoing> messages = [];
        int invalid = 0, conflicts = 0, repeats = 0, ineligible = 0, duplicates = 0;
        foreach (SmsRecipient customer in scoped)
        {
            if(plan.OnlyOverdueBalances&&category.Kind!=MessageCategoryKind.Campaign&&!OfficeAutomationPolicy.HasOverdueBalance(customer)){ineligible++;continue;}
            decimal balance=category.Kind==MessageCategoryKind.DueRange ? customer.OverdueAmount ?? 0 : customer.Debt;
            bool balanceMatches = plan.Balance switch { SmsBalanceFilter.Zero => balance == 0, SmsBalanceFilter.Positive => balance > 0, _ => true };
            bool categoryMatches = category.Kind switch
            {
                MessageCategoryKind.All => true,
                MessageCategoryKind.Campaign => CampaignEligibility.Allows(customer),
                MessageCategoryKind.DueRange => customer.OverdueAmount > 0 && customer.DueDate is not null
                    && customer.DaysOverdue >= category.MinDays && (category.MaxDays is null || customer.DaysOverdue <= category.MaxDays),
                MessageCategoryKind.Birthday => customer.DaysToBirthday >= 0 && customer.DaysToBirthday <= category.BirthdayWindowDays,
                _ => false
            };
            if (!balanceMatches || !categoryMatches || category.Key=="LegalOverdue" && (!customer.CaseInfoVerified || !customer.LegalFollowUp)
                || category.Key=="ExecutionOverdue" && (!customer.CaseInfoVerified || !customer.ExecutionFollowUp)) { ineligible++; continue; }
            string? phone = SmsDraftService.NormalizePhone(customer.Phone);
            if (phone is null) { invalid++; continue; }
            if (shared.Contains(phone)) { conflicts++; continue; }
            SmsLogEntry[] previous = byPhone[phone].Concat(byCustomer[(customer.OfficeCode, customer.CustomerCode)])
                .DistinctBy(entry => entry.Id).ToArray();
            bool paymentChanged = !plan.SendOnce && !plan.CalendarDayRepeat && category.Kind is not (MessageCategoryKind.Birthday or MessageCategoryKind.Campaign) && HasNewPayment(customer, previous, now);
            if (previous.Length > 0 && !paymentChanged) { repeats++; continue; }
            if (!planned.Add(phone)) { duplicates++; continue; }
            string text = SmsDraftService.Render(customer with { UseOverdueAmount = category.Kind == MessageCategoryKind.DueRange }, plan.Template);
            if (text.Length > 1000) throw new ArgumentException(Integrations.IntegrationText.Get("SmsDraftTooLong"));
            messages.Add(new SmsOutgoing(customer.CustomerCode, customer.FullName, customer.OfficeCode, customer.OfficeDescription,
                phone, text, Source: paymentChanged ? "AutomaticPayment" : "AutomaticBulk", CategoryKey: category.Key,
                ScheduleWindow: WindowText(plan), Scope: databaseScope, PlanId: plan.Id, PlanName: plan.Name,
                BalanceAtSend: customer.BalanceVerified ? customer.Debt : null, PaymentDateAtSend: customer.LastPaymentDate,
                OverdueAmount:category.Kind==MessageCategoryKind.DueRange ? customer.OverdueAmount : null,OverdueCurrency:customer.OverdueCurrency,
                PaymentSourceDatabase:category.Kind==MessageCategoryKind.DueRange ? plan.ReceiptDatabase : ""));
        }
        return new(messages, scoped.Length, invalid, conflicts, repeats, 0, ineligible, duplicates);
    }

    private static bool HasNewPayment(SmsRecipient customer, IReadOnlyList<SmsLogEntry> previous, DateTime now)
    {
        if (customer.LastPaymentDate is not DateTime paymentDate || paymentDate.Date > now.Date || previous.Count == 0) return false;
        // The same observed payment/balance must never create another notification, including after restart or a timeout.
        DateTime latestTime = previous.Max(entry => entry.Time);
        SmsLogEntry[] latestEntries = previous.Where(entry => entry.Time == latestTime).ToArray();
        if (latestEntries.Any(entry => entry.BalanceAtSend == customer.Debt && entry.PaymentDateAtSend == paymentDate)) return false;
        SmsLogEntry latest = latestEntries[0];
        DateTime previousPayment = latest.PaymentDateAtSend ?? latest.Time;
        return paymentDate > previousPayment || paymentDate.Date == now.Date && latest.BalanceAtSend.HasValue
            && customer.Debt < latest.BalanceAtSend.Value;
    }
}
