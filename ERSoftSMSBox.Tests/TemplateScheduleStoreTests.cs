using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
[SetUICulture("tr-TR")]
public class TemplateScheduleStoreTests
{
    private string directory = "";
    private string FilePath => Path.Combine(directory, "template-schedules.json");

    [SetUp]
    public void CreateDirectory()
    {
        directory = Path.Combine(Path.GetTempPath(), "ERSoftSMSBoxTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TearDown]
    public void RemoveDirectory()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    [Test]
    public async Task SchedulesAreSavedAndLoadedAndEmptyOnesAreLeftOut()
    {
        TemplateScheduleStore store = new(FilePath);
        await store.SaveAsync(new Dictionary<string, TemplateSchedule>
        {
            ["Due10"] = new(new DateOnly(2026, 12, 20), 80), ["Overdue"] = new(null, 30), ["Due5"] = TemplateSchedule.None
        });

        IReadOnlyDictionary<string, TemplateSchedule> loaded = await store.LoadAsync();

        Assert.That(loaded, Is.EquivalentTo(new Dictionary<string, TemplateSchedule>
        {
            ["Due10"] = new(new DateOnly(2026, 12, 20), 80), ["Overdue"] = new(null, 30)
        }));
    }

    [Test]
    public async Task BadOrUnknownEntriesAreSkippedOnLoadAndUnknownOnesAreKeptOnSave()
    {
        await File.WriteAllTextAsync(FilePath, """
            {"Due10":{"SendDate":"2026-12-20","RepeatDays":80},"Due5":{"SendDate":"yarın"},"Due15":{"RepeatDays":999},
             "Gelecek":{"RepeatDays":5}}
            """);
        TemplateScheduleStore store = new(FilePath);

        IReadOnlyDictionary<string, TemplateSchedule> loaded = await store.LoadAsync();
        await store.SaveAsync(loaded);

        Assert.That(loaded.Keys, Is.EqualTo(new[] { "Due10" }));
        Assert.That(await File.ReadAllTextAsync(FilePath), Does.Contain("Gelecek"));
    }

    [Test]
    public void ADayCountOutOfRangeIsRefused()
        => Assert.ThrowsAsync<ArgumentException>(() => new TemplateScheduleStore(FilePath).SaveAsync(
            new Dictionary<string, TemplateSchedule> { ["Due10"] = new(null, TemplateSchedule.MaxRepeatDays + 1) }));
}
