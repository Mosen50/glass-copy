$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-Squircle {
    param([single]$X, [single]$Y, [single]$Width, [single]$Height, [single]$Radius)

    $right = $X + $Width
    $bottom = $Y + $Height
    $soft = $Radius * 0.16
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddLine(($X + $Radius), $Y, ($right - $Radius), $Y)
    $path.AddBezier(($right - $Radius), $Y, ($right - $soft), $Y, $right, ($Y + $soft), $right, ($Y + $Radius))
    $path.AddLine($right, ($Y + $Radius), $right, ($bottom - $Radius))
    $path.AddBezier($right, ($bottom - $Radius), $right, ($bottom - $soft), ($right - $soft), $bottom, ($right - $Radius), $bottom)
    $path.AddLine(($right - $Radius), $bottom, ($X + $Radius), $bottom)
    $path.AddBezier(($X + $Radius), $bottom, ($X + $soft), $bottom, $X, ($bottom - $soft), $X, ($bottom - $Radius))
    $path.AddLine($X, ($bottom - $Radius), $X, ($Y + $Radius))
    $path.AddBezier($X, ($Y + $Radius), $X, ($Y + $soft), ($X + $soft), $Y, ($X + $Radius), $Y)
    $path.CloseFigure()
    return $path
}

function New-GlassGradient {
    param([System.Drawing.RectangleF]$Bounds, [single]$Angle, [string[]]$Colors, [single[]]$Positions)

    $stops = [System.Drawing.Color[]]@($Colors | ForEach-Object {
        [System.Drawing.Color]::FromArgb([int]::Parse($_, [Globalization.NumberStyles]::HexNumber))
    })
    $brush = [System.Drawing.Drawing2D.LinearGradientBrush]::new($Bounds, $stops[0], $stops[-1], $Angle)
    $blend = [System.Drawing.Drawing2D.ColorBlend]::new($stops.Length)
    $blend.Colors = $stops
    $blend.Positions = $Positions
    $brush.InterpolationColors = $blend
    return $brush
}

function New-IconFrame {
    param([int]$Size)

    $bitmap = [System.Drawing.Bitmap]::new($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $tile = New-Squircle 10 10 236 236 67
    $selection = New-Squircle 49 81 158 94 24
    $stream = [System.IO.MemoryStream]::new()
    $layers = [System.Collections.Generic.List[System.IDisposable]]::new()
    try {
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.ScaleTransform(($Size / 256.0), ($Size / 256.0))

        $tileBounds = [System.Drawing.RectangleF]::new(10, 10, 236, 236)
        $background = New-GlassGradient $tileBounds 57 @('FF41617F', 'FF101A2C', 'FF090F20') @(0, 0.53, 1)
        $edge = New-GlassGradient $tileBounds 65 @('FFABCDEC', 'FF2C435E', 'FF5B84A4') @(0, 0.58, 1)
        $tileRim = [System.Drawing.Pen]::new($edge, 4)
        $layers.AddRange([System.IDisposable[]]@($background, $edge, $tileRim))
        $graphics.FillPath($background, $tile)
        $graphics.DrawPath($tileRim, $tile)

        $selectionBounds = [System.Drawing.RectangleF]::new(49, 81, 158, 94)
        $glass = New-GlassGradient $selectionBounds 70 @('FF70AED0', 'FF1C3958', 'FF36688F') @(0, 0.48, 1)
        $rim = New-GlassGradient $selectionBounds 57 @('FFFFFFFF', 'FFDBFCFF', 'FF7AC5F2', 'FFCBFBFF') @(0, 0.31, 0.67, 1)
        $shine = New-GlassGradient $selectionBounds 28 @('00C9F5FF', '00C9F5FF', 'A8EDFBFF', '15B3E8FF', '00B3E8FF') @(0, 0.38, 0.47, 0.6, 1)
        $rimPen = [System.Drawing.Pen]::new($rim, 7)
        $glowPen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(56, 64, 191, 255), 18)
        $layers.AddRange([System.IDisposable[]]@($glass, $rim, $shine, $rimPen, $glowPen))
        $graphics.DrawPath($glowPen, $selection)
        $graphics.FillPath($glass, $selection)
        $graphics.FillPath($shine, $selection)
        $graphics.DrawPath($rimPen, $selection)

        $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    }
    finally {
        for ($i = $layers.Count - 1; $i -ge 0; $i--) { $layers[$i].Dispose() }
        $stream.Dispose()
        $selection.Dispose()
        $tile.Dispose()
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

$sizes = 32, 48, 256
$frames = foreach ($size in $sizes) { New-IconFrame $size }
$iconPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'native\GlassCopy.ico'
$file = [System.IO.File]::Create($iconPath)
$writer = [System.IO.BinaryWriter]::new($file)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + (16 * $sizes.Count)
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = [byte]($sizes[$i] % 256)
        $writer.Write($dimension)
        $writer.Write($dimension)
        $writer.Write([byte]0)
        $writer.Write([byte]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
}
finally {
    $writer.Dispose()
}
Write-Output "Generated $iconPath"
