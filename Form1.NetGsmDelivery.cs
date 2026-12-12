using System.Security.Cryptography;
using System.Text.Json;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private System.Windows.Forms.Timer? netGsmDeliveryTimer;
    private readonly CancellationTokenSource netGsmDeliveryLifetime=new();
    private bool netGsmDeliveryBusy;
    private DateTime lastNetGsmDeliveryCheck=DateTime.MinValue;
    private string netGsmDeliveryError="";

    private void StartNetGsmDeliveryTracking()
    {
        if(!ConnectDatabaseOnStartup||apiSettingsProvider is not NetGsmProvider)return;
        netGsmDeliveryTimer=new(components!){Interval=60_000};
        netGsmDeliveryTimer.Tick+=async (_,_)=>await RefreshNetGsmDeliveryAsync();
        Disposed+=(_,_)=>netGsmDeliveryLifetime.Cancel();
        netGsmDeliveryTimer.Start();
        _=RefreshNetGsmDeliveryAsync();
    }

    private async Task RefreshNetGsmDeliveryAsync()
    {
        if(!ConnectDatabaseOnStartup||IsDisposed||smsSending||apiTestInProgress||updateRestartPending||netGsmDeliveryBusy
            ||apiSettingsProvider is not NetGsmProvider provider||DateTime.UtcNow-lastNetGsmDeliveryCheck<TimeSpan.FromSeconds(60))return;
        netGsmDeliveryBusy=true;
        lastNetGsmDeliveryCheck=DateTime.UtcNow;
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(netGsmDeliveryLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(50));
            int changed=await new NetGsmDeliverySync(provider,apiSettingsHttpClient,smsLogStore).RefreshAsync(ReminderPlanner.Now,timeout.Token);
            netGsmDeliveryError="";
            if(changed==0||IsDisposed)return;
            var history=(await smsLogStore.ReadAsync(null,null,timeout.Token)).Entries;
            var runs=await reminderRuns.ReadAsync(null,null,timeout.Token);
            var reconciled=AutomaticRunReport.Reconcile(runs,history);
            foreach(var run in reconciled)
            {
                var previous=runs.First(original=>original.Id==run.Id);
                if(run.Sent!=previous.Sent||run.Failed!=previous.Failed||run.Unknown!=previous.Unknown||run.Pending!=previous.Pending)
                    await reminderRuns.SaveAsync(run);
            }
            deliveryLoaded=false;sentReportRows=[];InvalidateDashboard();
            var netGsmIds=history.Where(entry=>entry.IsNetGsmSms).Select(entry=>entry.Id).ToHashSet();
            ReminderRun? latest=reconciled.FirstOrDefault(run=>(run.AttemptIds??[]).Any(netGsmIds.Contains));
            if(latest is not null)SetReminderStatus($"Netgsm teslimat sonucu · {latest.Sent:n0} gönderildi · {latest.Pending:n0} teslimat bekliyor · {latest.Failed:n0} başarısız · {latest.Unknown:n0} belirsiz.");
            if(deliveryPanel.Visible&&!deliveryBusy)DeliveryReportCompletion=LoadDeliveryReportAsync();
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or HttpRequestException or CryptographicException or JsonException or ArgumentException or InvalidOperationException or OperationCanceledException)
        {
            netGsmDeliveryError="Netgsm teslimat raporu alınamadı; mevcut sonuçlar korundu. "+(error is InvalidDataException?error.Message:"Bağlantı ve API yetkisini kontrol edin.");
            if(!IsDisposed)SetReminderStatus(netGsmDeliveryError);
        }
        finally{netGsmDeliveryBusy=false;}
    }
}
