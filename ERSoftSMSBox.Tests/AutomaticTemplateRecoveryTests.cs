using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture,NonParallelizable]
public class AutomaticTemplateRecoveryTests
{
    [Test]
    public async Task UpgradePreservesUserTextAndDeletedTemplatesWithoutRewritingTheFile()
    {
        string path=Path.Combine(Path.GetTempPath(),"ERSoftTemplateRepair",Guid.NewGuid().ToString("N"),"templates.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string original="""{"BirthdayToday":"Yanlış {OdemeTutari}","BirthdayWeek":"{Bilinmeyen}","BirthdayMonth":"","PaymentThanks":"","Due10":"Özel metin {AdSoyad}","AllCustomers":""}""";
        await File.WriteAllTextAsync(path,original);
        var store=new MessageTemplateStore(path);await store.EnsureAutomaticDefaultsAsync();
        var templates=await store.LoadAsync();
        Assert.That(templates["BirthdayToday"], Is.EqualTo("Yanlış {OdemeTutari}"));
        Assert.That(templates["BirthdayWeek"], Is.EqualTo("{Bilinmeyen}"));
        Assert.That(templates["BirthdayMonth"], Is.Empty);
        Assert.That(templates["PaymentThanks"], Is.Empty);
        Assert.That(templates["Due10"], Is.EqualTo("Özel metin {AdSoyad}"));
        Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo(original));
    }

    [TestCase("{DogumGunu}","10 Aralık")]
    [TestCase("{DoğumGünü}","10 Aralık")]
    [TestCase("{DogumTarihi}","10.12.1990")]
    [TestCase("{DoğumTarihi}","10.12.1990")]
    public void BirthdayDateFieldsRenderWithoutRequiringFinancialParameters(string template,string expected)
    {
        var customer=new SmsRecipient("C","Ali","01","Ofis","05321234567",0,null,BirthDate:new DateTime(1990,12,10),BalanceVerified:false);
        Assert.That(SmsDraftService.Render(customer,template),Is.EqualTo(expected));
        Assert.Throws<ArgumentException>(()=>MessageTemplateStore.ValidateForCategory(MessageCategory.Find("BirthdayToday"),"Ödeme {OdemeTutari}"));
    }

    [TestCase("AllCustomers")]
    [TestCase("BirthdayToday")]
    public void EveryAutomaticCategoryExcludesZeroCreditNonOverdueAndUnverifiedBalances(string category)
    {
        DateTime now=new(2026,12,10,10,0,0);
        SmsRecipient Customer(int i,decimal debt,decimal overdue,bool verified=true)=>new("C"+i,"Ali","01","İzmir","0532123456"+i,debt,now.AddDays(-5),5,
            BirthDate:now.AddYears(-30),DaysToBirthday:0,DueDate:now.AddDays(-5),OverdueAmount:overdue,OverdueCurrency:"TRY",BalanceVerified:verified);
        var plan=new AutomaticSmsPlan{Name="Test",DatabaseScope="db",OnlyOverdueBalances=true,CategoryKey=category,Template="Merhaba {AdSoyad}"};
        var result=AutomaticSmsPlanner.BuildPlan([Customer(0,100,50),Customer(1,0,50),Customer(2,100,0),Customer(3,-10,10),Customer(4,100,50,false)],plan,[],now,"db");
        Assert.That(result.Messages.Select(m=>m.CustomerCode),Is.EqualTo(new[]{"C0"}));
    }

    [TestCase(0,50,0)]
    [TestCase(100,0,0)]
    [TestCase(100,50,1)]
    public void ReceiptThankYouAlsoRespectsTheZeroBalanceAndOverdueRule(decimal debt,decimal overdue,int count)
    {
        var customer=ReceiptThanksTests.Customer(debt) with{OverdueAmount=overdue};
        var prepared=PaymentThanksPlanner.Prepare(ReceiptThanksTests.Plan with{OnlyOverdueBalances=true},[ReceiptThanksTests.Receipt],[customer],[],ReceiptThanksTests.Now,"db");
        Assert.That(prepared.Summary.Messages,Has.Count.EqualTo(count));
    }

    [Test,Apartment(ApartmentState.STA)]
    public void RealSqlBirthdayRunsWithRepairedTemplateAndInvalidCustomPlanThenBlocksLiveZeroBalance()
    {
        var previous=SynchronizationContext.Current;SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        try{Complete(BirthdayScenarioAsync());}finally{SynchronizationContext.SetSynchronizationContext(previous);}
    }

    private static async Task BirthdayScenarioAsync()
    {
        await using SqlDatabaseFixture db=new();await db.Start();
        await db.Execute($"""
            UPDATE [{db.Source}].dbo.prCurrAccPersonalInfo SET BirthDate=DATEADD(year,-30,CONVERT(date,GETDATE())) WHERE CurrAccCode=N'C1' AND ContactID IS NULL;
            UPDATE [{db.Source}].dbo.cdOfficeDesc SET OfficeDescription=N'İzmir' WHERE OfficeCode=N'01';
            """);
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftRealBirthday",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var logs=new SmsLogStore(Path.Combine(directory,"logs"));var repository=new ErSoftRepository(logs);
        await repository.SynchronizeAsync(db.Settings,CancellationToken.None,true);await repository.RefreshFinanceAsync(db.Settings,CancellationToken.None);
        var customers=await repository.ReadCustomersAsync(db.Settings,new("","",MessageCategory.Find("BirthdayToday"),true,db.Source),CancellationToken.None,true);
        Assert.That(customers.Items.Single().DaysToBirthday,Is.Zero);Assert.That(customers.Items.Single().BirthDate,Is.Not.Null);
        Assert.That(await repository.ReadCurrentBalanceAsync(db.Settings,"C1",CancellationToken.None),Is.GreaterThan(0));
        await File.WriteAllTextAsync(Path.Combine(directory,"templates.json"),"""{"BirthdayToday":"Yanlış parametre {OdemeTutari}"}""");
        const string invalidPlans="""[{"Id":"00000000-0000-0000-0000-000000000000","Name":"Eski hatalı plan"}]""";
        await File.WriteAllTextAsync(Path.Combine(directory,"automatic-sms-plans.json"),invalidPlans);
        await new ReminderSettingsStore(Path.Combine(directory,"reminder-settings.json")).SaveAsync(new(){Enabled=true,DueRemindersEnabled=false,
            PeriodicPlansEnabled=false,PaymentThanksEnabled=false,BirthdayEnabled=true,TuesdayCampaignEnabled=false,OfficeAutomationPolicy=true,CentralOfficeCodes=["HQ"],OnlyOverdueBalances=true});
        using var handler=new SmsSendServiceTests.ScriptedHandler(_=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("Mesaj basari ile iletildi.")});
        Form1 Open(SmsLogStore ledger)
        {
            Form1 form=new(new EyfelSoftProvider(directory),new HttpClient(handler,false),ledger);
            form.UseTemplateStores(new(Path.Combine(directory,"templates.json")),new(Path.Combine(directory,"custom.json")));
            form.UseAutomaticDatabase(db.Settings,db.Source);form.AutomaticClock=()=>DateTime.Today.AddHours(10);form.Show();return form;
        }
        using(var form=Open(logs)){Complete(form.CheckAutomaticRemindersAsync());Complete(form.CheckAutomaticRemindersAsync());}
        Assert.That(handler.Requests, Is.Empty);
        await new MessageTemplateStore(Path.Combine(directory,"templates.json")).SaveAsync(new Dictionary<string,string> { ["BirthdayToday"] = MessageTemplateStore.DefaultFor(MessageCategory.Find("BirthdayToday")) });
        using(var corrected=Open(logs)) Complete(corrected.CheckAutomaticRemindersAsync());
        Assert.That(handler.Requests,Has.Count.EqualTo(1));
        using(var restarted=Open(logs))Complete(restarted.CheckAutomaticRemindersAsync());
        Assert.That(handler.Requests,Has.Count.EqualTo(1));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(directory,"automatic-sms-plans.json")),Is.EqualTo(invalidPlans));
        await db.Execute($"UPDATE [{db.Source}].dbo.RetailInstallments SET RemainingAmount=0;");
        Assert.That(await repository.ReadCurrentBalanceAsync(db.Settings,"C1",CancellationToken.None),Is.Zero);
        var freshLedger=new SmsLogStore(Path.Combine(directory,"zero-balance-log"));
        using(var zeroBalance=Open(freshLedger))Complete(zeroBalance.CheckAutomaticRemindersAsync());
        Assert.That(handler.Requests,Has.Count.EqualTo(1),"A cached positive balance must not bypass the live zero balance check.");
    }

    private static void Complete(Task task)
    {
        Stopwatch timer=Stopwatch.StartNew();while(!task.IsCompleted){if(timer.Elapsed.TotalSeconds>60)Assert.Fail("SQL/UI check timed out");UiTestPump.DoEvents();Thread.Sleep(5);}task.GetAwaiter().GetResult();UiTestPump.DoEvents();
    }
}
