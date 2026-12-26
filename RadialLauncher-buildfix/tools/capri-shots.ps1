# One-off: show the capri glitch theme idle, hovered, and mid-launch burst.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace Win32 -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
'@

$exe = 'C:\Users\PC\Documents\Default Project\radial-launcher\RadialLauncher.exe'
$shots = "$env:LOCALAPPDATA\Temp\opencode"
$json = Join-Path $shots 'themes\5-capri.json'

$items = @(
    @('Notepad',        'C:\Windows\System32\notepad.exe'),
    @('Paint',          'C:\Windows\System32\mspaint.exe'),
    @('Calculator',     'C:\Windows\System32\calc.exe'),
    @('Task Manager',   'C:\Windows\System32\Taskmgr.exe'),
    @('File Explorer',  'C:\Windows\explorer.exe'),
    @('Control Panel',  'C:\Windows\System32\control.exe'),
    @('Character Map',  'C:\Windows\System32\charmap.exe'),
    @('Snipping Tool',  'C:\Windows\System32\SnippingTool.exe')
)
$obj = [ordered]@{ group = 'Capri Glitch'; accent = '#FF368C'; theme = 'capri';
                   items = @($items | ForEach-Object { [ordered]@{ label = $_[0]; path = $_[1] } }) }
$obj | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 $json

function Save-Shot([string]$name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap($b.Width, $b.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $g.Dispose()
    $out = Join-Path $shots $name
    $bmp.Save($out)
    $bmp.Dispose()
    Write-Host "shot: $out"
}

function Scale([double]$v) { # 100% DPI assumed for preview purposes
    return [double][Math]::Round($v)
}

# park cursor where the wheel will open
[System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point(960, 520)
Start-Process -FilePath $exe -ArgumentList ('--open', ('"{0}"' -f $json))
Start-Sleep -Milliseconds 1700

# idle shot
Save-Shot '5-capri-idle.png'

# hover a slice (up-right of centre)
[System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point(1105, 400)
Start-Sleep -Milliseconds 600
Save-Shot '6-capri-hover.png'

# launch burst: click, snap mid-burst
[Win32.Native]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)  # left down
Start-Sleep -Milliseconds 60
[Win32.Native]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)  # left up
Start-Sleep -Milliseconds 140
Save-Shot '7-capri-burst.png'

Get-Process RadialLauncher -ErrorAction SilentlyContinue | Stop-Process -Force
