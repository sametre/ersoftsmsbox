using System.Diagnostics;
using System.Net;
using System.Threading;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture, Apartment(ApartmentState.STA), NonParallelizable, SetUICulture("tr-TR")]
public class NetGsmApiSettingsTests
{
    [Test]
    public void SaveAndConnectStoresCredentialsAndSelectsTheSingleApprovedHeader()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftNetGsmUi", Guid.NewGuid().ToString("N"));
        NetGsmProvider provider = new(directory);
        using Handler handler = new();
        using Form1 form = new(provider, new HttpClient(handler), new SmsLogStore(Path.Combine(directory, "logs")));
        form.Show();
        form.Ribbon.Items["ConnectionSettings"].PerformClick();
        Complete(form);
        Find<TextEdit>(form, "apiKey").Text = "test-password";
        Find<SimpleButton>(form, "apiSaveConnect").PerformClick();
        Complete(form);
        SmsProviderDraft stored = provider.LoadAsync().GetAwaiter().GetResult();
        Assert.Multiple(() =>
        {
            Assert.That(form.Ribbon.Items["NetGsm"], Is.Not.Null);
            Assert.That(form.Ribbon.Items["EyfelSoft"], Is.Null);
            Assert.That(Find<TextEdit>(form, "apiKey").Properties.UseSystemPasswordChar, Is.True);
            Assert.That(Find<TextEdit>(form, "apiSender").Text, Is.EqualTo("EV DUNYASI"));
            Assert.That(Find<Control>(form, "apiResult").Text, Does.Contain("doğrulandı").And.Contain("EV DUNYASI"));
            Assert.That(stored.ApiKey, Is.EqualTo("test-password"));
            Assert.That(stored.Sender, Is.EqualTo("EV DUNYASI"));
            Assert.That(handler.Requests, Is.EqualTo(new[] { "/sms/v3/senders" }));
        });
    }

    [Test]
    public void MissingApiCredentialsShowAnActionableErrorWithoutCallingTheService()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftNetGsmUi", Guid.NewGuid().ToString("N"));
        using Handler handler = new();
        using Form1 form = new(new NetGsmProvider(directory), new HttpClient(handler), new SmsLogStore(Path.Combine(directory, "logs")));
        form.Show();
        form.Ribbon.Items["ConnectionSettings"].PerformClick();
        Complete(form);
        Find<SimpleButton>(form, "apiSaveConnect").PerformClick();
        Complete(form);
        Assert.That(Find<Control>(form, "apiResult").Text, Does.Contain("API anahtarını girin"));
        Assert.That(handler.Requests, Is.Empty);
    }

    private static T Find<T>(Form1 form, string name) where T : Control
        => form.Controls.Find(name, true).OfType<T>().Single();

    private static void Complete(Form1 form)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (!form.ApiSettingsCompletion.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            UiTestPump.DoEvents();
            Thread.Sleep(5);
        }
        Assert.That(form.ApiSettingsCompletion.IsCompleted, Is.True);
        form.ApiSettingsCompletion.GetAwaiter().GetResult();
    }

    private sealed class Handler : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.StartsWith("/auth/")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"test-access","refresh_token":"test-refresh","expires_in":86400}""") });
            Requests.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"count":1,"senders":[{"name":"EV DUNYASI","usable":true}]}""")
            });
        }
    }
}
