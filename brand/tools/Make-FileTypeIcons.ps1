# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 HARMOVUE contributors
#
# Draws the Explorer file-type icons for files opened with HARMOVUE:
#   brand/assets/icon/harmovue-audio.ico  (teal note on a navy page)
#   brand/assets/icon/harmovue-video.ico  (coral play mark on a navy page)
# Each .ico holds hand-drawn PNG frames at 16, 20, 24, 32, 40, 48, 64, 128 and 256 px.
# Runs under Windows PowerShell 5.1 or PowerShell 7. Optional -PreviewDirectory writes the frames as PNGs.
param([string]$OutputDirectory = (Join-Path (Split-Path $PSScriptRoot) 'assets\icon'), [string]$PreviewDirectory = '')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

function Rgb([string]$hex, [int]$alpha = 255) {
    $v = [Convert]::ToInt32($hex.TrimStart('#'), 16)
    [Drawing.Color]::FromArgb($alpha, ($v -shr 16) -band 255, ($v -shr 8) -band 255, $v -band 255)
}

# All geometry is authored on a 256-unit canvas. Small frames use a fuller page and a larger glyph
# so the glyph colour, which tells music from video, survives at 16 px.
function Page-Path([bool]$small) {
    if ($small) { $l = 26; $t = 6; $r = 230; $b = 250; $fold = 70; $rad = 26 } else { $l = 40; $t = 14; $r = 216; $b = 242; $fold = 58; $rad = 22 }
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddLine($l + $rad, $t, $r - $fold, $t)
    $p.AddLine($r - $fold, $t, $r, $t + $fold)
    $p.AddLine($r, $t + $fold, $r, $b - $rad)
    $p.AddArc($r - 2 * $rad, $b - 2 * $rad, 2 * $rad, 2 * $rad, 0, 90)
    $p.AddArc($l, $b - 2 * $rad, 2 * $rad, 2 * $rad, 90, 90)
    $p.AddArc($l, $t, 2 * $rad, 2 * $rad, 180, 90)
    $p.CloseFigure()
    $fp = New-Object Drawing.Drawing2D.GraphicsPath
    $fp.AddPolygon([Drawing.PointF[]]@((New-Object Drawing.PointF(($r - $fold), $t)), (New-Object Drawing.PointF(($r - $fold), ($t + $fold - 12))),
        (New-Object Drawing.PointF(($r - $fold + 12), ($t + $fold))), (New-Object Drawing.PointF($r, ($t + $fold)))))
    @{ Page = $p; Fold = $fp; Left = $l; Top = $t; Right = $r; Bottom = $b }
}

function Note-Path {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.FillMode = 'Winding'
    foreach ($h in @(@(94, 182), @(170, 166))) {
        $e = New-Object Drawing.Drawing2D.GraphicsPath
        $e.AddEllipse(($h[0] - 25), ($h[1] - 18), 50, 36)
        $m = New-Object Drawing.Drawing2D.Matrix; $m.RotateAt(-22, (New-Object Drawing.PointF($h[0], $h[1]))); $e.Transform($m)
        $p.AddPath($e, $false)
    }
    $p.AddRectangle((New-Object Drawing.RectangleF(105, 96, 14, 86)))
    $p.AddRectangle((New-Object Drawing.RectangleF(181, 80, 14, 86)))
    $p.AddPolygon([Drawing.PointF[]]@((New-Object Drawing.PointF(105, 96)), (New-Object Drawing.PointF(195, 78)), (New-Object Drawing.PointF(195, 104)), (New-Object Drawing.PointF(105, 122))))
    $p
}

function Play-Path {
    # Rounded play triangle: the hull of three corner circles.
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddPolygon([Drawing.PointF[]]@((New-Object Drawing.PointF(104, 94)), (New-Object Drawing.PointF(104, 194)), (New-Object Drawing.PointF(190, 144))))
    $p
}

function H-Path([float]$cx, [float]$cy, [float]$h) {
    # The brand H at label size: two pillars and the wave bridge.
    $w = $h * .86; $pw = $h * .25; $p = New-Object Drawing.Drawing2D.GraphicsPath; $p.FillMode = 'Winding'
    $l = $cx - $w / 2; $t = $cy - $h / 2
    foreach ($x in @($l, ($l + $w - $pw))) {
        $p.AddArc($x, $t, $pw, $pw, 180, 180); $p.AddLine(($x + $pw), ($t + $pw / 2), ($x + $pw), ($t + $h - $pw / 2))
        $p.AddArc($x, ($t + $h - $pw), $pw, $pw, 0, 180); $p.CloseFigure()
    }
    $p.AddBezier(($l + $pw * .5), ($cy + $h * .02), ($l + $w * .38), ($cy - $h * .30), ($l + $w * .55), ($cy + $h * .12), ($l + $w - $pw * .5), ($cy - $h * .10))
    $p.AddLine(($l + $w - $pw * .5), ($cy - $h * .10), ($l + $w - $pw * .5), ($cy + $h * .14))
    $p.AddBezier(($l + $w - $pw * .5), ($cy + $h * .14), ($l + $w * .55), ($cy + $h * .36), ($l + $w * .38), ($cy - $h * .06), ($l + $pw * .5), ($cy + $h * .26))
    $p.CloseFigure()
    $p
}

function Draw-Frame([string]$kind, [int]$size) {
    $bmp = New-Object Drawing.Bitmap $size, $size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.Clear([Drawing.Color]::Transparent)
    $g.ScaleTransform($size / 256.0, $size / 256.0)
    $small = $size -le 24
    $page = Page-Path $small

    # Page: the navy of the app tile, a soft top highlight and a hairline edge so it reads on dark Explorer themes.
    $body = New-Object Drawing.Drawing2D.LinearGradientBrush((New-Object Drawing.PointF(0, $page.Top)), (New-Object Drawing.PointF(0, $page.Bottom)), (Rgb '#24476E'), (Rgb '#0C1A2C'))
    $g.FillPath($body, $page.Page)
    $edgeWidth = [Math]::Max(1.0, 256.0 / $size) * 1.1
    $g.DrawPath((New-Object Drawing.Pen((Rgb '#9FD8E8' 70), $edgeWidth)), $page.Page)
    $g.FillPath((New-Object Drawing.SolidBrush((Rgb '#5C86B0'))), $page.Fold)

    if ($kind -eq 'audio') { $glyph = Note-Path; $gx = 132; $gy = 139; $c1 = Rgb '#C8FBE2'; $c2 = Rgb '#1BB9C2' }
    else { $glyph = Play-Path; $gx = 143; $gy = 144; $c1 = Rgb '#FFD98A'; $c2 = Rgb '#FF6F5B' }
    $m = New-Object Drawing.Drawing2D.Matrix
    if ($small) { $m.Translate(126, 150); $m.Scale(1.30, 1.30) }
    elseif ($size -le 48) { $m.Translate(128, 138); $m.Scale(1.14, 1.14) }
    else { $m.Translate(128, 126) }
    $m.Translate(-$gx, -$gy)
    $glyph.Transform($m)
    # The gradient is laid over the glyph's final bounds (including the rounding stroke) so it never wraps.
    $bounds = $glyph.GetBounds(); $bounds.Inflate(14, 14)
    $glyphBrush = New-Object Drawing.Drawing2D.LinearGradientBrush((New-Object Drawing.PointF($bounds.Left, $bounds.Top)), (New-Object Drawing.PointF($bounds.Right, $bounds.Bottom)), $c1, $c2)
    $glyphBrush.WrapMode = [Drawing.Drawing2D.WrapMode]::TileFlipXY
    $g.FillPath($glyphBrush, $glyph)
    if ($kind -eq 'video') {
        # Round the triangle's corners with a same-coloured round-join stroke.
        $pen = New-Object Drawing.Pen($glyphBrush, ($(if ($small) { 26 } else { 22 }))); $pen.LineJoin = 'Round'
        $g.DrawPath($pen, $glyph)
    }

    if ($size -ge 64) {
        $hp = H-Path 128 216 18
        $g.FillPath((New-Object Drawing.SolidBrush((Rgb '#FFFFFF' 190))), $hp)
    }
    $g.Dispose()
    $bmp
}

function Write-Ico([string]$path, [object[]]$frames) {
    $streams = foreach ($f in $frames) { $ms = New-Object IO.MemoryStream; $f.Bitmap.Save($ms, [Drawing.Imaging.ImageFormat]::Png); , $ms.ToArray() }
    $out = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter($out)
    $w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    for ($i = 0; $i -lt $frames.Count; $i++) {
        $s = $frames[$i].Size; $dim = if ($s -ge 256) { 0 } else { $s }
        $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$streams[$i].Length); $w.Write([UInt32]$offset)
        $offset += $streams[$i].Length
    }
    foreach ($b in $streams) { $w.Write($b) }
    $w.Flush(); [IO.File]::WriteAllBytes($path, $out.ToArray())
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
if ($PreviewDirectory) { New-Item -ItemType Directory -Force -Path $PreviewDirectory | Out-Null }
foreach ($kind in 'audio', 'video') {
    $frames = foreach ($s in $sizes) { [pscustomobject]@{ Size = $s; Bitmap = (Draw-Frame $kind $s) } }
    Write-Ico (Join-Path $OutputDirectory "harmovue-$kind.ico") $frames
    if ($PreviewDirectory) { foreach ($f in $frames) { $f.Bitmap.Save((Join-Path $PreviewDirectory "$kind-$($f.Size).png"), [Drawing.Imaging.ImageFormat]::Png) } }
    foreach ($f in $frames) { $f.Bitmap.Dispose() }
}
Write-Output "Wrote file-type icons to $OutputDirectory"
