using System.Security.Cryptography;
using System.Text;
using ERSoftSMSBox.Integrations;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class EyfelSoftSettingsTests
{
    [Test]
    public async Task WhenAnInstalledDostProfileIsLoadedThenItMigratesToTheWorkingEvDunyasiEndpoint()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftDostMigrationTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        byte[] plain = Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new EyfelSoftSettings(
            false, EyfelSoftSettings.LegacyDostApiUrl, SchemaVersion: EyfelSoftSettings.CurrentSchemaVersion)));
        await File.WriteAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat"),
            ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
        EyfelSoftSettings actual = await new EyfelSoftProvider(directory).LoadSettingsAsync();
        Assert.That(actual.EffectiveApiUrl, Is.EqualTo(EyfelSoftSettings.EvDunyasiApiUrl));
        Assert.That(actual.IsActive, Is.False);
    }

    [TestCase("http://www.eyfelsoft.com/api2/sms/developer/evdunyasi.send.php")]
    [TestCase("https://www.eyfelsoft.com/api2/sms/developer/evdunyasi.send.php")]
    public async Task WhenEvDunyasiIsConfiguredThenItsHttpsAddressIsPreserved(string address)
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftEvTests", Guid.NewGuid().ToString("N"));
        await new EyfelSoftProvider(directory).SaveSettingsAsync(new(true, address));
        EyfelSoftSettings actual = await new EyfelSoftProvider(directory).LoadSettingsAsync();
        Assert.That(actual.EffectiveApiUrl, Is.EqualTo(EyfelSoftSettings.EvDunyasiApiUrl));
        Assert.That(actual.UsesEvDunyasiEndpoint, Is.True);
        Assert.That(actual.IsAsmx, Is.False);
    }

    [Test]
    public async Task WhenAjansWebSmsIsSelectedThenItsEndpointAndEncryptedCredentialsArePreserved()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftAjansTests", Guid.NewGuid().ToString("N"));
        EyfelSoftSettings expected = new(true, EyfelSoftSettings.AjansWebSmsApiUrl, "TEST", "test-user", "test-password", "test-vendor");
        await new EyfelSoftProvider(directory).SaveSettingsAsync(expected);
        EyfelSoftSettings actual = await new EyfelSoftProvider(directory).LoadSettingsAsync();
        Assert.That(actual.EffectiveApiUrl, Is.EqualTo(expected.ApiUrl));
        Assert.That(actual.IsAsmx, Is.True);
        Assert.That(actual.ServiceName, Is.EqualTo("AjansWebSMS"));
        Assert.That(actual.Username, Is.EqualTo(expected.Username));
        Assert.That(actual.Password, Is.EqualTo(expected.Password));
        Assert.That(actual.Vendor, Is.EqualTo(expected.Vendor));
        Assert.That(Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat"))),
            Does.Not.Contain("test-password").And.Not.Contain("test-user"));
    }

    [Test]
    public async Task WhenProviderIsRecreatedThenEnabledStatusAndAllCredentialsRemainEncrypted()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftSmsSettingsTests", Guid.NewGuid().ToString("N"));
        EyfelSoftProvider provider = new(directory);
        SmsProviderDraft expected = new(true, EyfelSoftSettings.DefaultApiUrl, "private-password", "TEST",
            "private-user", "vendor-code");
        await provider.SaveAsync(expected, CancellationToken.None);

        SmsProviderDraft actual = await new EyfelSoftProvider(directory).LoadAsync(CancellationToken.None);
        byte[] encrypted = await File.ReadAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat"));

        Assert.Multiple(() =>
        {
            Assert.That(actual, Is.EqualTo(expected));
            Assert.That(Encoding.UTF8.GetString(encrypted), Does.Not.Contain("private-password").And.Not.Contain("private-user"));
            Assert.That(actual.ToString(), Does.Not.Contain("private-password"));
        });
    }

    [Test]
    public async Task WhenOldPhpSettingsAreLoadedThenNoPasswordIsRequiredAndActivityIsPreserved()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftSmsSettingsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        byte[] plain = Encoding.UTF8.GetBytes("""{"IsActive":true,"ApiUrl":"https://sms.example.test/account.send.php","Sender":"TEST"}""");
        await File.WriteAllBytesAsync(Path.Combine(directory, "eyfelsoft.dat"),
            ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
        EyfelSoftProvider provider = new(directory);

        SmsProviderDraft loaded = await provider.LoadAsync(CancellationToken.None);
        await provider.SaveAsync(loaded, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(provider.CanCheckAccount(loaded), Is.True);
            Assert.That(loaded.IsActive, Is.True);
            Assert.That(loaded.Secret, Is.Empty);
            Assert.That(loaded.Sender, Is.EqualTo("TEST"));
        });
    }
}
