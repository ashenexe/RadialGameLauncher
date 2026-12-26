# One-off: render the 4 theme previews so you can pick a look.
$ErrorActionPreference = 'Stop'
$dir   = "$env:LOCALAPPDATA\Temp\opencode\themes"
$shots = "$env:LOCALAPPDATA\Temp\opencode"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$exe = 'C:\Users\PC\Documents\Default Project\radial-launcher\RadialLauncher.exe'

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

$themes = @(
    @{ n = '1-neon';    t = 'neon';    a = '#FF7A2E' },
    @{ n = '2-glass';   t = 'glass';   a = '#5865F2' },
    @{ n = '3-vivid';   t = 'vivid';   a = '#FF4757' },
    @{ n = '4-stealth'; t = 'stealth'; a = '#00E5FF' }
)

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

foreach ($th in $themes) {
    $obj = [ordered]@{
        group  = 'Theme Preview'
        accent = $th.a
        theme  = $th.t
        items  = @($items | ForEach-Object { [ordered]@{ label = $_[0]; path = $_[1] } })
    }
    $jsonPath = Join-Path $dir ($th.n + '.json')
    $obj | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 $jsonPath

    Start-Process -FilePath $exe -ArgumentList ('--open', ('"{0}"' -f $jsonPath))
    Start-Sleep -Milliseconds 1500

    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap($b.Width, $b.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $g.Dispose()
    $out = Join-Path $shots ($th.n + '.png')
    $bmp.Save($out)
    $bmp.Dispose()
    Write-Host "shot: $out"

    Get-Process RadialLauncher -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
}
