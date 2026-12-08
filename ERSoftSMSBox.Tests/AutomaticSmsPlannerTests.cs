using System.Net;
using System.Text;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class AutomaticSmsPlannerTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0);
    private static AutomaticSmsPlan Plan() => new() { Name = "Sıfır bakiye", DatabaseScope = "db", Balance = SmsBalanceFilter.Zero, Template = "Sayın {AdSoyad}: {Borc} TL" };
    private static SmsRecipient Customer(string code, decimal debt = 0, string office = "01", string phone = "05321234567")
        => new(code, "Ali", office, "Mağaza " + office, phone, debt, Now.AddDays(-5), 5, DueDate: Now.AddDays(-5),OverdueAmount:debt>0 ? debt : 0,OverdueCurrency:"TL",OverdueInstallmentCount:1);

    [Test]
    public void ExplicitZeroBalanceFilterSendsOnlyToZeroBalancesIncludingPersonalizedOfficeAndBalance()
    {
        var plan = AutomaticSmsPlanner.BuildPlan([Customer("zero"), Customer("debt", 100, phone: "05339876543"),
            Customer("credit", -100, phone: "05341112233")], Plan(), [], Now, "db");
        Assert.That(plan.Messages.Select(message => message.CustomerCode), Is.EqualTo(new[] { "zero" }));
        Assert.That(plan.Messages[0].Text, Does.Contain("0,00 TL"));
        Assert.That(plan.Ineligible, Is.EqualTo(2));
    }

    [TestCase(SmsBalanceFilter.Positive, "debt")]
    [TestCase(SmsBalanceFilter.Any, "zero,debt,credit")]
    public void BalanceConditionCanBeCustomized(SmsBalanceFilter balance, string expected)
    {
        var result = AutomaticSmsPlanner.BuildPlan([Customer("zero"), Customer("debt", 100, phone: "05339876543"),
            Customer("credit", -100, phone: "05341112233")], Plan() with { Balance = balance }, [], Now, "db");
        Assert.That(string.Join(',', result.Messages.Select(message => message.CustomerCode)), Is.EqualTo(expected));
    }

    [Test]
    public void MultipleChosenOfficesDoNotIncludeOtherOffices()
    {
        var result = AutomaticSmsPlanner.BuildPlan([Customer("A"), Customer("B", office: "02", phone: "05339876543"),
            Customer("C", office: "03", phone: "05341112233")], Plan() with { AllOffices = false, OfficeCodes = ["01", "02"] }, [], Now, "db");
        Assert.That(result.Messages.Select(message => message.CustomerCode), Is.EqualTo(new[] { "A", "B" }));
    }

    [TestCase(9, 59, 0)]
    [TestCase(10, 0, 1)]
    [TestCase(17, 59, 1)]
    [TestCase(18, 0, 0)]
    public void PlanHonorsItsOwnWindow(int hour, int minute, int count)
        => Assert.That(AutomaticSmsPlanner.BuildPlan([Customer("A")], Plan(), [], Now.Date.AddHours(hour).AddMinutes(minute), "db").Messages, Has.Count.EqualTo(count));

    [Test]
    public void DisabledPlanAndDifferentDatabaseNeverSend()
    {
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer("A")], Plan() with { Enabled = false }, [], Now, "db").Messages, Is.Empty);
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer("A")], Plan(), [], Now, "other").Messages, Is.Empty);
    }

    [TestCase(SmsLogStatus.Sent)]
    [TestCase(SmsLogStatus.Unknown)]
    [TestCase(SmsLogStatus.Failed)]
    public void RestartAndTextEditsDoNotRepeatTheSamePlanBeforeItsInterval(SmsLogStatus status)
    {
        AutomaticSmsPlan plan = Plan();
        SmsLogEntry entry = new(Guid.NewGuid(), Now.AddDays(-1), "b", "test", "A", "Ali", "01", "Mağaza", "905321234567", "old",
            status, "", Source: "AutomaticBulk", Scope: "db", PlanId: plan.Id, PlanName: plan.Name);
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer("A")], plan, [entry], Now, "db").Messages, Is.Empty);
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer("A")], plan, [entry with { Time = Now.AddDays(-3) }], Now, "db").Messages, Has.Count.EqualTo(1));
        Assert.That(AutomaticSmsPlanner.BuildPlan([Customer("A")], plan with { Id = Guid.NewGuid() }, [entry], Now, "db").Messages, Has.Count.EqualTo(1));
    }

    [Test]
    public void SharedPhonesAndInvalidNumbersAreExcludedBeforeChunking()
    {
        ReminderPlan result = AutomaticSmsPlanner.BuildPlan([Customer("A"), Customer("B"), Customer("C", phone: "bad")], Plan(), [], Now, "db");
        Assert.That(result.Messages, Is.Empty);
        Assert.That(result.SharedPhones, Is.EqualTo(2));
        Assert.That(result.InvalidPhones, Is.EqualTo(1));
    }

    [Test]
    public void AllRecipientsBeyondDisplayAndBatchLimitsArePlanned()
    {
        SmsRecipient[] customers = Enumerable.Range(0, 2501).Select(index => Customer("C" + index, phone: $"0532{index:0000000}")).ToArray();
        Assert.That(AutomaticSmsPlanner.BuildPlan(customers, Plan(), [], Now, "db").Messages, Has.Count.EqualTo(2501));
    }

    [Test]
    public async Task PlansCanBeCreatedEditedDisabledAndDeletedPersistently()
    {
        string file = Path.Combine(Path.GetTempPath(), "ERSoftPlanTests", Guid.NewGuid().ToString("N"), "plans.json");
        AutomaticSmsPlan original = Plan();
        AutomaticSmsPlanStore store = new(file);
        await store.SaveAsync([original]);
        AutomaticSmsPlan edited = (await new AutomaticSmsPlanStore(file).LoadAsync()).Single() with { Name = "İzmir", Enabled = false,
            AllOffices = false, OfficeCodes = ["01", "02"], StartTime = new(11, 30), EndTime = new(17, 45) };
        await store.SaveAsync([edited]);
        var loaded = (await store.LoadAsync()).Single();
        Assert.That(loaded.Name, Is.EqualTo("İzmir"));
        Assert.That(loaded.OfficeCodes, Is.EqualTo(new[] { "01", "02" }));
        Assert.That(loaded.Enabled, Is.False);
        await store.SaveAsync([]);
        Assert.That(await store.LoadAsync(), Is.Empty);
    }

    [Test]
    public async Task InvalidOfficeSelectionCannotExpandToAllOfficesOrOverwriteSavedPlan()
    {
        string file = Path.Combine(Path.GetTempPath(), "ERSoftPlanTests", Guid.NewGuid().ToString("N"), "plans.json");
        AutomaticSmsPlanStore store = new(file);
        AutomaticSmsPlan original = Plan();
        await store.SaveAsync([original]);
        Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync([original with { AllOffices = false, OfficeCodes = [] }]));
        Assert.That((await store.LoadAsync()).Single().Id, Is.EqualTo(original.Id));
        Assert.Throws<ArgumentException>(() => (original with { CategoryKey = "Due5" }).Validate());
    }

    [Test]
    public async Task BulkAutomaticSendPersistsItsClaimAndPlanMetadataAndReportsActualAcceptance()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftPlanTests", Guid.NewGuid().ToString("N"));
        SmsLogStore log = new(Path.Combine(directory, "log"));
        Guid planId = Guid.NewGuid();
        var handler = new SmsSendServiceTests.ScriptedHandler(_ =>
        {
            SmsLogEntry pending = log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single();
            Assert.That(pending.Status, Is.EqualTo(SmsLogStatus.Unknown));
            Assert.That(pending.PlanId, Is.EqualTo(planId));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("905321234567\"Mesaj basari ile iletildi pencereyi kapatabilirsiniz.\"", Encoding.UTF8) };
        });
        SmsSendService sender = new(new EyfelSoftProvider(directory), new HttpClient(handler), log);
        await sender.SendAsync([new SmsOutgoing("A", "Ali", "01", "Merkez", "905321234567", "Merhaba", Source: "AutomaticBulk",
            Scope: "db", PlanId: planId, PlanName: "Sıfır bakiye")], [], null, CancellationToken.None);
        DeliveryReportRow row = new((await log.ReadAsync(null, null)).Entries.Single(), null);
        Assert.That(row.StatusText, Is.EqualTo("Otomatik olarak gönderildi"));
        Assert.That(row.PlanName, Is.EqualTo("Sıfır bakiye"));
        Assert.That(row.SourceText, Is.EqualTo("Otomatik toplu SMS"));
        Assert.That(row.DeliveryText, Does.Not.Contain("Teslim edildi"));
    }
}
