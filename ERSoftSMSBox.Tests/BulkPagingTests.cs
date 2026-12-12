using System.Diagnostics;
using System.Threading;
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
    private readonly List<CustomerPageRequest> requests = [];
    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    private static void Wait(Func<bool> done)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!done())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) Assert.Fail("Customer list timed out");
            UiTestPump.DoEvents(); Thread.Sleep(5);
        }
        UiTestPump.DoEvents();
    }
    private Form1 Open(int count = 2350, SmsRecipient[]? data = null)
    {
        requests.Clear();
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftAllCustomers", Guid.NewGuid().ToString("N"));
        Form1 form = new(new EyfelSoftProvider(directory), new HttpClient(), new SmsLogStore(Path.Combine(directory, "log")));
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")), new CustomTemplateStore(Path.Combine(directory, "custom.json")));
        SmsRecipient[] rows = data ?? Enumerable.Range(1, count).Select(number => new SmsRecipient($"C{number:0000}", $"Müşteri {number:0000}", "01", "Mağaza",
            "0532" + number.ToString("0000000"), 100, null)).ToArray();
        form.BulkPageReader = (_, filter, request, _) =>
        {
            requests.Add(request);
            var matches = rows.Where(customer => SearchQuery.Parse(filter.Search).Matches(customer)).ToArray();
            return Task.FromResult(new CustomerPage(matches.Take(request.Size).ToArray(), matches.Length, 1, request.Size));
        };
        form.UseAutomaticDatabase(new("test", "EskiKaynak"));
        form.Show(); form.Ribbon.Items["BulkSms"].PerformClick();
        Wait(() => Find<GridControl>(form, "BulkSmsGrid").DataSource is not null && form.BulkPageCompletion.IsCompleted);
        return form;
    }
    private static GridView View(Form1 form) => (GridView)Find<GridControl>(form, "BulkSmsGrid").MainView;

    [Test]
    public void EveryCustomerIncludingRowsBeyondTwoThousandIsShownTogether()
    {
        using Form1 form = Open();
        Assert.That(requests.Single().Size, Is.EqualTo(int.MaxValue));
        Assert.That(View(form).DataRowCount, Is.EqualTo(2350));
        Assert.That(((SmsRecipient)View(form).GetRow(2349)).CustomerCode, Is.EqualTo("C2350"));
        Assert.That(Find<Control>(form, "BulkSmsPager").Controls.OfType<SimpleButton>(), Is.Empty);
        Assert.That(Find<LabelControl>(form, "BulkSmsPageInfo").Text, Does.Contain("Tüm müşteriler"));
    }

    [Test]
    public void SelectingMoreThanFiveHundredRowsCanBePreparedWithoutPagination()
    {
        using Form1 form = Open(601);
        Find<SimpleButton>(form, "BulkSmsSelectAll").PerformClick();
        Assert.That(View(form).SelectedRowsCount, Is.EqualTo(601));
        Assert.That(Find<SimpleButton>(form, "BulkSmsSelectAll").Parent!.Name, Is.EqualTo("BulkSmsFilters"));
        Find<MemoEdit>(form, "BulkSmsMessage").Text = "{CariKodu}";
        Find<SimpleButton>(form, "BulkSmsPrepare").PerformClick();
        Assert.That(Find<MemoEdit>(form, "BulkSmsPreview").Text, Does.Contain("C0001").And.Contain("C0601"));
        Assert.That(Find<SimpleButton>(form, "BulkSmsSend").Enabled, Is.True);
        Find<SimpleButton>(form, "BulkSmsDeselectAll").PerformClick();
        Assert.That(View(form).SelectedRowsCount, Is.Zero);
    }

    [Test]
    public void SearchFindsCustomersAnywhereInTheFullList()
    {
        using Form1 form = Open();
        form.SearchBox("BulkSms").Text = "C2350";
        Wait(() => View(form).DataRowCount == 1 && form.BulkPageCompletion.IsCompleted);
        Assert.That(((SmsRecipient)View(form).GetRow(0)).CustomerCode, Is.EqualTo("C2350"));
        form.SearchBox("BulkSms").Text = "";
        Wait(() => View(form).DataRowCount == 2350 && form.BulkPageCompletion.IsCompleted);
    }

    [Test]
    public void ToolbarAndRightClickShareCampaignAndExecutionTools()
    {
        using Form1 form = Open(10);
        Assert.That(Find<SimpleButton>(form, "BulkSmsTools").Text, Does.Contain("Araçlar"));
        ContextMenuStrip menu = Find<GridControl>(form, "BulkSmsGrid").ContextMenuStrip!;
        Assert.That(menu.Items.Find("BulkSmsCampaignSelected", true), Has.Length.EqualTo(1));
        Assert.That(menu.Items.Find("BulkSmsScheduleExecution", true), Has.Length.EqualTo(1));
        Assert.That(View(form).Columns[nameof(SmsRecipient.CampaignStatus)], Is.Not.Null);
    }

    [Test]
    public void FullListExcludesLawyerAndExecutionAccountsAndCampaignFilterShowsOnlyEligibleRows()
    {
        SmsRecipient paid = CampaignTests.Eligible();
        using Form1 form = Open(data: [paid, paid with { CustomerCode = "DEBT", Debt = 100 },
            paid with { CustomerCode = "LAW", LegalFollowUp = true }, paid with { CustomerCode = "EXEC", ExecutionFollowUp = true }]);
        Assert.That(View(form).DataRowCount, Is.EqualTo(2));
        Find<SimpleButton>(form, "BulkSmsSelectAll").PerformClick();
        Assert.That(View(form).SelectedRowsCount, Is.EqualTo(2));
        Find<CheckEdit>(form, "BulkSmsCampaignOnly").Checked = true;
        Wait(() => form.BulkPageCompletion.IsCompleted && View(form).DataRowCount == 1);
        Assert.That(((SmsRecipient)View(form).GetRow(0)).CustomerCode, Is.EqualTo(paid.CustomerCode));
        Assert.That(requests.Last().Size, Is.EqualTo(int.MaxValue));
        Assert.That(Find<SimpleButton>(form, "BulkSmsWhatsApp").Visible, Is.True);
    }

    [TestCase(1, 100, 0)] [TestCase(2, 100, 100)] [TestCase(20, 500, 9500)]
    public void BoundedPageRequestsRemainAvailableForInternalConsumers(int number, int size, long skip)
    {
        CustomerPageRequest page = new(number, size);
        Assert.DoesNotThrow(page.Validate); Assert.That(page.Skip, Is.EqualTo(skip));
    }
    [Test]
    public void FullListRequestIsValidOnlyAtTheFirstPage()
    {
        Assert.DoesNotThrow(() => new CustomerPageRequest(1, int.MaxValue).Validate());
        Assert.Throws<ArgumentException>(() => new CustomerPageRequest(2, int.MaxValue).Validate());
    }
    [TestCase(0, 100)] [TestCase(-1, 100)] [TestCase(1, 0)] [TestCase(1, 1000)]
    public void InvalidRequestsAreRejected(int number, int size)
        => Assert.Throws<ArgumentException>(() => new CustomerPageRequest(number, size).Validate());
}
