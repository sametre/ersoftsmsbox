using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using DevExpress.XtraTab;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture,Apartment(ApartmentState.STA),NonParallelizable]
public class ReportFilteringTests
{
    [Test]
    public void ActiveNetgsmReportExcludesOldProviderRecordsAndShowsTheActualProvider()
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftProviderReport",Guid.NewGuid().ToString("N"));
        var logs=new SmsLogStore(Path.Combine(directory,"logs"));
        var old=Log(ReminderPlanner.Now);
        var netgsm=old with{Id=Guid.NewGuid(),Provider="Netgsm — Ev Dünyası",ProviderMessageId="123456",DeliveryState=SmsDeliveryState.Delivered};
        Complete(logs.AppendAsync([old,netgsm]));
        using Form1 form=new(new NetGsmProvider(directory),new HttpClient(),logs);
        form.UseTemplateStores(new(Path.Combine(directory,"templates.json")),new(Path.Combine(directory,"custom.json")));
        form.Show();form.Ribbon.Items["DeliveryReports"].PerformClick();Complete(form.DeliveryReportCompletion);
        var view=(GridView)Find<GridControl>(form,"deliveryGrid").MainView;
        Assert.That(view.DataRowCount,Is.EqualTo(1));Assert.That(((DeliveryReportRow)view.GetRow(0)).Result.IsNetGsmSms,Is.True);
        Assert.That(view.Columns["Provider"].Visible,Is.True);
        Find<ComboBoxEdit>(form,"deliveryService").SelectedIndex=1;UiTestPump.DoEvents();Assert.That(view.DataRowCount,Is.EqualTo(2));
        Find<ComboBoxEdit>(form,"deliveryService").SelectedIndex=2;UiTestPump.DoEvents();Assert.That(view.DataRowCount,Is.EqualTo(1));
        Assert.That(((DeliveryReportRow)view.GetRow(0)).Result.IsNetGsmSms,Is.False);
    }

    [Test]
    public void NetgsmPendingMessageAndAutomaticRunBecomeSentOnlyAfterDeliveryConfirmation()
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftDeliveryUi",Guid.NewGuid().ToString("N"));
        SmsLogStore logs=new(Path.Combine(directory,"logs"));
        var entry=Log(ReminderPlanner.Now) with{Provider="Netgsm — Ev Dünyası",ProviderMessageId="123456"};
        Complete(logs.AppendAsync([entry]));
        Complete(new ReminderRunStore(directory).SaveAsync(new(entry.Time,entry.Time,"09–21","Bitti",1,1,0,0,0,"İlk özet"){AttemptsTracked=true,AttemptIds=[entry.Id]}));
        using Form1 form=new(new EyfelSoftProvider(directory),new HttpClient(),logs);
        form.UseTemplateStores(new(Path.Combine(directory,"templates.json")),new(Path.Combine(directory,"custom.json")));
        form.Show();form.Ribbon.Items["DeliveryReports"].PerformClick();Complete(form.DeliveryReportCompletion);
        var view=(GridView)Find<GridControl>(form,"deliveryGrid").MainView;
        Assert.That(((DeliveryReportRow)view.GetRow(0)).Status,Is.EqualTo(SmsLogStatus.Pending));
        Find<XtraTabControl>(form,"deliveryTabs").SelectedTabPageIndex=1;UiTestPump.DoEvents();
        var runs=(GridView)Find<GridControl>(form,"deliveryRunsGrid").MainView;
        Assert.That(runs.GetRowCellValue(0,"Sent"),Is.EqualTo(0));
        Assert.That(runs.GetRowCellValue(0,"Pending"),Is.EqualTo(1));
        Complete(logs.AppendAsync([entry with{DeliveryState=SmsDeliveryState.Delivered,DeliveredAt=new DateTimeOffset(ReminderPlanner.Now,TimeSpan.FromHours(3))}]));
        Find<SimpleButton>(form,"deliveryList").PerformClick();Complete(form.DeliveryReportCompletion);
        Assert.That(runs.GetRowCellValue(0,"Sent"),Is.EqualTo(1));
        Assert.That(runs.GetRowCellValue(0,"Pending"),Is.EqualTo(0));
        Find<XtraTabControl>(form,"deliveryTabs").SelectedTabPageIndex=0;UiTestPump.DoEvents();
        Assert.That(((DeliveryReportRow)view.GetRow(0)).StatusText,Does.Contain("gönderildi"));
        Assert.That(((DeliveryReportRow)view.GetRow(0)).DeliveryText,Does.Contain("teslim edildi"));
    }

    private static T Find<T>(Form1 form,string name) where T:Control=>(T)form.Controls.Find(name,true).Single();
    private static void Complete(Task task)
    {Stopwatch watch=Stopwatch.StartNew();while(!task.IsCompleted){if(watch.Elapsed.TotalSeconds>20)Assert.Fail("Report timed out");UiTestPump.DoEvents();Thread.Sleep(5);}task.GetAwaiter().GetResult();UiTestPump.DoEvents();}
    private static SmsLogEntry Log(DateTime date,SmsLogStatus status=SmsLogStatus.Sent,string code="C1")
        =>new(Guid.NewGuid(),date,"b","Eyfelsoft",code,"Örnek müşteri","01","Merkez","905321234567","Örnek mesaj",status,
            status==SmsLogStatus.Sent?"Mesaj basari ile iletildi.":"Hata: kota",Source:"AutomaticDue");
    [Test]
    public void RunEvidenceDoesNotBorrowAnotherRunsMessagesAndIncludesNeverAttemptedPlannedRecipients()
    {
        DateTime now=DateTime.Today.AddHours(10);var message=Log(now);var idle=new ReminderRun(now,now,"10–18","Kontrol tamamlandı",0,0,0,0,0,""){AttemptsTracked=true};
        var active=idle with{Eligible=3,AttemptIds=[message.Id]};
        var report=AutomaticRunReport.Reconcile([idle,active],[message]);
        Assert.That(report[0].Sent,Is.Zero);Assert.That(report[1].Sent,Is.EqualTo(1));Assert.That(report[1].NotSent,Is.EqualTo(2));
    }
    [Test]
    public async Task SentHistoryIncludesEveryPageBeyondTheFormerTwoThousandRowLimit()
    {
        var directory=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));var log=new SmsLogStore(directory);
        await log.AppendAsync(Enumerable.Range(0,2105).Select(i=>Log(DateTime.Today.AddSeconds(i),code:$"C{i}")).ToArray());
        var repository=new ErSoftRepository(log);var page=await repository.ReadSentMessagesAsync(new(),new("","",DateTime.Today,DateTime.Today),CancellationToken.None);
        Assert.That(page.Items,Has.Count.EqualTo(2105));Assert.That(page.HasMore,Is.False);
    }
    [Test]
    public void DateAndListApplyToBothTabsAndRetriesAreFilteredAfterResolvingTheirLatestOutcome()
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftReportDates",Guid.NewGuid().ToString("N"));var logs=new SmsLogStore(Path.Combine(directory,"logs"));
        DateTime day=DateTime.Today;var original=Log(day.AddDays(-1).AddHours(9),SmsLogStatus.Failed);
        var retry=original with{Id=Guid.NewGuid(),Time=day.AddHours(23).AddMinutes(59),Status=SmsLogStatus.Sent,RetryOf=original.Id,Attempt=2,Detail="Mesaj basari ile iletildi."};
        var midnight=Log(day);var next=Log(day.AddDays(1));Complete(logs.AppendAsync([original,retry,midnight,next]));
        var runStore=new ReminderRunStore(directory);Complete(runStore.SaveAsync(new(day.AddHours(8),day.AddHours(10),"10–18","Kontrol tamamlandı",1,0,1,0,0,"Eski sonuç",PlanName:"Örnek günlük plan"){AttemptIds=[original.Id]}));
        using Form1 form=new(new EyfelSoftProvider(directory),new HttpClient(),logs);form.UseTemplateStores(new(Path.Combine(directory,"templates.json")),new(Path.Combine(directory,"custom.json")));
        form.Show();form.Ribbon.Items["DeliveryReports"].PerformClick();Complete(form.DeliveryReportCompletion);
        Find<DateEdit>(form,"deliveryFrom").EditValue=day.AddHours(17);Find<DateEdit>(form,"deliveryTo").EditValue=day.AddHours(17);
        Find<SimpleButton>(form,"deliveryList").PerformClick();Complete(form.DeliveryReportCompletion);
        GridView view=(GridView)Find<GridControl>(form,"deliveryGrid").MainView;
        Assert.That(view.DataRowCount,Is.EqualTo(2),"inclusive day covers midnight and 23:59; later retries do not remain on yesterday");
        Find<XtraTabControl>(form,"deliveryTabs").SelectedTabPageIndex=1;UiTestPump.DoEvents();
        GridView runs=(GridView)Find<GridControl>(form,"deliveryRunsGrid").MainView;
        Assert.That(runs.DataRowCount,Is.EqualTo(1));Assert.That(runs.GetRowCellValue(0,"Sent"),Is.EqualTo(1));Assert.That(runs.GetRowCellValue(0,"Failed"),Is.EqualTo(0));
        Assert.That(Find<LabelControl>(form,"deliveryResult").Text,Does.Contain("1 otomatik çalışma").And.Not.Contain("SMS ·"));
        Save(form,"reports-runs-redesign.png");
        Find<DateEdit>(form,"deliveryFrom").EditValue=day.AddDays(-1);Find<DateEdit>(form,"deliveryTo").EditValue=day.AddDays(-1);
        Find<SimpleButton>(form,"deliveryList").PerformClick();Complete(form.DeliveryReportCompletion);
        Assert.That(runs.DataRowCount,Is.Zero);Find<XtraTabControl>(form,"deliveryTabs").SelectedTabPageIndex=0;UiTestPump.DoEvents();
        Assert.That(view.DataRowCount,Is.Zero,"effective retry date is today");
        Find<DateEdit>(form,"deliveryFrom").EditValue=day.AddDays(1);Find<DateEdit>(form,"deliveryTo").EditValue=day;
        Find<SimpleButton>(form,"deliveryList").PerformClick();Complete(form.DeliveryReportCompletion);
        Assert.That(Find<LabelControl>(form,"deliveryResult").Text,Does.Contain("sonra olamaz"));
    }
    [Test]
    public void SentMessagesListWorksOfflineRefreshesNewRowsAndDoesNotAutoSelectTheFirstOfficeDay()
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftSentDates",Guid.NewGuid().ToString("N"));var logs=new SmsLogStore(Path.Combine(directory,"logs"));DateTime day=DateTime.Today;
        Complete(logs.AppendAsync([Log(day.AddDays(-1).AddHours(10)),Log(day.AddHours(9)),Log(day.AddHours(23).AddMinutes(59)),Log(day.AddDays(1))]));
        using Form1 form=new(new EyfelSoftProvider(directory),new HttpClient(),logs);form.UseTemplateStores(new(Path.Combine(directory,"templates.json")),new(Path.Combine(directory,"custom.json")));
        form.Show();form.Ribbon.Items["SentMessages"].PerformClick();Complete(form.TemplatesCompletion);UiTestPump.DoEvents();
        Find<DateEdit>(form,"sentFrom").EditValue=day.AddDays(-1);Find<DateEdit>(form,"sentTo").EditValue=day;
        Find<SimpleButton>(form,"sentList").PerformClick();Complete(form.SentReportCompletion);
        GridView view=(GridView)Find<GridControl>(form,"sentDetailGrid").MainView;
        Assert.That(view.DataRowCount,Is.EqualTo(3));Assert.That(Find<SimpleButton>(form,"sentList").Enabled,Is.True);
        Complete(logs.AppendAsync([Log(day.AddHours(12),code:"NEW")]));Find<SimpleButton>(form,"sentList").PerformClick();Complete(form.SentReportCompletion);
        Assert.That(view.DataRowCount,Is.EqualTo(4));
        Find<DateEdit>(form,"sentFrom").EditValue=day;Find<SimpleButton>(form,"sentList").PerformClick();Complete(form.SentReportCompletion);
        Assert.That(view.DataRowCount,Is.EqualTo(3));form.SearchBox("SentSms").Text="NEW";UiTestPump.DoEvents();Assert.That(view.DataRowCount,Is.EqualTo(1));
        form.SearchBox("SentSms").Text="";UiTestPump.DoEvents();Assert.That(view.DataRowCount,Is.EqualTo(3));Save(form,"sent-reports-redesign.png");
    }
    private static void Save(Form1 form,string name){using Bitmap bitmap=new(form.Width,form.Height);form.DrawToBitmap(bitmap,new Rectangle(0,0,form.Width,form.Height));bitmap.Save(Path.Combine(TestContext.CurrentContext.TestDirectory,name));}
}
