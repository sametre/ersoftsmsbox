using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class ReminderPlannerTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0);
    private static readonly ReminderSettings Settings = new() { Enabled = true, RepeatDays=3 };
    private static SmsRecipient Customer(string code = "C1", string phone = "05321234567", int days = 5)
        => new(code, "Ali", "01", "Merkez", phone, 500, Now.AddDays(-days), days,
            DueDate: Now.AddDays(-days),OverdueAmount:500,OverdueCurrency:"TL",OverdueInstallmentCount:1);
    private static SmsLogEntry Log(SmsLogStatus status, DateTime time, string scope = "db")
        => new(Guid.NewGuid(), time, "batch", "test", "C1", "Ali", "01", "Merkez", "905321234567", "old",
            status, "", Source: "AutomaticDue", Scope: scope);

    [TestCase(9, 59, false)]
    [TestCase(10, 0, true)]
    [TestCase(17, 59, true)]
    [TestCase(18, 0, false)]
    public void WindowIncludesStartAndExcludesEnd(int hour, int minute, bool expected)
        => Assert.That(ReminderPlanner.InWindow(Settings, Now.Date.AddHours(hour).AddMinutes(minute)), Is.EqualTo(expected));

    [Test]
    public void LegacySettingsDoNotStartSendingUntilSaved()
        => Assert.That(ReminderPlanner.Plan([Customer()], new Dictionary<string, string>(), [], new(), Now, "db"), Is.Empty);

    [Test]
    public void EveryDueCustomerUsesExactlyOneNonOverlappingBucket()
    {
        Dictionary<string, string> templates = new() { ["Due5"] = "ilk {CariKodu}", ["Due10"] = "ikinci {CariKodu}", ["Overdue"] = "unused" };
        var plan = ReminderPlanner.Plan([Customer(), Customer("C2", "05339876543", 8)], templates, [], Settings, Now, "db");
        Assert.That(plan.Select(message => message.Text), Is.EqualTo(new[] { "ilk C1", "ikinci C2" }));
        Assert.That(plan.All(message => message.Source == "AutomaticDue" && message.ScheduleWindow.Contains("10:00")), Is.True);
    }

    [TestCase(SmsLogStatus.Sent)]
    [TestCase(SmsLogStatus.Unknown)]
    [TestCase(SmsLogStatus.Failed)]
    public void RestartAndTemplateEditsDoNotRepeatRecentAutomaticAttempts(SmsLogStatus status)
        => Assert.That(ReminderPlanner.Plan([Customer()], new Dictionary<string, string>(),
            [Log(status, Now.AddDays(-2))], Settings, Now, "db"), Is.Empty);

    [Test]
    public void RepeatIsAllowedOnlyAfterConfiguredInterval()
        => Assert.That(ReminderPlanner.Plan([Customer()], new Dictionary<string, string>(),
            [Log(SmsLogStatus.Sent, Now.AddDays(-3))], Settings, Now, "db"), Has.Count.EqualTo(1));

    [TestCase(0, 0, 0)]
    [TestCase(0, 10, 0)]
    [TestCase(-1, 23, 1)]
    public void DailyRemindersUseTheCalendarDay(int dayOffset,int hour,int expected)
    {
        var messages=ReminderPlanner.Plan([Customer()],new Dictionary<string,string>(),
            [Log(SmsLogStatus.Sent,Now.Date.AddDays(dayOffset).AddHours(hour))],Settings with{RepeatDays=1},Now,"db");
        Assert.That(messages,Has.Count.EqualTo(expected));
    }

    [TestCase(false,"LegalOverdue")]
    [TestCase(true,"ExecutionOverdue")]
    public void VerifiedCollectionCasesUseTheirOwnTemplateAndOnlyTheRemainingOverdueAmount(bool execution,string category)
    {
        SmsRecipient customer=Customer() with{Debt=4650,OverdueAmount=650,CaseInfoVerified=true,LegalFollowUp=!execution,ExecutionFollowUp=execution};
        var messages=ReminderPlanner.Plan([customer],new Dictionary<string,string>{{category,"{CariKodu}: {Borc}"},{"Overdue","GENEL"}},
            [],Settings with{RepeatDays=1},Now,"db");
        Assert.That(messages.Single().CategoryKey,Is.EqualTo(category));
        Assert.That(messages.Single().Text,Does.Contain("650").And.Not.Contain("4.650").And.Not.Contain("GENEL"));
    }

    [Test]
    public void AChangedPhoneStillHonorsTheSameCustomersInterval()
        => Assert.That(ReminderPlanner.Plan([Customer(phone: "05339876543")], new Dictionary<string, string>(),
            [Log(SmsLogStatus.Sent, Now.AddHours(-1))], Settings, Now, "db"), Is.Empty);

    [Test]
    public void UnrelatedDatabaseHistoryDoesNotSuppressRecipients()
        => Assert.That(ReminderPlanner.Plan([Customer()], new Dictionary<string, string>(),
            [Log(SmsLogStatus.Sent, Now.AddHours(-1), "other")], Settings, Now, "db"), Has.Count.EqualTo(1));

    private static IReadOnlyList<SmsOutgoing> Scheduled(Dictionary<string, TemplateSchedule> schedules, ReminderSettings settings,
        params SmsLogEntry[] history)
        => ReminderPlanner.BuildPlan([Customer()], new Dictionary<string, string>(), history, settings, Now, "db", schedules).Messages;

    [Test]
    public void ADatedDueTemplateWaitsForItsDateThenRepeatsOnlyAfterItsOwnDayCount()
    {
        DateOnly today = DateOnly.FromDateTime(Now);
        Dictionary<string, TemplateSchedule> later = new() { ["Due5"] = new(today.AddDays(1), 80) };
        Dictionary<string, TemplateSchedule> now = new() { ["Due5"] = new(today, 80) };

        Assert.That(Scheduled(later, Settings), Is.Empty);
        Assert.That(Scheduled(now, Settings), Has.Count.EqualTo(1));
        Assert.That(Scheduled(now, Settings, Log(SmsLogStatus.Sent, Now.AddDays(-79))), Is.Empty, "80 days apart, not the general 3.");
        Assert.That(Scheduled(now, Settings, Log(SmsLogStatus.Sent, Now.AddDays(-80))), Has.Count.EqualTo(1));
    }

    [Test]
    public void TheGeneralOverdueDateAndDayCountApplyToGroupsWithoutTheirOwn()
    {
        Dictionary<string, TemplateSchedule> schedules = new() { ["Overdue"] = new(DateOnly.FromDateTime(Now), 80) };
        Assert.That(Scheduled(schedules, Settings, Log(SmsLogStatus.Sent, Now.AddDays(-10))), Is.Empty);
        Assert.That(ReminderPlanner.HistoryStart(Settings, schedules, Now), Is.EqualTo(Now.AddDays(-80)));
    }

    [Test]
    public void WithDueRemindersOffOnlyTemplatesGivenADateAreSent()
    {
        ReminderSettings off = Settings with { DueRemindersEnabled = false };
        Assert.That(Scheduled([], off), Is.Empty);
        Assert.That(Scheduled(new() { ["Due10"] = new(DateOnly.FromDateTime(Now), 80) }, off), Is.Empty, "The customer is in Due5.");
        Assert.That(Scheduled(new() { ["Due5"] = new(DateOnly.FromDateTime(Now), 80) }, off), Has.Count.EqualTo(1));
        Assert.That(ReminderPlanner.HasDatedDueTemplate(new Dictionary<string, TemplateSchedule> { ["Due5"] = new(null, 80) }), Is.False);
    }

    [Test]
    public void DeletedTemplatesAndPaidOrLegalCustomersNeverSend()
    {
        SmsRecipient customer = Customer();
        var plan = ReminderPlanner.Plan([customer, customer with { CustomerCode = "C2", Debt = 0 },
            customer with { CustomerCode = "C3", LegalFollowUp = true }, customer with { CustomerCode = "C4", DueDate = null }],
            new Dictionary<string, string> { ["Due5"] = "" }, [], Settings, Now, "db");
        Assert.That(plan, Is.Empty);
    }

    [Test]
    public void SharedPhoneAcrossBucketsIsExcludedBeforeChunking()
        => Assert.That(ReminderPlanner.Plan([Customer(), Customer("C2", days: 8)], new Dictionary<string, string>(), [], Settings, Now, "db"), Is.Empty);

    [Test]
    public void AllCustomersArePlannedBeyondInteractiveAndBatchLimits()
    {
        SmsRecipient[] customers = Enumerable.Range(0, 2501).Select(index => Customer($"C{index}", $"0532{index:0000000}")).ToArray();
        Assert.That(ReminderPlanner.Plan(customers, new Dictionary<string, string>(), [], Settings, Now, "db"), Has.Count.EqualTo(2501));
    }

    [Test]
    public void DetailedPlanAccountsForEveryExcludedCustomer()
    {
        ReminderPlan plan = ReminderPlanner.BuildPlan([Customer(), Customer("C2", "invalid"),
            Customer("C3", "05339876543") with { LegalFollowUp = true }, Customer("C4", "05341112233", 8)],
            new Dictionary<string, string> { ["Due10"] = "" }, [], Settings with { IncludeLegal=false }, Now, "db");

        Assert.That(plan.Scanned, Is.EqualTo(4));
        Assert.That(plan.Messages, Has.Count.EqualTo(1));
        Assert.That(plan.InvalidPhones, Is.EqualTo(1));
        Assert.That(plan.DeletedTemplates, Is.EqualTo(1));
        Assert.That(plan.Ineligible, Is.EqualTo(1));
    }

    [Test]
    public void GeneralOverdueEditsPreserveSpecializedAndDeletedBucketTemplates()
    {
        Dictionary<string, string> templates = new()
        {
            ["Overdue"] = "Genel {CariKodu}", ["Due5"] = MessageTemplateStore.DefaultFor(MessageCategory.Find("Due5")),
            ["Due10"] = "Özel {CariKodu}", ["Due15"] = ""
        };
        var plan = ReminderPlanner.Plan([Customer(), Customer("C2", "05339876543", 8), Customer("C3", "05341112233", 12)],
            templates, [], Settings, Now, "db");
        Assert.That(plan.Select(message => message.Text), Is.EqualTo(new[] { "Genel C1", "Özel C2" }));
        Assert.That(templates["Due10"], Is.EqualTo("Özel {CariKodu}"));
    }
}
