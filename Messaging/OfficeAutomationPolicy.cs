using System.Globalization;
using System.Text;

namespace ERSoftSMSBox.Messaging;

internal static class OfficeAutomationPolicy
{
    internal const string DefaultCampaign = "Sayın {AdSoyad}, salı kampanyalarımızı öğrenmek için {Ofis} mağazamıza bekleriz. Detaylı bilgi için mağazamızla iletişime geçebilirsiniz.";
    internal static readonly Guid BirthdayId = new("a108fbe4-5202-4a27-ade9-20351e659944");
    internal static readonly Guid CampaignId = new("6737f9eb-ad28-4413-bbf6-26959321958b");

    internal static bool IsCentral(string code, string description)
    {
        string normalized = (code + " " + description).ToUpperInvariant().Normalize(NormalizationForm.FormD);
        string text = new(normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
        return text.Split([' ', '-', '_', '.', '/', '\\'], StringSplitOptions.RemoveEmptyEntries).Contains("MERKEZ", StringComparer.Ordinal);
    }

    internal static bool Allows(string code, string description, IReadOnlyCollection<string> excluded)
        => !string.IsNullOrWhiteSpace(code) && !IsCentral(code, description)
            && !excluded.Contains(code.Trim(), StringComparer.OrdinalIgnoreCase);

    internal static readonly TimeOnly DefaultStart = new(9, 0);
    internal static readonly TimeOnly DefaultEnd = new(21, 0);

    /// <summary>Uses saved hours, including files created before the custom-window flag existed.</summary>
    internal static (TimeOnly Start, TimeOnly End) Window(ReminderSettings settings)
        => settings.StartTime < settings.EndTime ? (settings.StartTime, settings.EndTime) : (DefaultStart, DefaultEnd);

    internal static string WindowText(ReminderSettings settings)
    {
        (TimeOnly start, TimeOnly end) = Window(settings);
        return $"{start:HH:mm}–{end:HH:mm}";
    }

    internal static bool InWindow(ReminderSettings settings, DateTime now)
    {
        (TimeOnly start, TimeOnly end) = Window(settings);
        TimeOnly time = TimeOnly.FromDateTime(now);
        return time >= start && time < end;
    }

    internal static AutomaticSmsPlan Apply(AutomaticSmsPlan plan, IReadOnlyCollection<string> centralCodes,bool onlyOverdueBalances=false,
        TimeOnly? start=null,TimeOnly? end=null)
        => plan with { ExcludeCentralOffice = true, ExcludedOfficeCodes = plan.ExcludedOfficeCodes.Concat(centralCodes).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            StartTime = start ?? DefaultStart, EndTime = end ?? DefaultEnd, AllDay = false,OnlyOverdueBalances=plan.CategoryKey!="Campaign"&&(plan.OnlyOverdueBalances||onlyOverdueBalances) };

    internal static AutomaticSmsPlan Apply(AutomaticSmsPlan plan, ReminderSettings settings)
    {
        (TimeOnly start, TimeOnly end) = Window(settings);
        return Apply(plan, settings.CentralOfficeCodes, settings.OnlyOverdueBalances, start, end);
    }

    internal static AutomaticSmsPlan ApplyWindow(AutomaticSmsPlan plan,ReminderSettings settings)
    {
        (TimeOnly start,TimeOnly end)=Window(settings);
        return plan with{StartTime=start,EndTime=end,AllDay=false,
            OnlyOverdueBalances=plan.CategoryKey!="Campaign"&&(plan.OnlyOverdueBalances||settings.OnlyOverdueBalances)};
    }

    internal static bool HasOverdueBalance(SmsRecipient customer)
        =>customer.BalanceVerified&&customer.Debt>0&&customer.OverdueAmount>0;

    internal static AutomaticSmsPlan[] BuiltInPlans(ReminderSettings settings, string scope)
    {
        List<AutomaticSmsPlan> plans = [];
        if (settings.Enabled && settings.BirthdayEnabled)
            plans.Add(new() { Id = BirthdayId, Name = "Doğum günü kutlaması", DatabaseScope = scope,
                CategoryKey = "BirthdayToday", TemplateKey = PlanTemplates.CategoryPrefix + "BirthdayToday",
                Template = MessageTemplateStore.DefaultFor(MessageCategory.Find("BirthdayToday")), RepeatDays = 1, CalendarDayRepeat = true });
        if (settings.Enabled && settings.TuesdayCampaignEnabled)
            plans.Add(new() { Id = CampaignId, Name = "Salı kampanyası", DatabaseScope = scope, Template = settings.TuesdayCampaignTemplate,
                CategoryKey="Campaign", Balance=SmsBalanceFilter.Zero,
                SendDay = DayOfWeek.Tuesday, RepeatDays = 1, CalendarDayRepeat = true });
        return plans.ToArray();
    }
}
