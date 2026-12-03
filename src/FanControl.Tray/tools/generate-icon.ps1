# Generates app.ico for the tray application.
# Kept in the repo so the icon is reproducible and tweakable instead of being an
# opaque binary: a fan glyph in the UI accent colour, drawn at every tray size.
#
#   powershell -ExecutionPolicy Bypass -File generate-icon.ps1
Add-Type -AssemblyName System.Drawing

$accent = [System.Drawing.Color]::FromArgb(255, 77, 171, 247)
$holeColor = [System.Drawing.Color]::FromArgb(255, 18, 21, 26)

function New-FanBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    # Everything below is authored against a 256 px canvas and scaled with $k.
    $k = $size / 256.0
    $cx = $size / 2.0
    $cy = $size / 2.0

    # Three blades: the classic fan silhouette. Four blades read as an "X" at 16 px.
    for ($i = 0; $i -lt 3; $i++) {
        $rad = (90 + $i * 120) * [math]::PI / 180
        $pen = New-Object System.Drawing.Pen($accent, [single](30 * $k))
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $x1 = $cx + [math]::Cos($rad) * (34 * $k)
        $y1 = $cy + [math]::Sin($rad) * (34 * $k)
        $x2 = $cx + [math]::Cos($rad) * (112 * $k)
        $y2 = $cy + [math]::Sin($rad) * (112 * $k)
        $g.DrawLine($pen, [single]$x1, [single]$y1, [single]$x2, [single]$y2)
        $pen.Dispose()
    }

    # Hub with a punched-out centre.
    $hubBrush = New-Object System.Drawing.SolidBrush($accent)
    $g.FillEllipse($hubBrush, [single]($cx - 26 * $k), [single]($cy - 26 * $k), [single](52 * $k), [single](52 * $k))
    $hubBrush.Dispose()

    $hole = New-Object System.Drawing.SolidBrush($holeColor)
    $g.FillEllipse($hole, [single]($cx - 10 * $k), [single]($cy - 10 * $k), [single](20 * $k), [single](20 * $k))
    $hole.Dispose()

    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = @()

foreach ($size in $sizes) {
    $bmp = New-FanBitmap $size
    $stream = New-Object System.IO.MemoryStream
    $bmp.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $frames += , @($size, $stream.ToArray())
    if ($size -eq 128) {
        $bmp.Save((Join-Path $PSScriptRoot 'icon-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    $bmp.Dispose()
    $stream.Dispose()
}

$output = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($output)

$writer.Write([uint16]0)                 # reserved
$writer.Write([uint16]1)                 # type: icon
$writer.Write([uint16]$frames.Count)

$offset = 6 + 16 * $frames.Count
foreach ($frame in $frames) {
    $size = $frame[0]
    $data = $frame[1]
    $dim = if ($size -ge 256) { 0 } else { $size }
    $writer.Write([byte]$dim)            # width  (0 means 256)
    $writer.Write([byte]$dim)            # height
    $writer.Write([byte]0)               # palette colours
    $writer.Write([byte]0)               # reserved
    $writer.Write([uint16]1)             # colour planes
    $writer.Write([uint16]32)            # bits per pixel
    $writer.Write([uint32]$data.Length)
    $writer.Write([uint32]$offset)
    $offset += $data.Length
}

foreach ($frame in $frames) { $writer.Write($frame[1]) }
$writer.Flush()

$target = Join-Path (Split-Path $PSScriptRoot -Parent) 'app.ico'
[System.IO.File]::WriteAllBytes($target, $output.ToArray())
$writer.Dispose()
$output.Dispose()

Write-Output ("written: {0} ({1} bytes, {2} frames)" -f $target, (Get-Item $target).Length, $frames.Count)
