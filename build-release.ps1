# Build a MirrorHub release ZIP.
#
# Steps:
#   1. Ensure scrcpy binaries are present (runs setup-scrcpy.ps1 if missing)
#   2. dotnet publish (self-contained, single-file, win-x64)
#   3. Stage exe + scrcpy resources + README/LICENSE/ROADMAP
#   4. Zip as dist/MirrorHub-v<Version>-win-x64.zip
#
# Usage (from MirrorHub folder):
#   powershell -ExecutionPolicy Bypass -File .\build-release.ps1
#
# Optional overrides:
#   -Version 0.2.0            override the ZIP version tag
#   -SkipDeps                 skip the scrcpy download step (assumes files exist)

param(
    [string]$Version,
    [switch]$SkipDeps,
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

# ------------------------------------------------------------------ read version
if (-not $Version) {
    $csproj = Join-Path $scriptDir "MirrorHub.App\MirrorHub.App.csproj"
    $xml = [xml](Get-Content $csproj)
    $Version = $xml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if (-not $Version) { $Version = "0.1.0" }
}
Write-Host "Building MirrorHub v$Version" -ForegroundColor Cyan

# ------------------------------------------------------------------ fetch scrcpy
$scrcpyDir = Join-Path $scriptDir "MirrorHub.App\Resources\scrcpy"
$scrcpyExe = Join-Path $scrcpyDir "scrcpy.exe"
if (-not (Test-Path $scrcpyExe)) {
    if ($SkipDeps) {
        throw "scrcpy.exe is missing at $scrcpyExe and -SkipDeps was specified."
    }
    Write-Host "scrcpy binaries missing - running setup-scrcpy.ps1"
    & (Join-Path $scriptDir "setup-scrcpy.ps1")
    if (-not (Test-Path $scrcpyExe)) {
        throw "setup-scrcpy.ps1 completed but scrcpy.exe is still missing."
    }
}

# ------------------------------------------------------------------ publish
# Read the TFM from the csproj instead of hardcoding it: the target framework
# moved once already (net8.0-windows -> net8.0-windows10.0.19041.0, needed for
# the WinRT capture APIs) and silently broke the publish path.
$appCsproj = Join-Path $scriptDir "MirrorHub.App\MirrorHub.App.csproj"
$targetFramework = ([xml](Get-Content $appCsproj)).Project.PropertyGroup.TargetFramework |
    Where-Object { $_ } | Select-Object -First 1
if (-not $targetFramework) { throw "Could not read TargetFramework from $appCsproj" }

$publishDir = Join-Path $scriptDir "MirrorHub.App\bin\Release\$targetFramework\win-x64\publish"
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }

Write-Host "Publishing single-file exe..."
# AssemblyVersion needs 4 parts; a tag like "0.3.7" (or "0.3.7-rc1") normalises to 0.3.7.0.
$asmVersion = ($Version -split '[-+]')[0]
while (($asmVersion -split '\.').Count -lt 4) { $asmVersion += '.0' }

& dotnet publish "MirrorHub.App/MirrorHub.App.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=embedded `
    -p:Version=$Version `
    -p:AssemblyVersion=$asmVersion `
    -p:FileVersion=$asmVersion `
    -p:InformationalVersion=$Version `
    | Out-Host
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

$exe = Join-Path $publishDir "MirrorHub.exe"
if (-not (Test-Path $exe)) { throw "MirrorHub.exe not found at $exe" }

# ------------------------------------------------------------------ sign binary
if ($Sign -or $CertificatePath -or $Thumbprint -or $CreateDevCert -or $env:MIRRORHUB_SIGN_CERT_PATH -or $env:MIRRORHUB_SIGN_THUMBPRINT) {
    Write-Host "Signing MirrorHub.exe..." -ForegroundColor Cyan
    $signScript = Join-Path $scriptDir "Sign-File.ps1"
    & $signScript -FilePath $exe `
        -CertificatePath $CertificatePath `
        -CertificatePassword $CertificatePassword `
        -Thumbprint $Thumbprint `
        -TimestampServer $TimestampServer `
        -CreateDevCert:$CreateDevCert
}

# ------------------------------------------------------------------ stage
$dist  = Join-Path $scriptDir "dist"
$stage = Join-Path $dist "MirrorHub-v$Version-win-x64"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null

Copy-Item $exe (Join-Path $stage "MirrorHub.exe")

# scrcpy resources land alongside the exe under the same relative path so
# App.ScrcpyDir (Resources/scrcpy under BaseDirectory) resolves at runtime.
$stageResources = Join-Path $stage "Resources\scrcpy"
New-Item -ItemType Directory -Path $stageResources -Force | Out-Null
Copy-Item (Join-Path $scrcpyDir "*") $stageResources -Recurse -Force

# ------------------------------------------------------------------ zip
$zip = Join-Path $dist "MirrorHub-v$Version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Write-Host "Compressing to $zip ..."
Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip -CompressionLevel Optimal

# ------------------------------------------------------------------ report
$exeSize   = "{0:N1} MB" -f ((Get-Item (Join-Path $stage "MirrorHub.exe")).Length / 1MB)
$zipSize   = "{0:N1} MB" -f ((Get-Item $zip).Length / 1MB)
$stageSize = "{0:N1} MB" -f ((Get-ChildItem $stage -Recurse | Measure-Object Length -Sum).Sum / 1MB)

Write-Host ""
Write-Host "==================== BUILD COMPLETE ====================" -ForegroundColor Green
Write-Host "Version : v$Version"
Write-Host "Exe     : $exeSize"
Write-Host "Stage   : $stageSize"
Write-Host "Zip     : $zip ($zipSize)"
Write-Host ""
Write-Host "Upload the ZIP as a GitHub Release asset at:"
Write-Host "  https://github.com/ganeshsankar-v-tz/mirrorhub-desktop/releases/new"