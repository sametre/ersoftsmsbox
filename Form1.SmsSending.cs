using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly SmsLogStore smsLogStore;
    private readonly SmsSendService smsSendService;
    private CancellationTokenSource? smsSendOperation;
    private SmsProviderDraft? smsProviderSettings;
    private bool smsProviderLoadFailed;
    private bool smsSending;

    /// <summary>
    /// Completes when the latest SMS batch finishes; used by UI tests.
    /// </summary>
    internal Task SmsSendCompletion { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Replaces the send confirmation dialog in tests. Returning false cancels the send.
    /// </summary>
    internal Func<string, bool>? ConfirmSmsOverride { get; set; }

    private bool ConfirmSms(string text, string caption)
        => ConfirmSmsOverride?.Invoke(text) ?? XtraMessageBox.Show(this, text, caption, MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    /// <summary>
    /// Confirms, sends and logs one batch. Every outcome is written to the SMS log that feeds the delivery report.
    /// </summary>
    private async Task<SmsSendSummary?> RunSmsSendAsync(IReadOnlyList<SmsOutgoing> outgoing, IReadOnlyList<SmsLogEntry> excluded,
        string caption, Action<string> report, bool requireConfirmation = true, CancellationToken cancellationToken = default,bool stopOnFirstServiceFailure=false)
    {
        if (smsSending || IsDisposed || updateRestartPending)
        {
            report(GetText("SmsSendBusy"));
            return null;
        }
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // Progress callbacks are posted to the UI thread and may run after the batch ends; ignore those late ones.
        bool finished = false;
        SmsSendCompletion = completion.Task;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        smsSendOperation = cancellation;
        smsSending = true;
        UpdateSmsSendControls();
        try
        {
            SmsProviderDraft settings = await apiSettingsProvider.LoadAsync(cancellation.Token);
            smsProviderSettings = settings;
            UpdateSmsProviderStatus();
            if (!settings.IsActive)
            {
                report(GetText("SmsProviderInactive"));
                return null;
            }
            SmsSendPlan plan = await smsSendService.PlanAsync(outgoing, cancellation.Token);
            if (plan.ToSend.Count == 0)
            {
                report(plan.Duplicates.Count > 0
                    ? IntegrationText.Format("SmsAllDuplicates", plan.Duplicates.Count) : GetText("SmsSendNothing"));
                return null;
            }
            if (requireConfirmation && !ConfirmSms(BuildSendConfirmation(plan, excluded.Count, settings), caption))
            {
                report(GetText("SmsSendDeclined"));
                return null;
            }
            List<SmsLogEntry> notSent = [.. excluded,
                .. plan.Duplicates.Select(duplicate => smsSendService.NotSent(duplicate, GetText("SmsDuplicateSkipped")))];
            report(IntegrationText.Format("SmsSendProgress", 0, plan.ToSend.Count, 0, 0, 0));
            Progress<SmsSendProgress> progress = new(step =>
            {
                if (!finished && !IsDisposed)
                    report(IntegrationText.Format("SmsSendProgress", step.Done, step.Total, step.Sent, step.Failed, step.Unknown));
            });
            int serviceFailed=0;
            IProgress<SmsSendProgress> observed=new SendProgressObserver(progress,step=>
            {if(step.Failed>0||step.Unknown>0)Interlocked.Exchange(ref serviceFailed,1);});
            List<SmsLogEntry> sentEntries = [];
            bool anyLogFailed = false;
            int processed = 0;
            foreach (SmsOutgoing[] chunk in plan.ToSend.Chunk(SmsSendService.MaxBatchSize))
            {
                if (cancellation.IsCancellationRequested)
                {
                    SmsLogEntry[] remaining = plan.ToSend.Skip(processed)
                        .Select(message => smsSendService.NotSent(message, GetText("SmsStoppedBeforeSend")) with { Retryable = true }).ToArray();
                    try { await smsLogStore.AppendAsync(remaining, CancellationToken.None); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException) { anyLogFailed = true; }
                    sentEntries.AddRange(remaining);
                    break;
                }
                int doneBefore = processed;
                int sentBefore = sentEntries.Count(entry => entry.Status == SmsLogStatus.Sent);
                int failedBefore = sentEntries.Count(entry => entry.Status == SmsLogStatus.Failed);
                int unknownBefore = sentEntries.Count(entry => entry.Status == SmsLogStatus.Unknown);
                IProgress<SmsSendProgress> aggregate = new SendProgressAdapter(step => observed.Report(new(
                    doneBefore + step.Done, plan.ToSend.Count, sentBefore + step.Sent, failedBefore + step.Failed, unknownBefore + step.Unknown)));
                SmsSendSummary partial = await smsSendService.SendAsync(chunk, processed == 0 ? notSent : [], aggregate, cancellation.Token,
                    maySend:()=>!stopOnFirstServiceFailure||Volatile.Read(ref serviceFailed)==0,
                    guardReason:()=>"İlk servis hatasından sonra kalan şablon testleri durduruldu.",
                    validateBeforeSend: plan.ToSend.Any(message => message.PaymentEventId.Length > 0 || message.OverdueAmount is not null
                        || message.CategoryKey=="Campaign"
                        || MessageCategory.All.Any(category=>category.Key==message.CategoryKey && category.Kind==MessageCategoryKind.DueRange)) ? ValidateOutgoingFinanceAsync : null);
                sentEntries.AddRange(partial.Entries);
                anyLogFailed |= partial.LogFailed;
                processed += chunk.Length;
            }
            SmsSendSummary summary = new(sentEntries, anyLogFailed);
            finished = true;
            deliveryLoaded = false;
            InvalidateDashboard();
            if (!IsDisposed)
            {
                string done = IntegrationText.Format("SmsSendDone", summary.Sent, summary.Failed, summary.Unknown, summary.NotSent);
                if (summary.LogFailed) done += Environment.NewLine + GetText("SmsLogWriteFailed");
                report(done);
                statusText.Caption = done;
            }
            return summary;
        }
        catch (OperationCanceledException) { report(GetText("IntegrationCancelled")); }
        catch (CryptographicException) { report(GetText("IntegrationDecryptError")); }
        catch (UnauthorizedAccessException) { report(GetText("IntegrationStorageError")); }
        catch (IOException) { report(GetText("IntegrationStorageError")); }
        catch (JsonException) { report(GetText("IntegrationStorageInvalid")); }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            deliveryLoaded=false;
            InvalidateDashboard();
            report("Ödeme/taksit bilgisi doğrulanamadığı için gönderim durdu. Veritabanını ve Teslimat Raporları'nı kontrol edin.");
        }
        catch (ArgumentException exception) { report(exception.Message); }
        catch (InvalidOperationException exception) { report(exception.Message); }
        finally
        {
            if (smsSendOperation == cancellation) smsSendOperation = null;
            finished = true;
            smsSending = false;
            if (!IsDisposed) UpdateSmsSendControls();
            completion.TrySetResult();
        }

        return null;
    }

    private sealed class SendProgressObserver(IProgress<SmsSendProgress> target,Action<SmsSendProgress> observer):IProgress<SmsSendProgress>
    {
        public void Report(SmsSendProgress value){observer(value);target.Report(value);}
    }

    private sealed class SendProgressAdapter(Action<SmsSendProgress> report) : IProgress<SmsSendProgress>
    {
        public void Report(SmsSendProgress value) => report(value);
    }

    private string BuildSendConfirmation(SmsSendPlan plan, int excluded, SmsProviderDraft settings)
    {
        int parts = plan.ToSend.Sum(message => message.Text.Length <= 160 ? 1 : (message.Text.Length + 152) / 153);
        StringBuilder text = new();
        text.AppendLine(IntegrationText.Format("SmsConfirmCount", plan.ToSend.Count, parts,
            apiSettingsProvider.Name, apiSettingsProvider.EndpointHost));
        if (excluded > 0) text.AppendLine(IntegrationText.Format("SmsConfirmExcluded", excluded));
        if (plan.Duplicates.Count > 0) text.AppendLine(IntegrationText.Format("SmsConfirmDuplicates", plan.Duplicates.Count));
        SmsOutgoing first = plan.ToSend[0];
        string preview = first.Text.Length > 200 ? first.Text[..200] + "…" : first.Text;
        text.AppendLine();
        text.AppendLine(IntegrationText.Format("SmsConfirmFirst", DeliveryReportRow.FormatPhone(first.Phone), preview));
        text.AppendLine();
        text.Append(GetText("SmsConfirmQuestion"));

        return text.ToString();
    }

    private SmsLogEntry SkippedEntry(SmsSkippedRecipient skipped, string template)
        => smsSendService.NotSent(new SmsOutgoing(skipped.Recipient.CustomerCode, skipped.Recipient.FullName,
                skipped.Recipient.OfficeCode, skipped.Recipient.OfficeDescription, skipped.Phone, template),
            GetText(skipped.Reason == SmsSkipReason.InvalidPhone ? "SmsSkippedInvalidPhone" : "SmsSkippedSharedPhone"));

    private SmsOutgoing ToOutgoing(SmsDraft draft)
        => new(draft.CustomerCode, draft.Recipient?.FullName ?? "", draft.Recipient?.OfficeCode ?? "",
            draft.Recipient?.OfficeDescription ?? "", draft.Phone, draft.Text,
            BalanceAtSend: draft.Recipient?.BalanceVerified==true ? draft.Recipient.Debt : null, PaymentDateAtSend: draft.Recipient?.LastPaymentDate,
            OverdueAmount:draft.Recipient?.UseOverdueAmount==true ? draft.Recipient.OverdueAmount : null,OverdueCurrency:draft.Recipient?.OverdueCurrency ?? "",
            PaymentSourceDatabase:draft.Recipient?.UseOverdueAmount==true ? screenSettings?.NebimDatabase ?? "" : "");

    private async Task SendComposerAsync(SmsComposer composer)
    {
        if (smsSending || IsDisposed) return;
        SmsDraftBatch batch;
        try
        {
            batch = SmsDraftService.Prepare(GetComposerRecipients(composer), composer.Message.Text);
        }
        catch (ArgumentException exception)
        {
            tabStatus[composer.Key].Text = exception.Message;
            return;
        }
        ShowComposerPreview(composer, batch);
        if (batch.Messages.Count == 0)
        {
            tabStatus[composer.Key].Text = GetText("SmsSendNothing");
            return;
        }
        List<SmsLogEntry> excluded = batch.Skipped.Select(skipped => SkippedEntry(skipped, composer.Message.Text)).ToList();
        SmsSendSummary? summary = await RunSmsSendAsync(batch.Messages.Select(draft => ToOutgoing(draft) with {
            CategoryKey = IsCampaignComposer(composer) ? "Campaign" : (composer.Category.SelectedItem as MessageCategory)?.Key ?? "" }).ToList(), excluded,
            GetText(composer.Key), text => tabStatus[composer.Key].Text = text);
        if (summary is not null && !IsDisposed)
        {
            composer.Preview.Text = string.Join(Environment.NewLine, summary.Entries.Select(entry =>
                $"{entry.StatusText} · {DeliveryReportRow.FormatPhone(entry.Phone)} · {entry.FullName} · {entry.Detail}"));
            tabStatus[composer.Key].Text += Environment.NewLine + GetText("SmsSeeDeliveryReport");
        }
    }

    private void UpdateSmsSendControls()
    {
        foreach (SmsComposer composer in new[] { singleSms, bulkSms })
        {
            UpdateComposerControls(composer);
        }
        deliveryList.Enabled = !deliveryBusy;
        deliveryExport.Enabled = !deliveryBusy && (deliveryRows.Count > 0 || deliveryRunsView.DataRowCount > 0);
        deliveryRetry.Enabled = deliveryTabs.SelectedTabPageIndex==0 && !deliveryBusy && !smsSending && deliveryRows.Any(row => row.CanRetry);
        deliveryMarkSent.Enabled = deliveryTabs.SelectedTabPageIndex==0 && !deliveryBusy && !smsSending && deliveryRows.Any(row => row.Status is SmsLogStatus.Unknown or SmsLogStatus.Failed);
        deliveryStop.Enabled = smsSending;
        apiTestSend.Enabled = !apiTestInProgress;
        // Made with the report screen; this also runs before it exists.
        if (deliveryPager is not null) deliveryPager.Busy = deliveryBusy;
        if (deliveryRunsPager is not null) deliveryRunsPager.Busy = deliveryBusy;
    }

    /// <summary>
    /// Loads the saved SMS provider state for the status line shown in the SMS screens.
    /// </summary>
    private async Task RefreshSmsProviderStatusAsync()
    {
        try
        {
            smsProviderSettings = await apiSettingsProvider.LoadAsync();
            smsProviderLoadFailed = false;
        }
        catch (CryptographicException) { smsProviderSettings = null; smsProviderLoadFailed = true; }
        catch (IOException) { smsProviderSettings = null; smsProviderLoadFailed = true; }
        catch (UnauthorizedAccessException) { smsProviderSettings = null; smsProviderLoadFailed = true; }
        catch (JsonException) { smsProviderSettings = null; smsProviderLoadFailed = true; }
        if (!IsDisposed) UpdateSmsProviderStatus();
    }

    private void UpdateSmsProviderStatus()
    {
        string provider = smsProviderSettings is null ? GetText(smsProviderLoadFailed ? "SmsServiceUnreadable" : "SmsServiceLoading")
            : smsProviderSettings.IsActive
                ? IntegrationText.Format("SmsServiceActive", apiSettingsProvider.Name, apiSettingsProvider.EndpointHost)
                : IntegrationText.Format("SmsServiceInactive", apiSettingsProvider.Name);
        string data = connectedDatabase is null ? GetText("SmsDataDisconnected")
            : IntegrationText.Format("SmsDataConnected", connectedDatabase.Server, connectedDatabase.Database,
                officeSummaries.Count.ToString("n0", CultureInfo.CurrentCulture));
        foreach (SmsComposer composer in new[] { singleSms, bulkSms })
        {
            composer.ServiceStatus.Text = provider + Environment.NewLine + data;
        }
    }
}
