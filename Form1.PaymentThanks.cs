using System.Security.Cryptography;
using System.Text.Json;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using Microsoft.Data.SqlClient;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly PaymentRepository financeRepository = new();
    internal Func<DatabaseSettings, string, FinanceFilter, CancellationToken, Task<IReadOnlyList<PaymentReceipt>>>? AutomaticPaymentReader { get; set; }
    private Task<IReadOnlyList<PaymentReceipt>> ReadPaymentReceiptsAsync(DatabaseSettings database, string source, FinanceFilter filter, CancellationToken token)
        => AutomaticPaymentReader?.Invoke(database, source, filter, token) ?? financeRepository.ReadPaymentsAsync(database, source, filter, token);

    private async Task<DateTime> GetReceiptStartAsync(DatabaseSettings database, string source, CancellationToken token)
    {
        // Validate the actual source table contract before an enabled receipt plan can be persisted.
        await ReadPaymentReceiptsAsync(database, source, new FinanceFilter(null, null, PaymentId: Guid.Empty, ReadAll: true), token);
        return await repository.ReadServerTimeAsync(database, token);
    }

    private async Task<bool> ValidateReceiptMessageAsync(SmsOutgoing message, CancellationToken token)
    {
        if (!await ValidateAutomaticOfficeAsync(message, token)) return false;
        if (message.PaymentEventId.Length == 0) return true;
        if (connectedDatabase is not { } database)
            throw new InvalidOperationException("Ödeme fişini doğrulamak için veritabanına bağlanın.");
        string source = message.PaymentSourceDatabase;
        int separator = message.PaymentEventId.LastIndexOf(':');
        if (!ErSoftSql.IsSafeIdentifier(source) || separator < 0
            || !Guid.TryParseExact(message.PaymentEventId[(separator + 1)..], "N", out Guid id)
            || message.Scope != AutomationDatabaseScope(database with { Database = source })) return false;
        IReadOnlyList<PaymentReceipt> fresh = await ReadPaymentReceiptsAsync(database, source,
            new FinanceFilter(null, null, PaymentId: id, ReadAll: true), token);
        PaymentReceipt? receipt = fresh.SingleOrDefault(row => row.Id == id);
        bool matches=receipt is { CanThank: true, Completed: true, Returned: false } && receipt.CustomerCode == message.CustomerCode
            && receipt.OfficeCode == message.OfficeCode && receipt.Amount == message.PaymentAmount
            && receipt.Currency == message.PaymentCurrency && receipt.Time == message.PaymentDateAtSend
            && (receipt.DocumentNumber.Length > 0 ? receipt.DocumentNumber : receipt.PaymentNumber) == message.PaymentDocument
            && receipt.EventKey(source) == message.PaymentEventId;
        if(!matches)return false;
        return !ErSoftDatabaseSetup.IsTarget(database.Database)
            || (await repository.ResolvePaymentContactAsync(database,message.CustomerCode,token)).Contact?.Phone==message.Phone;
    }

    private async Task<bool> ValidateOutgoingFinanceAsync(SmsOutgoing message,CancellationToken token)
    {
        if (message.PaymentEventId.Length>0) return await ValidateReceiptMessageAsync(message,token);
        if (!await ValidateAutomaticOfficeAsync(message, token)) return false;
        if (message.CategoryKey == "Campaign")
        {
            if (connectedDatabase is not { } campaignDatabase) return false;
            Page<SmsRecipient> fresh = await ReadAutomaticCustomersAsync(campaignDatabase,
                new CustomerFilter(message.OfficeCode, message.CustomerCode, MessageCategory.Find("Campaign"), true, screenSettings?.NebimDatabase ?? ""), token);
            bool matches = fresh.Items.Any(customer => customer.CustomerCode == message.CustomerCode && customer.OfficeCode == message.OfficeCode
                && SmsDraftService.NormalizePhone(customer.Phone) == message.Phone && CampaignEligibility.Allows(customer));
            if (!matches || !ErSoftDatabaseSetup.IsTarget(campaignDatabase.Database)) return matches;
            return await repository.ReadCurrentBalanceAsync(campaignDatabase, message.CustomerCode, token) == 0
                && await repository.ReadCurrentBalanceAsync(campaignDatabase, message.CustomerCode, token,remainingInstallment:true) == 0
                && (await repository.ReadCurrentOverdueAsync(campaignDatabase, message.CustomerCode, token)).Amount == 0
                && await repository.CurrentCaseMatchesAsync(campaignDatabase, message.CustomerCode, "Campaign", token);
        }
        if (message.OverdueAmount is null) return !MessageCategory.All.Any(category=>category.Key==message.CategoryKey && category.Kind==MessageCategoryKind.DueRange);
        if (connectedDatabase is not { } database) return false;
        if(ErSoftDatabaseSetup.IsTarget(database.Database))
        {
            var current=await repository.ReadCurrentOverdueAsync(database,message.CustomerCode,token);
            return current.Amount>0&&current.Amount==message.OverdueAmount&&current.Currency==message.OverdueCurrency
                &&await repository.CurrentCaseMatchesAsync(database,message.CustomerCode,message.CategoryKey,token);
        }
        string source=message.PaymentSourceDatabase.Length>0 ? message.PaymentSourceDatabase : screenSettings?.NebimDatabase ?? "";
        Page<SmsRecipient> page=await ReadAutomaticCustomersAsync(database,
            new CustomerFilter(message.OfficeCode,message.CustomerCode,MessageCategory.Find(message.CategoryKey.Length>0 ? message.CategoryKey : "Overdue"),true,source),token);
        return page.Items.Any(customer=>customer.CustomerCode==message.CustomerCode && customer.OfficeCode==message.OfficeCode
            && customer.OverdueAmount>0 && customer.OverdueAmount==message.OverdueAmount && customer.OverdueCurrency==message.OverdueCurrency);
    }

    private async Task<bool> RunPaymentThanksAsync(DatabaseSettings database, AutomaticSmsPlan plan, CancellationToken token)
    {
        if(plan.Id==PaymentFeatureId)return await RunPaymentFeatureQueueAsync(database,plan,token);
        DateTime started = AutomaticClock();
        string scope = AutomationDatabaseScope(database with { Database = plan.ReceiptDatabase });
        ReminderRun run = new(started, started, AutomaticSmsPlanner.WindowText(plan),
            GetText("ReminderRunRunning"), 0, 0, 0, 0, 0, "", PlanName: plan.Name, PlanId: plan.Id);
        bool recorded = false;
        try
        {
            IReadOnlyList<PaymentReceipt> receipts = await ReadPaymentReceiptsAsync(database, plan.ReceiptDatabase,
                new FinanceFilter(null, null, CreatedFrom: plan.ReceiptSince, ReadAll: true), token);
            Page<SmsRecipient> contacts = await ReadAutomaticCustomersAsync(database,
                new CustomerFilter("", "", MessageCategory.Find("AllCustomers"), false, ""), token);
            // Receipt IDs are permanent business events. Read their entire local ledger, not a repeat-day window.
            SmsLogReadResult history = await smsLogStore.ReadAsync(null, null, token);
            if (history.UnreadableCount > 0) throw new InvalidDataException(GetText("ReminderHistoryUnreadable"));
            Dictionary<string, string> names = officeSummaries.GroupBy(office => office.OfficeCode)
                .ToDictionary(group => group.Key, group => group.First().OfficeDescription);
            PaymentThanksPlan prepared = PaymentThanksPlanner.Prepare(plan, receipts, contacts.Items, history.Entries, AutomaticClock(), scope, names);
            if (!RecordAutomaticCheck("receipt:" + plan.Id, prepared.Summary, started)) return false;
            run = run with { Eligible = prepared.Summary.Messages.Count, Scanned = prepared.Summary.Scanned,
                Excluded = prepared.Summary.Scanned - prepared.Summary.Messages.Count, Detail = prepared.Summary.Detail };
            await reminderRuns.SaveAsync(run);
            recorded = true;
            SmsSendService sender = new(apiSettingsProvider, apiSettingsHttpClient, smsLogStore) { Clock = AutomaticClock };
            List<SmsLogEntry> skipped = prepared.Skipped.Where(skip => !history.Entries.Any(entry => entry.Scope == scope
                && entry.PaymentEventId == skip.Message.PaymentEventId && entry.Status == SmsLogStatus.NotSent
                && entry.Phone == skip.Message.Phone && entry.Detail == skip.Reason))
                .Select(skip => sender.NotSent(skip.Message, skip.Reason, "receipt-check-" + run.Id.ToString("N"))).ToList();
            await smsLogStore.AppendAsync(skipped, token);
            run = run with { NotSent = skipped.Count };
            foreach (SmsOutgoing[] batch in prepared.Summary.Messages.Chunk(SmsSendService.MaxBatchSize))
            {
                if (token.IsCancellationRequested || connectedDatabase != database || apiTestInProgress || !AutomaticSmsPlanner.InWindow(plan, AutomaticClock())) break;
                SmsSendPlan sending = await sender.PlanAsync(batch, token);
                SmsSendSummary summary = await sender.SendAsync(sending.ToSend,
                    sending.Duplicates.Select(message => sender.NotSent(message, GetText("SmsDuplicateSkipped"))).ToArray(), null, token,
                    () => !IsDisposed && !apiTestInProgress && connectedDatabase == database && AutomaticSmsPlanner.InWindow(plan, AutomaticClock()),
                    () => GetText(apiTestInProgress ? "AutomaticPausedForTest" : "ReminderOutsideWindow"), ValidateReceiptMessageAsync);
                run = run with { Sent = run.Sent + summary.ConfirmedSent,Pending=run.Pending+summary.DeliveryPending, Failed = run.Failed + summary.Failed,
                    Unknown = run.Unknown + summary.Unknown, NotSent = run.NotSent + summary.NotSent };
                await reminderRuns.SaveAsync(run);
                if (summary.LogFailed) throw new IOException(GetText("SmsLogWriteFailed"));
            }
            int remaining = Math.Max(0, run.Eligible - run.Sent - run.Failed - run.Unknown-run.Pending);
            run = run with { Finished = AutomaticClock(), Status = GetText(remaining > 0 ? "ReminderRunStopped" : "ReminderRunFinished"),
                Detail = IntegrationText.Format("ReminderRunSummary", run.Sent, run.Failed, run.Unknown, run.NotSent, remaining) + $" · Teslimat bekleyen: {run.Pending:n0}"+" · " + prepared.Summary.Detail };
            await reminderRuns.SaveAsync(run);
            SetReminderStatus(plan.Name + " · " + run.Detail);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or CryptographicException
            or SqlException or InvalidOperationException or ArgumentException or OperationCanceledException)
        {
            string error = exception is OperationCanceledException ? GetText("ReminderRunStopped")
                : "Ödeme teşekkürü tamamlanamadı. Nebim veritabanını, tablo izinlerini ve SMS servisini kontrol edin.";
            SetReminderStatus(plan.Name + " · " + error);
            try
            {
                try
                {
                    SmsLogReadResult saved = await smsLogStore.ReadAsync(started.Date, null);
                    SmsLogEntry[] attempts = saved.Entries.Where(entry => entry.Scope == scope && entry.PlanId == plan.Id && entry.Time >= started).ToArray();
                    run = run with { Sent = attempts.Count(entry => entry.Status == SmsLogStatus.Sent),
                        Unknown = attempts.Count(entry => entry.Status == SmsLogStatus.Unknown), Failed = attempts.Count(entry => entry.Status == SmsLogStatus.Failed) };
                }
                catch (Exception readError) when (readError is IOException or UnauthorizedAccessException or CryptographicException) { }
                await reminderRuns.SaveAsync(run with { Finished = AutomaticClock(), Status = error, Detail = error + " · " + run.Detail });
                recorded = true;
            }
            catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException) { SetReminderStatus(GetText("SmsLogWriteFailed")); }
        }
        return recorded;
    }
}
