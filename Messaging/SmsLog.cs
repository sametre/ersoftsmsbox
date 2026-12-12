using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox.Messaging;

/// <summary>
/// Outcome of one SMS attempt as far as this application can know it.
/// <see cref="Sent"/> means the endpoint returned a positive acknowledgement; it is not an operator or handset receipt.
/// </summary>
public enum SmsLogStatus
{
    /// <summary>The endpoint returned a positive acknowledgement; operator acceptance and delivery are unconfirmed.</summary>
    Sent = 0,

    /// <summary>The provider rejected the message or could not be reached; nothing was delivered.</summary>
    Failed = 1,

    /// <summary>The request timed out or was interrupted; the provider may or may not have sent it.</summary>
    Unknown = 2,

    /// <summary>No request was made: invalid or shared number, duplicate, or the batch was stopped.</summary>
    NotSent = 3,
    /// <summary>Report-only state: accepted by the service, awaiting a handset delivery report.</summary>
    Pending = 4
}

public enum SmsDeliveryState { NotTracked,Pending,Delivered,NotDelivered }

/// <summary>
/// One row of the local SMS send log that feeds the delivery report.
/// </summary>
public sealed record SmsLogEntry(Guid Id, DateTime Time, string BatchId, string Provider, string CustomerCode,
    string FullName, string OfficeCode, string OfficeDescription, string Phone, string Message, SmsLogStatus Status,
    string Detail, bool Retryable = false, int Attempt = 1, Guid? RetryOf = null, string ProviderMessageId = "",
    string Source = "", string CategoryKey = "", string ScheduleWindow = "", string Scope = "",
    Guid? PlanId = null, string PlanName = "", decimal? BalanceAtSend = null, DateTime? PaymentDateAtSend = null,
    string PaymentEventId = "", decimal? PaymentAmount = null, string PaymentCurrency = "", string PaymentDocument = "", string PaymentSourceDatabase = "",
    decimal? OverdueAmount = null, string OverdueCurrency = "",SmsDeliveryState DeliveryState=SmsDeliveryState.NotTracked,
    DateTimeOffset? DeliveredAt=null,string DeliveryFailureCode="",DateTime? DeliveryCheckedAt=null)
{
    /// <summary>
    /// Gets the localized status shown in reports.
    /// </summary>
    public string StatusText => DeliveryState==SmsDeliveryState.NotDelivered ? "İletilemedi" : StatusName(ReportStatus);
    public bool IsNetGsmSms => Source!="WhatsApp" && Provider.StartsWith("Netgsm",StringComparison.OrdinalIgnoreCase);
    public SmsLogStatus ReportStatus => DeliveryState==SmsDeliveryState.Delivered ? SmsLogStatus.Sent
        : DeliveryState==SmsDeliveryState.NotDelivered ? SmsLogStatus.Failed
        : Status==SmsLogStatus.Sent&&IsNetGsmSms ? SmsLogStatus.Pending : Status;
    public string DeliveryText => DeliveryState switch
    {
        SmsDeliveryState.Delivered=>"Müşteriye teslim edildi",
        SmsDeliveryState.NotDelivered=>"Müşteriye iletilemedi"+(DeliveryFailureCode.Length>0?" · "+DeliveryFailureCode:""),
        _=>ReportStatus==SmsLogStatus.Pending?"Netgsm kabul etti · Teslimat bekleniyor":Status==SmsLogStatus.Sent?IntegrationText.Get("SmsDeliveryForwarded")
            :Status==SmsLogStatus.Unknown?IntegrationText.Get("SmsDeliveryUnconfirmed"):"—"
    };

    internal static string StatusName(SmsLogStatus status) => IntegrationText.Get("SmsStatus" + status);

    /// <summary>
    /// Returns diagnostic information without exposing the recipient or the message.
    /// </summary>
    public override string ToString() => $"SmsLogEntry {{ Id = {Id}, Status = {Status} }}";
}

/// <summary>
/// Append-only SMS log under %LocalAppData%\ERSoftSMSBox\sms-log, one file per month.
/// Each line is a DPAPI-protected JSON entry, so phone numbers and balances are readable only by this Windows user.
/// </summary>
public sealed class SmsLogStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ERSoftSMSBox.SmsLog.v1");
    private readonly string directory;
    private readonly SemaphoreSlim gate = new(1, 1);

    public SmsLogStore() : this(null) { }

    internal SmsLogStore(string? directory)
        => this.directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ERSoftSMSBox", "sms-log");

    internal string Directory => directory;

    /// <summary>
    /// Appends entries; each entry goes to the file of the month it was created in.
    /// </summary>
    public async Task AppendAsync(IReadOnlyCollection<SmsLogEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0) return;
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            System.IO.Directory.CreateDirectory(directory);
            foreach (IGrouping<string, SmsLogEntry> month in entries.GroupBy(entry => FileFor(entry.Time)))
            {
                string[] lines = month.Select(Protect).ToArray();
                await File.AppendAllLinesAsync(month.Key, lines, Encoding.ASCII, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Reads entries created between <paramref name="from"/> and <paramref name="to"/> (inclusive days), newest first.
    /// Unreadable lines (another Windows user, damaged file) are skipped and counted.
    /// </summary>
    public async Task<SmsLogReadResult> ReadAsync(DateTime? from, DateTime? to, CancellationToken cancellationToken = default)
    {
        DateTime? start = from?.Date;
        DateTime? end = to?.Date.AddDays(1);
        List<SmsLogEntry> entries = [];
        int unreadable = 0;
        if (!System.IO.Directory.Exists(directory)) return new SmsLogReadResult(entries, 0);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (string file in System.IO.Directory.EnumerateFiles(directory, "sms-*.log"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!MonthOverlaps(file, start, end)) continue;
                string[] lines;
                using (FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (StreamReader reader = new(stream, Encoding.ASCII))
                {
                    string content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                    lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                }
                foreach (string line in lines)
                {
                    SmsLogEntry? entry = Unprotect(line);
                    if (entry is null)
                    {
                        unreadable++;
                        continue;
                    }
                    if ((start is null || entry.Time >= start) && (end is null || entry.Time < end))
                        entries.Add(entry);
                }
            }
        }
        finally
        {
            gate.Release();
        }
        // A durable pre-send claim and its completed outcome share an ID. Keep only the last stored state.
        entries = entries.GroupBy(entry => entry.Id).Select(group => Settled(group.Last())).ToList();
        entries.Sort((left, right) => right.Time.CompareTo(left.Time));

        return new SmsLogReadResult(entries.AsReadOnly(), unreadable);
    }

    /// <summary>
    /// Earlier versions logged some answers that carried the service's own success sentence as uncertain.
    /// They were sent, so they are shown and counted as sent; the stored line is left untouched.
    /// </summary>
    internal static SmsLogEntry Settled(SmsLogEntry entry)
    {
        if(entry.IsNetGsmSms)return entry;
        if (entry.Status is not (SmsLogStatus.Unknown or SmsLogStatus.Failed)) return entry;
        string prefix = IntegrationText.Format("SmsResponseUnconfirmedDetail", IntegrationText.Get("SmsResponseUnconfirmed"), "");
        string detail = entry.Detail.StartsWith(prefix, StringComparison.Ordinal) ? entry.Detail[prefix.Length..] : entry.Detail;
        string failurePrefix=IntegrationText.Format("EyfelSoftApiError","");
        if (detail.StartsWith(failurePrefix,StringComparison.Ordinal)) detail=detail[failurePrefix.Length..];
        if(EyfelSoftClient.IsAmbiguousLegacyReply(detail))return entry with{
            Status=SmsLogStatus.Unknown,Retryable=false,
            Detail=IntegrationText.Format("SmsResponseUnconfirmedDetail",IntegrationText.Get("SmsResponseUnconfirmed"),detail)
        };
        if (!EyfelSoftClient.IsSuccessText(detail) && EyfelSoftClient.ReadMessageId(detail).Length==0) return entry;
        return entry with { Status = SmsLogStatus.Sent, Detail = detail, Retryable = false,
            ProviderMessageId=entry.ProviderMessageId.Length>0 ? entry.ProviderMessageId : EyfelSoftClient.ReadMessageId(detail) };
    }

    private string FileFor(DateTime time) => Path.Combine(directory, $"sms-{time:yyyy-MM}.log");

    private static bool MonthOverlaps(string file, DateTime? start, DateTime? end)
    {
        string name = Path.GetFileNameWithoutExtension(file);
        if (!DateTime.TryParseExact(name.Length > 4 ? name[4..] : "", "yyyy-MM",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime month))
            return false;
        DateTime monthEnd = month.AddMonths(1);
        return (start is null || monthEnd > start) && (end is null || month < end);
    }

    private static string Protect(SmsLogEntry entry)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(entry);
        try
        {
            return Convert.ToBase64String(ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static SmsLogEntry? Unprotect(string line)
    {
        byte[] plain;
        try
        {
            plain = ProtectedData.Unprotect(Convert.FromBase64String(line), Entropy, DataProtectionScope.CurrentUser);
        }
        catch (FormatException) { return null; }
        catch (CryptographicException) { return null; }
        try
        {
            return JsonSerializer.Deserialize<SmsLogEntry>(plain);
        }
        catch (JsonException) { return null; }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}

/// <summary>
/// Result of reading the SMS log: the matching entries and the number of lines that could not be read.
/// </summary>
public sealed record SmsLogReadResult(IReadOnlyList<SmsLogEntry> Entries, int UnreadableCount);
