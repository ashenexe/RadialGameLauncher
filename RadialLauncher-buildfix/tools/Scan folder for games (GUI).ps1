# GUI folder picker -> scan that folder for games and add them to wheels.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$dlg = New-Object System.Windows.Forms.FolderBrowserDialog
$dlg.Description = 'Select a folder containing games to scan'
$dlg.ShowNewFolderButton = $false
if ($dlg.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { exit 0 }
$folder = $dlg.SelectedPath
$script = Join-Path $PSScriptRoot 'make-game-groups.ps1'
& powershell -NoProfile -ExecutionPolicy Bypass -File $script -Folders $folder
Write-Host ''
Write-Host 'Done. Press any key to close.'
$null = $Host.UI.RawUI.ReadKey('NoEcho,IncludeKeyDown')