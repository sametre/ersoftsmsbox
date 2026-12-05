using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Web;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture, Apartment(ApartmentState.STA), NonParallelizable]
public class ApiTestButtonTests
{
    private const string Accepted = "Mesaj basari ile iletildi.";
    private string directory = "";
    private SmsLogStore Log => new(Path.Combine(directory, "log"));
    private static T Find<T>(Form1 form, string name) where T : Control => (T)form.Controls.Find(name, true).Single();
    private static void WaitUntil(Func<bool> complete)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!complete())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) Assert.Fail("SMS test operation timed out.");
            UiTestPump.DoEvents();
            Thread.Sleep(5);
        }
        UiTestPump.DoEvents();
    }
    private static void Complete(Task task) { WaitUntil(() => task.IsCompleted); task.GetAwaiter().GetResult(); }
    private Form1 Open(HttpMessageHandler handler)
    {
        directory = Path.Combine(Path.GetTempPath(), "ERSoftApiButtonTests", Guid.NewGuid().ToString("N"));
        Form1 form = new(new EyfelSoftProvider(directory), new HttpClient(handler), Log);
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")), new CustomTemplateStore(Path.Combine(directory, "custom.json")));
        form.Show();
        form.Ribbon.Items["ConnectionSettings"].PerformClick();
        Complete(form.ApiSettingsCompletion);
        Find<TextEdit>(form, "apiTestPhone").Text = "0533 987 65 43";
        return form;
    }

    [Test]
    public void TestButtonAutoSavesDraftAndRepeatedClicksActuallySendWithoutAnExtraConfirmation()
    {
        using var handler = new SmsSendServiceTests.ScriptedHandler(_ => new(HttpStatusCode.OK) { Content = new StringContent(Accepted) });
        using Form1 form = Open(handler);
        form.ConfirmSmsOverride = _ => throw new InvalidOperationException("The explicit test button must not open another confirmation.");
        Find<CheckEdit>(form, "apiEnabled").Checked = false;
        Find<CheckEdit>(form, "apiEnabled").Checked = true;
        for (int index = 0; index < 2; index++)
        {
            Assert.That(Find<SimpleButton>(form, "apiTestSend").Enabled, Is.True);
            Find<SimpleButton>(form, "apiTestSend").PerformClick();
            Complete(form.ApiSettingsCompletion);
        }
        Assert.That(handler.Requests, Has.Count.EqualTo(2));
        Assert.That(handler.Requests.All(uri => HttpUtility.ParseQueryString(uri.Query)["gsm"] == "05339876543"), Is.True);
        Assert.That(Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.All(entry => entry.Source == "Test" && entry.Status == SmsLogStatus.Sent), Is.True);
    }

    [Test]
    public void NoAccountBalancePrecheckBlocksTestAndProviderRejectionIsReportedTruthfully()
    {
        using var handler = new SmsSendServiceTests.ScriptedHandler(_ => new(HttpStatusCode.OK)
        { Content = new StringContent("\"Hata : Yetersiz bakiye.\"") });
        using Form1 form = Open(handler);
        Find<SimpleButton>(form, "apiTestSend").PerformClick();
        Complete(form.ApiSettingsCompletion);
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        Assert.That(HttpUtility.ParseQueryString(handler.Requests[0].Query)["gsm"], Is.EqualTo("05339876543"));
        Assert.That(Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single().Status, Is.EqualTo(SmsLogStatus.Failed));
        Assert.That(Find<LabelControl>(form, "apiResult").Text, Does.Contain("Yetersiz bakiye"));
        Assert.That(Find<SimpleButton>(form, "apiTestSend").Enabled, Is.True);
    }

    [Test]
    public void TestButtonIsEnabledDuringAnotherSendAndQueuedTestCanBeCancelled()
    {
        using var handler = new SmsSendServiceTests.ScriptedHandler(_ => new(HttpStatusCode.OK) { Content = new StringContent(Accepted) });
        using Form1 form = Open(handler);
        FieldInfo gate = typeof(Form1).GetField("smsSending", BindingFlags.Instance | BindingFlags.NonPublic)!;
        gate.SetValue(form, true);
        typeof(Form1).GetMethod("UpdateSmsSendControls", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null);
        Assert.That(Find<SimpleButton>(form, "apiTestSend").Enabled, Is.True);
        Find<SimpleButton>(form, "apiTestSend").PerformClick();
        Assert.That(Find<LabelControl>(form, "apiResult").Text, Does.Contain("sıraya alındı"));
        Find<SimpleButton>(form, "apiCancel").PerformClick();
        Complete(form.ApiSettingsCompletion);
        gate.SetValue(form, false);
        Assert.That(handler.Requests, Is.Empty);
        Assert.That(Find<SimpleButton>(form, "apiTestSend").Enabled, Is.True);
    }

    [Test]
    public void AutomaticBatchYieldsAfterCurrentRequestSoTestCanSendWithoutCancellingTheInFlightSms()
    {
        using var handler = new HeldFirstRequestHandler();
        using Form1 form = Open(handler);
        DateTime now = new(2026, 12, 5, 12, 0, 0);
        DatabaseSettings database = new("test-server", "test-db");
        form.UseAutomaticDatabase(database);
        form.AutomaticClock = () => now;
        form.AutomaticCustomerReader = (_, _, _) => Task.FromResult(new Page<SmsRecipient>([
            new SmsRecipient("A", "Ali", "01", "Merkez", "05321234567", 500, null),
            new SmsRecipient("B", "Veli", "01", "Merkez", "05341112233", 0, null)], false));
        Complete(new ReminderSettingsStore(Path.Combine(directory, "reminder-settings.json")).SaveAsync(new() { Enabled = true, DueRemindersEnabled = false }));
        Complete(new AutomaticSmsPlanStore(Path.Combine(directory, "automatic-sms-plans.json")).SaveAsync([
            new AutomaticSmsPlan { Name = "All balances", DatabaseScope = Form1.AutomationDatabaseScope(database), Template = "Hesap {Borc} TL" }]));
        Task automatic = form.CheckAutomaticRemindersAsync();
        WaitUntil(() => handler.Requests.Count == 1);
        Assert.That(Find<SimpleButton>(form, "apiTestSend").Enabled, Is.True);
        Find<SimpleButton>(form, "apiTestSend").PerformClick();
        Task test = form.ApiSettingsCompletion;
        handler.First.TrySetResult(new(HttpStatusCode.OK) { Content = new StringContent(Accepted) });
        Complete(automatic);
        Complete(test);
        var entries = Log.ReadAsync(null, null).GetAwaiter().GetResult().Entries;
        Assert.That(handler.Requests, Has.Count.EqualTo(2));
        Assert.That(entries.Count(entry => entry.Source == "Test" && entry.Status == SmsLogStatus.Sent), Is.EqualTo(1));
        Assert.That(entries.Count(entry => entry.Source == "AutomaticBulk" && entry.Status == SmsLogStatus.Sent), Is.EqualTo(1));
        Assert.That(entries.Count(entry => entry.Status == SmsLogStatus.Unknown), Is.Zero);
        Assert.That(entries.Single(entry => entry.Status == SmsLogStatus.NotSent).Detail, Does.Contain("Test SMS"));
    }

    private sealed class HeldFirstRequestHandler : HttpMessageHandler
    {
        internal List<Uri> Requests { get; } = [];
        internal TaskCompletionSource<HttpResponseMessage> First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(request.RequestUri!);
            return Requests.Count == 1 ? First.Task.WaitAsync(token)
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Accepted) });
        }
    }
}
