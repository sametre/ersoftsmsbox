using System.Net;
using System.Text;
using System.Web;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
[SetUICulture("tr-TR")]
public class SmsSendServiceTests
{
    [Test]
    public async Task WhenAjansWebSmsIsConfiguredThenSendingUsesItsCredentialsAndLogsTheActualProvider()
    {
        string directory = NewDirectory();
        EyfelSoftProvider provider = new(directory);
        await provider.SaveSettingsAsync(new(true, EyfelSoftSettings.AjansWebSmsApiUrl, "TEST", "test-user", "test-password", "test-vendor"));
        ScriptedHandler handler = new(_ => Ok("<string xmlns=\"http://g.iletimx.com/sms_soap/\">ID:12345678</string>"));
        SmsLogStore log = new(Path.Combine(directory, "log"));
        SmsSendService service = new(provider, new HttpClient(handler), log);
        await service.SendAsync([Message("905321234567", "Türkçe test")], [], null, CancellationToken.None);
        Uri sent = handler.Requests.Single();
        var query = HttpUtility.ParseQueryString(sent.Query);
        Assert.That(sent.GetLeftPart(UriPartial.Path), Is.EqualTo(EyfelSoftSettings.AjansWebSmsApiUrl));
        Assert.That(query["username"], Is.EqualTo("test-user"));
        Assert.That(query["password"], Is.EqualTo("test-password"));
        Assert.That(query["vendor"], Is.EqualTo("test-vendor"));
        Assert.That(query["header"], Is.EqualTo("TEST"));
        Assert.That(query["message"], Is.EqualTo("Türkçe test"));
        Assert.That(query["charset"], Is.EqualTo("turkish"));
        SmsLogEntry entry = (await log.ReadAsync(null, null)).Entries.Single();
        Assert.That(entry.Provider, Is.EqualTo("AjansWebSMS"));
        Assert.That(entry.ProviderMessageId, Is.EqualTo("12345678"));
    }

    private const string Accepted = "905321234567\"Mesaj basari ile iletildi pencereyi kapatabilirsiniz.\"";

    private static string NewDirectory() => Path.Combine(Path.GetTempPath(), "ERSoftSendTests", Guid.NewGuid().ToString("N"));

    private static SmsOutgoing Message(string phone, string text = "Merhaba", string name = "Ali Veli")
        => new("C001", name, "01", "Merkez", phone, text);

    private static (SmsSendService Service, SmsLogStore Log, ScriptedHandler Handler) Create(
        params Func<HttpRequestMessage, HttpResponseMessage>[] responses)
    {
        string directory = NewDirectory();
        ScriptedHandler handler = new(responses);
        SmsLogStore log = new(Path.Combine(directory, "log"));
        SmsSendService service = new(new EyfelSoftProvider(directory), new HttpClient(handler), log) { Pause = TimeSpan.Zero };
        return (service, log, handler);
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };

    [Test]
    public async Task WhenProviderAcceptsThenEveryMessageIsSentAndLoggedAsSent()
    {
        (SmsSendService service, SmsLogStore log, ScriptedHandler handler) = Create(_ => Ok(Accepted));

        SmsSendSummary summary = await service.SendAsync([Message("905321234567"), Message("905339876543")], [], null,
            CancellationToken.None);
        SmsLogReadResult stored = await log.ReadAsync(DateTime.Today, DateTime.Today);

        Assert.Multiple(() =>
        {
            Assert.That(handler.Requests, Has.Count.EqualTo(2));
            Assert.That(HttpUtility.ParseQueryString(handler.Requests[0].Query)["gsm"], Is.EqualTo("05321234567"));
            Assert.That(summary.Sent, Is.EqualTo(2));
            Assert.That(stored.Entries, Has.Count.EqualTo(2));
            Assert.That(stored.Entries.All(entry => entry.Status == SmsLogStatus.Sent), Is.True);
            Assert.That(stored.Entries.Select(entry => entry.BatchId).Distinct().Count(), Is.EqualTo(1));
            Assert.That(stored.Entries[0].Detail, Does.Contain("basari"));
            Assert.That(stored.Entries[0].StatusText, Is.EqualTo("Gönderildi"));
        });
    }

    [Test]
    public async Task WhenEndpointReturnsAnUnexpectedSuccessBodyThenItIsUnknownAndNeverAutomaticallyRetryable()
    {
        (SmsSendService service, SmsLogStore log, ScriptedHandler handler) = Create(_ => Ok("OK"));
        SmsSendSummary summary = await service.SendAsync([Message("905321234567")], [], null, CancellationToken.None);
        SmsLogEntry entry = (await log.ReadAsync(null, null)).Entries.Single();
        Assert.That(summary.Sent, Is.Zero);
        Assert.That(summary.Unknown, Is.EqualTo(1));
        Assert.That(entry.Status, Is.EqualTo(SmsLogStatus.Unknown));
        Assert.That(entry.Retryable, Is.False);
        Assert.That(entry.Detail, Does.Contain("belirsiz"));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [TestCase("\"Mesaj basari ile iletildi pencereyi kapatabilirsiniz.\" ek")]
    [TestCase("<b>905321234567 Mesaj başarı ile iletildi</b")]
    public async Task WhenTheSuccessSentenceComesOddlyWrappedThenTheMessageIsSent(string body)
    {
        (SmsSendService service, SmsLogStore log, _) = Create(_ => Ok(body));
        SmsSendSummary summary = await service.SendAsync([Message("905321234567")], [], null, CancellationToken.None);
        Assert.That(summary.Sent, Is.EqualTo(1));
        Assert.That((await log.ReadAsync(null, null)).Entries.Single().Status, Is.EqualTo(SmsLogStatus.Sent));
    }

    [Test]
    public async Task UncertainEntriesWhoseAnswerSaysSentAreShownAsSentButRealFailuresAreNot()
    {
        SmsLogStore log = new(Path.Combine(NewDirectory(), "log"));
        string unconfirmed = IntegrationText.Format("SmsResponseUnconfirmedDetail", IntegrationText.Get("SmsResponseUnconfirmed"), "");
        SmsLogEntry Entry(string detail) => new(Guid.NewGuid(), DateTime.Now, "b", "Eyfelsoft", "C", "Ali", "", "", "905321234567",
            "Merhaba", SmsLogStatus.Unknown, detail);
        SmsLogEntry wasSent = Entry(unconfirmed + "905321234567\"Mesaj basari ile iletildi pencereyi kapatabilirsiniz.\"");
        SmsLogEntry wasNot = Entry(unconfirmed + "905321234567Mesaj iletilemedi lutfen tekrar deneyin.");
        SmsLogEntry silent = Entry(IntegrationText.Get("SmsResponseUnconfirmed"));
        await log.AppendAsync([wasSent, wasNot, silent]);

        IReadOnlyList<SmsLogEntry> read = (await log.ReadAsync(null, null)).Entries;

        SmsLogEntry corrected = read.Single(entry => entry.Id == wasSent.Id);
        Assert.Multiple(() =>
        {
            Assert.That(corrected.Status, Is.EqualTo(SmsLogStatus.Sent));
            Assert.That(corrected.Detail, Does.StartWith("905321234567\"Mesaj basari"));
            Assert.That(read.Single(entry => entry.Id == wasNot.Id).Status, Is.EqualTo(SmsLogStatus.Unknown));
            Assert.That(read.Single(entry => entry.Id == silent.Id).Status, Is.EqualTo(SmsLogStatus.Unknown));
        });
    }

    [Test]
    public async Task WhenTheServiceReturnsAMessageIdThenItIsStoredWithoutClaimingDelivery()
    {
        (SmsSendService service, SmsLogStore log, _) = Create(_ => Ok(
            "<string xmlns=\"http://g.iletimx.com/sms_soap/\">ID:12345678</string>"));
        await service.SendAsync([Message("905321234567")], [], null, CancellationToken.None);
        SmsLogEntry entry = (await log.ReadAsync(null, null)).Entries.Single();
        DeliveryReportRow row = new(entry, null);
        Assert.That(entry.ProviderMessageId, Is.EqualTo("12345678"));
        Assert.That(entry.StatusText, Is.EqualTo("Gönderildi"));
        Assert.That(row.DeliveryText, Is.EqualTo("İletildi"));
        Assert.That(row.CanRetry, Is.False);
    }

    [Test]
    public async Task WhenProviderRejectsOrTimesOutThenFailureAndUnknownAreLoggedSeparately()
    {
        (SmsSendService service, SmsLogStore log, _) = Create(
            _ => Ok("\"Hata : Yetersiz bakiye.\""),
            _ => throw new TaskCanceledException("timeout"),
            _ => Ok(Accepted));

        SmsSendSummary summary = await service.SendAsync(
            [Message("905321234567"), Message("905339876543"), Message("905441112233")], [], null, CancellationToken.None);
        IReadOnlyList<SmsLogEntry> stored = (await log.ReadAsync(null, null)).Entries;

        SmsLogEntry failed = stored.Single(entry => entry.Phone == "905321234567");
        SmsLogEntry unknown = stored.Single(entry => entry.Phone == "905339876543");
        Assert.Multiple(() =>
        {
            Assert.That((summary.Sent, summary.Failed, summary.Unknown), Is.EqualTo((1, 1, 1)));
            Assert.That(failed.Status, Is.EqualTo(SmsLogStatus.Failed));
            Assert.That(failed.Retryable, Is.True);
            Assert.That(failed.Detail, Does.Contain("Yetersiz bakiye"));
            Assert.That(unknown.Status, Is.EqualTo(SmsLogStatus.Unknown));
            Assert.That(unknown.Retryable, Is.False, "A timed-out message may already be sent, so it is never resent automatically.");
        });
    }

    [Test]
    public async Task WhenBatchIsStoppedThenRemainingMessagesAreLoggedAsNotSentAndRetryable()
    {
        using CancellationTokenSource stop = new();
        (SmsSendService service, _, ScriptedHandler handler) = Create(_ =>
        {
            stop.Cancel();
            return Ok(Accepted);
        });

        SmsSendSummary summary = await service.SendAsync(
            [Message("905321234567"), Message("905339876543"), Message("905441112233")], [], null, stop.Token);

        Assert.Multiple(() =>
        {
            Assert.That(handler.Requests, Has.Count.EqualTo(1));
            Assert.That(summary.Entries.Count(entry => entry.Status == SmsLogStatus.NotSent && entry.Retryable), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task WhenIntegrationIsInactiveThenNothingIsRequested()
    {
        string directory = NewDirectory();
        EyfelSoftProvider provider = new(directory);
        await provider.SaveAsync(new SmsProviderDraft(false), CancellationToken.None);
        ScriptedHandler handler = new(_ => Ok(Accepted));
        SmsSendService service = new(provider, new HttpClient(handler), new SmsLogStore(Path.Combine(directory, "log")));

        Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendAsync([Message("905321234567")], [], null, CancellationToken.None));
        Assert.That(handler.Requests, Is.Empty);
    }

    [Test]
    public async Task WhenTheSameTextWasSentRecentlyThenPlanSkipsItButNotOtherNumbersOrTexts()
    {
        (SmsSendService service, _, _) = Create(_ => Ok(Accepted));
        await service.SendAsync([Message("905321234567", "Borç hatırlatma")], [], null, CancellationToken.None);

        SmsSendPlan plan = await service.PlanAsync([Message("905321234567", "Borç hatırlatma"),
            Message("905321234567", "Farklı metin"), Message("905339876543", "Borç hatırlatma")]);

        Assert.Multiple(() =>
        {
            Assert.That(plan.Duplicates, Has.Count.EqualTo(1));
            Assert.That(plan.ToSend, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task WhenLogIsWrittenThenPhoneAndMessageAreNotStoredAsPlainText()
    {
        string directory = NewDirectory();
        SmsLogStore log = new(directory);
        SmsLogEntry entry = new(Guid.NewGuid(), DateTime.Now, "b1", "Eyfelsoft", "C001", "Gizli Müşteri", "01", "Merkez",
            "905321234567", "Borcunuz 1.250,00 TL", SmsLogStatus.Sent, "ok");

        await log.AppendAsync([entry]);
        string raw = string.Concat(Directory.GetFiles(directory).Select(File.ReadAllText));
        SmsLogReadResult read = await log.ReadAsync(DateTime.Today, DateTime.Today);

        Assert.Multiple(() =>
        {
            Assert.That(raw, Does.Not.Contain("905321234567").And.Not.Contain("Gizli").And.Not.Contain("1.250"));
            Assert.That(read.Entries.Single(), Is.EqualTo(entry));
            Assert.That(read.UnreadableCount, Is.Zero);
        });
    }

    [Test]
    public async Task WhenEntriesAreReadByDateThenOtherDaysAndDamagedLinesAreExcluded()
    {
        string directory = NewDirectory();
        SmsLogStore log = new(directory);
        DateTime today = DateTime.Today.AddHours(10);
        SmsLogEntry old = new(Guid.NewGuid(), today.AddMonths(-2), "b", "Eyfelsoft", "", "", "", "", "905321234567", "a",
            SmsLogStatus.Failed, "x");
        SmsLogEntry recent = old with { Id = Guid.NewGuid(), Time = today, Status = SmsLogStatus.Sent };
        await log.AppendAsync([old, recent]);
        await File.AppendAllTextAsync(Path.Combine(directory, $"sms-{today:yyyy-MM}.log"), "not-base64!\n");

        SmsLogReadResult read = await log.ReadAsync(DateTime.Today.AddDays(-1), DateTime.Today);

        Assert.That(read.Entries.Select(entry => entry.Id), Is.EqualTo(new[] { recent.Id }));
        Assert.That(read.UnreadableCount, Is.EqualTo(1));
    }

    [Test]
    public async Task AutomaticSendPersistsClaimBeforeRequestAndReportShowsOnlyCompletedOutcome()
    {
        string directory = NewDirectory();
        SmsLogStore log = new(Path.Combine(directory, "log"));
        ScriptedHandler handler = new(_ =>
        {
            SmsLogEntry claim = log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single();
            Assert.That(claim.Status, Is.EqualTo(SmsLogStatus.Unknown));
            Assert.That(claim.Source, Is.EqualTo("AutomaticDue"));
            return Ok(Accepted);
        });
        SmsSendService service = new(new EyfelSoftProvider(directory), new HttpClient(handler), log) { Pause = TimeSpan.Zero };
        SmsOutgoing message = Message("905321234567") with { Source = "AutomaticDue", CategoryKey = "Due5", ScheduleWindow = "10:00–18:00", Scope = "db" };

        await service.SendAsync([message], [], null, CancellationToken.None);
        SmsLogEntry completed = (await log.ReadAsync(null, null)).Entries.Single();
        DeliveryReportRow row = new(completed, null);

        Assert.That(completed.Status, Is.EqualTo(SmsLogStatus.Sent));
        Assert.That(row.SourceText, Is.EqualTo("Otomatik vadeli"));
        Assert.That(row.ScheduleWindow, Is.EqualTo("10:00–18:00"));
        Assert.That(row.DeliveryText, Does.Not.Contain("Teslim edildi"));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public void AutomaticSendDoesNotContactProviderWhenDurableClaimCannotBeWritten()
    {
        string directory = NewDirectory();
        Directory.CreateDirectory(directory);
        string blocked = Path.Combine(directory, "blocked");
        File.WriteAllText(blocked, "occupies log directory path");
        ScriptedHandler handler = new(_ => Ok(Accepted));
        SmsSendService service = new(new EyfelSoftProvider(directory), new HttpClient(handler), new SmsLogStore(blocked));

        Assert.ThrowsAsync<IOException>(() => service.SendAsync(
            [Message("905321234567") with { Source = "AutomaticDue" }], [], null, CancellationToken.None));
        Assert.That(handler.Requests, Is.Empty);
    }

    [Test]
    public async Task CrossingWindowEndStopsRemainingMessagesWithoutProviderRequests()
    {
        bool open = true;
        (SmsSendService service, SmsLogStore log, ScriptedHandler handler) = Create(_ => { open = false; return Ok(Accepted); });

        SmsSendSummary result = await service.SendAsync([Message("905321234567"), Message("905339876543")], [], null,
            CancellationToken.None, () => open);

        Assert.That(handler.Requests, Has.Count.EqualTo(1));
        Assert.That(result.Sent, Is.EqualTo(1));
        Assert.That(result.NotSent, Is.EqualTo(1));
        Assert.That((await log.ReadAsync(null, null)).Entries.Single(entry => entry.Status == SmsLogStatus.NotSent).Detail,
            Does.Contain("saat aralığı"));
    }

    internal sealed class ScriptedHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] responses) : HttpMessageHandler
    {
        internal List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            Func<HttpRequestMessage, HttpResponseMessage> respond = responses[Math.Min(Requests.Count - 1, responses.Length - 1)];
            return Task.FromResult(respond(request));
        }
    }
}
