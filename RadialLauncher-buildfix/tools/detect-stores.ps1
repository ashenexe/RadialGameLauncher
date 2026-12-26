# Extra stores: GOG, Ubisoft, EA, Battle.net, Xbox, registry, manual. Returns entries for make-game-groups.ps1.
function New-StoreGame($title, $dir, $exe, $uri, $xbox) {
    if (-not ($title -and $exe -and (Test-Path -LiteralPath $exe))) { return }
    $dir = ([string]$dir).Trim('"').TrimEnd('\', '/')
    [pscustomobject]@{ Name = Split-Path $exe -Leaf; FullName = $exe; FolderName = Split-Path $dir -Leaf
        SteamTitle = [string]$title; AppId = $null; IsSteam = $false; LaunchUri = $uri; XboxApp = $xbox
        LinkName = ([string]$title) -replace '[^A-Za-z0-9._-]', '_'; InstallDir = $dir; Store = $true }
}
function Find-MainExe($dir) {
    if (-not ($dir -and (Test-Path -LiteralPath $dir))) { return }
    Get-ChildItem -LiteralPath $dir -Filter '*.exe' -File -Recurse -Depth 3 -EA SilentlyContinue |
        Where-Object { $_.Name -notmatch 'unins|setup|install|crash|redist|helper|launcher|update|anticheat|cleanup|touchup' } |
        Sort-Object Length -Descending | Select-Object -First 1 -ExpandProperty FullName
}
function Get-StoreGames([string]$manualFile) {
    $ea = $null
    $roots = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
             'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
             'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
    # GOG (DLC entries carry dependsOn)
    Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\GOG.com\Games\*' -EA SilentlyContinue |
        Where-Object { -not $_.dependsOn } | ForEach-Object { New-StoreGame $_.gameName $_.path $_.exe $null $null }
    # Ubisoft Connect
    foreach ($k in (Get-ChildItem 'HKLM:\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs' -EA SilentlyContinue)) {
        $d = ([string]$k.GetValue('InstallDir')).TrimEnd('\', '/')
        if ($d) { New-StoreGame (Split-Path $d -Leaf) $d (Find-MainExe $d) "uplay://launch/$($k.PSChildName)/0" $null }
    }
    # EA, Battle.net, and anything else installed under a "Games" folder
    foreach ($u in (Get-ItemProperty $roots -EA SilentlyContinue)) {
        $d = ([string]$u.InstallLocation).Trim('"').TrimEnd('\')
        if (-not ($u.DisplayName -and $d) -or $u.SystemComponent -eq 1) { continue }
        if ($u.DisplayName -match '^(EA app|EA Desktop|Origin|Battle\.net|GOG Galaxy|Ubisoft Connect|Epic|Steam)|Redistributable|Launcher$') { continue }
        $isStore = $u.Publisher -match 'Electronic Arts|Blizzard' -or $u.UninstallString -match 'Battle\.net'
        if ($isStore -or $d -match '\\(\w+ )?Games\\') {
            $icon = (([string]$u.DisplayIcon) -replace ',-?\d+$', '').Trim('"')
            $exe = if ($icon -match '\.exe$' -and $icon -notmatch 'unins|setup') { $icon } else { Find-MainExe $d }
            New-StoreGame $u.DisplayName $d $exe $null $null
        }
    }
    # Xbox / Game Pass
    foreach ($drive in (Get-PSDrive -PSProvider FileSystem)) {
        foreach ($cfg in (Get-ChildItem (Join-Path $drive.Root 'XboxGames\*\Content\MicrosoftGame.config') -EA SilentlyContinue)) {
            try {
                [xml]$x = Get-Content -LiteralPath $cfg.FullName -Raw
                $content = $cfg.DirectoryName
                $id = $x.Game.Identity.Name
                $app = @($x.Game.ExecutableList.Executable)[0]
                $title = $x.Game.ShellVisuals.DefaultDisplayName
                if (-not $title -or $title -like 'ms-resource*') { $title = $cfg.Directory.Parent.Name }
                $pkg = Get-AppxPackage -Name $id -EA SilentlyContinue | Select-Object -First 1
                if ($pkg) {
                    $aid = if ($app.Id) { $app.Id } else { 'Game' }
                    New-StoreGame $title $content (Join-Path $content $app.Name) $null "$($pkg.PackageFamilyName)!$aid"
                }
            } catch {}
        }
    }
    # Manual: [ { "name": "My Game", "exe": "D:\\x\\game.exe" } ]
    if ($manualFile -and (Test-Path $manualFile)) {
        try { foreach ($g in (Get-Content $manualFile -Raw | ConvertFrom-Json)) {
            if ($g.exe) { New-StoreGame $g.name (Split-Path $g.exe -Parent) $g.exe $null $null } } }
        catch { Write-Warning "manual_games.json could not be read" }
    }
}
