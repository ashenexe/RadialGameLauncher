# Read-only: shows why each Epic game is or isn't picked up. Writes a report next to this script.
$report = Join-Path $PSScriptRoot 'epic-report.txt'
& {
    $gen = Join-Path $PSScriptRoot 'make-game-groups.ps1'
    "Generator has Epic support: $([bool](Select-String -LiteralPath $gen -Pattern 'Get-EpicGames' -Quiet))"
    $dirs = @(Join-Path $env:ProgramData 'Epic\EpicGamesLauncher\Data\Manifests')
    foreach ($k in 'HKLM:\SOFTWARE\WOW6432Node\Epic Games\EpicGamesLauncher', 'HKLM:\SOFTWARE\Epic Games\EpicGamesLauncher') {
        $p = (Get-ItemProperty $k -ErrorAction SilentlyContinue).AppDataPath
        if ($p) { $dirs += Join-Path $p 'Manifests' }
    }
    foreach ($d in ($dirs | ForEach-Object { $_.TrimEnd('\') } | Select-Object -Unique)) {
        $files = @(Get-ChildItem $d -Filter '*.item' -File -ErrorAction SilentlyContinue)
        "Folder: $d  (exists: $(Test-Path $d), manifests: $($files.Count))"
        foreach ($f in $files) {
            try {
                $j = Get-Content $f.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
                "  - $($j.DisplayName)"
                "      install=$($j.InstallLocation)"
                "      exe=$($j.LaunchExecutable)"
                "      categories=$($j.AppCategories -join ',')  incomplete=$($j.bIsIncompleteInstall)"
                "      app=$($j.AppName)  maingame=$($j.MainGameAppName)"
                if ($j.InstallLocation -and $j.LaunchExecutable) {
                    "      exe found=$(Test-Path -LiteralPath (Join-Path $j.InstallLocation $j.LaunchExecutable))"
                }
            } catch { "  - $($f.Name): unreadable: $($_.Exception.Message)" }
        }
    }
    $dat = Join-Path $env:ProgramData 'Epic\UnrealEngineLauncher\LauncherInstalled.dat'
    "LauncherInstalled.dat exists: $(Test-Path $dat)"
    if (Test-Path $dat) { (Get-Content $dat -Raw | ConvertFrom-Json).InstallationList | ForEach-Object { "  $($_.AppName) -> $($_.InstallLocation)" } }
} *>&1 | Out-String -Width 300 | Set-Content -Encoding UTF8 $report
Get-Content $report
