using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Threading;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture, Apartment(ApartmentState.STA), NonParallelizable]
public class WhatsAppFormTests
{
    [Test]
    public void FreeTextModeDoesNotRequireUnusedCloudTemplateParametersAndLogsItsOwnChannel()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftWhatsAppUi", Guid.NewGuid().ToString("N"));
        var settings = new NetGsmWhatsAppSettingsStore(directory);
        Complete(settings.SaveAsync(new(true, "test-user", "test-password")));
        using Handler handler = new();
        SmsLogStore logs = new(Path.Combine(directory, "logs"));
        using NetGsmWhatsAppForm form = new(settings, new HttpClient(handler), logs, [CampaignTests.Eligible()],
            [new("test", "Test mesajı", "Merhaba {AdSoyad}")], (_, _, _) => Task.FromResult(true));
        form.ConfirmSendOverride = _ => true;
        form.Show(); Complete(form.Completion);
        Find<Button>(form, "whatsAppCheck").PerformClick(); Complete(form.Completion);
        Assert.That(Find<DataGridView>(form, "whatsAppParameters").Rows.Count, Is.EqualTo(1));
        Find<CheckBox>(form, "whatsAppFreeText").Checked = true;
        Find<TextBox>(form, "whatsAppMessage").Text = "Merhaba {AdSoyad}";
        Find<Button>(form, "whatsAppSend").PerformClick(); Complete(form.Completion);
        Assert.That(handler.Sends, Is.EqualTo(1));
        Assert.That(handler.LastPath, Does.EndWith("/messages/text"));
        Assert.That(handler.Text, Is.EqualTo("Merhaba Ayşe Yılmaz"));
        var loading = logs.ReadAsync(null, null); Complete(loading);
        var entry = loading.Result.Entries.Single();
        Assert.That(entry.Source, Is.EqualTo("WhatsApp"));
        Assert.That(entry.Provider, Is.EqualTo("Netgsm WhatsApp"));
        Assert.That(entry.Status, Is.EqualTo(SmsLogStatus.Sent));
        Assert.That(new DeliveryReportRow(entry, null).Parts, Is.Zero);
    }
    private static T Find<T>(Control root, string name) where T : Control => (T)root.Controls.Find(name, true).Single();
    private static void Complete(Task task)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!task.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(15)) { UiTestPump.DoEvents(); Thread.Sleep(5); }
        Assert.That(task.IsCompleted, Is.True); task.GetAwaiter().GetResult(); UiTestPump.DoEvents();
    }
    private sealed class Handler : HttpMessageHandler
    {
        internal int Sends; internal string LastPath = "", Text = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            LastPath = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get)
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"status":true,"data":[{"name":"kampanya","language":"tr","category":"MARKETING","status":"APPROVED","components":[{"type":"BODY","text":"Merhaba {{1}}"}]}]}""") };
            Sends++;
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Text = body.RootElement.GetProperty("message").GetString()!;
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"status":true,"data":{"id":"7b82a931-74df-4341-8ed5-f0d37e79e101","status":"sending"}}""") };
        }
    }
}
