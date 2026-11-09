$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
$assets = Join-Path $PSScriptRoot '..\src\Sol.Visual\Assets'
[xml]$svg = Get-Content -LiteralPath (Join-Path $assets 'sol.svg') -Raw
$drawing = [System.Windows.Media.DrawingGroup]::new()
$context = $drawing.Open()
foreach ($path in $svg.svg.path) {
    if ($path.fill.StartsWith('url')) {
        $id = $path.fill.Substring(5).TrimEnd(')')
        $definition = $svg.svg.defs.linearGradient | Where-Object { $_.id -eq $id }
        $brush = [System.Windows.Media.LinearGradientBrush]::new()
        $brush.StartPoint = [System.Windows.Point]::new([double]$definition.x1, [double]$definition.y1)
        $brush.EndPoint = [System.Windows.Point]::new([double]$definition.x2, [double]$definition.y2)
        foreach ($stop in $definition.stop) {
            $brush.GradientStops.Add([System.Windows.Media.GradientStop]::new([System.Windows.Media.ColorConverter]::ConvertFromString($stop.'stop-color'), [double]$stop.offset))
        }
    } else { $brush = [System.Windows.Media.BrushConverter]::new().ConvertFromString($path.fill) }
    $context.DrawGeometry($brush, $null, [System.Windows.Media.Geometry]::Parse($path.d))
}
$context.Close()
$visual = [System.Windows.Media.DrawingVisual]::new()
$context = $visual.RenderOpen();$context.DrawDrawing($drawing);$context.Close()
$images = @()
foreach ($size in @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)) {
    $bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($size, $size, 96 * $size / 256, 96 * $size / 256, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [System.IO.MemoryStream]::new();$encoder.Save($stream)
    $images += @{ Size = $size; Bytes = $stream.ToArray() };$stream.Dispose()
    if ($size -eq 256) { [System.IO.File]::WriteAllBytes((Join-Path $assets 'sol.png'), $images[-1].Bytes) }
}
$stream = [System.IO.File]::Create((Join-Path $assets 'sol.ico'))
$writer = [System.IO.BinaryWriter]::new($stream)
try {
    $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$images.Count)
    $offset = 6 + 16 * $images.Count
    foreach ($image in $images) {
        $edge = if ($image.Size -eq 256) { 0 } else { $image.Size }
        $writer.Write([byte]$edge);$writer.Write([byte]$edge);$writer.Write([byte]0);$writer.Write([byte]0)
        $writer.Write([uint16]1);$writer.Write([uint16]32);$writer.Write([uint32]$image.Bytes.Length);$writer.Write([uint32]$offset)
        $offset += $image.Bytes.Length
    }
    foreach ($image in $images) { $writer.Write([byte[]]$image.Bytes) }
} finally { $writer.Dispose() }
Write-Host 'Generated sol.png and sol.ico from sol.svg (16-256 px).'
