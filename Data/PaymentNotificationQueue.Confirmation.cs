using System.Data;
using Microsoft.Data.SqlClient;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Data;

internal sealed partial class PaymentNotificationQueue
{
    internal async Task ReconcileConfirmedAsync(DatabaseSettings settings,string scope,IReadOnlyList<SmsLogEntry> entries,CancellationToken token)
    {
        var known=SmsHistory.Threads(entries).Select(t=>t.Result).Where(e=>e.Status==SmsLogStatus.Sent&&e.Scope==scope&&e.PaymentEventId.Length>0).ToArray();
        if(known.Length==0)return;
        await using var connection=await Open(settings,token);
        HashSet<Guid> pending=[];
        using(var select=new SqlCommand("SELECT PaymentHeaderID FROM app.PaymentNotification WHERE SourceScope=@Scope AND Status IN(N'Failed',N'Unknown');",connection))
        {
            select.Parameters.Add("@Scope",SqlDbType.Char,64).Value=scope;
            await using var reader=await select.ExecuteReaderAsync(token);
            while(await reader.ReadAsync(token))pending.Add(reader.GetGuid(0));
        }
        using DataTable table=new();table.Columns.Add("PaymentHeaderID",typeof(Guid));table.Columns.Add("Detail",typeof(string));
        HashSet<Guid> added=[];
        foreach(var entry in known)
        {
            int separator=entry.PaymentEventId.LastIndexOf(':');
            if(separator<0||!Guid.TryParseExact(entry.PaymentEventId[(separator+1)..],"N",out Guid id)||!pending.Contains(id)||!added.Add(id))continue;
            string detail="Gönderim geçmişindeki onay ile eşitlendi. "+entry.Detail;
            table.Rows.Add(id,detail.Length>1000?detail[..1000]:detail);
        }
        if(table.Rows.Count==0)return;
        using(var create=new SqlCommand("CREATE TABLE #Confirmed(PaymentHeaderID uniqueidentifier NOT NULL PRIMARY KEY,Detail nvarchar(1000) NOT NULL);",connection))
            await create.ExecuteNonQueryAsync(token);
        using(var copy=new SqlBulkCopy(connection){DestinationTableName="#Confirmed",BulkCopyTimeout=15})
            await copy.WriteToServerAsync(table,token);
        using var update=new SqlCommand("""
            UPDATE q SET Status=N'Sent',Detail=c.Detail,CompletedAtUtc=SYSUTCDATETIME(),LeaseToken=NULL,LeaseUntilUtc=NULL
            FROM app.PaymentNotification q JOIN #Confirmed c ON c.PaymentHeaderID=q.PaymentHeaderID
            WHERE q.SourceScope=@Scope AND q.Status IN(N'Failed',N'Unknown');
            """,connection);
        update.Parameters.Add("@Scope",SqlDbType.Char,64).Value=scope;await update.ExecuteNonQueryAsync(token);
    }
}
