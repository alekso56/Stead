[CmdletBinding()]
param()

# Builds the logo files (FS §3.10, contract M3l-C1 §5) from the owner's 64 x 64 picture, build/logo/source.png:
#   src/Rmb.Ui.Theme/Logo/head.png    the head alone, 54 x 54, cut from the picture
#   src/Rmb.Ui.Theme/Logo/logo.ico    16-48 px the head scaled, 64 px the head unscaled, 128 and 256 px the whole picture
#                                     in whole pixels; 16-64 px as 32-bit bitmaps, 128 and 256 px as PNG
#   build/logo/picture-256.png        the whole picture at 256 px, for the README
# The orange "T" mark in the picture's bottom-right corner is left out everywhere.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repository = Split-Path -Parent $PSScriptRoot
$sourcePath = Join-Path $PSScriptRoot 'logo/source.png'
$logoFolder = Join-Path $repository 'src/Rmb.Ui.Theme/Logo'
$headRect = [System.Drawing.Rectangle]::new(5, 2, 54, 54)
$markRect = [System.Drawing.Rectangle]::new(46, 56, 7, 7)
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

function New-Canvas([int] $width, [int] $height) {
    $bitmap = [System.Drawing.Bitmap]::new($width, $height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.Clear([System.Drawing.Color]::Transparent)
    $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    $graphics.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    return $bitmap, $graphics
}

function Get-PngBytes([System.Drawing.Bitmap] $bitmap) {
    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    return $stream.ToArray()
}

function Get-DibBytes([System.Drawing.Bitmap] $bitmap) {
    $size = $bitmap.Width
    $stream = [System.IO.MemoryStream]::new()
    $writer = [System.IO.BinaryWriter]::new($stream)
    $writer.Write([int] 40); $writer.Write([int] $size); $writer.Write([int] ($size * 2))
    $writer.Write([int16] 1); $writer.Write([int16] 32); $writer.Write([int] 0)
    $maskStride = [int] ([math]::Ceiling($size / 32.0) * 4)
    $writer.Write([int] ($size * $size * 4 + $maskStride * $size))
    $writer.Write([int] 0); $writer.Write([int] 0); $writer.Write([int] 0); $writer.Write([int] 0)
    for ($y = $size - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $size; $x++) {
            $c = $bitmap.GetPixel($x, $y)
            $writer.Write([byte] $c.B); $writer.Write([byte] $c.G); $writer.Write([byte] $c.R); $writer.Write([byte] $c.A)
        }
    }
    for ($y = $size - 1; $y -ge 0; $y--) {
        $row = [byte[]]::new($maskStride)
        for ($x = 0; $x -lt $size; $x++) {
            if ($bitmap.GetPixel($x, $y).A -eq 0) { $row[[math]::Floor($x / 8)] = $row[[math]::Floor($x / 8)] -bor (0x80 -shr ($x % 8)) }
        }
        $writer.Write($row)
    }
    $writer.Flush()
    return $stream.ToArray()
}

$source = [System.Drawing.Bitmap]::new($sourcePath)
if ($source.Width -ne 64 -or $source.Height -ne 64) { throw 'The picture must be 64 x 64.' }

# The whole picture without the orange mark.
$picture = [System.Drawing.Bitmap]::new(64, 64, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
for ($y = 0; $y -lt 64; $y++) {
    for ($x = 0; $x -lt 64; $x++) {
        $color = $source.GetPixel($x, $y)
        if ($markRect.Contains($x, $y)) { $color = [System.Drawing.Color]::Transparent }
        $picture.SetPixel($x, $y, $color)
    }
}

$head = $picture.Clone($headRect, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
New-Item -ItemType Directory -Force -Path $logoFolder | Out-Null
$head.Save((Join-Path $logoFolder 'head.png'), [System.Drawing.Imaging.ImageFormat]::Png)

$frames = foreach ($size in $sizes) {
    $bitmap, $graphics = New-Canvas $size $size
    if ($size -le 48) {
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.DrawImage($head, [System.Drawing.Rectangle]::new(0, 0, $size, $size), [System.Drawing.Rectangle]::new(0, 0, 54, 54), [System.Drawing.GraphicsUnit]::Pixel)
    } elseif ($size -eq 64) {
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
        $graphics.DrawImage($head, [System.Drawing.Rectangle]::new(5, 5, 54, 54), [System.Drawing.Rectangle]::new(0, 0, 54, 54), [System.Drawing.GraphicsUnit]::Pixel)
    } else {
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
        $graphics.DrawImage($picture, [System.Drawing.Rectangle]::new(0, 0, $size, $size), [System.Drawing.Rectangle]::new(0, 0, 64, 64), [System.Drawing.GraphicsUnit]::Pixel)
    }
    $graphics.Dispose()
    if ($size -eq 256) { $bitmap.Save((Join-Path $PSScriptRoot 'logo/picture-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    [pscustomobject]@{ Size = $size; Bytes = $(if ($size -ge 128) { Get-PngBytes $bitmap } else { Get-DibBytes $bitmap }) }
    $bitmap.Dispose()
}

$stream = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($stream)
$writer.Write([int16] 0); $writer.Write([int16] 1); $writer.Write([int16] $frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($frame in $frames) {
    $dimension = if ($frame.Size -ge 256) { 0 } else { $frame.Size }
    $writer.Write([byte] $dimension); $writer.Write([byte] $dimension); $writer.Write([byte] 0); $writer.Write([byte] 0)
    $writer.Write([int16] 1); $writer.Write([int16] 32); $writer.Write([int] $frame.Bytes.Length); $writer.Write([int] $offset)
    $offset += $frame.Bytes.Length
}
foreach ($frame in $frames) { $writer.Write([byte[]] $frame.Bytes) }
$writer.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $logoFolder 'logo.ico'), $stream.ToArray())
Write-Output "Wrote head.png, logo.ico ($($frames.Count) sizes) and picture-256.png."
