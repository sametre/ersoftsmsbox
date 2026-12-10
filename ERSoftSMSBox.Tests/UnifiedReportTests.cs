using System.Diagnostics;
using System.IO.Compression;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Linq;
using DevExpress.XtraEditors;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture,Apartment(ApartmentState.STA),NonParallelizable]
public class UnifiedReportTests
{
    private static T Find<T>(Form form,string name) where T:Control=>(T)form.Controls.Find(name,true).Single();
    private static void Wait(Func<bool> ready,Func<string>? diagnostic=null)
    {Stopwatch timer=Stopwatch.StartNew();while(!ready()){if(timer.Elapsed.TotalSeconds>20)Assert.Fail("UI timed out: "+diagnostic?.Invoke());UiTestPump.DoEvents();Thread.Sleep(5);}UiTestPump.DoEvents();}
    private static SmsLogEntry Entry(DateTime day,string office,SmsLogStatus status=SmsLogStatus.Sent)
        =>new(Guid.NewGuid(),day,"b","test","C1","Müşteri "+office,office,"Ofis "+office,"905321234567","=2+2; Türkçe mesaj",status,"Sonuç");

    [Test,SetCulture("en-US")]
    public void DateEditsApplyWithoutListAndOfficeAndStatusCoverTheEntireReport()
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftUnified",Guid.NewGuid().ToString("N"));
        var logs=new SmsLogStore(Path.Combine(directory,"logs"));DateTime today=ReminderPlanner.Now.Date;
        var write=logs.AppendAsync([Entry(today.AddDays(-1),"01"),Entry(today,"02",SmsLogStatus.Failed),Entry(today.AddDays(1),"03")]);Wait(()=>write.IsCompleted);write.GetAwaiter().GetResult();
        using Form1 form=new(new EyfelSoftProvider(directory),new HttpClient(),logs);
        form.UseTemplateStores(new(Path.Combine(directory,"templates.json")),new(Path.Combine(directory,"custom.json")));
        form.Show();form.Ribbon.Items["DeliveryReports"].PerformClick();Wait(()=>form.DeliveryReportCompletion.IsCompleted);
        var view=(GridView)Find<GridControl>(form,"deliveryGrid").MainView;
        Find<DateEdit>(form,"deliveryFrom").Text=today.AddDays(-1).ToString("dd.MM.yyyy");
        Find<DateEdit>(form,"deliveryTo").Text=today.AddDays(-1).ToString("dd.MM.yyyy");
        Wait(()=>view.DataRowCount==1&&Find<LabelControl>(form,"deliveryResult").Text.Contains(today.AddDays(-1).ToString("dd.MM.yyyy")),
            ()=>$"from={Find<DateEdit>(form,"deliveryFrom").Text}; to={Find<DateEdit>(form,"deliveryTo").Text}; rows={view.DataRowCount}; status={Find<LabelControl>(form,"deliveryResult").Text}; visible={Find<GridControl>(form,"deliveryGrid").Visible}");
        Find<ComboBoxEdit>(form,"deliveryDatePreset").SelectedIndex=6;Wait(()=>view.DataRowCount==3);
        var office=Find<ComboBoxEdit>(form,"deliveryOffice");office.SelectedItem=office.Properties.Items.OfType<OfficeOption>().Single(o=>o.Code=="02");
        Assert.That(view.DataRowCount,Is.EqualTo(1));Assert.That(((DeliveryReportRow)view.GetRow(0)).Status,Is.EqualTo(SmsLogStatus.Failed));
        Find<ComboBoxEdit>(form,"deliveryStatus").SelectedIndex=1;Assert.That(view.DataRowCount,Is.Zero);
        Find<SimpleButton>(form,"deliveryReset").PerformClick();Wait(()=>view.DataRowCount==3);
        var group=form.Ribbon.Pages.Single(p=>p.Name=="ReportsPage").Groups.Single();
        Assert.That(group.ItemLinks.Select(link=>link.Item.Name),Is.EqualTo(new[]{"DeliveryReports"}));
        using Bitmap screenshot=new(form.Width,form.Height);form.DrawToBitmap(screenshot,new Rectangle(0,0,form.Width,form.Height));
        screenshot.Save(Path.Combine(TestContext.CurrentContext.TestDirectory,"unified-reports.png"));
    }

    [Test]
    public void SpreadsheetColumnFilterAndSortOperateAcrossAllPages()
    {
        using Form host=new();using GridControl grid=new(){Dock=DockStyle.Fill};using GridView view=new(grid);
        grid.MainView=view;host.Controls.Add(grid);host.Show();
        view.Columns.AddVisible(nameof(SmsRecipient.CustomerCode));view.Columns.AddVisible(nameof(SmsRecipient.Debt));
        GridPager pager=new(grid,"sheet");
        host.Controls.Add(pager.Host);grid.ForceInitialize();
        pager.Bind(Enumerable.Range(0,2105).Select(i=>new SmsRecipient("C"+i,"Test","01","Ofis","05321234567",i,null)));
        view.ActiveFilterString="[CustomerCode] = 'C2104'";UiTestPump.DoEvents();
        Assert.That(pager.TotalCount,Is.EqualTo(1));Assert.That(((SmsRecipient)view.GetRow(0)).CustomerCode,Is.EqualTo("C2104"));
        view.ActiveFilterString="";view.SortInfo.Add(view.Columns[nameof(SmsRecipient.Debt)],DevExpress.Data.ColumnSortOrder.Descending);UiTestPump.DoEvents();
        Assert.That(pager.TotalCount,Is.EqualTo(2105));Assert.That(((SmsRecipient)view.GetRow(0)).Debt,Is.EqualTo(2104));
    }

    [Test]
    public void ExcelIncludesEveryRowExactAmountsAndTextWithoutExecutingFormulas()
    {
        string path=Path.Combine(Path.GetTempPath(),"ERSoftReport-"+Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            var rows=Enumerable.Range(0,2105).Select(i=>new DeliveryReportRow(Entry(DateTime.Today,i%2==0?"01":"02") with{PaymentAmount=119999999.99m},null)).ToArray();
            Form1.WriteUnifiedExcel(path,rows);
            using var zip=ZipFile.OpenRead(path);XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            using var stream=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();var sheet=XDocument.Load(stream);
            Assert.That(sheet.Descendants(ns+"row").Count(),Is.EqualTo(2106));
            Assert.That(sheet.Descendants(ns+"v").Any(v=>v.Value=="119999999.99"),Is.True);
            Assert.That(sheet.Descendants(ns+"f"),Is.Empty);Assert.That(sheet.Descendants(ns+"t").Any(t=>t.Value.StartsWith("=2+2")),Is.True);
            Assert.That(sheet.Descendants(ns+"t").Any(t=>t.Value.StartsWith("0532")),Is.True);
            Assert.That(Form1.BuildOfficeMessageReport(rows).Sum(row=>row.Total),Is.EqualTo(2105));
        }
        finally{File.Delete(path);}
    }

    [Test]
    public void LargeDashboardNumbersUseFullWidthAndCloseCanBeReopenedFromLaunch()
    {
        using Form1 form=new();form.Show();UiTestPump.DoEvents();
        var value=Find<LabelControl>(form,"dashboardCustomersValue");value.Text="119.999.999";UiTestPump.DoEvents();
        Assert.That(value.Dock,Is.EqualTo(DockStyle.Fill));Assert.That(value.Width,Is.GreaterThan(120));
        Assert.That(value.ToolTip,Is.EqualTo("119.999.999"));Assert.That(form.CloseBox&&form.MaximizeBox,Is.True);
        using Bitmap screenshot=new(form.Width,form.Height);form.DrawToBitmap(screenshot,new Rectangle(0,0,form.Width,form.Height));
        screenshot.Save(Path.Combine(TestContext.CurrentContext.TestDirectory,"dashboard-full-numbers.png"));
        form.Close();Assert.That(form.Visible,Is.False);Assert.That(form.IsDisposed,Is.False);
        form.ActivateFromLaunch();Assert.That(form.Visible,Is.True);
        byte[] icon=AppBrand.IconBytes();Assert.That(BitConverter.ToUInt16(icon,4),Is.EqualTo(6));
    }
}
