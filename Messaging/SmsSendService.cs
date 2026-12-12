using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// One personalized message ready to send. <see cref="Phone"/> is already normalized (90 + 10 digits).
/// </summary>
public sealed record SmsOutgoing(string CustomerCode, string FullName, string OfficeCode, string OfficeDescription,
    string Phone, string Text, Guid? RetryOf = null, int Attempt = 1,
    string Source = "", string CategoryKey = "", string ScheduleWindow = "", string Scope = "",
    Guid? PlanId = null, string PlanName = "", decimal? BalanceAtSend = null, DateTime? PaymentDateAtSend = null,
    string PaymentEventId = "", decimal? PaymentAmount = null, string PaymentCurrency = "", string PaymentDocument = "", string PaymentSourceDatabase = "",
    decimal? OverdueAmount = null, string OverdueCurrency = "")
{
    public override string ToString() => $"SmsOutgoing {{ Attempt = {Attempt} }}";
}

/// <summary>
/// Progress of a running batch.
/// </summary>
public sealed record SmsSendProgress(int Done, int Total, int Sent, int Failed, int Unknown);

/// <summary>
/// Messages that will be sent and those excluded because the same text already reached the same number recently.
/// </summary>
public sealed record SmsSendPlan(IReadOnlyList<SmsOutgoing> ToSend, IReadOnlyList<SmsOutgoing> Duplicates);

/// <summary>
/// Result of a batch: every logged entry, including messages that were not sent.
/// </summary>
public sealed record SmsSendSummary(IReadOnlyList<SmsLogEntry> Entries, bool LogFailed)
{
    public int Sent => Entries.Count(entry => entry.Status == SmsLogStatus.Sent);
    public int ConfirmedSent => Entries.Count(entry => entry.ReportStatus == SmsLogStatus.Sent);
    public int DeliveryPending => Entries.Count(entry => entry.ReportStatus == SmsLogStatus.Pending);
    public int Failed => Entries.Count(entry => entry.Status == SmsLogStatus.Failed);
    public int Unknown => Entries.Count(entry => entry.Status == SmsLogStatus.Unknown);
    public int NotSent => Entries.Count(entry => entry.Status == SmsLogStatus.NotSent);
}

/// <summary>
/// Sends SMS one by one through the saved provider settings and records every outcome in the SMS log.
/// Nothing is retried automatically: a timeout is logged as "unknown" because the provider may already have sent it.
/// </summary>
public sealed class SmsSendService
{
    /// <summary>Maximum messages in one batch, matching the composer's selection limit.</summary>
    public const int MaxBatchSize = 500;

    /// <summary>The same text to the same number within this window is skipped as a duplicate.</summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromHours(24);

    private readonly SmsProvider provider;
    private readonly HttpClient httpClient;
    private readonly SmsLogStore log;

    public SmsSendService(SmsProvider provider, HttpClient httpClient, SmsLogStore log)
    {
        this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
        this.httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// Gets the pause between two requests, keeping bulk sends below provider rate limits.
    /// </summary>
    public TimeSpan Pause { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// Gets the clock used for log entries; replaceable in tests.
    /// </summary>
    public Func<DateTime> Clock { get; init; } = () => DateTime.Now;

    private string? sendingProviderName;
    internal string ProviderName => sendingProviderName ?? provider.Name;

    /// <summary>
    /// Splits <paramref name="messages"/> into those to send and those already sent successfully with identical text
    /// to the same number within <see cref="DuplicateWindow"/>. Retries of failed messages are never duplicates.
    /// </summary>
    public async Task<SmsSendPlan> PlanAsync(IReadOnlyList<SmsOutgoing> messages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        DateTime now = Clock();
        bool receiptBatch = messages.Any(message => message.PaymentEventId.Length > 0);
        SmsLogReadResult history = await log.ReadAsync(receiptBatch ? null : now - DuplicateWindow, now, cancellationToken).ConfigureAwait(false);
        if (receiptBatch && history.UnreadableCount > 0)
            throw new InvalidDataException(IntegrationText.Get("ReminderHistoryUnreadable"));
        SmsLogEntry[] recent = history.Entries.Where(entry => entry.Time >= now - DuplicateWindow && entry.Source != "WhatsApp").ToArray();
        HashSet<(string Phone, string Text)> sent = recent
            .Where(entry => entry.Status == SmsLogStatus.Sent && entry.Time >= now - DuplicateWindow)
            .Select(entry => (entry.Phone, entry.Message)).ToHashSet();
        List<SmsOutgoing> toSend = [];
        List<SmsOutgoing> duplicates = [];
        HashSet<(string Scope, string Event)> plannedReceipts = [];
        foreach (SmsOutgoing message in messages)
        {
            bool duplicate = message.PaymentEventId.Length > 0
                ? !plannedReceipts.Add((message.Scope, message.PaymentEventId))
                    || history.Entries.Any(entry => entry.PaymentEventId == message.PaymentEventId && entry.Scope == message.Scope
                    && (entry.Status is SmsLogStatus.Sent or SmsLogStatus.Unknown || entry.Status == SmsLogStatus.Failed && message.RetryOf is null))
                : message.Source == "AutomaticPayment"
                ? recent.Any(entry => entry.Phone == message.Phone && entry.PlanId == message.PlanId
                    && entry.BalanceAtSend == message.BalanceAtSend && entry.PaymentDateAtSend == message.PaymentDateAtSend
                    && entry.Status is SmsLogStatus.Sent or SmsLogStatus.Unknown)
                : sent.Contains((message.Phone, message.Text));
            (duplicate ? duplicates : toSend).Add(message);
        }

        return new SmsSendPlan(toSend.AsReadOnly(), duplicates.AsReadOnly());
    }

    /// <summary>
    /// Creates a "not sent" log entry for a recipient that was excluded before sending.
    /// </summary>
    public SmsLogEntry NotSent(SmsOutgoing message, string reason, string batchId = "")
        => new(Guid.NewGuid(), Clock(), batchId, ProviderName, message.CustomerCode, message.FullName, message.OfficeCode,
            message.OfficeDescription, message.Phone, message.Text, SmsLogStatus.NotSent, reason, false, message.Attempt,
            message.RetryOf, Source: message.Source, CategoryKey: message.CategoryKey,
            ScheduleWindow: message.ScheduleWindow, Scope: message.Scope, PlanId: message.PlanId, PlanName: message.PlanName,
            BalanceAtSend: message.BalanceAtSend, PaymentDateAtSend: message.PaymentDateAtSend,
            PaymentEventId: message.PaymentEventId, PaymentAmount: message.PaymentAmount,
            PaymentCurrency: message.PaymentCurrency, PaymentDocument: message.PaymentDocument, PaymentSourceDatabase: message.PaymentSourceDatabase,
            OverdueAmount:message.OverdueAmount,OverdueCurrency:message.OverdueCurrency);

    /// <summary>
    /// Sends <paramref name="messages"/> sequentially and logs each outcome immediately.
    /// <paramref name="excluded"/> entries (invalid numbers, duplicates) are logged with the same batch.
    /// Cancelling stops before the next request; the remaining messages are logged as not sent and can be retried.
    /// </summary>
    public async Task<SmsSendSummary> SendAsync(IReadOnlyList<SmsOutgoing> messages, IReadOnlyList<SmsLogEntry> excluded,
        IProgress<SmsSendProgress>? progress, CancellationToken cancellationToken, Func<bool>? maySend = null, Func<string>? guardReason = null,
        Func<SmsOutgoing, CancellationToken, Task<bool>>? validateBeforeSend = null)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(excluded);
        if (messages.Count > MaxBatchSize)
            throw new ArgumentException(IntegrationText.Get("SmsSelectionRequired"), nameof(messages));
        SmsProviderDraft settings = await provider.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (!settings.IsActive)
            throw new InvalidOperationException(IntegrationText.Get("SmsProviderInactive"));
        sendingProviderName = provider.Name;

        string batchId = Clock().ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N")[..6];
        List<SmsLogEntry> entries = [];
        bool logFailed = false;
        async Task Record(SmsLogEntry entry)
        {
            entries.Add(entry);
            try
            {
                await log.AppendAsync([entry], CancellationToken.None).ConfigureAwait(false);
            }
            catch (IOException) { logFailed = true; }
            catch (UnauthorizedAccessException) { logFailed = true; }
            catch (System.Security.Cryptography.CryptographicException) { logFailed = true; }
        }

        foreach (SmsLogEntry entry in excluded)
        {
            await Record(entry with { BatchId = batchId, Provider = provider.Name }).ConfigureAwait(false);
        }
        int sent = 0, failed = 0, unknown = 0;
        for (int index = 0; index < messages.Count; index++)
        {
            SmsOutgoing message = messages[index];
            SmsLogStatus status;
            string detail;
            string providerMessageId = "";
            bool retryable = false;
            Guid entryId = Guid.NewGuid();
            DateTime attemptTime = Clock();
            bool withinWindow = maySend?.Invoke() != false;
            bool recordValid = cancellationToken.IsCancellationRequested || !withinWindow || validateBeforeSend is null
                || await validateBeforeSend(message, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested || !withinWindow || !recordValid)
            {
                status = SmsLogStatus.NotSent;
                detail = !recordValid ? message.CategoryKey=="Campaign" ? "Kampanya uygunluğu veya alıcı bilgileri değişti; mesaj gönderilmedi."
                    : message.OverdueAmount is not null ? "Geciken taksit tutarı değişmiş veya kapanmış; mesaj yeniden hesaplanmadan gönderilmedi."
                    : message.PaymentEventId.Length==0&&AutomaticSmsPlanner.IsAutomatic(message.Source)?"Alıcı, bakiye veya gecikmiş taksit koşulu değişti; otomatik mesaj gönderilmedi."
                    : "Ödeme fişi değişmiş, tamamlanmamış veya iadeye bağlanmış; gönderim yapılmadı."
                    : !withinWindow ? guardReason?.Invoke() ?? IntegrationText.Get("ReminderOutsideWindow") : IntegrationText.Get("SmsStoppedBeforeSend");
                retryable = true;
            }
            else
            {
                if (AutomaticSmsPlanner.IsAutomatic(message.Source))
                {
                    // Persist before touching the provider. A crash or failed final write must never cause a duplicate send.
                    await log.AppendAsync([new SmsLogEntry(entryId, attemptTime, batchId, ProviderName, message.CustomerCode,
                        message.FullName, message.OfficeCode, message.OfficeDescription, message.Phone, message.Text,
                        SmsLogStatus.Unknown, IntegrationText.Get("ReminderPendingConfirmation"),
                        Attempt: message.Attempt, RetryOf: message.RetryOf,
                        Source: message.Source, CategoryKey: message.CategoryKey, ScheduleWindow: message.ScheduleWindow,
                        Scope: message.Scope, PlanId: message.PlanId, PlanName: message.PlanName,
                        BalanceAtSend: message.BalanceAtSend, PaymentDateAtSend: message.PaymentDateAtSend,
                        PaymentEventId: message.PaymentEventId, PaymentAmount: message.PaymentAmount,
                        PaymentCurrency: message.PaymentCurrency, PaymentDocument: message.PaymentDocument,
                        PaymentSourceDatabase: message.PaymentSourceDatabase,OverdueAmount:message.OverdueAmount,OverdueCurrency:message.OverdueCurrency)], cancellationToken).ConfigureAwait(false);
                }
                try
                {
                    if (cancellationToken.IsCancellationRequested || maySend?.Invoke() == false)
                    {
                        status = SmsLogStatus.NotSent;
                        detail = guardReason?.Invoke() ?? IntegrationText.Get("ReminderOutsideWindow");
                        retryable = true;
                    }
                    else
                    {
                        detail = await provider.SendAsync(httpClient, settings, message.Phone, message.Text, cancellationToken, message.CategoryKey=="Campaign").ConfigureAwait(false);
                        status = SmsLogStatus.Sent;
                        providerMessageId=provider.ReadMessageId(detail);
                    }
                }
                catch (OperationCanceledException)
                {
                    status = SmsLogStatus.Unknown;
                    detail = IntegrationText.Get("SmsInterrupted");
                }
                catch (TimeoutException)
                {
                    status = SmsLogStatus.Unknown;
                    detail = IntegrationText.Get("SmsTimeoutUnknown");
                }
                catch (SmsSendUnconfirmedException exception)
                {
                    status = SmsLogStatus.Unknown;
                    detail = exception.Message;
                }
                catch (HttpRequestException exception)
                {
                    status = SmsLogStatus.Failed;
                    detail = exception.Message;
                    retryable = true;
                }
                catch (InvalidDataException exception)
                {
                    status = SmsLogStatus.Failed;
                    detail = exception.Message;
                    retryable = true;
                }
                catch (ArgumentException exception)
                {
                    status = SmsLogStatus.NotSent;
                    detail = exception.Message;
                }
            }
            switch (status)
            {
                case SmsLogStatus.Sent: sent++; break;
                case SmsLogStatus.Failed: failed++; break;
                case SmsLogStatus.Unknown: unknown++; break;
            }
            await Record(new SmsLogEntry(entryId, attemptTime, batchId, ProviderName, message.CustomerCode,
                message.FullName, message.OfficeCode, message.OfficeDescription, message.Phone, message.Text, status,
                detail, retryable, message.Attempt, message.RetryOf, providerMessageId, message.Source,
                message.CategoryKey, message.ScheduleWindow, message.Scope, message.PlanId, message.PlanName,
                message.BalanceAtSend, message.PaymentDateAtSend, message.PaymentEventId, message.PaymentAmount,
                message.PaymentCurrency, message.PaymentDocument, message.PaymentSourceDatabase,message.OverdueAmount,message.OverdueCurrency)).ConfigureAwait(false);
            if (logFailed && AutomaticSmsPlanner.IsAutomatic(message.Source)) break;
            progress?.Report(new SmsSendProgress(index + 1, messages.Count, sent, failed, unknown));
            if (Pause > TimeSpan.Zero && index < messages.Count - 1 && !cancellationToken.IsCancellationRequested)
            {
                try { await Task.Delay(Pause, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { /* the next iteration records the remaining messages as not sent */ }
            }
        }

        return new SmsSendSummary(entries.AsReadOnly(), logFailed);
    }
}
