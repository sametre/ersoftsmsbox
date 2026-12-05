using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class SmsTextTests
{
    [TestCase("", SmsEncoding.Gsm7, 0)]
    [TestCase("Merhaba", SmsEncoding.Gsm7, 1)]
    [TestCase("Ödeme için teşekkürler", SmsEncoding.Turkish, 1)]
    [TestCase("Merhaba 😊", SmsEncoding.Unicode, 1)]
    public void WhenTextIsMeasuredThenTheEncodingDecidesTheLimits(string text, SmsEncoding encoding, int parts)
    {
        SmsTextInfo info = SmsTextInfo.Analyze(text);

        Assert.That(info.Encoding, Is.EqualTo(encoding));
        Assert.That(info.Parts, Is.EqualTo(parts));
    }

    [TestCase(160, 1)]
    [TestCase(161, 2)]
    [TestCase(306, 2)]
    [TestCase(307, 3)]
    public void WhenPlainTextGrowsThenPartsFollowTheGsmLimits(int length, int parts)
        => Assert.That(SmsTextInfo.Analyze(new string('a', length)).Parts, Is.EqualTo(parts));

    [TestCase(155, 1)]
    [TestCase(156, 2)]
    [TestCase(298, 2)]
    [TestCase(299, 3)]
    public void WhenTurkishTextGrowsThenPartsFollowTheTurkishLimits(int length, int parts)
        => Assert.That(SmsTextInfo.Analyze(new string('ş', length)).Parts, Is.EqualTo(parts));

    [Test]
    public void WhenExtensionCharactersAreUsedThenEachCountsTwice()
    {
        SmsTextInfo info = SmsTextInfo.Analyze("100€ [indirim]");

        Assert.That(info.Units, Is.EqualTo(17));
        Assert.That(info.Characters, Is.EqualTo(14));
    }

    [Test]
    public void WhenTextIsMadeBoldThenLettersAndDigitsChangeButFieldsStay()
    {
        string bold = SmsTextStyle.ToBold("Sayın {AdSoyad}, borcunuz {Borc} TL. 2024");

        Assert.Multiple(() =>
        {
            Assert.That(bold, Does.Contain("{AdSoyad}").And.Contain("{Borc}"));
            Assert.That(bold, Does.Not.Contain("Say").And.Not.Contain("TL").And.Not.Contain("2024"));
            Assert.That(SmsTextStyle.HasBold(bold), Is.True);
            Assert.That(SmsTextInfo.Analyze(bold).Encoding, Is.EqualTo(SmsEncoding.Unicode));
            Assert.DoesNotThrow(() => SmsDraftService.ValidateTemplate(bold));
        });
    }

    [TestCase("Sayın {AdSoyad}, ödemeniz için teşekkürler! İyi günler 123")]
    [TestCase("ŞĞÜÇÖİ şğüçöı âîû")]
    [TestCase("Düz metin")]
    public void WhenBoldTextIsMadePlainThenTheOriginalComesBack(string text)
        => Assert.That(SmsTextStyle.ToPlain(SmsTextStyle.ToBold(text)), Is.EqualTo(text));

    [Test]
    public void WhenPlainTextHasNoBoldThenItIsUnchanged()
    {
        Assert.That(SmsTextStyle.ToPlain("Merhaba 😊"), Is.EqualTo("Merhaba 😊"));
        Assert.That(SmsTextStyle.HasBold("Merhaba 😊"), Is.False);
    }

    [Test]
    public void WhenTextHasABrokenCharacterThenStylingDoesNotThrow()
    {
        Assert.DoesNotThrow(() => SmsTextStyle.ToPlain("a\uD835b"));
        Assert.DoesNotThrow(() => SmsTextStyle.ToBold("a\uD835b"));
        Assert.DoesNotThrow(() => SmsTextStyle.HasBold("a\uD835b"));
    }

    [Test]
    public void WhenTurkishLettersAreRemovedThenTheMessageFitsTheStandardSms()
    {
        string latin = SmsTextStyle.ToLatin("Sayın {AdSoyad}, ödemeniz için teşekkürler. İYİ GÜNLER ğ");

        Assert.That(latin, Is.EqualTo("Sayin {AdSoyad}, odemeniz icin tesekkurler. IYI GUNLER g"));
        Assert.That(SmsTextInfo.Analyze(latin).Encoding, Is.EqualTo(SmsEncoding.Gsm7));
    }
}
