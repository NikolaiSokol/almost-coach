# Render the Windows icon from the unchanged, polygonal snail master.
using namespace System.Drawing
using namespace System.Drawing.Drawing2D
using namespace System.Drawing.Imaging

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$art = ([xml](Get-Content -Raw -LiteralPath "$PSScriptRoot/snail.svg")).svg.path
if ($art.d -notmatch '^M[\d., L]+Z$') { throw 'Expected a single closed polygon.' }
[PointF[]]$points = foreach ($pair in [regex]::Matches($art.d,'[\d.]+,[\d.]+')) {
    $x, $y = $pair.Value.Split(',')
    [PointF]::new([float]$x, [float]$y)
}
$snail = [GraphicsPath]::new()
$snail.AddPolygon($points)
$tile = [GraphicsPath]::new()
$tile.AddArc(0,0,432,432,180,90)
$tile.AddArc(592,0,432,432,270,90)
$tile.AddArc(592,592,432,432,0,90)
$tile.AddArc(0,592,432,432,90,90)
$tile.CloseFigure()
$lime = [SolidBrush]::new([ColorTranslator]::FromHtml($art.fill))
$ink = [SolidBrush]::new([ColorTranslator]::FromHtml('#141619'))

function New-IconFrame([int]$size, [float]$angle) {
    $path = $snail.Clone()
    $transform = [Matrix]::new()
    $transform.Rotate($angle)
    $path.Transform($transform)
    $bounds = $path.GetBounds()
    $scale = 808 / [Math]::Max($bounds.Width,$bounds.Height)
    $transform.Reset()
    $transform.Translate(512,512)
    $transform.Scale($scale,$scale)
    $transform.Translate(-$bounds.X-$bounds.Width/2,-$bounds.Y-$bounds.Height/2)
    $path.Transform($transform)
    $stroke = [Pen]::new($ink, $(if ($size -le 16) { 30 } elseif ($size -le 24) { 19 } elseif ($size -le 32) { 12 } else { 0 }))
    $stroke.LineJoin = [LineJoin]::Round
    $large = [Bitmap]::new(1024,1024)
    $g = [Graphics]::FromImage($large)
    $g.SmoothingMode = [SmoothingMode]::AntiAlias
    $g.FillPath($lime,$tile)
    $g.FillPath($ink,$path)
    if ($stroke.Width -gt 0) { $g.DrawPath($stroke,$path) }
    $g.Dispose()
    $frame = [Bitmap]::new($size,$size)
    $g = [Graphics]::FromImage($frame)
    $g.InterpolationMode = [InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [PixelOffsetMode]::Half
    $g.DrawImage($large,0,0,$size,$size)
    $g.Dispose()
    $large.Dispose()
    $path.Dispose()
    $transform.Dispose()
    $stroke.Dispose()
    return $frame
}

$sizes = 16,20,24,28,32,40,48,64,96,128,256
$frames = foreach ($size in $sizes) {
    $bitmap = New-IconFrame $size -32
    $stream = [IO.MemoryStream]::new()
    $bitmap.Save($stream,[ImageFormat]::Png)
    [pscustomobject]@{ Size = $size % 256; Bytes = $stream.ToArray() }
    $bitmap.Dispose()
    $stream.Dispose()
}
$writer = [IO.BinaryWriter]::new([IO.File]::Create("$PSScriptRoot/app.ico"))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $writer.Write([byte[]]@($frame.Size,$frame.Size,0,0))
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$frame.Bytes.Length)
        $writer.Write([int]$offset)
        $offset += $frame.Bytes.Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Bytes) }
} finally { $writer.Dispose() }
$snail.Dispose()
$tile.Dispose()
$lime.Dispose()
$ink.Dispose()
