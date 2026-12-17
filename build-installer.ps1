# Builds MirrorHubSetup-v<Version>.exe via Inno Setup 6.
#
# Prerequisites:
#   1. Inno Setup 6 installed (any recent version):
#      winget install JRSoftware.InnoSetup
#      or download from https://jrsoftware.org/isdl.php
#   2. build-release.ps1 must have been run first (so the single-file exe
#      exists under bin/Release/.../publish/).
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
#   powershell -ExecutionPolicy Bypass -File .\build-installer.ps1 -Version 0.2.0

param(
    [string]$Version,
    [switch]$Sign,
    [string]$CertificatePath,
    [string]$CertificatePassword,
    [string]$Thumbprint,
    [string]$TimestampServer = "http://timestamp.digicert.com",
    [switch]$CreateDevCert
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $scriptDir

# --- version -----------------------------------------------------
if (-not $Version) {
    $csproj = Join-Path $scriptDir "MirrorHub.App\MirrorHub.App.csproj"
    $xml = [xml](Get-Content $csproj)
    $Version = $xml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if (-not $Version) { $Version = "0.1.0" }
}
Write-Host "Packaging MirrorHubSetup v$Version" -ForegroundColor Cyan

# --- verify prerequisites ---------------------------------------
$appCsproj = Join-Path $scriptDir "MirrorHub.App\MirrorHub.App.csproj"
$targetFramework = ([xml](Get-Content $appCsproj)).Project.PropertyGroup.TargetFramework |
    Where-Object { $_ } | Select-Object -First 1
if (-not $targetFramework) { throw "Could not read TargetFramework from $appCsproj" }

$publishExe = Join-Path $scriptDir "MirrorHub.App\bin\Release\$targetFramework\win-x64\publish\MirrorHub.exe"
if (-not (Test-Path $publishExe)) {
    Write-Host "Publish output not found. Running build-release.ps1 first..." -ForegroundColor Yellow
    & (Join-Path $scriptDir "build-release.ps1")
    if (-not (Test-Path $publishExe)) { throw "MirrorHub.exe missing at $publishExe" }
}

# --- locate ISCC ------------------------------------------------
$iscc = @(
    "$Env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "${Env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$Env:LocalAppData\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    throw @"
Inno Setup 6 is not installed.
Install it with:
    winget install JRSoftware.InnoSetup
or download from https://jrsoftware.org/isdl.php
"@
}
Write-Host "Using ISCC: $iscc"

# --- compile ----------------------------------------------------
$iss = Join-Path $scriptDir "installer\MirrorHub.iss"
& $iscc /DAppVersion=$Version /DTargetFramework=$targetFramework $iss
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

$out = Join-Path $scriptDir "dist\MirrorHubSetup-v$Version.exe"
if (Test-Path $out) {
    if ($Sign -or $CertificatePath -or $Thumbprint -or $CreateDevCert -or $env:MIRRORHUB_SIGN_CERT_PATH -or $env:MIRRORHUB_SIGN_THUMBPRINT) {
        Write-Host "Signing MirrorHubSetup installer..." -ForegroundColor Cyan
        $signScript = Join-Path $scriptDir "Sign-File.ps1"
        & $signScript -FilePath $out `
            -CertificatePath $CertificatePath `
            -CertificatePassword $CertificatePassword `
            -Thumbprint $Thumbprint `
            -TimestampServer $TimestampServer `
            -CreateDevCert:$CreateDevCert
    }

    $mb = "{0:N1} MB" -f ((Get-Item $out).Length / 1MB)
    Write-Host ""
    Write-Host "==================== INSTALLER READY ====================" -ForegroundColor Green
    Write-Host "$out ($mb)"
    Write-Host ""
    Write-Host "Upload this alongside the ZIP at:"
    Write-Host "  https://github.com/ganeshsankar-v-tz/mirrorhub-desktop/releases/edit/v$Version"
} else {
    throw "Installer was not produced at $out"
}