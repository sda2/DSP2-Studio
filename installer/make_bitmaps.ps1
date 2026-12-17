# Creates the WiX UI bitmaps (banner 493x58, dialog 493x312) in the DSP2-Studio colours.
param([string]$dir = $PSScriptRoot)
Add-Type -AssemblyName System.Drawing
$bg   = [System.Drawing.Color]::FromArgb(255, 30, 33, 40)
$blue = [System.Drawing.Color]::FromArgb(255, 63, 167, 255)
$fg   = [System.Drawing.Color]::FromArgb(255, 230, 233, 238)
$dim  = [System.Drawing.Color]::FromArgb(255, 150, 156, 168)
# icon256.png: preview of tools/make_icon.ps1 (same drawing as the program icon)
$iconImg = [System.Drawing.Image]::FromFile((Join-Path $dir 'icon256.png'))
function IconBmp([int]$s) { $iconImg }

# banner: white area left (WiX draws the dialog title there), brand strip right
$b = New-Object System.Drawing.Bitmap 493, 58
$g = [System.Drawing.Graphics]::FromImage($b)
$g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
$g.Clear([System.Drawing.Color]::White)
$g.FillRectangle((New-Object System.Drawing.SolidBrush $bg), 400, 0, 93, 58)
$g.FillRectangle((New-Object System.Drawing.SolidBrush $blue), 400, 0, 3, 58)
$g.InterpolationMode = 'HighQualityBicubic'; $g.DrawImage((IconBmp 48), 423, 5, 48, 48)
$b.Save((Join-Path $dir 'banner.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp)

# dialog: brand panel left (164 px), white right (WiX draws the welcome text there)
$d = New-Object System.Drawing.Bitmap 493, 312
$g = [System.Drawing.Graphics]::FromImage($d)
$g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
$g.Clear([System.Drawing.Color]::White)
$g.FillRectangle((New-Object System.Drawing.SolidBrush $bg), 0, 0, 164, 312)
$g.FillRectangle((New-Object System.Drawing.SolidBrush $blue), 161, 0, 3, 312)
$g.InterpolationMode = 'HighQualityBicubic'; $g.DrawImage((IconBmp 128), 34, 40, 96, 96)
$f1 = New-Object System.Drawing.Font 'Segoe UI Semibold', 15
$f2 = New-Object System.Drawing.Font 'Segoe UI', 9
$sf = New-Object System.Drawing.StringFormat; $sf.Alignment = 'Center'
$g.DrawString('DSP2-Studio', $f1, (New-Object System.Drawing.SolidBrush $fg), (New-Object System.Drawing.RectangleF 0, 150, 161, 30), $sf)
$g.DrawString("BMW TOP-DSP2`ncoding · live · firmware", $f2, (New-Object System.Drawing.SolidBrush $dim), (New-Object System.Drawing.RectangleF 0, 184, 161, 40), $sf)
$g.DrawString('sda2', $f2, (New-Object System.Drawing.SolidBrush $blue), (New-Object System.Drawing.RectangleF 0, 280, 161, 20), $sf)
$d.Save((Join-Path $dir 'dialog.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp)
"bitmaps written to $dir"
