# Draws app.ico from the emblem in Window.xaml. Only needed if the emblem changes.
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase, System.Xaml
$window = [Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText("$PSScriptRoot\Window.xaml"))
$emblem = $window.FindName('Emblem')
$emblem.Measure((New-Object Windows.Size 64, 64)); $emblem.Arrange((New-Object Windows.Rect 0, 0, 64, 64))
$sizes = 16, 24, 32, 48, 64, 256
$images = foreach ($size in $sizes) {
    $visual = New-Object Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $brush = New-Object Windows.Media.VisualBrush $emblem
    $dc.DrawRectangle($brush, $null, (New-Object Windows.Rect 0, 0, $size, $size))
    $dc.Close()
    $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $png = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = New-Object IO.MemoryStream; $png.Save($stream)
    , $stream.ToArray()
}
$file = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $file
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $edge = [byte]($sizes[$i] % 256)
    $w.Write($edge); $w.Write($edge); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $w.Write([byte[]]$image) }
[IO.File]::WriteAllBytes("$PSScriptRoot\app.ico", $file.ToArray())
"Wrote $PSScriptRoot\app.ico"
