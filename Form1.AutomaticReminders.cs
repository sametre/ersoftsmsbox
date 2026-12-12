using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using Microsoft.Data.SqlClient;

namespace ERSoftSMSBox;

public partial class Form1
{
    private ReminderSettingsStore reminderStore = new();
    private ReminderRunStore reminderRuns = new();
    internal Func<DateTime> AutomaticClock { get; set; } = () => ReminderPlanner.Now;
    internal Func<DatabaseSettings, CustomerFilter, CancellationToken, Task<Page<SmsRecipient>>>? AutomaticCustomerReader { get; set; }
    internal void UseAutomaticDatabase(DatabaseSettings database,string? sourceDatabase=null)
    {
        connectedDatabase = database;
        if(sourceDatabase is not null)screenSettings=new(database.Database,sourceDatabase);
        UpdateOfficeControls();
    }
    private Task<Page<SmsRecipient>> ReadAutomaticCustomersAsync(DatabaseSettings database, CustomerFilter filter, CancellationToken token)
        => AutomaticCustomerReader?.Invoke(database, filter, token) ?? repository.ReadCustomersAsync(database, filter, token, readAll: true);
    private System.Windows.Forms.Timer? reminderTimer;
    private CancellationTokenSource? reminderOperation;
    private bool reminderBusy;
    private string reminderStatus = "";
    private const int AutomaticBatchSize=50;
    private readonly Dictionary<string, (DateTime Time, string Detail)> automaticIdleChecks = [];

    private bool RecordAutomaticCheck(string key, ReminderPlan plan, DateTime now)
    {
        if (plan.Messages.Count > 0) return true;
        if (automaticIdleChecks.TryGetValue(key, out var previous) && previous.Detail == plan.Detail
            && now - previous.Time < TimeSpan.FromMinutes(30)) return false;
        automaticIdleChecks[key] = (now, plan.Detail);
        return true;
    }

    private void StartAutomaticReminders()
    {
        if (IsDisposed) return;
        reminderOperation?.Cancel();
        if (reminderTimer is null)
        {
            reminderTimer = new System.Windows.Forms.Timer(components!) { Interval = 30_000 };
            reminderTimer.Tick += async (_, _) => await CheckAutomaticRemindersAsync();
            Disposed += (_, _) => reminderOperation?.Cancel();
        }
        reminderTimer.Start();
        _ = CheckAutomaticRemindersAsync();
        _ = RefreshBulkAutomationStatusAsync();
    }

    private async Task EnableAutomaticRemindersAsync()
    {
        ReminderSettings settings = await reminderStore.UpdateAsync(current=>current with { Enabled = true, DueRemindersEnabled = true });
        tabStatus["Templates"].Text = IntegrationText.Format("ReminderActivated", settings.StartTime, settings.EndTime, settings.RepeatDays);
        StartAutomaticReminders();
    }

    private async Task SaveCustomerReminderAsync()
    {
        if (customerCategory.SelectedItem is MessageCategory { Kind: MessageCategoryKind.Campaign })
        {
            await RunCustomerToolAsync("Customers", () => SendCustomerActionAsync("Customers",
                SelectedRows<SmsRecipient>(gridSearches["Customers"]).ToArray(), "Campaign", true));
            return;
        }
        if (customerCategory.SelectedItem is not MessageCategory { Kind: MessageCategoryKind.DueRange } category) return;
        customerReminderSave.Enabled = false;
        try
        {
            await EnsureTemplatesLoadedAsync();
            Dictionary<string, string> saved = new(await templateStore.LoadAsync());
            SmsDraftService.ValidateTemplate(customerTemplate.Text);
            saved[category.Key] = customerTemplate.Text;
            await templateStore.SaveAsync(saved);
            foreach ((string key, string text) in saved) templates[key] = text;
            customerTemplateEdited = false;
            RebuildTemplateList();
            RefreshTemplatePickers();
            tabStatus["Customers"].Text = GetText("TemplateSaved");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            tabStatus["Customers"].Text = exception is ArgumentException ? exception.Message : GetText("ReminderSettingsSaveError");
        }
        finally { if (!IsDisposed) customerReminderSave.Enabled = true; }
    }

    internal async Task CheckAutomaticRemindersAsync()
    {
        if (IsDisposed || reminderBusy || smsSending || apiTestInProgress || updateRestartPending) return;
        reminderBusy = true;
        using CancellationTokenSource cancellation = new();
        reminderOperation = cancellation;
        ReminderRun? run = null;
        bool sending = false;
        bool bulkRan = false;
        FileStream? runLock = null;
        try
        {
            ReminderSettings settings = await reminderStore.LoadAsync(cancellation.Token);
            if (ConnectDatabaseOnStartup) ContinuousRunSupport.PreventSleep(settings.Enabled||settings.PaymentThanksEnabled);
            string window = $"{settings.StartTime:HH:mm}–{settings.EndTime:HH:mm} (Türkiye)";
            if (!settings.Enabled && !settings.PaymentThanksEnabled)
            {
                SetReminderStatus(GetText("ReminderDisabled"));
                return;
            }
            if (reminderStatus.Length == 0)
                SetReminderStatus(IntegrationText.Format("ReminderWaiting", window, settings.RepeatDays));
            DatabaseSettings? database = connectedDatabase;
            if (database is null)
            {
                SetReminderStatus(GetText("ReminderWaitingDatabase"));
                if (ConnectDatabaseOnStartup) await ConnectSavedDatabaseAsync();
                return;
            }
            if (settings.OfficeAutomationPolicy)
            {
                string[] centralCodes = GetCentralOfficeCodes(settings);
                if (centralCodes.Length == 0)
                {
                    SetReminderStatus("Gönderim bekliyor: Otomatik Mesajlar penceresinden merkez ofisi seçin. Merkez ofis belirlenmeden SMS gönderilmez.");
                    return;
                }
                (TimeOnly windowStart, TimeOnly windowEnd) = OfficeAutomationPolicy.Window(settings);
                settings = settings with { StartTime = windowStart, EndTime = windowEnd, CustomSendWindow = true, CentralOfficeCodes = centralCodes };
                window = $"{windowStart:HH:mm}–{windowEnd:HH:mm} (Türkiye) · Merkez hariç tüm ofisler";
            }
            IReadOnlyList<AutomaticSmsPlan> bulkPlans = await ReadAutomaticPlansForRunAsync(cancellation.Token);
            string databaseScope = AutomationDatabaseScope(database);
            AutomaticSmsPlan[] ready = bulkPlans.Select(plan => settings.OfficeAutomationPolicy ? OfficeAutomationPolicy.Apply(plan, settings)
                    :settings.CustomSendWindow?OfficeAutomationPolicy.ApplyWindow(plan,settings):plan with{OnlyOverdueBalances=plan.OnlyOverdueBalances||settings.OnlyOverdueBalances})
                .Where(plan => settings.Enabled && settings.PeriodicPlansEnabled && (plan.Mode!=AutomaticSmsMode.PaymentThanks||!ErSoftDatabaseSetup.IsTarget(database.Database)) && plan.DatabaseScope == databaseScope
                && AutomaticSmsPlanner.InWindow(plan, AutomaticClock())).ToArray();
            if(settings.PaymentThanksEnabled && await GetPaymentFeaturePlanAsync(database,settings,cancellation.Token) is {} feature)
                ready=ready.Prepend(feature).ToArray();
            if (settings.OfficeAutomationPolicy)
                ready = ready.Concat(OfficeAutomationPolicy.BuiltInPlans(settings, databaseScope))
                    .Select(plan => OfficeAutomationPolicy.Apply(plan, settings))
                    .Where(plan => AutomaticSmsPlanner.InWindow(plan, AutomaticClock())).ToArray();
            if ((settings.OfficeAutomationPolicy||settings.CustomSendWindow) && !OfficeAutomationPolicy.InWindow(settings, AutomaticClock()))
            {
                SetReminderStatus($"Servis çalışıyor · SMS gönderimi {OfficeAutomationPolicy.WindowText(settings)} (Türkiye) · Merkez hariç tüm ofisler · Sonraki gönderim penceresi bekleniyor.");
                return;
            }
            AutomaticSmsPlan? paymentFeature=ready.FirstOrDefault(plan=>plan.Id==PaymentFeatureId);
            // Due templates given their own date run even when due reminders as a whole are off.
            IReadOnlyDictionary<string, TemplateSchedule> schedules = await templateScheduleStore.LoadAsync(cancellation.Token);
            bool dueReady = (settings.DueRemindersEnabled || ReminderPlanner.HasDatedDueTemplate(schedules))
                && ReminderPlanner.InWindow(settings, AutomaticClock());
            if (!dueReady && ready.Length == 0)
            {
                string reason = !settings.Enabled
                    ? "Taksit, doğum günü ve kampanya otomasyonu kapalı. Otomatik Mesajlar penceresinden açabilirsiniz."
                    : !settings.DueRemindersEnabled && !ReminderPlanner.HasDatedDueTemplate(schedules)
                        ? "Taksit hatırlatması kapalı; şu anda çalışacak kayıtlı plan yok. Özel planlar: " + (settings.PeriodicPlansEnabled ? "açık." : "kapalı.")
                        : $"Taksit gönderimi kayıtlı saat aralığını bekliyor: {window}.";
                SetReminderStatus(reason + (settings.PaymentThanksEnabled ? " Ödeme teşekkürü ayrı olarak kontrol edilir." : ""));
                return;
            }
            try { runLock = reminderRuns.Lock(); }
            catch (IOException) { SetReminderStatus(GetText("ReminderOtherInstance")); return; }
            // Share the UI send gate with manual sends before the first network await.
            if (smsSending) return;
            smsSending = sending = true;
            smsSendOperation = cancellation;
            UpdateSmsSendControls();
            bulkRan = await RunAutomaticBulkPlansAsync(database, ready, cancellation.Token);
            if (!dueReady || cancellation.IsCancellationRequested || connectedDatabase != database || apiTestInProgress) return;
            DateTime started = AutomaticClock();
            run = new ReminderRun(started, started, window, GetText("ReminderRunRunning"), 0, 0, 0, 0, 0, "");
            SmsProviderDraft providerSettings = await apiSettingsProvider.LoadAsync(cancellation.Token);
            if (!providerSettings.IsActive) throw new InvalidOperationException(GetText("SmsProviderInactive"));
            IReadOnlyDictionary<string, string> savedTemplates = await templateStore.LoadAsync(cancellation.Token);
            // Automatic reminders read all matching customers; the interactive 2,000-row display limit does not apply.
            Page<SmsRecipient> page = await ReadAutomaticCustomersAsync(database,
                new CustomerFilter(settings.OfficeAutomationPolicy ? "" : database.OfficeCode, "", MessageCategory.Find("Overdue"), false, screenSettings?.NebimDatabase ?? ""), cancellation.Token);
            string scope = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{database.Server}|{database.Database}|{database.OfficeCode}".ToUpperInvariant())));
            SmsLogReadResult history = await smsLogStore.ReadAsync(ReminderPlanner.HistoryStart(settings, schedules, started), null, cancellation.Token);
            if (history.UnreadableCount > 0) throw new InvalidDataException(GetText("ReminderHistoryUnreadable"));
            ReminderPlan prepared = ReminderPlanner.BuildPlan(page.Items, savedTemplates, NormalizeLegacyAutomationHistory(history.Entries,database), settings, AutomaticClock(), scope, schedules);
            if (!RecordAutomaticCheck("due:" + scope, prepared, started)) { run = null; return; }
            IReadOnlyList<SmsOutgoing> outgoing = prepared.Messages;
            run = run with { Eligible = outgoing.Count, Scanned = prepared.Scanned,
                Excluded = prepared.Scanned - outgoing.Count, Detail = prepared.Detail };
            await reminderRuns.SaveAsync(run);
            SmsSendService automaticSender = new(apiSettingsProvider, apiSettingsHttpClient, smsLogStore) { Clock = AutomaticClock };
            string serviceIssue = "";
            foreach (SmsOutgoing[] batch in outgoing.Chunk(AutomaticBatchSize))
            {
                if (cancellation.IsCancellationRequested || connectedDatabase != database || apiTestInProgress
                    || !ReminderPlanner.InWindow(settings, AutomaticClock())) break;
                SmsSendPlan plan = await automaticSender.PlanAsync(batch, cancellation.Token);
                SmsSendSummary summary = await automaticSender.SendAsync(plan.ToSend,
                    plan.Duplicates.Select(message => automaticSender.NotSent(message, GetText("SmsDuplicateSkipped"))).ToArray(),
                    null, cancellation.Token, () => !IsDisposed && !apiTestInProgress && connectedDatabase == database && ReminderPlanner.InWindow(settings, AutomaticClock()),
                    () => GetText(apiTestInProgress ? "AutomaticPausedForTest" : "ReminderOutsideWindow"),ValidateOutgoingFinanceAsync);
                run = run with { Sent = run.Sent + summary.ConfirmedSent,Pending=run.Pending+summary.DeliveryPending, Failed = run.Failed + summary.Failed,
                    Unknown = run.Unknown + summary.Unknown, NotSent = run.NotSent + summary.NotSent,
                    AttemptsTracked=true,AttemptIds=[..run.AttemptIds,..summary.Entries.Select(e=>e.Id)] };
                serviceIssue = AutomaticServiceIssue(summary, serviceIssue);
                await reminderRuns.SaveAsync(run);
                if (summary.LogFailed) throw new IOException(GetText("SmsLogWriteFailed"));
                if(paymentFeature is not null&&!cancellation.IsCancellationRequested&&connectedDatabase==database)
                    await RunPaymentFeatureQueueAsync(database,paymentFeature,cancellation.Token);
            }
            int remaining = Math.Max(0, run.Eligible - run.Sent - run.Failed - run.Unknown - run.NotSent-run.Pending);
            run = run with { Finished = AutomaticClock(),
                Status = GetText(remaining > 0 || cancellation.IsCancellationRequested ? "ReminderRunStopped" : "ReminderRunFinished"),
                Detail = IntegrationText.Format("ReminderRunSummary", run.Sent, run.Failed, run.Unknown, run.NotSent, remaining)
                    + $" · Teslimat bekleyen: {run.Pending:n0}"+" · " + prepared.Detail + serviceIssue };
            await reminderRuns.SaveAsync(run);
            SetReminderStatus($"{run.Finished:dd.MM.yyyy HH:mm:ss} · {window} · {run.Detail}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or ArgumentException or InvalidOperationException or SqlException or OperationCanceledException)
        {
            // Persist only a user-facing category, never SQL connection details or provider credentials.
            string detail = GetText(exception switch
            {
                OperationCanceledException => "ReminderRunStopped",
                SqlException => "ReminderDatabaseError",
                CryptographicException => "IntegrationDecryptError",
                JsonException => "IntegrationStorageInvalid",
                IOException or UnauthorizedAccessException => "ReminderStorageError",
                _ => "ReminderRunError"
            });
            SetReminderStatus(detail);
            if (run is not null)
            {
                try
                {
                    try
                    {
                        SmsLogReadResult logged = await smsLogStore.ReadAsync(run.Started.Date, null);
                        SmsLogEntry[] attempted = logged.Entries.Where(entry => entry.Source == "AutomaticDue" && entry.Time >= run.Started).ToArray();
                        run = run with { Sent = attempted.Count(entry => entry.Status == SmsLogStatus.Sent),
                            Failed = attempted.Count(entry => entry.Status == SmsLogStatus.Failed),
                            Unknown = attempted.Count(entry => entry.Status == SmsLogStatus.Unknown),
                            NotSent = attempted.Count(entry => entry.Status == SmsLogStatus.NotSent) };
                    }
                    catch (Exception readError) when (readError is IOException or UnauthorizedAccessException or CryptographicException)
                    { /* Preserve known totals even when the message log is unavailable. */ }
                    await reminderRuns.SaveAsync(run with { Finished = AutomaticClock(), Status = detail, Detail = detail + " · " + run.Detail });
                }
                catch (IOException) { SetReminderStatus(GetText("SmsLogWriteFailed")); }
                catch (UnauthorizedAccessException) { SetReminderStatus(GetText("SmsLogWriteFailed")); }
                catch (CryptographicException) { SetReminderStatus(GetText("SmsLogWriteFailed")); }
            }
        }
        finally
        {
            runLock?.Dispose();
            if (reminderOperation == cancellation) reminderOperation = null;
            if (smsSendOperation == cancellation) smsSendOperation = null;
            reminderBusy = false;
            if (sending) smsSending = false;
            if (!IsDisposed)
            {
                UpdateSmsSendControls();
                if (run is not null || bulkRan)
                {
                    deliveryLoaded = false;
                    InvalidateDashboard();
                    if (deliveryPanel.Visible && !deliveryBusy) DeliveryReportCompletion = LoadDeliveryReportAsync();
                }
            }
        }
    }

    private void SetReminderStatus(string text)
    {
        reminderStatus = text;
        if(!IsDisposed && applicationSettingsPanel.Visible)settingsStatus.Text=text;
        if (!IsDisposed) deliveryAutomaticStatus.Text = text;
        if (automationWindow is { IsDisposed: false }) automationWindow.SetStatus(text);
    }

    private static string AutomaticServiceIssue(SmsSendSummary summary, string previous)
    {
        if (previous.Length > 0) return previous;
        SmsLogEntry? issue = summary.Entries.FirstOrDefault(entry => entry.Status is SmsLogStatus.Failed or SmsLogStatus.Unknown);
        return issue is null ? "" : " · Servis sonucu: " + issue.Detail;
    }
}
