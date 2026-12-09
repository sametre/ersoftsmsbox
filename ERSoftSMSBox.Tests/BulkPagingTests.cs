using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture, Apartment(ApartmentState.STA), NonParallelizable]
public class BulkPagingTests
{
    private readonly DatabaseSettings database = new("test", "EskiKaynak");
    private List<SmsRecipient> customers = [];
    private readonly List<(CustomerFilter Filter, CustomerPageRequest Page)> requests = [];
    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    private static void Wait(Func<bool> done)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!done())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) Assert.Fail("Paging operation timed out");
            UiTestPump.DoEvents();
            Thread.Sleep(10);
        }
        UiTestPump.DoEvents();
    }
    private static GridView View(Form1 form) => (GridView)Find<GridControl>(form, "BulkSmsGrid").MainView;
    private static void Complete(Form1 form) { Wait(() => form.BulkPageCompletion.IsCompleted); form.BulkPageCompletion.GetAwaiter().GetResult(); }
    private static void Click(Form1 form, string control) { Find<SimpleButton>(form, "BulkSms" + control).PerformClick(); Complete(form); }

    [SetUp]
    public void Setup()
    {
        requests.Clear();
        customers = Enumerable.Range(1, 235).Select(number => new SmsRecipient($"C{number:000}", $"Müşteri {number:000}", "01", "Merkez",
            "0532" + number.ToString("0000000"), 100, null)).ToList();
    }

    private Form1 Open()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ERSoftPagingTests", Guid.NewGuid().ToString("N"));
        Form1 form = new(new EyfelSoftProvider(dir), new HttpClient(), new SmsLogStore(Path.Combine(dir, "log")));
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(dir, "templates.json")), new CustomTemplateStore(Path.Combine(dir, "custom.json")));
        form.BulkPageReader = (_, filter, request, _) =>
        {
            requests.Add((filter, request));
            SmsRecipient[] matches = customers.Where(customer => SearchQuery.Parse(filter.Search).Matches(customer)
                && (filter.OfficeCode.Length == 0 || customer.OfficeCode == filter.OfficeCode))
                .OrderBy(customer => customer.OfficeCode).ThenBy(customer => customer.FullName).ThenBy(customer => customer.CustomerCode).ToArray();
            return Task.FromResult(new CustomerPage(matches.Skip((int)request.Skip).Take(request.Size).ToArray(), matches.LongLength, request.Number, request.Size));
        };
        form.UseAutomaticDatabase(database);
        form.Show();
        form.Ribbon.Items["BulkSms"].PerformClick();
        Wait(() => Find<GridControl>(form, "BulkSmsGrid").DataSource is not null && form.BulkPageCompletion.IsCompleted);
        Complete(form);
        return form;
    }

    [Test]
    public void PagesShowFullTotalAndBoundariesAndDirectPageJump()
    {
        using Form1 form = Open();
        Assert.That(View(form).DataRowCount, Is.EqualTo(100));
        Assert.That(Find<LabelControl>(form, "BulkSmsPageInfo").Text, Does.Contain("1 / 3").And.Contain("1–100 / 235"));
        Assert.That(Find<SimpleButton>(form, "BulkSmsPreviousPage").Enabled, Is.False);
        Click(form, "NextPage");
        Assert.That(((SmsRecipient)View(form).GetRow(0)).CustomerCode, Is.EqualTo("C101"));
        Click(form, "LastPage");
        Assert.That(View(form).DataRowCount, Is.EqualTo(35));
        Assert.That(Find<LabelControl>(form, "BulkSmsPageInfo").Text, Does.Contain("201–235 / 235"));
        Assert.That(Find<SimpleButton>(form, "BulkSmsNextPage").Enabled, Is.False);
        Find<SpinEdit>(form, "BulkSmsPageNumber").Value = 2;
        Complete(form);
        Assert.That(((SmsRecipient)View(form).GetRow(0)).CustomerCode, Is.EqualTo("C101"));
        Click(form, "FirstPage");
        Assert.That(requests.Last().Page.Number, Is.EqualTo(1));
        using Bitmap image = new(form.Width, form.Height);
        form.DrawToBitmap(image, new Rectangle(0, 0, form.Width, form.Height));
        image.Save(Path.Combine(TestContext.CurrentContext.TestDirectory, "bulk-paging.png"));
    }

    [Test]
    public void PageSelectionSurvivesNavigationUpdatesRevisitedCustomerAndClearRemovesAllPages()
    {
        using Form1 form = Open();
        View(form).SelectRow(0);
        Click(form, "NextPage");
        View(form).SelectRow(0);
        Find<MemoEdit>(form, "BulkSmsMessage").Text = "{CariKodu}: {Borc}";
        Click(form, "Prepare");
        Assert.That(Find<MemoEdit>(form, "BulkSmsPreview").Text, Does.Contain("C001: 100,00").And.Contain("C101: 100,00"));
        customers[0] = customers[0] with { Debt = 0 };
        Click(form, "FirstPage");
        Assert.That(View(form).SelectedRowsCount, Is.EqualTo(1));
        Click(form, "Prepare");
        string preview = Find<MemoEdit>(form, "BulkSmsPreview").Text;
        Assert.That(preview, Does.Contain("C001: 0,00").And.Contain("C101: 100,00"));
        Assert.That(Find<LabelControl>(form, "BulkSmsCounter").Text, Does.StartWith("2 alıcı"));
        Click(form, "DeselectAll");
        Click(form, "NextPage");
        Assert.That(View(form).SelectedRowsCount, Is.Zero);
        Assert.That(Find<SimpleButton>(form, "BulkSmsPrepare").Enabled, Is.False);
    }

    [Test]
    public void PageSizeAndSearchRestartAtFirstPageAndSearchCoversRowsBeyondLoadedPage()
    {
        using Form1 form = Open();
        Click(form, "LastPage");
        Find<ComboBoxEdit>(form, "BulkSmsPageSize").SelectedItem = 50;
        Complete(form);
        Assert.That(requests.Last().Page, Is.EqualTo(new CustomerPageRequest(1, 50)));
        Assert.That(View(form).DataRowCount, Is.EqualTo(50));
        Click(form, "NextPage");
        form.SearchBox("BulkSms").Text = "C235";
        Wait(() => requests.Last().Filter.Search == "C235" && form.BulkPageCompletion.IsCompleted);
        Assert.That(requests.Last().Page.Number, Is.EqualTo(1));
        Assert.That(View(form).DataRowCount, Is.EqualTo(1));
        Assert.That(((SmsRecipient)View(form).GetRow(0)).CustomerCode, Is.EqualTo("C235"));
        form.SearchBox("BulkSms").Text = "";
        Wait(() => requests.Last().Filter.Search == "" && form.BulkPageCompletion.IsCompleted);
        Assert.That(View(form).DataRowCount, Is.EqualTo(50));
        Assert.That(Find<LabelControl>(form, "BulkSmsPageInfo").Text, Does.Contain("/ 235"));
    }

    [Test]
    public void NarrowingASinglePageSearchStillRefreshesTotalAndNonexistentSearchShowsZero()
    {
        using Form1 form = Open();
        form.SearchBox("BulkSms").Text = "C23";
        Wait(() => requests.Last().Filter.Search == "C23" && form.BulkPageCompletion.IsCompleted);
        Assert.That(View(form).DataRowCount, Is.EqualTo(6));
        form.SearchBox("BulkSms").Text = "C235";
        Wait(() => requests.Last().Filter.Search == "C235" && form.BulkPageCompletion.IsCompleted);
        Assert.That(Find<LabelControl>(form, "BulkSmsPageInfo").Text, Does.Contain("1–1 / 1"));
        form.SearchBox("BulkSms").Text = "Olmayan";
        Wait(() => requests.Last().Filter.Search == "Olmayan" && form.BulkPageCompletion.IsCompleted);
        Assert.That(View(form).DataRowCount, Is.Zero);
        Assert.That(Find<LabelControl>(form, "BulkSmsPageInfo").Text, Does.Contain("0–0 / 0"));
        Assert.That(Find<SimpleButton>(form, "BulkSmsNextPage").Enabled, Is.False);
        Assert.That(Find<SpinEdit>(form, "BulkSmsPageNumber").Enabled, Is.False);
    }

    [Test]
    public void DeletedLastPageReturnsToFirstPageWithUpdatedTotal()
    {
        using Form1 form = Open();
        Click(form, "NextPage");
        customers = customers.Take(12).ToList();
        Click(form, "LastPage");
        Assert.That(requests.Last().Page.Number, Is.EqualTo(1));
        Assert.That(View(form).DataRowCount, Is.EqualTo(12));
        Assert.That(Find<LabelControl>(form, "BulkSmsPageInfo").Text, Does.Contain("1 / 1").And.Contain("1–12 / 12"));
    }

    [Test]
    public void OfficeAndCategoryChangesClearPreviousSelectionsAndSendRemainsAnExplicitAction()
    {
        using Form1 form = Open();
        Click(form, "SelectAll");
        Assert.That(View(form).SelectedRowsCount, Is.EqualTo(100));
        Click(form, "NextPage");
        Assert.That(View(form).SelectedRowsCount, Is.Zero);
        Find<ComboBoxEdit>(form, "BulkSmsCategory").SelectedItem = MessageCategory.Find("Overdue");
        int before = requests.Count;
        Wait(() => requests.Count > before && form.BulkPageCompletion.IsCompleted);
        Assert.That(requests.Last().Page.Number, Is.EqualTo(1));
        Assert.That(Find<LabelControl>(form, "BulkSmsCounter").Text, Does.StartWith("0 alıcı"));
        Assert.That(Find<SimpleButton>(form, "BulkSmsSend").Enabled, Is.False);
        ComboBoxEdit offices = Find<ComboBoxEdit>(form, "BulkSmsOffice");
        offices.Properties.Items.Add(new OfficeOption("01", "Merkez"));
        Click(form, "SelectAll");
        before = requests.Count;
        offices.SelectedIndex = 0;
        Wait(() => requests.Count > before && form.BulkPageCompletion.IsCompleted);
        Assert.That(requests.Last().Filter.OfficeCode, Is.EqualTo("01"));
        Assert.That(View(form).SelectedRowsCount, Is.Zero);
    }

    [Test]
    public void AllMatchingCustomersBeyondTheFormerTwoThousandLimitAreReachable()
    {
        SmsRecipient example = customers[0];
        customers = Enumerable.Range(1, 2350).Select(number => example with { CustomerCode = $"C{number:0000}", FullName = $"Müşteri {number:0000}" }).ToList();
        using Form1 form = Open();
        Click(form, "LastPage");
        Assert.That(requests.Last().Page.Number, Is.EqualTo(24));
        Assert.That(View(form).DataRowCount, Is.EqualTo(50));
        Assert.That(((SmsRecipient)View(form).GetRow(49)).CustomerCode, Is.EqualTo("C2350"));
    }

    [Test]
    public void ChangingSearchDuringASlowPageReadDoesNotDisplayTheOutdatedPage()
    {
        using Form1 form = Open();
        var read = form.BulkPageReader!;
        TaskCompletionSource<CustomerPage> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        form.BulkPageReader = (db, filter, request, token) => request.Number == 2 ? pending.Task : read(db, filter, request, token);
        Find<SimpleButton>(form, "BulkSmsNextPage").PerformClick();
        Task outdated = form.BulkPageCompletion;
        Assert.That(Find<SimpleButton>(form, "BulkSmsNextPage").Enabled, Is.False);
        form.SearchBox("BulkSms").Text = "C235";
        pending.SetResult(new CustomerPage(customers.Skip(100).Take(100).ToArray(), 235, 2, 100));
        Wait(() => outdated.IsCompleted);
        outdated.GetAwaiter().GetResult();
        Wait(() => requests.Last().Filter.Search == "C235" && form.BulkPageCompletion.IsCompleted);
        Assert.That(View(form).DataRowCount, Is.EqualTo(1));
        Assert.That(((SmsRecipient)View(form).GetRow(0)).CustomerCode, Is.EqualTo("C235"));
        Assert.That(Find<LabelControl>(form, "BulkSmsPageInfo").Text, Does.Contain("1–1 / 1"));
    }

    [Test]
    public void SelectionLimitAcrossPagesIsExplainedAndPreventsSending()
    {
        customers.AddRange(Enumerable.Range(236, 366).Select(number => new SmsRecipient($"C{number:000}", $"Müşteri {number:000}", "01", "Merkez",
            "0532" + number.ToString("0000000"), 0, null)));
        using Form1 form = Open();
        Find<ComboBoxEdit>(form, "BulkSmsPageSize").SelectedItem = 500;
        Complete(form);
        Click(form, "SelectAll");
        Click(form, "NextPage");
        Click(form, "SelectAll");
        Assert.That(Find<SimpleButton>(form, "BulkSmsSend").Enabled, Is.False);
        Assert.That(Find<SimpleButton>(form, "BulkSmsPrepare").Enabled, Is.False);
        Assert.That(Find<LabelControl>(form, "BulkSmsPageInfo").Text, Does.Contain("en fazla 500"));
        Click(form, "DeselectAll");
        Assert.That(Find<LabelControl>(form, "BulkSmsCounter").Text, Does.StartWith("0 alıcı"));
    }

    [Test]
    public void ReturningAfterLeavingBeforeSearchDebounceLoadsThePendingSearch()
    {
        using Form1 form = Open();
        form.SearchBox("BulkSms").Text = "C235";
        form.Ribbon.Items["HomePage"].PerformClick();
        Stopwatch wait = Stopwatch.StartNew();
        Wait(() => wait.ElapsedMilliseconds > 450);
        form.Ribbon.Items["BulkSms"].PerformClick();
        Wait(() => requests.Last().Filter.Search == "C235" && form.BulkPageCompletion.IsCompleted);
        Assert.That(View(form).DataRowCount, Is.EqualTo(1));
        Assert.That(Find<LabelControl>(form, "BulkSmsPageInfo").Text, Does.Contain("1–1 / 1"));
    }

    [TestCase(1, 100, 0)] [TestCase(2, 100, 100)] [TestCase(20, 500, 9500)]
    public void PageOffsetsAreBoundedParameters(int page, int size, long offset)
    {
        CustomerPageRequest request = new(page, size);
        Assert.DoesNotThrow(request.Validate);
        Assert.That(request.Skip, Is.EqualTo(offset));
    }

    [TestCase(0, 100)] [TestCase(-1, 100)] [TestCase(1, 0)] [TestCase(1, 1000)]
    public void InvalidPageRequestIsRejected(int number, int size)
        => Assert.Throws<ArgumentException>(() => new CustomerPageRequest(number, size).Validate());
}
