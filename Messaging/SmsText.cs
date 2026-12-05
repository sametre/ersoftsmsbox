using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// How an SMS is encoded on the network, which decides how many characters fit in one message.
/// </summary>
public enum SmsEncoding
{
    /// <summary>Standard GSM alphabet: 160 characters, 153 per part when split.</summary>
    Gsm7,

    /// <summary>GSM alphabet with the Turkish shift table (ğ, ş, ı, İ, ç): 155 characters, 149 per part.</summary>
    Turkish,

    /// <summary>Anything else (bold letters, emoji, other scripts): 70 characters, 67 per part.</summary>
    Unicode
}

/// <summary>
/// Length, encoding and part count of one SMS text.
/// </summary>
public sealed record SmsTextInfo(int Characters, int Units, SmsEncoding Encoding, int Parts, int SingleLimit, int PartLimit)
{
    // GSM 03.38 basic alphabet; every character takes one unit.
    private const string GsmBasic = "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡"
        + "ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";

    // GSM 03.38 extension table; every character takes two units (escape + code).
    private const string GsmExtension = "^{}\\[~]|€\f";

    // Letters the Turkish shift table adds to the GSM alphabet.
    private const string TurkishLetters = "ğĞşŞıİç";

    /// <summary>
    /// Measures a message. Characters counts what the user sees; Units counts what the network bills.
    /// </summary>
    public static SmsTextInfo Analyze(string? text)
    {
        text ??= "";
        int characters = new StringInfo(text).LengthInTextElements;
        bool turkish = false;
        bool unicode = false;
        int gsmUnits = 0;
        foreach (char character in text)
        {
            if (GsmBasic.Contains(character)) gsmUnits++;
            else if (GsmExtension.Contains(character)) gsmUnits += 2;
            else if (TurkishLetters.Contains(character)) { gsmUnits++; turkish = true; }
            else { unicode = true; break; }
        }
        SmsEncoding encoding = unicode ? SmsEncoding.Unicode : turkish ? SmsEncoding.Turkish : SmsEncoding.Gsm7;
        (int single, int part) = encoding switch
        {
            SmsEncoding.Gsm7 => (160, 153),
            SmsEncoding.Turkish => (155, 149),
            _ => (70, 67)
        };
        int units = unicode ? text.Length : gsmUnits;
        int parts = units == 0 ? 0 : units <= single ? 1 : (units + part - 1) / part;

        return new SmsTextInfo(characters, units, encoding, parts, single, part);
    }
}

/// <summary>
/// Text styling an SMS can carry. SMS has no formatting, so "bold" uses the Unicode mathematical bold letters;
/// placeholders such as {AdSoyad} are never changed so they still personalize the message.
/// </summary>
public static class SmsTextStyle
{
    private const int BoldUpper = 0x1D5D4; // MATHEMATICAL SANS-SERIF BOLD CAPITAL A
    private const int BoldLower = 0x1D5EE; // MATHEMATICAL SANS-SERIF BOLD SMALL A
    private const int BoldDigit = 0x1D7EC; // MATHEMATICAL SANS-SERIF BOLD DIGIT ZERO

    private static readonly Regex Placeholder = new(@"\{[^{}]*\}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>
    /// Converts letters and digits to bold. Turkish letters keep their marks (ş becomes bold s + cedilla); dotless ı stays plain.
    /// </summary>
    public static string ToBold(string text) => MapOutsidePlaceholders(text, Bold);

    /// <summary>
    /// Converts bold letters back to plain text.
    /// </summary>
    public static string ToPlain(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        StringBuilder plain = new(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            if (!char.IsSurrogatePair(text, index))
            {
                plain.Append(text[index]);
                continue;
            }
            int codePoint = char.ConvertToUtf32(text[index], text[index + 1]);
            index++;
            char? mapped = codePoint switch
            {
                >= BoldUpper and < BoldUpper + 26 => (char)('A' + codePoint - BoldUpper),
                >= BoldLower and < BoldLower + 26 => (char)('a' + codePoint - BoldLower),
                >= BoldDigit and < BoldDigit + 10 => (char)('0' + codePoint - BoldDigit),
                _ => null
            };
            plain.Append(mapped is char letter ? letter.ToString() : char.ConvertFromUtf32(codePoint));
        }

        // Recombines bold base letters with their marks (s + cedilla = ş).
        return SafeNormalize(plain.ToString(), NormalizationForm.FormC);
    }

    /// <summary>
    /// Replaces Turkish letters with plain Latin ones so the message fits the standard 160-character SMS.
    /// </summary>
    public static string ToLatin(string text) => MapOutsidePlaceholders(text, segment =>
    {
        StringBuilder latin = new(segment.Length);
        foreach (char character in segment)
        {
            latin.Append(character switch
            {
                'ç' => 'c', 'Ç' => 'C', 'ğ' => 'g', 'Ğ' => 'G', 'ı' => 'i', 'İ' => 'I',
                'ö' => 'o', 'Ö' => 'O', 'ş' => 's', 'Ş' => 'S', 'ü' => 'u', 'Ü' => 'U',
                'â' => 'a', 'Â' => 'A', 'î' => 'i', 'Î' => 'I', 'û' => 'u', 'Û' => 'U',
                _ => character
            });
        }

        return latin.ToString();
    });

    /// <summary>
    /// Returns true when the text contains bold letters.
    /// </summary>
    public static bool HasBold(string? text) => !string.IsNullOrEmpty(text) && ToPlain(text) != SafeNormalize(text, NormalizationForm.FormC);

    // Text pasted from elsewhere can hold a broken character (a lone surrogate) that normalization rejects; keep it as is.
    private static string SafeNormalize(string text, NormalizationForm form)
    {
        try
        {
            return text.Normalize(form);
        }
        catch (ArgumentException)
        {
            return text;
        }
    }

    private static string Bold(string segment)
    {
        StringBuilder bold = new(segment.Length * 2);
        foreach (char character in SafeNormalize(segment, NormalizationForm.FormD))
        {
            bold.Append(character switch
            {
                >= 'A' and <= 'Z' => char.ConvertFromUtf32(BoldUpper + character - 'A'),
                >= 'a' and <= 'z' => char.ConvertFromUtf32(BoldLower + character - 'a'),
                >= '0' and <= '9' => char.ConvertFromUtf32(BoldDigit + character - '0'),
                _ => character.ToString()
            });
        }

        return bold.ToString();
    }

    private static string MapOutsidePlaceholders(string text, Func<string, string> map)
    {
        ArgumentNullException.ThrowIfNull(text);
        StringBuilder result = new(text.Length);
        int position = 0;
        foreach (Match match in Placeholder.Matches(text))
        {
            result.Append(map(text[position..match.Index])).Append(match.Value);
            position = match.Index + match.Length;
        }

        return result.Append(map(text[position..])).ToString();
    }
}
