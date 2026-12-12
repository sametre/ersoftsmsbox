using System.Diagnostics;
using System.Net;
using System.Threading;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture, Apartment(ApartmentState.STA), NonParallelizable]
public class AutomaticSchedulerTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void RejectedAutomaticDueAndCustomPlansPersistTheNetgsmError(bool customPlan)
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, PaymentThanksEnabled = false,
            DueRemindersEnabled = !customPlan, StartTime = new(9,0), EndTime = new(21,0) }));
        if (customPlan) Complete(Plans.SaveAsync([Plan() with { Balance = SmsBalanceFilter.Positive,
            CategoryKey = "Overdue" }]));
        NetGsmProvider provider = new(directory);
        Complete(provider.SaveAsync(new(true, NetGsmSettings.ApiUrl, "test-key", "EvDunyasi"), default));
        using CampaignToolsTests.Handler netgsmHandler = new() { RejectCampaign = true };
        using Form1 form = new(provider, new HttpClient(netgsmHandler), Log);
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")), new CustomTemplateStore(Path.Combine(directory, "custom.json")));
        form.UseAutomaticDatabase(Database);
        form.AutomaticClock = () => Now;
        SmsRecipient due = Customer("A",500,"01","05321234567") with { DueDate = Now.AddDays(-3), DaysOverdue = 3 };
        form.AutomaticCustomerReader = (_, _, _) => Task.FromResult(new Page<SmsRecipient>([due],false));
        form.Show(); Check(form);
        var runs = new ReminderRunStore(directory).ReadAsync(null,null,default);
        Complete(runs);
        Assert.That(runs.Result.Single().Failed, Is.EqualTo(1));
        Assert.That(runs.Result.Single().Detail, Does.Contain("Netgsm").And.Contain("İYS marka"));
    }

    [Test]
    public void LegacySavedHoursRunAutomaticDueThroughNetgsmAndDoNotRepeat()
    {
        Directory.CreateDirectory(directory);
        string original = """{"RepeatDays":3,"StartTime":"09:00:00","EndTime":"21:00:00","PaymentThanksEnabled":false}""";
        File.WriteAllText(Path.Combine(directory, "reminder-settings.json"), original);
        NetGsmProvider provider = new(directory);
        Complete(provider.SaveAsync(new(true, NetGsmSettings.ApiUrl, "test-key", "EvDunyasi"), default));
        using CampaignToolsTests.Handler netgsmHandler = new();
        using Form1 form = new(provider, new HttpClient(netgsmHandler), Log);
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")), new CustomTemplateStore(Path.Combine(directory, "custom.json")));
        form.UseAutomaticDatabase(Database);
        form.AutomaticClock = () => Now;
        SmsRecipient due = Customer("A",500,"01","05321234567") with { DueDate = Now.AddDays(-3), DaysOverdue = 3 };
        form.AutomaticCustomerReader = (_, _, _) => Task.FromResult(new Page<SmsRecipient>([due],false));
        form.Show();
        Check(form); Check(form);
        Assert.That(netgsmHandler.Messages, Has.Count.EqualTo(1));
        SmsLogEntry entry = Log.ReadAsync(null,null).GetAwaiter().GetResult().Entries.Single();
        Assert.That(entry.Status, Is.EqualTo(SmsLogStatus.Sent));
        Assert.That(entry.Source, Is.EqualTo("AutomaticDue"));
        Assert.That(entry.Provider, Is.EqualTo("Netgsm — Ev Dünyası"));
        Assert.That(File.ReadAllText(Path.Combine(directory,"reminder-settings.json")), Is.EqualTo(original));
    }

    private static readonly DateTime Now = new(2026, 12, 5, 19, 0, 0);
    private static readonly DatabaseSettings Database = new("test-server", "test-db");
    private string directory = "";
    private SmsSendServiceTests.ScriptedHandler handler = null!;
    private ReminderSettingsStore Settings => new(Path.Combine(directory, "reminder-settings.json"));
    private AutomaticSmsPlanStore Plans => new(Path.Combine(directory, "automatic-sms-plans.json"));
    private SmsLogStore Log => new(Path.Combine(directory, "log"));

    [SetUp]
    public void Setup()
    {
        directory = Path.Combine(Path.GetTempPath(), "ERSoftSchedulerTests", Guid.NewGuid().ToString("N"));
        handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent("905321234567\"Mesaj basari ile iletildi pencereyi kapatabilirsiniz.\"") });
    }

    private static SmsRecipient Customer(string id, decimal balance, string office, string phone)
        => new(id, "Ali", office, office, phone, balance, null,OverdueAmount:balance>0 ? balance : 0,OverdueCurrency:"TL",OverdueInstallmentCount:1);

    private AutomaticSmsPlan Plan() => new() { Name = "Akşam / sıfır bakiye", DatabaseScope = Form1.AutomationDatabaseScope(Database),
        Balance = SmsBalanceFilter.Zero,
        AllOffices = false, OfficeCodes = ["01", "02"], StartTime = new(19, 0), EndTime = new(21, 0), Template = "Sayın {AdSoyad}, bakiye {Borc} TL." };

    private Form1 Form(Func<IReadOnlyList<SmsRecipient>> read)
    {
        Form1 form = new(new EyfelSoftProvider(directory), new HttpClient(handler), Log);
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")), new CustomTemplateStore(Path.Combine(directory, "custom.json")));
        form.UseAutomaticDatabase(Database);
        form.AutomaticClock = () => Now;
        form.AutomaticCustomerReader = (_, _, _) => Task.FromResult(new Page<SmsRecipient>(read(), false));
        form.Show();
        return form;
    }

    private static void Check(Form1 form)
        => Complete(form.CheckAutomaticRemindersAsync());

    private static void Complete(Task run)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (!run.IsCompleted)
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(10)) Assert.Fail("Scheduler timed out.");
            UiTestPump.DoEvents();
            Thread.Sleep(10);
        }
        run.GetAwaiter().GetResult();
    }

    [Test]
    public void MasterOffPreventsEvenReadingRecipientsOrSendingEnabledPlans()
    {
        Complete(Settings.SaveAsync(new() { Enabled = false }));
        Complete(Plans.SaveAsync([Plan()]));
        int reads = 0;
        using Form1 form = Form(() => { reads++; return [Customer("A", 0, "01", "05321234567")]; });
        Check(form);
        Assert.That(reads, Is.Zero);
        Assert.That(handler.Requests, Is.Empty);
    }

    [Test]
    public void BulkPlanSendsOnlyZeroBalancesInChosenOfficesOutsideGlobalDueHoursAndSurvivesRestart()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, DueRemindersEnabled = false, StartTime = new(10, 0), EndTime = new(18, 0) }));
        AutomaticSmsPlan plan = Plan();
        Complete(Plans.SaveAsync([plan]));
        SmsRecipient[] rows = [Customer("A", 0, "01", "05321234567"), Customer("B", 100, "02", "05339876543"), Customer("C", 0, "03", "05341112233")];
        using (Form1 form = Form(() => rows)) Check(form);
        SmsLogEntry sent = Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single();
        Assert.That(sent.CustomerCode, Is.EqualTo("A"));
        Assert.That(sent.PlanId, Is.EqualTo(plan.Id));
        Assert.That(sent.Status, Is.EqualTo(SmsLogStatus.Sent));
        using (Form1 restarted = Form(() => rows)) Check(restarted);
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        var runs = new ReminderRunStore(directory).ReadAsync(null, null, CancellationToken.None).GetAwaiter().GetResult();
        Assert.That(runs.Any(run => run.PlanId == plan.Id && run.Sent == 1), Is.True);
    }

    [Test]
    public void EveryCheckReadsFreshBalancesAndDisabledPlanStops()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, DueRemindersEnabled = false }));
        AutomaticSmsPlan plan = Plan();
        Complete(Plans.SaveAsync([plan]));
        decimal balance = 50;
        using Form1 form = Form(() => [Customer("A", balance, "01", "05321234567")]);
        Check(form);
        Assert.That(handler.Requests, Is.Empty);
        balance = 0;
        Check(form);
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        Complete(Plans.SaveAsync([plan with { Enabled = false }]));
        Check(form);
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public void PlanTiedToATemplateSendsItsCurrentTextOnlyFromItsDate()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, DueRemindersEnabled = false }));
        CustomTemplateStore own = new(Path.Combine(directory, "custom.json"));
        DateOnly today = DateOnly.FromDateTime(Now);
        Complete(own.SaveAsync([new CustomTemplate("Vade", "Eski metin {AdSoyad}") { SendDate = today.AddDays(1), RepeatDays = 80 }]));
        Complete(Plans.SaveAsync([Plan() with { TemplateKey = PlanTemplates.CustomKey("Vade"), Template = "Eski metin {AdSoyad}" }]));
        using Form1 form = Form(() => [Customer("A", 0, "01", "05321234567")]);

        Check(form);
        Assert.That(handler.Requests, Is.Empty);

        Complete(own.SaveAsync([new CustomTemplate("Vade", "Güncel metin {AdSoyad}") { SendDate = today, RepeatDays = 80 }]));
        Check(form);
        Check(form);

        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        Assert.That(Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single().Message, Is.EqualTo("Güncel metin Ali"));
    }

    [Test]
    public void ADatedDueTemplateSendsFromItsDateEvenWhenDueRemindersAreOff()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, DueRemindersEnabled = false, StartTime = new(18, 0), EndTime = new(21, 0) }));
        TemplateScheduleStore schedules = new(Path.Combine(directory, "template-schedules.json"));
        DateOnly today = DateOnly.FromDateTime(Now);
        Complete(schedules.SaveAsync(new Dictionary<string, TemplateSchedule> { ["Due5"] = new(today.AddDays(1), 80) }));
        SmsRecipient due = new("A", "Ali", "01", "Merkez", "05321234567", 500, Now.AddDays(-3), 3, DueDate: Now.AddDays(-3),
            OverdueAmount:500,OverdueCurrency:"TL",OverdueInstallmentCount:1);
        using Form1 form = Form(() => [due]);

        Check(form);
        Assert.That(handler.Requests, Is.Empty);

        Complete(schedules.SaveAsync(new Dictionary<string, TemplateSchedule> { ["Due5"] = new(today, 80) }));
        Check(form);
        Check(form);

        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        Assert.That(Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single().Source, Is.EqualTo("AutomaticDue"));
    }

    [Test]
    public void PersistedMasterDisableStopsSubsequentChecks()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, DueRemindersEnabled = false }));
        Complete(Plans.SaveAsync([Plan()]));
        using Form1 form = Form(() => [Customer("A", 0, "01", "05321234567")]);
        Complete(Settings.SaveAsync(new() { Enabled = false }));
        Check(form);
        Assert.That(handler.Requests, Is.Empty);
    }

    [Test]
    public void DatabasePaymentToZeroSendsASecondNotificationWithoutWaitingThreeDaysAndDoesNotRepeat()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, DueRemindersEnabled = false }));
        Complete(Plans.SaveAsync([Plan() with { Balance = SmsBalanceFilter.Any, Template = "Hesap bilgilendirmesi" }]));
        decimal balance = 500;
        DateTime lastPayment = Now.Date.AddDays(-1);
        using Form1 form = Form(() => [Customer("A", balance, "01", "05321234567") with { LastPaymentDate = lastPayment }]);
        Check(form);
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        balance = 0;
        lastPayment = Now.Date;
        Check(form);
        Assert.That(handler.Requests, Has.Count.EqualTo(2));
        Check(form);
        Assert.That(handler.Requests, Has.Count.EqualTo(2));
        SmsLogEntry payment = Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single(entry => entry.Source == "AutomaticPayment");
        Assert.That(payment.Status, Is.EqualTo(SmsLogStatus.Sent));
        Assert.That(payment.BalanceAtSend, Is.Zero);
        Assert.That(payment.PaymentDateAtSend, Is.EqualTo(Now.Date));
    }

    private AutomaticSmsPlan ReceiptPlan => ReceiptThanksTests.Plan with { DatabaseScope = Form1.AutomationDatabaseScope(Database),
        ReceiptSince = Now.AddHours(-1), StartTime = new(19, 0), EndTime = new(21, 0) };

    [Test]
    public void RealPaymentReceiptSendsOnceAcrossPlansAndRestartAndSecondEqualPaymentStillSends()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, DueRemindersEnabled = false }));
        AutomaticSmsPlan plan = ReceiptPlan;
        Complete(Plans.SaveAsync([plan, plan with { Id = Guid.NewGuid(), Name = "Aynı fiş başka plan" }]));
        PaymentReceipt first = ReceiptThanksTests.Receipt with { Created = Now, Time = Now };
        List<PaymentReceipt> receipts = [first, first with { Id = Guid.NewGuid(), Created = Now.AddDays(-1) }];
        Func<DatabaseSettings, string, FinanceFilter, CancellationToken, Task<IReadOnlyList<PaymentReceipt>>> reader = (_, source, filter, _) =>
        {
            Assert.That(source, Is.EqualTo("NebimV3"));
            Assert.That(filter.ReadAll, Is.True);
            if (filter.PaymentId is null) Assert.That(filter.CreatedFrom, Is.EqualTo(plan.ReceiptSince));
            return Task.FromResult<IReadOnlyList<PaymentReceipt>>(receipts.Where(row => filter.PaymentId is null || row.Id == filter.PaymentId).ToArray());
        };
        using (Form1 form = Form(() => [ReceiptThanksTests.Customer()]))
        {
            form.AutomaticPaymentReader = reader;
            Check(form);
            Check(form);
        }
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        using (Form1 restarted = Form(() => [ReceiptThanksTests.Customer(-10)]))
        {
            restarted.AutomaticPaymentReader = reader;
            Check(restarted);
            receipts.Add(first with { Id = Guid.NewGuid() });
            Check(restarted);
        }
        Assert.That(handler.Requests, Has.Count.EqualTo(2));
        SmsLogEntry[] sent = Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Where(entry => entry.Status == SmsLogStatus.Sent).ToArray();
        Assert.That(sent, Has.Length.EqualTo(2));
        Assert.That(sent.All(entry => entry.Source == "AutomaticReceipt" && entry.PaymentAmount == 150m), Is.True);
        Assert.That(sent.All(entry => entry.Scope == Form1.AutomationDatabaseScope(Database with { Database = "NebimV3" })), Is.True);
    }

    [Test]
    public void ReturnCreatedAfterPlanningIsRecheckedBeforeHttpAndBlocksThankYou()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, DueRemindersEnabled = false }));
        Complete(Plans.SaveAsync([ReceiptPlan]));
        PaymentReceipt receipt = ReceiptThanksTests.Receipt with { Created = Now, Time = Now };
        int rechecks = 0;
        using Form1 form = Form(() => [ReceiptThanksTests.Customer()]);
        form.AutomaticPaymentReader = (_, _, filter, _) =>
        {
            if (filter.PaymentId is not null) rechecks++;
            return Task.FromResult<IReadOnlyList<PaymentReceipt>>([filter.PaymentId is null ? receipt
                : receipt with { Returned = true, CanThank = false, ExclusionReason = "İade" }]);
        };
        Check(form);
        Assert.That(rechecks, Is.EqualTo(1));
        Assert.That(handler.Requests, Is.Empty);
        Assert.That(Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single().Status, Is.EqualTo(SmsLogStatus.NotSent));
    }

    [Test]
    public void OfficePolicyOverridesOldAllDayPlanExcludesCentralAndIncludesNewBranchesAcrossRestart()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, DueRemindersEnabled = false, PaymentThanksEnabled = false,
            OfficeAutomationPolicy = true, CentralOfficeCodes = ["HQ"], BirthdayEnabled = false, TuesdayCampaignEnabled = false }));
        Complete(Plans.SaveAsync([Plan() with { AllDay = true, AllOffices = true, Balance = SmsBalanceFilter.Any }]));
        SmsRecipient[] rows = [Customer("A", 0, "HQ", "05321234567"), Customer("B", 0, "01", "05339876543") with { OfficeDescription = "Merkez Ofis" },
            Customer("C", 0, "NEW", "05341112233")];
        using (Form1 form = Form(() => rows))
        {
            form.AutomaticClock = () => Now.Date.AddHours(8).AddMinutes(59); Check(form);
            Assert.That(handler.Requests, Is.Empty);
            form.AutomaticClock = () => Now.Date.AddHours(9); Check(form);
            Assert.That(handler.Requests,Is.Empty,"the saved 10:00 start must not be replaced by 09:00");
            form.AutomaticClock = () => Now.Date.AddHours(10); Check(form);
            Assert.That(handler.Requests, Has.Count.EqualTo(1));
            form.AutomaticClock = () => Now.Date.AddHours(18); Check(form);
            Assert.That(handler.Requests, Has.Count.EqualTo(1));
        }
        using (Form1 form = Form(() => rows)) Check(form);
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        Assert.That(Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single().OfficeCode, Is.EqualTo("NEW"));
    }

    [Test]
    public void OfficePolicyWaitsWithoutReadingRecipientsUntilCentralOfficeIsIdentified()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, OfficeAutomationPolicy = true }));
        Complete(Plans.SaveAsync([Plan()]));
        using Form1 form = Form(() => throw new AssertionException("Merkez belirlenmeden alıcı okunmamalı"));
        Check(form);
        Assert.That(handler.Requests, Is.Empty);
    }

    [Test]
    public void BuiltInBirthdayAndTuesdayCampaignSendOnceEachEvenWithCustomPlansDisabled()
    {
        Complete(Settings.SaveAsync(new() { Enabled = true, DueRemindersEnabled = false, PeriodicPlansEnabled = false,
            PaymentThanksEnabled = false, OfficeAutomationPolicy = true, CentralOfficeCodes = ["HQ"] }));
        NetGsmProvider provider = new(directory);
        Complete(provider.SaveAsync(new(true, NetGsmSettings.ApiUrl, "test-key", "EvDunyasi"), default));
        using CampaignToolsTests.Handler netgsmHandler = new();
        using Form1 form = new(provider, new HttpClient(netgsmHandler), Log);
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")), new CustomTemplateStore(Path.Combine(directory, "custom.json")));
        form.UseAutomaticDatabase(Database);
        form.AutomaticCustomerReader = (_, _, _) => Task.FromResult(new Page<SmsRecipient>([Customer("A", 0, "01", "05321234567") with
            { DaysToBirthday = 0, CaseInfoVerified = true, OverdueInstallmentCount = 0, LastPaymentDate = Now.AddDays(-1) }], false));
        form.Show();
        form.AutomaticClock = () => new DateTime(2026, 12, 8, 10, 0, 0);
        Check(form); Check(form);
        Assert.That(netgsmHandler.Messages, Has.Count.EqualTo(2));
        var entries = Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries;
        Assert.That(entries.Select(entry => entry.PlanId), Is.EquivalentTo(new Guid?[] { OfficeAutomationPolicy.BirthdayId, OfficeAutomationPolicy.CampaignId }));
    }

    [Test]
    public void MasterOffDoesNotReadPaymentTablesOrSendReceiptPlans()
    {
        Complete(Settings.SaveAsync(new() { Enabled = false }));
        Complete(Plans.SaveAsync([ReceiptPlan]));
        using Form1 form = Form(() => throw new AssertionException("Contacts must not be read"));
        form.AutomaticPaymentReader = (_, _, _, _) => throw new AssertionException("Receipts must not be read");
        Check(form);
        Assert.That(handler.Requests, Is.Empty);
    }
}
