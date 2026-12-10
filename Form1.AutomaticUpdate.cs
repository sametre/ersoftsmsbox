using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ERSoftSMSBox.Updates;

namespace ERSoftSMSBox;

public partial class Form1
{
    private System.Windows.Forms.Timer? automaticUpdateTimer;
    private UpdateNotificationForm? updateNotification;
    private readonly CancellationTokenSource updateLifetime = new();
    private DateTime nextUpdateCheck;
    private DateTime? updateReadyAt;
    private string? downloadedUpdate;
    private string updatePackageHash = "";
    private bool updateRestartPending;
    private bool updateHandoffStarted;
    private bool templateChangesPending;
    private bool databaseChangesPending;
    internal Func<DateTime> UpdateClock { get; set; } = () => DateTime.UtcNow;
    internal Func<CancellationToken,Task<VersionInfo?>>? UpdateCheckOverride { get; set; }
    internal Func<string,VersionInfo,IProgress<int>,CancellationToken,Task<string>>? UpdateDownloadOverride { get; set; }
    internal Func<string,VersionInfo,string,Task>? UpdateApplyOverride { get; set; }
    internal bool UpdateRestartPending => updateRestartPending;

    private void StartAutomaticUpdates()
    {
        if (automaticUpdateTimer is not null || IsDisposed) return;
        automaticUpdateTimer = new System.Windows.Forms.Timer(components!) { Interval=1000 };
        automaticUpdateTimer.Tick += async (_,_) => await AutomaticUpdateTickAsync();
        nextUpdateCheck = UpdateClock().AddSeconds(3);
        automaticUpdateTimer.Start();
        _ = RestoreUpdateDraftsAsync();
    }

    internal async Task AutomaticUpdateTickAsync()
    {
        if (IsDisposed || Disposing || updateBusy || updateHandoffStarted) return;
        if (!updateRestartPending)
        {
            if (UpdateClock() >= nextUpdateCheck) await CheckAndDownloadUpdateAsync();
            return;
        }
        string? wait = UpdateWaitReason();
        if (wait is not null) { updateReadyAt=null; ReportAutomaticUpdate(wait,100); return; }
        updateReadyAt ??= UpdateClock().AddSeconds(15);
        int seconds = (int)Math.Ceiling((updateReadyAt.Value-UpdateClock()).TotalSeconds);
        if (seconds>0) { ReportAutomaticUpdate($"Yeni sürüm hazır. Program {seconds} saniye sonra otomatik güncellenip yeniden açılacak.",100); return; }
        if (availableUpdate is not { } info || downloadedUpdate is null) return;
        updateHandoffStarted=true;
        Enabled=false;
        ReportAutomaticUpdate("Güncelleme kuruluyor; program otomatik olarak yeniden açılacak.",100);
        try
        {
            await SaveUpdateDraftsAsync(info.Version);
            updateLifetime.Token.ThrowIfCancellationRequested();
            if (UpdateApplyOverride is { } apply) await apply(downloadedUpdate,info,updatePackageHash);
            else await ApplyUpdateAsync(downloadedUpdate,info.Version,updatePackageHash);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException
            or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            updateHandoffStarted=false;
            ContinuousRunSupport.ResumeAfterUpdate();
            nextUpdateCheck=UpdateClock().AddMinutes(15);
            if(!IsDisposed && !Disposing) FailAutomaticUpdate("Kurulum başlatılamadı. Program çalışmaya devam ediyor; güncelleme yeniden denenecek.");
        }
    }

    internal async Task CheckAndDownloadUpdateAsync()
    {
        if (updateBusy || updateRestartPending || updateHandoffStarted || IsDisposed) return;
        using CancellationTokenSource session = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
        session.CancelAfter(TimeSpan.FromMinutes(5));
        updateOperation=session;
        updateBusy=true;
        nextUpdateCheck=UpdateClock().AddMinutes(5);
        UpdateUpdateControls();
        SetUpdateMessage(GetText("UpdateChecking"));
        try
        {
            VersionInfo? info = UpdateCheckOverride is { } check ? await check(session.Token) : await updateService.CheckForUpdateAsync(session.Token);
            if (IsDisposed || session.IsCancellationRequested) return;
            if (info is null || !IsNewerVersion(info.Version))
            {
                availableUpdate=null;
                updateNotification?.Hide();
                if(updateBadge is not null) updateBadge.Visibility=DevExpress.XtraBars.BarItemVisibility.Never;
                updateProgress.Visible=false;
                updateReleaseNotes.Text=GetText("UpdateNoNotes");
                SetUpdateMessage(info is null ? GetText("UpdateNoRelease") : string.Format(GetText("UpdateUpToDate"),info.Version));
                return;
            }
            UpdatePackage.ParseVersion(info.Version);
            availableUpdate=info;
            updateReleaseNotes.Text=string.IsNullOrWhiteSpace(info.ReleaseNotes) ? GetText("UpdateNoNotes") : info.ReleaseNotes;
            ShowUpdateBadge(info.Version);
            ReportAutomaticUpdate("Güncelleme bulundu. Yeni sürüm otomatik indiriliyor…",0);
            trayIcon?.ShowBalloonTip(5000,"ERSoftSMSBox — Güncelleme var",$"{info.Version} sürümü otomatik indiriliyor.",ToolTipIcon.Info);
            downloadedUpdate=Path.Combine(Path.GetTempPath(),"ERSoftUpdate_"+Guid.NewGuid().ToString("N")+".zip");
            Progress<int> progress=new(percent=> { if (!IsDisposed && updateOperation==session && updateBusy && !updateRestartPending && !session.IsCancellationRequested) ReportAutomaticUpdate($"Güncelleme indiriliyor: %{percent}",percent); });
            updatePackageHash=UpdateDownloadOverride is { } download
                ? await download(downloadedUpdate,info,progress,session.Token)
                : await updateService.DownloadVerifiedAsync(downloadedUpdate,info,progress,session.Token);
            session.Token.ThrowIfCancellationRequested();
            if (IsDisposed) return;
            updateRestartPending=true;
            updateReadyAt=UpdateClock().AddSeconds(15);
            ReportAutomaticUpdate(UpdateWaitReason() ?? "Yeni sürüm hazır. Program 15 saniye sonra otomatik güncellenip yeniden açılacak.",100);
        }
        catch (OperationCanceledException) { if (!IsDisposed) FailAutomaticUpdate("Güncelleme ertelendi. Program çalışmaya devam ediyor."); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or HttpRequestException or UnauthorizedAccessException
            or JsonException or CryptographicException or InvalidOperationException or ArgumentException)
        { if (!IsDisposed) FailAutomaticUpdate("Güncelleme indirilemedi veya doğrulanamadı. Program çalışmaya devam ediyor; 5 dakika sonra yeniden denenecek."); }
        finally
        {
            if (updateOperation==session) updateOperation=null;
            updateBusy=false;
            if(!updateRestartPending && nextUpdateCheck<UpdateClock().AddMinutes(5)) nextUpdateCheck=UpdateClock().AddMinutes(5);
            if (!IsDisposed) { UpdateUpdateControls(); UpdateSmsSendControls(); UpdateApiSettingsControls(); }
        }
    }

    private string? UpdateWaitReason()
    {
        if (smsSending || apiTestInProgress || reminderBusy) return "Güncelleme hazır. Devam eden SMS gönderimi tamamlanınca otomatik kurulacak.";
        if (officeBusy || sentReportBusy || databaseBusy || databaseCacheBusy || financeCacheBusy || settingsSaving || templateTestsBusy || paymentTrackingBusy || apiSettingsBusy || integrationBusy || deliveryBusy || !templateSave.Enabled)
            return "Güncelleme hazır. Devam eden işlem veya kayıt işlemi bekleniyor.";
        if (Application.OpenForms.Cast<Form>().Any(form=>form!=this && form.Modal)) return "Güncelleme hazır. Açık düzenleme penceresi kapandığında otomatik kurulacak.";
        if (templateChangesPending || settingsChangesPending || apiSettingsDirty || integrationDirty || databaseChangesPending
            || automationWindow is { IsDisposed: false, HasUnsavedChanges: true })
            return "Güncelleme hazır. Kaydedilmemiş şablon veya ayarları kaydedin; ardından otomatik kurulacak.";
        return null;
    }

    private void ReportAutomaticUpdate(string text,int percent)
    {
        if (IsDisposed) return;
        SetUpdateMessage(text);
        updateProgress.Visible=true;
        updateProgress.EditValue=Math.Clamp(percent,0,100);
        if (availableUpdate is not { } info) return;
        if (updateNotification is null || updateNotification.IsDisposed)
            updateNotification=new UpdateNotificationForm(ShowUpdate,PostponeAutomaticUpdate);
        updateNotification.Report(info.Version,text,percent);
    }

    private void FailAutomaticUpdate(string text)
    {
        updateRestartPending=false;
        updateReadyAt=null;
        Enabled=true;
        if (downloadedUpdate is { } path)
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            downloadedUpdate=null;
        }
        SetUpdateMessage(text);
        if (availableUpdate is not null) ReportAutomaticUpdate(text,0);
        UpdateSmsSendControls();
        UpdateApiSettingsControls();
    }

    private void PostponeAutomaticUpdate()
    {
        if (updateHandoffStarted) return;
        updateOperation?.Cancel();
        nextUpdateCheck=UpdateClock().AddMinutes(15);
        FailAutomaticUpdate("Güncelleme 15 dakika ertelendi; otomatik olarak yeniden denetlenecek.");
        updateNotification?.Hide();
    }

    private void StopAutomaticUpdates()
    {
        automaticUpdateTimer?.Stop();
        updateLifetime.Cancel();
        updateOperation?.Cancel();
        updateNotification?.Dispose();
        updateService.Dispose();
    }

    private sealed record UpdateDraft(string TargetVersion,string SingleMessage,string BulkMessage,string ManualPhone,string ManualName,
        string CustomerMessage,string CustomerCategory);
    private string UpdateDraftPath => Path.Combine(Path.GetDirectoryName(templateStore.FilePath)!,"update-drafts.dat");
    private static readonly byte[] UpdateDraftEntropy=Encoding.UTF8.GetBytes("ERSoftSMSBox.UpdateDrafts.v1");

    internal async Task SaveUpdateDraftsAsync(string target)
    {
        UpdateDraft draft=new(target,singleSms.Message.Text,bulkSms.Message.Text,singleSms.ManualPhone.Text,singleSms.ManualName.Text,
            customerTemplate.Text,(customerCategory.SelectedItem as Messaging.MessageCategory)?.Key ?? "AllCustomers");
        byte[] plain=JsonSerializer.SerializeToUtf8Bytes(draft);
        string temporary=UpdateDraftPath+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            byte[] protectedData=ProtectedData.Protect(plain,UpdateDraftEntropy,DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(UpdateDraftPath)!);
            await File.WriteAllBytesAsync(temporary,protectedData);
            File.Move(temporary,UpdateDraftPath,true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal async Task RestoreUpdateDraftsAsync()
    {
        if (!File.Exists(UpdateDraftPath)) return;
        try
        {
            await EnsureTemplatesLoadedAsync();
            byte[] plain=ProtectedData.Unprotect(await File.ReadAllBytesAsync(UpdateDraftPath),UpdateDraftEntropy,DataProtectionScope.CurrentUser);
            UpdateDraft? draft;
            try { draft=JsonSerializer.Deserialize<UpdateDraft>(plain); } finally { CryptographicOperations.ZeroMemory(plain); }
            if (draft is null || UpdatePackage.ParseVersion(draft.TargetVersion)>UpdatePackage.ParseVersion(AppVersion.Current) || IsDisposed) return;
            singleSms.Message.Text=draft.SingleMessage;
            bulkSms.Message.Text=draft.BulkMessage;
            singleSms.ManualPhone.Text=draft.ManualPhone;
            singleSms.ManualName.Text=draft.ManualName;
            customerCategory.SelectedItem=Messaging.MessageCategory.Find(draft.CustomerCategory);
            customerTemplate.Text=draft.CustomerMessage;
            File.Delete(UpdateDraftPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException or JsonException or ArgumentException) { }
    }
}
