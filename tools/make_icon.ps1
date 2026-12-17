param([string]$out, [string]$preview)
Add-Type -AssemblyName System.Drawing
function Draw-Icon([int]$s) {
  $b = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($b)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $k = $s / 256.0
  $r = [Math]::Max(3, 48 * $k); $m = [Math]::Max(0.5, 8 * $k)
  $rect = New-Object System.Drawing.RectangleF $m, $m, ($s - 2*$m), ($s - 2*$m)
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = 2*$r
  $p.AddArc($rect.X, $rect.Y, $d, $d, 180, 90); $p.AddArc($rect.Right-$d, $rect.Y, $d, $d, 270, 90)
  $p.AddArc($rect.Right-$d, $rect.Bottom-$d, $d, $d, 0, 90); $p.AddArc($rect.X, $rect.Bottom-$d, $d, $d, 90, 90); $p.CloseFigure()
  $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255,38,42,51)), ([System.Drawing.Color]::FromArgb(255,21,23,28)), 90
  $g.FillPath($bg, $p)
  $g.DrawPath((New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255,63,167,255)), ([Math]::Max(1, 5*$k))), $p)
  # three crossover curves (woofer LP, mid BP, tweeter HP) on a log axis
  $x0 = 38*$k; $x1 = 218*$k; $yTop = 58*$k; $yBot = 206*$k
  $w = [Math]::Max(1.6, 14*$k)
  if ($s -le 32) { $w = [Math]::Max(1.6, 20*$k) }
  $lp = { param($f,$fc) 1/[Math]::Sqrt(1+[Math]::Pow($f/$fc,4)) }
  $hp = { param($f,$fc) 1/[Math]::Sqrt(1+[Math]::Pow($fc/$f,4)) }
  $defs = @(
    @{c=[System.Drawing.Color]::FromArgb(255,255,122,89); f={ param($f) & $lp $f 250 }},
    @{c=[System.Drawing.Color]::FromArgb(255,60,207,142); f={ param($f) (& $hp $f 250)*(& $lp $f 2500) }},
    @{c=[System.Drawing.Color]::FromArgb(255,63,167,255); f={ param($f) & $hp $f 2500 }})
  $dbMin = -27.0; $dbMax = 3.0
  foreach ($dd in $defs) {
    $pts = New-Object System.Collections.Generic.List[System.Drawing.PointF]
    for ($i = 0; $i -le 80; $i++) {
      $f = 20*[Math]::Pow(1000, $i/80)
      $db = 20*[Math]::Log10((& $dd.f $f))
      if ($db -lt $dbMin) { continue }
      $y = $yTop + ($yBot-$yTop)*($dbMax-$db)/($dbMax-$dbMin)
      $pts.Add((New-Object System.Drawing.PointF ($x0 + ($x1-$x0)*$i/80), $y))
    }
    $pen = New-Object System.Drawing.Pen $dd.c, $w
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    if ($pts.Count -gt 1) { $g.DrawLines($pen, $pts.ToArray()) }
  }
  $g.Dispose(); return $b
}
$sizes = 256, 64, 48, 32, 24, 16
$pngs = @()
foreach ($s in $sizes) { $bmp = Draw-Icon $s; $ms = New-Object System.IO.MemoryStream; $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $pngs += ,$ms.ToArray(); if ($s -eq 256) { $bmp.Save($preview) } }
$fs = [System.IO.File]::Create($out); $bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$off = 6 + 16*$sizes.Count
for ($i=0; $i -lt $sizes.Count; $i++) { $s=$sizes[$i]; $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$pngs[$i].Length); $bw.Write([UInt32]$off); $off += $pngs[$i].Length }
foreach ($b in $pngs) { $bw.Write($b) }
$bw.Close()
