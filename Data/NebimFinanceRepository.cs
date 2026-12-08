using System.Data;
using Microsoft.Data.SqlClient;

namespace ERSoftSMSBox.Data;

internal sealed record FinanceFilter(DateTime? From, DateTime? To, string CustomerCode = "", string OfficeCode = "",
    DateTime? CreatedFrom = null, Guid? PaymentId = null, bool ReadAll = false)
{
    internal void Validate()
    {
        if (From > To || CustomerCode.Length > 50 || OfficeCode.Length > 50)
            throw new ArgumentException("Cari kodu, ofis ve tarih aralığını kontrol edin.");
    }
}

internal sealed record AccountMovement(Guid Id, DateTime Time, string CustomerCode, string OfficeCode,
    string DocumentNumber, string ApplicationCode, Guid ApplicationId, string Description, string Currency,
    decimal? Debit, decimal? Credit)
{
    public decimal? Difference => Debit - Credit;
    public string CurrencyState => Debit is null || Credit is null ? "Döviz tutarı doğrulanamadı" : "";
}

internal sealed record OverdueInstallment(Guid Id, DateTime Time, string CustomerCode, string OfficeCode, string Document,
    string Description, DateTime DueDate, int DaysOverdue, string Currency, decimal? OriginalAmount, decimal? PaidAmount, decimal? RemainingAmount)
{
    public string State => RemainingAmount is null ? "İade/ters kayıt veya eksik döviz tutarı var; kalan taksit doğrulanamadı." : "Vadesi geçmiş ödenmemiş taksit";
}

internal sealed record PaymentLine(Guid HeaderId, Guid LineId, DateTime Time, DateTime Created,
    string CustomerCode, string OfficeCode, string PaymentNumber, string DocumentNumber, string Description,
    string Currency, int TypeCode, string TypeDescription, decimal? Amount, int CurrencyRows,
    bool Completed, bool Returned, Guid? ReverseDebitLineId);

internal sealed record PaymentReceipt(Guid Id, DateTime Time, DateTime Created, string CustomerCode, string OfficeCode,
    string PaymentNumber, string DocumentNumber, string Description, string Currency, decimal? Amount,
    string PaymentTypes, bool Completed, bool Returned, bool CanThank, string ExclusionReason)
{
    internal string EventKey(string database) => database.Trim().ToUpperInvariant() + ":" + Id.ToString("N");

    internal static IReadOnlyList<PaymentReceipt> FromLines(IEnumerable<PaymentLine> lines)
        => lines.GroupBy(line => line.HeaderId).Select(group =>
        {
            PaymentLine first = group.First();
            PaymentLine[] rows = group.ToArray();
            // Do not infer a receipt amount from discounts, change, reversals or debt transfers.
            bool currencyValid = first.Currency.Length > 0 && rows.Select(line => line.LineId).Distinct().Count() == rows.Length
                && rows.All(line => line.CurrencyRows == 1 && line.Amount.HasValue && line.Currency == first.Currency);
            bool collection = rows.All(line => line.TypeCode is 1 or 2 or 3 or 4 or 70)
                && rows.All(line => line.Amount > 0 && (line.ReverseDebitLineId is null || line.ReverseDebitLineId == Guid.Empty));
            decimal? amount = currencyValid ? rows.Sum(line => line.Amount!.Value) : null;
            bool completed = rows.All(line => line.Completed);
            bool returned = rows.Any(line => line.Returned);
            string reason = !completed ? "Ödeme fişi henüz tamamlanmadı."
                : returned ? "İade/iptal bağlantısı bulunan ödeme; teşekkür gönderilmez."
                : !currencyValid ? "Belge döviz tutarı eksik veya birden fazla; ödeme tutarı doğrulanamadı."
                : !collection ? "Fişte mahsup, indirim, para üstü veya desteklenmeyen ödeme türü var; otomatik teşekkür gönderilmez."
                : amount is null or <= 0 ? "Pozitif tahsilat tutarı yok." : "";
            return new PaymentReceipt(first.HeaderId, first.Time, first.Created, first.CustomerCode, first.OfficeCode,
                first.PaymentNumber, first.DocumentNumber, first.Description, first.Currency, amount,
                string.Join(", ", rows.Select(line => line.TypeDescription).Distinct()), completed, returned, reason.Length == 0, reason);
        }).OrderBy(receipt => receipt.Created).ThenBy(receipt => receipt.Id).ToArray();
}

/// <summary>Read-only Nebim queries using the column contract supplied from the customer's database.</summary>
internal sealed class NebimFinanceRepository
{
    internal static string InstallmentsSql => "WITH " + InstallmentSql.Ctes() + """

        SELECT TOP (@Take) DebitLineID,DocumentDate,DocumentTime,CurrAccCode,OfficeCode,
          COALESCE(NULLIF(DocumentNumber,N''),DebitNumber),Description,LineDescription,DueDate,DaysOverdue,CurrencyCode,
          OriginalAmount,PaidAmount,RemainingAmount
        FROM OverdueInstallments
        WHERE (@Customer=N'' OR CurrAccCode=@Customer) AND (@Office=N'' OR OfficeCode=@Office)
          AND (@From IS NULL OR DueDate>=@From) AND (@To IS NULL OR DueDate<@To)
        ORDER BY DueDate,CurrAccCode,OfficeCode,DebitLineID;
        """;

    internal async Task<Page<OverdueInstallment>> ReadOverdueInstallmentsAsync(DatabaseSettings settings, string database, FinanceFilter filter, CancellationToken token)
    {
        await using SqlConnection connection = await OpenAsync(settings, database, token).ConfigureAwait(false);
        using SqlCommand command = Command(connection, InstallmentsSql, filter);
        command.Parameters.Add("@Take", SqlDbType.Int).Value = filter.ReadAll ? int.MaxValue : BBSoftRepository.PageSize + 1;
        await using SqlDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        List<OverdueInstallment> rows = [];
        while (await reader.ReadAsync(token).ConfigureAwait(false))
            rows.Add(new(reader.GetGuid(0),reader.GetDateTime(1).Date.Add(reader.GetTimeSpan(2)),Text(reader,3),Text(reader,4),Text(reader,5),
                string.Join(" · ",new[]{Text(reader,6),Text(reader,7)}.Where(value=>value.Length>0)),reader.GetDateTime(8),reader.GetInt32(9),
                Text(reader,10),Money(reader,11),Money(reader,12),Money(reader,13)));
        bool more = !filter.ReadAll && rows.Count>BBSoftRepository.PageSize;
        return new(rows.Take(more ? BBSoftRepository.PageSize : rows.Count).ToArray(),more);
    }
    internal const string MovementsSql = """
        WITH CurrencyRows AS (
            SELECT CurrAccBookID, CurrencyCode, COUNT_BIG(*) AS CurrencyRowCount,
                   MIN(Debit) AS Debit, MIN(Credit) AS Credit
            FROM dbo.trCurrAccBookCurrency GROUP BY CurrAccBookID, CurrencyCode
        )
        SELECT TOP (@Take) b.CurrAccBookID, b.DocumentDate, b.DocumentTime, b.CurrAccCode, b.OfficeCode,
               b.DocumentNumber, b.ApplicationCode, b.ApplicationID, b.LineDescription, b.Description,
               COALESCE(NULLIF(b.DocCurrencyCode, N''), b.LocalCurrencyCode) AS CurrencyCode,
               CASE WHEN c.CurrencyRowCount = 1 THEN c.Debit END AS Debit,
               CASE WHEN c.CurrencyRowCount = 1 THEN c.Credit END AS Credit
        FROM dbo.trCurrAccBook AS b
        LEFT JOIN CurrencyRows AS c ON c.CurrAccBookID = b.CurrAccBookID
             AND c.CurrencyCode = COALESCE(NULLIF(b.DocCurrencyCode, N''), b.LocalCurrencyCode)
        WHERE b.CurrAccTypeCode = 4
          AND (@Customer = N'' OR b.CurrAccCode = @Customer)
          AND (@Office = N'' OR b.OfficeCode = @Office)
          AND (@From IS NULL OR b.DocumentDate >= @From)
          AND (@To IS NULL OR b.DocumentDate < @To)
        ORDER BY b.DocumentDate DESC, b.DocumentTime DESC, b.CurrAccBookID;
        """;

    internal const string PaymentsSql = """
        WITH SelectedHeaders AS (
            SELECT TOP (@Take) h.* FROM dbo.trPaymentHeader AS h
            WHERE h.CurrAccTypeCode = 4
              AND (@Customer = N'' OR h.CurrAccCode = @Customer)
              AND (@Office = N'' OR h.OfficeCode = @Office)
              AND (@From IS NULL OR h.DocumentDate >= @From)
              AND (@To IS NULL OR h.DocumentDate < @To)
              AND (@CreatedFrom IS NULL OR h.CreatedDate >= @CreatedFrom)
              AND (@PaymentId IS NULL OR h.PaymentHeaderID = @PaymentId)
            ORDER BY h.CreatedDate DESC, h.PaymentHeaderID
        ), CurrencyRows AS (
            SELECT c.PaymentLineID, c.CurrencyCode, COUNT_BIG(*) AS CurrencyRowCount, MIN(c.Payment) AS Payment
            FROM dbo.trPaymentLineCurrency AS c
            INNER JOIN dbo.trPaymentLine AS l ON l.PaymentLineID = c.PaymentLineID
            INNER JOIN SelectedHeaders AS h ON h.PaymentHeaderID = l.PaymentHeaderID
            GROUP BY c.PaymentLineID, c.CurrencyCode
        )
        SELECT h.PaymentHeaderID, l.PaymentLineID, h.DocumentDate, h.DocumentTime, h.CreatedDate,
               h.CurrAccCode, h.OfficeCode, h.PaymentNumber, h.DocumentNumber, h.Description,
               COALESCE(NULLIF(h.DocCurrencyCode, N''), h.LocalCurrencyCode) AS CurrencyCode,
               l.PaymentTypeCode,
               COALESCE((SELECT MIN(d.PaymentTypeDescription) FROM dbo.bsPaymentTypeDesc AS d
                         WHERE d.PaymentTypeCode = l.PaymentTypeCode AND d.LangCode = N'TR'),
                        CONVERT(nvarchar(10), l.PaymentTypeCode)) AS PaymentTypeDescription,
               c.Payment, COALESCE(c.CurrencyRowCount, 0) AS CurrencyRows, h.IsCompleted,
               CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.tpPaymentReturn AS r
                    WHERE r.PaymentHeaderID = h.PaymentHeaderID OR r.ReturnPaymentHeaderID = h.PaymentHeaderID)
                    THEN 1 ELSE 0 END AS bit) AS IsReturned, l.ReverseDebitLineID
        FROM SelectedHeaders AS h
        INNER JOIN dbo.trPaymentLine AS l ON l.PaymentHeaderID = h.PaymentHeaderID
        LEFT JOIN CurrencyRows AS c ON c.PaymentLineID = l.PaymentLineID
             AND c.CurrencyCode = COALESCE(NULLIF(h.DocCurrencyCode, N''), h.LocalCurrencyCode)
        ORDER BY h.CreatedDate, h.PaymentHeaderID, l.SortOrder, l.PaymentLineID;
        """;

    private static async Task<SqlConnection> OpenAsync(DatabaseSettings settings, string database, CancellationToken token)
    {
        if (!BBSoftRepository.IsSafeIdentifier(database)) throw new ArgumentException("Geçerli Nebim veritabanı adını girin.");
        SqlConnection connection = new((settings with { Database = database }).CreateConnectionString());
        try { await connection.OpenAsync(token).ConfigureAwait(false); return connection; }
        catch { await connection.DisposeAsync().ConfigureAwait(false); throw; }
    }

    private static SqlCommand Command(SqlConnection connection, string sql, FinanceFilter filter)
    {
        filter.Validate();
        SqlCommand command = new(sql, connection) { CommandTimeout = 60 };
        command.Parameters.Add("@Customer", SqlDbType.NVarChar, 50).Value = filter.CustomerCode;
        command.Parameters.Add("@Office", SqlDbType.NVarChar, 50).Value = filter.OfficeCode;
        command.Parameters.Add("@From", SqlDbType.Date).Value = (object?)filter.From?.Date ?? DBNull.Value;
        command.Parameters.Add("@To", SqlDbType.Date).Value = (object?)filter.To?.Date.AddDays(1) ?? DBNull.Value;
        return command;
    }

    internal async Task<Page<AccountMovement>> ReadMovementsAsync(DatabaseSettings settings, string database, FinanceFilter filter, CancellationToken token)
    {
        await using SqlConnection connection = await OpenAsync(settings, database, token).ConfigureAwait(false);
        using SqlCommand command = Command(connection, MovementsSql, filter);
        command.Parameters.Add("@Take", SqlDbType.Int).Value = filter.ReadAll ? int.MaxValue : BBSoftRepository.PageSize + 1;
        await using SqlDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        List<AccountMovement> rows = [];
        while (await reader.ReadAsync(token).ConfigureAwait(false))
            rows.Add(new(reader.GetGuid(0), reader.GetDateTime(1).Date.Add(reader.GetTimeSpan(2)), Text(reader, 3), Text(reader, 4),
                Text(reader, 5), Text(reader, 6), reader.GetGuid(7), string.Join(" · ", new[] { Text(reader, 8), Text(reader, 9) }.Where(value => value.Length > 0)),
                Text(reader, 10), Money(reader, 11), Money(reader, 12)));
        bool more = !filter.ReadAll && rows.Count > BBSoftRepository.PageSize;
        return new(rows.Take(more ? BBSoftRepository.PageSize : rows.Count).ToArray(), more);
    }

    internal async Task<IReadOnlyList<PaymentReceipt>> ReadPaymentsAsync(DatabaseSettings settings, string database, FinanceFilter filter, CancellationToken token)
    {
        await using SqlConnection connection = await OpenAsync(settings, database, token).ConfigureAwait(false);
        using SqlCommand command = Command(connection, PaymentsSql, filter);
        command.Parameters.Add("@Take", SqlDbType.Int).Value = filter.ReadAll ? int.MaxValue : BBSoftRepository.PageSize + 1;
        command.Parameters.Add("@CreatedFrom", SqlDbType.DateTime).Value = (object?)filter.CreatedFrom ?? DBNull.Value;
        command.Parameters.Add("@PaymentId", SqlDbType.UniqueIdentifier).Value = (object?)filter.PaymentId ?? DBNull.Value;
        await using SqlDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false);
        List<PaymentLine> rows = [];
        while (await reader.ReadAsync(token).ConfigureAwait(false))
            rows.Add(new(reader.GetGuid(0), reader.GetGuid(1), reader.GetDateTime(2).Date.Add(reader.GetTimeSpan(3)), reader.GetDateTime(4),
                Text(reader, 5), Text(reader, 6), Text(reader, 7), Text(reader, 8), Text(reader, 9), Text(reader, 10),
                Convert.ToInt32(reader.GetValue(11)), Text(reader, 12), Money(reader, 13), Convert.ToInt32(reader.GetValue(14)),
                reader.GetBoolean(15), reader.GetBoolean(16), reader.IsDBNull(17) ? null : reader.GetGuid(17)));
        return PaymentReceipt.FromLines(rows);
    }

    private static string Text(SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? "" : reader.GetString(ordinal).Trim();
    private static decimal? Money(SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetDecimal(ordinal);
}
