# Run the full MirrorHub build pipeline locally.
#
# This is the local mirror of what CI does across two workflows, in one command:
#
#   .github/workflows/ci.yml       restore -> build (Debug, /warnaserror) -> test -> publish
#   .github/workflows/release.yml  scrcpy deps -> build-release.ps1 -> build-installer.ps1
#
# It deliberately stops where distribution begins: no GitHub Release, no Drive
# upload, no gist/Firestore manifest bump. Those stay in release.yml so a local
# run can never announce a build to users.
#
# Usage (from the MirrorHub folder):
#   powershell -ExecutionPolicy Bypass -File .\build-local.ps1
#
# Common variants:
#   .\build-local.ps1 -SkipInstaller          # ZIP only, skip Inno Setup
#   .\build-local.ps1 -SkipTests              # fast repackage, no gates
#   .\build-local.ps1 -Version 0.3.8-rc1      # override the csproj version
#   .\build-local.ps1 -Clean                  # wipe bin/obj first
#   .\build-local.ps1 -StopRunningApp         # close a running MirrorHub that locks bin/
#   .\build-local.ps1 -CreateDevCert          # sign with a throwaway dev cert

param(
    [string]$Version,
    [switch]$SkipTests,
    [switch]$SkipInstaller,
    [switch]$SkipDeps,
    [switch]$Clean,
    [switch]$StopRunningApp,
    [switch]$Sign,
    [string]$CertificatePath,
    [string]$CertificatePassword,
    [string]$Thumbprint,
    [string]$TimestampServer = "http://timestamp.digicert.com",
    [switch]$CreateDevCert
)

$ErrorActionPreference = "Stop"
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

# CI pins actions/setup-dotnet to this band. A local SDK on a different major
# still builds net8.0, but /warnaserror can then fail here and pass there (or
# the reverse) because analyzer sets ship with the SDK, not the TFM.
$ciSdkMajor = 8

$results = [System.Collections.Generic.List[object]]::new()
$totalWatch = [System.Diagnostics.Stopwatch]::StartNew()

function Write-Banner {
    param([string]$Text)
    Write-Host ""
    Write-Host "=== $Text " -ForegroundColor Cyan -NoNewline
    Write-Host ("=" * [Math]::Max(0, 60 - $Text.Length)) -ForegroundColor Cyan
}

# Native tools signal failure with an exit code, and $ErrorActionPreference
# does not turn that into a terminating error on Windows PowerShell. Every
# external call goes through here so a failed stage actually stops the run.
function Invoke-Native {
    param([string]$Exe, [string[]]$Arguments)
    Write-Host "> $Exe $($Arguments -join ' ')" -ForegroundColor DarkGray
    & $Exe @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "$Exe exited with code $LASTEXITCODE"
    }
}

function Invoke-Stage {
    param(
        [string]$Name,
        [scriptblock]$Body,
        [bool]$Skip = $false,
        [string]$SkipReason = ""
    )

    if ($Skip) {
        Write-Banner "$Name (skipped)"
        Write-Host $SkipReason -ForegroundColor DarkYellow
        $results.Add([pscustomobject]@{ Stage = $Name; Status = "SKIP"; Seconds = 0.0 })
        return
    }

    Write-Banner $Name
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        & $Body
        $watch.Stop()
        $results.Add([pscustomobject]@{
            Stage = $Name; Status = "OK"; Seconds = [Math]::Round($watch.Elapsed.TotalSeconds, 1)
        })
    } catch {
        $watch.Stop()
        $results.Add([pscustomobject]@{
            Stage = $Name; Status = "FAIL"; Seconds = [Math]::Round($watch.Elapsed.TotalSeconds, 1)
        })
        Show-Summary
        Write-Host ""
        Write-Host "PIPELINE FAILED at stage: $Name" -ForegroundColor Red
        Write-Host $_.Exception.Message -ForegroundColor Red
        throw
    }
}

function Show-Summary {
    Write-Host ""
    Write-Host "==================== PIPELINE SUMMARY ====================" -ForegroundColor Cyan
    foreach ($r in $results) {
        $color = switch ($r.Status) {
            "OK"   { "Green" }
            "SKIP" { "DarkYellow" }
            default { "Red" }
        }
        $line = "{0,-6} {1,-28} {2,6:N1}s" -f $r.Status, $r.Stage, $r.Seconds
        Write-Host $line -ForegroundColor $color
    }
    Write-Host ("{0,-6} {1,-28} {2,6:N1}s" -f "", "TOTAL", $totalWatch.Elapsed.TotalSeconds)
}

Push-Location $scriptDir
try {
    # ---------------------------------------------------------------- preflight
    Invoke-Stage "Preflight" {
        $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
        if (-not $dotnet) {
            throw "dotnet SDK not found on PATH. Install .NET $ciSdkMajor SDK: winget install Microsoft.DotNet.SDK.$ciSdkMajor"
        }
        $sdkVersion = (& dotnet --version).Trim()
        Write-Host "dotnet SDK : $sdkVersion"
        $sdkMajor = [int]($sdkVersion -split '\.')[0]
        if ($sdkMajor -ne $ciSdkMajor) {
            Write-Host "NOTE: CI builds on the .NET $ciSdkMajor SDK. Analyzer warnings can differ here," -ForegroundColor Yellow
            Write-Host "      so a /warnaserror result on this machine is indicative, not conclusive." -ForegroundColor Yellow
        }

        $script:appCsproj = Join-Path $scriptDir "MirrorHub.App\MirrorHub.App.csproj"
        if (-not (Test-Path $script:appCsproj)) { throw "Missing $script:appCsproj" }
        $csprojXml = [xml](Get-Content $script:appCsproj)

        if (-not $script:ResolvedVersion) {
            if ($Version) {
                $script:ResolvedVersion = $Version.TrimStart('v')
            } else {
                $script:ResolvedVersion = $csprojXml.Project.PropertyGroup.Version |
                    Where-Object { $_ } | Select-Object -First 1
                if (-not $script:ResolvedVersion) { $script:ResolvedVersion = "0.1.0" }
            }
        }

        $script:TargetFramework = $csprojXml.Project.PropertyGroup.TargetFramework |
            Where-Object { $_ } | Select-Object -First 1
        if (-not $script:TargetFramework) { throw "Could not read TargetFramework from $script:appCsproj" }

        Write-Host "Version    : $script:ResolvedVersion"
        Write-Host "TFM        : $script:TargetFramework"

        # scrcpy is fetched up front, exactly as release.yml does, so that
        # build-release.ps1 can run with -SkipDeps and the download failure
        # (if any) surfaces in preflight rather than mid-package.
        $scrcpyExe = Join-Path $scriptDir "MirrorHub.App\Resources\scrcpy\scrcpy.exe"
        if (Test-Path $scrcpyExe) {
            Write-Host "scrcpy     : present"
        } elseif ($SkipDeps) {
            throw "scrcpy.exe missing at $scrcpyExe and -SkipDeps was specified."
        } else {
            Write-Host "scrcpy     : missing - running setup-scrcpy.ps1"
            & (Join-Path $scriptDir "setup-scrcpy.ps1")
            if (-not (Test-Path $scrcpyExe)) {
                throw "setup-scrcpy.ps1 finished but scrcpy.exe is still missing."
            }
        }

        # A running MirrorHub holds an open handle on MirrorHub.Core.dll under
        # bin/, and MSBuild's copy retries for 10 seconds before failing the
        # whole build with MSB3027. CI never sees this (clean runner), so it is
        # purely a local-pipeline concern - catch it before the 26s build burns.
        # Not killed by default: a running instance may be mid-recording.
        $running = @(Get-Process -Name "MirrorHub" -ErrorAction SilentlyContinue)
        if ($running.Count -gt 0) {
            $pids = ($running | ForEach-Object { $_.Id }) -join ", "
            if ($StopRunningApp) {
                Write-Host "MirrorHub is running (PID $pids) - stopping it (-StopRunningApp)." -ForegroundColor Yellow
                $running | Stop-Process -Force
                Start-Sleep -Milliseconds 500
            } else {
                throw @"
MirrorHub.exe is running (PID $pids) and will lock the build output.
Close the app, then re-run. Or re-run with -StopRunningApp to end it
automatically - note that this kills any recording in progress.
"@
            }
        }

        # Checked here rather than 10 minutes later in the installer stage.
        if (-not $SkipInstaller) {
            $iscc = @(
                "$Env:ProgramFiles\Inno Setup 6\ISCC.exe",
                "${Env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
                "$Env:LocalAppData\Programs\Inno Setup 6\ISCC.exe"
            ) | Where-Object { Test-Path $_ } | Select-Object -First 1
            if (-not $iscc) {
                throw @"
Inno Setup 6 is not installed, and -SkipInstaller was not specified.
Install it:  winget install JRSoftware.InnoSetup
Or re-run with -SkipInstaller to build the ZIP only.
"@
            }
            Write-Host "Inno Setup : $iscc"
        }
    }

    # ---------------------------------------------------------------- clean
    Invoke-Stage "Clean" -Skip (-not $Clean) -SkipReason "Not requested (-Clean)." -Body {
        # dist/ is left alone on purpose: it holds previously built artifacts
        # for other versions, and build-release.ps1 already replaces the stage
        # folder and ZIP for the version being built.
        $targets = @(
            "MirrorHub.App\bin", "MirrorHub.App\obj",
            "MirrorHub.Core\bin", "MirrorHub.Core\obj",
            "MirrorHub.Tests\bin", "MirrorHub.Tests\obj",
            "obj"
        )
        foreach ($t in $targets) {
            $full = Join-Path $scriptDir $t
            if (Test-Path $full) {
                Write-Host "Removing $t"
                Remove-Item $full -Recurse -Force
            }
        }
    }

    # ---------------------------------------------------------------- restore
    Invoke-Stage "Restore" {
        Invoke-Native "dotnet" @("restore", "MirrorHub.sln")
    }

    # ---------------------------------------------------------------- build
    # Mirrors ci.yml: Debug, warnings as errors. This is the gate that catches
    # what would otherwise fail on the PR after a 15-minute Windows runner wait.
    Invoke-Stage "Build (Debug, warnaserror)" {
        Invoke-Native "dotnet" @(
            "build", "MirrorHub.sln",
            "--configuration", "Debug",
            "--no-restore",
            "/warnaserror"
        )
    }

    # ---------------------------------------------------------------- test
    Invoke-Stage "Test" -Skip ([bool]$SkipTests) -SkipReason "Skipped via -SkipTests. CI still runs them on the PR." -Body {
        Invoke-Native "dotnet" @(
            "test", "MirrorHub.sln",
            "--configuration", "Debug",
            "--no-build",
            "--verbosity", "normal"
        )
    }

    # ---------------------------------------------------------------- package
    # Signing switches are forwarded untouched; build-release.ps1 and
    # build-installer.ps1 own the certificate handling via Sign-File.ps1.
    $signArgs = @{}
    if ($Sign)                { $signArgs["Sign"] = $true }
    if ($CertificatePath)     { $signArgs["CertificatePath"] = $CertificatePath }
    if ($CertificatePassword) { $signArgs["CertificatePassword"] = $CertificatePassword }
    if ($Thumbprint)          { $signArgs["Thumbprint"] = $Thumbprint }
    if ($CreateDevCert)       { $signArgs["CreateDevCert"] = $true }
    if ($TimestampServer)     { $signArgs["TimestampServer"] = $TimestampServer }

    Invoke-Stage "Publish + ZIP" {
        & (Join-Path $scriptDir "build-release.ps1") `
            -Version $script:ResolvedVersion -SkipDeps @signArgs
    }

    Invoke-Stage "Installer" -Skip ([bool]$SkipInstaller) -SkipReason "Skipped via -SkipInstaller." -Body {
        & (Join-Path $scriptDir "build-installer.ps1") `
            -Version $script:ResolvedVersion @signArgs
    }

    # ---------------------------------------------------------------- verify
    # ci.yml's smoke test: prove the artifacts exist and are a plausible size
    # before anyone hand-tests or uploads them.
    Invoke-Stage "Verify artifacts" {
        $expected = @(
            (Join-Path $scriptDir "dist\MirrorHub-v$($script:ResolvedVersion)-win-x64.zip")
        )
        if (-not $SkipInstaller) {
            $expected += (Join-Path $scriptDir "dist\MirrorHubSetup-v$($script:ResolvedVersion).exe")
        }

        foreach ($path in $expected) {
            if (-not (Test-Path $path)) { throw "Expected artifact missing: $path" }
            $item = Get-Item $path
            if ($item.Length -lt 1MB) {
                throw "Artifact looks truncated at $("{0:N0}" -f $item.Length) bytes: $path"
            }
            Write-Host ("OK  {0}  ({1:N1} MB)" -f $item.Name, ($item.Length / 1MB)) -ForegroundColor Green
        }

        # The version the exe reports is what UpdateChecker compares against the
        # published manifest. A mismatch here is the "permanent update banner"
        # bug that build-release.ps1's -p:Version stamping exists to prevent.
        $stagedExe = Join-Path $scriptDir "dist\MirrorHub-v$($script:ResolvedVersion)-win-x64\MirrorHub.exe"
        if (Test-Path $stagedExe) {
            $stamped = (Get-Item $stagedExe).VersionInfo.FileVersion
            $expectedAsm = ($script:ResolvedVersion -split '[-+]')[0]
            while (($expectedAsm -split '\.').Count -lt 4) { $expectedAsm += '.0' }
            Write-Host "Stamped FileVersion: $stamped (expected $expectedAsm)"
            if ($stamped -and $stamped -ne $expectedAsm) {
                Write-Host "WARNING: stamped version does not match the build version." -ForegroundColor Yellow
            }
        }
    }

    $totalWatch.Stop()
    Show-Summary

    Write-Host ""
    Write-Host "==================== ARTIFACTS ====================" -ForegroundColor Green
    Get-ChildItem (Join-Path $scriptDir "dist") -Filter "*v$($script:ResolvedVersion)*" |
        Where-Object { -not $_.PSIsContainer } |
        ForEach-Object { Write-Host ("  {0}  ({1:N1} MB)" -f $_.FullName, ($_.Length / 1MB)) }
    Write-Host ""
    Write-Host "Local pipeline green for v$($script:ResolvedVersion)." -ForegroundColor Green
    Write-Host "Nothing was published - tag the commit to let release.yml ship it:"
    Write-Host "  git tag v$($script:ResolvedVersion) && git push origin v$($script:ResolvedVersion)"
}
finally {
    Pop-Location
}
