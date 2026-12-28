# Draws app.ico: the round sign of a recorder with sound inside it. ASCII only. Run again only when the drawing changes.
param([string]$To = (Join-Path $PSScriptRoot 'app.ico'), [string]$Preview)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

function Get-Frame([int]$n) {
    # small sizes get a bolder drawing, so that it stays clear
    $small = $n -le 24
    $plate = 'M 8,8 L 198,8 248,58 248,248 58,248 8,198 Z'
    # the round sign of a recorder, with sound inside it
    $r = if ($small) { 88 } else { 82 }
    $bars = if ($small) { @(82, 44, 20), @(116, 108, 24), @(154, 44, 20) } else { @(74, 34, 14), @(97, 72, 14), @(120, 112, 16), @(145, 72, 14), @(168, 34, 14) }
    $v = New-Object Windows.Media.DrawingVisual
    $d = $v.RenderOpen()
    $d.PushTransform((New-Object Windows.Media.ScaleTransform ($n / 256), ($n / 256)))
    $ink = New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString('#1C0307'))
    $rec = New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString('#FF4053'))
    $d.DrawGeometry($rec, $null, [Windows.Media.Geometry]::Parse($plate))
    $d.DrawEllipse($ink, $null, (New-Object Windows.Point 128, 128), $r, $r)
    foreach ($b in $bars) { $d.DrawRectangle($rec, $null, (New-Object Windows.Rect $b[0], (128 - $b[1] / 2), $b[2], $b[1])) }
    $d.Close()
    $b = New-Object Windows.Media.Imaging.RenderTargetBitmap $n, $n, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $b.Render($v)
    , $b
}

function Get-Png($b) {
    $e = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
    $m = New-Object IO.MemoryStream
    $e.Save($m)
    , $m.ToArray()
}

# 32-bit picture, upside down, followed by an empty mask: what every part of Windows can read
function Get-Bmp($b) {
    $n = $b.PixelWidth
    $c = New-Object Windows.Media.Imaging.FormatConvertedBitmap $b, ([Windows.Media.PixelFormats]::Bgra32), $null, 0
    $px = New-Object byte[] ($n * $n * 4)
    $c.CopyPixels($px, $n * 4, 0)
    $m = New-Object IO.MemoryStream
    $w = New-Object IO.BinaryWriter $m
    $w.Write([int]40); $w.Write([int]$n); $w.Write([int]($n * 2)); $w.Write([int16]1); $w.Write([int16]32)
    1..6 | ForEach-Object { $w.Write([int]0) }
    for ($y = $n - 1; $y -ge 0; $y--) { $w.Write($px, $y * $n * 4, $n * 4) }
    $w.Write((New-Object byte[] ([int]([math]::Ceiling($n / 32) * 4) * $n)))
    , $m.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$parts = @{}
foreach ($n in $sizes) { $f = Get-Frame $n; $parts[$n] = if ($n -eq 256) { Get-Png $f } else { Get-Bmp $f } }
$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $out
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$at = 6 + 16 * $sizes.Count
foreach ($n in $sizes) {
    $w.Write([byte]($n % 256)); $w.Write([byte]($n % 256)); $w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$parts[$n].Length); $w.Write([int]$at)
    $at += $parts[$n].Length
}
foreach ($n in $sizes) { $w.Write([byte[]]$parts[$n]) }
[IO.File]::WriteAllBytes($To, $out.ToArray())
if ($Preview) { [IO.File]::WriteAllBytes($Preview, (Get-Png (Get-Frame 256))); [IO.File]::WriteAllBytes("$Preview.16.png", (Get-Png (Get-Frame 16))) }
"drew $To"
