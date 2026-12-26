# Draws a genre glyph as a proper multi-size .ico (16/32/48/64/256).
# Usage:  .\make-genre-ico.ps1 -Style bonfire -Accent '#FF7A2E' -Out 'C:\...\wheel.ico'
param(
    [Parameter(Mandatory = $true)][string]$Style,
    [string]$Accent = '#FF7A2E',
    [Parameter(Mandatory = $true)][string]$Out
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Get-AccentColor([string]$hex) {
    try { return [System.Drawing.ColorTranslator]::FromHtml($hex) } catch { return [System.Drawing.Color]::FromArgb(255, 255, 122, 46) }
}

function New-MasterBitmap([System.Drawing.Color]$accent) {
    $bmp = New-Object System.Drawing.Bitmap(256, 256)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $bg     = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(244, 17, 19, 25))
    # rounded-square tile (no circle, no border) with a faint accent tint
    $tilePath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = 30
    $rect = New-Object System.Drawing.Rectangle(22, 22, 212, 212)
    $tilePath.AddArc($rect.X, $rect.Y, $r * 2, $r * 2, 180, 90)
    $tilePath.AddArc($rect.Right - $r * 2, $rect.Y, $r * 2, $r * 2, 270, 90)
    $tilePath.AddArc($rect.Right - $r * 2, $rect.Bottom - $r * 2, $r * 2, $r * 2, 0, 90)
    $tilePath.AddArc($rect.X, $rect.Bottom - $r * 2, $r * 2, $r * 2, 90, 90)
    $tilePath.CloseFigure()
    $tileBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(244,
        [Math]::Min(255, [int]($accent.R * 0.18 + 14)),
        [Math]::Min(255, [int]($accent.G * 0.18 + 14)),
        [Math]::Min(255, [int]($accent.B * 0.18 + 14))))
    $g.FillPath($tileBrush, $tilePath)
    # subtle top gloss
    $glossPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glossPath.AddArc($rect.X + 2, $rect.Y + 2, $r * 2 - 4, $r * 2 - 4, 180, 90)
    $glossPath.AddArc($rect.Right - $r * 2 - 2, $rect.Y + 2, $r * 2 - 4, $r * 2 - 4, 270, 90)
    $glossPath.AddLine($rect.Right - 2, $rect.Y + $r, $rect.X + 2, $rect.Y + $r)
    $glossPath.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(34, 255, 255, 255))), $glossPath)
    $tilePath.Dispose(); $glossPath.Dispose(); $tileBrush.Dispose()

    $dark  = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 26, 28, 36))
    $steel = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 214, 219, 227))
    $gold  = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 242, 193, 78))
    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 232, 236, 240))
    $black = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 8, 9, 12))
    $accentSolid = New-Object System.Drawing.SolidBrush($accent)
    $ember  = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(245, 255, 122, 46))
    $flameY = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(240, 255, 197, 92))

    function Points([object[]]$xy) {
        $list = New-Object 'System.Collections.Generic.List[System.Drawing.PointF]'
        for ($i = 0; $i -lt $xy.Count - 1; $i += 2) {
            $list.Add((New-Object System.Drawing.PointF([float]$xy[$i], [float]$xy[$i + 1])))
        }
        return $list.ToArray()
    }

    switch ($Style) {
        'sword' {
            # master-sword style: straight blade + winged guard
            $g.FillPolygon($white, (Points @(
                120, 74, 128, 54, 136, 74, 133, 142, 123, 142)))
            $line = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(120, 8, 9, 12), 2.5)
            $g.DrawLine($line, 128, 62, 128, 142)
            $line.Dispose()
            # accent guard with wings
            $g.FillPolygon($accentSolid, (Points @(
                102, 142, 154, 142, 154, 154, 102, 154)))
            $g.FillPolygon($accentSolid, (Points @(
                104, 148, 88, 138, 92, 158)))
            $g.FillPolygon($accentSolid, (Points @(
                152, 148, 168, 138, 164, 158)))
            # grip + pommel
            $g.FillRectangle($dark, 124, 154, 8, 26)
            $g.FillEllipse($accentSolid, 121, 180, 14, 14)
        }
        'mask' {
            # theatre-style domino mask
            $m = New-Object System.Drawing.Drawing2D.GraphicsPath
            $m.AddClosedCurve((Points @(
                72, 106, 104, 88, 152, 88, 184, 106,
                176, 138, 140, 150, 128, 148, 116, 150, 80, 138)), 0.5)
            $g.FillPath($white, $m)
            $m.Dispose()
            # slanted almond eye holes
            $g.FillPolygon($black, (Points @(
                88, 112, 112, 104, 108, 130, 90, 128)))
            $g.FillPolygon($black, (Points @(
                168, 112, 144, 104, 148, 130, 166, 128)))
            # accent smirk
            $smile = New-Object System.Drawing.Pen($accent, 5)
            $smile.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
            $smile.EndCap   = [System.Drawing.Drawing2D.LineCap]::Round
            $g.DrawArc($smile, 112, 128, 32, 22, 20, 120)
            $smile.Dispose()
        }
        'ball' {
            $g.FillEllipse($white, 86, 86, 84, 84)
            $seam = New-Object System.Drawing.Pen($accent, 4)
            $g.DrawEllipse($seam, 86, 86, 84, 84)
            $g.DrawLine($seam, 128, 86, 128, 170)
            $g.DrawArc($seam, 92, 92, 72, 72, 0, 180)
            $seam.Dispose()
        }
        'fist' {
            $g.FillEllipse($accentSolid, 96, 74, 64, 64)
            $g.FillRectangle($accentSolid, 108, 120, 40, 46)
            $g.FillRectangle($white, 114, 128, 8, 28)
            $g.FillRectangle($white, 126, 128, 8, 28)
            $g.FillRectangle($white, 138, 128, 8, 28)
        }
        'puzzle' {
            $g.FillRectangle($accentSolid, 86, 86, 84, 84)
            $g.FillEllipse($accentSolid, 110, 62, 36, 36)
            $g.FillEllipse($bg, 118, 148, 20, 20)
            $g.FillEllipse($bg, 62, 118, 20, 20)
            $g.FillEllipse($accentSolid, 148, 110, 36, 36)
        }
        'book' {
            $g.FillRectangle($white, 86, 80, 84, 96)
            $g.FillRectangle($accentSolid, 86, 80, 10, 96)
            $spine = New-Object System.Drawing.Pen($accent, 2)
            $g.DrawLine($spine, 96, 92, 160, 92)
            $g.DrawLine($spine, 96, 108, 160, 108)
            $g.DrawLine($spine, 96, 124, 160, 124)
            $spine.Dispose()
        }
        'globe' {
            $g.DrawEllipse((New-Object System.Drawing.Pen($accent, 4)), 86, 86, 84, 84)
            $g.DrawLine((New-Object System.Drawing.Pen($accent, 3)), 128, 86, 128, 170)
            $g.DrawLine((New-Object System.Drawing.Pen($accent, 3)), 86, 128, 170, 128)
            $g.DrawArc((New-Object System.Drawing.Pen($accent, 3)), 92, 86, 72, 84, 0, 180)
            $g.DrawArc((New-Object System.Drawing.Pen($accent, 3)), 92, 86, 72, 84, 180, 180)
        }
        'bonfire' {
            # coiled flame behind the sword
            $outer = Points @(
                128, 56, 100, 92, 86, 132, 104, 164,
                128, 174, 152, 164, 170, 132, 156, 92)
            $p = New-Object System.Drawing.Drawing2D.GraphicsPath
            $p.AddClosedCurve((Points @(
                128, 56, 100, 92, 86, 132, 104, 164,
                128, 174, 152, 164, 170, 132, 156, 92)), 0.42)
            $g.FillPath($ember, $p)
            $p.Dispose()
            $p2 = New-Object System.Drawing.Drawing2D.GraphicsPath
            $p2.AddClosedCurve((Points @(
                128, 96, 110, 122, 102, 146, 128, 162,
                154, 146, 146, 122)), 0.42)
            $g.FillPath($flameY, $p2)
            $p2.Dispose()
            # sword over the flame
            $blade = Points @(
                120, 84, 136, 84, 132, 152, 124, 152)
            $tip = Points @(
                120, 84, 128, 62, 136, 84)
            $g.FillEllipse($dark, 112, 58, 32, 32)   # clear zone behind the tip
            $g.FillEllipse($ember, 112, 58, 32, 32)  # keep flame tip visible
            $g.FillPolygon($steel, (Points @(
                120, 84, 128, 60, 136, 84, 134, 152, 122, 152)))
            $g.FillPolygon($gold, (Points @(
                106, 152, 150, 152, 150, 162, 106, 162)))
            $g.FillRectangle($dark, 123, 162, 10, 20)
            $g.FillEllipse($gold, 121, 180, 14, 14)
        }
        'skull' {
            $g.FillEllipse($white, 74, 58, 108, 100)
            $g.FillRectangle($white, 96, 138, 64, 46)
            $g.FillEllipse($black, 92, 96, 30, 34)
            $g.FillEllipse($black, 134, 96, 30, 34)
            $g.FillPolygon($black, (Points @(
                128, 120, 119, 138, 137, 138)))
            $g.DrawString('', (New-Object System.Drawing.Font('Arial', 8)), $black, 0, 0)
            $jawPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 8, 9, 12), 4)
            $g.DrawLine($jawPen, 114, 152, 114, 176)
            $g.DrawLine($jawPen, 128, 152, 128, 178)
            $g.DrawLine($jawPen, 142, 152, 142, 176)
            $jawPen.Dispose()
        }
        'swords' {
            foreach ($a in @(-38, 38)) {
                $state = $g.Save()
                $g.TranslateTransform(128, 122)
                $g.RotateTransform($a)
                $g.FillPolygon($steel, (Points @(
                    -5, -64, 5, -64, 4, 28, -4, 28)))
                $g.FillPolygon($steel, (Points @(
                    -5, -64, 0, -76, 5, -64)))
                $g.FillPolygon($gold, (Points @(
                    -16, 28, 16, 28, 16, 38, -16, 38)))
                $g.FillRectangle($dark, -4, 38, 8, 22)
                $g.FillEllipse($gold, -7, 58, 14, 14)
                $g.Restore($state)
            }
        }
        'car' {
            $body = New-Object System.Drawing.Drawing2D.GraphicsPath
            $body.AddClosedCurve((Points @(
                40, 152, 40, 128, 74, 122, 96, 94,
                152, 94, 178, 124, 212, 132, 212, 152,
                190, 156, 66, 156)), 0.55)
            $g.FillPath($accentSolid, $body)
            $body.Dispose()
            $g.FillPolygon($dark, (Points @(
                102, 102, 146, 102, 162, 128, 92, 128)))
            $g.FillEllipse($dark, 64, 140, 36, 36)
            $g.FillEllipse($dark, 158, 140, 36, 36)
        }
        'pad' {
            $p = New-Object System.Drawing.Drawing2D.GraphicsPath
            $p.AddClosedCurve((Points @(
                48, 108, 92, 92, 164, 92, 208, 108,
                210, 152, 184, 168, 168, 148, 88, 148,
                72, 168, 46, 152)), 0.5)
            $g.FillPath($white, $p)
            $p.Dispose()
            $g.FillRectangle($dark, 74, 112, 22, 8)
            $g.FillRectangle($dark, 81, 105, 8, 22)
            $g.FillEllipse($dark, 148, 108, 12, 12)
            $g.FillEllipse($dark, 164, 122, 12, 12)
            $g.FillEllipse($accentSolid, 178, 108, 11, 11)
        }
        'mug' {
            $g.FillEllipse((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(140, 255, 255, 255))), 74, 172, 108, 16)
            $g.FillRectangle($white, 88, 104, 78, 74)
            $handlePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 232, 236, 240), 10)
            $g.DrawArc($handlePen, 158, 118, 40, 42, -70, 150)
            $handlePen.Dispose()
            $steamPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(160, $accent.R, $accent.G, $accent.B), 5)
            $steamPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
            $steamPen.EndCap   = [System.Drawing.Drawing2D.LineCap]::Round
            $g.DrawBezier($steamPen, 106, 92, 96, 74, 118, 66, 108, 44)
            $g.DrawBezier($steamPen, 138, 92, 128, 74, 150, 66, 140, 44)
            $steamPen.Dispose()
        }
        'portal' {
            $w = 11
            $pen = New-Object System.Drawing.Pen($accent, $w)
            $g.DrawArc($pen, 66, 66, 124, 124, 10, 240)
            $g.DrawArc($pen, 84, 84, 88, 88, 180, 220)
            $g.DrawArc($pen, 102, 102, 52, 52, 60, 200)
            $pen.Dispose()
            $g.FillEllipse($accentSolid, 116, 116, 24, 24)
            # sparks
            foreach ($pt in @(@(60, 70), @(196, 64), @(190, 190), @(58, 182))) {
                $g.FillEllipse($accentSolid, [float]$pt[0], [float]$pt[1], 8, 8)
            }
        }
        'note' {
            $g.FillEllipse($accentSolid, 78, 146, 44, 32)
            $stem = New-Object System.Drawing.Pen($accent, 8)
            $g.DrawLine($stem, 120, 152, 120, 52)
            $stem.Dispose()
            $flag = New-Object System.Drawing.Drawing2D.GraphicsPath
            $flag.AddClosedCurve((Points @(
                120, 52, 158, 70, 156, 104, 128, 96,
                150, 84, 132, 66)), 0.4)
            $g.FillPath($accentSolid, $flag)
            $flag.Dispose()
        }
        'cookie' {
            $base2 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 217, 160, 91))
            $g.FillEllipse($base2, 92, 92, 120, 120)
            $chip = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 74, 44, 24))
            $g.FillEllipse($bg, 150, 70, 52, 52)   # bite
            foreach ($c in @(@(112, 122), @(142, 150), @(122, 168), @(152, 116), @(96, 152))) {
                $g.FillEllipse($chip, [float]$c[0], [float]$c[1], 12, 12)
            }
        }
        'crown' {
            $g.FillPolygon($gold, (Points @(
                78, 150, 78, 110, 104, 132, 128, 96,
                152, 132, 178, 110, 178, 150)))
            $g.FillRectangle($gold, 78, 150, 100, 22)
            foreach ($d in @(@(70, 102), @(120, 88), @(170, 102))) {
                $g.FillEllipse($white, [float]$d[0], [float]$d[1], 12, 12)
            }
        }
        'pickaxe' {
            # long wooden handle
            $handle = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 138, 90, 54), 13)
            $handle.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
            $handle.EndCap   = [System.Drawing.Drawing2D.LineCap]::Round
            $g.DrawLine($handle, 162, 196, 106, 62)
            $handle.Dispose()
            # broad curved steel head, perpendicular to the handle
            $state = $g.Save()
            $g.TranslateTransform(128, 128)
            $g.RotateTransform(-23)
            $g.TranslateTransform(-128, -128)
            $head = New-Object System.Drawing.Pen($accent, 15)
            $head.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
            $head.EndCap   = [System.Drawing.Drawing2D.LineCap]::Round
            $g.DrawArc($head, 16, 76, 224, 224, 228, 84)
            $head.Dispose()
            $g.Restore($state)
        }
        'crosshair' {
            $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 255, 71, 87), 10)
            $g.DrawEllipse($pen, 72, 72, 112, 112)
            $g.DrawLine($pen, 128, 48, 128, 92)
            $g.DrawLine($pen, 128, 164, 128, 208)
            $g.DrawLine($pen, 48, 128, 92, 128)
            $g.DrawLine($pen, 164, 128, 208, 128)
            $pen.Dispose()
            $g.FillEllipse($white, 120, 120, 16, 16)
        }
        'compass' {
            $pen = New-Object System.Drawing.Pen($accent, 5)
            $g.DrawEllipse($pen, 68, 68, 120, 120)
            $pen.Dispose()
            $g.FillEllipse($white, 66, 66, 124, 124)
            $ring2 = New-Object System.Drawing.Pen($accent, 4)
            $g.DrawEllipse($ring2, 76, 76, 104, 104)
            $ring2.Dispose()
            $g.FillPolygon($accentSolid, (Points @(
                128, 40, 148, 108, 216, 128, 148, 148,
                128, 216, 108, 148, 40, 128, 108, 108)))
            $g.FillEllipse($dark, 118, 118, 20, 20)
        }
        'star' {
            $pts = New-Object System.Collections.Generic.List[System.Drawing.PointF]
            for ($i = 0; $i -lt 10; $i++) {
                $r = $(if ($i % 2 -eq 0) { 92 } else { 40 })
                $a = ([float](-90 + $i * 36)) * [Math]::PI / 180.0
                $pts.Add((New-Object System.Drawing.PointF(
                    [float](128 + $r * [Math]::Cos($a)),
                    [float](128 + $r * [Math]::Sin($a)))))
            }
            $g.FillPolygon($accentSolid, $pts.ToArray())
        }
        'wheel' {
            for ($i = 0; $i -lt 4; $i++) {
                $g.FillPie($accentSolid, 28, 28, 200, 200, [float](5 + $i * 90), 80)
            }
            $g.FillEllipse($bg, 96, 96, 64, 64)
            $innerPen = New-Object System.Drawing.Pen($accent, 3)
            $g.DrawEllipse($innerPen, 96, 96, 64, 64)
            $innerPen.Dispose()
            $g.FillEllipse($accentSolid, 116, 116, 24, 24)
        }
        default {
            $g.FillEllipse($accentSolid, 84, 84, 88, 88)
        }
    }

    $g.Dispose()
    return $bmp
}

# --- pack sizes into an .ico (classic bitmap entries) ---
function Get-IcoEntry([System.Drawing.Bitmap]$src, [int]$size) {
    $maskRow = [int]([Math]::Ceiling([Math]::Ceiling($size / 8.0) / 4.0) * 4)
    $pixelBytes = $size * $size * 4
    $data = New-Object byte[] (40 + $pixelBytes + $maskRow * $size)
    [BitConverter]::GetBytes(40).CopyTo($data, 0)
    [BitConverter]::GetBytes([int]$size).CopyTo($data, 4)
    [BitConverter]::GetBytes([int]($size * 2)).CopyTo($data, 8)
    [BitConverter]::GetBytes([uint16]1).CopyTo($data, 12)
    [BitConverter]::GetBytes([uint16]32).CopyTo($data, 14)
    [BitConverter]::GetBytes([int]$pixelBytes).CopyTo($data, 20)

    $rect = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
    $bd = $src.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $pixels = New-Object byte[] $pixelBytes
        [System.Runtime.InteropServices.Marshal]::Copy($bd.Scan0, $pixels, 0, $pixelBytes)
        for ($y = 0; $y -lt $size; $y++) {
            [Array]::Copy($pixels, ($size - 1 - $y) * $size * 4, $data, 40 + $y * $size * 4, $size * 4)
        }
    } finally { $src.UnlockBits($bd) }
    return $data
}

$accentColor = Get-AccentColor $Accent
$master = New-MasterBitmap $accentColor

$sizes = @(16, 32, 48, 64, 256)
$entries = @{}
foreach ($s in $sizes) {
    $scaled = New-Object System.Drawing.Bitmap($s, $s)
    $gs = [System.Drawing.Graphics]::FromImage($scaled)
    $gs.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $gs.DrawImage($master, (New-Object System.Drawing.Rectangle(0, 0, $s, $s)))
    $gs.Dispose()
    $entries[$s] = Get-IcoEntry $scaled $s
    $scaled.Dispose()
}

$ms = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($ms)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($s in $sizes) {
    $bytes = $entries[$s]
    $b = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$bytes.Length); $bw.Write([uint32]$offset)
    $offset += $bytes.Length
}
foreach ($s in $sizes) { $bw.BaseStream.Write($entries[$s], 0, $entries[$s].Length) }
$bw.Flush()

$full = [System.IO.Path]::GetFullPath($Out)
New-Item -ItemType Directory -Force -Path (Split-Path $full) | Out-Null
[System.IO.File]::WriteAllBytes($full, $ms.ToArray())
$bw.Dispose(); $ms.Dispose()

# also drop a 256px PNG next to it for quick previewing
$png = [System.IO.Path]::ChangeExtension($full, '.png')
$master.Save($png, [System.Drawing.Imaging.ImageFormat]::Png)
$master.Dispose()
Write-Host "icon: $full"
