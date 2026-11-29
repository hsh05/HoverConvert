# Regenerates src/HoverConvert/Assets/HoverConvert.ico (multi-size, PNG-compressed entries).
# Usage: powershell -ExecutionPolicy Bypass -File tools/make-icon.ps1
Add-Type -AssemblyName System.Drawing

$out = Join-Path $PSScriptRoot "..\src\HoverConvert\Assets\HoverConvert.ico"
$sizes = 16, 24, 32, 48, 64, 128, 256

function New-IconPng([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)

    # Rounded-square background with a diagonal gradient
    $r = [single]($s * 0.22)
    $rect = New-Object System.Drawing.RectangleF 0, 0, ($s - 1), ($s - 1)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($rect.X, $rect.Y, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($rect.Right - 2 * $r, $rect.Y, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($rect.Right - 2 * $r, $rect.Bottom - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect,
        ([System.Drawing.Color]::FromArgb(255, 0, 120, 215)),
        ([System.Drawing.Color]::FromArgb(255, 124, 77, 255)), 45.0
    $g.FillPath($brush, $path)

    # Two circular arrows ("convert")
    $w = [single][Math]::Max(1.5, $s * 0.09)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $w
    $pen.StartCap = 'Round'
    $pen.EndCap = 'Round'
    $m = $s * 0.27
    $d = $s - 2 * $m
    $g.DrawArc($pen, $m, $m, $d, $d, 200, 130)
    $g.DrawArc($pen, $m, $m, $d, $d, 20, 130)

    # Arrow heads at the end of each arc
    $cx = $s / 2; $cy = $s / 2; $rad = $d / 2
    foreach ($endDeg in 330, 150) {
        $a = $endDeg * [Math]::PI / 180
        $px = $cx + $rad * [Math]::Cos($a); $py = $cy + $rad * [Math]::Sin($a)
        # tangent direction (clockwise)
        $tx = -[Math]::Sin($a); $ty = [Math]::Cos($a)
        $nx = [Math]::Cos($a); $ny = [Math]::Sin($a)
        $h = $s * 0.13
        $tip = New-Object System.Drawing.PointF ([single]($px + $tx * $h * 0.9)), ([single]($py + $ty * $h * 0.9))
        $l = New-Object System.Drawing.PointF ([single]($px + $nx * $h * 0.8)), ([single]($py + $ny * $h * 0.8))
        $rr = New-Object System.Drawing.PointF ([single]($px - $nx * $h * 0.8)), ([single]($py - $ny * $h * 0.8))
        $g.FillPolygon([System.Drawing.Brushes]::White, [System.Drawing.PointF[]]@($tip, $l, $rr))
    }
    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$images = foreach ($s in $sizes) { , (New-IconPng $s) }

$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $data = $images[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length); $bw.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($data in $images) { $bw.Write($data) }
$bw.Close()
Write-Host "Wrote $out"
