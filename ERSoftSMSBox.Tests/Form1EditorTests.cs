using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
[SetUICulture("tr-TR")]
public class Form1EditorTests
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

    private string CustomPath => Path.Combine(directory, "custom-templates.json");

    [Test]
    public void WhenBoldIsClickedWithoutASelectionThenTheWholeMessageIsBoldAndStillPersonalized()
    {
        using Form1 form = Open("NewSms");
        MemoEdit message = Find<MemoEdit>(form, "NewSmsMessage");
        message.Text = "Merhaba {AdSoyad}";

        Find<SimpleButton>(form, "NewSmsBold").PerformClick();

        Assert.Multiple(() =>
        {
            Assert.That(message.Text, Is.EqualTo(SmsTextStyle.ToBold("Merhaba ") + "{AdSoyad}"));
            Assert.That(Editor(form, "NewSms").SampleText, Does.Contain("Ayşe Yılmaz"));
            Assert.That(Find<LabelControl>(form, "NewSmsEditorInfo").Text, Does.Contain("Unicode"));
        });
    }

    [Test]
    public void WhenOnlyAWordIsSelectedThenOnlyThatWordBecomesBoldAndPlainUndoesIt()
    {
        using Form1 form = Open("NewSms");
        MemoEdit message = Find<MemoEdit>(form, "NewSmsMessage");
        message.Text = "Büyük indirim başladı";
        message.Select(6, 7);

        Find<SimpleButton>(form, "NewSmsBold").PerformClick();
        string bold = message.Text;
        message.SelectionLength = 0;
        Find<SimpleButton>(form, "NewSmsPlain").PerformClick();

        Assert.That(bold, Is.EqualTo("Büyük " + SmsTextStyle.ToBold("indirim") + " başladı"));
        Assert.That(message.Text, Is.EqualTo("Büyük indirim başladı"));
    }

    [Test]
    public void WhenTurkishLettersAreRemovedThenTheMessageUsesTheStandardAlphabet()
    {
        using Form1 form = Open("BulkSms");
        MemoEdit message = Find<MemoEdit>(form, "BulkSmsMessage");
        message.Text = "Sayın {AdSoyad}, ödemeniz için teşekkürler.";

        Find<SimpleButton>(form, "BulkSmsLatin").PerformClick();

        Assert.That(message.Text, Is.EqualTo("Sayin {AdSoyad}, odemeniz icin tesekkurler."));
        Assert.That(Find<LabelControl>(form, "BulkSmsEditorInfo").Text, Does.Contain("standart"));
    }

    [Test]
    public void WhenAFieldIsPickedThenItIsInsertedAtTheCaret()
    {
        using Form1 form = Open("NewSms");
        MemoEdit message = Find<MemoEdit>(form, "NewSmsMessage");
        message.Text = "Borcunuz  TL";
        message.SelectionStart = 9;
        ComboBoxEdit fields = Find<ComboBoxEdit>(form, "NewSmsFields");

        fields.SelectedIndex = fields.Properties.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == "Borç tutarı");
        UiTestPump.DoEvents();

        Assert.That(message.Text, Is.EqualTo("Borcunuz {Borc} TL"));
        Assert.That(fields.EditValue, Is.Null);
    }

    [Test]
    public void WhenTheMessageHasAnUnknownFieldThenTheSampleShowsAWarning()
    {
        using Form1 form = Open("NewSms");

        Find<MemoEdit>(form, "NewSmsMessage").Text = "Merhaba {Isim}";

        Assert.That(Editor(form, "NewSms").IsWarning, Is.True);
        Assert.That(Editor(form, "NewSms").SampleText, Does.Contain("{AdSoyad}"));
    }

    [Test]
    public void WhenALongMessageIsTypedThenTheCounterShowsTheParts()
    {
        using Form1 form = Open("NewSms");
        Find<TextEdit>(form, "NewSmsManualPhone").Text = "0532 123 45 67";

        Find<MemoEdit>(form, "NewSmsMessage").Text = new string('a', 200);

        Assert.That(Find<LabelControl>(form, "NewSmsCounter").Text, Does.Contain("1 alıcı").And.Contain("2 SMS"));
    }

    [Test]
    public void WhenAMessageIsSavedAsATemplateThenEveryComposerOffersIt()
    {
        using Form1 form = Open("BulkSms");
        form.TemplateNamePromptOverride = _ => "Kampanya";
        form.ConfirmReplaceOverride = _ => true;
        string text = SmsTextStyle.ToBold("Yaz indirimi") + " {AdSoyad}";
        Find<MemoEdit>(form, "BulkSmsMessage").Text = text;

        Find<SimpleButton>(form, "BulkSmsSaveTemplate").PerformClick();
        PumpUntil(() => File.Exists(CustomPath));
        form.Ribbon.Items["NewSms"].PerformClick();
        ComboBoxEdit picker = Find<ComboBoxEdit>(form, "NewSmsTemplate");
        picker.SelectedIndex = picker.Properties.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == "Şablonum: Kampanya");

        Assert.Multiple(() =>
        {
            Assert.That(Find<MemoEdit>(form, "NewSmsMessage").Text, Is.EqualTo(text));
            Assert.That(Find<Control>(form, "statusBulkSms").Text, Does.Contain("Kampanya"));
            Assert.That(File.ReadAllText(CustomPath), Does.Contain("Kampanya"));
        });
    }

    [Test]
    public void WhenATemplateNameIsTakenThenItIsOnlyReplacedAfterConfirmation()
    {
        File.WriteAllText(CustomPath, """[{"Name":"Kampanya","Text":"Eski metin"}]""");
        using Form1 form = Open("NewSms");
        form.TemplateNamePromptOverride = _ => "kampanya";
        List<string> questions = [];
        form.ConfirmReplaceOverride = question => { questions.Add(question); return false; };
        Find<MemoEdit>(form, "NewSmsMessage").Text = "Yeni metin";

        Find<SimpleButton>(form, "NewSmsSaveTemplate").PerformClick();
        PumpUntil(() => questions.Count > 0);
        UiTestPump.DoEvents();

        Assert.That(questions.Single(), Does.Contain("zaten var"));
        Assert.That(File.ReadAllText(CustomPath), Does.Contain("Eski metin"));
        Assert.That(Find<Control>(form, "statusNewSms").Text, Does.Contain("kaydedilmedi"));
    }

    [Test]
    public void WhenATemplateIsCreatedRenamedAndSavedOnTheTemplateScreenThenItIsStored()
    {
        using Form1 form = Open("Templates");
        PumpUntil(() => Find<ListBoxControl>(form, "templateList").ItemCount > 0);

        Find<SimpleButton>(form, "templateNew").PerformClick();
        Find<TextEdit>(form, "templateName").Text = "Hatırlatma";
        Find<MemoEdit>(form, "templateEditor").Text = "Sayın {AdSoyad}, {Borc} TL borcunuz var.";
        Find<SimpleButton>(form, "templateSave").PerformClick();
        PumpUntil(() => File.Exists(CustomPath));

        ListBoxControl list = Find<ListBoxControl>(form, "templateList");
        Assert.Multiple(() =>
        {
            Assert.That(list.SelectedItem?.ToString(), Is.EqualTo("Şablonum: Hatırlatma"));
            Assert.That(Saved(), Is.EqualTo(new[] { new CustomTemplate("Hatırlatma", "Sayın {AdSoyad}, {Borc} TL borcunuz var.") }));
            Assert.That(Find<ComboBoxEdit>(form, "NewSmsTemplate").Properties.Items.Cast<object>().Select(item => item.ToString()),
                Does.Contain("Şablonum: Hatırlatma"));
        });
    }

    [Test]
    public void WhenATemplateUsedByAPlanAndAnSmsScreenIsRenamedThenBothShowTheNewName()
    {
        File.WriteAllText(CustomPath, """[{"Name":"Vade","Text":"Vade metni {AdSoyad}"}]""");
        AutomaticSmsPlanStore plans = new(Path.Combine(directory, "automatic-sms-plans.json"));
        ReminderSettingsStore preferences=new(Path.Combine(directory,"reminder-settings.json"));
        preferences.SaveAsync(new(){PaymentThanksTemplateKey="Custom:Vade"}).GetAwaiter().GetResult();
        plans.SaveAsync([new AutomaticSmsPlan { Name = "Vade planı", DatabaseScope = "db", Template = "Vade metni {AdSoyad}", TemplateKey = "Custom:Vade" },
            new AutomaticSmsPlan { Name = "Serbest", DatabaseScope = "db", Template = "Serbest {AdSoyad}" }]).GetAwaiter().GetResult();
        using Form1 form = Open("Templates");
        form.ConfirmReplaceOverride = _ => true;
        ListBoxControl list = Find<ListBoxControl>(form, "templateList");
        PumpUntil(() => list.Items.Cast<object>().Any(item => item.ToString() == "Şablonum: Vade"));
        ComboBoxEdit picker = Find<ComboBoxEdit>(form, "NewSmsTemplate");
        picker.SelectedIndex = picker.Properties.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == "Şablonum: Vade");
        list.SelectedIndex = list.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == "Şablonum: Vade");

        // Typed letter by letter: every step is one rename of the same saved template.
        Find<TextEdit>(form, "templateName").Text = "Vade h";
        Find<TextEdit>(form, "templateName").Text = "Vade hatırlatma";
        Find<SimpleButton>(form, "templateSave").PerformClick();
        PumpUntil(() => plans.LoadAsync().GetAwaiter().GetResult()[0].TemplateKey == "Custom:Vade hatırlatma");
        PumpUntil(()=>Find<SimpleButton>(form,"templateSave").Enabled);

        Assert.Multiple(() =>
        {
            Assert.That(plans.LoadAsync().GetAwaiter().GetResult()[1].TemplateKey, Is.Null);
            Assert.That(preferences.LoadAsync().GetAwaiter().GetResult().PaymentThanksTemplateKey,Is.EqualTo("Custom:Vade hatırlatma"));
            Assert.That(picker.SelectedItem?.ToString(), Is.EqualTo("Şablonum: Vade hatırlatma"));
            Assert.That(Find<MemoEdit>(form, "NewSmsMessage").Text, Is.EqualTo("Vade metni {AdSoyad}"));
            Assert.That(Find<Control>(form, "statusTemplates").Text, Is.EqualTo("Şablonlar kaydedildi."));
        });
    }

    [Test]
    public void WhenACustomTemplateIsDeletedThenItIsGoneAfterSaving()
    {
        File.WriteAllText(CustomPath, """[{"Name":"Sil beni","Text":"Metin"},{"Name":"Kalsın","Text":"Metin 2"}]""");
        using Form1 form = Open("Templates");
        form.ConfirmReplaceOverride = _ => true;
        ListBoxControl list = Find<ListBoxControl>(form, "templateList");
        PumpUntil(() => list.Items.Cast<object>().Any(item => item.ToString() == "Şablonum: Sil beni"));
        list.SelectedIndex = list.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == "Şablonum: Sil beni");

        Find<SimpleButton>(form, "templateDelete").PerformClick();
        Find<SimpleButton>(form, "templateSave").PerformClick();
        PumpUntil(() => Saved().Count == 1);

        Assert.That(list.Items.Cast<object>().Select(item => item.ToString()), Does.Not.Contain("Şablonum: Sil beni").And.Contain("Şablonum: Kalsın"));
    }

    [Test]
    public void WhenTheUsersTemplateFileCannotBeReadThenSavingDoesNotOverwriteIt()
    {
        const string own = """[{"Name":"Benim","Text":"Kendi metnim {AdSoyad}"}]""";
        File.WriteAllText(CustomPath, own);
        Form1 form;
        using (new FileStream(CustomPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            form = Open("Templates");
        }
        using (form)
        {
            Find<SimpleButton>(form, "templateNew").PerformClick();
            Find<SimpleButton>(form, "templateSave").PerformClick();
            PumpUntil(() => Find<SimpleButton>(form, "templateSave").Enabled);

            Assert.That(File.ReadAllText(CustomPath), Is.EqualTo(own));
            Assert.That(Find<Control>(form, "statusTemplates").Text, Does.Contain("korunuyor"));
        }
    }

    [Test]
    public void WhenTemplatesWereSavedBeforeThenBulkSmsShowsTheSavedTextInsteadOfTheBuiltInOne()
    {
        File.WriteAllText(Path.Combine(directory, "templates.json"), """{"AllCustomers":"Güncel toplu metin {AdSoyad}"}""");

        using Form1 form = Open("BulkSms");
        PumpUntil(() => Find<MemoEdit>(form, "BulkSmsMessage").Text == "Güncel toplu metin {AdSoyad}");

        Assert.That(Find<ComboBoxEdit>(form, "BulkSmsTemplate").SelectedItem?.ToString(),
            Does.Contain(MessageCategory.Find("AllCustomers").Name));
    }

    [Test]
    public void WhenTheShownTemplateIsEditedAndSavedThenTheSmsScreensFollowItButKeepTypedMessages()
    {
        using Form1 form = Open("Templates");
        ListBoxControl list = Find<ListBoxControl>(form, "templateList");
        PumpUntil(() => list.ItemCount > 0);
        Find<MemoEdit>(form, "NewSmsMessage").Text = "Elle yazdığım mesaj";
        list.SelectedIndex = 0;

        Find<MemoEdit>(form, "templateEditor").Text = "Yeni toplu metin {AdSoyad}";
        Find<SimpleButton>(form, "templateSave").PerformClick();
        PumpUntil(() => Find<MemoEdit>(form, "BulkSmsMessage").Text == "Yeni toplu metin {AdSoyad}");

        Assert.That(Find<MemoEdit>(form, "NewSmsMessage").Text, Is.EqualTo("Elle yazdığım mesaj"));
    }

    [Test]
    public void WhenADateAndDayCountAreSetOnAUserTemplateThenTheyAreSaved()
    {
        using Form1 form = Open("Templates");
        ListBoxControl list = Find<ListBoxControl>(form, "templateList");
        PumpUntil(() => list.ItemCount > 0);
        Find<SimpleButton>(form, "templateNew").PerformClick();
        Find<TextEdit>(form, "templateName").Text = "Vade";
        Find<MemoEdit>(form, "templateEditor").Text = "Sayın {AdSoyad}, borcunuz {Borc} TL.";
        Find<DateEdit>(form, "templateSendDate").EditValue = new DateTime(2026, 12, 20);
        Find<SpinEdit>(form, "templateRepeatDays").EditValue = 80m;
        Find<SimpleButton>(form, "templateSave").PerformClick();
        PumpUntil(() => File.Exists(CustomPath));

        CustomTemplate saved = Saved().Single();
        Assert.That(saved.SendDate, Is.EqualTo(new DateOnly(2026, 12, 20)));
        Assert.That(saved.RepeatDays, Is.EqualTo(80));
    }

    [Test]
    public void WhenADateAndDayCountAreSetOnADueTemplateThenTheyAreSavedForAutomaticSending()
    {
        using Form1 form = Open("Templates");
        ListBoxControl list = Find<ListBoxControl>(form, "templateList");
        PumpUntil(() => list.ItemCount > 0);
        list.SelectedIndex = list.Items.Cast<object>().ToList().FindIndex(item => item.ToString()!.Contains(MessageCategory.Find("Due10").Name));
        UiTestPump.DoEvents();
        DateEdit date = Find<DateEdit>(form, "templateSendDate");
        Assert.That(date.Enabled, Is.True);
        Assert.That(Find<LabelControl>(form, "templateScheduleHint").Text, Does.Contain("vade grubundaki"));
        date.EditValue = new DateTime(2026, 12, 20);
        Find<SpinEdit>(form, "templateRepeatDays").EditValue = 80m;
        Find<SimpleButton>(form, "templateSave").PerformClick();
        string path = Path.Combine(directory, "template-schedules.json");
        PumpUntil(() => File.Exists(path));

        TemplateSchedule saved = new TemplateScheduleStore(path).LoadAsync().GetAwaiter().GetResult()["Due10"];
        Assert.That(saved, Is.EqualTo(new TemplateSchedule(new DateOnly(2026, 12, 20), 80)));

        list.SelectedIndex = list.Items.Cast<object>().ToList().FindIndex(item => item.ToString()!.StartsWith("Hazır: ", StringComparison.Ordinal));
        UiTestPump.DoEvents();
        Assert.That(date.Enabled, Is.False);
        Assert.That(date.EditValue, Is.Null);
    }

    [Test]
    public void WhenAPresetIsSelectedThenItCanBeCopiedButNotEdited()
    {
        using Form1 form = Open("Templates");
        ListBoxControl list = Find<ListBoxControl>(form, "templateList");
        PumpUntil(() => list.ItemCount > 0);
        int preset = list.Items.Cast<object>().ToList().FindIndex(item => item.ToString()!.StartsWith("Hazır: ", StringComparison.Ordinal));
        list.SelectedIndex = preset;

        Assert.That(Find<MemoEdit>(form, "templateEditor").Properties.ReadOnly, Is.True);
        Assert.That(Find<SimpleButton>(form, "templateDelete").Enabled, Is.True);
        Find<SimpleButton>(form, "templateCopy").PerformClick();

        Assert.That(list.SelectedItem?.ToString(), Does.StartWith("Şablonum: ").And.EndWith("(kopya)"));
        Assert.That(Find<MemoEdit>(form, "templateEditor").Properties.ReadOnly, Is.False);
    }

    [Test]
    public void WhenTheCategoryTemplateIsEditedWithTheEditorThenTheCustomersScreenUsesIt()
    {
        using Form1 form = Open("Templates");
        ListBoxControl list = Find<ListBoxControl>(form, "templateList");
        PumpUntil(() => list.ItemCount > 0);
        list.SelectedIndex = 0;
        string category = list.SelectedItem!.ToString()!["Kategori: ".Length..];

        Find<MemoEdit>(form, "templateEditor").Text = "Sayın {AdSoyad}";
        Find<SimpleButton>(form, "templateBold").PerformClick();
        form.Ribbon.Items["Customers"].PerformClick();
        ComboBoxEdit categories = Find<ComboBoxEdit>(form, "editCustomerCategory");
        categories.SelectedIndex = categories.Properties.Items.Cast<object>().ToList().FindIndex(item => item.ToString() == category);

        Assert.That(Find<MemoEdit>(form, "customerTemplate").Text, Is.EqualTo(SmsTextStyle.ToBold("Sayın ") + "{AdSoyad}"));
    }

    [Test]
    public void DeletedCategoryAndPresetStayDeletedAfterReopening()
    {
        using (Form1 form = Open("Templates"))
        {
            form.ConfirmReplaceOverride = _ => true;
            ListBoxControl list = Find<ListBoxControl>(form, "templateList");
            list.SelectedIndex = 0;
            Find<SimpleButton>(form, "templateDelete").PerformClick();
            list.SelectedIndex = list.Items.Cast<object>().ToList().FindIndex(item => item.ToString()!.StartsWith("Hazır: ", StringComparison.Ordinal));
            Find<SimpleButton>(form, "templateDelete").PerformClick();
            Find<SimpleButton>(form, "templateSave").PerformClick();
            PumpUntil(() => File.Exists(CustomPath));
        }
        using Form1 reopened = Open("Templates");
        ListBoxControl reloaded = Find<ListBoxControl>(reopened, "templateList");
        Assert.That(reloaded.ItemCount, Is.EqualTo(MessageCategory.WithTemplates.Count() + SmsPresets.All.Count - 2));
        Assert.That(Find<SimpleButton>(reopened, "templateRestore").Enabled, Is.True);
        Find<SimpleButton>(reopened, "templateRestore").PerformClick();
        Assert.That(reloaded.ItemCount, Is.EqualTo(MessageCategory.WithTemplates.Count() + SmsPresets.All.Count));
    }

    [Test]
    public void SavingDueTemplateAloneActivatesAutomaticSendingWithDefaultWindow()
    {
        using Form1 form = Open("Templates");
        ListBoxControl list = Find<ListBoxControl>(form, "templateList");
        list.SelectedIndex = 2;
        Find<MemoEdit>(form, "templateEditor").Text = "Hatırlatma {AdSoyad}";
        Find<SimpleButton>(form, "templateSave").PerformClick();
        string settingsFile = Path.Combine(directory, "reminder-settings.json");
        PumpUntil(() => File.Exists(settingsFile) && Find<SimpleButton>(form, "templateSave").Enabled);
        ReminderSettings settings = new ReminderSettingsStore(settingsFile).LoadAsync().GetAwaiter().GetResult();
        Assert.That(settings.Enabled, Is.True);
        Assert.That(settings.StartTime, Is.EqualTo(new TimeOnly(10, 0)));
        Assert.That(settings.EndTime, Is.EqualTo(new TimeOnly(18, 0)));
    }

    private Form1 Open(string screen)
    {
        Form1 form = new();
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")), new CustomTemplateStore(CustomPath));
        form.Show();
        form.Ribbon.Items[screen].PerformClick();
        PumpUntil(() => form.TemplatesCompletion.IsCompleted);
        return form;
    }

    private static void PumpUntil(Func<bool> condition)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) Assert.Fail("Timed out waiting for the screen.");
            UiTestPump.DoEvents();
            Thread.Sleep(10);
        }
        UiTestPump.DoEvents();
    }

    private IReadOnlyList<CustomTemplate> Saved() => new CustomTemplateStore(CustomPath).LoadAsync().GetAwaiter().GetResult();

    private static SmsMessageEditor Editor(Form1 form, string prefix) => Find<SmsMessageEditor>(form, prefix + "Editor");

    private static T Find<T>(Form1 form, string name) where T : Control
        => form.Controls.Find(name, true).OfType<T>().Single();
}
