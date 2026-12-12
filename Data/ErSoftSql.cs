using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox.Data;

internal static class ErSoftSql
{
    internal const int PageSize=2000;
    internal static bool IsSafeIdentifier(string value)=>Regex.IsMatch(value,@"\A[A-Za-z_][A-Za-z0-9_]*\z",RegexOptions.CultureInvariant);
    internal static void AddCustomerParameters(SqlCommand command, CustomerFilter filter)
    {
        bool birthday = filter.Category.Kind == MessageCategoryKind.Birthday;
        command.Parameters.Add("@Office", SqlDbType.NVarChar, 50).Value = filter.OfficeCode;
        AddSearchParameters(command, filter.Search);
        command.Parameters.Add("@RequirePhone", SqlDbType.Bit).Value = filter.RequirePhone || birthday
            || filter.Category.Kind == MessageCategoryKind.DueRange;
        command.Parameters.Add("@MissingPhone", SqlDbType.Bit).Value = filter.Category.Kind == MessageCategoryKind.MissingPhone;
        command.Parameters.Add("@IncludeLegal", SqlDbType.Bit).Value = filter.Category.Kind is MessageCategoryKind.All or MessageCategoryKind.MissingPhone;
        command.Parameters.Add("@DueOnly", SqlDbType.Bit).Value = filter.Category.Kind == MessageCategoryKind.DueRange;
        command.Parameters.Add("@MinDays", SqlDbType.Int).Value = (object?)filter.Category.MinDays ?? DBNull.Value;
        command.Parameters.Add("@MaxDays", SqlDbType.Int).Value = (object?)filter.Category.MaxDays ?? DBNull.Value;
        command.Parameters.Add("@BirthdayDays", SqlDbType.Int).Value = (object?)filter.Category.BirthdayWindowDays ?? DBNull.Value;
        command.Parameters.Add("@CaseFilter",SqlDbType.Int).Value=filter.Category.Key=="LegalOverdue" ? 1 : filter.Category.Key=="ExecutionOverdue" ? 2 : 0;
        command.Parameters.Add("@CampaignOnly",SqlDbType.Bit).Value=filter.Category.Kind==MessageCategoryKind.Campaign;
        command.Parameters.Add("@ExcludeLegal",SqlDbType.Bit).Value=filter.ExcludeLegal;
        command.Parameters.Add("@IncludeBlocked",SqlDbType.Bit).Value=filter.IncludeBlocked;
    }

    internal static SmsRecipient ReadCustomer(SqlDataReader reader, bool birthday)
        => new(ReadText(reader, 0), ReadText(reader, 1), ReadText(reader, 2), ReadText(reader, 3),
                ReadText(reader, 4), ReadDecimal(reader, 6), ReadDate(reader, 7), ReadNullableInt(reader, 8), ReadInt(reader, 5),
                reader.IsDBNull(9) ? null : ReadText(reader, 9), ReadDate(reader, 10), ReadInt(reader, 11), ReadInt(reader, 12) == 1,
                HasColumn(reader,"BirthDate") ? ReadDate(reader, reader.GetOrdinal("BirthDate")) : null,
                HasColumn(reader,"DaysToBirthday") ? ReadNullableInt(reader, reader.GetOrdinal("DaysToBirthday")) : null,
                ReadDate(reader, reader.GetOrdinal("LastPaymentDate")), ReadDate(reader, reader.GetOrdinal("DueDate")),
                ReadDate(reader, reader.GetOrdinal("RecordedPaymentDate")), ReadDate(reader, reader.GetOrdinal("LastReminderDate")),
                HasColumn(reader,"OverdueAmount") && !reader.IsDBNull(reader.GetOrdinal("OverdueAmount")) ? ReadDecimal(reader,reader.GetOrdinal("OverdueAmount")) : null,
                ReadOptionalText(reader,"OverdueCurrency"),ReadOptionalInt(reader,"OverdueInstallmentCount"),HasColumn(reader,"OverdueAmount"),
                !HasColumn(reader,"BalanceInvalid") || ReadOptionalInt(reader,"BalanceInvalid")==0,
                ReadOptionalBool(reader,"ExecutionFollowUp"),ReadOptionalBool(reader,"CaseInfoVerified"),
                HasColumn(reader,"FinanceUpdatedAt") ? ReadDate(reader,reader.GetOrdinal("FinanceUpdatedAt")) : null,ReadOptionalInt(reader,"CollectionStatusCode"),
                HasColumn(reader,"RemainingInstallment") && !reader.IsDBNull(reader.GetOrdinal("RemainingInstallment")) ? ReadDecimal(reader,reader.GetOrdinal("RemainingInstallment")) : null,
                HasColumn(reader,"Advance") && !reader.IsDBNull(reader.GetOrdinal("Advance")) ? ReadDecimal(reader,reader.GetOrdinal("Advance")) : null);

    internal static void AddSearchParameters(SqlCommand command, string? search)
    {
        SearchQuery query = SearchQuery.Parse(search);
        for (int index = 0; index < SearchQuery.MaxSqlWords; index++)
        {
            command.Parameters.Add($"@W{index + 1}", SqlDbType.NVarChar, 100).Value = index < query.Words.Count ? query.Words[index] : "";
        }
        command.Parameters.Add("@PhoneDigits", SqlDbType.NVarChar, 100).Value = query.PhoneDigits;
    }

    /// <summary>
    /// Builds the search predicate: every word (@W1..@W4) occurs in the folded text, or the typed phone digits occur in
    /// the phone with its punctuation removed. Folding mirrors <see cref="SearchQuery.Fold"/>, so "ayse" finds "AYŞE".
    /// The text is converted to nvarchar before the binary collation so no code page conversion loses Turkish letters.
    /// </summary>
    internal static string SearchCondition(string textExpression, string phoneExpression)
    {
        string folded = $"CAST({textExpression} AS nvarchar(400)) COLLATE Latin1_General_100_BIN2";
        foreach ((char from, char to) in SearchQuery.FoldMap)
        {
            folded = $"REPLACE({folded}, N'{from}', N'{to}')";
        }
        folded = $"LOWER({folded})";
        string digits = $"CAST({phoneExpression} AS nvarchar(60))";
        foreach (string symbol in new[] { " ", "-", "(", ")", "+", ".", "/" })
        {
            digits = $"REPLACE({digits}, N'{symbol}', N'')";
        }
        string words = string.Join(" AND ", Enumerable.Range(1, SearchQuery.MaxSqlWords)
            .Select(index => $"(@W{index} = N'' OR CHARINDEX(@W{index}, {folded}) > 0)"));

        return $"(@W1 = N'' OR ({words}) OR (@PhoneDigits <> N'' AND CHARINDEX(@PhoneDigits, {digits}) > 0))";
    }

    private static bool HasColumn(SqlDataReader reader, string name)
    {
        for (int index = 0; index < reader.FieldCount; index++)
        {
            if (string.Equals(reader.GetName(index), name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string ReadOptionalText(SqlDataReader reader, string name)
        => HasColumn(reader, name) ? ReadText(reader, reader.GetOrdinal(name)) : "";

    private static bool ReadOptionalBool(SqlDataReader reader, string name)
        => HasColumn(reader, name) && ReadBool(reader, reader.GetOrdinal(name));

    private static int ReadOptionalInt(SqlDataReader reader, string name)
    {
        if (!HasColumn(reader, name) || reader.IsDBNull(reader.GetOrdinal(name)))
        {
            return 0;
        }
        object value = reader.GetValue(reader.GetOrdinal(name));

        return value is string text
            ? int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0
            : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static string ReadText(SqlDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? "" : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture)?.Trim() ?? "";

    private static int ReadInt(SqlDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0 : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static int? ReadNullableInt(SqlDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToInt32(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static double ReadDouble(SqlDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0 : Convert.ToDouble(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal ReadDecimal(SqlDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0 : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static bool ReadBool(SqlDataReader reader, int ordinal)
        => !reader.IsDBNull(ordinal) && Convert.ToBoolean(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    // SQL date values are read directly; text values remain supported for stored snapshots.
    private static DateTime? ReadDate(SqlDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }
        object value = reader.GetValue(ordinal);
        if (value is DateTime date)
        {
            return date;
        }
        string text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";

        return DateTime.TryParse(text, CultureInfo.GetCultureInfo("tr-TR"), DateTimeStyles.None, out date)
            || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out date) ? date : null;
    }

    private static DateOnly? ReadDateOnly(SqlDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return null;
        object value = reader.GetValue(ordinal);
        if (value is DateOnly d) return d;
        if (value is DateTime dt) return DateOnly.FromDateTime(dt);
        string text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";

        return DateOnly.TryParse(text, CultureInfo.GetCultureInfo("tr-TR"), out DateOnly parsed)
            || DateOnly.TryParse(text, CultureInfo.InvariantCulture, out parsed) ? parsed : null;
    }


}
