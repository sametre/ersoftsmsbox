using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;
using ERSoftSMSBox.Integrations;

namespace ERSoftSMSBox;

public partial class Form1
{
    private AutomaticSmsPlanStore automaticPlanStore = new();
    private readonly SimpleButton bulkAutomatic = new();
    private readonly LabelControl bulkAutomaticSummary = new();

    internal static string AutomationDatabaseScope(DatabaseSettings database)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{database.Server.Trim()}|{database.Database.Trim()}".ToUpperInvariant())));

    private void ConfigureBulkAutomation()
    {
        ConfigureToolbarButton(bulkAutomatic, "BulkSmsAutomatic", "AutomaticSmsButton", "Ready");
        bulkAutomatic.Appearance.FontStyleDelta = FontStyle.Bold;
        bulkAutomatic.Click += (_, _) => ShowBulkAutomation();
        bulkAutomaticSummary.Name = "BulkSmsAutomaticSummary";
        bulkAutomaticSummary.Text = GetText("AutomaticSmsInitial");
        bulkAutomaticSummary.AutoSizeMode = LabelAutoSizeMode.Vertical;
        bulkAutomaticSummary.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        bulkAutomaticSummary.Margin = new Padding(3, 4, 3, 5);
    }

    private void ShowBulkAutomation(AutomaticSmsMode initialMode = AutomaticSmsMode.Periodic, string? paymentSource = null)
    {
        if (connectedDatabase is not { } database)
        {
            tabStatus["BulkSms"].Text = GetText("OfficeConnectFirst");
            return;
        }
        string category = (bulkSms.Category.SelectedItem as MessageCategory)?.Key ?? "AllCustomers";
        if (category == "MissingPhone") category = "AllCustomers";
        using AutomaticSmsPlanDialog dialog = new(automaticPlanStore, reminderStore, AutomationDatabaseScope(database),
            officeSummaries.Select(office => new OfficeOption(office.OfficeCode, office.OfficeDescription)).ToArray(),
            initialMode == AutomaticSmsMode.PaymentThanks ? PaymentThanksPlanner.DefaultTemplate : bulkSms.Message.Text,
            initialMode == AutomaticSmsMode.PaymentThanks ? SelectedOfficeCode(financeOffice) : SelectedOfficeCode(bulkSms.Office),
            initialMode == AutomaticSmsMode.PaymentThanks ? "AllCustomers" : category,
            paymentSource ?? screenSettings?.NebimDatabase ?? "", (source, token) => GetReceiptStartAsync(database, source, token), initialMode);
        dialog.Saved += (_, _) => { StartAutomaticReminders(); _ = RefreshBulkAutomationStatusAsync(); };
        dialog.ShowDialog(this);
        _ = RefreshBulkAutomationStatusAsync();
    }

    private async Task RefreshBulkAutomationStatusAsync()
    {
        try
        {
            ReminderSettings settings = await reminderStore.LoadAsync();
            IReadOnlyList<AutomaticSmsPlan> plans = await automaticPlanStore.LoadAsync();
            if (IsDisposed) return;
            string? scope = connectedDatabase is { } database ? AutomationDatabaseScope(database) : null;
            AutomaticSmsPlan[] active = plans.Where(plan => plan.Enabled && plan.DatabaseScope == scope).ToArray();
            bulkAutomaticSummary.Text = settings.Enabled
                ? active.Length == 0 ? GetText("AutomaticSmsInitial") : "Otomatik gönderim açık · " + string.Join("  |  ",
                    active.Select(plan => $"{plan.Name}: {plan.StartTime:HH:mm}–{plan.EndTime:HH:mm}")) + " (Türkiye)"
                : GetText("AutomaticSmsOff");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { if (!IsDisposed) bulkAutomaticSummary.Text = GetText("AutomaticPlanLoadError"); }
    }

    private async Task<bool> RunAutomaticBulkPlansAsync(DatabaseSettings database, IReadOnlyList<AutomaticSmsPlan> plans, CancellationToken token)
    {
        bool ran = false;
        foreach (AutomaticSmsPlan plan in plans)
        {
            if (token.IsCancellationRequested || connectedDatabase != database || apiTestInProgress) break;
            if (plan.Mode == AutomaticSmsMode.PaymentThanks)
            {
                ran |= await RunPaymentThanksAsync(database, plan, token);
                continue;
            }
            DateTime started = AutomaticClock();
            string window = $"{plan.StartTime:HH:mm}–{plan.EndTime:HH:mm} (Türkiye)";
            ReminderRun run = new(started, started, window, GetText("ReminderRunRunning"), 0, 0, 0, 0, 0, "", PlanName: plan.Name, PlanId: plan.Id);
            try
            {
                MessageCategory category = MessageCategory.Find(plan.CategoryKey);
                string office = !plan.AllOffices && plan.OfficeCodes.Length == 1 ? plan.OfficeCodes[0] : "";
                Page<SmsRecipient> customers = await ReadAutomaticCustomersAsync(database,
                    new CustomerFilter(office, "", category, false, screenSettings?.NebimDatabase ?? ""), token);
                SmsLogReadResult history = await smsLogStore.ReadAsync(started.AddDays(-plan.RepeatDays), null, token);
                if (history.UnreadableCount > 0) throw new InvalidDataException(GetText("ReminderHistoryUnreadable"));
                ReminderPlan prepared = AutomaticSmsPlanner.BuildPlan(customers.Items, plan, history.Entries, AutomaticClock(), AutomationDatabaseScope(database));
                if (!RecordAutomaticCheck(plan.Id.ToString(), prepared, started)) continue;
                run = run with { Eligible = prepared.Messages.Count, Scanned = prepared.Scanned,
                    Excluded = prepared.Scanned - prepared.Messages.Count, Detail = prepared.Detail };
                await reminderRuns.SaveAsync(run);
                ran = true;
                SmsSendService sender = new(apiSettingsProvider, apiSettingsHttpClient, smsLogStore) { Clock = AutomaticClock };
                foreach (SmsOutgoing[] batch in prepared.Messages.Chunk(SmsSendService.MaxBatchSize))
                {
                    if (token.IsCancellationRequested || connectedDatabase != database || apiTestInProgress || !AutomaticSmsPlanner.InWindow(plan, AutomaticClock())) break;
                    SmsSendPlan sendPlan = await sender.PlanAsync(batch, token);
                    SmsSendSummary summary = await sender.SendAsync(sendPlan.ToSend,
                        sendPlan.Duplicates.Select(message => sender.NotSent(message, GetText("SmsDuplicateSkipped"))).ToArray(), null, token,
                        () => !IsDisposed && !apiTestInProgress && connectedDatabase == database && AutomaticSmsPlanner.InWindow(plan, AutomaticClock()),
                        () => GetText(apiTestInProgress ? "AutomaticPausedForTest" : "ReminderOutsideWindow"));
                    run = run with { Sent = run.Sent + summary.Sent, Failed = run.Failed + summary.Failed,
                        Unknown = run.Unknown + summary.Unknown, NotSent = run.NotSent + summary.NotSent };
                    await reminderRuns.SaveAsync(run);
                    if (summary.LogFailed) throw new IOException(GetText("SmsLogWriteFailed"));
                }
                int remaining = Math.Max(0, run.Eligible - run.Sent - run.Failed - run.Unknown - run.NotSent);
                run = run with { Finished = AutomaticClock(),
                    Status = GetText(remaining > 0 || token.IsCancellationRequested ? "ReminderRunStopped" : "ReminderRunFinished"),
                    Detail = IntegrationText.Format("ReminderRunSummary", run.Sent, run.Failed, run.Unknown, run.NotSent, remaining) + " · " + prepared.Detail };
                await reminderRuns.SaveAsync(run);
                SetReminderStatus($"{plan.Name} · {run.Finished:dd.MM.yyyy HH:mm:ss} · {window} · {run.Detail}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                or CryptographicException or ArgumentException or InvalidOperationException or SqlException or OperationCanceledException)
            {
                string error = GetText(exception is OperationCanceledException ? "ReminderRunStopped" : "ReminderRunError");
                SetReminderStatus(plan.Name + " · " + error);
                try
                {
                    try
                    {
                        SmsLogReadResult outcomes = await smsLogStore.ReadAsync(started.Date, null);
                        SmsLogEntry[] entries = outcomes.Entries.Where(entry => entry.PlanId == plan.Id && entry.Time >= started).ToArray();
                        run = run with { Sent = entries.Count(entry => entry.Status == SmsLogStatus.Sent),
                            Failed = entries.Count(entry => entry.Status == SmsLogStatus.Failed), Unknown = entries.Count(entry => entry.Status == SmsLogStatus.Unknown),
                            NotSent = entries.Count(entry => entry.Status == SmsLogStatus.NotSent) };
                    }
                    catch (Exception readError) when (readError is IOException or UnauthorizedAccessException or CryptographicException) { }
                    await reminderRuns.SaveAsync(run with { Finished = AutomaticClock(), Status = error, Detail = error + " · " + run.Detail });
                    ran = true;
                }
                catch (Exception logError) when (logError is IOException or UnauthorizedAccessException) { SetReminderStatus(GetText("SmsLogWriteFailed")); }
            }
        }
        return ran;
    }
}
