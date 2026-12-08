using System.Security.Cryptography;
using System.Text;
using ERSoftSMSBox.Integrations;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

/// <summary>Settings files written by older versions, which still offered Dost, AjansWebSMS and custom addresses.</summary>
[TestFixture]
public class EyfelSoftSettingsTests
{
    private static string NewDirectory() => Path.Combine(Path.GetTempPath(), "ERSoftSettingsTests", Guid.NewGuid().ToString("N"));

    private static async Task Write(string directory, string json)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat"),
            ProtectedData.Protect(Encoding.UTF8.GetBytes(json), null, DataProtectionScope.CurrentUser));
    }

    private static async Task<string> ReadPlain(string directory)
        => Encoding.UTF8.GetString(ProtectedData.Unprotect(
            await File.ReadAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat")), null, DataProtectionScope.CurrentUser));

    [TestCase("http://g.ajanswebsms.com/sms_soap/sms.asmx/send_sms")]
    [TestCase("https://www.eyfelsoft.com/api2/sms/developer/dost.send.php")]
    [TestCase("https://sms.example.test/account.send.php")]
    public async Task WhenAnotherServiceWasSavedThenEvDunyasiIsUsedAndTheOldAccountIsRemovedFromDisk(string address)
    {
        string directory = NewDirectory();
        await Write(directory, $$"""{"IsActive":true,"ApiUrl":"{{address}}","Sender":"TEST","Username":"private-user","Password":"private-password","Vendor":"private-vendor","SchemaVersion":2}""");

        SmsProviderDraft loaded = await new EyfelSoftProvider(directory).LoadAsync(CancellationToken.None);
        string stored = await ReadPlain(directory);

        Assert.Multiple(() =>
        {
            Assert.That(loaded.IsActive, Is.True);
            Assert.That(loaded.Identifier, Is.EqualTo(EyfelSoftSettings.ApiUrl));
            Assert.That(stored, Does.Contain("\"SchemaVersion\":3"));
            Assert.That(stored, Does.Not.Contain("private-password").And.Not.Contain("private-user")
                .And.Not.Contain("private-vendor").And.Not.Contain(address));
        });
    }

    [Test]
    public async Task WhenSendingWasTurnedOffInTheCurrentSchemaThenItStaysOff()
    {
        string directory = NewDirectory();
        await Write(directory, """{"IsActive":false,"ApiUrl":"https://www.eyfelsoft.com/api2/sms/developer/evdunyasi.send.php","SchemaVersion":2}""");

        EyfelSoftSettings loaded = await new EyfelSoftProvider(directory).LoadSettingsAsync();

        Assert.That(loaded.IsActive, Is.False);
        Assert.That(loaded.SchemaVersion, Is.EqualTo(EyfelSoftSettings.CurrentSchemaVersion));
    }

    [Test]
    public async Task WhenSettingsPredateThePermanentIntegrationThenTheyAreActivatedOnceAndALaterChoiceIsKept()
    {
        string directory = NewDirectory();
        await Write(directory, """{"IsActive":false,"ApiUrl":"https://sms.example.test/account.send.php","Sender":""}""");
        EyfelSoftProvider provider = new(directory);

        SmsProviderDraft migrated = await provider.LoadAsync(CancellationToken.None);
        await provider.SaveAsync(migrated with { IsActive = false }, CancellationToken.None);
        SmsProviderDraft reloaded = await new EyfelSoftProvider(directory).LoadAsync(CancellationToken.None);

        Assert.That(migrated.IsActive, Is.True);
        Assert.That(reloaded.IsActive, Is.False);
    }

    [Test]
    public async Task WhenSettingsAreSavedThenTheFileIsEncrypted()
    {
        string directory = NewDirectory();
        await new EyfelSoftProvider(directory).SaveAsync(new SmsProviderDraft(true), CancellationToken.None);
        string raw = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat")));
        Assert.That(raw, Does.Not.Contain("IsActive"));
        Assert.That(await ReadPlain(directory), Does.Contain("\"IsActive\":true"));
    }
}
