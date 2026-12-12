using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class CampaignTests
{
    internal static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0);
    internal static SmsRecipient Eligible(string code = "C1", string phone = "05321234567")
        => new(code, "Ayşe Yılmaz", "01", "Mağaza", phone, 0, null,
            OverdueAmount: 0, OverdueInstallmentCount: 0, LastPaymentDate: Now.AddDays(-5),
            BalanceVerified: true, CaseInfoVerified: true);
    private static AutomaticSmsPlan Plan => new() { Name = "Kampanya", DatabaseScope = "db", CategoryKey = "Campaign",
        Balance = SmsBalanceFilter.Zero, Template = "Sayın {AdSoyad}, kampanyamız için {Ofis} mağazamıza bekleriz." };

    [Test]
    public void PaidCustomersWithVerifiedZeroBalanceAndNoOverdueAreEligible()
        => Assert.That(CampaignEligibility.Allows(Eligible()), Is.True);

    private static IEnumerable<TestCaseData> Exclusions()
    {
        yield return new(Eligible() with { Debt = 100 });
        yield return new(Eligible() with { Debt = -1 });
        yield return new(Eligible() with { OverdueAmount = 5 });
        yield return new(Eligible() with { OverdueAmount = null });
        yield return new(Eligible() with { OverdueInstallmentCount = 1 });
        yield return new(Eligible() with { BalanceVerified = false });
        yield return new(Eligible() with { CaseInfoVerified = false });
        yield return new(Eligible() with { LegalFollowUp = true });
        yield return new(Eligible() with { ExecutionFollowUp = true });
        yield return new(Eligible() with { CollectionStatusCode = 1 });
        yield return new(Eligible() with { LastPaymentDate = null });
    }
    [TestCaseSource(nameof(Exclusions))]
    public void UnverifiedIndebtedOverdueAndLegalCustomersAreExcluded(SmsRecipient customer)
    {
        Assert.That(CampaignEligibility.Allows(customer), Is.False);
        Assert.That(AutomaticSmsPlanner.BuildPlan([customer], Plan, [], Now, "db").Messages, Is.Empty);
    }

    [Test]
    public void ScheduledSelectionCannotExpandToOtherCustomersOrOtherDates()
    {
        AutomaticSmsPlan plan = Plan with { ScheduledAt = Now.AddHours(1), SendOnce = true,
            Recipients = [new("01", "C1")] };
        SmsRecipient[] customers = [Eligible(), Eligible("C2", "05329876543")];
        Assert.That(AutomaticSmsPlanner.BuildPlan(customers, plan, [], Now, "db").Messages, Is.Empty);
        var messages = AutomaticSmsPlanner.BuildPlan(customers, plan, [], Now.AddHours(1), "db").Messages;
        Assert.That(messages.Select(message => message.CustomerCode), Is.EqualTo(new[] { "C1" }));
        Assert.That(AutomaticSmsPlanner.BuildPlan(customers, plan, [], Now.AddDays(1), "db").Messages, Is.Empty);
    }

    [TestCase(SmsLogStatus.Sent)]
    [TestCase(SmsLogStatus.Unknown)]
    public void OneTimeCampaignDoesNotRepeatAfterRestartOrAnAdditionalPayment(SmsLogStatus status)
    {
        AutomaticSmsPlan plan = Plan with { ScheduledAt = Now.AddMinutes(-5), SendOnce = true, RepeatDays = 1 };
        SmsLogEntry previous = new(Guid.NewGuid(), Now.AddMinutes(-1), "batch", "Netgsm", "C1", "Ayşe", "01", "Mağaza",
            "905321234567", "Kampanya", status, "", Source: "AutomaticBulk", Scope: "db", PlanId: plan.Id,
            BalanceAtSend: 0, PaymentDateAtSend: Now.AddDays(-10));
        Assert.That(AutomaticSmsPlanner.BuildPlan([Eligible()], plan, [previous], Now, "db").Messages, Is.Empty);
    }

    [Test]
    public void CampaignIsExemptFromOverdueOnlyPolicyAndRetainsCentralOfficeExclusion()
    {
        AutomaticSmsPlan plan = OfficeAutomationPolicy.Apply(Plan, ["HQ"], true);
        Assert.That(AutomaticSmsPlanner.BuildPlan([Eligible()], plan, [], Now, "db").Messages, Has.Count.EqualTo(1));
        Assert.That(AutomaticSmsPlanner.BuildPlan([Eligible() with { OfficeCode = "HQ" }], plan, [], Now, "db").Messages, Is.Empty);
    }

    [Test]
    public void ExecutionActionRequiresVerifiedExecutionAndAnActualOverdueInstallment()
    {
        SmsRecipient execution = Eligible() with { Debt = 100, OverdueAmount = 25, DueDate = Now.AddDays(-5), ExecutionFollowUp = true };
        Assert.That(Form1.MatchesCustomerAction(execution, "ExecutionOverdue"), Is.True);
        Assert.That(Form1.MatchesCustomerAction(execution with { ExecutionFollowUp = false }, "ExecutionOverdue"), Is.False);
        Assert.That(Form1.MatchesCustomerAction(execution with { OverdueAmount = 0 }, "ExecutionOverdue"), Is.False);
        Assert.That(Form1.MatchesCustomerAction(execution, "Campaign"), Is.False);
    }
}
