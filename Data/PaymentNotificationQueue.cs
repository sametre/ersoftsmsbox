using Microsoft.Data.SqlClient;
using System.Data;

namespace ERSoftSMSBox.Data;

internal sealed record PaymentLease(Guid PaymentId,Guid Token);
internal sealed record PaymentQueueStatus(int Sent,int Waiting,int Review,string Detail);

internal sealed partial class PaymentNotificationQueue
{
    internal async Task<PaymentQueueStatus> ReadStatusAsync(DatabaseSettings settings,string scope,CancellationToken token)
    {
        await using var connection=await Open(settings,token);
        using SqlCommand command=new("""
            SELECT COALESCE(SUM(CASE WHEN Status=N'Sent' THEN 1 ELSE 0 END),0),
                COALESCE(SUM(CASE WHEN Status IN(N'Pending',N'Waiting',N'Preparing',N'Sending') THEN 1 ELSE 0 END),0),
                COALESCE(SUM(CASE WHEN Status IN(N'Failed',N'Unknown') THEN 1 ELSE 0 END),0),
                COALESCE((SELECT TOP(1) Detail FROM app.PaymentNotification WHERE SourceScope=@Scope
                    AND Status IN(N'Waiting',N'Failed',N'Unknown') ORDER BY NextAttemptUtc DESC),N'')
            FROM app.PaymentNotification WHERE SourceScope=@Scope;
            """,connection){CommandTimeout=15};
        command.Parameters.Add("@Scope",SqlDbType.Char,64).Value=scope;
        await using var reader=await command.ExecuteReaderAsync(token);await reader.ReadAsync(token);
        return new(reader.GetInt32(0),reader.GetInt32(1),reader.GetInt32(2),reader.GetString(3));
    }
    private static async Task<SqlConnection> Open(DatabaseSettings settings,CancellationToken token)
    {
        if(!ErSoftDatabaseSetup.IsTarget(settings.Database))throw new ArgumentException("ERSoftSMS bağlantısı gerekir.");
        SqlConnection connection=new(settings.CreateConnectionString());
        try {await connection.OpenAsync(token).ConfigureAwait(false);return connection;}catch{await connection.DisposeAsync();throw;}
    }
    internal async Task EnqueueAsync(DatabaseSettings settings,string scope,DateTime since,CancellationToken token)
    {
        await using var connection=await Open(settings,token);
        using SqlCommand command=new("""
            SET XACT_ABORT ON; BEGIN TRANSACTION;
            DECLARE @lock int;
            EXEC @lock=sys.sp_getapplock @Resource=@Scope,@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=0;
            IF @lock>=0
            BEGIN
                INSERT app.PaymentNotification(SourceScope,PaymentHeaderID,EligibilityVersion)
                SELECT TOP(500) @Scope,h.PaymentHeaderID,2 FROM dbo.trPaymentHeader h
                WHERE h.CurrAccTypeCode=4 AND h.CreatedDate>=@Since
                    AND NOT EXISTS(SELECT 1 FROM app.PaymentNotification q WHERE q.SourceScope=@Scope AND q.PaymentHeaderID=h.PaymentHeaderID)
                ORDER BY h.CreatedDate,h.PaymentHeaderID;
                UPDATE app.PaymentNotification SET Status=N'Unknown',CompletedAtUtc=SYSUTCDATETIME(),
                    Detail=N'Gönderim sırasında bağlantı kesildi; tekrar göndermeden önce teslimat raporunu doğrulayın.'
                WHERE SourceScope=@Scope AND Status=N'Sending' AND LeaseUntilUtc<SYSUTCDATETIME();
            END;
            COMMIT TRANSACTION;
            """,connection){CommandTimeout=30};
        command.Parameters.Add("@Scope",SqlDbType.Char,64).Value=scope;
        command.Parameters.Add("@Since",SqlDbType.DateTime).Value=since;
        await command.ExecuteNonQueryAsync(token);
    }
    internal async Task<PaymentLease?> ClaimAsync(DatabaseSettings settings,string scope,CancellationToken token)
    {
        await using var connection=await Open(settings,token);
        Guid lease=Guid.NewGuid();
        using SqlCommand command=new("""
            ;WITH NextPayment AS(
                SELECT TOP(1) * FROM app.PaymentNotification WITH(UPDLOCK,READPAST,ROWLOCK)
                WHERE SourceScope=@Scope AND NextAttemptUtc<=SYSUTCDATETIME()
                    AND (Status IN(N'Pending',N'Waiting') OR Status=N'Preparing' AND LeaseUntilUtc<SYSUTCDATETIME())
                ORDER BY NextAttemptUtc,CreatedAtUtc,PaymentHeaderID
            ) UPDATE NextPayment SET Status=N'Preparing',LeaseToken=@Lease,LeaseUntilUtc=DATEADD(minute,2,SYSUTCDATETIME()),AttemptCount=AttemptCount+1
                OUTPUT inserted.PaymentHeaderID;
            """,connection){CommandTimeout=15};
        command.Parameters.Add("@Scope",SqlDbType.Char,64).Value=scope;command.Parameters.AddWithValue("@Lease",lease);
        object? value=await command.ExecuteScalarAsync(token);
        return value is Guid id ? new(id,lease) : null;
    }
    internal async Task<bool> BeginSendingAsync(DatabaseSettings settings,string scope,PaymentLease lease,CancellationToken token)
    {
        await using var connection=await Open(settings,token);
        using SqlCommand command=new("""
            UPDATE app.PaymentNotification SET Status=N'Sending',LeaseUntilUtc=DATEADD(minute,2,SYSUTCDATETIME())
            WHERE SourceScope=@Scope AND PaymentHeaderID=@Payment AND LeaseToken=@Lease AND Status=N'Preparing' AND LeaseUntilUtc>SYSUTCDATETIME();
            """,connection);
        Bind(command,scope,lease);
        return await command.ExecuteNonQueryAsync(token)==1;
    }
    internal async Task CompleteAsync(DatabaseSettings settings,string scope,PaymentLease lease,string status,string detail,CancellationToken token)
    {
        if(status is not ("Sent" or "Failed" or "Unknown" or "Ignored" or "Waiting"))throw new ArgumentException("Geçersiz kuyruk sonucu.");
        await using var connection=await Open(settings,token);
        using SqlCommand command=new("""
            UPDATE app.PaymentNotification SET Status=@Status,Detail=@Detail,LeaseUntilUtc=NULL,LeaseToken=NULL,
                NextAttemptUtc=DATEADD(minute,1,SYSUTCDATETIME()),
                CompletedAtUtc=CASE WHEN @Status=N'Waiting' THEN NULL ELSE SYSUTCDATETIME() END
            WHERE SourceScope=@Scope AND PaymentHeaderID=@Payment AND LeaseToken=@Lease AND Status IN(N'Preparing',N'Sending');
            """,connection){CommandTimeout=15};
        Bind(command,scope,lease);command.Parameters.AddWithValue("@Status",status);
        command.Parameters.Add("@Detail",SqlDbType.NVarChar,1000).Value=detail.Length<=1000 ? detail : detail[..1000];
        await command.ExecuteNonQueryAsync(token);
    }
    private static void Bind(SqlCommand command,string scope,PaymentLease lease)
    {
        command.Parameters.Add("@Scope",SqlDbType.Char,64).Value=scope;command.Parameters.AddWithValue("@Payment",lease.PaymentId);
        command.Parameters.AddWithValue("@Lease",lease.Token);
    }
}
