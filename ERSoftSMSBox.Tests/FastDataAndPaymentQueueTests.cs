using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;
using ERSoftSMSBox.Integrations;
using Microsoft.Data.SqlClient;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture,NonParallelizable]
public class FastDataAndPaymentQueueTests
{
    private static void Complete(Task task)
    {
        Stopwatch watch=Stopwatch.StartNew();
        while(!task.IsCompleted){if(watch.Elapsed.TotalSeconds>60)Assert.Fail("SQL/UI operation timed out");UiTestPump.DoEvents();Thread.Sleep(5);}
        task.GetAwaiter().GetResult();UiTestPump.DoEvents();
    }
    [Test]
    public async Task ListsUseIndexedLocalSnapshotsWithoutAnOnlineSourceAndSendValidationStillRequiresLiveData()
    {
        await using SqlDatabaseFixture db=new();await db.Start();
        var repo=new ErSoftRepository(new SmsLogStore(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"))));
        await repo.RefreshCollectionStateAsync(db.Settings,CancellationToken.None);
        await repo.RefreshFinanceAsync(db.Settings,CancellationToken.None,true);
        await db.Execute($"ALTER DATABASE [{db.Source}] SET OFFLINE WITH ROLLBACK IMMEDIATE;");
        try
        {
            var page=await repo.ReadCustomerPageAsync(db.Settings,new("","",MessageCategory.Find("Overdue"),true,db.Target),new(1,50),CancellationToken.None);
            Assert.That(page.TotalCount,Is.EqualTo(1));Assert.That(page.Items.Single().OverdueAmount,Is.EqualTo(650));
            Assert.That(page.Items.Single().Debt,Is.EqualTo(4650));
            Assert.That((await repo.ReadOfficesAsync(db.Settings,CancellationToken.None)).Single().TotalDebt,Is.EqualTo(4650));
            Assert.ThrowsAsync<SqlException>(async()=>await repo.ReadCurrentOverdueAsync(db.Settings,"C1",CancellationToken.None));
        }
        finally{await db.Execute($"ALTER DATABASE [{db.Source}] SET ONLINE;");}
        await db.Execute($"UPDATE [{db.Source}].dbo.trPaymentLineCurrency SET Payment=1000 WHERE CurrencyCode=N'TRY';");
        Assert.That((await repo.ReadCurrentOverdueAsync(db.Settings,"C1",CancellationToken.None)).Amount,Is.Zero);
        var stale=await repo.ReadCustomersAsync(db.Settings,new("","",MessageCategory.Find("Overdue"),true,db.Target),CancellationToken.None);
        Assert.That(stale.Items.Single().OverdueAmount,Is.EqualTo(650),"list is a snapshot; actual sending must use the live guard");
    }
    [Test]
    public async Task LegalAndExecutionCasesAreIncludedAndPaidOrCancelledCasesAreNotMarkedActive()
    {
        await using SqlDatabaseFixture db=new();await db.Start();
        await db.Execute($"""
            INSERT [{db.Source}].dbo.prCurrAccBadDebtStatus VALUES(4,N'C1',2);
            UPDATE [{db.Source}].dbo.cdCurrAcc SET IsBlocked=1 WHERE CurrAccCode=N'C1';
            """);
        var repo=new ErSoftRepository(new SmsLogStore(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"))));
        await repo.SynchronizeAsync(db.Settings,CancellationToken.None,true);await repo.RefreshCollectionStateAsync(db.Settings,CancellationToken.None);
        await repo.RefreshFinanceAsync(db.Settings,CancellationToken.None,true);
        var legal=await repo.ReadCustomersAsync(db.Settings,new("","",MessageCategory.Find("LegalOverdue"),true,db.Target),CancellationToken.None);
        Assert.That(legal.Items.Single().LegalFollowUp,Is.True);Assert.That(legal.Items.Single().CaseInfoVerified,Is.True);
        Assert.That(legal.Items.Single().Phone,Is.Not.Empty,"legal customer's retail block is not a communication block");
        await db.Execute($"UPDATE [{db.Source}].dbo.prCurrAccBadDebtStatus SET DebtStatusTypeCode=4;");
        await repo.RefreshCollectionStateAsync(db.Settings,CancellationToken.None);
        var execution=await repo.ReadCustomersAsync(db.Settings,new("","",MessageCategory.Find("ExecutionOverdue"),true,db.Target),CancellationToken.None);
        Assert.That(execution.Items.Single().ExecutionFollowUp,Is.True);
        await db.Execute($"""
            DECLARE @h uniqueidentifier=NEWID(),@l uniqueidentifier=NEWID();
            INSERT [{db.Source}].dbo.trBadDebtTransHeader VALUES(@h,4,GETDATE(),'10:00',GETDATE(),1);
            INSERT [{db.Source}].dbo.trBadDebtTransLine VALUES(@l,@h,4,N'C1');
            INSERT [{db.Source}].dbo.trBadDebtTransLineResult VALUES(@l,6,GETDATE(),GETDATE(),GETDATE(),1);
            """);
        await repo.RefreshCollectionStateAsync(db.Settings,CancellationToken.None);
        Assert.That((await repo.ReadCustomersAsync(db.Settings,new("","",MessageCategory.Find("ExecutionOverdue"),false,db.Target),CancellationToken.None)).Items,Is.Empty);
    }
    [Test,Apartment(ApartmentState.STA)]
    public void PaymentFeatureSendsWithPeriodicAutomationOffWaitsForPhoneAndDoesNotResendTheSameReceipt()
    {
        var previous=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        try{Complete(PaymentScenarioAsync());}finally{SynchronizationContext.SetSynchronizationContext(previous);}
    }
    private async Task PaymentScenarioAsync()
    {
        await using SqlDatabaseFixture db=new();await db.Start();
        await db.Execute("UPDATE app.CustomerCommunication SET IsPresent=0;");
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftNewPayment",Guid.NewGuid().ToString("N"));
        var logs=new SmsLogStore(Path.Combine(directory,"logs"));
        bool injectPaymentDuringBulk=false;
        using var handler=new SmsSendServiceTests.ScriptedHandler(_=>
        {
            if(injectPaymentDuringBulk)
            {
                injectPaymentDuringBulk=false;
                db.Execute($"""
                    DECLARE @h uniqueidentifier=NEWID(),@l uniqueidentifier=NEWID();
                    INSERT [{db.Source}].dbo.trPaymentHeader SELECT @h,CurrAccTypeCode,CurrAccCode,CompanyCode,OfficeCode,N'P3',N'PAY3',DocumentDate,DocumentTime,Description,DocCurrencyCode,LocalCurrencyCode,1,GETDATE(),GETDATE() FROM [{db.Source}].dbo.trPaymentHeader WHERE PaymentNumber=N'P1';
                    INSERT [{db.Source}].dbo.trPaymentLine VALUES(@l,@h,1,1,NULL,NULL,GETDATE(),GETDATE());
                    INSERT [{db.Source}].dbo.trPaymentLineCurrency VALUES(@l,N'TRY',25);
                    """).GetAwaiter().GetResult();
            }
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("Mesaj basari ile iletildi.")};
        });
        using Form1 form=new(new EyfelSoftProvider(directory),new HttpClient(handler),logs);
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory,"templates.json")),new CustomTemplateStore(Path.Combine(directory,"custom.json")));
        form.UseAutomaticDatabase(db.Settings,db.Source);form.Show();Complete(form.TemplatesCompletion);
        string scope=Form1.AutomationDatabaseScope(db.Settings with{Database=db.Source});
        ReminderSettingsStore settings=new(Path.Combine(directory,"reminder-settings.json"));
        await settings.SaveAsync(new(){Enabled=false,DueRemindersEnabled=false,PaymentThanksEnabled=true,PaymentSourceScope=scope,PaymentThanksSince=DateTime.Now.AddHours(-1)});
        Complete(form.CheckAutomaticRemindersAsync());
        Assert.That(handler.Requests,Is.Empty);Assert.That(await db.Scalar("SELECT Status FROM app.PaymentNotification"),Is.EqualTo("Waiting"));
        var repo=new ErSoftRepository(logs);
        await db.Execute($"UPDATE [{db.Source}].dbo.cdCommunicationType SET CanSendSMS=0 WHERE CommunicationTypeCode=N'7';");
        await repo.SynchronizeAsync(db.Settings,CancellationToken.None,true);
        await db.Execute("UPDATE app.PaymentNotification SET NextAttemptUtc=DATEADD(second,-1,SYSUTCDATETIME());");
        Complete(form.CheckAutomaticRemindersAsync());
        Assert.That(handler.Requests,Has.Count.EqualTo(1));Assert.That(await db.Scalar("SELECT Status FROM app.PaymentNotification"),Is.EqualTo("Sent"));
        var sent=(await logs.ReadAsync(null,null)).Entries.Single(e=>e.Status==SmsLogStatus.Sent);
        Assert.That(sent.Message,Does.Contain("350,00").And.Not.Contain("4.650"));
        Assert.That(sent.BalanceAtSend,Is.Null,"payment message works before the general finance snapshot is available");
        Complete(form.CheckAutomaticRemindersAsync());Assert.That(handler.Requests,Has.Count.EqualTo(1));
        await db.Execute($"""
            DECLARE @h uniqueidentifier=NEWID();
            INSERT [{db.Source}].dbo.trPaymentHeader SELECT @h,CurrAccTypeCode,CurrAccCode,CompanyCode,OfficeCode,N'P2',N'PAY2',DocumentDate,DocumentTime,Description,DocCurrencyCode,LocalCurrencyCode,0,GETDATE(),GETDATE() FROM [{db.Source}].dbo.trPaymentHeader;
            """);
        Complete(form.CheckAutomaticRemindersAsync());Assert.That(handler.Requests,Has.Count.EqualTo(1));
        Assert.That(await db.Scalar("SELECT COUNT(*) FROM app.PaymentNotification WHERE Status=N'Waiting'"),Is.EqualTo(1));
        await db.Execute($"""
            DECLARE @h uniqueidentifier=(SELECT PaymentHeaderID FROM [{db.Source}].dbo.trPaymentHeader WHERE PaymentNumber=N'P2');
            UPDATE [{db.Source}].dbo.trPaymentHeader SET IsCompleted=1 WHERE PaymentHeaderID=@h;
            DECLARE @l uniqueidentifier=NEWID();
            INSERT [{db.Source}].dbo.trPaymentLine VALUES(@l,@h,1,1,NULL,NULL,GETDATE(),GETDATE());
            INSERT [{db.Source}].dbo.trPaymentLineCurrency VALUES(@l,N'TRY',50);
            UPDATE app.PaymentNotification SET NextAttemptUtc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE Status=N'Waiting';
            """);
        Complete(form.CheckAutomaticRemindersAsync());Assert.That(handler.Requests,Has.Count.EqualTo(2));
        await settings.UpdateAsync(current=>current with{Enabled=true,PeriodicPlansEnabled=true,DueRemindersEnabled=false});
        await new AutomaticSmsPlanStore(Path.Combine(directory,"automatic-sms-plans.json")).SaveAsync([
            new(){Name="Uzun liste",DatabaseScope=Form1.AutomationDatabaseScope(db.Settings),Template="BULK {CariKodu}",AllDay=true}]);
        form.AutomaticCustomerReader=(_,_,_)=>Task.FromResult(new Page<SmsRecipient>(Enumerable.Range(0,51)
            .Select(i=>new SmsRecipient($"B{i}","Test","O1","Ofis",$"0539{i:0000000}",0,null)).ToArray(),false));
        injectPaymentDuringBulk=true;Complete(form.CheckAutomaticRemindersAsync());
        Assert.That(handler.Requests,Has.Count.EqualTo(54));
        Assert.That(Uri.UnescapeDataString(handler.Requests[52].Query),Does.Contain("25,00").And.Not.Contain("BULK"),
            "a payment received during the bulk run is acknowledged before the final bulk recipient");
        Assert.That(Uri.UnescapeDataString(handler.Requests[53].Query),Does.Contain("BULK"));
    }
    [Test]
    public async Task SharedQueueHasOneOwnerAndExpiredSendingIsNotSentAgain()
    {
        await using SqlDatabaseFixture db=new();await db.Start();PaymentNotificationQueue queue=new();string scope=new('A',64);
        await queue.EnqueueAsync(db.Settings,scope,DateTime.Now.AddHours(-1),CancellationToken.None);
        var claims=await Task.WhenAll(queue.ClaimAsync(db.Settings,scope,CancellationToken.None),queue.ClaimAsync(db.Settings,scope,CancellationToken.None));
        Assert.That(claims.OfType<PaymentLease>().Count(),Is.EqualTo(1));PaymentLease winner=claims.OfType<PaymentLease>().Single();
        Assert.That(await queue.BeginSendingAsync(db.Settings,scope,winner,CancellationToken.None),Is.True);
        await db.Execute("UPDATE app.PaymentNotification SET LeaseUntilUtc=DATEADD(minute,-1,SYSUTCDATETIME());");
        await queue.EnqueueAsync(db.Settings,scope,DateTime.Now.AddHours(-1),CancellationToken.None);
        Assert.That(await queue.ClaimAsync(db.Settings,scope,CancellationToken.None),Is.Null);
        Assert.That(await db.Scalar("SELECT Status FROM app.PaymentNotification"),Is.EqualTo("Unknown"));
        PaymentQueueStatus status=await queue.ReadStatusAsync(db.Settings,scope,CancellationToken.None);
        Assert.That(status.Review,Is.EqualTo(1));Assert.That(status.Waiting,Is.Zero);Assert.That(status.Detail,Is.Not.Empty);
    }
}
