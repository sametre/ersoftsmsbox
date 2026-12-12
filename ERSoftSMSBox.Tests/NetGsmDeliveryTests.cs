using System.Net;
using System.Text.Json;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class NetGsmDeliveryTests
{
    [Test]
    public void RepeatedAutomaticReconciliationKeepsCurrentCountsAndDoesNotNestOldSummaries()
    {
        var entry=Entry();
        var run=new ReminderRun(entry.Time,Now,"","",1,1,0,0,0,"İlk plan bilgisi"){AttemptsTracked=true,AttemptIds=[entry.Id]};
        var pending=AutomaticRunReport.Reconcile([run],[entry]).Single();
        var delivered=AutomaticRunReport.Reconcile([pending],[entry with{DeliveryState=SmsDeliveryState.Delivered}]).Single();
        var repeated=AutomaticRunReport.Reconcile([delivered],[entry with{DeliveryState=SmsDeliveryState.Delivered}]).Single();
        Assert.That(repeated.Detail,Is.EqualTo(delivered.Detail));
        Assert.That(repeated.Detail,Does.StartWith("Güncel SMS kayıtları: 1 gönderildi · 0 teslimat bekliyor"));
        Assert.That(repeated.OriginalDetail,Is.EqualTo("İlk plan bilgisi"));
    }

    private static readonly DateTime Now=new(2026,12,12,12,0,0);
    private static SmsLogEntry Entry()=>new(Guid.NewGuid(),Now.AddMinutes(-10),"b","Netgsm — Ev Dünyası","C1","Test","01","Ofis","905321234567","Test mesajı",
        SmsLogStatus.Sent,"ID: 123456",ProviderMessageId:"123456",Source:"AutomaticDue",CategoryKey:"Due5");
    private static object Report(string state,string phone="+905321234567",string job="123456")
        =>new{jobId=job,number=phone,status=state,deliveredAt=state=="DELIVERED"?"2026-12-12T11:51:00+03:00":null,failReason=state=="NOT_DELIVERED"?"OPERATOR_REJECTED":null};
    private static string Body(params object[] reports)=>JsonSerializer.Serialize(new{count=reports.Length,reports});
    private static async Task<(NetGsmProvider Provider,SmsLogStore Log)> Prepare(SmsLogEntry entry)
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftDelivery",Guid.NewGuid().ToString("N"));
        NetGsmProvider provider=new(directory);await provider.SaveAsync(new(true,NetGsmSettings.ApiUrl,"test-key","EvDunyasi"),default);
        SmsLogStore log=new(Path.Combine(directory,"log"));await log.AppendAsync([entry]);return(provider,log);
    }

    [Test]
    public async Task DeliveredReportUpdatesTheOriginalIdAndAutomaticCountsWithoutSendingAnySms()
    {
        var entry=Entry();var (provider,log)=await Prepare(entry);
        using Handler handler=new(_=>Body(Report("DELIVERED")));using HttpClient http=new(handler);
        Assert.That(entry.ReportStatus,Is.EqualTo(SmsLogStatus.Pending));
        Assert.That(await new NetGsmDeliverySync(provider,http,log).RefreshAsync(Now,default),Is.EqualTo(1));
        var history=await log.ReadAsync(null,null);SmsLogEntry result=history.Entries.Single();
        Assert.That(result.Id,Is.EqualTo(entry.Id));Assert.That(result.Time,Is.EqualTo(entry.Time));
        Assert.That(result.DeliveryState,Is.EqualTo(SmsDeliveryState.Delivered));
        Assert.That(result.DeliveredAt,Is.EqualTo(DateTimeOffset.Parse("2026-12-12T11:51:00+03:00")));
        Assert.That(result.ReportStatus,Is.EqualTo(SmsLogStatus.Sent));
        var run=new ReminderRun(entry.Time,Now,"09–21","Bitti",1,1,0,0,0,""){AttemptsTracked=true,AttemptIds=[entry.Id]};
        var reconciled=AutomaticRunReport.Reconcile([run],history.Entries).Single();
        Assert.That(reconciled.Sent,Is.EqualTo(1));Assert.That(reconciled.Pending,Is.Zero);
        Assert.That(handler.SmsPosts,Is.Zero);Assert.That(handler.Queries.Single(),Does.Contain("jobIds=123456").And.Contain("%2B03"));
        var row=new DeliveryReportRow(result,null);Assert.That(row.StatusText,Does.Contain("gönderildi"));
        Assert.That(row.DeliveryText,Does.Contain("teslim edildi"));
    }

    [TestCase("PENDING",SmsLogStatus.Pending)]
    [TestCase("NOT_DELIVERED",SmsLogStatus.Failed)]
    public async Task PendingAndRejectedDeliveriesAreNotSuccessfulAndCannotTriggerAnAutomaticResend(string status,SmsLogStatus displayed)
    {
        var entry=Entry();var (provider,log)=await Prepare(entry);
        using Handler handler=new(_=>Body(Report(status)));using HttpClient http=new(handler);
        await new NetGsmDeliverySync(provider,http,log).RefreshAsync(Now,default);
        var result=(await log.ReadAsync(null,null)).Entries.Single();
        Assert.That(result.ReportStatus,Is.EqualTo(displayed));
        Assert.That(result.Status,Is.EqualTo(SmsLogStatus.Sent),"acceptance ledger remains durable to suppress duplicate sends");
        Assert.That(result.Retryable,Is.False);
        if(status=="NOT_DELIVERED")Assert.That(result.DeliveryText,Does.Contain("OPERATOR_REJECTED"));
        var sending=new SmsSendService(provider,http,log){Clock=()=>Now};
        var plan=await sending.PlanAsync([new("C1","Test","01","Ofis",entry.Phone,entry.Message)]);
        Assert.That(plan.ToSend,Is.Empty);Assert.That(handler.SmsPosts,Is.Zero);
        var run=new ReminderRun(entry.Time,Now,"","",1,1,0,0,0,""){AttemptIds=[entry.Id],AttemptsTracked=true};
        var reconciled=AutomaticRunReport.Reconcile([run],[result]).Single();
        Assert.That(reconciled.Sent,Is.Zero);Assert.That(reconciled.Pending+reconciled.Failed,Is.EqualTo(1));
    }

    [TestCase("OTHER","+905321234567")]
    [TestCase("123456","+905339876543")]
    public async Task MatchingOnlyTheJobOrOnlyThePhoneCannotConfirmAnotherCustomer(string job,string phone)
    {
        var entry=Entry();var (provider,log)=await Prepare(entry);
        using Handler handler=new(_=>Body(Report("DELIVERED",phone,job)));using HttpClient http=new(handler);
        await new NetGsmDeliverySync(provider,http,log).RefreshAsync(Now,default);
        var result=(await log.ReadAsync(null,null)).Entries.Single();Assert.That(result.ReportStatus,Is.EqualTo(SmsLogStatus.Pending));
        Assert.That(result.DeliveredAt,Is.Null);
    }

    [Test]
    public async Task EmptyReportIsPendingAndAConflictingTerminalReportIsNotInventedAsSuccess()
    {
        foreach(string body in new[]{Body(),Body(Report("DELIVERED"),Report("NOT_DELIVERED"))})
        {
            var (provider,log)=await Prepare(Entry());using Handler handler=new(_=>body);using HttpClient http=new(handler);
            await new NetGsmDeliverySync(provider,http,log).RefreshAsync(Now,default);
            Assert.That((await log.ReadAsync(null,null)).Entries.Single().ReportStatus,Is.EqualTo(SmsLogStatus.Pending));
        }
    }

    [Test]
    public async Task AllReportPagesAreReadAndOnlyTheCorrectPhoneIsApplied()
    {
        var (provider,log)=await Prepare(Entry());
        using Handler handler=new(page=>page==0?Body(Enumerable.Range(1,100).Select(i=>Report("DELIVERED","+90539"+i.ToString("0000000"))).ToArray()):Body(Report("DELIVERED")));
        using HttpClient http=new(handler);await new NetGsmDeliverySync(provider,http,log).RefreshAsync(Now,default);
        Assert.That(handler.Queries,Has.Count.EqualTo(2));Assert.That(handler.Queries[1],Does.Contain("page=1"));
        Assert.That((await log.ReadAsync(null,null)).Entries.Single().ReportStatus,Is.EqualTo(SmsLogStatus.Sent));
    }

    [TestCase("{}")]
    [TestCase("""{"count":1,"reports":[]}""")]
    public async Task MalformedResponsePreservesTheSavedOutcome(string body)
    {
        var entry=Entry();var (provider,log)=await Prepare(entry);
        using Handler handler=new(_=>body);using HttpClient http=new(handler);
        Assert.ThrowsAsync<InvalidDataException>(async()=>await new NetGsmDeliverySync(provider,http,log).RefreshAsync(Now,default));
        Assert.That((await log.ReadAsync(null,null)).Entries.Single(),Is.EqualTo(entry));
    }

    [Test]
    public async Task ReportOutagePreservesTheLogAndNeverSendsAnSms()
    {
        var entry=Entry();var (provider,log)=await Prepare(entry);
        using Handler handler=new(_=>throw new HttpRequestException("offline"));using HttpClient http=new(handler);
        Assert.ThrowsAsync<HttpRequestException>(async()=>await new NetGsmDeliverySync(provider,http,log).RefreshAsync(Now,default));
        Assert.That((await log.ReadAsync(null,null)).Entries.Single(),Is.EqualTo(entry));Assert.That(handler.SmsPosts,Is.Zero);
    }

    [Test]
    public async Task AConfirmedOutcomeIsNotDowngradedByAnOldPendingResponse()
    {
        var entry=Entry();var (provider,log)=await Prepare(entry);
        using Handler handler=new(_=>Body(Report("PENDING"))){BeforeReport=()=>log.AppendAsync([entry with{DeliveryState=SmsDeliveryState.Delivered}])};
        using HttpClient http=new(handler);await new NetGsmDeliverySync(provider,http,log).RefreshAsync(Now,default);
        Assert.That((await log.ReadAsync(null,null)).Entries.Single().DeliveryState,Is.EqualTo(SmsDeliveryState.Delivered));
    }

    [Test]
    public async Task DeliveredOrWhatsAppRecordsAreNotPolledAndOldUnknownWithAJobCanBeConfirmed()
    {
        var entry=Entry();var (provider,log)=await Prepare(entry with{Status=SmsLogStatus.Unknown});
        await log.AppendAsync([entry with{Id=Guid.NewGuid(),DeliveryState=SmsDeliveryState.Delivered},entry with{Id=Guid.NewGuid(),Source="WhatsApp"}]);
        using Handler handler=new(_=>Body(Report("DELIVERED")));using HttpClient http=new(handler);
        Assert.That(await new NetGsmDeliverySync(provider,http,log).RefreshAsync(Now,default),Is.EqualTo(1));
        Assert.That((await log.ReadAsync(null,null)).Entries.Single(row=>row.Id==entry.Id).Status,Is.EqualTo(SmsLogStatus.Sent));
        Assert.That(await new NetGsmDeliverySync(provider,http,log).RefreshAsync(Now.AddMinutes(1),default),Is.Zero);
        Assert.That(handler.Queries,Has.Count.EqualTo(1));
    }

    private sealed class Handler(Func<int,string> response):HttpMessageHandler
    {
        internal List<string> Queries=[];internal int SmsPosts;internal Func<Task>? BeforeReport;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.RequestUri!.AbsolutePath.StartsWith("/auth/"))return new(HttpStatusCode.OK){Content=new StringContent("""{"access_token":"test-access","refresh_token":"test-refresh","expires_in":86400}""")};
            if(request.Method!=HttpMethod.Get){SmsPosts++;throw new AssertionException("Delivery synchronization must never send SMS");}
            Queries.Add(request.RequestUri.Query);
            Assert.That(request.Headers.Authorization?.Scheme,Is.EqualTo("Bearer"));
            if(BeforeReport is {} before)await before();
            int page=int.Parse(request.RequestUri.Query.Split('&').Single(item=>item.StartsWith("page=")).Split('=')[1]);
            return new(HttpStatusCode.OK){Content=new StringContent(response(page))};
        }
    }
}
