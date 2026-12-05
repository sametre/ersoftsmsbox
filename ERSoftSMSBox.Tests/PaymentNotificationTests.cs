using System.Net;
using System.Text.Json;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class PaymentNotificationTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 14, 0, 0);
    private static readonly Guid PlanId = Guid.NewGuid();
    private static AutomaticSmsPlan Plan => new() { Id = PlanId, Name = "Hesap bildirimi", DatabaseScope = "db", Template = "Bilgilendirme" };
    private static SmsRecipient Customer(decimal debt, DateTime? payment) => new("A", "Ali", "01", "Merkez", "05321234567", debt, null, LastPaymentDate: payment);
    private static SmsLogEntry Sent(decimal debt, DateTime? payment) => new(Guid.NewGuid(), Now.AddHours(-1), "b", "test", "A", "Ali", "01", "Merkez", "905321234567", "Bilgilendirme",
        SmsLogStatus.Sent, "", Source: "AutomaticBulk", Scope: "db", PlanId: PlanId, BalanceAtSend: debt, PaymentDateAtSend: payment);

    [Test]
    public void NewDefaultIncludesZeroPositiveAndCreditBalances()
    {
        Assert.That(new AutomaticSmsPlan().Balance, Is.EqualTo(SmsBalanceFilter.Any));
        SmsRecipient[] customers = [Customer(0, null), Customer(10, null) with { CustomerCode = "B", Phone = "05339876543" },
            Customer(-10, null) with { CustomerCode = "C", Phone = "05341112233" }];
        Assert.That(AutomaticSmsPlanner.BuildPlan(customers, Plan, [], Now, "db").Messages, Has.Count.EqualTo(3));
    }

    [Test]
    public void FullPaymentToZeroDoesNotWaitForPreviousRemindersRepeatInterval()
    {
        var result = AutomaticSmsPlanner.BuildPlan([Customer(0, Now.Date)], Plan, [Sent(500, Now.Date.AddDays(-1))], Now, "db");
        SmsOutgoing message = result.Messages.Single();
        Assert.That(message.Source, Is.EqualTo("AutomaticPayment"));
        Assert.That(message.BalanceAtSend, Is.Zero);
        Assert.That(message.PaymentDateAtSend, Is.EqualTo(Now.Date));
    }

    [Test]
    public void SecondPaymentOnTheSameDayCanNotifyButUnchangedStateDoesNotRepeat()
    {
        SmsLogEntry first = Sent(500, Now.Date);
        SmsOutgoing next = AutomaticSmsPlanner.BuildPlan([Customer(300, Now.Date)], Plan, [first], Now, "db").Messages.Single();
        Assert.That(next.Source, Is.EqualTo("AutomaticPayment"));
        SmsLogEntry second = first with { Id = Guid.NewGuid(), BalanceAtSend = 300, Time = Now };
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer(300, Now.Date)], Plan, [first, second], Now.AddMinutes(1), "db").Messages, Is.Empty);
    }

    [Test]
    public void BalanceIncreaseOrUnconfirmedPaymentDateDoesNotBypassRepeatProtection()
    {
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer(700, Now.Date)], Plan, [Sent(500, Now.Date)], Now, "db").Messages, Is.Empty);
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer(0, null)], Plan, [Sent(500, null)], Now, "db").Messages, Is.Empty);
    }

    [Test]
    public void UnknownOutcomeOfCurrentPaymentNeverSendsTheSameUpdateAgain()
    {
        SmsLogEntry pending = Sent(0, Now.Date) with { Status = SmsLogStatus.Unknown, Source = "AutomaticPayment" };
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer(0, Now.Date)], Plan, [pending], Now, "db").Messages, Is.Empty);
    }

    [Test]
    public void OnlyLatestNotifiedBalanceDeterminesWhetherPaymentChanged()
    {
        SmsLogEntry older = Sent(500, Now.Date) with { Time = Now.AddHours(-2) };
        SmsLogEntry latest = Sent(700, Now.Date);
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer(500, Now.Date)], Plan, [older, latest], Now, "db").Messages.Single().Source,
            Is.EqualTo("AutomaticPayment"));
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer(0, Now.AddDays(1))], Plan, [latest], Now, "db").Messages, Is.Empty);
    }

    [Test]
    public async Task LegacyZeroBalancePlansMigrateToAllBalancesButNewExplicitFiltersArePreserved()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftPaymentTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, "plans.json");
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new[] { Plan with { Balance = SmsBalanceFilter.Zero } }));
        AutomaticSmsPlanStore store = new(file);
        Assert.That((await store.LoadAsync()).Single().Balance, Is.EqualTo(SmsBalanceFilter.Any));
        await store.SaveAsync([Plan with { Balance = SmsBalanceFilter.Positive }]);
        Assert.That((await store.LoadAsync()).Single().Balance, Is.EqualTo(SmsBalanceFilter.Positive));
    }

    [Test]
    public async Task NewPaymentCanSendIdenticalTextOnceAndItsStateSurvivesLogReload()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftPaymentTests", Guid.NewGuid().ToString("N"));
        SmsLogStore log = new(Path.Combine(directory, "log"));
        await log.AppendAsync([Sent(500, Now.Date)]);
        var handler = new SmsSendServiceTests.ScriptedHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent("Mesaj basari ile iletildi.") });
        SmsSendService service = new(new EyfelSoftProvider(directory), new HttpClient(handler), log) { Clock = () => Now };
        SmsOutgoing message = AutomaticSmsPlanner.BuildPlan([Customer(0, Now.Date)], Plan,
            (await log.ReadAsync(null, null)).Entries, Now, "db").Messages.Single();
        SmsSendPlan sending = await service.PlanAsync([message]);
        Assert.That(sending.ToSend, Has.Count.EqualTo(1));
        await service.SendAsync(sending.ToSend, [], null, CancellationToken.None);
        var history = await new SmsLogStore(Path.Combine(directory, "log")).ReadAsync(null, null);
        Assert.That(history.Entries.Single(entry => entry.Source == "AutomaticPayment").BalanceAtSend, Is.Zero);
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer(0, Now.Date)], Plan, history.Entries, Now.AddMinutes(1), "db").Messages, Is.Empty);
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }
}
