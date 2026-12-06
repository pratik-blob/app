Add-Type -AssemblyName System.Drawing

function New-PIconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [Math]::Max(1, [int]($size * 0.04))
    $w = $size - 2 * $pad
    $r = [Math]::Max(3, [int]($w * 0.24))

    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, $r * 2, $r * 2, 180, 90)
    $path.AddArc($pad + $w - $r * 2, $pad, $r * 2, $r * 2, 270, 90)
    $path.AddArc($pad + $w - $r * 2, $pad + $w - $r * 2, $r * 2, $r * 2, 0, 90)
    $path.AddArc($pad, $pad + $w - $r * 2, $r * 2, $r * 2, 90, 90)
    $path.CloseFigure()

    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Point($pad, $pad)),
        (New-Object System.Drawing.Point($size, $size)),
        [System.Drawing.Color]::FromArgb(255, 139, 92, 246),
        [System.Drawing.Color]::FromArgb(255, 88, 28, 135)
    )
    $g.FillPath($grad, $path)

    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(90, 255, 255, 255), [Math]::Max(1.0, $size / 32.0))
    $g.DrawPath($borderPen, $path)

    $fontSize = [float]($size * 0.56)
    $font = New-Object System.Drawing.Font("Segoe UI", $fontSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $sf = New-Object System.Drawing.StringFormat
    $sf.Alignment = [System.Drawing.StringAlignment]::Center
    $sf.LineAlignment = [System.Drawing.StringAlignment]::Center
    $rect = New-Object System.Drawing.RectangleF(0, ($size * 0.03), $size, $size)
    $g.DrawString("P", $font, [System.Drawing.Brushes]::White, $rect, $sf)

    # Small cyan-green live pulse dot in bottom-right corner inside squircle
    $dotSize = [Math]::Max(2, [int]($size * 0.16))
    $dx = $size - $pad - $dotSize - [Math]::Max(1, [int]($size * 0.12))
    $dy = $size - $pad - $dotSize - [Math]::Max(1, [int]($size * 0.12))
    $dotBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 52, 211, 153))
    $g.FillEllipse($dotBrush, $dx, $dy, $dotSize, $dotSize)

    $dotBrush.Dispose()
    $sf.Dispose()
    $font.Dispose()
    $borderPen.Dispose()
    $grad.Dispose()
    $path.Dispose()
    $g.Dispose()
    return $bmp
}

$outIco = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) "src\app.ico"
$sizes = @(16, 32, 48, 256)
$pngStreams = @()

foreach ($sz in $sizes) {
    $bmp = New-PIconBitmap $sz
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngStreams += ,($ms.ToArray())
    $ms.Dispose()
    $bmp.Dispose()
}

$fs = [System.IO.File]::Open($outIco, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)
# ICONDIR header
$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$sizes.Count)

$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $bytes = $pngStreams[$i]
    $b = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
    $bw.Write($b)
    $bw.Write($b)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$bytes.Length)
    $bw.Write([UInt32]$offset)
    $offset += $bytes.Length
}
foreach ($bytes in $pngStreams) {
    $bw.Write($bytes)
}
$bw.Flush()
$bw.Dispose()
$fs.Dispose()
Write-Host "Generated $outIco ($((Get-Item $outIco).Length) bytes)"
