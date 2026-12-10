using System.Data;
using Microsoft.Data.SqlClient;

namespace ERSoftSMSBox.Data;

internal sealed record PaymentTrackingRow(Guid PaymentId,DateTime Date,string CustomerCode,string Document,string PaymentTypes,
    string State,string Detail,int Attempts,DateTime? ProcessedUtc,string OfficeCode="");

internal sealed partial class PaymentNotificationQueue
{
    internal async Task<IReadOnlyList<PaymentTrackingRow>> ReadRecentAsync(DatabaseSettings settings,string scope,DateTime? from,DateTime? to,string search,
        bool enabled,DateTime? since,CancellationToken token)
    {
        if(from?.Date>to?.Date||search.Length>100)throw new ArgumentException("Tarih ve arama alanlarını kontrol edin.");
        await using var connection=await Open(settings,token);
        using SqlCommand command=new("""
            WITH Recent AS(
                SELECT h.* FROM dbo.trPaymentHeader h
                WHERE h.CurrAccTypeCode=4 AND (@From IS NULL OR h.DocumentDate>=@From) AND (@To IS NULL OR h.DocumentDate<@To)
                    AND (@Search=N'' OR CHARINDEX(@Search,CONCAT(h.CurrAccCode,N' ',h.PaymentNumber,N' ',h.DocumentNumber))>0)
            )
            SELECT h.PaymentHeaderID,h.DocumentDate,h.DocumentTime,h.CurrAccCode,
                COALESCE(NULLIF(h.DocumentNumber,N''),h.PaymentNumber),h.IsCompleted,h.CreatedDate,
                q.Status,q.Detail,COALESCE(q.AttemptCount,0),q.CompletedAtUtc,
                STUFF((SELECT DISTINCT N', '+COALESCE(d.PaymentTypeDescription,CONVERT(nvarchar(10),l.PaymentTypeCode))
                    FROM dbo.trPaymentLine l LEFT JOIN dbo.bsPaymentTypeDesc d ON d.PaymentTypeCode=l.PaymentTypeCode AND d.LangCode=N'TR'
                    WHERE l.PaymentHeaderID=h.PaymentHeaderID FOR XML PATH(''),TYPE).value('.','nvarchar(max)'),1,2,N''),h.OfficeCode
            FROM Recent h LEFT JOIN app.PaymentNotification q ON q.PaymentHeaderID=h.PaymentHeaderID AND q.SourceScope=@Scope
            ORDER BY h.CreatedDate DESC,h.PaymentHeaderID OPTION(RECOMPILE);
            """,connection){CommandTimeout=45};
        command.Parameters.Add("@Scope",SqlDbType.Char,64).Value=scope;
        command.Parameters.Add("@From",SqlDbType.Date).Value=from.HasValue?from.Value.Date:DBNull.Value;command.Parameters.Add("@To",SqlDbType.Date).Value=to.HasValue?to.Value.Date.AddDays(1):DBNull.Value;
        command.Parameters.Add("@Search",SqlDbType.NVarChar,100).Value=search.Trim();
        List<PaymentTrackingRow> rows=[];await using var reader=await command.ExecuteReaderAsync(token);
        while(await reader.ReadAsync(token))
        {
            string status=reader.IsDBNull(7)?"":reader.GetString(7),detail=reader.IsDBNull(8)?"":reader.GetString(8);
            if(status.Length==0)detail=!enabled?"Ödeme sonrası teşekkür ayarlarda kapalı."
                :since is null?"Otomatik takip henüz başlamadı; bağlantı ve ayarları kontrol edin."
                :reader.GetDateTime(6)<since?"Bu fiş otomatik takip başlangıcından önce oluşturulmuş; geçmiş fişlere otomatik SMS gönderilmez."
                :!reader.GetBoolean(5)?"Fiş henüz tamamlanmamış; sonraki kontrolde tekrar değerlendirilecek."
                :"Henüz kuyruğa alınmadı. Programın güncel sürümünün, SQL bağlantısının ve SMS servisinin açık olduğunu kontrol edin.";
            string state=status switch{"Sent"=>"Servise iletildi","Failed"=>"Başarısız","Unknown"=>"Sonuç belirsiz","Ignored"=>"Kapsam dışı",
                "Waiting"=>"Bilgi bekliyor","Preparing"=>"Doğrulanıyor","Sending"=>"Gönderiliyor","Pending"=>"Kuyrukta",_=>"Takibe alınmadı"};
            rows.Add(new(reader.GetGuid(0),reader.GetDateTime(1).Date.Add(reader.GetTimeSpan(2)),reader.GetString(3),reader.GetString(4),
                reader.IsDBNull(11)?"Henüz ödeme satırı yok":reader.GetString(11),state,detail,reader.GetInt32(9),reader.IsDBNull(10)?null:reader.GetDateTime(10),reader.GetString(12)));
        }
        return rows;
    }
}
