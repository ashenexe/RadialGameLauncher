# Builds RadialLauncher.exe using the C# compiler that ships with Windows (.NET Framework).
# No SDK installs, no Visual Studio, no NuGet.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# Find the .NET Framework C# compiler (ships with Windows 8+).
$csc = $null
$fwDir = $null
$fwCandidates = @(
    "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319",
    "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319",
    "$env:WINDIR\Microsoft.NET\Framework64\v3.5",
    "$env:WINDIR\Microsoft.NET\Framework\v3.5"
)
foreach ($candidate in $fwCandidates) {
    if (Test-Path (Join-Path $candidate 'csc.exe')) { $csc = Join-Path $candidate 'csc.exe'; $fwDir = $candidate; break }
}
if (-not $csc) {
    $fromPath = Get-Command csc.exe -ErrorAction SilentlyContinue
    if ($fromPath) { $csc = $fromPath.Source; $fwDir = Split-Path $fromPath.Source -Parent }
}
if (-not $csc) { throw "csc.exe not found. Install .NET Framework 4.x (ships with Windows 8+)." }

$fwWpf = Join-Path $fwDir 'WPF'
if (-not (Test-Path (Join-Path $fwWpf 'PresentationFramework.dll'))) {
    throw "WPF assemblies not found under $fwDir"
}

# App icon: generate once, reuse forever
$icon = Join-Path $root 'assets\app.ico'
if (-not (Test-Path $icon)) {
    $makeIcon = Join-Path $root 'tools\make-icon.ps1'
    if (Test-Path $makeIcon) { & $makeIcon }
}

$refs = @(
    (Join-Path $fwWpf 'PresentationFramework.dll'),
    (Join-Path $fwWpf 'PresentationCore.dll'),
    (Join-Path $fwWpf 'WindowsBase.dll'),
    (Join-Path $fwDir 'System.Xaml.dll'),
    (Join-Path $fwDir 'System.dll'),
    (Join-Path $fwDir 'System.Core.dll'),
    (Join-Path $fwDir 'System.Drawing.dll'),
    (Join-Path $fwDir 'System.Windows.Forms.dll'),
    (Join-Path $fwDir 'System.Web.Extensions.dll')
)
# voice commands (push-to-talk) - optional on very old systems
$speechRef = Join-Path $fwWpf 'System.Speech.dll'
if (Test-Path $speechRef) { $refs += $speechRef }

$allArgs = @(
    '/nologo'
    '/target:winexe'
    '/platform:anycpu'
    '/optimize+'
    "/win32manifest:$(Join-Path $root 'app.manifest')"
    "/out:$(Join-Path $root 'RadialLauncher.exe')"
)
if (Test-Path $icon) { $allArgs += "/win32icon:$icon" }
$allArgs += ($refs | ForEach-Object { "/r:$_" })
$allArgs += (Get-ChildItem (Join-Path $root 'src') -Filter '*.cs' | ForEach-Object FullName)

& $csc @allArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
Write-Host "Built: $(Join-Path $root 'RadialLauncher.exe')"