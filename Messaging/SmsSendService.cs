using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// One personalized message ready to send. <see cref="Phone"/> is already normalized (90 + 10 digits).
/// </summary>
public sealed record SmsOutgoing(string CustomerCode, string FullName, string OfficeCode, string OfficeDescription,
    string Phone, string Text, Guid? RetryOf = null, int Attempt = 1,
    string Source = "", string CategoryKey = "", string ScheduleWindow = "", string Scope = "",
    Guid? PlanId = null, string PlanName = "")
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
    public int Failed => Entries.Count(entry => entry.Status == SmsLogStatus.Failed);
    public int Unknown => Entries.Count(entry => entry.Status == SmsLogStatus.Unknown);
    public int NotSent => Entries.Count(entry => entry.Status == SmsLogStatus.NotSent);
}

/// <summary>
/// Sends SMS one by one through the saved Eyfelsoft settings and records every outcome in the SMS log.
/// Nothing is retried automatically: a timeout is logged as "unknown" because the provider may already have sent it.
/// </summary>
public sealed class SmsSendService
{
    /// <summary>Maximum messages in one batch, matching the composer's selection limit.</summary>
    public const int MaxBatchSize = 500;

    /// <summary>The same text to the same number within this window is skipped as a duplicate.</summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromHours(24);

    private readonly EyfelSoftProvider provider;
    private readonly HttpClient httpClient;
    private readonly SmsLogStore log;

    public SmsSendService(EyfelSoftProvider provider, HttpClient httpClient, SmsLogStore log)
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
        SmsLogReadResult recent = await log.ReadAsync(now - DuplicateWindow, now, cancellationToken).ConfigureAwait(false);
        HashSet<(string Phone, string Text)> sent = recent.Entries
            .Where(entry => entry.Status == SmsLogStatus.Sent && entry.Time >= now - DuplicateWindow)
            .Select(entry => (entry.Phone, entry.Message)).ToHashSet();
        List<SmsOutgoing> toSend = [];
        List<SmsOutgoing> duplicates = [];
        foreach (SmsOutgoing message in messages)
        {
            (sent.Contains((message.Phone, message.Text)) ? duplicates : toSend).Add(message);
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
            ScheduleWindow: message.ScheduleWindow, Scope: message.Scope, PlanId: message.PlanId, PlanName: message.PlanName);

    /// <summary>
    /// Sends <paramref name="messages"/> sequentially and logs each outcome immediately.
    /// <paramref name="excluded"/> entries (invalid numbers, duplicates) are logged with the same batch.
    /// Cancelling stops before the next request; the remaining messages are logged as not sent and can be retried.
    /// </summary>
    public async Task<SmsSendSummary> SendAsync(IReadOnlyList<SmsOutgoing> messages, IReadOnlyList<SmsLogEntry> excluded,
        IProgress<SmsSendProgress>? progress, CancellationToken cancellationToken, Func<bool>? maySend = null)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(excluded);
        if (messages.Count > MaxBatchSize)
            throw new ArgumentException(IntegrationText.Get("SmsSelectionRequired"), nameof(messages));
        EyfelSoftSettings settings = await provider.LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        if (!settings.IsActive)
            throw new InvalidOperationException(IntegrationText.Get("SmsProviderInactive"));
        settings.Validate();
        sendingProviderName = settings.ServiceName;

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
            await Record(entry with { BatchId = batchId, Provider = settings.ServiceName }).ConfigureAwait(false);
        }

        EyfelSoftClient client = new(httpClient);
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
            if (cancellationToken.IsCancellationRequested || !withinWindow)
            {
                status = SmsLogStatus.NotSent;
                detail = IntegrationText.Get(!withinWindow ? "ReminderOutsideWindow" : "SmsStoppedBeforeSend");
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
                        Source: message.Source, CategoryKey: message.CategoryKey, ScheduleWindow: message.ScheduleWindow,
                        Scope: message.Scope, PlanId: message.PlanId, PlanName: message.PlanName)], cancellationToken).ConfigureAwait(false);
                }
                try
                {
                    if (cancellationToken.IsCancellationRequested || maySend?.Invoke() == false)
                    {
                        status = SmsLogStatus.NotSent;
                        detail = IntegrationText.Get("ReminderOutsideWindow");
                        retryable = true;
                    }
                    else
                    {
                        detail = await client.SendAsync(settings, message.Phone, message.Text, cancellationToken).ConfigureAwait(false);
                        providerMessageId = EyfelSoftClient.ReadMessageId(detail);
                        status = SmsLogStatus.Sent;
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
                message.CategoryKey, message.ScheduleWindow, message.Scope, message.PlanId, message.PlanName)).ConfigureAwait(false);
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
