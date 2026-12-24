# Draws Calio.ico: a C around a dot, for today.
Add-Type -AssemblyName System.Drawing
function New-RoundPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddArc($x, $y, 2*$r, 2*$r, 180, 90); $p.AddArc($x+$w-2*$r, $y, 2*$r, 2*$r, 270, 90)
    $p.AddArc($x+$w-2*$r, $y+$h-2*$r, 2*$r, 2*$r, 0, 90); $p.AddArc($x, $y+$h-2*$r, 2*$r, 2*$r, 90, 90)
    $p.CloseFigure(); $p
}
function New-Pen([Drawing.Color]$color, [float]$width) {
    $p = New-Object Drawing.Pen $color, $width; $p.StartCap = 'Round'; $p.EndCap = 'Round'; $p
}
$images = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $bmp = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'Half'
    $g.ScaleTransform($size / 256.0, $size / 256.0)
    $small = $size -le 24
    $tile = New-RoundPath 8 8 240 240 55
    $fill = New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.PointF 60, 0), (New-Object Drawing.PointF 196, 256), ([Drawing.Color]::FromArgb(178, 120, 255)), ([Drawing.Color]::FromArgb(98, 40, 205))
    $g.FillPath($fill, $tile)
    # The C: a stroke whose outer edge is 72 from the centre. Small icons get a thicker one.
    $width = if ($small) { 38 } else { 31 }
    $r = 72 - $width / 2
    if (-not $small) {
        $g.SetClip($tile)
        foreach ($spread in 20, 15, 10, 5, 0) { $g.DrawArc((New-Pen ([Drawing.Color]::FromArgb(16, 40, 10, 70)) ($width + $spread)), 128 - $r, 133 - $r, 2 * $r, 2 * $r, 48, 264) }
        $g.ResetClip()
    }
    $g.DrawArc((New-Pen ([Drawing.Color]::White) $width), 128 - $r, 128 - $r, 2 * $r, 2 * $r, 48, 264)
    # Today.
    $dot = if ($small) { 24 } else { 21.5 }
    $x = if ($small) { 139 } else { 132.5 }
    $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(255, 176, 232))), $x - $dot, 128 - $dot, 2 * $dot, 2 * $dot)
    $g.Dispose()
    $ms = New-Object IO.MemoryStream; $bmp.Save($ms, 'Png'); , @($size, $ms.ToArray())
}
$out = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($i in $images) {
    $w.Write([byte]($i[0] % 256)); $w.Write([byte]($i[0] % 256)); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$i[1].Length); $w.Write([uint32]$offset); $offset += $i[1].Length
}
foreach ($i in $images) { $w.Write([byte[]]$i[1]) }
[IO.File]::WriteAllBytes("$PSScriptRoot\Calio.ico", $out.ToArray())
