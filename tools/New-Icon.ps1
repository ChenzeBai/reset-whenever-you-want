param([Parameter(Mandatory = $true)][string]$OutputPath)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

# Draw in a 16-unit square at four times the target resolution.
function New-ClockFrame([int]$Size) {
    $large = [Drawing.Bitmap]::new(4 * $Size, 4 * $Size)
    $canvas = [Drawing.Graphics]::FromImage($large)
    $box = [Drawing.Drawing2D.GraphicsPath]::new()
    $teal = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#0D7368'))
    $mint = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#90F8CC'))
    $line = [Drawing.Pen]::new([Drawing.Color]::White, 1.35)
    $frame = [Drawing.Bitmap]::new($Size, $Size)
    $scale = [Drawing.Graphics]::FromImage($frame)
    $png = [IO.MemoryStream]::new()
    try {
        $canvas.SmoothingMode = 'AntiAlias'
        $canvas.PixelOffsetMode = 'Half'
        $canvas.ScaleTransform($Size / 4.0, $Size / 4.0)
        $box.AddArc(0, 0, 8, 8, 180, 90)
        $box.AddArc(8, 0, 8, 8, 270, 90)
        $box.AddArc(8, 8, 8, 8, 0, 90)
        $box.AddArc(0, 8, 8, 8, 90, 90)
        $box.CloseFigure()
        $canvas.FillPath($teal, $box)

        # A mint marker at 1:30 and hands set to 05:00.
        $line.StartCap = $line.EndCap = 'Round'
        $line.LineJoin = 'Round'
        $canvas.DrawArc($line, 2.9, 2.9, 10.2, 10.2, 342, 306)
        $canvas.FillEllipse($mint, 10.5, 3.3, 2.2, 2.2)
        $canvas.DrawLines($line, [Drawing.PointF[]]@(
            [Drawing.PointF]::new(8, 5)
            [Drawing.PointF]::new(8, 8)
            [Drawing.PointF]::new(9.25, 10.17)
        ))
        $scale.InterpolationMode = 'HighQualityBicubic'
        $scale.PixelOffsetMode = 'Half'
        $scale.DrawImage($large, 0, 0, $Size, $Size)
        $frame.Save($png, [Drawing.Imaging.ImageFormat]::Png)
        return ,$png.ToArray()
    } finally {
        foreach ($item in $png, $scale, $frame, $line, $mint, $teal, $box, $canvas, $large) {
            $item.Dispose()
        }
    }
}

$sizes = 16, 32, 48, 256
$frames = foreach ($size in $sizes) { New-ClockFrame $size }
$path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
$writer = [IO.BinaryWriter]::new([IO.File]::Create($path))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        # A zero width or height represents 256 in an ICO directory.
        $side = $sizes[$i] % 256
        $writer.Write([byte[]]@($side, $side, 0, 0))
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($bytes in $frames) { $writer.Write([byte[]]$bytes) }
} finally {
    $writer.Dispose()
}
