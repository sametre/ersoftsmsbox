using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// Represents a preview only; creating this value never sends a message.
/// </summary>
public sealed record SmsDraft(string CustomerCode, string Phone, string Text)
{
    /// <summary>
    /// Gets the customer row the message was personalized for.
    /// </summary>
    public SmsRecipient? Recipient { get; init; }
}

/// <summary>
/// Why a selected recipient did not get a draft.
/// </summary>
public enum SmsSkipReason
{
    /// <summary>The phone number is not a Turkish mobile number.</summary>
    InvalidPhone,

    /// <summary>The number is shared with another selected customer.</summary>
    SharedPhone
}

/// <summary>
/// A selected recipient that was excluded from the batch, with its normalized phone when one exists.
/// </summary>
public sealed record SmsSkippedRecipient(SmsRecipient Recipient, string Phone, SmsSkipReason Reason);

/// <summary>
/// Reports prepared messages and the input rows excluded for invalid or shared phone numbers.
/// </summary>
public sealed record SmsDraftBatch(IReadOnlyList<SmsDraft> Messages, int InvalidPhoneCount, int ConflictingPhoneCount)
{
    /// <summary>
    /// Gets every excluded recipient so the send log can show which customers did not get a message.
    /// </summary>
    public IReadOnlyList<SmsSkippedRecipient> Skipped { get; init; } = [];
}

/// <summary>
/// Prepares bounded, personalized SMS previews without network or storage access.
/// </summary>
public static class SmsDraftService
{
    private static readonly Regex Placeholder = new(@"\{[^{}]*\}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>
    /// Gets the placeholders a template may contain.
    /// </summary>
    public static IReadOnlyList<string> Placeholders { get; } = ["{AdSoyad}", "{CariKodu}", "{Ofis}", "{Borc}", "{Gun}", "{DogumGunu}","{DogumTarihi}","{DoğumGünü}","{DoğumTarihi}",
        "{OdemeTutari}", "{ParaBirimi}", "{OdemeTarihi}", "{OdemeBelgeNo}", "{GecikenTaksitTutari}", "{GecikenTaksitSayisi}", "{TaksitParaBirimi}"];
    public static IReadOnlyList<string> PaymentPlaceholders { get; } = ["{OdemeTutari}", "{ParaBirimi}", "{OdemeTarihi}", "{OdemeBelgeNo}"];

    /// <summary>
    /// Normalizes a Turkish mobile number to 90 plus ten digits; returns null for unsupported input.
    /// This validates formatting only, not ownership, consent, or deliverability.
    /// </summary>
    public static string? NormalizePhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone) || phone.Length > 40)
        {
            return null;
        }
        string input = phone.Trim();
        StringBuilder digits = new(14);
        for (int index = 0; index < input.Length; index++)
        {
            char character = input[index];
            if (char.IsAsciiDigit(character))
            {
                digits.Append(character);
            }
            else if (!(char.IsWhiteSpace(character) || character is '(' or ')' or '-' || character == '+' && index == 0))
            {
                return null;
            }
        }
        string number = digits.ToString();
        if (input[0] == '+' && (number.Length != 12 || !number.StartsWith("90", StringComparison.Ordinal)))
        {
            return null;
        }
        if (number.StartsWith("0090", StringComparison.Ordinal)) number = number[4..];
        else if (number.Length == 12 && number.StartsWith("90", StringComparison.Ordinal)) number = number[2..];
        else if (number.Length == 11 && number.StartsWith('0')) number = number[1..];

        return number.Length == 10 && number[0] == '5' ? "90" + number : null;
    }

    /// <summary>
    /// Personalizes up to 500 selected rows. Every row sharing a normalized phone number is excluded
    /// to avoid disclosing one customer's balance to another. No messages are transmitted.
    /// </summary>
    public static SmsDraftBatch Prepare(IReadOnlyList<SmsRecipient> recipients, string template,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        if (recipients.Count < 1)
        {
            throw new ArgumentException(IntegrationText.Get("SmsSelectionRequired"), nameof(recipients));
        }
        ValidateTemplate(template);
        cancellationToken.ThrowIfCancellationRequested();
        List<(SmsRecipient Recipient, string Phone)> valid = [];
        List<SmsSkippedRecipient> skipped = [];
        int invalid = 0;
        foreach (SmsRecipient recipient in recipients)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(recipient);
            string? phone = NormalizePhone(recipient.Phone);
            if (phone is null)
            {
                invalid++;
                skipped.Add(new SmsSkippedRecipient(recipient, recipient.Phone ?? "", SmsSkipReason.InvalidPhone));
                continue;
            }
            valid.Add((recipient, phone));
        }

        List<SmsDraft> messages = [];
        int conflicts = 0;
        foreach (IGrouping<string, (SmsRecipient Recipient, string Phone)> group in valid.GroupBy(item => item.Phone, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group.Count() > 1)
            {
                conflicts += group.Count();
                skipped.AddRange(group.Select(item => new SmsSkippedRecipient(item.Recipient, item.Phone, SmsSkipReason.SharedPhone)));
                continue;
            }
            SmsRecipient recipient = group.Single().Recipient;
            string message = Fill(recipient, template);
            if (message.Length > 1000)
            {
                throw new ArgumentException(IntegrationText.Get("SmsDraftTooLong"), nameof(template));
            }
            messages.Add(new SmsDraft(recipient.CustomerCode, group.Key, message) { Recipient = recipient });
        }

        return new SmsDraftBatch(messages.AsReadOnly(), invalid, conflicts) { Skipped = skipped.AsReadOnly() };
    }

    /// <summary>
    /// Personalizes one message for display, for example the live sample in the editor. Does not check the phone.
    /// </summary>
    public static string Render(SmsRecipient recipient, string template)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ValidateTemplate(template);

        return Fill(recipient, template);
    }

    public static string RenderPayment(SmsRecipient recipient, string template, decimal amount, string currency, DateTime date, string document)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ValidateTemplate(template);
        return Fill(recipient, template, new PaymentExample(amount, currency, date, document));
    }

    private sealed record PaymentExample(decimal Amount, string Currency, DateTime Date, string Document);
    private static string Fill(SmsRecipient recipient, string template, PaymentExample? payment = null) => Placeholder.Replace(template, match => match.Value switch
    {
        "{AdSoyad}" => recipient.FullName,
        "{CariKodu}" => recipient.CustomerCode,
        "{Ofis}" => recipient.OfficeDescription,
        "{Borc}" => (recipient.UseOverdueAmount ? RequireOverdueAmount(recipient) : recipient.BalanceVerified ? Math.Max(0,recipient.RemainingInstallment ?? recipient.Debt)
            : throw new ArgumentException("Cari bakiye henüz güncel olarak doğrulanmadı. Veri yenilemesini bekleyin.")).ToString("N2", TurkishCulture),
        "{GecikenTaksitTutari}" => RequireOverdueAmount(recipient).ToString("N2", TurkishCulture),
        "{GecikenTaksitSayisi}" when recipient.OverdueAmount > 0 => recipient.OverdueInstallmentCount.ToString(TurkishCulture),
        "{TaksitParaBirimi}" when recipient.OverdueAmount > 0 => recipient.OverdueCurrency,
        "{GecikenTaksitSayisi}" or "{TaksitParaBirimi}" => throw new ArgumentException("Geciken taksit tutarı Nebim kayıtlarından doğrulanamadı."),
        "{Gun}" => (recipient.DaysOverdue ?? 0).ToString(TurkishCulture),
        "{DogumGunu}" or "{DoğumGünü}" => recipient.BirthDate?.ToString("dd MMMM", TurkishCulture) ?? "",
        "{DogumTarihi}" or "{DoğumTarihi}" => recipient.BirthDate?.ToString("dd.MM.yyyy",TurkishCulture)??"",
        "{OdemeTutari}" when payment is not null => payment.Amount.ToString("#,0.00##", TurkishCulture),
        "{ParaBirimi}" when payment is not null => payment.Currency,
        "{OdemeTarihi}" when payment is not null => payment.Date.ToString("dd.MM.yyyy HH:mm", TurkishCulture),
        "{OdemeBelgeNo}" when payment is not null => payment.Document,
        "{OdemeTutari}" or "{ParaBirimi}" or "{OdemeTarihi}" or "{OdemeBelgeNo}"
            => throw new ArgumentException("Ödeme alanları yalnızca gerçek ödeme fişiyle çalışan Ödeme sonrası teşekkür planında kullanılabilir."),
        _ => throw new ArgumentException(IntegrationText.Get("SmsTemplateInvalid"), nameof(template))
    });

    private static decimal RequireOverdueAmount(SmsRecipient recipient)
        => recipient.OverdueAmount is > 0 and decimal amount ? amount
            : throw new ArgumentException("Geciken taksit tutarı doğrulanamadı; toplam cari borç hatırlatma tutarı olarak kullanılmaz.");

    /// <summary>
    /// Rejects empty, oversized or unknown-placeholder templates.
    /// </summary>
    public static void ValidateTemplate(string template)
    {
        if (string.IsNullOrWhiteSpace(template) || template.Length > 1000)
        {
            throw new ArgumentException(IntegrationText.Get("SmsTemplateInvalid"), nameof(template));
        }
        foreach (Match match in Placeholder.Matches(template))
        {
            if (!Placeholders.Contains(match.Value, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Şablonda desteklenmeyen alan: {match.Value}. Alan ekleme listesinden geçerli bir alan seçin.", nameof(template));
            }
        }
        string literal = Placeholder.Replace(template, "");
        if (literal.Contains('{') || literal.Contains('}'))
        {
            throw new ArgumentException(IntegrationText.Get("SmsTemplateInvalid"), nameof(template));
        }
    }
}
