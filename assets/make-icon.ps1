# Draws Calio.ico: a blue calendar page with one marked day.
Add-Type -AssemblyName System.Drawing
function New-RoundPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddArc($x, $y, 2*$r, 2*$r, 180, 90); $p.AddArc($x+$w-2*$r, $y, 2*$r, 2*$r, 270, 90)
    $p.AddArc($x+$w-2*$r, $y+$h-2*$r, 2*$r, 2*$r, 0, 90); $p.AddArc($x, $y+$h-2*$r, 2*$r, 2*$r, 90, 90)
    $p.CloseFigure(); $p
}
$images = foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
    $bmp = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'Half'
    $u = $size / 32.0
    $page = New-RoundPath (2*$u) (3*$u) (28*$u) (26*$u) (6*$u)
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(245, 249, 253))), $page)
    $g.SetClip($page)
    $g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0, 103, 192))), 0, 0, $size, 11*$u)
    $g.ResetClip()
    $dim = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(150, 176, 200))
    if ($size -ge 24) { foreach ($d in @(8,16), @(16,16), @(24,16), @(8,23.5)) { $g.FillEllipse($dim, ($d[0]-1.7)*$u, ($d[1]-1.7)*$u, 3.4*$u, 3.4*$u) } }
    $dot = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0, 120, 212))
    $r = if ($size -ge 24) { 3.6 } else { 5 }; $cx = if ($size -ge 24) { 17 } else { 16 }; $cy = if ($size -ge 24) { 23 } else { 20 }
    $g.FillEllipse($dot, ($cx-$r)*$u, ($cy-$r)*$u, 2*$r*$u, 2*$r*$u)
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
