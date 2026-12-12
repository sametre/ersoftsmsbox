using System.Text.Json;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class UpgradePreferenceTests
{
    [Test]
    public async Task LegacyHoursOnlySettingsEnableDueRemindersWithoutRewritingUserPreferences()
    {
        string path = Path.Combine(NewDirectory(), "settings.json");
        string original = """{"RepeatDays":3,"StartTime":"10:59:00","EndTime":"18:00:00","ExtraSetting":"keep"}""";
        await File.WriteAllTextAsync(path, original);
        var store = new ReminderSettingsStore(path);
        var loaded = await store.EnableContinuousOnUpgradeAsync();
        Assert.That(loaded.Enabled && loaded.DueRemindersEnabled, Is.True);
        Assert.That(loaded.RepeatDays, Is.EqualTo(3));
        Assert.That(loaded.StartTime, Is.EqualTo(new TimeOnly(10,59)));
        Assert.That(loaded.EndTime, Is.EqualTo(new TimeOnly(18,0)));
        Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo(original));
    }

    [Test]
    public async Task MissingMasterSwitchDoesNotOverrideAnExplicitDueOptOut()
    {
        string path = Path.Combine(NewDirectory(), "settings.json");
        await File.WriteAllTextAsync(path, """{"DueRemindersEnabled":false,"PaymentThanksEnabled":false}""");
        Assert.That((await new ReminderSettingsStore(path).LoadAsync()).Enabled, Is.False);
    }

    [Test]
    public async Task StartupOfNewVersionPreservesOldSettingsByteForByte()
    {
        string directory = NewDirectory(); string path = Path.Combine(directory, "reminder-settings.json");
        var store = new ReminderSettingsStore(path);
        await store.SaveAsync(new() { Enabled = false, PaymentThanksEnabled = false, StartWithWindows = false,
            RepeatDays = 7, StartTime = new(11, 15), EndTime = new(16, 45), IncludeExecution = false,
            TuesdayCampaignEnabled = false, OfficeAutomationPolicy = false, ContinuousActivationVersion = 0 });
        byte[] original = await File.ReadAllBytesAsync(path);
        UserDataBackup.SnapshotOnVersionChange(directory, "1.0.37", new DateTime(2026, 12, 12, 10, 0, 0));
        var loaded = await store.EnableContinuousOnUpgradeAsync();
        Assert.That(await File.ReadAllBytesAsync(path), Is.EqualTo(original));
        Assert.That(loaded.RepeatDays, Is.EqualTo(7));
        Assert.That(loaded.Enabled || loaded.PaymentThanksEnabled || loaded.StartWithWindows, Is.False);
    }

    [Test]
    public async Task UpgradeDoesNotReplaceSavedLegacyTextOrRestoreDeletedTemplates()
    {
        string path = Path.Combine(NewDirectory(), "templates.json");
        string original = JsonSerializer.Serialize(new Dictionary<string, string> { ["Due10"] = MessageTemplateStore.LegacyDueDefault,
            ["BirthdayToday"] = "Özel metin {BilinmeyenAlan}", ["PaymentThanks"] = "", ["Campaign"] = "Kendi kampanyam {AdSoyad}" });
        await File.WriteAllTextAsync(path, original);
        var store = new MessageTemplateStore(path);
        await store.EnsureAutomaticDefaultsAsync();
        var loaded = await store.LoadAsync();
        Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo(original));
        Assert.That(loaded["Due10"], Is.EqualTo(MessageTemplateStore.LegacyDueDefault));
        Assert.That(loaded["PaymentThanks"], Is.Empty);
        Assert.That(loaded["BirthdayToday"], Is.EqualTo("Özel metin {BilinmeyenAlan}"));
    }

    [Test]
    public async Task LoadingOldPlansPreservesTheExplicitZeroBalanceChoice()
    {
        string path = Path.Combine(NewDirectory(), "plans.json");
        AutomaticSmsPlan plan = new() { Name = "Bakiye 0", DatabaseScope = "scope", Balance = SmsBalanceFilter.Zero,
            BalancePolicyVersion = 0, Template = "Merhaba {AdSoyad}" };
        string original = JsonSerializer.Serialize(new[] { plan }); await File.WriteAllTextAsync(path, original);
        var loaded = await new AutomaticSmsPlanStore(path).LoadAsync();
        Assert.That(loaded.Single().Balance, Is.EqualTo(SmsBalanceFilter.Zero));
        Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo(original));
    }

    [Test]
    public async Task NewerUnknownSettingsSurviveAnExplicitPreferenceSave()
    {
        string path = Path.Combine(NewDirectory(), "settings.json");
        await File.WriteAllTextAsync(path, """{"Enabled":false,"ExtraUserPreference":{"color":"green"},"RepeatDays":7}""");
        var store = new ReminderSettingsStore(path);
        await store.UpdateAsync(current => current with { IncludeLegal = false });
        using JsonDocument saved = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        Assert.That(saved.RootElement.GetProperty("ExtraUserPreference").GetProperty("color").GetString(), Is.EqualTo("green"));
        Assert.That(saved.RootElement.GetProperty("RepeatDays").GetInt32(), Is.EqualTo(7));
    }
    private static string NewDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "ERSoftUpgradePreserve", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path); return path;
    }
}
