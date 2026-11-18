param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\src\CodexStatusbar\Assets')
)

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

function New-TrayBitmap([int]$Size) {
    $sample = 4
    $bmp = [Drawing.Bitmap]::new($Size * $sample, $Size * $sample, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([Drawing.Color]::Transparent)
    $scale = [float]($Size * $sample / 20.0)
    $g.ScaleTransform($scale, $scale)

    # Keep the pulse bold and the corners transparent at tray sizes as well as in Explorer.
    $tile = [Drawing.Drawing2D.GraphicsPath]::new()
    $tile.AddArc(1, 1, 10, 10, 180, 90)
    $tile.AddArc(9, 1, 10, 10, 270, 90)
    $tile.AddArc(9, 9, 10, 10, 0, 90)
    $tile.AddArc(1, 9, 10, 10, 90, 90)
    $tile.CloseFigure()
    $fill = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.RectangleF]::new(1, 1, 18, 18),
        [Drawing.Color]::FromArgb(108, 87, 233),
        [Drawing.Color]::FromArgb(69, 48, 172),
        [Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal
    )
    $g.FillPath($fill, $tile)
    $fill.Dispose()
    $tile.Dispose()

    $pulse = [Drawing.Pen]::new([Drawing.Color]::White, 1.95)
    $pulse.StartCap = [Drawing.Drawing2D.LineCap]::Round
    $pulse.EndCap = [Drawing.Drawing2D.LineCap]::Round
    $pulse.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
    $g.DrawLines($pulse, [Drawing.PointF[]]@(
        [Drawing.PointF]::new(4.3, 10.5)
        [Drawing.PointF]::new(6.6, 10.5)
        [Drawing.PointF]::new(8.5, 6.4)
        [Drawing.PointF]::new(11.0, 13.5)
        [Drawing.PointF]::new(13.1, 9.5)
        [Drawing.PointF]::new(15.7, 9.5)
    ))
    $pulse.Dispose()
    $g.Dispose()
    $small = [Drawing.Bitmap]::new($Size, $Size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $gs = [Drawing.Graphics]::FromImage($small)
    $gs.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::HighQuality
    $gs.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $gs.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $gs.DrawImage($bmp, 0, 0, $Size, $Size)
    $gs.Dispose(); $bmp.Dispose()
    return $small
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$previewSizes = @(16, 20, 24, 32, 48, 64)
$centers = @(36, 100, 164, 230, 308, 396)
$pngBytes = @()
$preview = [Drawing.Bitmap]::new(448, 174, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
$pg = [Drawing.Graphics]::FromImage($preview)
$pg.Clear([Drawing.Color]::FromArgb(243, 243, 246))
$dark = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(32, 33, 39))
$pg.FillRectangle($dark, 0, 76, 448, 76)
$font = [Drawing.Font]::new('Segoe UI', 9)
$alignment = [Drawing.StringFormat]::new()
$alignment.Alignment = [Drawing.StringAlignment]::Center
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $bmp = New-TrayBitmap $sizes[$i]
    $ms = [IO.MemoryStream]::new()
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $pngBytes += ,$ms.ToArray()
    $previewIndex = [Array]::IndexOf($previewSizes, $sizes[$i])
    if ($previewIndex -ge 0) {
        $center = $centers[$previewIndex]
        $px = $center - $bmp.Width / 2
        $pg.DrawImageUnscaled($bmp, $px, (38 - $bmp.Height / 2))
        $pg.DrawImageUnscaled($bmp, $px, (114 - $bmp.Height / 2))
        $pg.DrawString("$($sizes[$i]) px", $font, $dark, [Drawing.PointF]::new($center, 155), $alignment)
    }
    $bmp.Dispose(); $ms.Dispose()
}
$preview.Save((Join-Path $OutputDirectory 'CodexStatusbar-preview.png'), [Drawing.Imaging.ImageFormat]::Png)
$pg.Dispose(); $preview.Dispose(); $font.Dispose(); $dark.Dispose(); $alignment.Dispose()

# ICO directory with PNG-compressed frames for native taskbar and Explorer sizes.
$icoPath = Join-Path $OutputDirectory 'CodexStatusbar.ico'
$fs = [IO.File]::Create($icoPath)
$bw = [IO.BinaryWriter]::new($fs)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -eq 256) { 0 } else { [byte]$sizes[$i] }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$pngBytes[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $pngBytes[$i].Length
}
foreach ($frame in $pngBytes) { $bw.Write($frame) }
$bw.Dispose(); $fs.Dispose()
Write-Output "Generated $icoPath and preview PNG"
