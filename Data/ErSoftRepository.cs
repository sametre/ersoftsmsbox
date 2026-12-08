using System.Data;
using Microsoft.Data.SqlClient;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Data;

/// <summary>ERSoftSMS native tables and live EVDUNYASI financial views. No BBSoft SQL dependency.</summary>
internal sealed class ErSoftRepository(SmsLogStore logs)
{
    private static async Task<SqlConnection> OpenAsync(DatabaseSettings settings,CancellationToken token)
    {
        if(!ErSoftDatabaseSetup.IsTarget(settings.Database))
            throw new InvalidDataException("Veritabanı olarak ERSoftSMS seçin ve Veritabanını Otomatik Ayarla düğmesini kullanın.");
        SqlConnection connection=new(settings.CreateConnectionString());
        try { await connection.OpenAsync(token).ConfigureAwait(false); return connection; }
        catch { await connection.DisposeAsync().ConfigureAwait(false);throw; }
    }
    private static SqlCommand Command(SqlConnection connection,string sql)=>new(sql,connection){CommandTimeout=DatabaseSettings.QueryTimeoutSeconds};

    internal async Task<DateTime> ReadServerTimeAsync(DatabaseSettings settings,CancellationToken token)
    {
        await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,"SELECT CURRENT_TIMESTAMP");
        return (DateTime)(await command.ExecuteScalarAsync(token).ConfigureAwait(false))!;
    }
    internal async Task<BBSoftScreenSettings> ReadScreenSettingsAsync(DatabaseSettings settings,CancellationToken token)
    {
        await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,"""
            SELECT CASE WHEN OBJECT_ID(N'app.Customer',N'U') IS NOT NULL
              AND OBJECT_ID(N'app.vSmsRecipients',N'V') IS NOT NULL AND OBJECT_ID(N'app.usp_SyncFromEvDunyasi',N'P') IS NOT NULL
              AND OBJECT_ID(N'dbo.vOverdueCustomerSummary',N'V') IS NOT NULL THEN 1 ELSE 0 END;
            """);
        if((int)(await command.ExecuteScalarAsync(token).ConfigureAwait(false))! !=1)
            throw new InvalidDataException("ERSoftSMS kurulumu eksik. Veritabanını Otomatik Ayarla düğmesiyle kurulumu tamamlayın.");
        using SqlCommand identity=Command(connection,"""
            SELECT COUNT(*) FROM (SELECT CurrAccCode FROM app.Customer WHERE IsPresent=1
                GROUP BY CurrAccCode HAVING COUNT(DISTINCT CompanyCode)>1) x;
            """);
        if((int)(await identity.ExecuteScalarAsync(token).ConfigureAwait(false))! >0)
            throw new InvalidDataException("Aynı cari kodu birden fazla şirkette kullanılıyor. Şirket eşleştirmesi yapılmadan alıcılar birleştirilmez.");
        return new([],[],settings.Database,false);
    }
    internal async Task SynchronizeAsync(DatabaseSettings settings,CancellationToken token,bool force=false)
    {
        await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,"""
            IF @Force=1 OR NOT EXISTS(SELECT 1 FROM app.SynchronizationRun r WHERE r.Status=N'Succeeded'
                AND r.CompletedAt>=DATEADD(second,-45,SYSUTCDATETIME())
                AND r.RunID=(SELECT MAX(RunID) FROM app.SynchronizationRun WHERE Status IN(N'Succeeded',N'Failed')))
                EXEC app.usp_SyncFromEvDunyasi;
            """);
        command.Parameters.Add("@Force",SqlDbType.Bit).Value=force;
        try { await command.ExecuteNonQueryAsync(token).ConfigureAwait(false); }
        catch(SqlException e) when(e.Number==51001)
        {
            using SqlCommand fresh=Command(connection,"SELECT COUNT(*) FROM app.SynchronizationRun WHERE Status=N'Succeeded' AND CompletedAt>=DATEADD(minute,-5,SYSUTCDATETIME())");
            if((int)(await fresh.ExecuteScalarAsync(token).ConfigureAwait(false))! ==0) throw;
        }
    }

    internal async Task<IReadOnlyList<OfficeSummary>> ReadOfficesAsync(DatabaseSettings settings,CancellationToken token)
    {
        await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,"""
            WITH CurrencyRows AS (
                SELECT CurrAccBookID,CurrencyCode,COUNT_BIG(*) AS RowsCount,MIN(Debit) AS Debit,MIN(Credit) AS Credit
                FROM dbo.trCurrAccBookCurrency GROUP BY CurrAccBookID,CurrencyCode
            ), Balances AS (
                SELECT b.CompanyCode,b.CurrAccCode COLLATE DATABASE_DEFAULT AS CurrAccCode,
                    SUM(CONVERT(decimal(28,4),r.Debit-r.Credit)) AS Debt,
                    CASE WHEN MAX(CASE WHEN r.RowsCount=1 AND r.Debit IS NOT NULL AND r.Credit IS NOT NULL THEN 0 ELSE 1 END)>0
                        OR COUNT(DISTINCT r.CurrencyCode)>1 THEN 1 ELSE 0 END AS Invalid
                FROM dbo.trCurrAccBook b JOIN app.Customer c ON c.CompanyCode=b.CompanyCode AND c.CurrAccCode=b.CurrAccCode COLLATE DATABASE_DEFAULT
                LEFT JOIN CurrencyRows r ON r.CurrAccBookID=b.CurrAccBookID AND r.CurrencyCode COLLATE DATABASE_DEFAULT=COALESCE(NULLIF(c.CurrencyCode,N''),NULLIF(b.DocCurrencyCode COLLATE DATABASE_DEFAULT,N''),b.LocalCurrencyCode COLLATE DATABASE_DEFAULT)
                WHERE b.CurrAccTypeCode=4 GROUP BY b.CompanyCode,b.CurrAccCode
            )
            SELECT o.OfficeCode,MAX(o.OfficeDescription),COUNT(c.CurrAccCode),
                SUM(CASE WHEN EXISTS_PHONE.CurrAccCode IS NULL THEN 0 ELSE 1 END),
                SUM(CASE WHEN b.Debt>0 THEN 1 ELSE 0 END),SUM(COALESCE(b.Debt,0)),0,0,CAST(NULL AS datetime),MAX(COALESCE(b.Invalid,0))
            FROM app.Office o LEFT JOIN app.Customer c ON c.CompanyCode=o.CompanyCode AND c.OfficeCode=o.OfficeCode AND c.IsPresent=1 AND c.IsBlocked=0
            LEFT JOIN Balances b ON b.CompanyCode=c.CompanyCode AND b.CurrAccCode=c.CurrAccCode
            LEFT JOIN (SELECT DISTINCT CompanyCode,CurrAccCode FROM app.vSmsRecipients) EXISTS_PHONE ON EXISTS_PHONE.CompanyCode=c.CompanyCode AND EXISTS_PHONE.CurrAccCode=c.CurrAccCode
            WHERE o.IsPresent=1 AND o.IsBlocked=0 GROUP BY o.OfficeCode ORDER BY o.OfficeCode;
            """);
        List<OfficeSummary> offices=[];
        await using(SqlDataReader reader=await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            while(await reader.ReadAsync(token).ConfigureAwait(false))
            {
                if(reader.GetInt32(9)!=0)throw new InvalidDataException("Ofis bakiyesinde eksik veya mükerrer döviz satırı var. Cari hareket dövizlerini kontrol edin.");
                offices.Add(new(reader.GetString(0),reader.GetString(1),reader.GetInt32(2),reader.GetInt32(3),reader.GetInt32(4),reader.GetDecimal(5),0,0,null));
            }
        var sent=await SentAsync(new("","",null,null),token).ConfigureAwait(false);
        return offices.Select(o=>o with { SentCount=sent.Count(s=>s.OfficeCode==o.OfficeCode),LastSentDate=sent.Where(s=>s.OfficeCode==o.OfficeCode).Select(s=>(DateTime?)s.Time).Max() }).ToArray();
    }

    internal static string CustomerSql(bool paged,bool due)
    {
        string columns="CustomerCode,FullName,OfficeCode,OfficeDescription,Phone,PhoneCount,Debt,ReferenceDate,DaysOverdue,Stage,LastReminderDate,SentCount,LegalFollowUp,LastPaymentDate,DueDate,RecordedPaymentDate,BirthDate,DaysToBirthday,BalanceInvalid"
            +(due ? ",OverdueAmount,OverdueCurrency,OverdueInstallmentCount" : "");
        string selection=paged ? $"""
            SELECT p.*,totals.TotalCount FROM (SELECT COUNT_BIG(*) AS TotalCount FROM Matching) totals
            OUTER APPLY(SELECT {columns},CAST(1 AS bit) AS IsPageRow FROM Matching ORDER BY OfficeCode,FullName,CustomerCode
                OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY) p ORDER BY p.OfficeCode,p.FullName,p.CustomerCode
            """ : $"SELECT TOP(@Take) {columns} FROM Matching ORDER BY OfficeCode,FullName,CustomerCode";
        return $$"""
            WITH CurrencyRows AS (
                SELECT CurrAccBookID,CurrencyCode,COUNT_BIG(*) AS RowsCount,MIN(Debit) AS Debit,MIN(Credit) AS Credit
                FROM dbo.trCurrAccBookCurrency GROUP BY CurrAccBookID,CurrencyCode
            ), Balances AS (
                SELECT b.CompanyCode,b.CurrAccCode COLLATE DATABASE_DEFAULT AS CurrAccCode,
                    SUM(CONVERT(decimal(28,4),r.Debit-r.Credit)) AS Debt,
                    CASE WHEN MAX(CASE WHEN r.RowsCount=1 AND r.Debit IS NOT NULL AND r.Credit IS NOT NULL THEN 0 ELSE 1 END)>0
                        OR COUNT(DISTINCT r.CurrencyCode)>1 THEN 1 ELSE 0 END AS BalanceInvalid
                FROM dbo.trCurrAccBook b JOIN app.Customer c ON c.CompanyCode=b.CompanyCode AND c.CurrAccCode=b.CurrAccCode COLLATE DATABASE_DEFAULT
                LEFT JOIN CurrencyRows r ON r.CurrAccBookID=b.CurrAccBookID AND r.CurrencyCode COLLATE DATABASE_DEFAULT=COALESCE(NULLIF(c.CurrencyCode,N''),NULLIF(b.DocCurrencyCode COLLATE DATABASE_DEFAULT,N''),b.LocalCurrencyCode COLLATE DATABASE_DEFAULT)
                WHERE b.CurrAccTypeCode=4 GROUP BY b.CompanyCode,b.CurrAccCode
            ), Installments AS (
                SELECT CompanyCode,CurrAccCode COLLATE DATABASE_DEFAULT AS CurrAccCode,MIN(OldestDueDate) AS DueDate,SUM(InstallmentCount) AS InstallmentCount,
                    CASE WHEN COUNT(OverdueAmount)=COUNT(*) AND COUNT(DISTINCT CurrencyCode)=1 THEN SUM(OverdueAmount) END AS Amount,
                    CASE WHEN COUNT(DISTINCT CurrencyCode)=1 THEN MIN(CurrencyCode) END AS CurrencyCode
                FROM dbo.vOverdueCustomerSummary GROUP BY CompanyCode,CurrAccCode
            ), Phones AS (
                SELECT p.*,COUNT(*) OVER(PARTITION BY p.CompanyCode,p.CurrAccCode) AS PhoneCount,
                    ROW_NUMBER() OVER(PARTITION BY p.CompanyCode,p.CurrAccCode ORDER BY x.DefaultRank,p.SourceUpdatedAt DESC,p.NormalizedPhone,p.CommunicationID) AS Choice
                FROM app.vSmsRecipients p JOIN app.CustomerCommunication x ON x.CompanyCode=p.CompanyCode AND x.CommunicationID=p.CommunicationID
            ), Base AS (
                SELECT c.CurrAccCode AS CustomerCode,c.FullName,c.OfficeCode,COALESCE(o.OfficeDescription,c.OfficeCode) AS OfficeDescription,
                    COALESCE(p.NormalizedPhone,N'') AS Phone,COALESCE(p.PhoneCount,0) AS PhoneCount,COALESCE(b.Debt,0) AS Debt,
                    i.DueDate AS ReferenceDate,DATEDIFF(day,i.DueDate,CONVERT(date,GETDATE())) AS DaysOverdue,
                    CAST(N'' AS nvarchar(10)) AS Stage,CAST(NULL AS datetime) AS LastReminderDate,0 AS SentCount,0 AS LegalFollowUp,
                    paid.LastPaymentDate,i.DueDate,CAST(NULL AS datetime) AS RecordedPaymentDate,c.BirthDate,
                    DATEDIFF(day,CONVERT(date,GETDATE()),CASE WHEN DATEADD(year,DATEDIFF(year,c.BirthDate,GETDATE()),c.BirthDate)<CONVERT(date,GETDATE())
                        THEN DATEADD(year,DATEDIFF(year,c.BirthDate,GETDATE())+1,c.BirthDate) ELSE DATEADD(year,DATEDIFF(year,c.BirthDate,GETDATE()),c.BirthDate) END) AS DaysToBirthday,
                    COALESCE(b.BalanceInvalid,0) AS BalanceInvalid,i.Amount AS OverdueAmount,i.CurrencyCode AS OverdueCurrency,COALESCE(i.InstallmentCount,0) AS OverdueInstallmentCount
                FROM app.Customer c LEFT JOIN app.Office o ON o.CompanyCode=c.CompanyCode AND o.OfficeCode=c.OfficeCode AND o.IsPresent=1
                LEFT JOIN Phones p ON p.CompanyCode=c.CompanyCode AND p.CurrAccCode=c.CurrAccCode AND p.Choice=1
                LEFT JOIN Balances b ON b.CompanyCode=c.CompanyCode AND b.CurrAccCode=c.CurrAccCode
                LEFT JOIN Installments i ON i.CompanyCode=c.CompanyCode AND i.CurrAccCode=c.CurrAccCode
                OUTER APPLY(SELECT MAX(h.DocumentDate) AS LastPaymentDate FROM dbo.trPaymentHeader h
                    WHERE h.CurrAccTypeCode=4 AND h.CompanyCode=c.CompanyCode AND h.CurrAccCode=c.CurrAccCode COLLATE DATABASE_DEFAULT AND h.IsCompleted=1
                    AND NOT EXISTS(SELECT 1 FROM dbo.tpPaymentReturn t WHERE t.PaymentHeaderID=h.PaymentHeaderID OR t.ReturnPaymentHeaderID=h.PaymentHeaderID)
                    AND EXISTS(SELECT 1 FROM dbo.trPaymentLine l JOIN dbo.trPaymentLineCurrency r ON r.PaymentLineID=l.PaymentLineID
                        AND r.CurrencyCode=COALESCE(NULLIF(h.DocCurrencyCode,N''),h.LocalCurrencyCode) WHERE l.PaymentHeaderID=h.PaymentHeaderID
                        AND l.PaymentTypeCode IN(1,2,3,4,70) AND r.Payment>0)) paid
                WHERE c.IsPresent=1 AND c.IsBlocked=0
            ), Matching AS (
                SELECT * FROM Base WHERE (@Office=N'' OR OfficeCode=@Office)
                    AND {{BBSoftRepository.SearchCondition("CONCAT(CustomerCode,N' ',FullName,N' ',OfficeDescription)","Phone")}}
                    AND (@RequirePhone=0 OR Phone<>N'') AND (@MissingPhone=0 OR Phone=N'')
                    AND (@DueOnly=0 OR OverdueAmount>0 AND DueDate IS NOT NULL)
                    AND (@MinDays IS NULL OR DaysOverdue>=@MinDays) AND (@MaxDays IS NULL OR DaysOverdue<=@MaxDays)
                    AND (@BirthdayDays IS NULL OR DaysToBirthday<=@BirthdayDays)
            )
            {{selection}} OPTION(RECOMPILE);
            """;
    }
    private static SmsRecipient Read(SqlDataReader reader,CustomerFilter filter)
    {
        if(reader.GetInt32(reader.GetOrdinal("BalanceInvalid"))!=0 && filter.Category.Kind!=MessageCategoryKind.DueRange)
            throw new InvalidDataException("Cari bakiye döviz satırları belirsiz; genel bakiye mesajı hazırlanmadı. Geciken taksitler ayrı hesaplanır.");
        return BBSoftRepository.ReadCustomer(reader,filter.Category.Kind==MessageCategoryKind.Birthday);
    }
    internal async Task<Page<SmsRecipient>> ReadCustomersAsync(DatabaseSettings settings,CustomerFilter filter,CancellationToken token,bool readAll=false)
    {
        filter.Validate();await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,CustomerSql(false,filter.Category.Kind==MessageCategoryKind.DueRange));
        BBSoftRepository.AddCustomerParameters(command,filter);command.Parameters.AddWithValue("@Take",readAll ? int.MaxValue : BBSoftRepository.PageSize+1);
        List<SmsRecipient> rows=[];await using var reader=await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while(await reader.ReadAsync(token).ConfigureAwait(false))rows.Add(Read(reader,filter));
        bool more=!readAll && rows.Count>BBSoftRepository.PageSize;return new(rows.Take(more ? BBSoftRepository.PageSize : rows.Count).ToArray(),more);
    }
    internal async Task<CustomerPage> ReadCustomerPageAsync(DatabaseSettings settings,CustomerFilter filter,CustomerPageRequest page,CancellationToken token)
    {
        filter.Validate();page.Validate();await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,CustomerSql(true,filter.Category.Kind==MessageCategoryKind.DueRange));
        BBSoftRepository.AddCustomerParameters(command,filter);command.Parameters.AddWithValue("@Skip",page.Skip);command.Parameters.AddWithValue("@Take",page.Size);
        List<SmsRecipient> rows=[];long total=0;await using var reader=await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while(await reader.ReadAsync(token).ConfigureAwait(false)) {total=reader.GetInt64(reader.GetOrdinal("TotalCount"));if(!reader.IsDBNull(reader.GetOrdinal("IsPageRow")))rows.Add(Read(reader,filter));}
        return new(rows,total,page.Number,page.Size);
    }
    internal async Task<Page<PhoneEntry>> ReadPhonesAsync(DatabaseSettings settings,string office,string search,CancellationToken token)
    {
        await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,$"""
            SELECT TOP(@Take) p.OfficeCode,COALESCE(o.OfficeDescription,p.OfficeCode),p.CurrAccCode,p.FullName,x.TypeDescription,p.NormalizedPhone
            FROM app.vSmsRecipients p JOIN app.CustomerCommunication x ON x.CompanyCode=p.CompanyCode AND x.CommunicationID=p.CommunicationID
            LEFT JOIN app.Office o ON o.CompanyCode=p.CompanyCode AND o.OfficeCode=p.OfficeCode AND o.IsPresent=1
            WHERE (@Office=N'' OR p.OfficeCode=@Office) AND {BBSoftRepository.SearchCondition("CONCAT(p.CurrAccCode,N' ',p.FullName,N' ',x.TypeDescription)","p.NormalizedPhone")}
            ORDER BY p.OfficeCode,p.FullName,p.CurrAccCode,p.NormalizedPhone;
            """);
        command.Parameters.AddWithValue("@Office",office);command.Parameters.AddWithValue("@Take",BBSoftRepository.PageSize+1);BBSoftRepository.AddSearchParameters(command,search);
        List<PhoneEntry> rows=[];await using var reader=await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while(await reader.ReadAsync(token).ConfigureAwait(false))rows.Add(new(reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),reader.GetString(4),reader.GetString(5)));
        return new(rows.Take(BBSoftRepository.PageSize).ToArray(),rows.Count>BBSoftRepository.PageSize);
    }
    private async Task<IReadOnlyList<SmsLogEntry>> SentAsync(SentMessageFilter filter,CancellationToken token)
    {
        filter.Validate();var read=await logs.ReadAsync(filter.FromDate,filter.ToDate,token).ConfigureAwait(false);var search=SearchQuery.Parse(filter.Search);
        return SmsHistory.Threads(read.Entries).Select(t=>t.Result).Where(r=>r.Status==SmsLogStatus.Sent
            && (filter.OfficeCode.Length==0 || r.OfficeCode==filter.OfficeCode)
            && (search.IsEmpty || search.Words.All(w=>SearchQuery.Fold(r.CustomerCode+" "+r.FullName+" "+r.OfficeDescription).Contains(w,StringComparison.Ordinal))
                || search.PhoneDigits.Length>0 && SearchQuery.NationalDigits(r.Phone).Contains(search.PhoneDigits,StringComparison.Ordinal))).ToArray();
    }
    internal async Task<IReadOnlyList<SentMessageSummary>> ReadSentSummaryAsync(DatabaseSettings settings,SentMessageFilter filter,CancellationToken token)
        =>(await SentAsync(filter,token).ConfigureAwait(false)).GroupBy(r=>(r.OfficeCode,r.Time.Date)).Select(g=>new SentMessageSummary(g.Key.OfficeCode,g.First().OfficeDescription,g.Key.Date,g.Count())).ToArray();
    internal async Task<Page<SentMessage>> ReadSentMessagesAsync(DatabaseSettings settings,SentMessageFilter filter,CancellationToken token)
    {
        var rows=await SentAsync(filter,token).ConfigureAwait(false);
        return new(rows.OrderByDescending(r=>r.Time).Take(BBSoftRepository.PageSize).Select(r=>new SentMessage(r.CustomerCode,r.FullName,r.OfficeCode,r.OfficeDescription,
            r.Phone,r.Source,r.OverdueAmount ?? r.BalanceAtSend ?? 0,r.PaymentDateAtSend,r.Time,r.Time.ToString("HH:mm:ss"),r.ProviderMessageId)).ToArray(),rows.Count>BBSoftRepository.PageSize);
    }
}
