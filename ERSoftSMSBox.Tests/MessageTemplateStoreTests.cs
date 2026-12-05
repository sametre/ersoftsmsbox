using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class MessageTemplateStoreTests
{
    private string directory = "";

    [SetUp]
    public void CreateDirectory()
    {
        directory = Path.Combine(Path.GetTempPath(), "ERSoftSMSBoxTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
    }

    [TearDown]
    public void RemoveDirectory()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }
    }

    [Test]
    public async Task WhenNothingIsSavedThenEveryTemplateCategoryHasADefault()
    {
        MessageTemplateStore store = new(Path.Combine(directory, "templates.json"));

        IReadOnlyDictionary<string, string> templates = await store.LoadAsync();

        Assert.That(templates.Keys, Is.EquivalentTo(MessageCategory.WithTemplates.Select(category => category.Key)));
    }

    [Test]
    public void WhenDefaultsAreRenderedThenDueTemplateUsesDaysAndBalance()
    {
        string template = MessageTemplateStore.DefaultFor(MessageCategory.Find("Due15"));

        Assert.That(template, Does.Contain("{Gun}").And.Contain("{Borc}").And.Contain("{AdSoyad}"));
    }

    [Test]
    public async Task WhenTemplatesAreSavedThenTheyAreLoadedBack()
    {
        MessageTemplateStore store = new(Path.Combine(directory, "templates.json"));
        Dictionary<string, string> templates = new((await store.LoadAsync()).ToDictionary(pair => pair.Key, pair => pair.Value))
        {
            ["BirthdayToday"] = "Nice {AdSoyad} {DogumGunu}"
        };

        await store.SaveAsync(templates);
        IReadOnlyDictionary<string, string> loaded = await store.LoadAsync();

        Assert.That(loaded["BirthdayToday"], Is.EqualTo("Nice {AdSoyad} {DogumGunu}"));
    }

    [Test]
    public void WhenTemplateHasUnknownPlaceholderThenSaveIsRejected()
    {
        MessageTemplateStore store = new(Path.Combine(directory, "templates.json"));

        Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(new Dictionary<string, string> { ["Due5"] = "{Unknown}" }));
    }

    [Test]
    public void WhenCategoryKeyIsUnknownThenSaveIsRejected()
    {
        MessageTemplateStore store = new(Path.Combine(directory, "templates.json"));

        Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(new Dictionary<string, string> { ["Nope"] = "Text" }));
    }

    [Test]
    public async Task WhenSavedFileContainsInvalidEntriesThenDefaultsAreUsedForThem()
    {
        string path = Path.Combine(directory, "templates.json");
        await File.WriteAllTextAsync(path, """{"Due5":"","Unknown":"x","Due10":"Custom {Gun}"}""");
        MessageTemplateStore store = new(path);

        IReadOnlyDictionary<string, string> templates = await store.LoadAsync();

        Assert.Multiple(() =>
        {
            Assert.That(templates["Due5"], Is.Empty);
            Assert.That(templates["Due10"], Is.EqualTo("Custom {Gun}"));
            Assert.That(templates.ContainsKey("Unknown"), Is.False);
        });
    }

    [Test]
    public async Task WhenKeysFromAnotherVersionAreSavedOverThenTheyAreKeptUnchanged()
    {
        string path = Path.Combine(directory, "templates.json");
        await File.WriteAllTextAsync(path, """{"Due10":"Özel {AdSoyad}","Due7":"Eski grup {AdSoyad}","Preset:Kaldırılan":"Metin"}""");
        MessageTemplateStore store = new(path);

        await store.SaveAsync(await store.LoadAsync());
        Dictionary<string, string> saved = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(path))!;

        Assert.That((await store.LoadAsync())["Due10"], Is.EqualTo("Özel {AdSoyad}"));
        Assert.That(saved["Due7"], Is.EqualTo("Eski grup {AdSoyad}"));
        Assert.That(saved["Preset:Kaldırılan"], Is.EqualTo("Metin"));
    }

    [Test]
    public async Task WhenOneSavedValueCannotBeReadThenTheOthersStillLoad()
    {
        string path = Path.Combine(directory, "templates.json");
        await File.WriteAllTextAsync(path, """{"Due10":"Özel {AdSoyad}","Due15":5}""");

        IReadOnlyDictionary<string, string> templates = await new MessageTemplateStore(path).LoadAsync();

        Assert.That(templates["Due10"], Is.EqualTo("Özel {AdSoyad}"));
        Assert.That(templates["Due15"], Is.EqualTo(MessageTemplateStore.DefaultFor(MessageCategory.Find("Due15"))));
    }

    [Test]
    public async Task WhenADeletedPresetIsRestoredThenItIsNotKeptDeleted()
    {
        string path = Path.Combine(directory, "templates.json");
        string preset = MessageTemplateStore.PresetKey(SmsPresets.All[0].Name);
        MessageTemplateStore store = new(path);
        await store.SaveAsync(new Dictionary<string, string> { [preset] = "" });

        Dictionary<string, string> restored = new(await store.LoadAsync());
        restored.Remove(preset);
        await store.SaveAsync(restored);

        Assert.That((await store.LoadAsync()).ContainsKey(preset), Is.False);
    }

    [Test]
    public async Task WhenTheFileIsUnreadableThenItIsSetAsideBeforeBeingReplaced()
    {
        string path = Path.Combine(directory, "templates.json");
        await File.WriteAllTextAsync(path, "{\"Due10\":");
        MessageTemplateStore store = new(path);

        await store.SaveAsync(new Dictionary<string, string> { ["Due10"] = "Yeni {AdSoyad}" });

        Assert.That(await File.ReadAllTextAsync(Directory.GetFiles(directory, "templates.json.unreadable-*.bak").Single()),
            Is.EqualTo("{\"Due10\":"));
    }
}
