namespace ERSoftSMSBox.Messaging;

internal sealed record ReportDateRange(DateTime? From,DateTime? To)
{
    internal bool Includes(DateTime time)=>(From is null||time.Date>=From.Value.Date)&&(To is null||time.Date<=To.Value.Date);
    internal void Validate(){if(From?.Date>To?.Date)throw new ArgumentException("Başlangıç tarihi bitiş tarihinden sonra olamaz.");}
    public override string ToString()=>$"{(From.HasValue?From.Value.ToString("dd.MM.yyyy"):"İlk kayıt")} – {(To.HasValue?To.Value.ToString("dd.MM.yyyy"):"Son kayıt")}";
}

internal static class AutomaticRunReport
{
    internal static IReadOnlyList<ReminderRun> Reconcile(IReadOnlyList<ReminderRun> runs,IReadOnlyList<SmsLogEntry> history)
    {
        var threads=SmsHistory.Threads(history);var resultById=new Dictionary<Guid,SmsLogEntry>();
        var entries=history.ToDictionary(e=>e.Id);var byRoot=threads.ToDictionary(t=>t.Original.Id,t=>t.Result);
        foreach(var entry in history)
        {
            var root=entry;HashSet<Guid> visited=[];
            while(root.RetryOf is {} parent&&entries.TryGetValue(parent,out var previous)&&visited.Add(root.Id))root=previous;
            resultById[entry.Id]=byRoot.GetValueOrDefault(root.Id)??entry;
        }
        return runs.Select(run=>
        {
            var ids=(run.AttemptIds??[]).ToHashSet();
            var matching=history.Where(e=>run.AttemptsTracked||ids.Count>0 ? ids.Contains(e.Id) : AutomaticSmsPlanner.IsAutomatic(e.Source)&&e.Time>=run.Started&&e.Time<=run.Finished
                &&(run.PlanId.HasValue?e.PlanId==run.PlanId:e.Source=="AutomaticDue")).ToArray();
            var outcomes=matching.Select(e=>resultById.GetValueOrDefault(e.Id)??e).DistinctBy(e=>e.Id).ToArray();
            if(outcomes.Length==0)return run with{PlanName=string.IsNullOrWhiteSpace(run.PlanName)?"Günlük taksit hatırlatması":run.PlanName,
                Detail=run.Detail+(run.Sent+run.Failed+run.Unknown+run.NotSent>0?" · Bu geçmiş özetin SMS kayıtları bulunamadı; kaydedilmiş sayılar gösteriliyor.":"")};
            int notSent=outcomes.Count(e=>e.Status==SmsLogStatus.NotSent)+Math.Max(0,run.Eligible-outcomes.Length);
            int sent=outcomes.Count(e=>e.ReportStatus==SmsLogStatus.Sent),failed=outcomes.Count(e=>e.ReportStatus==SmsLogStatus.Failed),
                pending=outcomes.Count(e=>e.ReportStatus==SmsLogStatus.Pending),unknown=outcomes.Count(e=>e.ReportStatus==SmsLogStatus.Unknown);
            string original=run.OriginalDetail.Length>0?run.OriginalDetail:run.Detail;
            string status=run.Status.Contains("durdur",StringComparison.OrdinalIgnoreCase)?run.Status
                :outcomes.Any(e=>e.ReportStatus==SmsLogStatus.Unknown)?"Sonuç teyidi bekliyor"
                :outcomes.Any(e=>e.ReportStatus==SmsLogStatus.Failed)?"Hatalı gönderim var"
                :outcomes.Any(e=>e.ReportStatus==SmsLogStatus.Pending)?"Netgsm teslimat raporu bekleniyor"
                :notSent>0?"Gönderim eksik":"Gönderim tamamlandı";
            return run with{Status=status,Sent=sent,Failed=failed,Pending=pending,Unknown=unknown,NotSent=notSent,OriginalDetail=original,
                PlanName=string.IsNullOrWhiteSpace(run.PlanName)?"Günlük taksit hatırlatması":run.PlanName,
                Detail=$"Güncel SMS kayıtları: {sent} gönderildi · {pending} teslimat bekliyor · {failed} başarısız · {unknown} belirsiz · {notSent} gönderilmedi. İlk çalışma özeti: "+original};
        }).OrderByDescending(r=>r.Started).ToArray();
    }
}
