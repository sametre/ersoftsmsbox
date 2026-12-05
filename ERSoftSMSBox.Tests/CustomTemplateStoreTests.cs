using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
[SetUICulture("tr-TR")]
public class CustomTemplateStoreTests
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
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    [Test]
    public async Task WhenNothingIsSavedThenThereAreNoTemplates()
        => Assert.That(await new CustomTemplateStore(Path.Combine(directory, "t.json")).LoadAsync(), Is.Empty);

    [Test]
    public async Task WhenTemplatesAreSavedThenTheyLoadInOrderWithBoldText()
    {
        CustomTemplateStore store = new(Path.Combine(directory, "sub", "t.json"));
        string bold = SmsTextStyle.ToBold("İndirim") + " {AdSoyad}";

        await store.SaveAsync([new CustomTemplate(" Kampanya ", bold), new CustomTemplate("Bayram", "İyi bayramlar {AdSoyad}")]);
        IReadOnlyList<CustomTemplate> loaded = await store.LoadAsync();

        Assert.That(loaded, Is.EqualTo(new[] { new CustomTemplate("Kampanya", bold), new CustomTemplate("Bayram", "İyi bayramlar {AdSoyad}") }));
        Assert.That(Directory.GetFiles(Path.Combine(directory, "sub"), "*.tmp"), Is.Empty);
    }

    [TestCase("", "Metin")]
    [TestCase("Ad", "")]
    [TestCase("Ad", "Merhaba {Bilinmeyen}")]
    public void WhenATemplateIsInvalidThenItIsNotSaved(string name, string text)
    {
        CustomTemplateStore store = new(Path.Combine(directory, "t.json"));

        Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync([new CustomTemplate(name, text)]));
        Assert.That(File.Exists(Path.Combine(directory, "t.json")), Is.False);
    }

    [Test]
    public void WhenTwoTemplatesShareANameInAnotherCaseThenSavingIsRefused()
    {
        ArgumentException? error = Assert.Throws<ArgumentException>(() => CustomTemplateStore.Validate(
            [new CustomTemplate("İNDİRİM", "a"), new CustomTemplate("indirim", "b")]));

        Assert.That(error!.Message, Does.Contain("indirim"));
    }

    [Test]
    public void WhenANameIsTooLongThenSavingIsRefused()
        => Assert.Throws<ArgumentException>(() => CustomTemplateStore.Validate(
            [new CustomTemplate(new string('a', CustomTemplateStore.MaxNameLength + 1), "Metin")]));

    [Test]
    public async Task WhenTheFileHasBadEntriesThenOnlyValidOnesLoad()
    {
        string path = Path.Combine(directory, "t.json");
        await File.WriteAllTextAsync(path, """
            [{"Name":"Tamam","Text":"Merhaba {AdSoyad}"},{"Name":"","Text":"x"},{"Name":"TAMAM","Text":"ikinci"},
             {"Name":"Bozuk","Text":"{Yok}"},null,{"Name":"Son","Text":"Son mesaj"}]
            """);

        IReadOnlyList<CustomTemplate> loaded = await new CustomTemplateStore(path).LoadAsync();

        Assert.That(loaded.Select(template => template.Name), Is.EqualTo(new[] { "Tamam", "Son" }));
    }

    [Test]
    public async Task WhenEntriesThisVersionCannotShowAreSavedOverThenTheyAreKeptUnchanged()
    {
        string path = Path.Combine(directory, "t.json");
        await File.WriteAllTextAsync(path, """
            [{"Name":"Tamam","Text":"Merhaba {AdSoyad}"},{"Name":"Gelecek","Text":"{YeniAlan} merhaba"},
             {"Name":5,"Text":"Başka biçim"}]
            """);
        CustomTemplateStore store = new(path);

        List<CustomTemplate> shown = [.. await store.LoadAsync(), new CustomTemplate("Yeni", "Yeni metin")];
        await store.SaveAsync(shown);
        string saved = await File.ReadAllTextAsync(path);

        Assert.That((await store.LoadAsync()).Select(template => template.Name), Is.EqualTo(new[] { "Tamam", "Yeni" }));
        Assert.That(saved, Does.Contain("{YeniAlan} merhaba").And.Contain("\"Name\": 5"));
    }

    [Test]
    public async Task WhenAShownTemplateIsDeletedThenItDoesNotComeBack()
    {
        string path = Path.Combine(directory, "t.json");
        await File.WriteAllTextAsync(path, """[{"Name":"Sil","Text":"Bir"},{"Name":"Kalsın","Text":"İki"}]""");
        CustomTemplateStore store = new(path);

        await store.SaveAsync((await store.LoadAsync()).Where(template => template.Name != "Sil").ToList());

        Assert.That((await store.LoadAsync()).Select(template => template.Name), Is.EqualTo(new[] { "Kalsın" }));
    }

    [Test]
    public async Task WhenTheFileIsUnreadableThenItIsSetAsideBeforeBeingReplaced()
    {
        string path = Path.Combine(directory, "t.json");
        await File.WriteAllTextAsync(path, "[{\"Name\":\"Yarım");
        CustomTemplateStore store = new(path);

        Assert.CatchAsync<System.Text.Json.JsonException>(() => store.LoadAsync());
        await store.SaveAsync([new CustomTemplate("Yeni", "Metin")]);

        string aside = Directory.GetFiles(directory, "t.json.unreadable-*.bak").Single();
        Assert.That(await File.ReadAllTextAsync(aside), Is.EqualTo("[{\"Name\":\"Yarım"));
        Assert.That((await store.LoadAsync()).Single().Name, Is.EqualTo("Yeni"));
    }

    [Test]
    public async Task WhenATemplateHasADateAndDayCountThenTheyAreSavedWithIt()
    {
        CustomTemplateStore store = new(Path.Combine(directory, "t.json"));
        CustomTemplate dated = new("Vade", "Sayın {AdSoyad}") { SendDate = new DateOnly(2026, 12, 20), RepeatDays = 80 };

        await store.SaveAsync([dated, new CustomTemplate("Tarihsiz", "Metin")]);
        IReadOnlyList<CustomTemplate> loaded = await store.LoadAsync();

        Assert.That(loaded, Is.EqualTo(new[] { dated, new CustomTemplate("Tarihsiz", "Metin") }));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(directory, "t.json")), Does.Contain("2026-12-20").And.Not.Contain("null"));
    }

    [TestCase(-1)]
    [TestCase(CustomTemplateStore.MaxRepeatDays + 1)]
    public void WhenTheDayCountIsOutOfRangeThenSavingIsRefused(int days)
        => Assert.Throws<ArgumentException>(() => CustomTemplateStore.Validate([new CustomTemplate("Vade", "Metin") { RepeatDays = days }]));

    [Test]
    public async Task WhenTemplatesAreSavedAgainThenThePreviousFileIsKeptAsBackup()
    {
        string path = Path.Combine(directory, "t.json");
        CustomTemplateStore store = new(path);
        await store.SaveAsync([new CustomTemplate("Eski", "Eski metin")]);

        await store.SaveAsync([new CustomTemplate("Yeni", "Yeni metin")]);

        Assert.That((await new CustomTemplateStore(path + ".bak").LoadAsync()).Single().Name, Is.EqualTo("Eski"));
    }
}
