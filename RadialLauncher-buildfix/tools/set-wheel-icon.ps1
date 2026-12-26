# Set a custom icon for a wheel group.
# Usage:
#   .\set-wheel-icon.ps1 -Group "Souls & Sword-Slingers" -Icon "C:\path\to\pic.png"
#   .\set-wheel-icon.ps1 -Json "C:\...\radial.json" -Icon "pic.jpg" -Name "myicon.ico"
# Accepts .png/.jpg/.jpeg/.bmp/.gif/.ico. Images are converted to a multi-size .ico
# (16/32/48/64/256, high-quality resampling, full alpha) so quality is preserved.
param(
    [string]$Group,
    [string]$Json,
    [Parameter(Mandatory = $true)][string]$Icon,
    [string]$Name = 'custom.ico'
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$groupsRoot = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Game Groups'

if (-not $Json) {
    if (-not $Group) { throw "Pass -Group <name> or -Json <path>" }
    $Json = Join-Path (Join-Path $groupsRoot $Group) 'radial.json'
}
if (-not (Test-Path $Json)) { throw "radial.json not found: $Json" }
$dir = Split-Path $Json
if (-not (Test-Path $Icon)) { throw "Icon file not found: $Icon" }

$ext = [IO.Path]::GetExtension($Icon).ToLowerInvariant()
$outName = $Name
if ([IO.Path]::GetExtension($outName) -ne '.ico') { $outName += '.ico' }
$outPath = Join-Path $dir $outName

if ($ext -eq '.ico') {
    Copy-Item -Path $Icon -Destination $outPath -Force
} else {
    # high-quality multi-size conversion
    $src = [System.Drawing.Image]::FromFile($Icon)
    try {
        function Get-IcoEntry2([System.Drawing.Bitmap]$s, [int]$size) {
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
            $bd = $s.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            try {
                $pixels = New-Object byte[] $pixelBytes
                [System.Runtime.InteropServices.Marshal]::Copy($bd.Scan0, $pixels, 0, $pixelBytes)
                for ($y = 0; $y -lt $size; $y++) {
                    [Array]::Copy($pixels, ($size - 1 - $y) * $size * 4, $data, 40 + $y * $size * 4, $size * 4)
                }
            } finally { $s.UnlockBits($bd) }
            return $data
        }
        $sizes = @(16, 32, 48, 64, 256)
        $entries = @{}
        foreach ($sz in $sizes) {
            $scaled = New-Object System.Drawing.Bitmap($sz, $sz)
            $gs = [System.Drawing.Graphics]::FromImage($scaled)
            $gs.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $gs.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $gs.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $gs.DrawImage($src, (New-Object System.Drawing.Rectangle(0, 0, $sz, $sz)))
            $gs.Dispose()
            # ensure 32bpp argb
            $bmp32 = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $g2 = [System.Drawing.Graphics]::FromImage($bmp32)
            $g2.DrawImage($scaled, 0, 0, $sz, $sz)
            $g2.Dispose()
            $scaled.Dispose()
            $entries[$sz] = Get-IcoEntry2 $bmp32 $sz
            $bmp32.Dispose()
        }
        $ms = New-Object System.IO.MemoryStream
        $bw = New-Object System.IO.BinaryWriter($ms)
        $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        foreach ($sz in $sizes) {
            $bytes = $entries[$sz]
            $b = if ($sz -ge 256) { 0 } else { $sz }
            $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
            $bw.Write([uint16]1); $bw.Write([uint16]32)
            $bw.Write([uint32]$bytes.Length); $bw.Write([uint32]$offset)
            $offset += $bytes.Length
        }
        foreach ($sz in $sizes) { $bw.BaseStream.Write($entries[$sz], 0, $entries[$sz].Length) }
        $bw.Flush()
        [System.IO.File]::WriteAllBytes($outPath, $ms.ToArray())
        $bw.Dispose(); $ms.Dispose()
    } finally { $src.Dispose() }
}

# update radial.json "icon" field
$jsonObj = Get-Content $Json -Raw | ConvertFrom-Json
# ConvertFrom-Json returns PSCustomObject; rebuild as ordered hashtable to preserve + set icon
$raw = Get-Content $Json -Raw
# Use regex to set/add "icon" field
if ($raw -match '"icon"\s*:') {
    $raw = [regex]::Replace($raw, '"icon"\s*:\s*"[^"]*"', ('"icon": "{0}"' -f $outName))
} else {
    # insert before "items"
    $raw = $raw -replace '"items"\s*:', ('"icon": "{0}",' + "`n    " + '"items":') -f $outName
}
Set-Content -Encoding UTF8 -Path $Json -Value $raw

Write-Host "icon set: $outPath"
Write-Host "radial.json updated: icon = $outName"
# update the desktop shortcut icon too (if present)
try {
    $grp = (Get-Content $Json -Raw | ConvertFrom-Json).group
    $desktop = [Environment]::GetFolderPath('Desktop')
    if ($desktop) {
        $lnkPath = Join-Path $desktop ("$grp.lnk")
        if (Test-Path $lnkPath) {
            $ws = New-Object -ComObject WScript.Shell
            $sc = $ws.CreateShortcut($lnkPath)
            $sc.IconLocation = "$outPath,0"
            $sc.Save()
            Write-Host "desktop icon updated: $lnkPath"
        }
    }
} catch { Write-Warning ("could not update desktop shortcut: {0}" -f $_.Exception.Message) }

Write-Host "Re-launch the wheel (double-click) to see it."
