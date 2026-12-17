# Generates MirrorHub.App/Resources/mirrorhub.ico from scratch.
#
# Produces a single 256x256 PNG wrapped in an ICO container (Vista+ format).
# Windows will down-scale for smaller sizes automatically.
#
# Usage (from MirrorHub folder):
#   powershell -ExecutionPolicy Bypass -File .\generate-icon.ps1

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$out       = Join-Path $scriptDir "MirrorHub.App\Resources\mirrorhub.ico"
$outPng    = Join-Path $scriptDir "MirrorHub.App\Resources\mirrorhub.png"
$size      = 256

# ---- draw ----
$bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g   = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode     = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$g.Clear([System.Drawing.Color]::Transparent)

# Rounded-square background (accent blue #4C8DFF)
$radius = 46
$rect   = New-Object System.Drawing.Rectangle 0, 0, $size, $size
$path   = New-Object System.Drawing.Drawing2D.GraphicsPath
$path.AddArc($rect.X,                    $rect.Y,                     $radius*2, $radius*2, 180, 90) | Out-Null
$path.AddArc($rect.Right - $radius*2,    $rect.Y,                     $radius*2, $radius*2, 270, 90) | Out-Null
$path.AddArc($rect.Right - $radius*2,    $rect.Bottom - $radius*2,    $radius*2, $radius*2,   0, 90) | Out-Null
$path.AddArc($rect.X,                    $rect.Bottom - $radius*2,    $radius*2, $radius*2,  90, 90) | Out-Null
$path.CloseFigure()

$bgTop = [System.Drawing.Color]::FromArgb(255, 76, 141, 255)   # #4C8DFF
$bgBot = [System.Drawing.Color]::FromArgb(255, 58, 121, 230)   # #3A79E6
$grad  = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    (New-Object System.Drawing.PointF 0, 0),
    (New-Object System.Drawing.PointF 0, $size),
    $bgTop, $bgBot)
$g.FillPath($grad, $path)

# Subtle inner highlight
$hi = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    (New-Object System.Drawing.PointF 0, 0),
    (New-Object System.Drawing.PointF 0, ($size/2)),
    [System.Drawing.Color]::FromArgb(60, 255, 255, 255),
    [System.Drawing.Color]::FromArgb(0,  255, 255, 255))
$g.FillPath($hi, $path)

# "M" letter
$font = New-Object System.Drawing.Font("Segoe UI", 150, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
$brushShadow = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(90, 0, 0, 0))
$brushFg     = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
$fmt         = New-Object System.Drawing.StringFormat
$fmt.Alignment     = [System.Drawing.StringAlignment]::Center
$fmt.LineAlignment = [System.Drawing.StringAlignment]::Center

$textRect = New-Object System.Drawing.RectangleF 6, 12, $size, $size
$g.DrawString("M", $font, $brushShadow, $textRect, $fmt)
$textRect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
$g.DrawString("M", $font, $brushFg,     $textRect, $fmt)

# ---- save PNG ----
if (-not (Test-Path (Split-Path $out))) { New-Item -ItemType Directory -Path (Split-Path $out) -Force | Out-Null }
$bmp.Save($outPng, [System.Drawing.Imaging.ImageFormat]::Png)

# ---- wrap PNG in ICO ----
$pngBytes = [System.IO.File]::ReadAllBytes($outPng)
$ms       = New-Object System.IO.MemoryStream
$w        = New-Object System.IO.BinaryWriter($ms)

# ICONDIR
$w.Write([UInt16]0)     # reserved
$w.Write([UInt16]1)     # type = 1 (ICO)
$w.Write([UInt16]1)     # count

# ICONDIRENTRY
$w.Write([byte]0)                       # width  (0 = 256)
$w.Write([byte]0)                       # height (0 = 256)
$w.Write([byte]0)                       # color count (0 = >=256)
$w.Write([byte]0)                       # reserved
$w.Write([UInt16]1)                     # planes
$w.Write([UInt16]32)                    # bit count
$w.Write([UInt32]$pngBytes.Length)      # image size
$w.Write([UInt32]22)                    # offset (6 + 16)

$w.Write($pngBytes)
[System.IO.File]::WriteAllBytes($out, $ms.ToArray())
Remove-Item $outPng -Force

$g.Dispose(); $bmp.Dispose()
$sizeKb = "{0:N1} KB" -f ((Get-Item $out).Length / 1KB)
Write-Host "OK: wrote $out ($sizeKb)" -ForegroundColor Green