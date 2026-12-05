using System.Text;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// A parsed search box value shared by the SQL queries and the instant grid filter, so both find the same rows.
/// Letters are compared without case or Turkish characters ("ayse" finds "AYŞE"), every word must match,
/// and a number typed in any format ("0532 123 45 67", "+90532...") finds the phone it belongs to.
/// </summary>
public sealed class SearchQuery
{
    /// <summary>The most words sent to SQL; extra words only narrow the instant filter.</summary>
    public const int MaxSqlWords = 4;

    /// <summary>A phone search needs at least this many digits to avoid matching almost every number.</summary>
    public const int MinPhoneDigits = 3;

    private SearchQuery(string text, IReadOnlyList<string> words, string phoneDigits)
    {
        Text = text;
        Words = words;
        PhoneDigits = phoneDigits;
    }

    /// <summary>Gets a query that matches every row.</summary>
    public static SearchQuery Empty { get; } = new("", [], "");

    /// <summary>Gets the trimmed text the user typed.</summary>
    public string Text { get; }

    /// <summary>Gets the folded words; every word must occur in the searched text.</summary>
    public IReadOnlyList<string> Words { get; }

    /// <summary>Gets the national phone digits to find, or an empty string when the text is not a number.</summary>
    public string PhoneDigits { get; }

    /// <summary>Gets whether the query matches every row.</summary>
    public bool IsEmpty => Words.Count == 0;

    /// <summary>
    /// Parses the search box text. Text longer than 100 characters is cut to keep the SQL parameters bounded.
    /// </summary>
    public static SearchQuery Parse(string? text)
    {
        string trimmed = (text ?? "").Trim();
        if (trimmed.Length > 100) trimmed = trimmed[..100].Trim();
        if (trimmed.Length == 0) return Empty;

        List<string> words = [];
        foreach (string word in Fold(trimmed).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!words.Contains(word, StringComparer.Ordinal)) words.Add(word);
        }
        bool numeric = trimmed.All(character => char.IsAsciiDigit(character) || char.IsWhiteSpace(character)
            || character is '+' or '(' or ')' or '-' or '.' or '/');
        string digits = numeric ? NationalDigits(trimmed) : "";

        return new SearchQuery(trimmed, words.AsReadOnly(), digits.Length >= MinPhoneDigits ? digits : "");
    }

    /// <summary>
    /// Lower-cases and replaces Turkish and accented letters with plain ones. The SQL side applies the same mapping.
    /// </summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        StringBuilder folded = new(text.Length);
        foreach (char character in text)
        {
            folded.Append(FoldChar(character));
        }

        return folded.ToString();
    }

    /// <summary>The characters <see cref="Fold"/> maps, in pairs of (from, to); shared with the SQL builder.</summary>
    public static IReadOnlyList<(char From, char To)> FoldMap { get; } =
    [
        ('ı', 'i'), ('İ', 'i'), ('I', 'i'), ('î', 'i'), ('Î', 'i'),
        ('ş', 's'), ('Ş', 's'), ('ğ', 'g'), ('Ğ', 'g'),
        ('ü', 'u'), ('Ü', 'u'), ('û', 'u'), ('Û', 'u'),
        ('ö', 'o'), ('Ö', 'o'), ('ç', 'c'), ('Ç', 'c'), ('â', 'a'), ('Â', 'a')
    ];

    private static char FoldChar(char character)
    {
        foreach ((char from, char to) in FoldMap)
        {
            if (character == from) return to;
        }

        return char.ToLowerInvariant(character);
    }

    /// <summary>
    /// Keeps only the digits of a phone and drops the country code and trunk zero, so stored and typed formats compare equal.
    /// </summary>
    public static string NationalDigits(string? phone)
    {
        if (string.IsNullOrEmpty(phone)) return "";
        string digits = new(phone.Where(char.IsAsciiDigit).ToArray());
        if (digits.StartsWith("0090", StringComparison.Ordinal)) digits = digits[4..];
        else if (digits.StartsWith("90", StringComparison.Ordinal) && digits.Length >= 12) digits = digits[2..];
        if (digits.StartsWith('0')) digits = digits[1..];

        return digits;
    }

    /// <summary>
    /// Returns true when every word occurs in the folded text, or when the phone digits occur in the phone.
    /// </summary>
    public bool Matches(string? searchableText, string? phone)
    {
        if (IsEmpty) return true;
        if (PhoneDigits.Length > 0 && NationalDigits(phone).Contains(PhoneDigits, StringComparison.Ordinal)) return true;
        string folded = Fold(searchableText);

        return Words.All(word => folded.Contains(word, StringComparison.Ordinal));
    }

    /// <summary>
    /// Matches a customer by code, name, office and phone.
    /// </summary>
    public bool Matches(SmsRecipient recipient)
    {
        ArgumentNullException.ThrowIfNull(recipient);

        return Matches($"{recipient.CustomerCode} {recipient.FullName} {recipient.OfficeDescription}", recipient.Phone);
    }

    /// <summary>
    /// Returns true when both queries find the same rows.
    /// </summary>
    public bool SameAs(SearchQuery other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return PhoneDigits == other.PhoneDigits && Words.SequenceEqual(other.Words, StringComparer.Ordinal);
    }

    /// <summary>
    /// Returns true when every row matching this query also matches <paramref name="previous"/>, so rows loaded for
    /// the previous query can be filtered locally instead of asking the database again.
    /// </summary>
    public bool Narrows(SearchQuery previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.IsEmpty) return true;
        if (IsEmpty) return false;
        bool wordsNarrow = previous.Words.All(old => Words.Any(word => word.Contains(old, StringComparison.Ordinal)));
        bool phoneNarrows = PhoneDigits.Length == 0
            || previous.PhoneDigits.Length > 0 && PhoneDigits.Contains(previous.PhoneDigits, StringComparison.Ordinal);

        return wordsNarrow && phoneNarrows;
    }
}
