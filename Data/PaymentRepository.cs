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
            PaymentLine[] collections=rows.Where(line=>IsCollectionType(line.TypeCode)).ToArray();
            PaymentLine[] change=rows.Where(line=>line.TypeCode==6).ToArray();
            PaymentLine[] money=[..collections,..change];
            bool known=rows.All(line=>IsCollectionType(line.TypeCode)||line.TypeCode is 6 or 8 or 9 or 61 or 62 or 63);
            bool currencyValid = first.Currency.Length > 0 && rows.Select(line => line.LineId).Distinct().Count() == rows.Length
                && money.All(line => line.CurrencyRows == 1 && line.Amount.HasValue && line.Currency == first.Currency);
            bool collection = known&&collections.Length>0&&collections.All(line=>line.Amount>0)
                && rows.All(line=>line.ReverseDebitLineId is null||line.ReverseDebitLineId==Guid.Empty);
            // Discounts/closing entries are not new collections; cash change reduces the amount acknowledged.
            decimal? amount = currencyValid ? collections.Sum(line=>line.Amount!.Value)-change.Sum(line=>Math.Abs(line.Amount!.Value)) : null;
            bool completed = rows.All(line => line.Completed);
            bool returned = rows.Any(line => line.Returned);
            string reason = !completed ? "Ödeme fişi henüz tamamlanmadı."
                : returned ? "İade/iptal bağlantısı bulunan ödeme; teşekkür gönderilmez."
                : !currencyValid ? "Belge döviz tutarı eksik veya birden fazla; ödeme tutarı doğrulanamadı."
                : !collection ? "Pozitif tahsilat satırı yok veya fişte iade/ters kayıt/desteklenmeyen ödeme türü var; ödeme takibinden kontrol edin."
                : amount is null or <= 0 ? "Pozitif tahsilat tutarı yok." : "";
            return new PaymentReceipt(first.HeaderId, first.Time, first.Created, first.CustomerCode, first.OfficeCode,
                first.PaymentNumber, first.DocumentNumber, first.Description, first.Currency, amount,
                string.Join(", ", rows.Select(line => line.TypeDescription).Distinct()), completed, returned, reason.Length == 0, reason);
        }).OrderBy(receipt => receipt.Created).ThenBy(receipt => receipt.Id).ToArray();

    internal static bool IsCollectionType(int type)=>type is 1 or 2 or 3 or 4 or 7 or 10 or 20 or 70;
}

/// <summary>Read-only Nebim queries using the column contract supplied from the customer's database.</summary>
internal sealed class PaymentRepository
{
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
        ORDER BY h.CreatedDate, h.PaymentHeaderID, l.SortOrder, l.PaymentLineID OPTION(RECOMPILE);
        """;

    private static async Task<SqlConnection> OpenAsync(DatabaseSettings settings, string database, CancellationToken token)
    {
        if (!ErSoftSql.IsSafeIdentifier(database)) throw new ArgumentException("Geçerli Nebim veritabanı adını girin.");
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

    internal async Task<IReadOnlyList<PaymentReceipt>> ReadPaymentsAsync(DatabaseSettings settings, string database, FinanceFilter filter, CancellationToken token)
    {
        await using SqlConnection connection = await OpenAsync(settings, database, token).ConfigureAwait(false);
        using SqlCommand command = Command(connection, PaymentsSql, filter);
        command.Parameters.Add("@Take", SqlDbType.Int).Value = filter.ReadAll ? int.MaxValue : ErSoftSql.PageSize + 1;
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
