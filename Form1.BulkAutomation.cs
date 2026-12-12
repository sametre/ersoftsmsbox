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

    private async Task<IReadOnlyList<AutomaticSmsPlan>> ReadAutomaticPlansForRunAsync(CancellationToken token)
    {
        try{return await automaticPlanStore.LoadAsync(token);}
        catch(Exception error) when(error is ArgumentException or JsonException or InvalidDataException)
        {
            DateTime now=AutomaticClock();
            string detail="Özel otomatik plan dosyasındaki parametreler geçersiz. Özel planlar atlandı; standart doğum günü, taksit ve ödeme kontrolleri devam eder.";
            SetReminderStatus(detail);
            if(RecordAutomaticCheck("invalid-plan-file",new ReminderPlan([],0,0,0,0,0,0,0),now))
                await reminderRuns.SaveAsync(new(now,now,"09:00–21:00","Özel plan ayarı hatalı",0,0,0,0,0,detail,PlanName:"Özel otomatik planlar"));
            return [];
        }
    }

    private void ConfigureBulkAutomation()
    {
        ConfigureToolbarButton(bulkAutomatic, "BulkSmsAutomatic", "AutomaticSmsButton", "Ready");
        bulkAutomatic.Appearance.FontStyleDelta = FontStyle.Bold;
        bulkAutomatic.Click += (_, _) => ShowAutomaticMessages();
        bulkAutomaticSummary.Name = "BulkSmsAutomaticSummary";
        bulkAutomaticSummary.Text = GetText("AutomaticSmsInitial");
        bulkAutomaticSummary.AutoSizeMode = LabelAutoSizeMode.Vertical;
        bulkAutomaticSummary.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        bulkAutomaticSummary.Margin = new Padding(3, 4, 3, 5);
    }

    private async Task ShowBulkAutomationAsync(AutomaticSmsMode initialMode = AutomaticSmsMode.Periodic, string? paymentSource = null,
        string? categoryOverride=null,string? templateOverride=null,string? officeOverride=null,string? templateKeyOverride=null)
    {
        if (connectedDatabase is null)
        {
            tabStatus["BulkSms"].Text = GetText("OfficeConnectFirst");
            return;
        }
        await EnsureTemplatesLoadedAsync();
        if (IsDisposed || connectedDatabase is not { } database) return;
        string category = categoryOverride ?? (bulkSms.Category.SelectedItem as MessageCategory)?.Key ?? "AllCustomers";
        if (category == "MissingPhone") category = "AllCustomers";
        PlanTemplateOption[] templateOptions = BuildTemplateChoices().Where(choice => PlanTemplates.CanLink(choice.Key))
            .Select(choice =>
            {
                TemplateSchedule schedule = customTemplates.FirstOrDefault(template => PlanTemplates.CustomKey(template.Name) == choice.Key) is { } own
                    ? new TemplateSchedule(own.SendDate, own.RepeatDays)
                    : choice.Key.StartsWith(PlanTemplates.CategoryPrefix, StringComparison.Ordinal)
                        && templateSchedules.TryGetValue(choice.Key[PlanTemplates.CategoryPrefix.Length..], out TemplateSchedule? saved) ? saved
                    : TemplateSchedule.None;
                return new PlanTemplateOption(choice.Key, choice.Display, choice.Text, schedule.SendDate, schedule.RepeatDays);
            }).ToArray();
        using AutomaticSmsPlanDialog dialog = new(automaticPlanStore, reminderStore, AutomationDatabaseScope(database),
            officeSummaries.Select(office => new OfficeOption(office.OfficeCode, office.OfficeDescription)).ToArray(),
            templateOverride ?? (initialMode == AutomaticSmsMode.PaymentThanks ? PaymentThanksPlanner.DefaultTemplate : bulkSms.Message.Text),
            officeOverride ?? SelectedOfficeCode(bulkSms.Office),
            initialMode == AutomaticSmsMode.PaymentThanks ? "AllCustomers" : category,
            paymentSource ?? screenSettings?.NebimDatabase ?? "", (source, token) => GetReceiptStartAsync(database, source, token), initialMode,
            templateOptions: templateOptions,
            initialTemplateKey: templateKeyOverride ?? (initialMode == AutomaticSmsMode.PaymentThanks ? null : bulkSms.UnchangedTemplateKey));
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
            bulkAutomaticSummary.Text = settings.Enabled&&settings.PeriodicPlansEnabled
                ? active.Length == 0 ? GetText("AutomaticSmsInitial") : "Otomatik gönderim açık · " + string.Join("  |  ",
                    active.Select(plan => $"{plan.Name}: {AutomaticSmsPlanner.WindowText(plan)}"))
                : GetText("AutomaticSmsOff");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { if (!IsDisposed) bulkAutomaticSummary.Text = GetText("AutomaticPlanLoadError"); }
    }

    private async Task<(AutomaticSmsPlan? Plan, string? Reason)> ResolvePlanTemplateAsync(AutomaticSmsPlan plan, CancellationToken token)
    {
        if (plan.TemplateKey is null) return (plan, null);
        try
        {
            IReadOnlyDictionary<string, string> categoryTemplates = await templateStore.LoadAsync(token);
            IReadOnlyList<CustomTemplate> own = await customTemplateStore.LoadAsync(token);
            IReadOnlyDictionary<string, TemplateSchedule> schedules = await templateScheduleStore.LoadAsync(token);
            var resolved=PlanTemplates.Resolve(plan, categoryTemplates, own, DateOnly.FromDateTime(AutomaticClock()), schedules);
            if(resolved.Plan is {} active&&active.CategoryKey.StartsWith("Birthday",StringComparison.Ordinal))
                MessageTemplateStore.ValidateForCategory(MessageCategory.Find(active.CategoryKey),active.Template);
            return resolved;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, GetText("TemplateLoadError"));
        }
    }

    private async Task<bool> RunAutomaticBulkPlansAsync(DatabaseSettings database, IReadOnlyList<AutomaticSmsPlan> plans, CancellationToken token)
    {
        bool ran = false;
        AutomaticSmsPlan? paymentFeature=plans.FirstOrDefault(plan=>plan.Id==PaymentFeatureId);
        foreach (AutomaticSmsPlan savedPlan in plans)
        {
            if (token.IsCancellationRequested || connectedDatabase != database || apiTestInProgress) break;
            // A plan tied to a template sends that template's current text, from its date and with its day count.
            (AutomaticSmsPlan? current, string? skipped) resolved;
            try{resolved=await ResolvePlanTemplateAsync(savedPlan, token);}
            catch(ArgumentException error){SetReminderStatus(savedPlan.Name+" · "+error.Message);continue;}
            (AutomaticSmsPlan? current, string? skipped) = resolved;
            if (current is not { } plan)
            {
                SetReminderStatus(savedPlan.Name + " · " + skipped);
                continue;
            }
            if (plan.Mode == AutomaticSmsMode.PaymentThanks)
            {
                ran |= await RunPaymentThanksAsync(database, plan, token);
                continue;
            }
            DateTime started = AutomaticClock();
            string window = AutomaticSmsPlanner.WindowText(plan);
            ReminderRun run = new(started, started, window, GetText("ReminderRunRunning"), 0, 0, 0, 0, 0, "", PlanName: plan.Name, PlanId: plan.Id);
            try
            {
                MessageCategory category = MessageCategory.Find(plan.CategoryKey);
                string office = !plan.AllOffices && plan.OfficeCodes.Length == 1 ? plan.OfficeCodes[0] : "";
                Page<SmsRecipient> customers = await ReadAutomaticCustomersAsync(database,
                    new CustomerFilter(office, "", category, false, category.Kind==MessageCategoryKind.DueRange && plan.ReceiptDatabase.Length>0
                        ? plan.ReceiptDatabase : screenSettings?.NebimDatabase ?? ""), token);
                SmsLogReadResult history = await smsLogStore.ReadAsync(plan.SendOnce ? null : started.AddDays(-plan.RepeatDays), null, token);
                if (history.UnreadableCount > 0) throw new InvalidDataException(GetText("ReminderHistoryUnreadable"));
                ReminderPlan prepared = AutomaticSmsPlanner.BuildPlan(customers.Items, plan, NormalizeLegacyAutomationHistory(history.Entries,database), AutomaticClock(), AutomationDatabaseScope(database));
                if (!RecordAutomaticCheck(plan.Id.ToString(), prepared, started)) continue;
                run = run with { Eligible = prepared.Messages.Count, Scanned = prepared.Scanned,
                    Excluded = prepared.Scanned - prepared.Messages.Count, Detail = prepared.Detail };
                await reminderRuns.SaveAsync(run);
                ran = true;
                SmsSendService sender = new(apiSettingsProvider, apiSettingsHttpClient, smsLogStore) { Clock = AutomaticClock };
                string serviceIssue = "";
                foreach (SmsOutgoing[] batch in prepared.Messages.Chunk(AutomaticBatchSize))
                {
                    if (token.IsCancellationRequested || connectedDatabase != database || apiTestInProgress || !AutomaticSmsPlanner.InWindow(plan, AutomaticClock())) break;
                    SmsSendPlan sendPlan = await sender.PlanAsync(batch, token);
                    SmsSendSummary summary = await sender.SendAsync(sendPlan.ToSend,
                        sendPlan.Duplicates.Select(message => sender.NotSent(message, GetText("SmsDuplicateSkipped"))).ToArray(), null, token,
                        () => !IsDisposed && !apiTestInProgress && connectedDatabase == database && AutomaticSmsPlanner.InWindow(plan, AutomaticClock()),
                        () => GetText(apiTestInProgress ? "AutomaticPausedForTest" : "ReminderOutsideWindow"),ValidateOutgoingFinanceAsync);
                    run = run with { Sent = run.Sent + summary.ConfirmedSent,Pending=run.Pending+summary.DeliveryPending, Failed = run.Failed + summary.Failed,
                        Unknown = run.Unknown + summary.Unknown, NotSent = run.NotSent + summary.NotSent,
                        AttemptsTracked=true,AttemptIds=[..run.AttemptIds,..summary.Entries.Select(e=>e.Id)] };
                    serviceIssue = AutomaticServiceIssue(summary, serviceIssue);
                    await reminderRuns.SaveAsync(run);
                    if (summary.LogFailed) throw new IOException(GetText("SmsLogWriteFailed"));
                    if(paymentFeature is not null&&!token.IsCancellationRequested&&connectedDatabase==database)
                        await RunPaymentFeatureQueueAsync(database,paymentFeature,token);
                }
                int remaining = Math.Max(0, run.Eligible - run.Sent - run.Failed - run.Unknown - run.NotSent-run.Pending);
                run = run with { Finished = AutomaticClock(),
                    Status = GetText(remaining > 0 || token.IsCancellationRequested ? "ReminderRunStopped" : "ReminderRunFinished"),
                    Detail = IntegrationText.Format("ReminderRunSummary", run.Sent, run.Failed, run.Unknown, run.NotSent, remaining) + $" · Teslimat bekleyen: {run.Pending:n0}"+" · " + prepared.Detail + serviceIssue };
                await reminderRuns.SaveAsync(run);
                SetReminderStatus($"{plan.Name} · {run.Finished:dd.MM.yyyy HH:mm:ss} · {window} · {run.Detail}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException
                or CryptographicException or ArgumentException or InvalidOperationException or SqlException or OperationCanceledException)
            {
                string error = exception is ArgumentException?exception.Message:exception is SqlException sql?$"Veri okunamadı (SQL {sql.Number}). Otomatik aktarım ve veritabanı bağlantısı kontrol edilecek.":GetText(exception is OperationCanceledException ? "ReminderRunStopped" : "ReminderRunError");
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
