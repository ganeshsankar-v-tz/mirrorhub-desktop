# Sign-File.ps1
# Authenticode Code Signing helper script for MirrorHub binaries and installers.
#
# Usage:
#   .\Sign-File.ps1 -FilePath "dist\MirrorHub.exe" -CertificatePath "cert.pfx" -CertificatePassword "secret"
#   .\Sign-File.ps1 -FilePath "dist\MirrorHub.exe" -Thumbprint "ABC123DEF456..."
#   .\Sign-File.ps1 -FilePath "dist\MirrorHub.exe" -CreateDevCert
#
# Environment variables supported (if parameters omitted):
#   MIRRORHUB_SIGN_CERT_PATH
#   MIRRORHUB_SIGN_CERT_PASSWORD
#   MIRRORHUB_SIGN_THUMBPRINT
#   MIRRORHUB_SIGN_TIMESTAMP_SERVER (defaults to http://timestamp.digicert.com)

param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string[]]$FilePath,

    [string]$CertificatePath,
    [string]$CertificatePassword,
    [string]$Thumbprint,
    [string]$TimestampServer = "http://timestamp.digicert.com",
    [switch]$CreateDevCert,
    [switch]$Quiet
)

$ErrorActionPreference = "Stop"

# ------------------------------------------------------------------ Resolve settings
if (-not $CertificatePath -and $env:MIRRORHUB_SIGN_CERT_PATH) {
    $CertificatePath = $env:MIRRORHUB_SIGN_CERT_PATH
}
if (-not $CertificatePassword -and $env:MIRRORHUB_SIGN_CERT_PASSWORD) {
    $CertificatePassword = $env:MIRRORHUB_SIGN_CERT_PASSWORD
}
if (-not $Thumbprint -and $env:MIRRORHUB_SIGN_THUMBPRINT) {
    $Thumbprint = $env:MIRRORHUB_SIGN_THUMBPRINT
}
if ($env:MIRRORHUB_SIGN_TIMESTAMP_SERVER) {
    $TimestampServer = $env:MIRRORHUB_SIGN_TIMESTAMP_SERVER
}

# ------------------------------------------------------------------ Create Dev Cert if requested
$tempPfxCreated = $false
if ($CreateDevCert -and -not $CertificatePath -and -not $Thumbprint) {
    if (-not $Quiet) { Write-Host "Generating temporary development self-signed code-signing certificate..." -ForegroundColor Yellow }
    
    $cert = New-SelfSignedCertificate `
        -Type CodeSigningCert `
        -Subject "CN=MirrorHub Local Dev Code Signing" `
        -CertStoreLocation "Cert:\CurrentUser\My" `
        -NotAfter (Get-Date).AddYears(1)

    $Thumbprint = $cert.Thumbprint
    if (-not $Quiet) { Write-Host "Dev Certificate generated with thumbprint: $Thumbprint" -ForegroundColor Gray }
}

if (-not $CertificatePath -and -not $Thumbprint) {
    Write-Host "No code signing certificate or thumbprint supplied. Skipping signature step." -ForegroundColor Yellow
    exit 0
}

# ------------------------------------------------------------------ Find SignTool.exe
$signtool = $null
$sdkPaths = @(
    "${Env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe",
    "$Env:ProgramFiles\Windows Kits\10\bin\*\x64\signtool.exe"
)
foreach ($pattern in $sdkPaths) {
    $matches = Get-ChildItem -Path $pattern -ErrorAction SilentlyContinue | Sort-Object FullName -Descending
    if ($matches) {
        $signtool = $matches[0].FullName
        break
    }
}
if (-not $signtool) {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) { $signtool = $cmd.Source }
}

# ------------------------------------------------------------------ Execute Signing
foreach ($file in $FilePath) {
    if (-not (Test-Path $file)) {
        throw "File to sign not found: $file"
    }

    $absPath = (Get-Item $file).FullName
    if (-not $Quiet) { Write-Host "Signing binary: $absPath" -ForegroundColor Cyan }

    if ($signtool) {
        $args = @("sign", "/fd", "sha256", "/td", "sha256", "/tr", $TimestampServer)
        
        if ($CertificatePath) {
            if (-not (Test-Path $CertificatePath)) { throw "Certificate file not found: $CertificatePath" }
            $args += "/f"
            $args += (Get-Item $CertificatePath).FullName
            if ($CertificatePassword) {
                $args += "/p"
                $args += $CertificatePassword
            }
        } elseif ($Thumbprint) {
            $args += "/sha1"
            $args += $Thumbprint
        }
        
        $args += $absPath

        $p = Start-Process -FilePath $signtool -ArgumentList $args -Wait -NoNewWindow -PassThru
        if ($p.ExitCode -ne 0) {
            throw "signtool.exe failed with exit code $($p.ExitCode)"
        }
    } else {
        if (-not $Quiet) { Write-Host "signtool.exe not found, falling back to Set-AuthenticodeSignature..." -ForegroundColor Yellow }
        
        $certObj = $null
        if ($CertificatePath) {
            $secStr = ConvertTo-SecureString $CertificatePassword -AsPlainText -Force
            $certObj = Get-PfxCertificate -FilePath $CertificatePath -Password $secStr
        } elseif ($Thumbprint) {
            $certObj = Get-Item "Cert:\CurrentUser\My\$Thumbprint" -ErrorAction SilentlyContinue
            if (-not $certObj) {
                $certObj = Get-Item "Cert:\LocalMachine\My\$Thumbprint" -ErrorAction SilentlyContinue
            }
        }
        
        if (-not $certObj) {
            throw "Unable to load code signing certificate."
        }

        $res = Set-AuthenticodeSignature -FilePath $absPath -Certificate $certObj -TimestampServer $TimestampServer -HashAlgorithm SHA256
        if ($res.Status -ne "Valid") {
            Write-Warning "Authenticode signature status: $($res.Status) - $($res.StatusMessage)"
        }
    }

    # ------------------------------------------------------------------ Verify Signature
    $sig = Get-AuthenticodeSignature -FilePath $absPath
    if (-not $Quiet) {
        Write-Host "Signature Verified for $(Split-Path $absPath -Leaf): $($sig.Status) ($($sig.SignerCertificate.Subject))" -ForegroundColor Green
    }
}
