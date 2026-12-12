using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

internal sealed class NetGsmDeliverySync(NetGsmProvider provider,HttpClient http,SmsLogStore logs)
{
    internal async Task<int> RefreshAsync(DateTime now,CancellationToken token)
    {
        SmsProviderDraft settings=await provider.LoadAsync(token).ConfigureAwait(false);
        if(!settings.IsActive)return 0;
        var history=await logs.ReadAsync(now.AddDays(-90),null,token).ConfigureAwait(false);
        if(history.UnreadableCount>0)throw new InvalidDataException("Teslimat geçmişi okunamadı; kayıtları korumak için Netgsm eşitlemesi durduruldu.");
        var candidates=history.Entries.Where(entry=>entry.IsNetGsmSms&&entry.ProviderMessageId.Length>0
            &&NetGsmClient.ReadMessageId("ID: "+entry.ProviderMessageId).Length>0
            &&entry.Status is SmsLogStatus.Sent or SmsLogStatus.Unknown
            &&(!entry.DeliveryCheckedAt.HasValue||entry.DeliveryCheckedAt<=now.AddMinutes(-1))
            &&entry.DeliveryState is not (SmsDeliveryState.Delivered or SmsDeliveryState.NotDelivered))
            .OrderBy(entry=>entry.DeliveryCheckedAt??DateTime.MinValue).ThenByDescending(entry=>entry.Time).ToArray();
        int batches=0,changed=0;
        foreach(var day in candidates.GroupBy(entry=>entry.Time.Date))
        foreach(var entries in day.Chunk(100))
        {
            if(batches++>=4)return changed;
            token.ThrowIfCancellationRequested();
            string[] jobs=entries.Select(entry=>entry.ProviderMessageId).Distinct(StringComparer.Ordinal).ToArray();
            List<NetGsmDeliveryReport> reports=[];
            bool complete=false;
            for(int page=0;page<20;page++)
            {
                var result=await provider.CreateClient(http).ReadReportPageAsync(settings,jobs,day.Key,page,token).ConfigureAwait(false);
                reports.AddRange(result.Reports);
                if(entries.All(entry=>reports.Any(report=>report.JobId==entry.ProviderMessageId&&report.Phone==SmsDraftService.NormalizePhone(entry.Phone))))
                {complete=true;break;}
                if(result.Count<100){complete=true;break;}
            }
            if(!complete)throw new InvalidDataException("Netgsm rapor sayfası sınırına ulaşıldı; tamamlanmamış sonuçlar uygulanmadı.");
            var fresh=await logs.ReadAsync(day.Key,day.Key,token).ConfigureAwait(false);
            var current=fresh.Entries.ToDictionary(entry=>entry.Id);
            List<SmsLogEntry> updates=[];
            foreach(var snapshot in entries)
            {
                if(!current.TryGetValue(snapshot.Id,out var entry)||entry.DeliveryState is SmsDeliveryState.Delivered or SmsDeliveryState.NotDelivered)continue;
                string? phone=SmsDraftService.NormalizePhone(entry.Phone);
                var matches=reports.Where(report=>report.JobId==entry.ProviderMessageId&&report.Phone==phone).ToArray();
                bool conflict=matches.Any(report=>report.State==SmsDeliveryState.Delivered)&&matches.Any(report=>report.State==SmsDeliveryState.NotDelivered);
                var report=conflict?null:matches.OrderByDescending(report=>report.State==SmsDeliveryState.Delivered?2:report.State==SmsDeliveryState.NotDelivered?1:0).FirstOrDefault();
                var updated=entry with{DeliveryCheckedAt=now};
                if(report is not null)
                {
                    updated=updated with{Status=SmsLogStatus.Sent,DeliveryState=report.State,DeliveredAt=report.DeliveredAt,
                        DeliveryFailureCode=report.FailureCode,Retryable=false};
                    if(updated.DeliveryState!=entry.DeliveryState)changed++;
                }
                updates.Add(updated);
            }
            await logs.AppendAsync(updates,token).ConfigureAwait(false);
        }
        return changed;
    }
}
