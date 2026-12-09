using System.Data;
using Microsoft.Data.SqlClient;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Data;

internal sealed partial class ErSoftRepository
{
    internal async Task<SmsRecipient?> ReadPaymentContactAsync(DatabaseSettings settings,string customer,CancellationToken token)
    {
        await using var connection=await OpenAsync(settings,token);
        using SqlCommand command=Command(connection,"""
            SELECT TOP(1) c.CurrAccCode,c.FullName,c.OfficeCode,COALESCE(o.OfficeDescription,c.OfficeCode),p.NormalizedPhone,
                f.Debt,CONVERT(bit,CASE WHEN f.BalanceVerified=1 AND f.RefreshedAtUtc>=DATEADD(minute,-15,SYSUTCDATETIME()) THEN 1 ELSE 0 END),f.RefreshedAtUtc
            FROM app.Customer c JOIN app.CustomerCommunication p ON p.CompanyCode=c.CompanyCode AND p.CurrAccCode=c.CurrAccCode
            LEFT JOIN app.Office o ON o.CompanyCode=c.CompanyCode AND o.OfficeCode=c.OfficeCode AND o.IsPresent=1
            LEFT JOIN app.CustomerFinance f ON f.CurrAccCode=c.CurrAccCode
            WHERE c.IsPresent=1 AND c.CurrAccCode=@Customer AND p.IsPresent=1 AND p.IsBlocked=0 AND p.TypeIsBlocked=0
                AND (p.SourceCanSendSMS=1 OR p.CommunicationTypeCode IN(N'6',N'7',N'8')) AND p.NormalizedPhone IS NOT NULL
                AND (p.ConfirmationRequired=0 OR p.IsConfirmed=1)
                AND NOT EXISTS(SELECT 1 FROM app.CustomerCommunication shared JOIN app.Customer other
                    ON other.CompanyCode=shared.CompanyCode AND other.CurrAccCode=shared.CurrAccCode AND other.IsPresent=1
                    WHERE shared.NormalizedPhone=p.NormalizedPhone AND shared.CurrAccCode<>p.CurrAccCode AND shared.IsPresent=1 AND shared.IsBlocked=0)
                AND EXISTS(SELECT 1 FROM app.SynchronizationRun r WHERE r.Status=N'Succeeded' AND r.CompletedAt>=DATEADD(minute,-5,SYSUTCDATETIME())
                    AND r.RunID=(SELECT MAX(RunID) FROM app.SynchronizationRun WHERE Status IN(N'Succeeded',N'Failed')))
            ORDER BY p.DefaultRank,p.SourceUpdatedAt DESC,p.CommunicationID;
            """);
        command.Parameters.Add("@Customer",SqlDbType.NVarChar,30).Value=customer;
        await using var reader=await command.ExecuteReaderAsync(token);
        if(!await reader.ReadAsync(token))return null;
        return new(reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),reader.GetString(4),
            reader.IsDBNull(5)?0:reader.GetDecimal(5),null,BalanceVerified:!reader.IsDBNull(6)&&reader.GetBoolean(6),
            FinanceUpdatedAt:reader.IsDBNull(7)?null:reader.GetDateTime(7));
    }

    internal async Task<(decimal? Amount,string Currency)> ReadCurrentOverdueAsync(DatabaseSettings settings,string customer,CancellationToken token)
    {
        await using var connection=await OpenAsync(settings,token);
        string ctes=InstallmentSql.Ctes().Replace("h.CurrAccTypeCode=4 AND h.IsCompleted=1","h.CurrAccTypeCode=4 AND h.IsCompleted=1 AND h.CurrAccCode=@Customer",StringComparison.Ordinal);
        using SqlCommand command=Command(connection,"WITH "+ctes+" SELECT OverdueAmount,CurrencyCode FROM OverdueSummary WHERE CurrAccCode=@Customer;");
        command.Parameters.Add("@Customer",SqlDbType.NVarChar,30).Value=customer;
        await using var reader=await command.ExecuteReaderAsync(token);
        if(!await reader.ReadAsync(token))return(0,"");
        return(reader.IsDBNull(0)?null:reader.GetDecimal(0),reader.IsDBNull(1)?"":reader.GetString(1));
    }
    internal async Task<bool> CurrentCaseMatchesAsync(DatabaseSettings settings,string customer,string category,CancellationToken token)
    {
        if(category is not ("LegalOverdue" or "ExecutionOverdue"))return true;
        await using var connection=await OpenAsync(settings,token);
        using SqlCommand command=Command(connection,"SELECT CASE WHEN CaseInfoVerified=1 AND "+(category=="LegalOverdue"?"IsLegalFollowUp":"IsExecution")+"=1 THEN 1 ELSE 0 END FROM dbo.vCurrentCollectionState WHERE CurrAccCode=@Customer");
        command.Parameters.Add("@Customer",SqlDbType.NVarChar,30).Value=customer;
        return await command.ExecuteScalarAsync(token) is int allowed&&allowed==1;
    }
}
