using System.Threading;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
[SetUICulture("tr-TR")]
public class Form1SearchTests
{
    [TestCase("Customers", "customerGrid")]
    [TestCase("NewSms", "NewSmsGrid")]
    [TestCase("BulkSms", "BulkSmsGrid")]
    public void WhenANameIsTypedWithoutTurkishLettersThenTheCustomerIsFound(string screen, string gridName)
    {
        using Form1 form = Open(screen);
        GridView view = Load(form, gridName, Recipients());

        form.SearchBox(screen).Text = "ayse yil";

        Assert.That(Shown(view).Select(row => row.CustomerCode), Is.EqualTo(new[] { "C1" }));
    }

    [TestCase("0533 111 22 33", "C3")]
    [TestCase("+90 (532) 987-65-43", "C1")]
    [TestCase("5321234567", "C2")]
    [TestCase("987 65", "C1")]
    public void WhenAPhoneIsTypedInAnyFormatThenItsCustomerIsFound(string typed, string expected)
    {
        using Form1 form = Open("NewSms");
        GridView view = Load(form, "NewSmsGrid", Recipients());

        form.SearchBox("NewSms").Text = typed;

        Assert.That(Shown(view).Select(row => row.CustomerCode), Is.EqualTo(new[] { expected }));
    }

    [Test]
    public void WhenTheSearchIsClearedThenEveryRowIsShownAgain()
    {
        using Form1 form = Open("NewSms");
        GridView view = Load(form, "NewSmsGrid", Recipients());
        form.SearchBox("NewSms").Text = "MEHMET işik";
        Assert.That(view.DataRowCount, Is.EqualTo(1));

        form.SearchBox("NewSms").Text = "";

        Assert.That(view.DataRowCount, Is.EqualTo(3));
    }

    [Test]
    public void WhenNothingMatchesThenTheListIsEmptyAndTheSearchBoxStaysUsable()
    {
        using Form1 form = Open("Customers");
        GridView view = Load(form, "customerGrid", Recipients());
        TextEdit box = form.SearchBox("Customers");

        box.Text = "zeynep";

        Assert.Multiple(() =>
        {
            Assert.That(view.DataRowCount, Is.Zero);
            Assert.That(box.Enabled, Is.True);
            Assert.That(box.Properties.NullValuePrompt, Does.Contain("telefon"));
        });
    }

    [Test]
    public void WhenAPhoneBookEntryIsSearchedThenNameAndDescriptionMatch()
    {
        using Form1 form = Open("PhoneBook");
        GridView view = (GridView)Find<GridControl>(form, "phoneGrid").MainView;
        view.GridControl.DataSource = new List<PhoneEntry>
        {
            new("O1", "Merkez", "C1", "AYŞE YILMAZ", "Cep", "05329876543"),
            new("O1", "Merkez", "C2", "Ali Kaya", "İş", "02121234567"),
            new("O2", "Şube", "C3", "Mehmet Işık", "Ev", "02161112233")
        };
        view.GridControl.ForceInitialize();

        form.SearchBox("PhoneBook").Text = "isik ev";

        Assert.That(view.DataRowCount, Is.EqualTo(1));
        Assert.That(((PhoneEntry)view.GetRow(0)).CustomerCode, Is.EqualTo("C3"));
    }

    [Test]
    public void WhenSentMessagesAreSearchedThenTurkishNamesMatchImmediately()
    {
        using Form1 form = Open("SentSms");
        GridControl grid = Find<GridControl>(form, "sentDetailGrid");
        grid.DataSource = new List<SentMessage>
        {
            new("C1", "AYŞE YILMAZ", "O1", "Merkez", "05329876543", "Cep", 0, null, DateTime.Today, "12:00", "1"),
            new("C2", "Mehmet Işık", "O1", "Merkez", "05321112233", "Cep", 0, null, DateTime.Today, "12:01", "2")
        };
        grid.ForceInitialize();
        form.SearchBox("SentSms").Text = "ayse yil";
        GridView view = (GridView)grid.MainView;
        Assert.That(view.DataRowCount, Is.EqualTo(1));
        Assert.That(view.GetRowCellValue(0, "CustomerCode"), Is.EqualTo("C1"));
        form.SearchBox("SentSms").Text = "";
        Assert.That(view.DataRowCount, Is.EqualTo(2));
    }

    [Test]
    public void WhenBulkRowsAreCheckedThenSearchingAnotherCustomerKeepsThemChecked()
    {
        using Form1 form = Open("BulkSms");
        GridView view = Load(form, "BulkSmsGrid", Recipients());
        view.SelectRow(0);
        TextEdit box = form.SearchBox("BulkSms");

        box.Text = "mehmet";
        Assert.That(view.DataRowCount, Is.EqualTo(1));
        view.SelectRow(0);
        Find<MemoEdit>(form, "BulkSmsMessage").Text = "Merhaba {AdSoyad}";
        Find<SimpleButton>(form, "BulkSmsPrepare").PerformClick();
        string preview = Find<MemoEdit>(form, "BulkSmsPreview").Text;
        string recipient = Find<LabelControl>(form, "BulkSmsRecipient").Text;
        box.Text = "";

        Assert.Multiple(() =>
        {
            Assert.That(preview, Does.Contain("Merhaba AYŞE YILMAZ").And.Contain("Merhaba Mehmet Işık").And.Not.Contain("Ali"));
            Assert.That(recipient, Does.Contain("Seçilen alıcı: 2").And.Contain("görünmeyen 1"));
            Assert.That(view.GetSelectedRows().Select(handle => ((SmsRecipient)view.GetRow(handle)).CustomerCode),
                Is.EquivalentTo(new[] { "C1", "C3" }));
        });
    }

    [Test]
    public void WhenRowsAreUncheckedUnderASearchThenOnlyThoseRowsAreUnchecked()
    {
        using Form1 form = Open("BulkSms");
        GridView view = Load(form, "BulkSmsGrid", Recipients());
        view.SelectAll();
        form.SearchBox("BulkSms").Text = "ali";

        view.UnselectRow(0);
        form.SearchBox("BulkSms").Text = "";

        Assert.That(view.GetSelectedRows().Select(handle => ((SmsRecipient)view.GetRow(handle)).CustomerCode),
            Is.EquivalentTo(new[] { "C1", "C3" }));
    }

    [Test]
    public void WhenDeselectAllIsClickedThenRowsHiddenByTheSearchAreUncheckedToo()
    {
        using Form1 form = Open("BulkSms");
        GridView view = Load(form, "BulkSmsGrid", Recipients());
        view.SelectAll();
        form.SearchBox("BulkSms").Text = "ali";

        Find<SimpleButton>(form, "BulkSmsDeselectAll").PerformClick();
        form.SearchBox("BulkSms").Text = "";

        Assert.That(view.SelectedRowsCount, Is.Zero);
        Assert.That(Find<SimpleButton>(form, "BulkSmsPrepare").Enabled, Is.False);
    }

    [Test]
    public void WhenSelectAllIsClickedUnderASearchThenOnlyTheFoundRowsAreChecked()
    {
        using Form1 form = Open("BulkSms");
        GridView view = Load(form, "BulkSmsGrid", Recipients());
        form.SearchBox("BulkSms").Text = "merkez";

        Find<SimpleButton>(form, "BulkSmsSelectAll").PerformClick();
        form.SearchBox("BulkSms").Text = "";

        Assert.That(view.GetSelectedRows().Select(handle => ((SmsRecipient)view.GetRow(handle)).CustomerCode),
            Is.EquivalentTo(new[] { "C1", "C3" }));
    }

    [Test]
    public void WhenCustomersAreCheckedAcrossSearchesThenTheDraftCoversAllOfThem()
    {
        using Form1 form = Open("Customers");
        GridView view = Load(form, "customerGrid", Recipients());
        form.SearchBox("Customers").Text = "ali";
        view.SelectRow(0);
        form.SearchBox("Customers").Text = "ayşe";
        view.SelectRow(0);
        Find<MemoEdit>(form, "customerTemplate").Text = "Sayın {AdSoyad}";

        Find<SimpleButton>(form, "customerPrepare").PerformClick();

        Assert.That(Find<MemoEdit>(form, "customerPreview").Text,
            Does.Contain("905321234567: Sayın Ali Kaya").And.Contain("905329876543: Sayın AYŞE YILMAZ"));
    }

    private static Form1 Open(string screen)
    {
        Form1 form = new();
        form.Show();
        form.Ribbon.Items[screen].PerformClick();
        UiTestPump.DoEvents();
        return form;
    }

    private static GridView Load(Form1 form, string gridName, List<SmsRecipient> rows)
    {
        GridControl grid = Find<GridControl>(form, gridName);
        grid.DataSource = rows;
        grid.ForceInitialize();
        return (GridView)grid.MainView;
    }

    private static IEnumerable<SmsRecipient> Shown(GridView view)
        => Enumerable.Range(0, view.DataRowCount).Select(handle => (SmsRecipient)view.GetRow(handle));

    private static List<SmsRecipient> Recipients() =>
    [
        new("C1", "AYŞE YILMAZ", "O1", "Merkez", "0532 987 65 43", 0, null),
        new("C2", "Ali Kaya", "O1", "Şube", "05321234567", 0, null),
        new("C3", "Mehmet Işık", "O2", "Merkez", "+90 533 111 22 33", 0, null)
    ];

    private static T Find<T>(Form1 form, string name) where T : Control
        => form.Controls.Find(name, true).OfType<T>().Single();
}
