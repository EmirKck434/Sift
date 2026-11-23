# Mevcut sidebar işaretinin çok boyutlu ICO karşılığı. Build tarafından çalıştırılmaz.
# Mevcut çıktının üzerine yazmaz; yalnızca repository içindeki yeni varlığı üretir.
Add-Type -AssemblyName System.Drawing
$repoRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$iconPath = [IO.Path]::GetFullPath((Join-Path $repoRoot 'Sift\Resources\Sift.ico'))
if (-not $iconPath.StartsWith($repoRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Çıktı repository dışında.' }
if (Test-Path -LiteralPath $iconPath) { throw 'Sift.ico zaten var; üzerine yazılmadı.' }
$sizes = @(16,20,24,32,40,48,64,128,256)
$images = [Collections.Generic.List[byte[]]]::new()
foreach ($size in $sizes) {
    $bitmap = [Drawing.Bitmap]::new($size,$size)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $brush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#211C1A'))
    $pen = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml('#D9946C'),1.6)
    $memory = [IO.MemoryStream]::new()
    try {
        $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.Clear([Drawing.Color]::Transparent)
        $graphics.ScaleTransform(($size / 24.0),($size / 24.0))
        $path.AddArc(0,0,8,8,180,90); $path.AddArc(16,0,8,8,270,90)
        $path.AddArc(16,16,8,8,0,90); $path.AddArc(0,16,8,8,90,90); $path.CloseFigure()
        $graphics.FillPath($brush,$path)
        $pen.LineJoin = [Drawing.Drawing2D.LineJoin]::Round
        $pen.StartCap = $pen.EndCap = [Drawing.Drawing2D.LineCap]::Round
        $graphics.DrawPolygon($pen,[Drawing.PointF[]]@([Drawing.PointF]::new(3,8),[Drawing.PointF]::new(12,3),[Drawing.PointF]::new(21,8),[Drawing.PointF]::new(12,13)))
        $graphics.DrawLines($pen,[Drawing.PointF[]]@([Drawing.PointF]::new(3,13),[Drawing.PointF]::new(12,18),[Drawing.PointF]::new(21,13)))
        $bitmap.Save($memory,[Drawing.Imaging.ImageFormat]::Png)
        $images.Add($memory.ToArray())
    } finally { $memory.Dispose(); $pen.Dispose(); $brush.Dispose(); $path.Dispose(); $graphics.Dispose(); $bitmap.Dispose() }
}
$file = [IO.FileStream]::new($iconPath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
$writer = [IO.BinaryWriter]::new($file)
try {
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i=0; $i -lt $sizes.Count; $i++) {
        $dimension = if ($sizes[$i] -eq 256) { 0 } else { $sizes[$i] }
        $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
        $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($bytes in $images) { $writer.Write([byte[]]$bytes) }
    $writer.Flush(); $file.Flush($true)
} finally { $writer.Dispose(); $file.Dispose() }
