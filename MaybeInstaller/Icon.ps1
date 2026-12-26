# Generate the Windows application icon from the same geometry as the title bar.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase
$blocks = @()
foreach($size in 16,20,24,32,40,48,64,96,128,256) {
    $target = [Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $drawing = [Windows.Media.DrawingVisual]::new()
    $pen = $drawing.RenderOpen()
    $pen.PushTransform([Windows.Media.ScaleTransform]::new($size/32,$size/32))
    $pen.DrawGeometry([Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(0,120,212)), $null,
        [Windows.Media.Geometry]::Parse("M1,9 L9,4 16,9 23,4 31,9 31,24 24,28 24,14 16,19 8,14 8,28 1,24 Z"))
    $pen.DrawGeometry([Windows.Media.SolidColorBrush]::new([Windows.Media.Color]::FromRgb(71,181,248)), $null,
        [Windows.Media.Geometry]::Parse("M11,19 L16,22 21,19 21,26 16,29 11,26 Z"))
    $pen.Pop()
    $pen.Close()
    $target.Render($drawing)
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($target))
    $stream = [IO.MemoryStream]::new()
    $png.Save($stream)
    $blocks += @{Size=$size; Data=$stream.ToArray()}
    $stream.Dispose()
}
$writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'brand.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$blocks.Count)
    $offset=6+16*$blocks.Count
    foreach($block in $blocks) {
        $writer.Write([byte]($block.Size%256))
        $writer.Write([byte]($block.Size%256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$block.Data.Length)
        $writer.Write([int]$offset)
        $offset += $block.Data.Length
    }
    foreach($block in $blocks) { $writer.Write([byte[]]$block.Data) }
} finally { $writer.Dispose() }
