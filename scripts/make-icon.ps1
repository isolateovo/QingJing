# 生成轻净应用图标（原创绘制：蓝色圆角方块 + 白色叶片），输出 assets\qingjing.ico
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
New-Item -ItemType Directory -Force -Path "$root\assets" | Out-Null

$sz = 256
$bmp = New-Object System.Drawing.Bitmap $sz, $sz, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.Clear([System.Drawing.Color]::Transparent)

$pad = 15.0; $w = 226.0; $r = 62.0
$path = New-Object System.Drawing.Drawing2D.GraphicsPath
$d = $r * 2
$path.AddArc($pad, $pad, $d, $d, 180, 90)
$path.AddArc($pad + $w - $d, $pad, $d, $d, 270, 90)
$path.AddArc($pad + $w - $d, $pad + $w - $d, $d, $d, 0, 90)
$path.AddArc($pad, $pad + $w - $d, $d, $d, 90, 90)
$path.CloseFigure()

$c1 = [System.Drawing.Color]::FromArgb(255, 64, 156, 255)
$c2 = [System.Drawing.Color]::FromArgb(255, 10, 99, 230)
$rect = New-Object System.Drawing.RectangleF $pad, $pad, $w, $w
$lb = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, $c1, $c2, 55.0
$cb = New-Object System.Drawing.Drawing2D.ColorBlend 3
$cb.Colors = @($c1, [System.Drawing.Color]::FromArgb(255, 40, 128, 245), $c2)
$cb.Positions = @(0.0, 0.55, 1.0)
$lb.InterpolationColors = $cb
$g.FillPath($lb, $path)

$g.SetClip($path)
$gl = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(30, 255, 255, 255))
$g.FillEllipse($gl, -26.0, -72.0, 308.0, 192.0)
$g.ResetClip()

$s = $sz / 48.0
$leaf = New-Object System.Drawing.Drawing2D.GraphicsPath
$leaf.AddBezier([single](13.5*$s), [single](34.5*$s), [single](12.8*$s), [single](23.5*$s), [single](20.0*$s), [single](14.2*$s), [single](35.0*$s), [single](12.8*$s))
$leaf.AddBezier([single](35.0*$s), [single](12.8*$s), [single](34.4*$s), [single](26.8*$s), [single](26.2*$s), [single](35.0*$s), [single](15.4*$s), [single](35.0*$s))
$leaf.AddBezier([single](15.4*$s), [single](35.0*$s), [single](14.6*$s), [single](35.0*$s), [single](13.9*$s), [single](34.9*$s), [single](13.5*$s), [single](34.5*$s))
$leaf.CloseFigure()
$wb = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(246, 255, 255, 255))
$g.FillPath($wb, $leaf)
$pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(220, 64, 156, 255)), ([single](2.3*$s))
$pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
$pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
$g.DrawLine($pen, [single](17.5*$s), [single](28.5*$s), [single](31.0*$s), [single](17.0*$s))
$g.Dispose()

$ms = New-Object System.IO.MemoryStream
$bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
$png = $ms.ToArray()
$ms.Dispose(); $bmp.Dispose()

$icoPath = "$root\assets\qingjing.ico"
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]1)
$bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([byte]0)
$bw.Write([uint16]1); $bw.Write([uint16]32)
$bw.Write([uint32]$png.Length); $bw.Write([uint32]22)
$bw.Write($png)
$bw.Flush(); $bw.Dispose(); $fs.Dispose()
Write-Output ("icon written: " + $icoPath + " (" + (Get-Item $icoPath).Length + " bytes)")