using System.Net;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class OverdueAndReportTests
{
    private static readonly DateTime Now=new(2026,12,8,12,0,0);
    private static SmsRecipient Customer=>new("C","Ali","01","Merkez","05321234567",5000,Now.AddDays(-60),10,
        DueDate:Now.AddDays(-10),OverdueAmount:750.25m,OverdueCurrency:"TRY",OverdueInstallmentCount:2);
    [Test] public void ReminderUsesOnlyUnpaidOverdueInstallmentsAndPreservesTotalBalanceSeparately()
    {
        ReminderPlan plan=ReminderPlanner.BuildPlan([Customer],new Dictionary<string,string>{{"Overdue","Geciken: {Borc} {TaksitParaBirimi}, {GecikenTaksitSayisi} taksit"}},[],new(){Enabled=true},Now,"db");
        SmsOutgoing message=plan.Messages.Single();
        Assert.That(message.Text,Does.Contain("750,25 TRY").And.Contain("2 taksit").And.Not.Contain("5.000"));
        Assert.That(Customer.Debt,Is.EqualTo(5000)); Assert.That(message.OverdueAmount,Is.EqualTo(750.25m));
    }
    [TestCase(null)] [TestCase(0)]
    public void UnknownOrClosedInstallmentNeverFallsBackToTotalCustomerDebt(decimal? remaining)
    {
        SmsRecipient customer=Customer with {OverdueAmount=remaining,UseOverdueAmount=true};
        Assert.That(ReminderPlanner.BuildPlan([customer],new Dictionary<string,string>(),[],new(){Enabled=true},Now,"db").Messages,Is.Empty);
        Assert.Throws<ArgumentException>(()=>SmsDraftService.Render(customer,"Borç: {Borc}"));
    }
    [Test] public void NeverPaidCustomerWithRealOverdueInstallmentDoesNotRequireALastPaymentDate()
    {
        SmsRecipient customer=Customer with {ReferenceDate=null,LastPaymentDate=null,Debt=0};
        Assert.That(ReminderPlanner.BuildPlan([customer],new Dictionary<string,string>(),[],new(){Enabled=true},Now,"db").Messages,Has.Count.EqualTo(1));
    }
    [Test] public void PaymentThankYouDefaultsToTwentyFourHoursButExplicitWindowAndDisableAreRespected()
    {
        AutomaticSmsPlan plan=ReceiptThanksTests.Plan with {AllDay=null};
        Assert.That(AutomaticSmsPlanner.InWindow(plan,Now.Date.AddMinutes(1)),Is.True);
        Assert.That(AutomaticSmsPlanner.InWindow(plan,Now.Date.AddHours(23).AddMinutes(59)),Is.True);
        Assert.That(AutomaticSmsPlanner.InWindow(plan with {AllDay=false},Now.Date.AddHours(23)),Is.False);
        Assert.That(AutomaticSmsPlanner.InWindow(plan with {Enabled=false},Now),Is.False);
        Assert.That(AutomaticSmsPlanner.WindowText(plan),Does.Contain("24 saat"));
    }
    [TestCase("Mesajınız başarıyla gönderildi.")]
    [TestCase("<script>var hata='Hata: genel';</script><b>Mesaj başarı ile iletildi</b>")]
    [TestCase("Mesaj&nbsp;başarıyla&nbsp;iletildi")]
    public async Task PositiveProviderResponsesAreSentAndOldFalseFailuresSettleCorrectly(string body)
    {
        using var handler=new SmsSendServiceTests.ScriptedHandler(_=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body)});
        string reply=await new EyfelSoftClient(new HttpClient(handler)).SendAsync(new(true),"05321234567","Test");
        SmsLogEntry old=new(Guid.NewGuid(),Now,"b","Eyfelsoft","C","Ali","01","","905321234567","Test",SmsLogStatus.Failed,reply,Retryable:true);
        Assert.That(SmsLogStore.Settled(old).Status,Is.EqualTo(SmsLogStatus.Sent));
        Assert.That(SmsLogStore.Settled(old).Retryable,Is.False);
    }
    [TestCase("Hata: Mesaj iletilemedi. Önceki mesaj başarıyla gönderildi.")]
    [TestCase("{\"success\":false,\"message\":\"Mesaj başarıyla gönderildi\"}")]
    [TestCase("Hata: Yetersiz bakiye")]
    public void FailureOrMixedResponsesAreNeverPromotedToSuccess(string body)
        =>Assert.That(EyfelSoftClient.IsSuccessText(body),Is.False);

    [TestCase("905321234567Mesaj iletilemedi lutfen tekrar deneyin.")]
    [TestCase("<b>Mesaj iletilemedi lütfen tekrar deneyin.</b>")]
    public async Task UnreliableFallbackIsUnconfirmedRatherThanRetryableFailure(string reply)
    {
        using var handler=new SmsSendServiceTests.ScriptedHandler(_=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(reply)});
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));var log=new SmsLogStore(Path.Combine(path,"log"));
        var sender=new SmsSendService(new EyfelSoftProvider(path),new HttpClient(handler),log);
        var message=new SmsOutgoing("C","Ali","01","Merkez","905321234567","Test");
        var result=await sender.SendAsync([message],[],null,CancellationToken.None);
        Assert.That(result.Unknown,Is.EqualTo(1));Assert.That(result.Failed,Is.Zero);Assert.That(result.Entries.Single().Retryable,Is.False);
        var old=result.Entries.Single() with{Status=SmsLogStatus.Failed,Detail="Eyfelsoft API hatası: "+reply,Retryable=true};
        var corrected=SmsLogStore.Settled(old);Assert.That(corrected.Status,Is.EqualTo(SmsLogStatus.Unknown));Assert.That(corrected.Retryable,Is.False);
        Assert.That(new DeliveryReportRow(old,null).CanRetry,Is.False);
    }
    [Test] public void SuccessfulRetryProducesOneSentResultAndNoOutstandingFailure()
    {
        SmsLogEntry failed=new(Guid.NewGuid(),Now,"b","test","C","Ali","01","","905321234567","Test",SmsLogStatus.Failed,"Yetersiz bakiye",true);
        SmsLogEntry retry=failed with {Id=Guid.NewGuid(),Time=Now.AddMinutes(1),Status=SmsLogStatus.Sent,RetryOf=failed.Id,Attempt=2,Detail="Mesaj basari ile iletildi",Retryable=false};
        SmsAttemptThread thread=SmsHistory.Threads([failed,retry]).Single();
        DeliveryReportRow row=new(thread.Original,thread.Result);
        Assert.That(row.Status,Is.EqualTo(SmsLogStatus.Sent)); Assert.That(row.CanRetry,Is.False); Assert.That(row.Attempt,Is.EqualTo(2));
        Assert.That(row.Detail,Does.Contain("İlk deneme").And.Contain("Yetersiz bakiye"));
    }
    [Test] public void InstallmentQueryUsesKnownAllocationKeysAndParsesAsReadOnlySql()
    {
        TSqlFragment sql=new TSql120Parser(true).Parse(new StringReader(("WITH "+ERSoftSMSBox.Data.InstallmentSql.Ctes()+" SELECT * FROM OverdueInstallments;")),out IList<ParseError> errors);
        Assert.That(errors,Is.Empty,string.Join(";",errors.Select(error=>error.Message)));
        Assert.That(((TSqlScript)sql).Batches.SelectMany(batch=>batch.Statements).All(statement=>statement is SelectStatement),Is.True);
        Assert.That(("WITH "+ERSoftSMSBox.Data.InstallmentSql.Ctes()+" SELECT * FROM OverdueInstallments;"),Does.Contain("p.DebitLineID=d.DebitLineID").And.Contain("DueDate<CONVERT(date,GETDATE())").And.Contain("h.IsCompleted=1"));
    }
}
