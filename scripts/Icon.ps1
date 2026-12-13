$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase
function New-FrameIcon([int]$size) {
    $visual = New-Object Windows.Media.DrawingVisual
    $ctx = $visual.RenderOpen()
    $ctx.PushTransform([Windows.Media.ScaleTransform]::new($size/64.0,$size/64.0))
    $bg = [Windows.Media.LinearGradientBrush]::new([Windows.Media.Color]::FromRgb(60,60,60),[Windows.Media.Color]::FromRgb(18,18,18),90)
    $ctx.DrawRoundedRectangle($bg,[Windows.Media.Pen]::new([Windows.Media.Brushes]::Gray,1),[Windows.Rect]::new(1,1,62,62),15,15)
    $p = [Windows.Media.Pen]::new([Windows.Media.Brushes]::White,3.6)
    $p.StartLineCap='Round'
    $p.EndLineCap='Round'
    $p.LineJoin='Round'
    $corners='M13 24 V18 Q13 13 18 13 H24 M40 13 H46 Q51 13 51 18 V24 M51 40 V46 Q51 51 46 51 H40 M24 51 H18 Q13 51 13 46 V40'
    $ctx.DrawGeometry($null,$p,[Windows.Media.Geometry]::Parse($corners))
    $ctx.DrawGeometry([Windows.Media.Brushes]::White,$null,[Windows.Media.Geometry]::Parse('M27 23 Q25 22 25 25 V39 Q25 42 27 41 L41 33 Q43 32 41 31 Z'))
    $ctx.Pop()
    $ctx.Close()
    $img = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $img.Render($visual)
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($img))
    $buf = [IO.MemoryStream]::new()
    $png.Save($buf)
    return ,$buf.ToArray()
}
$sizes = @(16,24,32,48,64,128,256)
$all = @()
$dest = Join-Path (Split-Path $PSScriptRoot -Parent) 'src\cover.ico'
$writer = [IO.BinaryWriter]::new([IO.File]::Create($dest))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16*$sizes.Count
    foreach ($size in $sizes) {
        $bytes = New-FrameIcon $size
        $all += ,$bytes
        $writer.Write([byte]($size%256))
        $writer.Write([byte]($size%256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$bytes.Length)
        $writer.Write([int]$offset)
        $offset += $bytes.Length
    }
    foreach ($bytes in $all) { $writer.Write([byte[]]$bytes) }
} finally { $writer.Dispose() }
