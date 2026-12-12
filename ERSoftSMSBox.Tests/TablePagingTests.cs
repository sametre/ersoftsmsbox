using System.Diagnostics;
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
public class TablePagingTests
{
    public sealed record Row(int Number, string Name);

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

    private static List<int> Shown(GridView view)
        => Enumerable.Range(0, view.DataRowCount).Select(handle => ((Row)view.GetRow(handle)).Number).ToList();

    [Test]
    public void AListReadWholeIsShownPageByPageAndItsFilterCoversEveryPage()
    {
        using Form host = new() { Size = new Size(900, 600) };
        GridControl grid = new() { Dock = DockStyle.Fill };
        GridView view = new();
        grid.MainView = view;
        view.GridControl = grid;
        GridPager pager = new(grid, "test");
        host.Controls.Add(pager.Host);
        host.Show();

        pager.Bind(Enumerable.Range(1, 230).Select(number => new Row(number, number % 2 == 0 ? "çift" : "tek")));
        UiTestPump.DoEvents();
        Assert.That(Shown(view), Is.EqualTo(Enumerable.Range(1, 100)));
        Assert.That(pager.Info.Text, Does.Contain("Sayfa 1 / 3").And.Contain("1–100 / 230"));
        Assert.That(pager.Previous.Enabled, Is.False);

        pager.Next.PerformClick();
        Assert.That(Shown(view).First(), Is.EqualTo(101));
        pager.Last.PerformClick();
        Assert.That(Shown(view), Is.EqualTo(Enumerable.Range(201, 30)));
        Assert.That(pager.Next.Enabled, Is.False);
        pager.PageNumberEdit.Value = 2;
        Assert.That(Shown(view).First(), Is.EqualTo(101));

        // The filter applies to all rows, not only the open page, and starts again from the first page.
        pager.SetFilter(row => ((Row)row).Name == "çift");
        Assert.That(Shown(view).First(), Is.EqualTo(2));
        Assert.That(pager.TotalCount, Is.EqualTo(115));
        Assert.That(pager.Rows<Row>(), Has.Count.EqualTo(115));
        Assert.That(pager.Info.Text, Does.Contain("Sayfa 1 / 2"));

        pager.PageSizeEdit.SelectedItem = 50;
        Assert.That(view.DataRowCount, Is.EqualTo(50));
        Assert.That(pager.Info.Text, Does.Contain("Sayfa 1 / 3"));

        pager.Busy = true;
        Assert.That(pager.Next.Enabled, Is.False);
        pager.Clear();
        Assert.That(grid.DataSource, Is.Null);
        Assert.That(pager.Info.Text, Does.Contain("yüklenmedi"));
    }

    [Test]
    public void EveryCustomerIsShownTogetherAndDistantRowsCanBeSelected()
    {
        DatabaseSettings database = new("test", "EskiKaynak");
        List<SmsRecipient> customers = Enumerable.Range(1, 2350).Select(number => new SmsRecipient($"C{number:0000}", $"Müşteri {number:0000}",
            "01", "Merkez", "0532" + number.ToString("0000000"), 100, null)).ToList();
        List<CustomerPageRequest> requests = [];
        customers.Add(customers[0] with { CustomerCode = "LAWYER", LegalFollowUp = true });
        customers.Add(customers[0] with { CustomerCode = "EXECUTION", ExecutionFollowUp = true });
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftTablePaging", Guid.NewGuid().ToString("N"));
        using Form1 form = new(new EyfelSoftProvider(directory), new HttpClient(), new SmsLogStore(Path.Combine(directory, "log")));
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")),
            new CustomTemplateStore(Path.Combine(directory, "custom.json")));
        form.CustomerPageReader = (_, filter, request, _) =>
        {
            Assert.That(filter.ExcludeLegal, Is.True);
            requests.Add(request);
            SmsRecipient[] matches = customers.Where(customer => SearchQuery.Parse(filter.Search).Matches(customer)).ToArray();
            return Task.FromResult(new CustomerPage(matches.Skip((int)request.Skip).Take(request.Size).ToArray(),
                matches.LongLength, request.Number, request.Size));
        };
        form.UseAutomaticDatabase(database);
        form.Show();
        form.Ribbon.Items["Customers"].PerformClick();
        GridControl grid = Find<GridControl>(form, "customerGrid");
        Wait(() => grid.DataSource is not null && form.CustomerPageCompletion.IsCompleted);
        GridView view = (GridView)grid.MainView;

        Assert.That(view.DataRowCount, Is.EqualTo(2350));
        Assert.That(Find<LabelControl>(form, "customerPageInfo").Text, Does.Contain("Tüm kayıtlar").And.Contain(2350.ToString("n0") + " müşteri"));
        view.SelectRow(0);
        Assert.That(requests.Last().Size, Is.EqualTo(int.MaxValue));
        Assert.That(Find<SimpleButton>(form, "customerLastPage").Visible, Is.False);
        // Past the old 2.000-row limit.
        Assert.That(((SmsRecipient)view.GetRow(view.DataRowCount - 1)).CustomerCode, Is.EqualTo("C2350"));
        view.SelectRow(2349);
        Find<MemoEdit>(form, "customerTemplate").Text = "{CariKodu}";
        Find<SimpleButton>(form, "customerPrepare").PerformClick();
        Assert.That(Find<MemoEdit>(form, "customerPreview").Text, Does.Contain("C0001").And.Contain("C2350"));
        Assert.That(Find<LabelControl>(form, "customerPageInfo").Text, Does.Contain("2 seçili"));
    }
}
