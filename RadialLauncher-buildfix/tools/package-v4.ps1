# Package the v4 release zips on the Desktop:
#   RadialLauncher-v4.zip       full repo layout (sources, all tools, docs)
#   RadialLauncher-v4-try.zip   lean try-it pack (exe + bats + core tools)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$src = 'C:\Users\PC\Documents\Default Project\radial-launcher'
$desktop = [Environment]::GetFolderPath('Desktop')
$staging = Join-Path $env:TEMP 'radial-v4-pack'

function Copy2([string]$from, [string]$toDir) {
    $destDir = Split-Path $toDir -Parent
    if (-not (Test-Path $destDir)) { New-Item -ItemType Directory -Force -Path $destDir | Out-Null }
    Copy-Item -LiteralPath $from -Destination $toDir -Force
}

function Zip([string]$folder, [string]$zipPath) {
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    [IO.Compression.ZipFile]::CreateFromDirectory($folder, $zipPath, 'Optimal', $false)
    Write-Host ("created: {0}  ({1:N0} KB)" -f $zipPath, ((Get-Item $zipPath).Length / 1KB))
}

if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }

# ---------------- full pack ----------------
$full = Join-Path $staging 'RadialLauncher-v4'
Copy2 "$src\RadialLauncher.exe"   "$full\RadialLauncher.exe"
Copy2 "$src\README.md"           "$full\README.md"
Copy2 "$src\LICENSE"             "$full\LICENSE"
Copy2 "$src\build.ps1"           "$full\build.ps1"
Copy2 "$src\.gitignore"          "$full\.gitignore"
Copy2 "$src\app.manifest"        "$full\app.manifest"

foreach ($f in 'Config','Icons','Native','Program','RadialWindow','ShellIntegration','WheelView','Voice') {
    Copy2 "$src\src\$f.cs" "$full\src\$f.cs"
}
Copy2 "$src\assets\app.ico" "$full\assets\app.ico"
Copy2 "$src\examples\dark-souls.json" "$full\examples\dark-souls.json"

foreach ($f in @('make-game-groups.ps1','make-genre-ico.ps1','make-icon.ps1',
                 'set-wheel-icon.ps1','Scan folder for games (GUI).ps1',
                 'Drop image here.bat','Theme Studio.ps1','Theme Studio.bat')) {
    Copy2 "$src\tools\$f" "$full\tools\$f"
}
foreach ($f in @('Choose theme.bat','Generate Wheels.bat',
                 'Scan folder for games.bat','Scan folder for games (GUI).bat')) {
    Copy2 "$src\$f" "$full\$f"
}
Zip $full (Join-Path $desktop 'RadialLauncher-v4.zip')

# ---------------- lean try pack ----------------
$try = Join-Path $staging 'RadialLauncher-v4-try'
Copy2 "$src\RadialLauncher.exe"   "$try\RadialLauncher.exe"
Copy2 "$src\README.md"            "$try\README.md"
Copy2 "$src\LICENSE"              "$try\LICENSE"
foreach ($f in @('Choose theme.bat','Generate Wheels.bat',
                 'Scan folder for games.bat','Scan folder for games (GUI).bat')) {
    Copy2 "$src\$f" "$try\$f"
}
foreach ($f in @('make-game-groups.ps1','make-genre-ico.ps1','make-icon.ps1',
                 'Drop image here.bat','Scan folder for games (GUI).ps1',
                 'set-wheel-icon.ps1','Theme Studio.ps1','Theme Studio.bat')) {
    Copy2 "$src\tools\$f" "$try\tools\$f"
}
Copy2 "$src\examples\dark-souls.json" "$try\examples\dark-souls.json"
Zip $try (Join-Path $desktop 'RadialLauncher-v4-try.zip')

Remove-Item $staging -Recurse -Force
