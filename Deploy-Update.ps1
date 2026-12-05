#Requires -Version 5.1
<#
.SYNOPSIS
    ERSoftSMSBox güncelleme paketini GitHub Actions ile aynı şekilde hazırlayıp güncelleme sunucusuna yükler.
.DESCRIPTION
    Self-hosted runner çalışmadığında sürümü elle yayımlamak içindir. Adımlar:
      1. Sürüm etiketindeki (yoksa HEAD) kodu geçici bir klasöre çıkarır; çalışma klasörüne dokunmaz.
      2. AppKey'i yalnızca bu geçici kopyaya yazar (GitHub'daki APP_KEY secret'ı ile aynı olmalı).
      3. win-x64 self-contained derler, isteğe bağlı imzalar.
      4. Uygulamanın beklediği 4 dosyalık güncelleme ZIP'ini hazırlar.
      5. Sunucuya yükler ve /version ile yayımlandığını doğrular.
.PARAMETER Version
    Yayımlanacak sürüm (örn. 1.0.9). Verilmezse AppVersion.cs'ten okunur.
.PARAMETER Notes
    Sürüm notu. Verilmezse docs/release-notes/<sürüm>.txt kullanılır.
.PARAMETER ServerUrl
    Güncelleme sunucusu. temasre.shop, Cloudflare üzerinden Amazon EC2 sunucusuna yönlenir.
.PARAMETER UploadSecret
    GitHub'daki UPLOAD_SECRET ile aynı değer. Varsayılan: ERSOFT_UPLOAD_SECRET ortam değişkeni.
.PARAMETER AppKey
    GitHub'daki APP_KEY ile aynı değer. Varsayılan: ERSOFT_APP_KEY ortam değişkeni.
.PARAMETER SignPassword
    ersoft-codesign.pfx parolası. Verilirse EXE imzalanır. Varsayılan: ERSOFT_SIGN_PASS ortam değişkeni.
.PARAMETER SkipUpload
    Yalnızca paketi hazırlar (varsayılan: proje klasörüne ERSoftSMSBox.zip, ya da -OutputZip), sunucuya yüklemez.
.PARAMETER Force
    Sunucuda aynı sürüm zaten varsa bile yeniden yükler.
.EXAMPLE
    $env:ERSOFT_UPLOAD_SECRET = '...'
    $env:ERSOFT_APP_KEY = '...'
    .\Deploy-Update.ps1
#>
param(
    [string]$Version = "",
    [string]$Notes = "",
    [string]$ServerUrl = "https://temasre.shop",
    [string]$UploadSecret = $env:ERSOFT_UPLOAD_SECRET,
    [string]$AppKey = $env:ERSOFT_APP_KEY,
    [string]$SignPassword = $env:ERSOFT_SIGN_PASS,
    [string]$OutputZip = "",
    [string]$PublishOutput = "",
    [switch]$WorkingTree,
    [switch]$SkipUpload,
    [switch]$Force
)

$ErrorActionPreference = "Stop"
$ProjectDir = $PSScriptRoot
$ServerUrl = $ServerUrl.TrimEnd('/')
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$AppFiles = @('ERSoftSMSBox.exe', 'ERSoftSMSBox.dll', 'ERSoftSMSBox.runtimeconfig.json', 'ERSoftSMSBox.deps.json')

function Stop-Deploy([string]$Message) {
    Write-Host ""
    Write-Host "HATA: $Message" -ForegroundColor Red
    exit 1
}

function Get-ServerVersion {
    try {
        $response = Invoke-WebRequest -Uri "$ServerUrl/version" -Headers @{ 'X-App-Key' = $AppKey } -TimeoutSec 20 -UseBasicParsing
        # PowerShell 5.1 Content'i içerik türüne göre byte[] ya da yanlış kodlamalı metin döndürebilir; gövdeyi UTF-8 çöz.
        $info = [Text.Encoding]::UTF8.GetString($response.RawContentStream.ToArray()) | ConvertFrom-Json
        if ($info.version) { return $info }
    } catch { }
    return $null
}

# --- Ön kontroller ---------------------------------------------------------
if (-not $Version) {
    $match = Select-String -Path (Join-Path $ProjectDir "AppVersion.cs") -Pattern 'Current\s*=\s*"([^"]+)"'
    if ($match) { $Version = $match.Matches[0].Groups[1].Value }
    if (-not $Version) { Stop-Deploy "Sürüm bulunamadı. -Version parametresini verin." }
}
if (-not $SkipUpload) {
    if (-not $UploadSecret) { Stop-Deploy "Yükleme anahtarı yok. ERSOFT_UPLOAD_SECRET ortam değişkenine GitHub'daki UPLOAD_SECRET değerini yazın." }
    if (-not $AppKey) { Stop-Deploy "Uygulama anahtarı yok. ERSOFT_APP_KEY ortam değişkenine GitHub'daki APP_KEY değerini yazın. Anahtarsız paket bir daha güncelleme alamaz." }
}
if (-not $Notes) {
    $notesPath = Join-Path $ProjectDir "docs\release-notes\$Version.txt"
    $Notes = if (Test-Path $notesPath) { [IO.File]::ReadAllText($notesPath, $Utf8NoBom).Trim() } else { "ERSoftSMSBox $Version" }
}

$sourceRef = if ($WorkingTree) { "working-tree" } else { "v$Version" }
if (-not $WorkingTree) {
    & git -C $ProjectDir rev-parse -q --verify "refs/tags/$sourceRef" *> $null
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "v$Version etiketi yok; HEAD derlenecek. Son yerel değişiklikler için -WorkingTree kullanın."
        $sourceRef = "HEAD"
    }
}

$WorkDir = Join-Path $env:TEMP "ERSoftDeploy_$(Get-Date -Format 'yyyyMMddHHmmss')"
$SourceDir = Join-Path $WorkDir "src"
$PublishDir = Join-Path $WorkDir "publish"
$ZipPath = Join-Path $WorkDir "ERSoftSMSBox.zip"
$NotesFile = Join-Path $WorkDir "notes.txt"
$HeaderFile = Join-Path $WorkDir "upload-header.txt"

Write-Host "=== ERSoftSMSBox Dağıtım Aracı ===" -ForegroundColor Cyan
Write-Host "Sürüm   : $Version ($sourceRef)"
Write-Host "Sunucu  : $ServerUrl"
Write-Host ""

try {
    $null = New-Item -ItemType Directory -Force -Path $SourceDir, $PublishDir

    # 1) Kaynak: etiketlenmiş kod, CI'daki checkout ile aynı
    Write-Host "[1/5] Kaynak hazırlanıyor..." -ForegroundColor Yellow
    $sourceZip = Join-Path $WorkDir "source.zip"
    if ($WorkingTree) {
        $sourceFiles = & git -C $ProjectDir ls-files --cached --others --exclude-standard
        if ($LASTEXITCODE -ne 0) { Stop-Deploy "Kaynak dosya listesi alınamadı." }
        foreach ($relative in $sourceFiles) {
            $original = Join-Path $ProjectDir $relative
            if (-not (Test-Path -LiteralPath $original -PathType Leaf)) { continue }
            $target = Join-Path $SourceDir $relative
            $null = New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent)
            Copy-Item -LiteralPath $original -Destination $target
        }
    } else {
        & git -C $ProjectDir archive --format=zip -o $sourceZip $sourceRef
        if ($LASTEXITCODE -ne 0) { Stop-Deploy "git archive başarısız." }
        Expand-Archive -LiteralPath $sourceZip -DestinationPath $SourceDir -Force
    }

    $versionFile = Join-Path $SourceDir "AppVersion.cs"
    $content = [IO.File]::ReadAllText($versionFile)
    $content = [regex]::Replace($content, 'Current\s*=\s*"[^"]+"', "Current = `"$Version`"")
    if ($AppKey) {
        $content = $content.Replace('BUILD_TIME_APP_KEY', $AppKey.Replace('\', '\\').Replace('"', '\"'))
    } else {
        Write-Warning "AppKey verilmedi: bu paket yalnızca deneme içindir, sunucuya yüklenmemeli."
    }
    [IO.File]::WriteAllText($versionFile, $content, $Utf8NoBom)
    $projectFile = Join-Path $SourceDir "ERSoftSMSBox.csproj"
    $projectContent = [IO.File]::ReadAllText($projectFile)
    $projectContent = [regex]::Replace($projectContent, '<(AssemblyVersion|FileVersion)>[^<]+</\1>', {
        param($match)
        "<$($match.Groups[1].Value)>$Version.0</$($match.Groups[1].Value)>"
    })
    [IO.File]::WriteAllText($projectFile, $projectContent, $Utf8NoBom)
    Write-Host "      Tamam." -ForegroundColor Green

    # 2) Derleme (CI ile aynı: self-contained win-x64)
    Write-Host "[2/5] Derleniyor..." -ForegroundColor Yellow
    & dotnet publish (Join-Path $SourceDir "ERSoftSMSBox.csproj") -c Release -r win-x64 --self-contained true -o $PublishDir --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { Stop-Deploy "Derleme başarısız." }
    Write-Host "      Tamam." -ForegroundColor Green

    # 3) İmzalama (isteğe bağlı)
    Write-Host "[3/5] İmzalama..." -ForegroundColor Yellow
    $pfxPath = Join-Path $ProjectDir "ersoft-codesign.pfx"
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter "signtool.exe" -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
    if ($SignPassword -and (Test-Path $pfxPath) -and $signtool) {
        & $signtool sign /fd SHA256 /f $pfxPath /p $SignPassword /d "ERSoftSMSBox" /du "https://temasre.shop" /t "http://timestamp.digicert.com" (Join-Path $PublishDir "ERSoftSMSBox.exe")
        if ($LASTEXITCODE -ne 0) { Stop-Deploy "İmzalama başarısız." }
        Write-Host "      EXE imzalandı." -ForegroundColor Green
    } else {
        Write-Host "      Atlandı (ERSOFT_SIGN_PASS, ersoft-codesign.pfx veya signtool yok)." -ForegroundColor DarkYellow
    }

    # 4) Güncelleme ZIP'i: uygulamanın güncelleyicisinin beklediği 4 dosya
    Write-Host "[4/5] Paket oluşturuluyor..." -ForegroundColor Yellow
    $files = $AppFiles | ForEach-Object { Join-Path $PublishDir $_ }
    foreach ($file in $files) { if (-not (Test-Path $file)) { Stop-Deploy "Derleme çıktısında eksik dosya: $file" } }
    Compress-Archive -Path $files -DestinationPath $ZipPath -CompressionLevel Optimal
    $sizeMB = [math]::Round((Get-Item $ZipPath).Length / 1MB, 1)
    Write-Host "      Tamam. ($sizeMB MB)" -ForegroundColor Green

    if ($PublishOutput) {
        $null = New-Item -ItemType Directory -Force -Path $PublishOutput
        Copy-Item -Path (Join-Path $PublishDir '*') -Destination $PublishOutput -Recurse -Force
        Write-Host "      Uygulama dosyaları: $PublishOutput" -ForegroundColor Green
    }

    if ($SkipUpload) {
        $kept = if ($OutputZip) { $OutputZip } else { Join-Path $ProjectDir "ERSoftSMSBox.zip" }
        Copy-Item $ZipPath $kept -Force
        Write-Host ""
        Write-Host "Yükleme atlandı. Paket: $kept" -ForegroundColor Cyan
        exit 0
    }

    # 5) Sunucu kontrolü ve yükleme
    Write-Host "[5/5] Sunucuya yükleniyor..." -ForegroundColor Yellow
    $status = & curl.exe -s -o NUL -m 20 -w "%{http_code}" "$ServerUrl/"
    if ($status -eq "000") { Stop-Deploy "Sunucuya ulaşılamıyor: $ServerUrl" }

    $current = Get-ServerVersion
    if ($current -and $current.version -eq $Version -and -not $Force) {
        Write-Host "      Sunucuda v$Version zaten yayında; yükleme yapılmadı (yeniden yüklemek için -Force)." -ForegroundColor Green
        exit 0
    }
    if ($current) { Write-Host "      Sunucudaki sürüm: $($current.version)" }

    [IO.File]::WriteAllText($NotesFile, $Notes, $Utf8NoBom)
    # Anahtar komut satırında görünmesin diye başlık dosyadan okunur.
    [IO.File]::WriteAllText($HeaderFile, "X-Upload-Key: $UploadSecret", $Utf8NoBom)
    $result = & curl.exe -s -S -m 600 -X POST "$ServerUrl/upload" `
        -H "@$HeaderFile" `
        -F "version=$Version" `
        -F "notes=<$NotesFile" `
        -F "package=@$ZipPath;type=application/zip"
    if ($LASTEXITCODE -ne 0) { Stop-Deploy "Yükleme isteği gönderilemedi (curl çıkış kodu $LASTEXITCODE)." }

    try { $json = $result | ConvertFrom-Json } catch { $json = $null }
    if (-not $json -or -not $json.ok) { Stop-Deploy "Sunucu yüklemeyi kabul etmedi: $result" }

    $published = Get-ServerVersion
    Write-Host ""
    Write-Host "=== YÜKLEME BAŞARILI ===" -ForegroundColor Green
    Write-Host "Sürüm  : $($json.version)"
    Write-Host "Boyut  : $([math]::Round($json.size / 1MB, 1)) MB"
    if ($published -and $published.version -eq $Version) {
        Write-Host "Kontrol: uygulamalar /version üzerinden v$Version görüyor." -ForegroundColor Green
    } else {
        Write-Warning "Yükleme kabul edildi ama /version henüz v$Version döndürmüyor. APP_KEY değerini kontrol edin."
    }
} finally {
    $resolvedWorkDir = [IO.Path]::GetFullPath($WorkDir)
    $tempRoot = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') + '\'
    if ($resolvedWorkDir.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and
        [IO.Path]::GetFileName($resolvedWorkDir).StartsWith('ERSoftDeploy_', [StringComparison]::Ordinal)) {
        Remove-Item -LiteralPath $resolvedWorkDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
