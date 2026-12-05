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
}
