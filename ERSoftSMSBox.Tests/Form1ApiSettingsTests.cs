using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Integrations;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[NonParallelizable]
[SetUICulture("tr-TR")]
public class Form1ApiSettingsTests
{
    [Test]
    public void WhenApiSettingsOpenThenOnlyEvDunyasiIsShownWithAFixedAddress()
    {
        using Form1 form = Open(CreateProvider(), new RecordingHandler());
        Assert.Multiple(() =>
        {
            Assert.That(Find<TextEdit>(form, "apiServiceName").Text, Is.EqualTo("Eyfelsoft — Ev Dünyası"));
            Assert.That(Find<TextEdit>(form, "apiServiceName").Properties.ReadOnly, Is.True);
            Assert.That(Find<TextEdit>(form, "apiUrl").Text, Is.EqualTo(EyfelSoftSettings.ApiUrl));
            Assert.That(Find<TextEdit>(form, "apiUrl").Properties.ReadOnly, Is.True);
            foreach (string removed in new[] { "apiService", "apiUsername", "apiPassword", "apiVendor", "apiSender" })
                Assert.That(form.Controls.Find(removed, true), Is.Empty, removed);
            foreach (string removed in new[] { "AjansWebSms", "NetGsm", "IletiMerkezi" })
                Assert.That(form.Ribbon.Items[removed], Is.Null, removed);
            Assert.That(form.Ribbon.Items["EyfelSoft"], Is.Not.Null);
        });
    }

    [Test]
    public void WhenSendingIsTurnedOffAndSavedThenAnotherFormLoadsItWithoutSqlConnection()
    {
        EyfelSoftProvider provider = CreateProvider();
        using (Form1 form = Open(provider, new RecordingHandler()))
        {
            Assert.That(Find<CheckEdit>(form, "apiEnabled").Checked, Is.True);
            Find<CheckEdit>(form, "apiEnabled").Checked = false;
            Find<SimpleButton>(form, "apiSave").PerformClick();
            WaitForApi(form);
            Assert.That(provider.LoadAsync(CancellationToken.None).GetAwaiter().GetResult(),
                Is.EqualTo(new SmsProviderDraft(false, EyfelSoftSettings.ApiUrl)));
        }

        using Form1 reloaded = Open(provider, new RecordingHandler());
        Assert.That(Find<CheckEdit>(reloaded, "apiEnabled").Checked, Is.False);
        Assert.That(Find<SimpleButton>(reloaded, "apiSaveConnect").Enabled, Is.False);
    }

    [Test]
    public void WhenSaveAndConnectIsClickedThenEvDunyasiIsCheckedWithoutSendingSms()
    {
        EyfelSoftProvider provider = CreateProvider();
        SmsProviderDraft expected = new(true, EyfelSoftSettings.ApiUrl);
        using RecordingHandler handler = new()
        {
            BeforeRequest = () => Assert.That(provider.LoadAsync(CancellationToken.None).GetAwaiter().GetResult(), Is.EqualTo(expected))
        };
        using Form1 form = Open(provider, handler);

        Find<SimpleButton>(form, "apiSaveConnect").PerformClick();
        WaitForApi(form);

        Assert.Multiple(() =>
        {
            Assert.That(handler.Requests, Has.Count.EqualTo(1));
            Assert.That(handler.Requests[0].AbsoluteUri, Is.EqualTo(EyfelSoftSettings.ApiUrl));
            Assert.That(Find<Control>(form, "apiResult").Text,
                Does.Contain("ayarları kaydedildi").And.Contain("Servis erişilebilir"));
            Assert.That(form.Controls.Find("databasePanel", true).Single().Visible, Is.False);
        });
    }

    [Test]
    public void WhenConnectionFailsThenSettingsRemainSavedAndFailureIsVisible()
    {
        EyfelSoftProvider provider = CreateProvider();
        using RecordingHandler handler = new() { Status = HttpStatusCode.ServiceUnavailable };
        using Form1 form = Open(provider, handler);

        Find<SimpleButton>(form, "apiSaveConnect").PerformClick();
        WaitForApi(form);

        Assert.That(provider.LoadAsync(CancellationToken.None).GetAwaiter().GetResult().IsActive, Is.True);
        Assert.That(Find<Control>(form, "apiResult").Text, Does.Contain("ayarları kaydedildi").And.Contain("503"));
    }

    [Test]
    public void WhenAnotherMenuOpensDuringConnectionCheckThenCompletionCannotReopenApiScreen()
    {
        EyfelSoftProvider provider = CreateProvider();
        using PendingHandler handler = new();
        using Form1 form = Open(provider, handler);
        Find<SimpleButton>(form, "apiSaveConnect").PerformClick();
        PumpUntil(() => handler.Started, "Connection check did not start");

        form.Ribbon.Items["Customers"].PerformClick();
        WaitForApi(form);
        UiTestPump.DoEvents();

        Assert.Multiple(() =>
        {
            Assert.That(handler.Cancelled, Is.True);
            Assert.That(Find<Control>(form, "apiSettingsPanel").Visible, Is.False);
            Assert.That(Find<Control>(form, "officesPanel").Visible, Is.True);
            Assert.That(Find<Control>(form, "sectionTitle").Text, Is.EqualTo("Müşteriler"));
        });
    }

    [Test]
    public void WhenLeavingAndReturningThenUnsavedApiDraftIsPreservedOnlyOnApiScreen()
    {
        using RecordingHandler handler = new();
        using Form1 form = Open(CreateProvider(), handler);
        Find<CheckEdit>(form, "apiEnabled").Checked = false;
        form.Ribbon.Items["DatabaseSettings"].PerformClick();
        UiTestPump.DoEvents();
        Assert.That(Find<Control>(form, "apiSettingsPanel").Visible, Is.False);
        Assert.That(Find<Control>(form, "databasePanel").Controls.Find("apiUrl", true), Is.Empty);

        form.Ribbon.Items["ConnectionSettings"].PerformClick();
        WaitForApi(form);

        Assert.That(Find<CheckEdit>(form, "apiEnabled").Checked, Is.False);
        Assert.That(handler.Requests, Is.Empty);
    }

    [Test]
    public void WhenTheIntegrationsPageOpensThenTheEvDunyasiAddressIsVisibleAndCannotBeChanged()
    {
        using Form1 form = Open(CreateProvider(), new RecordingHandler());
        form.Ribbon.Items["EyfelSoft"].PerformClick();
        UiTestPump.DoEvents();
        TextEdit address = Find<TextEdit>(form, "integrationIdentifier");
        Assert.Multiple(() =>
        {
            Assert.That(Find<Control>(form, "integrationsPanel").Visible, Is.True);
            Assert.That(address.Text, Is.EqualTo(EyfelSoftSettings.ApiUrl));
            Assert.That(address.Properties.ReadOnly, Is.True);
            Assert.That(address.Properties.UseSystemPasswordChar, Is.False);
            Assert.That(Find<Control>(form, "sectionTitle").Text, Is.EqualTo("Eyfelsoft — Ev Dünyası"));
            foreach (string removed in new[] { "integrationProvider", "integrationSecret", "integrationSender", "integrationUsername", "integrationVendor" })
                Assert.That(form.Controls.Find(removed, true), Is.Empty, removed);
        });
    }

    private static EyfelSoftProvider CreateProvider() => new(Path.Combine(Path.GetTempPath(),
        "ERSoftApiUiTests", Guid.NewGuid().ToString("N")));

    private static Form1 Open(EyfelSoftProvider provider, HttpMessageHandler handler)
    {
        Form1 form = new(provider, new HttpClient(handler));
        form.Show();
        form.Ribbon.Items["ConnectionSettings"].PerformClick();
        WaitForApi(form);
        return form;
    }

    private static void WaitForApi(Form1 form)
    {
        Task current;
        do
        {
            current = form.ApiSettingsCompletion;
            PumpUntil(() => current.IsCompleted, "API operation timed out");
            current.GetAwaiter().GetResult();
        } while (!ReferenceEquals(current, form.ApiSettingsCompletion));
    }

    private static void PumpUntil(Func<bool> complete, string failure)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (!complete() && timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            UiTestPump.DoEvents();
            Thread.Sleep(5);
        }
        Assert.That(complete(), Is.True, failure);
    }

    private static T Find<T>(Form1 form, string name) where T : Control
        => form.Controls.Find(name, true).OfType<T>().Single();

    private sealed class RecordingHandler : HttpMessageHandler
    {
        internal string Body { get; init; } = "\"Hata : GSM no eksik.\"";
        internal HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        internal Action? BeforeRequest { get; init; }
        internal List<Uri> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            BeforeRequest?.Invoke();
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body) });
        }
    }

    private sealed class PendingHandler : HttpMessageHandler
    {
        internal bool Started { get; private set; }
        internal bool Cancelled { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started = true;
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            throw new InvalidOperationException("The pending request must be cancelled.");
        }
    }
}
