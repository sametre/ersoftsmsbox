using System.Globalization;
using System.Text.Json;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Integrations;

internal sealed record NetGsmDeliveryReport(string JobId,string Phone,SmsDeliveryState State,DateTimeOffset? DeliveredAt,string FailureCode);
internal sealed record NetGsmReportPage(IReadOnlyList<NetGsmDeliveryReport> Reports,int Count);

public sealed partial class NetGsmClient
{
    internal async Task<NetGsmReportPage> ReadReportPageAsync(SmsProviderDraft settings,IReadOnlyList<string> jobs,DateTime day,int page,CancellationToken token)
    {
        Validate(settings,requireSender:false);
        if(jobs.Count is <1 or >100 || jobs.Any(id=>!IsTaskId(id)) || page<0)throw new ArgumentException("Geçerli Netgsm mesaj numaralarını seçin.");
        DateTime date=DateTime.SpecifyKind(day.Date,DateTimeKind.Unspecified);
        string start=new DateTimeOffset(date,TimeSpan.FromHours(3)).ToString("o",CultureInfo.InvariantCulture);
        string stop=new DateTimeOffset(date.AddDays(1).AddMinutes(-1),TimeSpan.FromHours(3)).ToString("o",CultureInfo.InvariantCulture);
        string url="https://ext-api.netgsm.com.tr/sms/v3/report?jobIds="+Uri.EscapeDataString(string.Join(',',jobs))
            +"&startAt="+Uri.EscapeDataString(start)+"&stopAt="+Uri.EscapeDataString(stop)+"&page="+page.ToString(CultureInfo.InvariantCulture);
        using JsonDocument document=await RequestAsync(settings,()=>new(HttpMethod.Get,url),false,token).ConfigureAwait(false);
        JsonElement root=document.RootElement;
        if(!root.TryGetProperty("reports",out var rows)||rows.ValueKind!=JsonValueKind.Array
            ||!root.TryGetProperty("count",out var count)||count.ValueKind!=JsonValueKind.Number||!count.TryGetInt32(out int total)||total!=rows.GetArrayLength()||total is <0 or >100)
            throw new InvalidDataException("Netgsm teslimat raporu beklenen biçimde değil; kayıtlı sonuçlar değiştirilmedi.");
        List<NetGsmDeliveryReport> reports=[];
        foreach(JsonElement row in rows.EnumerateArray())
        {
            string Text(string name)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()!:"";
            string job=Text("jobId"),phone=SmsDraftService.NormalizePhone(Text("number"))??"";
            SmsDeliveryState state=Text("status") switch{"PENDING"=>SmsDeliveryState.Pending,"DELIVERED"=>SmsDeliveryState.Delivered,"NOT_DELIVERED"=>SmsDeliveryState.NotDelivered,_=>SmsDeliveryState.NotTracked};
            if(!jobs.Contains(job,StringComparer.Ordinal)||phone.Length==0||state==SmsDeliveryState.NotTracked)continue;
            DateTimeOffset? delivered=DateTimeOffset.TryParse(Text("deliveredAt"),CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)?time:null;
            string failure=Text("failReason");
            if(failure.Length>80||failure.Any(character=>!(char.IsAsciiLetterUpper(character)||character=='_')))failure="UNKNOWN";
            reports.Add(new(job,phone,state,delivered,failure));
        }
        return new(reports,total);
    }
}
