using System.Data;
using Microsoft.Data.SqlClient;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Data;

/// <summary>ERSoftSMS native tables and live EVDUNYASI financial views. </summary>
internal sealed partial class ErSoftRepository(SmsLogStore logs)
{
    private readonly SemaphoreSlim sentCacheGate=new(1,1);
    private string sentCacheFingerprint="";
    private IReadOnlyList<SmsLogEntry> sentCache=[];
    private IReadOnlyList<SmsAttemptThread> reportCache=[];
    internal int ReportUnreadableCount {get;private set;}
    private static async Task<SqlConnection> OpenAsync(DatabaseSettings settings,CancellationToken token)
    {
        if(!ErSoftDatabaseSetup.IsTarget(settings.Database))
            throw new InvalidDataException("Veritabanı olarak ERSoftSMS seçin ve Veritabanını Otomatik Ayarla düğmesini kullanın.");
        SqlConnection connection=new(settings.CreateConnectionString());
        try { await connection.OpenAsync(token).ConfigureAwait(false); return connection; }
        catch { await connection.DisposeAsync().ConfigureAwait(false);throw; }
    }
    private static SqlCommand Command(SqlConnection connection,string sql)=>new(sql,connection){CommandTimeout=DatabaseSettings.QueryTimeoutSeconds};

    internal async Task RefreshFinanceAsync(DatabaseSettings settings,CancellationToken token,bool force=false)
    {
        await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,"EXEC app.usp_RefreshFinance @Force");
        command.Parameters.Add("@Force",SqlDbType.Bit).Value=force;
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }
    internal async Task RefreshCollectionStateAsync(DatabaseSettings settings,CancellationToken token)
    {
        await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,"EXEC app.usp_RefreshCollectionState;");
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }

    internal async Task<DateTime> ReadServerTimeAsync(DatabaseSettings settings,CancellationToken token)
    {
        await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,"SELECT CURRENT_TIMESTAMP");
        return (DateTime)(await command.ExecuteScalarAsync(token).ConfigureAwait(false))!;
    }
    internal async Task<ErSoftSourceSettings> ReadScreenSettingsAsync(DatabaseSettings settings,CancellationToken token)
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
        using SqlCommand source=Command(connection,"SELECT TOP(1) referenced_database_name FROM sys.sql_expression_dependencies WHERE referencing_id=OBJECT_ID(N'dbo.trPaymentHeader') AND referenced_entity_name=N'trPaymentHeader'");
        string canonical=Convert.ToString(await source.ExecuteScalarAsync(token).ConfigureAwait(false)) ?? "";
        if(!ErSoftSql.IsSafeIdentifier(canonical))throw new InvalidDataException("EVDUNYASI kaynak veritabanı doğrulanamadı.");
        return new(settings.Database,canonical);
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
            WITH OfficeKeys AS(
                SELECT CompanyCode,OfficeCode FROM app.Office WHERE IsPresent=1
                UNION SELECT CompanyCode,OfficeCode FROM app.Customer WHERE IsPresent=1
                UNION SELECT CompanyCode,OfficeCode FROM app.OfficeFinance
            ), Offices AS(
                SELECT k.CompanyCode,k.OfficeCode,COALESCE(o.OfficeDescription,NULLIF(k.OfficeCode,N''),N'Ofis belirtilmemis') AS OfficeDescription
                FROM OfficeKeys k OUTER APPLY(SELECT MAX(OfficeDescription) AS OfficeDescription FROM app.Office o WHERE o.OfficeCode=k.OfficeCode AND o.IsPresent=1) o
            ), Contacts AS(
                SELECT c.CompanyCode,c.OfficeCode,COUNT(*) AS CustomerCount,
                    SUM(CASE WHEN phones.CurrAccCode IS NULL THEN 0 ELSE 1 END) AS WithPhoneCount,
                    SUM(CASE WHEN c.IsLegalFollowUp=1 OR c.IsExecution=1 THEN 1 ELSE 0 END) AS LegalCount
                FROM app.Customer c LEFT JOIN(SELECT DISTINCT CompanyCode,CurrAccCode FROM app.vSmsRecipients) phones
                    ON phones.CompanyCode=c.CompanyCode AND phones.CurrAccCode=c.CurrAccCode
                WHERE c.IsPresent=1 GROUP BY c.CompanyCode,c.OfficeCode
            ), Debtors AS(
                SELECT c.CompanyCode,c.OfficeCode,COUNT(*) AS DebtorCount FROM app.Customer c
                JOIN app.CustomerFinance f ON f.CurrAccCode=c.CurrAccCode AND f.RemainingInstallment>0
                WHERE c.IsPresent=1 GROUP BY c.CompanyCode,c.OfficeCode
            )
            SELECT o.OfficeCode,MAX(o.OfficeDescription),SUM(COALESCE(c.CustomerCount,0)),SUM(COALESCE(c.WithPhoneCount,0)),
                SUM(COALESCE(d.DebtorCount,0)),SUM(COALESCE(f.RemainingInstallment,0)),SUM(COALESCE(c.LegalCount,0)),0,CAST(NULL AS datetime),
                CASE WHEN EXISTS(SELECT 1 FROM app.FinanceRefreshRun r WHERE r.Status=N'Succeeded' AND r.FinishedAtUtc>=DATEADD(minute,-15,SYSUTCDATETIME())) THEN 0 ELSE 1 END,
                SUM(ABS(COALESCE(f.Advance,0)))
            FROM Offices o LEFT JOIN Contacts c ON c.CompanyCode=o.CompanyCode AND c.OfficeCode=o.OfficeCode
            LEFT JOIN Debtors d ON d.CompanyCode=o.CompanyCode AND d.OfficeCode=o.OfficeCode
            LEFT JOIN app.OfficeFinance f ON f.CompanyCode=o.CompanyCode AND f.OfficeCode=o.OfficeCode
            GROUP BY o.OfficeCode ORDER BY o.OfficeCode;
            """);
        List<OfficeSummary> offices=[];
        await using(SqlDataReader reader=await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            while(await reader.ReadAsync(token).ConfigureAwait(false))
            {

                offices.Add(new(reader.GetString(0),reader.GetString(1),reader.GetInt32(2),reader.GetInt32(3),reader.GetInt32(4),reader.GetDecimal(5),reader.GetInt32(6),0,null,reader.GetInt32(9)==0,reader.GetDecimal(10)));
            }
        var sent=await SentAsync(new("","",null,null),token).ConfigureAwait(false);
        return offices.Select(o=>o with { SentCount=sent.Count(s=>s.OfficeCode==o.OfficeCode),LastSentDate=sent.Where(s=>s.OfficeCode==o.OfficeCode).Select(s=>(DateTime?)s.Time).Max() }).ToArray();
    }

    internal static string CustomerSql(bool paged,bool due)
    {
        string columns="CustomerCode,FullName,OfficeCode,OfficeDescription,Phone,PhoneCount,Debt,ReferenceDate,DaysOverdue,Stage,LastReminderDate,SentCount,LegalFollowUp,LastPaymentDate,DueDate,RecordedPaymentDate,BirthDate,DaysToBirthday,BalanceInvalid,ExecutionFollowUp,CaseInfoVerified,FinanceUpdatedAt,CollectionStatusCode"
            +",OverdueAmount,OverdueCurrency,OverdueInstallmentCount,RemainingInstallment,Advance";
        string selection=paged ? $"""
            SELECT p.*,totals.TotalCount FROM (SELECT COUNT_BIG(*) AS TotalCount FROM Matching) totals
            OUTER APPLY(SELECT {columns},CAST(1 AS bit) AS IsPageRow FROM Matching ORDER BY OfficeCode,FullName,CustomerCode
                OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY) p ORDER BY p.OfficeCode,p.FullName,p.CustomerCode
            """ : $"SELECT TOP(@Take) {columns} FROM Matching ORDER BY OfficeCode,FullName,CustomerCode";
        return $$"""
            WITH Phones AS(
                SELECT p.*,COUNT(*) OVER(PARTITION BY p.CompanyCode,p.CurrAccCode) AS PhoneCount,
                    ROW_NUMBER() OVER(PARTITION BY p.CompanyCode,p.CurrAccCode ORDER BY x.DefaultRank,p.SourceUpdatedAt DESC,p.NormalizedPhone,p.CommunicationID) AS Choice
                FROM app.vSmsRecipients p JOIN app.CustomerCommunication x ON x.CompanyCode=p.CompanyCode AND x.CommunicationID=p.CommunicationID
            ), Base AS(
                SELECT c.CurrAccCode AS CustomerCode,c.FullName,c.OfficeCode,COALESCE(o.OfficeDescription,c.OfficeCode) AS OfficeDescription,
                    COALESCE(p.NormalizedPhone,N'') AS Phone,COALESCE(p.PhoneCount,0) AS PhoneCount,COALESCE(f.Debt,0) AS Debt,
                    f.OldestDueDate AS ReferenceDate,DATEDIFF(day,f.OldestDueDate,CONVERT(date,GETDATE())) AS DaysOverdue,
                    CAST(N'' AS nvarchar(10)) AS Stage,CAST(NULL AS datetime) AS LastReminderDate,0 AS SentCount,
                    CONVERT(int,c.IsLegalFollowUp) AS LegalFollowUp,f.LastPaymentDate,f.OldestDueDate AS DueDate,
                    CAST(NULL AS datetime) AS RecordedPaymentDate,c.BirthDate,
                    DATEDIFF(day,CONVERT(date,GETDATE()),CASE WHEN DATEADD(year,DATEDIFF(year,c.BirthDate,GETDATE()),c.BirthDate)<CONVERT(date,GETDATE())
                        THEN DATEADD(year,DATEDIFF(year,c.BirthDate,GETDATE())+1,c.BirthDate) ELSE DATEADD(year,DATEDIFF(year,c.BirthDate,GETDATE()),c.BirthDate) END) AS DaysToBirthday,
                    CASE WHEN f.BalanceVerified=1 AND f.RefreshedAtUtc>=DATEADD(minute,-15,SYSUTCDATETIME()) THEN 0 ELSE 1 END AS BalanceInvalid,
                    c.IsExecution AS ExecutionFollowUp,c.CaseInfoVerified,f.RefreshedAtUtc AS FinanceUpdatedAt,c.CollectionStatusCode,
                    f.OverdueAmount,f.OverdueCurrency,COALESCE(f.InstallmentCount,0) AS OverdueInstallmentCount,
                    f.RemainingInstallment,f.Advance
                FROM app.Customer c LEFT JOIN app.Office o ON o.CompanyCode=c.CompanyCode AND o.OfficeCode=c.OfficeCode AND o.IsPresent=1
                LEFT JOIN Phones p ON p.CompanyCode=c.CompanyCode AND p.CurrAccCode=c.CurrAccCode AND p.Choice=1
                LEFT JOIN app.CustomerFinance f ON f.CurrAccCode=c.CurrAccCode
                WHERE c.IsPresent=1 AND (@IncludeBlocked=1 OR c.IsBlocked=0 OR c.CaseInfoVerified=1 AND (c.IsLegalFollowUp=1 OR c.IsExecution=1))
            ), Matching AS(
                SELECT * FROM Base WHERE (@Office=N'' OR OfficeCode=@Office)
                    AND {{ErSoftSql.SearchCondition("CONCAT(CustomerCode,N' ',FullName,N' ',OfficeDescription)","Phone")}}
                    AND (@RequirePhone=0 OR Phone<>N'') AND (@MissingPhone=0 OR Phone=N'')
                    AND (@DueOnly=0 OR OverdueAmount>0 AND DueDate IS NOT NULL)
                    AND (@MinDays IS NULL OR DaysOverdue>=@MinDays) AND (@MaxDays IS NULL OR DaysOverdue<=@MaxDays)
                    AND (@BirthdayDays IS NULL OR DaysToBirthday<=@BirthdayDays)
                    AND (@CaseFilter=0 OR CaseInfoVerified=1 AND (@CaseFilter=1 AND LegalFollowUp=1 OR @CaseFilter=2 AND ExecutionFollowUp=1))
                    AND (@ExcludeLegal=0 OR LegalFollowUp=0 AND ExecutionFollowUp=0 AND CollectionStatusCode NOT IN(2,4))
                    AND (@CampaignOnly=0 OR BalanceInvalid=0 AND Debt=0 AND RemainingInstallment=0 AND OverdueAmount=0 AND OverdueInstallmentCount=0
                        AND LastPaymentDate IS NOT NULL AND CaseInfoVerified=1 AND LegalFollowUp=0 AND ExecutionFollowUp=0 AND CollectionStatusCode=0)
            )
            {{selection}} OPTION(RECOMPILE);
            """;
    }

    private static SmsRecipient Read(SqlDataReader reader,CustomerFilter filter)
    {
        return ErSoftSql.ReadCustomer(reader,filter.Category.Kind==MessageCategoryKind.Birthday) with{UseOverdueAmount=filter.Category.Kind==MessageCategoryKind.DueRange};
    }
    internal async Task<Page<SmsRecipient>> ReadCustomersAsync(DatabaseSettings settings,CustomerFilter filter,CancellationToken token,bool readAll=false)
    {
        filter.Validate();await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,CustomerSql(false,filter.Category.Kind==MessageCategoryKind.DueRange));
        ErSoftSql.AddCustomerParameters(command,filter);command.Parameters.AddWithValue("@Take",readAll ? int.MaxValue : ErSoftSql.PageSize+1);
        List<SmsRecipient> rows=[];await using var reader=await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while(await reader.ReadAsync(token).ConfigureAwait(false))rows.Add(Read(reader,filter));
        bool more=!readAll && rows.Count>ErSoftSql.PageSize;return new(rows.Take(more ? ErSoftSql.PageSize : rows.Count).ToArray(),more);
    }
    internal async Task<CustomerPage> ReadCustomerPageAsync(DatabaseSettings settings,CustomerFilter filter,CustomerPageRequest page,CancellationToken token)
    {
        filter.Validate();page.Validate();await using SqlConnection connection=await OpenAsync(settings,token).ConfigureAwait(false);
        using SqlCommand command=Command(connection,CustomerSql(true,filter.Category.Kind==MessageCategoryKind.DueRange));
        ErSoftSql.AddCustomerParameters(command,filter);command.Parameters.AddWithValue("@Skip",page.Skip);command.Parameters.AddWithValue("@Take",page.Size);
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
            WHERE (@Office=N'' OR p.OfficeCode=@Office) AND {ErSoftSql.SearchCondition("CONCAT(p.CurrAccCode,N' ',p.FullName,N' ',x.TypeDescription)","p.NormalizedPhone")}
            ORDER BY p.OfficeCode,p.FullName,p.CurrAccCode,p.NormalizedPhone;
            """);
        command.Parameters.AddWithValue("@Office",office);command.Parameters.AddWithValue("@Take",int.MaxValue);ErSoftSql.AddSearchParameters(command,search);
        List<PhoneEntry> rows=[];await using var reader=await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        while(await reader.ReadAsync(token).ConfigureAwait(false))rows.Add(new(reader.GetString(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),reader.GetString(4),reader.GetString(5)));
        return new(rows,false);
    }
    internal async Task<IReadOnlyList<SmsAttemptThread>> ReadReportThreadsAsync(CancellationToken token)
    {
        string fingerprint=System.IO.Directory.Exists(logs.Directory) ? string.Join("|",new DirectoryInfo(logs.Directory).EnumerateFiles("sms-*.log")
            .OrderBy(f=>f.Name).Select(f=>$"{f.Name}:{f.Length}:{f.LastWriteTimeUtc.Ticks}")) : "empty";
        await sentCacheGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(sentCacheFingerprint!=fingerprint)
            {
                var read=await logs.ReadAsync(null,null,token).ConfigureAwait(false);
                sentCache=read.Entries;
                ReportUnreadableCount=read.UnreadableCount;
                reportCache=SmsHistory.Threads(read.Entries);
                sentCacheFingerprint=fingerprint;
            }
        }
        finally{sentCacheGate.Release();}
        return reportCache;
    }
    internal async Task<IReadOnlyList<SmsLogEntry>> ReadReportEntriesAsync(CancellationToken token)
    {await ReadReportThreadsAsync(token).ConfigureAwait(false);return sentCache;}
    private async Task<IReadOnlyList<SmsLogEntry>> SentAsync(SentMessageFilter filter,CancellationToken token)
    {
        filter.Validate();var search=SearchQuery.Parse(filter.Search);
        var snapshot=(await ReadReportThreadsAsync(token).ConfigureAwait(false)).Select(t=>t.Result).Where(r=>r.ReportStatus==SmsLogStatus.Sent);
        return snapshot.Where(r=>(filter.FromDate is null||r.Time.Date>=filter.FromDate.Value.Date)
            &&(filter.ToDate is null||r.Time.Date<=filter.ToDate.Value.Date)
            && (filter.OfficeCode.Length==0 || r.OfficeCode==filter.OfficeCode)
            && search.Matches(r.CustomerCode+" "+r.FullName+" "+r.OfficeDescription+" "+r.Message+" "+r.PaymentDocument,r.Phone)).ToArray();
    }
    internal async Task<IReadOnlyList<SentMessageSummary>> ReadSentSummaryAsync(DatabaseSettings settings,SentMessageFilter filter,CancellationToken token)
        =>(await SentAsync(filter,token).ConfigureAwait(false)).GroupBy(r=>(r.OfficeCode,r.Time.Date)).Select(g=>new SentMessageSummary(g.Key.OfficeCode,g.First().OfficeDescription,g.Key.Date,g.Count())).ToArray();

    internal async Task<IReadOnlyList<SmsLogEntry>> ReadConfirmedPaymentsAsync(string scope,CancellationToken token)
        =>(await SentAsync(new("","",null,null),token).ConfigureAwait(false)).Where(e=>e.Scope==scope&&e.PaymentEventId.Length>0).ToArray();
    internal async Task<Page<SentMessage>> ReadSentMessagesAsync(DatabaseSettings settings,SentMessageFilter filter,CancellationToken token)
    {
        var rows=await SentAsync(filter,token).ConfigureAwait(false);
        return new(rows.OrderByDescending(r=>r.Time).Select(r=>new SentMessage(r.CustomerCode,r.FullName,r.OfficeCode,r.OfficeDescription,
            r.Phone,"",r.OverdueAmount ?? r.BalanceAtSend ?? 0,null,r.Time,r.Time.ToString("HH:mm:ss"),r.ProviderMessageId,
            r.Message,r.Detail,r.PlanName,r.PaymentAmount??r.OverdueAmount,
            r.PaymentAmount.HasValue?r.PaymentCurrency:r.OverdueAmount.HasValue?r.OverdueCurrency:"",r.Source)).ToArray(),false);
    }
}
