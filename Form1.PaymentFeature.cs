using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;
using Microsoft.Data.SqlClient;

namespace ERSoftSMSBox;

public partial class Form1
{
    internal static readonly Guid PaymentFeatureId=new("4bcda1f0-6cf2-4e2b-b686-97da659c6f29");
    private readonly PaymentNotificationQueue paymentQueue=new();

    private async Task<AutomaticSmsPlan?> GetPaymentFeaturePlanAsync(DatabaseSettings database,ReminderSettings settings,CancellationToken token)
    {
        if(!ErSoftDatabaseSetup.IsTarget(database.Database))return null;
        string source=screenSettings?.SourceDatabase ?? "";
        if(!ErSoftSql.IsSafeIdentifier(source))return null;
        string scope=AutomationDatabaseScope(database with{Database=source});
        if(settings.PaymentSourceScope!=scope || settings.PaymentThanksSince is null)
        {
            var plans=await ReadAutomaticPlansForRunAsync(token);
            var old=plans.Where(p=>p.Enabled&&p.Mode==AutomaticSmsMode.PaymentThanks&&p.DatabaseScope==AutomationDatabaseScope(database)).ToArray();
            DateTime since=old.Where(p=>p.ReceiptDatabase.Equals(source,StringComparison.OrdinalIgnoreCase)&&p.ReceiptSince.HasValue)
                .Select(p=>p.ReceiptSince!.Value).DefaultIfEmpty(await repository.ReadServerTimeAsync(database,token)).Min();
            settings=await reminderStore.UpdateAsync(current=>
            {
                var next=current.PaymentSourceScope==scope&&current.PaymentThanksSince.HasValue ? current : current with{PaymentSourceScope=scope,PaymentThanksSince=since};
                return old.Length==1&&next.PaymentThanksTemplate==PaymentThanksPlanner.DefaultTemplate
                    ? next with{PaymentThanksTemplate=old[0].Template,PaymentThanksTemplateKey=old[0].TemplateKey??""}:next;
            },token);
            if(!settings.PaymentThanksEnabled)return null;
            if(old.Length>0)await automaticPlanStore.SaveAsync(plans.Select(p=>old.Any(o=>o.Id==p.Id)?p with{Enabled=false}:p).ToArray(),token);
        }
        string text=settings.PaymentThanksTemplate;
        if(settings.PaymentThanksTemplateKey.Length>0)
        {
            var category=await templateStore.LoadAsync(token);var custom=await customTemplateStore.LoadAsync(token);
            var match=PlanTemplates.Resolve(new AutomaticSmsPlan{Name="Ödeme sonrası teşekkür",DatabaseScope=AutomationDatabaseScope(database),
                Mode=AutomaticSmsMode.PaymentThanks,ReceiptDatabase=source,ReceiptSince=settings.PaymentThanksSince,Template=text,
                TemplateKey=settings.PaymentThanksTemplateKey,AllDay=true},category,custom,DateOnly.FromDateTime(AutomaticClock()));
            if(match.Plan is null){SetReminderStatus(match.Reason??"Ödeme teşekkür şablonu kullanılamıyor.");return null;}
            text=match.Plan.Template;
        }
        return new(){Id=PaymentFeatureId,Name="Ödeme sonrası teşekkür",DatabaseScope=AutomationDatabaseScope(database),
            Mode=AutomaticSmsMode.PaymentThanks,ReceiptDatabase=source,ReceiptSince=settings.PaymentThanksSince,
            Template=text,AllDay=!(settings.OfficeAutomationPolicy||settings.CustomSendWindow),StartTime=settings.StartTime,EndTime=settings.EndTime,
            Balance=SmsBalanceFilter.Any,CategoryKey="AllCustomers",RepeatDays=1,OnlyOverdueBalances=settings.OnlyOverdueBalances};
    }

    private async Task<bool> RunPaymentFeatureQueueAsync(DatabaseSettings database,AutomaticSmsPlan plan,CancellationToken token)
    {
        if (!AutomaticSmsPlanner.InWindow(plan, AutomaticClock())) return false;
        string scope=AutomationDatabaseScope(database with{Database=plan.ReceiptDatabase});
        await paymentQueue.ReconcileConfirmedAsync(database,scope,await repository.ReadConfirmedPaymentsAsync(scope,token),token);
        if(!(await apiSettingsProvider.LoadAsync(token)).IsActive){SetReminderStatus("Ödeme teşekkürü bekliyor: SMS servisi kapalı.");return false;}
        await paymentQueue.EnqueueAsync(database,scope,plan.ReceiptSince!.Value,token);
        SmsLogReadResult? history=null;
        int sent=0,deliveryPending=0,waiting=0,failed=0,uncertain=0,notSent=0,processed=0,planned=0;bool worked=false;
        DateTime started=AutomaticClock();List<Guid> attempts=[];
        for(int i=0;i<20&&!token.IsCancellationRequested;i++)
        {
            if(connectedDatabase!=database||apiTestInProgress||!AutomaticSmsPlanner.InWindow(plan,AutomaticClock()))break;
            PaymentLease? lease=await paymentQueue.ClaimAsync(database,scope,token);
            if(lease is null)break;
            worked=true;processed++;bool sending=false;
            try
            {
                history??=await smsLogStore.ReadAsync(null,null,token);
                if(history.UnreadableCount>0)throw new InvalidDataException("Gönderim geçmişi okunamadı; aynı ödemeyi tekrar göndermemek için kontrol bekleniyor.");
                string eventId=plan.ReceiptDatabase.Trim().ToUpperInvariant()+":"+lease.PaymentId.ToString("N");
                var existing=SmsHistory.Threads(history.Entries).Select(t=>t.Result).FirstOrDefault(e=>e.Scope==scope&&e.PaymentEventId==eventId&&e.Status!=SmsLogStatus.NotSent);
                if(existing is not null)
                {
                    await paymentQueue.CompleteAsync(database,scope,lease,existing.Status==SmsLogStatus.Sent?"Sent":existing.Status==SmsLogStatus.Unknown?"Unknown":"Failed","Önceki gönderim sonucu korundu.",token);continue;
                }
                var receipts=await ReadPaymentReceiptsAsync(database,plan.ReceiptDatabase,new FinanceFilter(null,null,PaymentId:lease.PaymentId,ReadAll:true),token);
                PaymentReceipt? receipt=receipts.SingleOrDefault();
                if(receipt is null||!receipt.Completed)
                {await paymentQueue.CompleteAsync(database,scope,lease,"Waiting","Ödeme fişinin tamamlanması bekleniyor.",token);waiting++;continue;}
                if(!receipt.CanThank)
                {await paymentQueue.CompleteAsync(database,scope,lease,"Ignored",receipt.ExclusionReason,token);continue;}
                string receiptOffice = officeSummaries.FirstOrDefault(o => o.OfficeCode == receipt.OfficeCode)?.OfficeDescription ?? receipt.OfficeCode;
                if (plan.ExcludeCentralOffice && !OfficeAutomationPolicy.Allows(receipt.OfficeCode, receiptOffice, plan.ExcludedOfficeCodes))
                { await paymentQueue.CompleteAsync(database,scope,lease,"Ignored","Merkez ofis otomatik gönderim kapsamı dışında.",token); continue; }
                PaymentContactResolution resolved=await repository.ResolvePaymentContactAsync(database,receipt.CustomerCode,token);
                SmsRecipient? contact=resolved.Contact;
                if(contact is null)
                {await paymentQueue.CompleteAsync(database,scope,lease,"Waiting",resolved.Reason,token);waiting++;continue;}
                if(plan.OnlyOverdueBalances)
                {
                    decimal? balance=await repository.ReadCurrentBalanceAsync(database,receipt.CustomerCode,token);
                    var overdue=await repository.ReadCurrentOverdueAsync(database,receipt.CustomerCode,token);
                    if(balance is null||overdue.Amount is null)
                    {await paymentQueue.CompleteAsync(database,scope,lease,"Waiting","Bakiye ve geciken taksit doğrulaması bekleniyor.",token);waiting++;continue;}
                    if(balance<=0||overdue.Amount<=0)
                    {await paymentQueue.CompleteAsync(database,scope,lease,"Ignored","Sıfır bakiye veya gecikmiş taksiti olmayan cari: otomatik mesaj gönderilmez.",token);continue;}
                    contact=contact with{Debt=balance.Value,BalanceVerified=true,OverdueAmount=overdue.Amount,OverdueCurrency=overdue.Currency};
                }
                var names=officeSummaries.GroupBy(o=>o.OfficeCode).ToDictionary(g=>g.Key,g=>g.First().OfficeDescription);
                PaymentThanksPlan prepared=PaymentThanksPlanner.Prepare(plan,[receipt],[contact],history.Entries,AutomaticClock(),scope,names);
                SmsOutgoing? outgoing=prepared.Summary.Messages.SingleOrDefault();
                if(outgoing is null)
                {await paymentQueue.CompleteAsync(database,scope,lease,"Waiting",prepared.Skipped.FirstOrDefault()?.Reason??"Gönderim koşulu henüz sağlanmadı.",token);waiting++;continue;}
                var previousAttempt=history.Entries.Where(e=>e.Scope==scope&&e.PaymentEventId==eventId&&e.Status==SmsLogStatus.NotSent)
                    .OrderByDescending(e=>e.Attempt).ThenByDescending(e=>e.Time).FirstOrDefault();
                if(previousAttempt is not null)outgoing=outgoing with{RetryOf=previousAttempt.Id,Attempt=previousAttempt.Attempt+1};
                SmsSendService sender=new(apiSettingsProvider,apiSettingsHttpClient,smsLogStore){Clock=AutomaticClock};
                SmsSendPlan send=await sender.PlanAsync([outgoing],token);
                if(send.ToSend.Count==0)
                {await paymentQueue.CompleteAsync(database,scope,lease,"Unknown","Önceki gönderimle çakışma var; teslimat raporu kontrol edilmelidir.",token);continue;}
                if(!await ValidateReceiptMessageAsync(outgoing,token))
                {await paymentQueue.CompleteAsync(database,scope,lease,"Waiting","Ödeme ya da carinin kayıtlı telefonu değişti; güncel kayıt tekrar kontrol edilecek.",token);continue;}
                if(!await paymentQueue.BeginSendingAsync(database,scope,lease,token))continue;
                planned++;
                sending=true;
                SmsSendSummary summary=await sender.SendAsync(send.ToSend,[],null,token,
                    ()=>!IsDisposed&&connectedDatabase==database&&!apiTestInProgress&&AutomaticSmsPlanner.InWindow(plan,AutomaticClock()),()=>"Ödeme gönderimi durduruldu.",ValidateReceiptMessageAsync);
                var result=summary.Entries.LastOrDefault();
                string status=result?.Status switch{SmsLogStatus.Sent=>"Sent",SmsLogStatus.Failed=>"Failed",SmsLogStatus.NotSent=>"Waiting",_=>"Unknown"};
                await paymentQueue.CompleteAsync(database,scope,lease,status,result?.Detail??"Gönderim sonucu teyit edilemedi.",CancellationToken.None);
                sent+=summary.ConfirmedSent;deliveryPending+=summary.DeliveryPending;failed+=summary.Failed;uncertain+=summary.Unknown;notSent+=summary.NotSent;
                attempts.AddRange(summary.Entries.Select(e=>e.Id));
                history=new SmsLogReadResult(history.Entries.Concat(summary.Entries).ToArray(),history.UnreadableCount);
            }
            catch(Exception e) when(e is SqlException or IOException or InvalidOperationException or ArgumentException or OperationCanceledException or System.Security.Cryptography.CryptographicException)
            {
                string detail=sending?"Gönderim sonucu teyit edilemedi. Otomatik tekrar yapılmaz; teslimat raporunu kontrol edin.":
                    e is ArgumentException or InvalidDataException ? e.Message : "Ödeme/telefon doğrulaması tamamlanamadı; tekrar kontrol edilecek.";
                try{await paymentQueue.CompleteAsync(database,scope,lease,sending?"Unknown":"Waiting",detail,CancellationToken.None);}catch(SqlException){}
                if(token.IsCancellationRequested)break;
                if(sending)uncertain++;
                waiting++;
            }
        }
        if(worked)await reminderRuns.SaveAsync(new(started,AutomaticClock(),AutomaticSmsPlanner.WindowText(plan),
            token.IsCancellationRequested?"Kontrol durduruldu":"Kontrol tamamlandı",planned,sent,failed,uncertain,notSent,
            $"İşlenen ödeme fişi: {processed} · Telefon/fiş doğrulaması bekleyen: {waiting} · Yeniden SMS gönderilmeden geçmiş sonuçlar korunur.",
            Scanned:processed,Excluded:Math.Max(0,processed-planned),PlanName:plan.Name,PlanId:plan.Id){Pending=deliveryPending,AttemptIds=attempts.ToArray(),AttemptsTracked=planned==0||attempts.Count>0});
        PaymentQueueStatus state=await paymentQueue.ReadStatusAsync(database,scope,token);
        SetReminderStatus($"Ödeme teşekkürü: {state.Sent} servis tarafından kabul edildi · {state.Waiting} kayıt/doğrulama bekliyor · {state.Review} servis sonucu kontrol edilmeli. Teslimat sonucu Netgsm raporundan izlenir."
            +(state.Detail.Length>0 ? Environment.NewLine+state.Detail : ""));
        return worked;
    }
}
