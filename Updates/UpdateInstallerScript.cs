namespace ERSoftSMSBox.Updates;

internal static class UpdateInstallerScript
{
    internal static string Create(string zipPath,string installDir,string exePath,string extractDir,int pid,
        string version,string hash,bool background,string cooldown,bool restart=true,bool showErrors=true,string readyFile="",string abortFile="")
    {
        static string Q(string value)=>value.Replace("'","''");
        return $$"""
            Add-Type -AssemblyName System.Windows.Forms
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $ErrorActionPreference='Stop'
            $install=[IO.Path]::GetFullPath('{{Q(installDir)}}').TrimEnd('\')
            $stage=[IO.Path]::GetFullPath('{{Q(extractDir)}}')
            $tempRoot=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
            $zip='{{Q(zipPath)}}'
            $exe='{{Q(exePath)}}'
            $backup=Join-Path $install ('.ersoft-backup-'+[guid]::NewGuid().ToString('N'))
            $files=@('ERSoftSMSBox.exe','ERSoftSMSBox.dll','ERSoftSMSBox.runtimeconfig.json','ERSoftSMSBox.deps.json')
            $backupReady=$false
            $installed=$false
            $rollbackOk=$true
            $aborted=$false
            try {
                if (-not $stage.StartsWith($tempRoot,[StringComparison]::OrdinalIgnoreCase) -or
                    -not [IO.Path]::GetFileName($stage).StartsWith('ERSoftExtract_',[StringComparison]::Ordinal)) { throw 'Gecersiz gecici guncelleme dizini.' }
                if ([IO.Path]::GetFullPath([IO.Path]::GetDirectoryName($exe)).TrimEnd('\') -ne $install -or
                    [IO.Path]::GetFileName($exe) -ne 'ERSoftSMSBox.exe') { throw 'Gecersiz kurulum hedefi.' }
                if ('{{Q(hash)}}' -and (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne '{{Q(hash)}}') { throw 'Paket ozeti degismis.' }
                $archive=[IO.Compression.ZipFile]::OpenRead($zip)
                try {
                    if ($archive.Entries.Count -ne 4) { throw 'Paket dosya listesi gecersiz.' }
                    $null=New-Item -ItemType Directory -Path $stage
                    foreach ($name in $files) {
                        $entry=$archive.GetEntry($name)
                        if (-not $entry -or $entry.FullName -cne $name -or $entry.Length -le 0 -or $entry.Length -gt 67108864) { throw "Paket eksik: $name" }
                        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $stage $name))
                    }
                } finally { $archive.Dispose() }
                if ('{{Q(version)}}') {
                    $target=[version]'{{Q(version)}}'
                    foreach ($name in @('ERSoftSMSBox.exe','ERSoftSMSBox.dll')) {
                        $actual=[version][Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $stage $name)).FileVersion
                        if ($actual.Major -ne $target.Major -or $actual.Minor -ne $target.Minor -or $actual.Build -ne $target.Build -or
                            [Math]::Max(0,$actual.Revision) -ne [Math]::Max(0,$target.Revision)) { throw 'Paket surumu eslesmiyor.' }
                    }
                }
                $proc=Get-Process -Id {{pid}} -ErrorAction SilentlyContinue
                if ('{{Q(abortFile)}}' -and (Test-Path -LiteralPath '{{Q(abortFile)}}')) { $aborted=$true;throw 'Guncelleme ertelendi.' }
                if ('{{Q(readyFile)}}') { [IO.File]::WriteAllText('{{Q(readyFile)}}','ready') }
                $waitTimer=[Diagnostics.Stopwatch]::StartNew()
                if ($proc) {
                    try {
                        while (-not $proc.WaitForExit(100)) {
                            if ('{{Q(abortFile)}}' -and (Test-Path -LiteralPath '{{Q(abortFile)}}')) { $aborted=$true;throw 'Guncelleme ertelendi.' }
                            if ($waitTimer.Elapsed.TotalSeconds -gt 90) { throw 'Uygulamanin kapanmasi zaman asimina ugradi.' }
                        }
                    } finally { $proc.Dispose() }
                }
                Start-Sleep -Milliseconds 500
                $null=New-Item -ItemType Directory -Path $backup
                foreach ($name in $files) { Copy-Item -LiteralPath (Join-Path $install $name) -Destination (Join-Path $backup $name) -ErrorAction Stop }
                $backupReady=$true
                foreach ($name in $files) { Copy-Item -LiteralPath (Join-Path $stage $name) -Destination (Join-Path $install $name) -Force -ErrorAction Stop }
                $installed=$true
                if ({{(restart ? "$true" : "$false")}}) {
                    $restarted=Start-Process -FilePath $exe -ArgumentList '{{(background ? "--updated --background" : "--updated")}}' -PassThru
                    if (-not $restarted) { throw 'Yeni surum baslatilamadi.' }
                    try { if ($restarted.WaitForExit(2500) -and $restarted.ExitCode -ne 0) { throw 'Yeni surum acilirken hata olustu.' } }
                    finally { $restarted.Dispose() }
                }
            } catch {
                $installed=$false
                $failure=$_.Exception.Message
                if ($backupReady) {
                    foreach ($name in $files) {
                        try {
                            $saved=Join-Path $backup $name
                            $current=Join-Path $install $name
                            if ((Test-Path -LiteralPath $current) -and (Get-FileHash -LiteralPath $current -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $saved -Algorithm SHA256).Hash) { continue }
                            Copy-Item -LiteralPath $saved -Destination $current -Force -ErrorAction Stop
                        }
                        catch { $rollbackOk=$false }
                    }
                }
                $text="Guncelleme uygulanamadi: $failure`n"
                if ($rollbackOk) { $text+='Onceki surum korunarak yeniden aciliyor.' }
                else { $text+="Yedek dosyalar bu klasorde korundu: $backup" }
                if (-not $aborted) { {{(showErrors ? "[void][Windows.Forms.MessageBox]::Show($text,'ERSoftSMSBox Guncelleme',[Windows.Forms.MessageBoxButtons]::OK,[Windows.Forms.MessageBoxIcon]::Error)" : "Write-Output $text")}} }
            } finally {
                if ($stage.StartsWith($tempRoot,[StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($stage).StartsWith('ERSoftExtract_',[StringComparison]::Ordinal)) {
                    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
                }
                $backupFull=[IO.Path]::GetFullPath($backup)
                if (($installed -or $rollbackOk) -and $backupFull.StartsWith($install+'\',[StringComparison]::OrdinalIgnoreCase) -and
                    [IO.Path]::GetFileName($backupFull).StartsWith('.ersoft-backup-',[StringComparison]::Ordinal)) {
                    Remove-Item -LiteralPath $backupFull -Recurse -Force -ErrorAction SilentlyContinue
                }
                if ($installed -and [IO.Path]::GetFullPath($zip).StartsWith($tempRoot,[StringComparison]::OrdinalIgnoreCase)) {
                    Remove-Item -LiteralPath $zip -Force -ErrorAction SilentlyContinue
                }
            }
            if (($installed -or $rollbackOk) -and '{{Q(cooldown)}}') { Remove-Item -LiteralPath '{{Q(cooldown)}}' -Force -ErrorAction SilentlyContinue }
            $originalStillRunning=Get-Process -Id {{pid}} -ErrorAction SilentlyContinue
            if ({{(restart ? "$true" : "$false")}} -and -not $installed -and $rollbackOk -and -not $originalStillRunning -and (Test-Path -LiteralPath $exe)) {
                if ('{{Q(cooldown)}}') { Remove-Item -LiteralPath '{{Q(cooldown)}}' -Force -ErrorAction SilentlyContinue }
                Start-Process -FilePath $exe -ArgumentList '{{(background ? "--updated --background" : "--updated")}}'
            }
            if (-not $installed) { exit 1 }
            """;
    }
}
