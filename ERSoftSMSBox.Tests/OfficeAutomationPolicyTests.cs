using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class OfficeAutomationPolicyTests
{
    [Test]
    public void SavedWindowIsHonoredEvenWhenAnOlderVersionDidNotStoreACustomWindowFlag()
    {
        ReminderSettings settings=new(){OfficeAutomationPolicy=true,StartTime=new(11,15),EndTime=new(16,45)};
        Assert.That(OfficeAutomationPolicy.Window(settings),Is.EqualTo((new TimeOnly(11,15),new TimeOnly(16,45))));
        Assert.That(OfficeAutomationPolicy.InWindow(settings,new DateTime(2026,12,12,10,0,0)),Is.False);
        Assert.That(OfficeAutomationPolicy.InWindow(settings,new DateTime(2026,12,12,11,15,0)),Is.True);
        Assert.That(OfficeAutomationPolicy.InWindow(settings,new DateTime(2026,12,12,16,45,0)),Is.False);
    }

    private static readonly DateTime Tuesday = new(2026, 12, 8, 9, 0, 0);
    private static SmsRecipient Customer(string office = "01", string description = "Mağaza")
        => new("A", "Ali", office, description, "05321234567", 500, Tuesday.AddDays(-5), 5,
            DueDate: Tuesday.AddDays(-5), OverdueAmount: 150, OverdueCurrency: "TL", DaysToBirthday: 0);
    private static readonly ReminderSettings Settings = new() { Enabled = true, OfficeAutomationPolicy = true,
        CentralOfficeCodes = ["HQ"], StartTime = new(9, 0), EndTime = new(21, 0) };

    [TestCase("M", "Genel Merkez", false)]
    [TestCase("M", "MERKEZ OFİS", false)]
    [TestCase("HQ", "Yönetim", false)]
    [TestCase("01", "İzmir", true)]
    [TestCase("NEW", "Yeni ofis", true)]
    [TestCase("", "Bilinmiyor", false)]
    public void CentralOfficeIsExcludedByNameOrCodeWhileNewBranchesAreIncluded(string code, string name, bool allowed)
        => Assert.That(OfficeAutomationPolicy.Allows(code, name, ["HQ"]), Is.EqualTo(allowed));

    [TestCase(8, 59, false)]
    [TestCase(9, 0, true)]
    [TestCase(20, 59, true)]
    [TestCase(21, 0, false)]
    [TestCase(23, 0, false)]
    public void PolicyBoundsAnOldAllDayPlan(int hour, int minute, bool allowed)
    {
        AutomaticSmsPlan plan = OfficeAutomationPolicy.Apply(new() { Name = "Eski plan", DatabaseScope = "db", AllDay = true, Template = "Merhaba" }, ["HQ"]);
        Assert.That(AutomaticSmsPlanner.InWindow(plan, Tuesday.Date.AddHours(hour).AddMinutes(minute)), Is.EqualTo(allowed));
    }

    [Test]
    public void CampaignRunsOnlyOnTuesdayAndPaymentChangesDoNotRepeatIt()
    {
        AutomaticSmsPlan plan = OfficeAutomationPolicy.Apply(OfficeAutomationPolicy.BuiltInPlans(Settings, "db").Single(p => p.Id == OfficeAutomationPolicy.CampaignId), ["HQ"]);
        SmsRecipient customer = Customer() with { LastPaymentDate = Tuesday, Debt = 0, OverdueAmount = 0, OverdueInstallmentCount = 0, CaseInfoVerified = true };
        var first = AutomaticSmsPlanner.BuildPlan([customer], plan, [], Tuesday, "db");
        Assert.That(first.Messages, Has.Count.EqualTo(1));
        SmsLogEntry previous = new(Guid.NewGuid(), Tuesday.AddMinutes(-1), "b", "test", "A", "Ali", "01", "Mağaza", "905321234567", "Eski kampanya",
            SmsLogStatus.Sent, "", Source: "AutomaticBulk", Scope: "db", PlanId: plan.Id, BalanceAtSend: 1000, PaymentDateAtSend: Tuesday.AddDays(-1));
        Assert.That(AutomaticSmsPlanner.BuildPlan([customer], plan, [previous], Tuesday, "db").Messages, Is.Empty);
        Assert.That(AutomaticSmsPlanner.BuildPlan([customer], plan, [], Tuesday.AddDays(1), "db").Messages, Is.Empty);
        Assert.That(AutomaticSmsPlanner.BuildPlan([customer], plan, [previous], Tuesday.AddDays(7), "db").Messages, Has.Count.EqualTo(1));
    }

    [Test]
    public void BirthdayAndCampaignDoNotSuppressTheDaysOverdueReminder()
    {
        SmsLogEntry birthday = new(Guid.NewGuid(), Tuesday, "b", "test", "A", "Ali", "01", "Mağaza", "905321234567", "İyi ki doğdunuz",
            SmsLogStatus.Sent, "", Source: "AutomaticBulk", Scope: "db", PlanId: OfficeAutomationPolicy.BirthdayId, CategoryKey: "BirthdayToday");
        var plan = ReminderPlanner.BuildPlan([Customer()], new Dictionary<string, string>(), [birthday], Settings, Tuesday, "db");
        Assert.That(plan.Messages, Has.Count.EqualTo(1));
        Assert.That(ReminderPlanner.BuildPlan([Customer("HQ"), Customer("M", "Merkez")], new Dictionary<string, string>(), [], Settings, Tuesday, "db").Messages, Is.Empty);
    }

    [Test]
    public void ReceiptUsesPaymentOfficeForCentralExclusionAndWaitsOutsideWindow()
    {
        AutomaticSmsPlan plan = OfficeAutomationPolicy.Apply(ReceiptThanksTests.Plan, ["HQ"]);
        var receipt = ReceiptThanksTests.Receipt;
        var central = PaymentThanksPlanner.Prepare(plan, [receipt with { OfficeCode = "HQ" }], [ReceiptThanksTests.Customer()], [], ReceiptThanksTests.Now, "db");
        Assert.That(central.Summary.Messages, Is.Empty);
        var outside = PaymentThanksPlanner.Prepare(plan, [receipt], [ReceiptThanksTests.Customer()], [], ReceiptThanksTests.Now.Date.AddHours(21), "db");
        Assert.That(outside.Summary.Messages, Is.Empty);
        var branch = PaymentThanksPlanner.Prepare(plan, [receipt], [ReceiptThanksTests.Customer() with { OfficeDescription = "Merkez" }], [], ReceiptThanksTests.Now, "db");
        Assert.That(branch.Summary.Messages, Has.Count.EqualTo(1));
    }
}
