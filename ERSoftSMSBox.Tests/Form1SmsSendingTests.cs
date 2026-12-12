using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading;
using System.Web;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
[SetUICulture("tr-TR")]
public class Form1SmsSendingTests
{
    private const string Accepted = "905321234567\"Mesaj basari ile iletildi pencereyi kapatabilirsiniz.\"";

    [Test]
    public void WhenAPhoneIsTypedInNewSmsThenTheMessageIsSentWithoutADatabaseAndAppearsAsSentInTheReport()
    {
        using RecordingHandler handler = new(Accepted);
        using Form1 form = Open(handler, out _);
        List<string> confirmations = [];
        form.ConfirmSmsOverride = text => { confirmations.Add(text); return true; };
        form.Ribbon.Items["NewSms"].PerformClick();
        UiTestPump.DoEvents();

        Find<TextEdit>(form, "NewSmsManualPhone").Text = "0532 123 45 67";
        Find<TextEdit>(form, "NewSmsManualName").Text = "Ayşe Yılmaz";
        Find<MemoEdit>(form, "NewSmsMessage").Text = "Merhaba {AdSoyad}, ödemeniz alınmıştır.";
        SimpleButton send = Find<SimpleButton>(form, "NewSmsSend");
        Assert.That(send.Enabled, Is.True);
        send.PerformClick();
        Wait(() => form.SmsSendCompletion);

        Assert.Multiple(() =>
        {
            Assert.That(handler.Requests, Has.Count.EqualTo(1));
            var query = HttpUtility.ParseQueryString(handler.Requests[0].Query);
            Assert.That(query["gsm"], Is.EqualTo("05321234567"));
            Assert.That(query["mesaj"], Is.EqualTo("Merhaba Ayşe Yılmaz, ödemeniz alınmıştır."));
            Assert.That(handler.Requests[0].Host, Is.EqualTo("www.eyfelsoft.com"));
            Assert.That(confirmations.Single(), Does.Contain("1 alıcıya").And.Contain("0532 123 45 67"));
            Assert.That(Find<Control>(form, "statusNewSms").Text, Does.Contain("Kabul edilen: 1").And.Not.Contain("doğrulanmadı"));
        });

        form.Ribbon.Items["DeliveryReports"].PerformClick();
        Wait(() => form.DeliveryReportCompletion);
        GridView view = (GridView)Find<GridControl>(form, "deliveryGrid").MainView;
        Assert.Multiple(() =>
        {
            Assert.That(Find<Control>(form, "deliveryReportsPanel").Visible, Is.True);
            Assert.That(view.RowCount, Is.EqualTo(1));
            Assert.That(view.GetRowCellValue(0, "StatusText"), Is.EqualTo("Gönderildi"));
            Assert.That(view.GetRowCellValue(0, "DeliveryText"), Is.EqualTo("İletildi"));
            Assert.That(view.GetRowCellValue(0, "FullName"), Is.EqualTo("Ayşe Yılmaz"));
            Assert.That(view.GetRowCellValue(0, "Phone"), Is.EqualTo("0532 123 45 67"));
            Assert.That(Find<Control>(form, "deliverySentTile").Text, Does.EndWith("1"));
        });
    }

    [Test]
    public void WhenTheSendIsNotConfirmedThenNothingIsRequestedOrLogged()
    {
        using RecordingHandler handler = new(Accepted);
        using Form1 form = Open(handler, out SmsLogStore log);
        form.ConfirmSmsOverride = _ => false;
        form.Ribbon.Items["NewSms"].PerformClick();
        UiTestPump.DoEvents();
        Find<TextEdit>(form, "NewSmsManualPhone").Text = "05321234567";
        Find<MemoEdit>(form, "NewSmsMessage").Text = "Deneme";

        Find<SimpleButton>(form, "NewSmsSend").PerformClick();
        Wait(() => form.SmsSendCompletion);

        Assert.That(handler.Requests, Is.Empty);
        Assert.That(log.ReadAsync(null, null).GetAwaiter().GetResult().Entries, Is.Empty);
        Assert.That(Find<Control>(form, "statusNewSms").Text, Does.Contain("onaylanmadı"));
    }

    [Test]
    public void WhenAMessageFailsThenTheReportShowsItAsNotDeliveredAndRetrySendsItAgain()
    {
        using RecordingHandler handler = new("\"Hata : Yetersiz bakiye.\"", Accepted);
        using Form1 form = Open(handler, out _);
        form.ConfirmSmsOverride = _ => true;
        form.Ribbon.Items["NewSms"].PerformClick();
        UiTestPump.DoEvents();
        Find<TextEdit>(form, "NewSmsManualPhone").Text = "05321234567";
        Find<MemoEdit>(form, "NewSmsMessage").Text = "Hatırlatma";
        Find<SimpleButton>(form, "NewSmsSend").PerformClick();
        Wait(() => form.SmsSendCompletion);

        form.Ribbon.Items["DeliveryReports"].PerformClick();
        Wait(() => form.DeliveryReportCompletion);
        GridView view = (GridView)Find<GridControl>(form, "deliveryGrid").MainView;
        ComboBoxEdit status = Find<ComboBoxEdit>(form, "deliveryStatus");
        status.SelectedIndex = 2; // Gitmeyenler
        UiTestPump.DoEvents();
        Assert.That(view.RowCount, Is.EqualTo(1));
        Assert.That(view.GetRowCellValue(0, "StatusText"), Is.EqualTo("Gönderilemedi"));
        Assert.That((string)view.GetRowCellValue(0, "Detail"), Does.Contain("Yetersiz bakiye"));

        SimpleButton retry = Find<SimpleButton>(form, "deliveryRetry");
        Assert.That(retry.Enabled, Is.True);
        Find<GridControl>(form,"deliveryGrid").ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().Single(item=>item.Text=="Başarısız mesajları yeniden gönder").PerformClick();
        Wait(() => form.DeliveryReportCompletion);
        Wait(() => form.SmsSendCompletion);
        Wait(() => form.DeliveryReportCompletion);
        status.SelectedIndex = 0;
        UiTestPump.DoEvents();

        List<string> statuses = Enumerable.Range(0, view.RowCount).Select(row => (string)view.GetRowCellValue(row, "StatusText")).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(handler.Requests, Has.Count.EqualTo(2));
            Assert.That(statuses, Is.EqualTo(new[] { "Gönderildi" }));
            Assert.That((string)view.GetRowCellValue(0, "RetryText"), Does.StartWith("Gönderildi"));
            status.SelectedIndex=3;
            UiTestPump.DoEvents();
            Assert.That(view.RowCount,Is.Zero,"A successful retry must leave the failed filter.");
            Assert.That(retry.Enabled, Is.False, "A message that was resent successfully cannot be resent again.");
        });
    }

    [Test]
    public void WhenTestSmsIsSentFromApiSettingsThenOneRealRequestGoesToTheTypedNumber()
    {
        using RecordingHandler handler = new(Accepted);
        using Form1 form = Open(handler, out _);
        form.ConfirmSmsOverride = _ => true;
        form.Ribbon.Items["ConnectionSettings"].PerformClick();
        Wait(() => form.ApiSettingsCompletion);
        Assert.That(Find<TextEdit>(form, "apiUrl").Text, Is.EqualTo(EyfelSoftSettings.ApiUrl));
        Assert.That(Find<CheckEdit>(form, "apiEnabled").Checked, Is.True);

        Find<TextEdit>(form, "apiTestPhone").Text = "0533 987 65 43";
        Find<SimpleButton>(form, "apiTestSend").PerformClick();
        Wait(() => form.ApiSettingsCompletion);

        Assert.Multiple(() =>
        {
            Assert.That(handler.Requests, Has.Count.EqualTo(1));
            Assert.That(HttpUtility.ParseQueryString(handler.Requests[0].Query)["gsm"], Is.EqualTo("05339876543"));
            Assert.That(Find<Control>(form, "apiResult").Text, Does.Contain("gönderildi").And.Not.Contain("doğrulanmadı").And.Contain("0533 987 65 43"));
        });
    }

    [Test]
    public void WhenApiAddressIsEmptyThenSavingShowsNoEmptyUrlWarning()
    {
        using RecordingHandler handler = new(Accepted);
        using Form1 form = Open(handler, out _);
        form.Ribbon.Items["ConnectionSettings"].PerformClick();
        Wait(() => form.ApiSettingsCompletion);
        Find<TextEdit>(form, "apiUrl").Text = "";

        Find<SimpleButton>(form, "apiSave").PerformClick();
        Wait(() => form.ApiSettingsCompletion);

        Assert.That(Find<Control>(form, "apiResult").Text, Does.Contain("kaydedildi").And.Not.Contain("boş olamaz"));
        Assert.That(Find<SimpleButton>(form, "apiSaveConnect").Enabled, Is.True);
    }

    [Test]
    public void WhenTheTestSmsResponseIsUnrecognizedThenItsScreenShowsUnconfirmedDelivery()
    {
        using RecordingHandler handler = new("OK");
        using Form1 form = Open(handler, out _);
        form.ConfirmSmsOverride = _ => true;
        form.Ribbon.Items["ConnectionSettings"].PerformClick();
        Wait(() => form.ApiSettingsCompletion);
        Find<TextEdit>(form, "apiTestPhone").Text = "0533 987 65 43";
        Find<SimpleButton>(form, "apiTestSend").PerformClick();
        Wait(() => form.ApiSettingsCompletion);
        Assert.That(Find<Control>(form, "apiResult").Text,
            Does.Contain("belirsiz").And.Contain("teslim doğrulanmadı").And.Not.Contain("gönderildi"));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [TestCase("","Belirsiz")]
    [TestCase("905321234567Mesaj iletilemedi lutfen tekrar deneyin.","Belirsiz")]
    [TestCase("Hata: Yetersiz bakiye","Gönderilemedi")]
    public void AReceivedMessageCanBeConfirmedWithoutSendingAgain(string reply,string expectedStatus)
    {
        using RecordingHandler handler = new(reply);
        using Form1 form = Open(handler, out SmsLogStore log);
        form.ConfirmSmsOverride = _ => true;
        form.Ribbon.Items["NewSms"].PerformClick();
        UiTestPump.DoEvents();
        Find<TextEdit>(form, "NewSmsManualPhone").Text = "05321234567";
        Find<MemoEdit>(form, "NewSmsMessage").Text = "Hatırlatma";
        Find<SimpleButton>(form, "NewSmsSend").PerformClick();
        Wait(() => form.SmsSendCompletion);

        form.Ribbon.Items["DeliveryReports"].PerformClick();
        Wait(() => form.DeliveryReportCompletion);
        GridView view = (GridView)Find<GridControl>(form, "deliveryGrid").MainView;
        Assert.That(view.GetRowCellValue(0, "StatusText"), Is.EqualTo(expectedStatus));
        SimpleButton mark = Find<SimpleButton>(form, "deliveryMarkSent");
        Assert.That(mark.Enabled, Is.True);
        view.SelectRow(0);
        Find<GridControl>(form,"deliveryGrid").ContextMenuStrip!.Items.OfType<ToolStripMenuItem>().Single(item=>item.Text=="Telefona ulaştığını onayla").PerformClick();
        Wait(() => form.DeliveryReportCompletion);

        SmsLogEntry entry = log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single();
        Assert.Multiple(() =>
        {
            Assert.That(entry.Status, Is.EqualTo(SmsLogStatus.Sent));
            Assert.That(entry.Detail, Does.StartWith("Telefona ulaştığı kullanıcı tarafından onaylandı"));
            Assert.That(view.GetRowCellValue(0, "StatusText"), Is.EqualTo("Gönderildi"));
            Assert.That(Find<Control>(form, "deliverySentTile").Text, Does.EndWith("1"));
            Assert.That(handler.Requests, Has.Count.EqualTo(1), "Marking must not send the message again.");
            Assert.That(mark.Enabled, Is.False);
        });
    }

    private static Form1 Open(HttpMessageHandler handler, out SmsLogStore log)
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftSendUiTests", Guid.NewGuid().ToString("N"));
        log = new SmsLogStore(Path.Combine(directory, "log"));
        Form1 form = new(new EyfelSoftProvider(directory), new HttpClient(handler), log);
        form.Show();
        UiTestPump.DoEvents();
        return form;
    }

    private static void Wait(Func<Task> current)
    {
        Task task;
        do
        {
            task = current();
            Stopwatch timer = Stopwatch.StartNew();
            while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(15))
            {
                UiTestPump.DoEvents();
                Thread.Sleep(5);
            }
            Assert.That(task.IsCompleted, Is.True, "Operation timed out");
            task.GetAwaiter().GetResult();
            UiTestPump.DoEvents();
        } while (!ReferenceEquals(task, current()));
    }

    private static T Find<T>(Form1 form, string name) where T : Control
        => form.Controls.Find(name, true).OfType<T>().Single();

    private sealed class RecordingHandler(params string[] bodies) : HttpMessageHandler
    {
        internal List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            string body = bodies[Math.Min(Requests.Count - 1, bodies.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) });
        }
    }
}
