using System.Data;
using Microsoft.Data.SqlClient;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Data;

internal sealed record PaymentContactResolution(SmsRecipient? Contact,string Reason);

internal sealed partial class ErSoftRepository
{
    internal async Task<SmsRecipient?> ReadPaymentContactAsync(DatabaseSettings settings,string customer,CancellationToken token)
        =>(await ResolvePaymentContactAsync(settings,customer,token)).Contact;

    internal async Task<PaymentContactResolution> ResolvePaymentContactAsync(DatabaseSettings settings,string customer,CancellationToken token)
    {
        await using var connection=await OpenAsync(settings,token);
        using SqlCommand command=Command(connection,"""
            SELECT (SELECT COUNT(*) FROM app.Customer WHERE IsPresent=1 AND CurrAccCode=@Customer),
                CASE WHEN EXISTS(SELECT 1 FROM app.SynchronizationRun r WHERE r.Status=N'Succeeded' AND r.CompletedAt>=DATEADD(minute,-5,SYSUTCDATETIME())
                    AND r.RunID=(SELECT MAX(RunID) FROM app.SynchronizationRun WHERE Status IN(N'Succeeded',N'Failed'))) THEN 1 ELSE 0 END;
            SELECT c.CurrAccCode,c.FullName,c.OfficeCode,COALESCE(o.OfficeDescription,c.OfficeCode),p.NormalizedPhone,
                f.Debt,CONVERT(bit,CASE WHEN f.BalanceVerified=1 AND f.RefreshedAtUtc>=DATEADD(minute,-15,SYSUTCDATETIME()) THEN 1 ELSE 0 END),f.RefreshedAtUtc,
                p.CommunicationID,p.IsBlocked,p.TypeIsBlocked,p.SourceCanSendSMS,p.CommunicationTypeCode,p.ConfirmationRequired,p.IsConfirmed
            FROM app.Customer c LEFT JOIN app.CustomerCommunication p ON p.CompanyCode=c.CompanyCode AND p.CurrAccCode=c.CurrAccCode
                AND p.CurrAccTypeCode=c.CurrAccTypeCode AND p.IsPresent=1
            LEFT JOIN app.Office o ON o.CompanyCode=c.CompanyCode AND o.OfficeCode=c.OfficeCode AND o.IsPresent=1
            LEFT JOIN app.CustomerFinance f ON f.CurrAccCode=c.CurrAccCode
            WHERE c.IsPresent=1 AND c.CurrAccCode=@Customer
            ORDER BY p.DefaultRank,p.SourceUpdatedAt DESC,p.CommunicationID;
            """);
        command.Parameters.Add("@Customer",SqlDbType.NVarChar,30).Value=customer;
        await using var reader=await command.ExecuteReaderAsync(token);
        await reader.ReadAsync(token);
        if(reader.GetInt32(1)!=1)return new(null,"Müşteri/telefon aktarımı güncel değil veya son aktarım başarısız. EVDUNYASI bağlantısı ve veri yenilemesi bekleniyor.");
        int customers=reader.GetInt32(0);
        if(customers==0)return new(null,"Ödeme fişindeki cari kodu ERSoftSMS müşteri aktarımında henüz bulunamadı.");
        if(customers>1)return new(null,"Aynı cari kodu birden fazla şirket kaydında bulundu; ödeme müşterisi tekil olarak eşleştirilemedi.");
        await reader.NextResultAsync(token);
        HashSet<string> reasons=[];
        while(await reader.ReadAsync(token))
        {
            if(reader.IsDBNull(8)){reasons.Add("Carinin kendisine ait telefon kaydı yok; kişi, kefil ve alt cari kayıtları kullanılmaz.");continue;}
            string? phone=reader.IsDBNull(4)?null:SmsDraftService.NormalizePhone(reader.GetString(4));
            if(phone is null){reasons.Add("Carinin kayıtlı telefonu geçerli bir Türkiye GSM numarası değil.");continue;}
            if(reader.GetBoolean(9)){reasons.Add("Carinin telefon kaydı Nebim'de engelli (iletişim IsBlocked).");continue;}
            if(reader.GetBoolean(10)){reasons.Add("Telefonun iletişim türü Nebim'de engelli (tür IsBlocked).");continue;}
            if(!reader.GetBoolean(11)&&reader.GetString(12) is not ("6" or "7" or "8"))
            {reasons.Add("Kayıtlı iletişim türü SMS/GSM gönderimine uygun değil.");continue;}
            if(reader.GetBoolean(13)&&!reader.GetBoolean(14)){reasons.Add("Telefon türü doğrulama gerektiriyor; kayıt Nebim'de henüz doğrulanmamış (IsConfirmed).");continue;}
            return new(new SmsRecipient(reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),phone,
                reader.IsDBNull(5)?0:reader.GetDecimal(5),null,BalanceVerified:reader.GetBoolean(6),
                FinanceUpdatedAt:reader.IsDBNull(7)?null:reader.GetDateTime(7)),"");
        }
        return new(null,string.Join(" ",reasons));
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
