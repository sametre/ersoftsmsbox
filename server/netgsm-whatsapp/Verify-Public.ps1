param(
    [Parameter(Mandatory=$true)][string]$IdentityFile,
    [string]$SshTarget = 'ubuntu@51.21.196.155'
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$sshOptions=@('-o','BatchMode=yes','-o','StrictHostKeyChecking=yes','-o','IdentitiesOnly=yes','-i',$IdentityFile)
$environmentLine=& ssh @sshOptions $SshTarget 'sudo cat /etc/ersoft-whatsapp.env'
if($LASTEXITCODE -ne 0){throw 'Webhook credential could not be loaded'}
$webhookToken=($environmentLine -split '=',2)[1].Trim()
if($webhookToken -notmatch '^[a-f0-9]{64}$'){throw 'Unexpected webhook credential format'}
$webhookUrl='https://temasre.shop/webhooks/netgsm/whatsapp/'+$webhookToken
$testId='ersoft-webhook-deploy-test-'+[guid]::NewGuid().ToString('N')
$httpClient=[Net.Http.HttpClient]::new()
$httpClient.Timeout=[TimeSpan]::FromSeconds(15)
function Send-TestNotification($payload,[string]$target=$webhookUrl,[switch]$Raw){
    $json=if($Raw){$payload}else{$payload|ConvertTo-Json -Depth 10 -Compress}
    $content=[Net.Http.StringContent]::new($json,[Text.Encoding]::UTF8,'application/json')
    try{
        $response=$httpClient.PostAsync($target,$content).GetAwaiter().GetResult()
        try{
            if($response.Headers.Contains('cf-mitigated')){throw 'Cloudflare challenged the webhook request'}
            $body=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()|ConvertFrom-Json
            return [pscustomobject]@{Status=[int]$response.StatusCode;Body=$body}
        }finally{$response.Dispose()}
    }finally{$content.Dispose()}
}
try{
    $incoming=@{id=$testId;from_user_id='TR.WEBHOOK_DEPLOY_TEST';type='text';timestamp='1797062486';text=@{body='Synthetic webhook connectivity test'}}
    $first=Send-TestNotification $incoming
    if($first.Status -ne 200 -or $first.Body.duplicate){throw 'Incoming callback was not saved'}
    $duplicate=Send-TestNotification $incoming
    if($duplicate.Status -ne 200 -or !$duplicate.Body.duplicate){throw 'Duplicate callback was not acknowledged'}
    if((Send-TestNotification @{id=$testId;to='TR.WEBHOOK_DEPLOY_TEST';type='template'}).Status -ne 200){throw 'Outgoing callback failed'}
    foreach($status in @('sent','delivered','read','failed')){
        if((Send-TestNotification @{id=$testId;status=$status;timestamp='1797062487'}).Status -ne 200){throw 'Status callback failed'}
    }
    if((Send-TestNotification $incoming -target ($webhookUrl+'invalid')).Status -ne 404){throw 'Invalid credential was accepted'}
    if((Send-TestNotification '{' -Raw).Status -ne 400){throw 'Invalid JSON was accepted'}
    & ssh @sshOptions $SshTarget 'sudo systemctl restart ersoft-whatsapp-webhook.service'
    if($LASTEXITCODE -ne 0){throw 'Service could not be restarted'}
    & ssh @sshOptions $SshTarget ('sudo python3 /tmp/ersoft-whatsapp-webhook/verify.py --check-id '+$testId)
    if($LASTEXITCODE -ne 0){throw 'Persisted callbacks could not be verified'}
    [pscustomobject]@{PublicHttps='Passed';Callbacks='incoming,outgoing,sent,delivered,read,failed';Duplicates='Saved once';InvalidToken=404;InvalidJson=400;DurableAfterRestart=$true;SyntheticEventsRemoved=$true}|ConvertTo-Json
}finally{$httpClient.Dispose()}
