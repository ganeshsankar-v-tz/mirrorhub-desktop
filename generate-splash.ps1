# Generates MirrorHub.App/Resources/splash.png — the WPF startup splash image.
#
# Windows displays this PNG via <SplashScreen> the instant the process starts
# (before the CLR is even loaded) and auto-fades it once the first WPF window
# is rendered. Keeping it a static PNG means no code path can slow the launch.
#
# Usage (from MirrorHub folder):
#   powershell -ExecutionPolicy Bypass -File .\generate-splash.ps1

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$out       = Join-Path $scriptDir "MirrorHub.App\Resources\splash.png"

$w = 480
$h = 300

# ---- canvas ----
$bmp = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g   = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode     = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit
$g.Clear([System.Drawing.Color]::Transparent)

# ---- rounded card background (matches theme: Bg0/Bg1 palette) ----
$radius = 22
$rect   = New-Object System.Drawing.Rectangle 0, 0, $w, $h
$card   = New-Object System.Drawing.Drawing2D.GraphicsPath
$card.AddArc($rect.X,                 $rect.Y,                  $radius*2, $radius*2, 180, 90) | Out-Null
$card.AddArc($rect.Right - $radius*2, $rect.Y,                  $radius*2, $radius*2, 270, 90) | Out-Null
$card.AddArc($rect.Right - $radius*2, $rect.Bottom - $radius*2, $radius*2, $radius*2,   0, 90) | Out-Null
$card.AddArc($rect.X,                 $rect.Bottom - $radius*2, $radius*2, $radius*2,  90, 90) | Out-Null
$card.CloseFigure()

$bgTop = [System.Drawing.Color]::FromArgb(255, 15, 20, 28)     # #0F141C
$bgBot = [System.Drawing.Color]::FromArgb(255, 11, 14, 19)     # #0B0E13
$bgGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    (New-Object System.Drawing.PointF 0, 0),
    (New-Object System.Drawing.PointF 0, $h),
    $bgTop, $bgBot)
$g.FillPath($bgGrad, $card)

# Thin border to lift it from any host background
$borderPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 34, 42, 55)), 1
$g.DrawPath($borderPen, $card)

# ---- accent bar along the top ----
$accent = [System.Drawing.Color]::FromArgb(255, 76, 141, 255)   # #4C8DFF
$accentBar = New-Object System.Drawing.Rectangle 0, 0, $w, 3
$oldClip = $g.Clip
$g.SetClip($card)
$g.FillRectangle((New-Object System.Drawing.SolidBrush $accent), $accentBar)
$g.Clip = $oldClip

# ---- app icon: rounded blue square with white "M" (mirrors generate-icon.ps1) ----
$iconSize = 96
$iconX    = 44
$iconY    = ($h - $iconSize) / 2
$iconRect = New-Object System.Drawing.Rectangle $iconX, $iconY, $iconSize, $iconSize
$iconR    = 22
$iconPath = New-Object System.Drawing.Drawing2D.GraphicsPath
$iconPath.AddArc($iconRect.X,                       $iconRect.Y,                        $iconR*2, $iconR*2, 180, 90) | Out-Null
$iconPath.AddArc($iconRect.Right - $iconR*2,        $iconRect.Y,                        $iconR*2, $iconR*2, 270, 90) | Out-Null
$iconPath.AddArc($iconRect.Right - $iconR*2,        $iconRect.Bottom - $iconR*2,        $iconR*2, $iconR*2,   0, 90) | Out-Null
$iconPath.AddArc($iconRect.X,                       $iconRect.Bottom - $iconR*2,        $iconR*2, $iconR*2,  90, 90) | Out-Null
$iconPath.CloseFigure()

$iconTop = [System.Drawing.Color]::FromArgb(255, 76, 141, 255)   # #4C8DFF
$iconBot = [System.Drawing.Color]::FromArgb(255, 58, 121, 230)   # #3A79E6
$iconGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    (New-Object System.Drawing.PointF $iconRect.X, $iconRect.Y),
    (New-Object System.Drawing.PointF $iconRect.X, $iconRect.Bottom),
    $iconTop, $iconBot)
$g.FillPath($iconGrad, $iconPath)

# subtle top highlight on the icon
$hi = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    (New-Object System.Drawing.PointF $iconRect.X, $iconRect.Y),
    (New-Object System.Drawing.PointF $iconRect.X, ($iconRect.Y + $iconSize/2)),
    [System.Drawing.Color]::FromArgb(60, 255, 255, 255),
    [System.Drawing.Color]::FromArgb(0,  255, 255, 255))
$g.FillPath($hi, $iconPath)

# "M" letter on the icon
$mFont = New-Object System.Drawing.Font("Segoe UI", 56, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
$fmt   = New-Object System.Drawing.StringFormat
$fmt.Alignment     = [System.Drawing.StringAlignment]::Center
$fmt.LineAlignment = [System.Drawing.StringAlignment]::Center

$mRect = New-Object System.Drawing.RectangleF $iconRect.X, $iconRect.Y, $iconSize, $iconSize
$g.DrawString("M", $mFont, (New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)), $mRect, $fmt)

# ---- title + tagline ----
$textX = $iconRect.Right + 26
$titleFont = New-Object System.Drawing.Font("Segoe UI", 34, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
$tagFont   = New-Object System.Drawing.Font("Segoe UI", 14, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$fgWhite   = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 235, 240, 250))  # near-white
$fgMuted   = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 140, 152, 172))  # muted

$titleRect = New-Object System.Drawing.RectangleF $textX, ($iconRect.Y + 12), ($w - $textX - 20), 46
$g.DrawString("MirrorHub", $titleFont, $fgWhite, $titleRect)

$tagRect = New-Object System.Drawing.RectangleF $textX, ($iconRect.Y + 58), ($w - $textX - 20), 22
$g.DrawString("Multi-device Android mirror", $tagFont, $fgMuted, $tagRect)

# small "Loading…" line
$loadFont = New-Object System.Drawing.Font("Segoe UI", 11, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$loadRect = New-Object System.Drawing.RectangleF $textX, ($iconRect.Bottom - 22), 200, 18
$g.DrawString("Loading" + [char]0x2026, $loadFont, $fgMuted, $loadRect)

# ---- save ----
if (-not (Test-Path (Split-Path $out))) { New-Item -ItemType Directory -Path (Split-Path $out) -Force | Out-Null }
$bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)

$g.Dispose(); $bmp.Dispose()

$sizeKb = "{0:N1} KB" -f ((Get-Item $out).Length / 1KB)
Write-Host "OK: wrote $out ($sizeKb)" -ForegroundColor Green
