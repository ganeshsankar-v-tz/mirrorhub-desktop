# Downloads the scrcpy Windows release and extracts it into
# MirrorHub.App/Resources/scrcpy so the app can find scrcpy.exe + adb.exe + DLLs.
#
# Usage (from MirrorHub folder):
#   powershell -ExecutionPolicy Bypass -File .\setup-scrcpy.ps1

$ErrorActionPreference = "Stop"

# Keep in lockstep with MirrorHub.Streaming.Protocol.ScrcpyProtocol.ServerVersion.
# The server compares the version the client sends against its own build and
# refuses to start on a mismatch, so downloading a different release here
# silently breaks streaming even though the app still launches. This pin said
# v3.1 while the checked-out scrcpy-server was 4.1 — re-running the script
# would have downgraded the JAR out from under the client.
$version = "v4.1"
$zipName = "scrcpy-win64-$version.zip"
$url     = "https://github.com/Genymobile/scrcpy/releases/download/$version/$zipName"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$target    = Join-Path $scriptDir "MirrorHub.App\Resources\scrcpy"
$tmpZip    = Join-Path $env:TEMP $zipName
$tmpExtract = Join-Path $env:TEMP "scrcpy-extract-$([guid]::NewGuid().ToString('N'))"

Write-Host "Target: $target"
if (-not (Test-Path $target)) { New-Item -ItemType Directory -Path $target | Out-Null }

if (-not (Test-Path $tmpZip)) {
    Write-Host "Downloading $url ..."
    Invoke-WebRequest -Uri $url -OutFile $tmpZip -UseBasicParsing
} else {
    Write-Host "Using cached download: $tmpZip"
}

Write-Host "Extracting..."
if (Test-Path $tmpExtract) { Remove-Item -Recurse -Force $tmpExtract }
Expand-Archive -Path $tmpZip -DestinationPath $tmpExtract -Force

# The zip contains a single top-level directory like "scrcpy-win64-v3.1"
$inner = Get-ChildItem -Path $tmpExtract -Directory | Select-Object -First 1
if ($null -eq $inner) { $inner = Get-Item $tmpExtract }

Write-Host "Copying files to $target ..."
Copy-Item -Path (Join-Path $inner.FullName "*") -Destination $target -Recurse -Force

Remove-Item -Recurse -Force $tmpExtract

Write-Host ""
Write-Host "Done. Contents of $target :"
Get-ChildItem $target | Select-Object Name, Length | Format-Table

if (Test-Path (Join-Path $target "scrcpy.exe")) {
    Write-Host "OK: scrcpy.exe is in place." -ForegroundColor Green
} else {
    Write-Host "WARNING: scrcpy.exe not found after extract." -ForegroundColor Red
}

if (Test-Path (Join-Path $target "scrcpy-server")) {
    Write-Host "OK: scrcpy-server ($version) is in place." -ForegroundColor Green
} else {
    Write-Host "WARNING: scrcpy-server not found after extract." -ForegroundColor Red
}

# MirrorHub.Streaming decodes the video stream itself rather than embedding the
# scrcpy window, so it needs swscale for the YUV -> BGRA conversion. The scrcpy
# release does not ship it (scrcpy has no use for it), so it is not an oversight
# in the extract above — it has to come from the same FFmpeg build as the
# avcodec/avutil DLLs that do ship here, or the majors will not line up.
$swscale = Get-ChildItem $target -Filter "swscale-*.dll" -ErrorAction SilentlyContinue | Select-Object -First 1
if ($swscale) {
    Write-Host "OK: $($swscale.Name) is in place." -ForegroundColor Green
} else {
    Write-Host "NOTE: no swscale-*.dll here. The legacy window-embedding mirror does not need it," -ForegroundColor Yellow
    Write-Host "      but MirrorHub.Streaming's decoder does. See docs/cross-platform-plan.md." -ForegroundColor Yellow
}