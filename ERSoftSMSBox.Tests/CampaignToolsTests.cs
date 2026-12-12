using System.Diagnostics;
using System.Net;
using System.Text.Json;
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
public class CampaignToolsTests
{
    private static T Find<T>(Form1 form, string name) where T : Control => (T)form.Controls.Find(name, true).Single();
    private static void Wait(Task task)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(15)) { UiTestPump.DoEvents(); Thread.Sleep(5); }
        Assert.That(task.IsCompleted, Is.True); task.GetAwaiter().GetResult(); UiTestPump.DoEvents();
    }
    private static Form1 Open(string directory, Handler handler, SmsRecipient[] rows, Func<SmsRecipient[]> current)
    {
        NetGsmProvider provider = new(directory);
        provider.SaveAsync(new(true, NetGsmSettings.ApiUrl, "test-key", "EvDunyasi"), default).GetAwaiter().GetResult();
        Form1 form = new(provider, new HttpClient(handler), new SmsLogStore(Path.Combine(directory, "logs")));
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory, "templates.json")), new CustomTemplateStore(Path.Combine(directory, "custom.json")));
        Wait(new ReminderSettingsStore(Path.Combine(directory, "reminder-settings.json")).SaveAsync(new()
        { Enabled = false, PaymentThanksEnabled = false, DueRemindersEnabled = false, BirthdayEnabled = false, TuesdayCampaignEnabled = false }));
        form.CustomerPageReader = (_, _, request, _) => Task.FromResult(new CustomerPage(rows, rows.Length, 1, request.Size));
        form.AutomaticCustomerReader = (_, _, _) => Task.FromResult(new Page<SmsRecipient>(current(), false));
        form.AutomaticClock = () => CampaignTests.Now;
        form.ConfirmSmsOverride = _ => true;
        form.CampaignTemplatePromptOverride = choices => choices[0].Text;
        form.UseAutomaticDatabase(new("test", "LegacySource"));
        form.Show(); form.Ribbon.Items["Customers"].PerformClick(); Wait(form.CustomerPageCompletion);
        return form;
    }
    private static string NewDirectory() => Path.Combine(Path.GetTempPath(), "ERSoftCampaignUi", Guid.NewGuid().ToString("N"));

    [Test]
    public void SelectedCampaignExcludesDebtorsAndUsesNetGsmCommercialConsentFilter()
    {
        string directory = NewDirectory();
        SmsRecipient eligible = CampaignTests.Eligible();
        using Handler handler = new();
        using Form1 form = Open(directory, handler, [eligible, eligible with { CustomerCode = "C2", Debt = 200 }], () => [eligible]);
        GridControl grid = Find<GridControl>(form, "customerGrid");
        ((GridView)grid.MainView).SelectAll();
        grid.ContextMenuStrip!.Items.Find("CustomersCampaignSelected", true).Single().PerformClick();
        Wait(form.CustomerToolsCompletion);
        Assert.That(handler.Messages, Has.Count.EqualTo(1));
        Assert.That(handler.Messages[0].GetProperty("iysFilter").GetString(), Is.EqualTo("BRAND"));
        Assert.That(Find<LabelControl>(form, "statusCustomers").Text, Does.Contain("Kapsam dışı: 1"));
    }

    [Test]
    public void CustomerBecomingIndebtedAfterLoadingIsNotSentACampaign()
    {
        SmsRecipient snapshot = CampaignTests.Eligible();
        using Handler handler = new();
        using Form1 form = Open(NewDirectory(), handler, [snapshot], () => [snapshot with { Debt = 50 }]);
        GridControl grid = Find<GridControl>(form, "customerGrid");
        grid.ContextMenuStrip!.Items.Find("CustomersCampaignFocused", true).Single().PerformClick();
        Wait(form.CustomerToolsCompletion);
        Assert.That(handler.Messages, Is.Empty);
        Assert.That(Find<LabelControl>(form, "statusCustomers").Text, Does.Contain("gönderilmedi"));
    }

    [Test]
    public void SelectedCampaignScheduleStoresOnlyTheChosenIdentitiesAndDoesNotSendNow()
    {
        string directory = NewDirectory();
        SmsRecipient customer = CampaignTests.Eligible();
        using Handler handler = new();
        using Form1 form = Open(directory, handler, [customer], () => [customer]);
        form.CustomerSchedulePromptOverride = _ => CampaignTests.Now.AddDays(1);
        GridControl grid = Find<GridControl>(form, "customerGrid"); ((GridView)grid.MainView).SelectAll();
        grid.ContextMenuStrip!.Items.Find("CustomersScheduleCampaign", true).Single().PerformClick();
        Wait(form.CustomerToolsCompletion);
        var loading = new AutomaticSmsPlanStore(Path.Combine(directory, "automatic-sms-plans.json")).LoadAsync();
        Wait(loading);
        var plans = loading.Result;
        Assert.That(plans, Has.Count.EqualTo(1));
        Assert.That(plans[0].Recipients, Is.EqualTo(new[] { new SmsCustomerKey("01", "C1") }));
        Assert.That(plans[0].SendOnce, Is.True);
        Assert.That(plans[0].ScheduledAt, Is.EqualTo(CampaignTests.Now.AddDays(1)));
        Assert.That(handler.Messages, Is.Empty);
    }

    [Test]
    public void MoreThanFiveHundredSelectedCustomersAreSentInChunksAfterOneConfirmation()
    {
        SmsRecipient[] rows = Enumerable.Range(1, 501).Select(number => CampaignTests.Eligible("C" + number, "0532" + number.ToString("0000000"))).ToArray();
        using Handler handler = new();
        using Form1 form = Open(NewDirectory(), handler, rows, () => rows);
        var field = typeof(Form1).GetField("smsSendService", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        typeof(SmsSendService).GetProperty(nameof(SmsSendService.Pause))!.SetValue(field.GetValue(form), TimeSpan.Zero);
        int confirmations = 0;
        form.ConfirmSmsOverride = _ => { confirmations++; return true; };
        GridControl grid = Find<GridControl>(form, "customerGrid"); ((GridView)grid.MainView).SelectAll();
        grid.ContextMenuStrip!.Items.Find("CustomersCampaignSelected", true).Single().PerformClick();
        Wait(form.CustomerToolsCompletion);
        Assert.That(handler.Messages, Has.Count.EqualTo(501));
        Assert.That(confirmations, Is.EqualTo(1));
    }

    [Test]
    public void NetGsmIysRejectionIsShownWithTheMissingConfiguration()
    {
        SmsRecipient customer = CampaignTests.Eligible();
        using Handler handler = new() { RejectCampaign = true };
        using Form1 form = Open(NewDirectory(), handler, [customer], () => [customer]);
        GridControl grid = Find<GridControl>(form, "customerGrid");
        grid.ContextMenuStrip!.Items.Find("CustomersCampaignFocused", true).Single().PerformClick();
        Wait(form.CustomerToolsCompletion);
        Assert.That(Find<LabelControl>(form, "statusCustomers").Text, Does.Contain("İYS marka").And.Contain("Netgsm"));
        Assert.That(handler.Messages, Has.Count.EqualTo(1));
    }

    internal sealed class Handler : HttpMessageHandler
    {
        internal List<JsonElement> Messages { get; } = [];
        internal bool RejectCampaign;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/auth/"))
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"test-access","refresh_token":"test-refresh","expires_in":86400}""") };
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Messages.Add(body.RootElement.Clone());
            if (RejectCampaign) return new(HttpStatusCode.UnprocessableEntity) { Content = new StringContent("""{"code":"REJECTED_IYS"}""") };
            return new(HttpStatusCode.Accepted) { Content = new StringContent("""{"jobId":"123456","status":"QUEUED","accepted":1,"rejected":0}""") };
        }
    }
}
