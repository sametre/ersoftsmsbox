using System.Net;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class ReceiptThanksTests
{
    internal static readonly DateTime Now = new(2026, 12, 5, 14, 0, 0);
    internal static AutomaticSmsPlan Plan => new() { Name = "Ödeme teşekkürü", DatabaseScope = "ersoft",
        Mode = AutomaticSmsMode.PaymentThanks, ReceiptDatabase = "NebimV3", ReceiptSince = Now.AddHours(-1), AllDay=false,
        Template = PaymentThanksPlanner.DefaultTemplate };
    internal static PaymentLine Line => new(Guid.NewGuid(), Guid.NewGuid(), Now, Now, "A", "01", "P-1", "BELGE-1", "Tahsilat",
        "TRY", 1, "Nakit", 150m, 1, true, false, null);
    internal static PaymentReceipt Receipt => PaymentReceipt.FromLines([Line]).Single();
    internal static SmsRecipient Customer(decimal debt = 0) => new("A", "Ali", "99", "Ev ofisi", "05321234567", debt, null);
    private static PaymentThanksPlan Prepare(IEnumerable<PaymentReceipt> receipts, IEnumerable<SmsRecipient>? contacts = null,
        IEnumerable<SmsLogEntry>? history = null, AutomaticSmsPlan? plan = null, DateTime? now = null)
        => PaymentThanksPlanner.Prepare(plan ?? Plan, receipts.ToArray(), (contacts ?? [Customer()]).ToArray(),
            (history ?? []).ToArray(), now ?? Now, "finance", new Dictionary<string, string> { ["01"] = "Ödeme ofisi" });
    internal static SmsOutgoing Message(PaymentReceipt receipt) => Prepare([receipt]).Summary.Messages.Single();
    private static SmsLogEntry History(PaymentReceipt receipt, SmsLogStatus status)
        => new(Guid.NewGuid(), Now, "batch", "test", "A", "Ali", "01", "", "905321234567", "", status, "",
            Scope: "finance", PaymentEventId: receipt.EventKey("NebimV3"));

    [Test]
    public void SplitCashAndCardAreOneReceiptInDocumentCurrencyWithoutDoublingTheAmount()
    {
        PaymentLine first = Line;
        PaymentReceipt result = PaymentReceipt.FromLines([first, first with { LineId = Guid.NewGuid(), Amount = 250.1234m,
            TypeCode = 2, TypeDescription = "Kredi Kartı" }]).Single();
        Assert.Multiple(() => { Assert.That(result.Amount, Is.EqualTo(400.1234m)); Assert.That(result.CanThank, Is.True);
            Assert.That(result.PaymentTypes, Does.Contain("Nakit").And.Contain("Kredi Kartı")); });
    }

    [TestCase(1)] [TestCase(2)] [TestCase(3)] [TestCase(4)] [TestCase(7)] [TestCase(10)] [TestCase(20)] [TestCase(70)]
    public void PositiveCompletedCollectionTypesAreEligible(int type)
        => Assert.That(PaymentReceipt.FromLines([Line with { TypeCode = type }]).Single().CanThank, Is.True);

    [TestCase(5)] [TestCase(6)] [TestCase(8)] [TestCase(9)]
    [TestCase(40)] [TestCase(50)] [TestCase(60)] [TestCase(61)] [TestCase(62)] [TestCase(63)] [TestCase(255)]
    public void AdjustmentsChangeDebtTransfersAndUnknownTypesNeverProduceThankYou(int type)
        => Assert.That(PaymentReceipt.FromLines([Line with { TypeCode = type }]).Single().CanThank, Is.False);

    [TestCase(100)] [TestCase(-100)]
    public void CashWithChangeAndDiscountAcknowledgesOnlyNetNewMoney(decimal change)
    {
        var cash=Line with{Amount=1000};
        var receipt=PaymentReceipt.FromLines([cash,cash with{LineId=Guid.NewGuid(),TypeCode=6,Amount=change},
            cash with{LineId=Guid.NewGuid(),TypeCode=9,Amount=200}]).Single();
        Assert.That(receipt.CanThank,Is.True);Assert.That(receipt.Amount,Is.EqualTo(900));
    }

    [Test]
    public void IncompleteReturnedReversedNonpositiveOrAmbiguousCurrencyReceiptsAreExcluded()
    {
        PaymentLine original = Line;
        PaymentLine[] invalid = [original with { Completed = false }, original with { Returned = true },
            original with { ReverseDebitLineId = Guid.NewGuid() }, original with { Amount = 0 }, original with { Amount = -1 },
            original with { Amount = null }, original with { Currency = "" }, original with { CurrencyRows = 0 }, original with { CurrencyRows = 2 }];
        foreach (PaymentLine line in invalid)
        {
            PaymentReceipt receipt = PaymentReceipt.FromLines([line]).Single();
            Assert.That(receipt.CanThank, Is.False, line.ToString());
            Assert.That(Prepare([receipt]).Summary.Messages, Is.Empty);
            Assert.That(Prepare([receipt]).Skipped.Single().Reason, Is.Not.Empty);
        }
        Assert.That(PaymentReceipt.FromLines([original, original]).Single().CanThank, Is.False);
        Assert.That(PaymentReceipt.FromLines([original, original with { LineId = Guid.NewGuid(), Currency = "USD" }]).Single().Amount, Is.Null);
    }

    [TestCase(-100)] [TestCase(0)] [TestCase(100)]
    public void RemainingDebtDoesNotGateReceiptAndPaymentOfficeControlsSelection(int debt)
    {
        SmsOutgoing message = Prepare([Receipt], [Customer(debt)], plan: Plan with { AllOffices = false, OfficeCodes = ["01"] })
            .Summary.Messages.Single();
        Assert.That(message.OfficeCode, Is.EqualTo("01"));
        Assert.That(message.Text, Does.Contain("Ödeme ofisi").And.Contain("150,00 TRY"));
        Assert.That(message.BalanceAtSend, Is.EqualTo(debt));
        Assert.That(Prepare([Receipt], plan: Plan with { AllOffices = false, OfficeCodes = ["99"] }).Summary.Messages, Is.Empty);
    }

    [Test]
    public void OnlyReceiptsCreatedSinceActivationSendAndSameDayEqualPaymentsAreIndependent()
    {
        PaymentReceipt first = Receipt, second = first with { Id = Guid.NewGuid() };
        PaymentReceipt old = first with { Id = Guid.NewGuid(), Created = Plan.ReceiptSince!.Value.AddTicks(-1) };
        var result = Prepare([old, first, second, first]);
        Assert.That(result.Summary.Messages, Has.Count.EqualTo(2));
        Assert.That(result.Summary.Messages.Select(message => message.Text).Distinct().Count(), Is.EqualTo(1));
        Assert.That(result.Summary.Messages.Select(message => message.PaymentEventId).Distinct().Count(), Is.EqualTo(2));
        Assert.That(Prepare([first], now: Now.Date.AddHours(20)).Summary.Messages, Is.Empty);
        Assert.That(Prepare([first], plan: Plan with { Enabled = false }).Summary.Messages, Is.Empty);
    }

    [TestCase(SmsLogStatus.Sent)] [TestCase(SmsLogStatus.Unknown)] [TestCase(SmsLogStatus.Failed)]
    public void ReceiptIsNotRepeatedAcrossPlansOrRepeatIntervals(SmsLogStatus status)
    {
        PaymentReceipt receipt = Receipt;
        Assert.That(Prepare([receipt], history: [History(receipt, status)], plan: Plan with { Id = Guid.NewGuid() }, now: Now.AddDays(40))
            .Summary.Messages, Is.Empty);
        Assert.That(Prepare([receipt], history: [History(receipt, status) with { Scope = "other-database" }]).Summary.Messages, Has.Count.EqualTo(1));
    }

    [Test]
    public void MissingOrAmbiguousOwnPhonesWaitAndCanBeResolvedWithoutLosingTheReceipt()
    {
        PaymentReceipt receipt = Receipt;
        foreach (SmsRecipient[] contacts in new[] { Array.Empty<SmsRecipient>(), new[] { Customer() with { Phone = "bad" } },
            new[] { Customer(), Customer() with { Phone = "05339876543" } } })
        {
            var result = Prepare([receipt], contacts);
            Assert.That(result.Summary.Messages, Is.Empty);
            Assert.That(result.Skipped, Has.Count.EqualTo(1));
        }
        Assert.That(Prepare([receipt], history: [History(receipt, SmsLogStatus.NotSent)]).Summary.Messages, Has.Count.EqualTo(1));
    }

    [Test]
    public void RegisteredPhoneOnAnotherAccountDoesNotOverrideThePayingCustomersContact()
    {
        var messages=Prepare([Receipt],[Customer(),Customer() with{CustomerCode="B",FullName="Başka müşteri"}]).Summary.Messages;
        Assert.That(messages,Has.Count.EqualTo(1));Assert.That(messages.Single().CustomerCode,Is.EqualTo("A"));
        Assert.That(messages.Single().FullName,Is.EqualTo("Ali"));
    }

    [Test]
    public void PaymentFieldsPreserveExactMoneyAndNeverReinterpretDocumentTextAsTemplate()
    {
        string text = SmsDraftService.RenderPayment(Customer(), "{OdemeTutari} {ParaBirimi} {OdemeTarihi} {OdemeBelgeNo}",
            1250.1234m, "TRY", Now, "BELGE-{Borc}");
        Assert.That(text, Does.Contain("1.250,1234 TRY").And.Contain("05.12.2026").And.Contain("BELGE-{Borc}"));
        Assert.Throws<ArgumentException>(() => SmsDraftService.Render(Customer(), "{OdemeTutari}"));
        Assert.Throws<ArgumentException>(() => (Plan with { Mode = AutomaticSmsMode.Periodic }).Validate());
    }

    [Test]
    public async Task EventMetadataSurvivesDurableClaimAndReloadAndDifferentEventIsNotTextDuplicate()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftReceiptTests", Guid.NewGuid().ToString("N"));
        SmsLogStore log = new(Path.Combine(directory, "log"));
        SmsOutgoing message = Message(Receipt);
        SmsSendServiceTests.ScriptedHandler handler = new(_ =>
        {
            SmsLogEntry claim = log.ReadAsync(null, null).GetAwaiter().GetResult().Entries.Single();
            Assert.That(claim.Status, Is.EqualTo(SmsLogStatus.Unknown));
            Assert.That(claim.PaymentEventId, Is.EqualTo(message.PaymentEventId));
            Assert.That(claim.PaymentAmount, Is.EqualTo(message.PaymentAmount));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("Mesaj basari ile iletildi.") };
        });
        SmsSendService service = new(new EyfelSoftProvider(directory), new HttpClient(handler), log) { Clock = () => Now, Pause = TimeSpan.Zero };
        await service.SendAsync([message], [], null, CancellationToken.None);
        SmsLogEntry sent = (await new SmsLogStore(Path.Combine(directory, "log")).ReadAsync(null, null)).Entries.Single();
        Assert.Multiple(() => { Assert.That(sent.Status, Is.EqualTo(SmsLogStatus.Sent));
            Assert.That(sent.PaymentDocument, Is.EqualTo("BELGE-1")); Assert.That(sent.PaymentSourceDatabase, Is.EqualTo("NebimV3")); });
        Assert.That((await service.PlanAsync([message])).Duplicates, Has.Count.EqualTo(1));
        Assert.That((await service.PlanAsync([message with { PaymentEventId = "NebimV3:" + Guid.NewGuid().ToString("N") }])).ToSend, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task FreshValidationFailurePreventsHttpAndDoesNotClaimReceiptAsAttempted()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftReceiptTests", Guid.NewGuid().ToString("N"));
        SmsLogStore log = new(Path.Combine(directory, "log"));
        SmsSendServiceTests.ScriptedHandler handler = new(_ => throw new AssertionException("HTTP must not run"));
        SmsSendService service = new(new EyfelSoftProvider(directory), new HttpClient(handler), log) { Clock = () => Now };
        SmsSendSummary result = await service.SendAsync([Message(Receipt)], [], null, CancellationToken.None,
            validateBeforeSend: (_, _) => Task.FromResult(false));
        Assert.That(result.NotSent, Is.EqualTo(1));
        Assert.That(handler.Requests, Is.Empty);
        Assert.That((await log.ReadAsync(null, null)).Entries.Single().Status, Is.EqualTo(SmsLogStatus.NotSent));
    }

    [TestCase(SmsLogStatus.Sent, false)] [TestCase(SmsLogStatus.Unknown, false)]
    [TestCase(SmsLogStatus.Failed, true)] [TestCase(SmsLogStatus.NotSent, true)]
    public async Task ManualReceiptRetryHonorsPermanentHistoryAndBatchHasOneAttemptPerEvent(SmsLogStatus status, bool retryAllowed)
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftReceiptTests", Guid.NewGuid().ToString("N"));
        SmsLogStore log = new(Path.Combine(directory, "log"));
        PaymentReceipt receipt = Receipt;
        SmsLogEntry original = History(receipt, status) with { Time = Now.AddDays(-100) };
        await log.AppendAsync([original]);
        SmsSendService service = new(new EyfelSoftProvider(directory), new HttpClient(), log) { Clock = () => Now };
        SmsOutgoing retry = Message(receipt) with { RetryOf = original.Id, Attempt = 2 };
        SmsSendPlan plan = await service.PlanAsync([retry, retry]);
        Assert.That(plan.ToSend.Count, Is.EqualTo(retryAllowed ? 1 : 0));
        Assert.That(plan.Duplicates.Count, Is.EqualTo(retryAllowed ? 1 : 2));
    }

    [Test]
    public void FailedFreshQueryNeverReachesTheProvider()
    {
        string directory = Path.Combine(Path.GetTempPath(), "ERSoftReceiptTests", Guid.NewGuid().ToString("N"));
        SmsSendServiceTests.ScriptedHandler handler = new(_ => throw new AssertionException("HTTP must not run"));
        SmsSendService service = new(new EyfelSoftProvider(directory), new HttpClient(handler), new SmsLogStore(Path.Combine(directory, "log")));
        Assert.ThrowsAsync<IOException>(() => service.SendAsync([Message(Receipt)], [], null, CancellationToken.None,
            validateBeforeSend: (_, _) => throw new IOException("Database unavailable")));
        Assert.That(handler.Requests, Is.Empty);
    }

    [TestCase(PaymentRepository.PaymentsSql)]
    public void FinancialSqlIsValidAndContainsOnlyASelectStatement(string sql)
    {
        TSqlFragment fragment = new TSql120Parser(true).Parse(new StringReader(sql), out IList<ParseError> errors);
        Assert.That(errors, Is.Empty, string.Join("; ", errors.Select(error => error.Message)));
        TSqlScript script = (TSqlScript)fragment;
        Assert.That(script.Batches.SelectMany(batch => batch.Statements).All(statement => statement is SelectStatement), Is.True);
        Assert.That(sql, Does.Not.Contain("NOLOCK").And.Not.Contain("IsReturn =").And.Not.Contain("PaymentDate"));
    }
}
