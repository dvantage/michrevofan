<#
.SYNOPSIS
  Draws the application icon (white three-blade fan on a blue rounded square) and writes
  src\app.ico with PNG-compressed images 16..256 px. Run with Windows PowerShell or pwsh.
#>
param([string]$Out = (Join-Path $PSScriptRoot '..\src\app.ico'))

Add-Type -AssemblyName System.Drawing
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$blobs = @()
foreach ($s in $sizes) {
    $bmp = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([Drawing.Color]::Transparent)

    $d = $s * 0.44
    $w = $s - 1
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($w - $d, 0, $d, $d, 270, 90)
    $path.AddArc($w - $d, $w - $d, $d, $d, 0, 90)
    $path.AddArc(0, $w - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $rect = New-Object Drawing.Rectangle 0, 0, $s, $s
    $top = [Drawing.Color]::FromArgb(70, 150, 255)
    $bottom = [Drawing.Color]::FromArgb(24, 96, 222)
    $bg = New-Object Drawing.Drawing2D.LinearGradientBrush $rect, $top, $bottom, 90.0
    $g.FillPath($bg, $path)

    $c = $s / 2.0
    $white = New-Object Drawing.SolidBrush ([Drawing.Color]::White)
    $g.TranslateTransform($c, $c)
    for ($i = 0; $i -lt 3; $i++) {
        $state = $g.Save()
        $g.RotateTransform(120 * $i - 25)
        $g.FillEllipse($white, [single]($s * 0.035), [single](-$s * 0.12), [single]($s * 0.36), [single]($s * 0.22))
        $g.Restore($state)
    }
    $hub = [single]($s * 0.085)
    $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(40, 115, 235))), -$hub, -$hub, 2 * $hub, 2 * $hub)
    $g.Dispose()

    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $blobs += , $ms.ToArray()
    $bmp.Dispose()
}

$fs = [IO.File]::Create([IO.Path]::GetFullPath($Out))
$bw = New-Object IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$blobs[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $blobs[$i].Length
}
foreach ($b in $blobs) { $bw.Write($b) }
$bw.Close()
"written $Out ($offset bytes)"
