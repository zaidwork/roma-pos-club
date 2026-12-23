# =====================================================================
# Roma Cafe POS - Clean 1-Click Installer & OTA Manifest Builder
# =====================================================================
param(
    [string]$Version = "",
    [string]$ReleaseNotes = "تحديث رسمي لنظام ROMA Cafe POS يشمل تحسينات الاستقرار والأمان ودعم التحديث التلقائي دون المساس بالمبيعات أو الفواتير.",
    [string]$GitHubOwner = "zaidwork",
    [string]$GitHubRepo = "roma-pos-club"
)

$ErrorActionPreference = "Stop"

# Auto-read Version from DoubleShoter.csproj if not passed explicitly
if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$csproj = Get-Content -Path .\DoubleShoter.csproj -Raw -Encoding UTF8
    $Version = ($csproj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1).Trim()
}
if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Could not determine application Version from DoubleShoter.csproj"
}
$Version = $Version.TrimStart('v', 'V')
$VersionParts = $Version.Split('.')
while ($VersionParts.Count -lt 3) { $VersionParts += "0" }
$NormalizedVersion = "$($VersionParts[0]).$($VersionParts[1]).$($VersionParts[2])"
$AssemblyVersion = "$NormalizedVersion.0"

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "  Roma Cafe POS v$NormalizedVersion - Building Release & OTA Package" -ForegroundColor Green
Write-Host "==========================================================" -ForegroundColor Cyan

# 0. Clean previous PublishOutput so no stale DLLs, DBs, or dirty local files leak into the installer
Write-Host "`n[0/4] Cleaning previous PublishOutput..." -ForegroundColor Yellow
if (Test-Path .\PublishOutput) {
    Remove-Item -Path .\PublishOutput -Recurse -Force
}

# 0.5 Resolve Zero-Trust POS API Secret for build-time embedding (CI env var OR local Windows DPAPI, NEVER hardcoded in source!)
$posSecretPlain = $env:ROMA_POS_API_SECRET
if ([string]::IsNullOrWhiteSpace($posSecretPlain)) {
    try {
        $localSettings = Join-Path $env:LOCALAPPDATA "RomaCafe\app_settings.json"
        if (Test-Path $localSettings) {
            $parsedSettings = Get-Content -Path $localSettings -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($parsedSettings -and $parsedSettings.PosApiSecretProtected) {
                Add-Type -AssemblyName System.Security -ErrorAction SilentlyContinue
                $entropy = [System.Text.Encoding]::UTF8.GetBytes("ROMA_CAFE_POS_ZERO_TRUST_V42")
                $plainBytes = [System.Security.Cryptography.ProtectedData]::Unprotect(
                    [Convert]::FromBase64String($parsedSettings.PosApiSecretProtected),
                    $entropy,
                    [System.Security.Cryptography.DataProtectionScope]::CurrentUser
                )
                $posSecretPlain = [System.Text.Encoding]::UTF8.GetString($plainBytes).Trim()
            }
        }
    } catch {
        $posSecretPlain = ""
    }
}

$posSecretEncoded = ""
if (-not [string]::IsNullOrWhiteSpace($posSecretPlain)) {
    $mask = [System.Text.Encoding]::UTF8.GetBytes("ROMA_CAFE_BUILD_SECRET_MASK_V421")
    $srcBytes = [System.Text.Encoding]::UTF8.GetBytes($posSecretPlain.Trim())
    $xorBytes = New-Object byte[] $srcBytes.Length
    for ($i = 0; $i -lt $srcBytes.Length; $i++) {
        $xorBytes[$i] = $srcBytes[$i] -bxor $mask[$i % $mask.Length]
    }
    $posSecretEncoded = [Convert]::ToBase64String($xorBytes)
    Write-Host "`n[Security] Zero-Trust POS key resolved & encoded for build-time embedding (0 plaintext in repo)." -ForegroundColor Green
} else {
    Write-Host "`n[Security] WARNING: ROMA_POS_API_SECRET not provided; built binary will require manual POS key entry in Admin Settings." -ForegroundColor Yellow
}

# 1. Publish self-contained win-x64 Release build
Write-Host "`n[1/4] Publishing .NET 10 Self-Contained Release Build (v$NormalizedVersion)..." -ForegroundColor Yellow
$publishArgs = @(
    "publish", "DoubleShoter.csproj",
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", "true",
    "-p:PublishReadyToRun=true",
    "-p:Version=$NormalizedVersion",
    "-p:AssemblyVersion=$AssemblyVersion",
    "-p:FileVersion=$AssemblyVersion",
    "-o", ".\PublishOutput"
)
if (-not [string]::IsNullOrWhiteSpace($posSecretEncoded)) {
    $publishArgs += "-p:PosApiSecretEncoded=$posSecretEncoded"
}
& dotnet @publishArgs

if ($LASTEXITCODE -ne 0) {
    Write-Host "Build failed! Please check errors." -ForegroundColor Red
    exit 1
}

# 2. Bundle clean official product images strictly from repo .\Images (never developer LocalAppData!)
Write-Host "`n[2/4] Bundling clean official Product Images from .\Images..." -ForegroundColor Yellow
if (Test-Path .\Images) {
    New-Item -ItemType Directory -Force -Path .\PublishOutput\Images | Out-Null
    Copy-Item -Path ".\Images\*" -Destination .\PublishOutput\Images -Force -Recurse
    $imgCount = (Get-ChildItem -Path .\PublishOutput\Images -File).Count
    Write-Host "  -> Bundled $imgCount clean official images." -ForegroundColor Green
} else {
    Write-Host "  -> WARNING: .\Images folder not found!" -ForegroundColor Red
    exit 1
}

# Copy Icon, License, and official Menu JSON (never ship a raw roma_cafe.db; fresh installs seed cleanly from roma_menu.json)
Copy-Item -Path .\ICON.ico -Destination .\PublishOutput\ICON.ico -Force -ErrorAction SilentlyContinue
Copy-Item -Path .\LICENSE.txt -Destination .\PublishOutput\LICENSE.txt -Force -ErrorAction SilentlyContinue
Copy-Item -Path .\roma_menu.json -Destination .\PublishOutput\roma_menu.json -Force -ErrorAction SilentlyContinue
if (Test-Path .\PublishOutput\roma_cafe.db) {
    Remove-Item -Path .\PublishOutput\roma_cafe.db -Force
}

# 3. Build Inno Setup Installer
Write-Host "`n[3/4] Building Inno Setup Installer (v$NormalizedVersion)..." -ForegroundColor Yellow
$isccPaths = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 7\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 5\ISCC.exe"
)

$isccFromPath = Get-Command ISCC.exe -ErrorAction SilentlyContinue
if ($isccFromPath) {
    $isccPaths = @($isccFromPath.Source) + $isccPaths
}

$compiled = $false
foreach ($iscc in $isccPaths) {
    if ($iscc -and (Test-Path $iscc)) {
        Write-Host "  -> Found Inno Setup Compiler at: $iscc" -ForegroundColor Green
        & $iscc "/DMyAppVersion=$NormalizedVersion" .\DoubleShoter_Setup.iss
        if ($LASTEXITCODE -eq 0) {
            $compiled = $true
            break
        } else {
            Write-Host "Inno Setup compilation failed with exit code $LASTEXITCODE" -ForegroundColor Red
            exit $LASTEXITCODE
        }
    }
}

if (-not $compiled) {
    Write-Host "`n[NOTE] Inno Setup compiler was not found in standard paths." -ForegroundColor Yellow
    Write-Host "Install Inno Setup 6+ or open 'DoubleShoter_Setup.iss' in Inno Setup Compiler." -ForegroundColor Cyan
    exit 1
}

# 4. Compute SHA-256 checksum & write OTA manifest (latest.json)
Write-Host "`n[4/4] Generating SHA-256 checksum & OTA latest.json..." -ForegroundColor Yellow
$installerName = "Roma_Cafe_Setup_v$NormalizedVersion.exe"
$installerPath = Join-Path ".\InstallerOutput" $installerName
if (-not (Test-Path $installerPath)) {
    throw "Expected installer not found at $installerPath"
}

$hash = (Get-FileHash -Path $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
$sizeBytes = (Get-Item $installerPath).Length
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

$shaPath = Join-Path ".\InstallerOutput" "$installerName.sha256"
[System.IO.File]::WriteAllText($shaPath, "$hash  $installerName`n", $utf8NoBom)

$manifestObj = [ordered]@{
    version      = $NormalizedVersion
    tag          = "v$NormalizedVersion"
    downloadUrl  = "https://github.com/$GitHubOwner/$GitHubRepo/releases/download/v$NormalizedVersion/$installerName"
    sha256       = $hash
    sizeBytes    = $sizeBytes
    publishedAt  = [DateTimeOffset]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
    releaseNotes = $ReleaseNotes
}
$manifestJson = $manifestObj | ConvertTo-Json -Depth 4
$manifestPath = Join-Path ".\InstallerOutput" "latest.json"
[System.IO.File]::WriteAllText($manifestPath, $manifestJson + "`n", $utf8NoBom)

Write-Host "`n==========================================================" -ForegroundColor Green
Write-Host "  SUCCESS: Built v$NormalizedVersion OTA Release Artifacts!" -ForegroundColor Green
Write-Host "  Installer : $installerPath ($([Math]::Round($sizeBytes / 1MB, 2)) MB)" -ForegroundColor Cyan
Write-Host "  SHA-256   : $hash" -ForegroundColor Cyan
Write-Host "  Manifest  : $manifestPath" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Green
