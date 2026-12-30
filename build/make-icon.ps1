# Draws the BeharDB app icon (design/project/assets/Logos/behardb-icon.svg) at the
# sizes each system needs: src/BeharDB.App/Assets/behardb.ico for Windows,
# build/icons/behardb.png for Linux and build/icons/behardb.icns for macOS.
# Run from anywhere:  powershell -File build/make-icon.ps1
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $root 'src/BeharDB.App/Assets/behardb.ico'

# The petal of the mark, as cubic Bezier points around the origin (see the SVG path).
$petal = @(0,-10, -5,-14, -13,-21, -13,-30, -13,-38, -7.5,-43, 0,-43, 7.5,-43, 13,-38, 13,-30, 13,-21, 5,-14, 0,-10)

function New-IconPng([int]$size) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $unit = $size / 96.0

    # Tile: 96 x 96 with corner radius 21.
    $r = 21 * $unit; $d = 2 * $r
    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tile.AddArc(0, 0, $d, $d, 180, 90)
    $tile.AddArc($size - $d, 0, $d, $d, 270, 90)
    $tile.AddArc($size - $d, $size - $d, $d, $d, 0, 90)
    $tile.AddArc(0, $size - $d, $d, $d, 90, 90)
    $tile.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#231E22'))), $tile)

    # Mark: centred at (48, 49), scaled 0.82. Small sizes get a slightly larger mark to stay legible.
    $scale = if ($size -le 24) { 0.95 } else { 0.82 }
    foreach ($angle in 72, 144, 216, 288, 0) {
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $points = for ($i = 0; $i -lt $petal.Count; $i += 2) { New-Object System.Drawing.PointF ([single]$petal[$i]), ([single]$petal[$i + 1]) }
        $path.AddBeziers([System.Drawing.PointF[]]$points)
        $path.CloseFigure()
        $m = New-Object System.Drawing.Drawing2D.Matrix
        $m.Translate(48 * $unit, 49 * $unit)
        $m.Scale($scale * $unit, $scale * $unit)
        $m.Rotate($angle)
        $path.Transform($m)
        $colour = if ($angle -eq 0) { '#E88BA6' } else { '#F3ECEE' }
        $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml($colour))), $path)
    }
    $c = 5.5 * $scale * $unit
    $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#E3B95C'))), 48 * $unit - $c, 49 * $unit - $c, 2 * $c, 2 * $c)
    $g.Dispose()

    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    , $stream.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 256
$images = $sizes | ForEach-Object { , (New-IconPng $_) }

# ICO container: header, one 16-byte entry per image, then the PNG data.
$out = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $out
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
    $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write($image) }
$writer.Flush()
[System.IO.File]::WriteAllBytes($target, $out.ToArray())
"Wrote $target ($($out.Length) bytes, sizes: $($sizes -join ', '))"

# Linux: one large PNG. macOS: an ICNS container of PNG images, each entry a type code and a big-endian length.
$icons = Join-Path $root 'build/icons'
New-Item -ItemType Directory -Force $icons | Out-Null
[System.IO.File]::WriteAllBytes((Join-Path $icons 'behardb.png'), (New-IconPng 512))

function Write-BigEndian([System.IO.BinaryWriter]$w, [uint32]$value) {
    $bytes = [BitConverter]::GetBytes($value); [Array]::Reverse($bytes); $w.Write($bytes)
}
$entries = [ordered]@{ ic11 = 32; ic12 = 64; ic07 = 128; ic13 = 256; ic08 = 256; ic14 = 512; ic09 = 512; ic10 = 1024 }
$cache = @{}
$body = New-Object System.IO.MemoryStream
$bodyWriter = New-Object System.IO.BinaryWriter $body
foreach ($type in $entries.Keys) {
    $size = $entries[$type]
    if (-not $cache.ContainsKey($size)) { $cache[$size] = New-IconPng $size }
    $bodyWriter.Write([System.Text.Encoding]::ASCII.GetBytes($type))
    Write-BigEndian $bodyWriter (8 + $cache[$size].Length)
    $bodyWriter.Write($cache[$size])
}
$bodyWriter.Flush()
$icns = New-Object System.IO.MemoryStream
$icnsWriter = New-Object System.IO.BinaryWriter $icns
$icnsWriter.Write([System.Text.Encoding]::ASCII.GetBytes('icns'))
Write-BigEndian $icnsWriter (8 + $body.Length)
$icnsWriter.Write($body.ToArray())
$icnsWriter.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $icons 'behardb.icns'), $icns.ToArray())
"Wrote $icons (behardb.png, behardb.icns)"
