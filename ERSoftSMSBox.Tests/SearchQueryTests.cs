using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class SearchQueryTests
{
    [TestCase("AYŞE", "ayse")]
    [TestCase("Işık İĞNE", "isik igne")]
    [TestCase("ÇÖĞÜŞ çöğüş", "cogus cogus")]
    [TestCase("Hâlâ Îmrân", "hala imran")]
    public void WhenTextIsFoldedThenCaseAndTurkishLettersAreIgnored(string text, string expected)
        => Assert.That(SearchQuery.Fold(text), Is.EqualTo(expected));

    [TestCase("0532 123 45 67", "5321234567")]
    [TestCase("+90 (532) 123-45-67", "5321234567")]
    [TestCase("0090 532 123 45 67", "5321234567")]
    [TestCase("905321234567", "5321234567")]
    [TestCase("5321234567", "5321234567")]
    [TestCase("123", "123")]
    public void WhenAPhoneIsNormalizedThenCountryCodeAndTrunkZeroAreDropped(string phone, string expected)
        => Assert.That(SearchQuery.NationalDigits(phone), Is.EqualTo(expected));

    [Test]
    public void WhenTextIsParsedThenWordsAreFoldedTrimmedAndDistinct()
    {
        SearchQuery query = SearchQuery.Parse("  Ayşe  AYSE yılmaz ");

        Assert.Multiple(() =>
        {
            Assert.That(query.Text, Is.EqualTo("Ayşe  AYSE yılmaz"));
            Assert.That(query.Words, Is.EqualTo(new[] { "ayse", "yilmaz" }));
            Assert.That(query.PhoneDigits, Is.Empty);
        });
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase(null)]
    public void WhenNothingIsTypedThenEveryRowMatches(string? text)
    {
        SearchQuery query = SearchQuery.Parse(text);

        Assert.That(query.IsEmpty, Is.True);
        Assert.That(query.Matches("herhangi", "0532"), Is.True);
    }

    [Test]
    public void WhenTextIsTooLongThenItIsCutTo100Characters()
        => Assert.That(SearchQuery.Parse(new string('a', 150)).Text, Has.Length.EqualTo(100));

    [TestCase("12", "")]
    [TestCase("0532", "532")]
    [TestCase("ali 0532", "")]
    public void WhenOnlyANumberIsTypedThenItSearchesPhonesFromThreeDigits(string text, string digits)
        => Assert.That(SearchQuery.Parse(text).PhoneDigits, Is.EqualTo(digits));

    [TestCase("ayse yil", true)]
    [TestCase("yılmaz AYŞE", true)]
    [TestCase("ayse kaya", false)]
    [TestCase("c001", true)]
    [TestCase("merkez", true)]
    [TestCase("0532 987 65 43", true)]
    [TestCase("905329876543", true)]
    [TestCase("987 65 43", true)]
    [TestCase("0533", false)]
    public void WhenACustomerIsMatchedThenCodeNameOfficeAndPhoneAreSearched(string text, bool expected)
    {
        SmsRecipient customer = new("C001", "AYŞE YILMAZ", "O1", "Merkez Ofis", "+90 532 987 65 43", 0, null);

        Assert.That(SearchQuery.Parse(text).Matches(customer), Is.EqualTo(expected));
    }

    [TestCase("", "ali", true)]
    [TestCase("al", "ali", true)]
    [TestCase("ali", "ali kaya", true)]
    [TestCase("ali", "aliye", true)]
    [TestCase("ali", "al", false)]
    [TestCase("ali", "veli", false)]
    [TestCase("ali", "", false)]
    [TestCase("0532", "05321", true)]
    [TestCase("05321", "0532", false)]
    [TestCase("ali", "0532", false)]
    public void WhenTheTextGrowsThenTheLoadedRowsStillContainEveryMatch(string previous, string next, bool narrows)
        => Assert.That(SearchQuery.Parse(next).Narrows(SearchQuery.Parse(previous)), Is.EqualTo(narrows));

    [Test]
    public void WhenOnlyCaseOrTurkishLettersDifferThenTheQueriesAreTheSame()
        => Assert.That(SearchQuery.Parse("AYŞE  Yılmaz").SameAs(SearchQuery.Parse("ayse yilmaz")), Is.True);
}
