# Generates radial game wheels from the game shortcuts on your desktop and installed Steam games.
#  - Desktop shortcuts STAY where they are (nothing is moved or deleted)
#  - Each genre becomes   <Documents>\Game Groups\<Name>\radial.json  pointing at the
#    original shortcut paths
#  - One wheel icon is placed on the desktop for the hub ("Games.lnk").
#    Double-clicking an icon opens its wheel at the cursor.
#  - Every wheel gets its own genre glyph icon and theme.
param([string]$Theme = 'glass', [switch]$ForceIcons, [string[]]$Folders, [switch]$NoPick)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$exe = Join-Path $PSScriptRoot '..\RadialLauncher.exe'
if (-not (Test-Path $exe)) { throw "RadialLauncher.exe not found - run build.ps1 first" }

$desktop    = [Environment]::GetFolderPath('Desktop')
$publicDesk = Join-Path $env:PUBLIC 'Desktop'
$groupsRoot = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Game Groups'

# ---------------------------------------------------------------- scan desktop shortcuts
$desktopShortcuts = @()
foreach ($dir in @($desktop, $publicDesk)) {
    if (Test-Path $dir) {
        $desktopShortcuts += Get-ChildItem $dir -Filter '*.lnk' -ErrorAction SilentlyContinue |
            Where-Object { -not ($_.Attributes -band [IO.FileAttributes]::Hidden) }
    }
}
$desktopShortcuts = $desktopShortcuts | Sort-Object FullName -Unique
Write-Host ("Found {0} shortcuts on the desktop." -f $desktopShortcuts.Count)

# ---------------------------------------------------------------- auto-scan Steam libraries for all installed games
$skipExe = @('unins','setup','install','update','updater','vcredist','directx','redist','crash','reporter',
             'helper','config','settings','editor','tool','commonredist','prereq','support','dotnet','dxsetup',
             'oalinst','physx','ue4prereq','vc_redist','battleye','easyanticheat','punkbuster','activation',
             'register','keygen','elementviewer','stockfish','vconsole2','benchmark','dedicated','server',
             'language\.changer','prelauncher')

$steamLibFolders = @()
$sp = $null
try { $sp = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath } catch {}
if (-not $sp -or -not (Test-Path $sp)) { foreach ($c in @('C:\Program Files (x86)\Steam','C:\Program Files\Steam')) { if (Test-Path $c) { $sp = $c; break } } }
if ($sp -and (Test-Path $sp)) {
    $steamLibFolders = @($sp)
    $lf = Join-Path $sp 'steamapps\libraryfolders.vdf'
    if (Test-Path $lf) {
        try {
            $content = Get-Content $lf -Raw
            foreach ($m in [regex]::Matches($content, '"path"\s+"([^"]+)"')) {
                $p = $m.Groups[1].Value -replace '\\\\', '\'
                if (Test-Path $p) { $steamLibFolders += $p }
            }
        } catch {}
    }
    $steamLibFolders = $steamLibFolders | Select-Object -Unique
}

$steamManifestGames = @()
$steamManifestByFolder = @{}
$steamManifestByName   = @{}
$steamManifestByAppId  = @{}

foreach ($lib in $steamLibFolders) {
    $appsDir = Join-Path $lib 'steamapps'
    $commonDir = Join-Path $appsDir 'common'
    if (-not (Test-Path $appsDir) -or -not (Test-Path $commonDir)) { continue }

    $manifests = Get-ChildItem $appsDir -Filter 'appmanifest_*.acf' -ErrorAction SilentlyContinue
    foreach ($m in $manifests) {
        try {
            $text = Get-Content $m.FullName -Raw
            $appid = $null; $name = $null; $idir = $null
            if ($text -match '"appid"\s+"(\d+)"') { $appid = $Matches[1] }
            if ($text -match '"name"\s+"([^"]+)"') { $name = $Matches[1] }
            if ($text -match '"installdir"\s+"([^"]+)"') { $idir = $Matches[1] }
            if (-not ($appid -and $name -and $idir)) { continue }

            # Skip steam tools, redistributables, wallpaper engine
            if ($appid -in @('228980', '1391110', '431960') -or $name -match 'redistributable|steamworks|wallpaper engine') { continue }

            $gameFolder = Join-Path $commonDir $idir
            if (-not (Test-Path $gameFolder)) { continue }

            $steamManifestByName[$name.ToLowerInvariant()] = @{ Name = $name; AppId = $appid; Folder = $idir; Path = $gameFolder }
            $steamManifestByFolder[$idir.ToLowerInvariant()] = @{ Name = $name; AppId = $appid; Folder = $idir; Path = $gameFolder }
            $steamManifestByAppId[$appid] = $name

            # Find best executable
            $rootExes = Get-ChildItem $gameFolder -Filter '*.exe' -File -ErrorAction SilentlyContinue
            $validRoot = @()
            foreach ($re in $rootExes) {
                $rn = $re.Name.ToLowerInvariant()
                $skip = $false
                foreach ($se in $skipExe) { if ($rn -match $se) { $skip = $true; break } }
                if (-not $skip) { $validRoot += $re }
            }

            $bestExe = $null
            if ($validRoot.Count -gt 0) {
                $normIdir = ($idir -replace '[^a-zA-Z0-9]', '').ToLower()
                foreach ($ve in $validRoot) {
                    $normBase = ($ve.BaseName -replace '[^a-zA-Z0-9]', '').ToLower()
                    if ($normBase -eq $normIdir) { $bestExe = $ve; break }
                }
                if (-not $bestExe) {
                    $bestExe = $validRoot | Sort-Object Length -Descending | Select-Object -First 1
                }
            } else {
                # Look into subdirectories (e.g. Binaries\Win64, bin\x64)
                $subExes = Get-ChildItem $gameFolder -Recurse -Filter '*.exe' -Depth 4 -File -ErrorAction SilentlyContinue
                $validSub = @()
                foreach ($se in $subExes) {
                    $sn = $se.Name.ToLowerInvariant()
                    if ($se.FullName -match '\\(streamingassets|tools|directx|redist|_commonredist)\\') { continue }
                    $skip = $false
                    foreach ($sk in $skipExe) { if ($sn -match $sk) { $skip = $true; break } }
                    if (-not $skip -and $se.Length -gt 50KB) { $validSub += $se }
                }
                if ($validSub.Count -gt 0) {
                    $bestExe = $validSub | Sort-Object { ($_.Name -match 'shipping'), $_.Length } -Descending | Select-Object -First 1
                }
            }

            if ($bestExe) {
                $steamManifestGames += [pscustomobject]@{
                    Name       = $bestExe.Name
                    FullName   = $bestExe.FullName
                    FolderName = $idir
                    SteamTitle = $name
                    AppId      = $appid
                    IsSteam    = $true
                }
            }
        } catch {}
    }
}
Write-Host ("Detected {0} installed Steam games from libraries." -f $steamManifestGames.Count)

# ---------------------------------------------------------------- scan extra folders for games
$folderExes = @()
if ($Folders) {
    foreach ($f in $Folders) {
        if (-not (Test-Path $f)) { Write-Warning "Folder not found: $f"; continue }
        Write-Host ("Scanning folder: {0}" -f $f)

        $rawFound = Get-ChildItem $f -Recurse -Filter '*.exe' -EA SilentlyContinue -Depth 5
        $byGame = @{}
        foreach ($e in $rawFound) {
            $n = $e.Name.ToLowerInvariant()
            $skip = $false
            foreach ($s in $skipExe) { if ($n -match $s) { $skip = $true; break } }
            if ($e.FullName -match '\\(redist|tools|support|_commonredist|directx|streamingassets)\\') { $skip = $true }
            if ($skip) { continue }

            $rel = $e.FullName.Substring($f.Length).TrimStart('\')
            $parts = $rel -split '\\'
            $gameKey = $parts[0]
            if ($parts.Count -ge 3 -and $parts[0] -eq 'steamapps' -and $parts[1] -eq 'common') {
                $gameKey = $parts[2]
            }

            if (-not $byGame.ContainsKey($gameKey)) { $byGame[$gameKey] = @() }
            $byGame[$gameKey] += $e
        }

        foreach ($gk in $byGame.Keys) {
            $exes = $byGame[$gk]
            $best = $null
            foreach ($e in $exes) {
                if ($e.BaseName -ieq $gk) { $best = $e; break }
            }
            if (-not $best) {
                $best = $exes | Sort-Object Length -Descending | Select-Object -First 1
            }
            if ($best) {
                $folderExes += [pscustomobject]@{
                    Name       = $best.Name
                    FullName   = $best.FullName
                    FolderName = $gk
                    SteamTitle = $null
                    AppId      = $null
                    IsSteam    = $false
                }
            }
        }
        Write-Host ("  added $($byGame.Count) games")
    }
}

# Apps / launchers / tools that are NOT games: excluded from wheels entirely
$exclude = @(
    '^games(\.lnk)?$', '\bantigravity\b', '^ea(\.lnk)?$', '\bea\s*app\b',
    'steam', 'discord', 'chrome', 'brave', 'firefox', 'opera', 'edge', 'explorer',
    'epic\s*games', 'epicgames', 'riot\s*client', 'ubisoft', 'battle\.net', 'battlenet',
    'gog\s*galaxy', 'xbox', 'origin', 'blizzard',
    'spotify', 'anki', '\bzoom\b', '\bteams\b', 'telegram', 'whatsapp', 'pinterest', 'twitter',
    'instagram', 'reddit', '\bslack\b', 'notion', 'obsidian', '\bvscode\b', '\bvisual\s*studio\b',
    'opencode', 'capcut', 'davinci', '\bobs\b', 'wallpaper', 'rainmeter', 'cheat\s*engine',
    'wemod', '\bvpn\b', 'control\s*panel', 'recycle', 'onedrive', 'dropbox', 'itunes',
    '\bnotepad\b', '\bcalculator\b', '\bpaint\b', 'snipping', 'powershell', 'command\s*prompt',
    'openicons', 'lm\s*studio',
    'aseprite', 'krita', 'opentoonz', 'lonelyscreen', 'radmin', 'revo', 'smart\s*view',
    'ugee', 'stream\s*dock', 'voicemod', 'userbenchmark', 'kodi', 'internet\s*download',
    'goodnotes', '\bmemo\b', 'chatgpt', 'flocus', 'crystaldisk', '\bcapri\b',
    '\btlauncher\b', 'hytale\s*launcher', 'plutonium', 'prelauncher', 'deadlock\s*mod',
    'wallpaper\s*engine', 'steamworks\s*common', 'spacewar', 'redistribut', 'appid_',
    'echo\s*mates\s*demo', 'installer', 'unins000', 'crash\s*reporter',
    'any\s*video\s*converter', 'exit\s*lag', 'project\s*lightning',
    'vcredist', 'directx', '\bdotnet\b', '\.net\s*framework',
    'adobe', '\boffice\b', '\bword\b', '\bexcel\b', '\bpowerpoint\b', '\boutlook\b', '\bonenote\b',
    'photoshop', 'illustrator', 'premiere', 'after\s*effects', 'lightroom',
    'blender', 'unity\s*hub', 'unreal\s*engine', 'godot',
    'android\s*studio', 'intellij', 'pycharm', 'webstorm', 'rider',
    '\bgit\b', 'github', '\bnode\b', '\bpython\b', '\bjava\b', '\bjdk\b', '\bjre\b',
    'docker', 'vmware', 'virtualbox', 'parallels',
    'antivirus', 'malwarebytes', 'defender', 'ccleaner',
    '7-zip', 'winrar', 'bandizip', 'peazip',
    '\bvlc\b', '\bmpv\b', 'potplayer', 'foobar', '\baimp\b', 'musicbee',
    'obs\s*studio', 'streamlabs', 'xsplit', 'handbrake',
    'qbittorrent', 'utorrent', 'transmission',
    'putty', 'winscp', 'filezilla', 'cyberduck',
    'wireshark', 'nmap', 'postman', 'insomnia',
    'terminal', '\bcmd\b',
    'task\s*manager', '\bcamera\b',
    '\bmail\b', '\bcalendar\b', '\bmaps\b', '\bweather\b', '\bnews\b',
    'game\s*bar', 'gamebar',
    # windows built-in apps
    'microsoft\s*store', 'movies\s*&\s*tv', 'media\s*player', 'groove',
    'widgets', 'copilot', 'phone\s*link', 'your\s*phone', 'to\s*do', 'sticky\s*notes',
    'feedback\s*hub', 'get\s*help', '\btips\b', 'paint\s*3d', 'wordpad',
    'character\s*map', 'windows\s*security', 'settings', 'cortana', 'clipchamp',
    'sound\s*recorder', 'voice\s*recorder', 'steps\s*recorder', 'magnifier',
    'narrator', 'snip\s*&\s*sketch', 'mixed\s*reality', 'hololens',
    # more launchers / game clients (the client itself is not a game)
    'rockstar', '\bitch\b', 'itch\.io', 'playnite', 'heroic', 'amazon\s*games',
    'prime\s*gaming', 'playstation', 'paradox\s*launcher', 'pdx\s*launcher',
    '2k\s*launcher', 'curseforge', 'modrinth', 'atlauncher', 'prism\s*launcher',
    'technic\s*launcher', 'feed\s*the\s*beast', '\bftb\b', 'hoyoplay', 'bethesda',
    'activision', 'humble', 'legacy\s*games', 'penguin\s*plugins', 'plitch', 'mranti',
    # nvidia / gpu / hardware utilities
    '\bnvidia\b', 'geforce', 'afterburner', 'riva\s*tuner', '\brtss\b',
    'adrenalin', 'radeon', '\bamd\b', 'armoury\s*crate', 'ai\s*suite',
    'ryzen\s*master', 'cpu-?z', 'gpu-?z', 'hwinfo', 'hwmonitor', 'msi\s*center',
    'icue', 'g\s*hub', 'steelseries', 'evga\s*precision', 'trixx',
    'nzxt', 'omen\s*gaming', 'alienware\s*command', 'legion\s*zone', 'lenovo\s*vantage',
    'dell\s*support', 'hp\s*support', 'my\s*asus', 'dragon\s*center'
)

# patterns applied ONLY to desktop shortcuts - never to entries that carry a real
# Steam title / folder name, so vetted games like Outlast (OutlastLauncher.exe) survive
$excludeLnk = @(
    '\blauncher$', 'vortex', 'synapse', 'heroic', 'photos'
)

# ---------------------------------------------------------------- Epic Games detection
# Reads installed-game manifests (*.item) from the Epic launcher. The default
# ProgramData folder can be empty on newer Epic launcher builds; in that case the real
# data lives under the launcher's AppDataPath (from the registry): import-scan
# *.item files and the installations.jsonl state log. LauncherInstalled.dat is used
# as a last-resort fallback.
function Get-EpicRegistryAppDataPaths {
    $paths = @()
    foreach ($rk in @(
        'HKLM:\SOFTWARE\WOW6432Node\Epic Games\EpicGamesLauncher',
        'HKLM:\SOFTWARE\Epic Games\EpicGamesLauncher',
        'HKCU:\Software\Epic Games\EpicGamesLauncher'
    )) {
        try {
            $props = Get-ItemProperty -LiteralPath $rk -ErrorAction Stop
            if ($props.PSObject.Properties['AppDataPath'] -and $props.AppDataPath) {
                $p = ([string]$props.AppDataPath).Trim().Trim('"')
                if ($p -and (Test-Path -LiteralPath $p -PathType Container)) {
                    if ($paths -notcontains $p) { $paths += $p }
                }
            }
        } catch { }
    }
    return $paths
}

function Resolve-EpicExePath([string]$installDir, [string]$launchExe) {
    if (-not $installDir -or -not $launchExe) { return $null }
    if (-not (Test-Path -LiteralPath $installDir -PathType Container)) { return $null }
    $rel = $launchExe.Trim().Trim('"')
    if (-not $rel) { return $null }
    $rel = $rel -replace '/', '\'
    $candidate = $rel
    if (-not [IO.Path]::IsPathRooted($candidate)) {
        $candidate = Join-Path $installDir $candidate
    }
    if (Test-Path -LiteralPath $candidate -PathType Leaf) {
        try { return [IO.Path]::GetFullPath($candidate) } catch { return $candidate }
    }
    return $null
}

function Get-EpicCleanLabel([string]$displayName, [string]$exePath, [string]$installDir) {
    if ($displayName -and $displayName.Trim()) { return $displayName.Trim() }
    $base = ''
    if ($exePath) { $base = [IO.Path]::GetFileNameWithoutExtension($exePath) }
    if ($base) {
        $base = ($base -replace '([-_ ]?(win64|win32|shipping|launcher|client))+$', '').Trim()
    }
    if (-not $base -or $base.Length -le 2 -or $base -match '^(game|launch|play|start|shipping)$') {
        if ($installDir) { $base = Split-Path -Path $installDir -Leaf }
    }
    if (-not $base -and $exePath) { $base = [IO.Path]::GetFileNameWithoutExtension($exePath) }
    return $base
}

function Find-EpicExeInDir([string]$installDir) {
    if (-not $installDir -or -not (Test-Path -LiteralPath $installDir -PathType Container)) { return $null }
    $exes = @(Get-ChildItem -LiteralPath $installDir -Filter '*.exe' -File -ErrorAction SilentlyContinue)
    $valid = @()
    foreach ($e in $exes) {
        $n = $e.Name.ToLowerInvariant()
        $skip = $false
        foreach ($sk in $skipExe) { if ($n -match $sk) { $skip = $true; break } }
        if (-not $skip) { $valid += $e }
    }
    if ($valid.Count -eq 0) { return $null }
    $folderNorm = ((Split-Path -Path $installDir -Leaf) -replace '[^a-zA-Z0-9]', '').ToLowerInvariant()
    $best = $null
    foreach ($e in $valid) {
        $baseNorm = ($e.BaseName -replace '[^a-zA-Z0-9]', '').ToLowerInvariant()
        if ($folderNorm -and $baseNorm -eq $folderNorm) { $best = $e; break }
    }
    if (-not $best) { $best = $valid | Sort-Object Length -Descending | Select-Object -First 1 }
    if ($best) { return $best.FullName }
    return $null
}

function New-EpicGameEntry([string]$label, [string]$exePath, [string]$installDir, [string]$ns, [string]$itemId, [string]$appName) {
    if (-not $label) { $label = Get-EpicCleanLabel '' $exePath $installDir }
    $url = "com.epicgames.launcher://apps/${ns}%3A${itemId}%3A${appName}?action=launch&silent=true"
    return [pscustomobject]@{
        Name            = $label
        FullName        = $exePath
        FolderName      = $null
        SteamTitle      = $null
        AppId           = $null
        IsSteam         = $false
        IsEpic          = $true
        EpicDisplayName = $label
        EpicNamespace   = $ns
        EpicItemId      = $itemId
        EpicAppName     = $appName
        EpicExe         = $exePath
        EpicInstallDir  = $installDir
        EpicUrl         = $url
    }
}

function Get-EpicGames {
    $found = @()
    $handled = @{}          # "namespace|itemid" (lowercase) -> decision
    $seenExe = @{}          # lowercase exe path -> already added

    $programData = $env:ProgramData
    if (-not $programData) { $programData = 'C:\ProgramData' }
    $primaryDir = Join-Path $programData 'Epic\EpicGamesLauncher\Data\Manifests'
    $appDataPaths = @(Get-EpicRegistryAppDataPaths)

    # Collect candidate *.item directories (primary + launcher AppDataPath locations)
    $manifestDirs = @($primaryDir)
    foreach ($ap in $appDataPaths) {
        $manifestDirs += (Join-Path $ap 'Manifests')
        $manifestDirs += (Join-Path $ap 'Data\Manifests')
        $manifestDirs += (Join-Path $ap 'import-scan\v1-items')
    }
    if ($env:LOCALAPPDATA) {
        $manifestDirs += (Join-Path $env:LOCALAPPDATA 'com.epicgames.eglv2\import-scan\v1-items')
    }
    $manifestDirs = @($manifestDirs | Where-Object { $_ } | Select-Object -Unique)

    $primaryCount = 0
    if (Test-Path -LiteralPath $primaryDir -PathType Container) {
        $primaryCount = @(Get-ChildItem -LiteralPath $primaryDir -Filter '*.item' -File -ErrorAction SilentlyContinue).Count
    }
    if ($primaryCount -eq 0) {
        Write-Host ("[Epic] No .item manifests in {0}; checking registry AppDataPath / LauncherInstalled.dat." -f $primaryDir)
    } else {
        Write-Host ("[Epic] {0} .item manifest(s) in {1}" -f $primaryCount, $primaryDir)
    }

    $itemFiles = @()
    foreach ($md in $manifestDirs) {
        if (-not (Test-Path -LiteralPath $md -PathType Container)) { continue }
        $files = @(Get-ChildItem -LiteralPath $md -Filter '*.item' -File -ErrorAction SilentlyContinue)
        if ($files.Count -eq 0) { continue }
        if ($md -ne $primaryDir) { Write-Host ("[Epic] manifests found in {0} ({1})" -f $md, $files.Count) }
        $itemFiles += $files
    }
    $itemFiles = @($itemFiles | Sort-Object FullName -Unique)

    foreach ($file in $itemFiles) {
        $j = $null
        try {
            $j = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        } catch {
            Write-Host ("[Epic] - {0}: unreadable manifest JSON" -f $file.Name)
            continue
        }
        $label = [string]$j.DisplayName
        if (-not $label) { $label = $file.BaseName }
        $ns = [string]$j.CatalogNamespace
        $itemId = [string]$j.CatalogItemId
        $app = [string]$j.AppName
        $installDir = [string]$j.InstallLocation
        $key = ''
        if ($ns -and $itemId) { $key = ($ns + '|' + $itemId).ToLowerInvariant() }
        if ($key) { $handled[$key] = 'Seen' }

        if ($j.bIsIncompleteInstall -eq $true) {
            Write-Host ("[Epic] - {0}: skipped (incomplete install)" -f $label)
            if ($key) { $handled[$key] = 'Incomplete' }
            continue
        }
        $cats = @()
        if ($j.AppCategories) {
            $cats = @($j.AppCategories | Where-Object { $_ } | ForEach-Object { ([string]$_).ToLowerInvariant() })
        }
        $mainNs = [string]$j.MainGameCatalogNamespace
        $mainItem = [string]$j.MainGameCatalogItemId
        $mainApp = [string]$j.MainGameAppName
        if ($mainNs -or $mainItem -or $mainApp) {
            Write-Host ("[Epic] - {0}: skipped (DLC/add-on linked to a main game)" -f $label)
            if ($key) { $handled[$key] = 'Dlc' }
            continue
        }
        $badCat = $null
        foreach ($bc in @('dlc','addon','addons','add-on','add-ons','plugin','plugins','expansion','expansions','mod','mods')) {
            if ($cats -contains $bc) { $badCat = $bc; break }
        }
        if ($badCat) {
            Write-Host ("[Epic] - {0}: skipped (DLC/add-on category '{1}')" -f $label, $badCat)
            if ($key) { $handled[$key] = 'Dlc' }
            continue
        }
        if ($cats -notcontains 'games') {
            $catText = if ($cats.Count -gt 0) { $cats -join ',' } else { 'none' }
            Write-Host ("[Epic] - {0}: skipped (not a game; AppCategories={1})" -f $label, $catText)
            if ($key) { $handled[$key] = 'NotGame' }
            continue
        }
        if (-not $ns -or -not $itemId -or -not $app) {
            Write-Host ("[Epic] - {0}: skipped (missing catalog namespace/item/app name)" -f $label)
            continue
        }
        $relExe = [string]$j.LaunchExecutable
        $exe = Resolve-EpicExePath $installDir $relExe
        if (-not $exe) {
            $where = if ($relExe) { Join-Path $installDir $relExe } else { $installDir }
            Write-Host ("[Epic] - {0}: skipped (game exe missing: {1})" -f $label, $where)
            if ($key) { $handled[$key] = 'MissingExe' }
            continue
        }
        $exeKey = $exe.ToLowerInvariant()
        if ($seenExe.ContainsKey($exeKey)) { if ($key) { $handled[$key] = 'Accepted' }; continue }
        $seenExe[$exeKey] = $true
        if ($key) { $handled[$key] = 'Accepted' }
        $found += (New-EpicGameEntry $label $exe $installDir $ns $itemId $app)
        Write-Host ("[Epic] + {0}: accepted -> {1} (launch: {2})" -f $label, $exe, $app)
    }

    # installations.jsonl (new Epic launcher state log: complete/deleted installs)
    $jsonlFiles = @()
    foreach ($ap in $appDataPaths) {
        $jf = Join-Path $ap 'installations.jsonl'
        if ((Test-Path -LiteralPath $jf -PathType Leaf) -and ($jsonlFiles -notcontains $jf)) { $jsonlFiles += $jf }
    }
    foreach ($jf in $jsonlFiles) {
        $order = New-Object System.Collections.Generic.List[string]
        $states = @{}
        foreach ($line in [IO.File]::ReadAllLines($jf)) {
            if (-not $line -or -not $line.Trim()) { continue }
            $rec = $null
            try { $rec = $line | ConvertFrom-Json } catch { continue }
            if (-not $rec -or -not $rec.PSObject.Properties['installationId']) { continue }
            $iid = [string]$rec.installationId
            if (-not $iid) { continue }
            if (-not $states.ContainsKey($iid)) {
                $order.Add($iid)
                $states[$iid] = @{ _deleted = $false }
            }
            $st = $states[$iid]
            if ($rec.PSObject.Properties['deleted'] -and $rec.deleted -eq $true) {
                $st._deleted = $true
                continue
            }
            $st._deleted = $false
            foreach ($prop in $rec.PSObject.Properties) {
                if ($prop.Name -eq 'deleted') { continue }
                $st[$prop.Name] = $prop.Value
            }
        }
        foreach ($iid in $order) {
            $st = $states[$iid]
            $ns = [string]$st['namespace']
            $itemId = [string]$st['itemId']
            $app = [string]$st['artifactId']
            $dir = [string]$st['dir']
            $lexe = [string]$st['launchExecutable']
            $key = ''
            if ($ns -and $itemId) { $key = ($ns + '|' + $itemId).ToLowerInvariant() }
            $guessExe = ''
            if ($lexe) { $guessExe = [IO.Path]::GetFileName(($lexe -replace '/', '\')) }
            $guess = Get-EpicCleanLabel '' $guessExe $dir
            if (-not $guess) { $guess = $iid }
            if ($st._deleted) {
                # tombstone for this installationId only - a newer installation of the
                # same game has its own installationId and must still be evaluated
                continue
            }
            if (-not $ns -or -not $itemId -or -not $app) {
                Write-Host ("[Epic] . {0}: skipped (incomplete install record in installations.jsonl)" -f $guess)
                continue
            }
            if ($handled.ContainsKey($key)) {
                $prev = $handled[$key]
                # .item said incomplete, but the state log says it finished installing
                if (-not ($prev -eq 'Incomplete' -and $st['complete'] -eq $true)) { continue }
            }
            if ($st['complete'] -ne $true) {
                Write-Host ("[Epic] . {0}: skipped (incomplete install; installations.jsonl)" -f $guess)
                $handled[$key] = 'Incomplete'
                continue
            }
            $exe = Resolve-EpicExePath $dir $lexe
            if (-not $exe) {
                Write-Host ("[Epic] . {0}: skipped (game exe missing: {1})" -f $guess, (Join-Path $dir $lexe))
                $handled[$key] = 'MissingExe'
                continue
            }
            if ($guess -match '^(epic games( launcher)?|unreal engine.*)$') {
                Write-Host ("[Epic] . {0}: skipped (not a game)" -f $guess)
                $handled[$key] = 'NotGame'
                continue
            }
            $exeKey = $exe.ToLowerInvariant()
            if ($seenExe.ContainsKey($exeKey)) { $handled[$key] = 'Accepted'; continue }
            $seenExe[$exeKey] = $true
            $handled[$key] = 'Accepted'
            $found += (New-EpicGameEntry $guess $exe $dir $ns $itemId $app)
            Write-Host ("[Epic] + {0}: accepted -> {1} (installations.jsonl)" -f $guess, $exe)
        }
    }

    # LauncherInstalled.dat fallback (legacy launcher install list; no category metadata)
    $lid = Join-Path $programData 'Epic\UnrealEngineLauncher\LauncherInstalled.dat'
    if (Test-Path -LiteralPath $lid -PathType Leaf) {
        try {
            $dat = Get-Content -LiteralPath $lid -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($e in @($dat.InstallationList)) {
                if (-not $e) { continue }
                $ns = [string]$e.NamespaceId
                $itemId = [string]$e.ItemId
                $app = [string]$e.AppName
                if (-not $app) { $app = [string]$e.ArtifactId }
                $dir = [string]$e.InstallLocation
                $key = ''
                if ($ns -and $itemId) { $key = ($ns + '|' + $itemId).ToLowerInvariant() }
                if (-not $ns -or -not $itemId -or -not $app) { continue }
                if ($handled.ContainsKey($key)) { continue }
                $handled[$key] = 'Seen'
                $exe = Find-EpicExeInDir $dir
                $label = Get-EpicCleanLabel '' $exe $dir
                if (-not $label) { $label = $app }
                $excluded = $false
                $low = $label.ToLowerInvariant()
                foreach ($ex in $exclude) { if ($low -match $ex) { $excluded = $true; break } }
                if ($excluded) {
                    Write-Host ("[Epic] - {0}: skipped (LauncherInstalled.dat, excluded app)" -f $label)
                    $handled[$key] = 'NotGame'
                    continue
                }
                if (-not $exe) {
                    Write-Host ("[Epic] - {0}: skipped (LauncherInstalled.dat, game exe missing in {1})" -f $label, $dir)
                    $handled[$key] = 'MissingExe'
                    continue
                }
                $exeKey = $exe.ToLowerInvariant()
                if ($seenExe.ContainsKey($exeKey)) { $handled[$key] = 'Accepted'; continue }
                $seenExe[$exeKey] = $true
                $handled[$key] = 'Accepted'
                $found += (New-EpicGameEntry $label $exe $dir $ns $itemId $app)
                Write-Host ("[Epic] + {0}: accepted -> {1} (LauncherInstalled.dat)" -f $label, $exe)
            }
        } catch {
            Write-Host ("[Epic] LauncherInstalled.dat unreadable: {0}" -f $_.Exception.Message)
        }
    }

    Write-Host ("Detected {0} installed Epic games." -f $found.Count)
    return @($found)
}

$epicGames = @(Get-EpicGames)

# Combine all scanned items (desktop shortcuts, Steam library, extra folders, Epic Games)
$scanned = @()
foreach ($d in $desktopShortcuts) {
    $scanned += [pscustomobject]@{
        Name       = $d.Name
        FullName   = $d.FullName
        FolderName = $null
        SteamTitle = $null
        AppId      = $null
        IsSteam    = $false
    }
}
$scanned += $steamManifestGames
$scanned += $folderExes
$scanned += $epicGames
$scanned = $scanned | Sort-Object FullName -Unique

# genre -> accent + keywords (checked in the order of $catOrder, first match wins)
$cats = [ordered]@{
    'Zelda & Classics'       = @{ accent = '#7986CB'; kw = @(
        'zelda', 'ocarina', 'breath of the wild', 'tears of the kingdom', 'skyward',
        'twilight princess', 'echoes of wisdom' ) }
    'Persona Vault'          = @{ accent = '#E040FB'; kw = @(
        '\bp3r\b', '\bp4g\b', '\bp5s\b', '\bp5r\b', '\bp5t\b', '\bp3p\b', '\bp4a\b', '\bp4au\b', 'persona' ) }
    'Souls & Sword-Slingers' = @{ accent = '#FF7A2E'; kw = @(
        'dark souls', 'darksouls', '\bds[1-3]\b', 'elden ring', 'nightreign', 'sekiro', 'lies of p',
        '\blops?\b', 'nioh', 'lords of the fallen', 'code vein', 'the surge', 'remnant',
        'wukong', 'black myth', 'bloodborne', 'yharnam', 'khazan', 'berserker',
        'stellar blade', 'demon.?s?\s*souls' ) }
    'Horror Nights'          = @{ accent = '#A4262C'; kw = @(
        'outlast', 'phasmophobia', 'lethal company', 'little nightmares', 'amnesia',
        'resident evil', '\bbiohazard\b', '\bre[1-8]\b', 'fear ', 'iron lung', 'mortuary', 'darkwood', 'visage',
        'devour', 'dying light', 'chilla', 'puppet combo', 'sally face', 'omori',
        'sirenhead', 'faith', 'dead space', 'signalis', 'silent hill', 'backrooms',
        'miside', 'mouthwash', 'mouth\s*washing', 'shiftatmidnight', 'still wakes', 'remnant', 'alan wake',
        'carrion', 'bendy' ) }
    'Action & Combat'        = @{ accent = '#FFB300'; kw = @(
        'bayonetta', 'dmc', 'devil may cry', 'batman', 'arkham', 'spider-man', 'spider man', 'miles morales',
        'metal shell', 'asbr', 'jojo', 'dishonored', 'god of war', '\bgow\b', 'nier', 'metal gear', '\bmgs\b',
        'sleeping dogs', 'hitman' ) }
    'Party & Co-op'          = @{ accent = '#8D6E63'; kw = @(
        'gang beasts', 'jackbox', '\brepo\b', 'content warning', 'plat ', 'a way out', 'it takes two',
        'pico park', 'supermarket together', 'sos ops', 'tank team' ) }
    'Chill & Story'          = @{ accent = '#64B5F6'; kw = @(
        'stardew', 'unpacking', 'firewatch', 'life is strange', 'afterlove',
        'seven days', 'untilthen', 'until then', 'refind', 'captain spirit', 'stanley parable', 'beginners guide' ) }
    'Roguelikes'             = @{ accent = '#B388FF'; kw = @(
        'hades', 'dead cells', 'slay the spire', 'cult of the lamb', 'risk of rain', '\bror\b',
        'isaac', 'noita', 'spelunky', 'gungeon', 'vampire survivors', 'balatro',
        'loop hero', '\bftl\b', 'skul', 'till dawn', 'rogue legacy', 'dome keeper',
        'peglin', 'neon abyss', 'returnal', 'brotato', 'stacklands', 'holocure',
        'death must die', 'synthetik' ) }
    'Rhythm Freaks'          = @{ accent = '#00D0FF'; kw = @(
        '\bosu\b', 'muse dash', 'hatsune miku', 'taiko', 'beat saber', 'project diva',
        'geometry dash', 'just shapes', 'rythm', 'rhythm', 'funkin', 'melatonin', 'necrodancer' ) }
    'Idle & Clickers'        = @{ accent = '#FFD54F'; kw = @(
        'idle slayer', 'leaf blower', 'melvor', 'cookie clicker', 'incremental',
        'clicker', 'idle', 'ngu', 'realm grinder' ) }
    'Strategy & Sim'         = @{ accent = '#66BB6A'; kw = @(
        '\bciv\b', 'civilization', 'eu4', 'europa universalis', 'ck3', 'crusader king',
        'stellaris', 'victoria', 'total war', 'cities skylines', 'cities: ', 'rimworld',
        'dwarf fortress', 'anno', 'age of', 'company of heroes', 'frostpunk',
        'bloons', 'plague inc', 'bannerlord', 'mount & blade', 'kenshi',
        'songs of syx', 'distant worlds', 'old world', 'humankind', 'factorio',
        'satisfactory', 'they are billions', 'surviving mars', 'warhammer' ) }
    'Sandbox & Survival'     = @{ accent = '#4DD0E1'; kw = @(
        'minecraft', 'terraria', 'valheim', 'zomboid', '7 days', 'the forest',
        'sons of', 'green hell', 'subnautica', '\bark\b', "don't starve", 'grounded',
        '\braft\b', 'dayz', '\brust\b', 'palworld', 'abiotic', 'v rising', 'long dark',
        'state of decay', 'the isle', '\bscum\b', 'enshrouded', 'starbound', 'roblox',
        'hytale', 'blobtheklex', 'muck' ) }
    'Shooters'               = @{ accent = '#FF4757'; kw = @(
        'valorant', 'csgo', 'counter-strike', '\bcs2\b', 'apex', 'call of duty',
        '\bcod\b', 'battlefield', 'titanfall', 'destiny', 'warframe', 'halo',
        'doom', 'metro', 'deep rock', 'vermintide', 'payday', 'insurgency',
        'ready or not', '\bsquad\b', 'helldivers', 'left 4 dead', 'back 4 blood',
        'killing floor', 'tarkov', 'hunt showdown', 'rainbow six', 'the finals',
        'delta force', 'borderlands', 'ultrakill', 'deadlock', 'half.?life', 'bioshock', 'polygon' ) }
    'Adventure & RPG'        = @{ accent = '#F06292'; kw = @(
        'baldur', 'divinity', 'pillars of', 'outer worlds', 'starfield', 'cyberpunk',
        'witcher', 'skyrim', 'fallout', 'oblivion', 'morrowind', 'path of exile',
        'grim dawn', 'last epoch', 'diablo', 'wolcen', 'monster hunter', 'sea of thieves',
        '\bgta\b', 'red dead', 'sleeping dogs', 'yakuza', 'like a dragon', 'mass effect',
        'dragon age', 'hogwarts', 'final fantasy', 'persona', 'disco elysium',
        'god of war', 'horizon', 'tomb raider', 'assassins', 'far cry',
        'watch dogs', 'a way out', 'it takes two', 'split fiction',
        '\bgw2\b', '\bgw\b', 'nier', 'clair obscur', 'expedition 33',
        'outerwilds', 'outer wilds', 'stray', 'goddess of victory', 'beyond two souls', 'alice' ) }
    'Platformers & Indie'    = @{ accent = '#38BDF8'; kw = @(
        'hollow knight', 'silksong', '\bori\b', 'celeste', 'limbo', 'inside', 'undertale',
        'cuphead', 'pizza tower', 'islets', '\bbraid\b', 'oneshot', '\bgris\b',
        'katana zero', 'meat boy', 'a hat in time', 'psychonauts', 'rayman', 'yooka',
        'unpacking', 'bendy', 'shantae', 'double dragon', 'ohdeer', 'oh deer',
        'mortholme', 'vholume', 'haste' ) }
    'Sports & Racing'        = @{ accent = '#CDDC39'; kw = @(
        '\bfifa\b', 'ea fc', 'fc 2[0-9]', 'nba 2k', 'madden', 'nhl [0-9]', 'mlb the show',
        'wwe 2k', 'ufc [0-9]', 'rocket league', 'tony hawk', 'skate [0-9]', 'forza',
        'assetto', 'carx', 'content manager', 'gran turismo', 'dirt rally', 'f1 2[0-9]', 'wrc [0-9]', 'nascar',
        'motogp', 'ride [0-9]', 'hot wheels', 'trackmania', 'need for speed', '\bnfs\b' ) }
    'Fighting'               = @{ accent = '#FF4757'; kw = @(
        'street fighter', 'tekken', 'mortal kombat', 'guilty gear', 'king of fighters',
        'super smash', 'brawlhalla', 'dragon ball fighterz', 'dbfz', 'skullgirls',
        'blazblue', 'under night', 'melty blood', 'virtua fighter', 'soulcalibur',
        'injustice', 'multiversus', 'nickelodeon all-star' ) }
    'Puzzle'                 = @{ accent = '#B388FF'; kw = @(
        'tetris', 'portal 2', '\bportal\b', 'the witness', 'baba is you', 'return of the obra dinn',
        'the talos principle', 'antichamber', 'fez', 'monument valley', 'lumines',
        'puyo puyo', 'tetris effect', 'superliminal', 'manifold garden', 'catherine',
        'professor layton', 'picross', 'minesweeper', 'mahjong', 'sudoku' ) }
    'Visual Novels'          = @{ accent = '#F06292'; kw = @(
        'doki doki', 'steins;gate', 'steins gate', 'clannad', 'fate/stay', 'ace attorney',
        'phoenix wright', 'danganronpa', 'zero escape', 'virtues last reward',
        '13 sentinels', 'va-11', 'va11', 'saya no uta', 'muv-luv', 'katawa shoujo',
        'rationalle', 'narcissu', 'planetarian', 'little busters', 'key (vn)', 'helltaker' ) }
    'MMO & Online'           = @{ accent = '#4DD0E1'; kw = @(
        'world of warcraft', '\bwow\b', 'final fantasy xiv', '\bffxiv\b', 'elder scrolls online',
        '\beso\b', 'guild wars 2', '\bgw2\b', 'lost ark', 'black desert', 'runescape',
        'old school runescape', '\bosrs\b', 'new world', 'throne and liberty', 'blue protocol',
        'maplestory', 'tera ', 'aion', 'lineage', 'eve online', 'star wars the old republic',
        '\bswtor\b', 'destiny 2' ) }
    'Metroidvania'           = @{ accent = '#66BB6A'; kw = @(
        'hollow knight', 'silksong', 'ori and the', 'metroid dread', 'metroid prime',
        'dead cells', 'aeterna noctis', 'blasphemous', 'ender lilies', 'ender magnolia',
        'guacamelee', 'timespinner', 'iconoclasts', 'axiom verge', 'environmental station alpha',
        'cave story', 'la-mulana', 'shantae', 'momodora', 'nine sols', 'prince of persia the lost crown' ) }
    'Card & Board'           = @{ accent = '#FFD54F'; kw = @(
        'hearthstone', 'magic the gathering', 'mtg arena', 'yugioh', 'marvel snap',
        'slay the spire', 'balatro', 'inscryption', 'wingspan', 'root (board)',
        'tabletop simulator', 'tabletopia', 'chess', 'shogi', 'go ' ) }
    'Other Games'            = @{ accent = '#9CA3AF'; kw = @() }
}

$catOrder = @('Zelda & Classics','Persona Vault','Souls & Sword-Slingers','Horror Nights','Action & Combat',
              'Sports & Racing','Party & Co-op','Chill & Story','Roguelikes','Rhythm Freaks','Idle & Clickers',
              'Strategy & Sim','Sandbox & Survival','Shooters','Adventure & RPG','Platformers & Indie',
              'Fighting','Puzzle','Visual Novels','MMO & Online','Metroidvania','Card & Board','Other Games')

$iconStyles = @{
    'Zelda & Classics'       = 'sword'
    'Persona Vault'          = 'mask'
    'Souls & Sword-Slingers' = 'bonfire'
    'Horror Nights'          = 'skull'
    'Action & Combat'        = 'swords'
    'Sports & Racing'        = 'ball'
    'Party & Co-op'          = 'pad'
    'Chill & Story'          = 'mug'
    'Roguelikes'             = 'portal'
    'Rhythm Freaks'          = 'note'
    'Idle & Clickers'        = 'cookie'
    'Strategy & Sim'         = 'crown'
    'Sandbox & Survival'     = 'pickaxe'
    'Shooters'               = 'crosshair'
    'Adventure & RPG'        = 'compass'
    'Platformers & Indie'    = 'star'
    'Fighting'               = 'fist'
    'Puzzle'                 = 'puzzle'
    'Visual Novels'          = 'book'
    'MMO & Online'           = 'globe'
    'Metroidvania'           = 'star'
    'Card & Board'           = 'cookie'
    'Other Games'            = 'pad'
}

$catTheme = @{}

# label -> correct description (overrides wrong Steam store matches; the Steam store
# has other games with the same or similar names, e.g. 'eden' is a Switch emulator,
# not the indie farming sim 'Tiny Eden')
$descOverrides = @{
    'eden' = 'Nintendo Switch emulator.'
    "funkin" = "Friday Night Funkin' - a free rhythm game where you win musical rap battles against quirky foes to keep dating your girlfriend."
}

function Get-Label([string]$fileName) {
    if (-not $fileName) { return "" }
    $leaf = [System.IO.Path]::GetFileName($fileName)
    return ($leaf -replace '\.[a-zA-Z0-9]+$', '')
}

function Clean-GameTitle([string]$raw) {
    if (-not $raw) { return "" }
    $s = $raw.Trim()
    $s = $s -replace '\.(exe|lnk|url)$', ''
    $s = [System.Text.RegularExpressions.Regex]::Replace($s, "[^\x00-\x7F]", " ")
    $s = [System.Text.RegularExpressions.Regex]::Replace($s, "([a-z])([A-Z])", '$1 $2')
    $s = [System.Text.RegularExpressions.Regex]::Replace($s, "([a-zA-Z])(\d+)", '$1 $2')
    $s = [System.Text.RegularExpressions.Regex]::Replace($s, "(\d+)([a-zA-Z])", '$1 $2')
    $s = [System.Text.RegularExpressions.Regex]::Replace($s, "([a-z])(VIII|VII|VI|III|II|IV|IX|X|V|I)\b", '$1 $2')
    $s = [System.Text.RegularExpressions.Regex]::Replace($s, "[_\-:\;\|\/\\~]", " ")
    $s = [System.Text.RegularExpressions.Regex]::Replace($s, "\s+", " ").Trim()
    return $s
}

function Get-SeriesNum([string]$label) {
    $clean = Clean-GameTitle $label
    $tokens = ($clean.ToLowerInvariant() -replace '[^a-z0-9 ]', ' ' -split '\s+') | Where-Object { $_ }
    $romans = @{ 'i' = 1; 'ii' = 2; 'iii' = 3; 'iv' = 4; 'v' = 5; 'vi' = 6; 'vii' = 7; 'viii' = 8; 'ix' = 9; 'x' = 10; 'xi' = 11; 'xii' = 12; 'xiii' = 13 }
    $num = $null
    foreach ($t in $tokens) {
        if ($t -match '^\d{1,3}$') { $num = [int]$t; break }
        elseif ($romans.ContainsKey($t)) { $num = $romans[$t]; break }
    }
    return $num
}

function Get-PrefixStem([string]$title) {
    $rawNoExt = ($title -replace '\.(exe|lnk|url)$', '').Trim()
    if ($rawNoExt -match '^([^:\-â€“â€”]{3,})\s*[:\-â€“â€”]\s*(.+)$') {
        $prefix = $Matches[1].Trim()
        $cleanPre = ($prefix -replace '\s+(\d+|[ivxIVX]+)$', '').Trim()
        if ($cleanPre.Length -ge 3 -and $cleanPre -notmatch '^(the|a|an|super)$') {
            return $cleanPre
        }
    }
    $clean = Clean-GameTitle $rawNoExt
    $tokens = $clean -split ' '
    $stemTokens = @()
    $romans = @('i','ii','iii','iv','v','vi','vii','viii','ix','x','xi','xii')
    foreach ($t in $tokens) {
        $tl = $t.ToLowerInvariant()
        if ($t -match '^\d+$' -or $romans -contains $tl) {
            if ($stemTokens.Count -gt 0) { break }
        }
        $stemTokens += $t
    }
    if ($stemTokens.Count -gt 0) {
        $cand = ($stemTokens -join ' ').Trim()
        if ($cand.Length -ge 3 -and $cand -notmatch '^(the|a|an|super)$') {
            return $cand
        }
    }
    if ($tokens.Count -gt 0 -and $tokens[0].Length -ge 4 -and $tokens[0] -notmatch '^(the|this|some|super)$') {
        return $tokens[0]
    }
    return $clean
}

# ---------------------------------------------------------------- Comprehensive Known Franchises & Aliases
$franchiseDefs = [ordered]@{
    'Dark Souls'        = @{ pattern = '(\bdark\s*souls\b|darksouls|\bds[1-3]\b|prepare\s+to\s+die|scholar\s+of\s+the\s+first\s+sin)'; cat = 'Souls & Sword-Slingers'; uni = 'Soulsborne' }
    'Elden Ring'        = @{ pattern = '(\belden\s*ring\b|shadow\s+of\s+the\s+erdtree)'; cat = 'Souls & Sword-Slingers'; uni = 'Soulsborne' }
    'Bloodborne'        = @{ pattern = '(\bbloodborne\b)'; cat = 'Souls & Sword-Slingers'; uni = 'Soulsborne' }
    'Sekiro'            = @{ pattern = '(\bsekiro\b|shadows\s+die\s+twice)'; cat = 'Souls & Sword-Slingers'; uni = 'Soulsborne' }
    'Demon''s Souls'    = @{ pattern = '(\bdemon''?s\s*souls\b)'; cat = 'Souls & Sword-Slingers'; uni = 'Soulsborne' }
    'Hollow Knight'     = @{ pattern = '(\bhollow\s*knight\b|\bsilksong\b)'; cat = 'Platformers & Indie' }
    'Plants vs. Zombies' = @{ pattern = '(\bplants\s*vs\.?\s*zombies\b|\bgarden\s*warfare\b|\bpvz\b|\bgw2?\b|\breplanted\b)'; cat = 'Strategy & Sim' }
    'Persona'           = @{ pattern = '(\bpersona\b|\bp[345][rgsa]\b|\bp3r\b|\bp4g\b|\bp5r\b|\bp5s\b|\bp5t\b|\bp3p\b|\bp4a\b|shin\s+megami\s+tensei.*persona)'; cat = 'Persona Vault' }
    'Zelda'             = @{ pattern = '(\bzelda\b|breath\s+of\s+the\s+wild|tears\s+of\s+the\s+kingdom|ocarina|majora|twilight\s+princess|skyward\s+sword|echoes\s+of\s+wisdom)'; cat = 'Zelda & Classics' }
    'The Witcher'       = @{ pattern = '(\bwitcher\b|\btw[1-3]\b|wild\s+hunt|assassins\s+of\s+kings|thronebreaker)'; cat = 'Adventure & RPG' }
    'Grand Theft Auto'  = @{ pattern = '(\bgrand\s*theft\s*auto\b|\bgta\b|\bgta[345v]\b|\bgtavc\b|\bgtasa\b|\bgtaiv\b|vice\s+city|san\s+andreas|liberty\s+city)'; cat = 'Adventure & RPG'; uni = 'Rockstar' }
    'Red Dead'          = @{ pattern = '(\bred\s*dead\b|\brdr\b|\brdr[12]\b|revolver|redemption|undead\s+nightmare)'; cat = 'Adventure & RPG'; uni = 'Rockstar' }
    'Like a Dragon'     = @{ pattern = '(\byakuza\b|like\s*a\s*dragon|\bjudgment\b|\blost\s+judgment\b|infinite\s+wealth|\bishin\b)'; cat = 'Adventure & RPG' }
    'Spider-Man'        = @{ pattern = '(spider.?man|miles\s+morales)'; cat = 'Action & Combat' }
    'Batman'            = @{ pattern = '(\bbatman\b|arkham\s*(asylum|city|origins|knight|vr))'; cat = 'Action & Combat' }
    'Resident Evil'     = @{ pattern = '(resident\s*evil|\bbiohazard\b|\bre[1-8]\b|\bvillage\b)'; cat = 'Horror Nights' }
    'Silent Hill'       = @{ pattern = '(silent\s*hill)'; cat = 'Horror Nights' }
    'Dead Space'        = @{ pattern = '(dead\s*space)'; cat = 'Horror Nights' }
    'Monster Hunter'    = @{ pattern = '(monster\s*hunter|\bmhw\b|\bmhr\b|iceborne|sunbreak|mh\s*wilds)'; cat = 'Adventure & RPG' }
    'Assassin''s Creed' = @{ pattern = '(assassin''?s?\s*creed|\bac[1-4]\b|black\s+flag|valhalla|mirage|odyssey|origins|syndicate|unity)'; cat = 'Adventure & RPG' }
    'Fallout'           = @{ pattern = '(\bfallout\b|new\s*vegas|\bfnv\b)'; cat = 'Adventure & RPG' }
    'The Elder Scrolls' = @{ pattern = '(elder\s*scrolls|\bskyrim\b|\boblivion\b|\bmorrowind\b|\btesv\b)'; cat = 'Adventure & RPG' }
    'Call of Duty'      = @{ pattern = '(call\s*of\s*duty|\bcod\b|modern\s*warfare|black\s*ops|\bwarzone\b|cold\s*war|\bmw[1-3]\b|\bbo[1-6]\b)'; cat = 'Shooters' }
    'Battlefield'       = @{ pattern = '(\bbattlefield\b|\bbf[1-5]\b|\bbf2042\b|bad\s+company)'; cat = 'Shooters' }
    'Half-Life'         = @{ pattern = '(half.?life|black\s*mesa|opposing\s+force|blue\s+shift)'; cat = 'Shooters'; uni = 'Half-Life Universe' }
    'Portal'            = @{ pattern = '(\bportal\b|\bportal\s*2\b)'; cat = 'Puzzle'; uni = 'Half-Life Universe' }
    'Left 4 Dead'       = @{ pattern = '(left\s*4\s*dead|\bl4d\b|\bl4d2\b)'; cat = 'Shooters'; uni = 'Half-Life Universe' }
    'Counter-Strike'    = @{ pattern = '(counter.?strike|\bcsgo\b|\bcs2\b|\bcs:s\b)'; cat = 'Shooters'; uni = 'Half-Life Universe' }
    'BioShock'          = @{ pattern = '(bioshock|burial\s+at\s+sea)'; cat = 'Shooters' }
    'Borderlands'       = @{ pattern = '(borderlands|tiny\s+tina|pre.?sequel)'; cat = 'Shooters' }
    'Metro'             = @{ pattern = '(\bmetro\b|2033|last\s+light|exodus)'; cat = 'Shooters' }
    'DOOM'              = @{ pattern = '(\bdoom\b|dark\s+ages|eternal)'; cat = 'Shooters' }
    'Halo'              = @{ pattern = '(\bhalo\b|master\s+chief)'; cat = 'Shooters' }
    'Dishonored'        = @{ pattern = '(\bdishonored\b|death\s+of\s+the\s+outsider)'; cat = 'Action & Combat' }
    'Devil May Cry'     = @{ pattern = '(devil\s*may\s*cry|\bdmc\b|\bdmc[1-5]\b)'; cat = 'Action & Combat' }
    'God of War'        = @{ pattern = '(god\s*of\s*war|\bgow\b|ragnar[oÃ¶]k)'; cat = 'Action & Combat' }
    'Tomb Raider'       = @{ pattern = '(tomb\s*raider|rise\s+of\s+the\s+tomb|shadow\s+of\s+the\s+tomb)'; cat = 'Adventure & RPG' }
    'Mass Effect'       = @{ pattern = '(mass\s*effect|\bme[1-3]\b|andromeda)'; cat = 'Adventure & RPG' }
    'Dragon Age'        = @{ pattern = '(dragon\s*age|inquisition|veilguard)'; cat = 'Adventure & RPG' }
    'Final Fantasy'     = @{ pattern = '(final\s*fantasy|\bff[1-9]\b|\bff1[0-6]\b|\bffvii\b|\bffxiv\b|\bffxvi\b|crisis\s+core|rebirth)'; cat = 'Adventure & RPG' }
    'Kingdom Hearts'    = @{ pattern = '(kingdom\s*hearts|\bkh[1-3]\b)'; cat = 'Adventure & RPG' }
    'Ori'               = @{ pattern = '(\bori\b|blind\s+forest|will\s+of\s+the\s+wisps)'; cat = 'Platformers & Indie' }
    'Subnautica'        = @{ pattern = '(subnautica|below\s+zero)'; cat = 'Sandbox & Survival' }
    'Little Nightmares' = @{ pattern = '(little\s*nightmares)'; cat = 'Horror Nights' }
    'Life is Strange'   = @{ pattern = '(life\s*is\s*strange|before\s+the\s+storm|true\s+colors|double\s+exposure)'; cat = 'Chill & Story' }
    'Hades'             = @{ pattern = '(\bhades\b)'; cat = 'Roguelikes' }
    'Risk of Rain'      = @{ pattern = '(risk\s*of\s*rain|\bror\b|\bror2\b)'; cat = 'Roguelikes' }
    'Payday'            = @{ pattern = '(\bpayday\b|\bpayday[23]\b)'; cat = 'Shooters' }
    'Dying Light'       = @{ pattern = '(dying\s*light|stay\s+human|the\s+beast)'; cat = 'Horror Nights' }
    'Alan Wake'         = @{ pattern = '(alan\s*wake|american\s+nightmare)'; cat = 'Horror Nights'; uni = 'Remedy Connected Universe' }
    'NieR'              = @{ pattern = '(\bnier\b|automata|replicant|gestalt)'; cat = 'Action & Combat' }
    'Total War'         = @{ pattern = '(total\s*war)'; cat = 'Strategy & Sim' }
    'Civilization'      = @{ pattern = '(civilization|\bciv\b|\bciv[1-7]\b)'; cat = 'Strategy & Sim' }
    'Crusader Kings'    = @{ pattern = '(crusader\s*kings|\bck[23]\b)'; cat = 'Strategy & Sim' }
    'Europa Universalis'= @{ pattern = '(europa\s*universalis|\beu[34]\b)'; cat = 'Strategy & Sim' }
    'Age of Empires'    = @{ pattern = '(age\s*of\s*empires|\baoe\b|\baoe[1-4]\b)'; cat = 'Strategy & Sim' }
    'Far Cry'           = @{ pattern = '(far\s*cry|blood\s+dragon|new\s+dawn|primal)'; cat = 'Shooters' }
    'Street Fighter'    = @{ pattern = '(street\s*fighter|\bsf[2-6]\b|\bsfiv\b|\bsfv\b|\bsfvi\b)'; cat = 'Fighting' }
    'Tekken'            = @{ pattern = '(\btekken\b|\bt[1-8]\b)'; cat = 'Fighting' }
    'Mortal Kombat'     = @{ pattern = '(mortal\s*kombat|\bmk[1-9]\b|\bmkx\b|\bmk11\b)'; cat = 'Fighting' }
    'Guilty Gear'       = @{ pattern = '(guilty\s*gear|\bstrive\b|\bxrd\b)'; cat = 'Fighting' }
    'Sonic'             = @{ pattern = '(\bsonic\b|frontiers|generations|mania)'; cat = 'Platformers & Indie' }
    'Hitman'            = @{ pattern = '(\bhitman\b|world\s+of\s+assassination|blood\s+money|absolution)'; cat = 'Action & Combat' }
    'Wolfenstein'       = @{ pattern = '(wolfenstein|new\s+colossus|new\s+order|old\s+blood)'; cat = 'Shooters' }
    'Remnant'           = @{ pattern = '(\bremnant\b|from\s+the\s+ashes)'; cat = 'Souls & Sword-Slingers' }
    'Blasphemous'       = @{ pattern = '(\bblasphemous\b)'; cat = 'Metroidvania' }
    'Star Wars Jedi'    = @{ pattern = '(star\s*wars\s*jedi|fallen\s*order|\bsurvivor\b)'; cat = 'Action & Combat' }
    'Mouthwashing'      = @{ pattern = '(mouth\s*wash(ing)?)'; cat = 'Horror Nights' }
    'Metal Gear Solid'  = @{ pattern = '(metal\s*gear|\bmgs\b|ground\s*zeroes|phantom\s*pain)'; cat = 'Action & Combat' }
    'Danganronpa'       = @{ pattern = '(danganronpa)'; cat = 'Visual Novels' }
}

function Get-SteamAppIdFromUrl([string]$path) {
    try {
        $content = Get-Content $path -Raw
        if ($content -match 'steam://rungameid/(\d+)') { return $Matches[1] }
    } catch {}
    return $null
}

function Get-SteamNameById([string]$appid) {
    # resolves placeholder manifest names like 'appid_2073250' to the real store title
    try {
        $r = Invoke-RestMethod -Uri "https://store.steampowered.com/api/appdetails?appids=$appid&l=english" -UseBasicParsing -TimeoutSec 20
        $n = $r.$appid.data.name
        if ($n) { return $n }
    } catch {}
    return $null
}

# ---------------------------------------------------------------- Steam Store API helpers
$steamCachePath = Join-Path $groupsRoot '_steam_cache.json'
$steamCache = @{}
if (Test-Path $steamCachePath) {
    try {
        $raw = Get-Content $steamCachePath -Raw | ConvertFrom-Json
        foreach ($p in $raw.PSObject.Properties) { $steamCache[$p.Name] = $p.Value }
    } catch { $steamCache = @{} }
}

function Get-SteamInfo([string]$name) {
    $key = $name.Trim().ToLowerInvariant()
    if ($steamCache.ContainsKey($key)) {
        $v = $steamCache[$key]
        if ($v -is [array]) {
            return [pscustomobject]@{ Genres = @($v); Date = $null; Desc = $null; AppId = $null; Name = $null }
        }
        return [pscustomobject]@{
            Genres = @($v.genres); Date = $v.date; Desc = $v.desc; AppId = $v.appid; Name = $v.name; SteamIcon = $v.steamicon
        }
    }
    $r = [pscustomobject]@{ Genres = @(); Date = $null; Desc = $null; AppId = $null; Name = $null; SteamIcon = $null }
    try {
        $searchUrl = "https://store.steampowered.com/api/storesearch/?term=" + [Uri]::EscapeDataString($name) + "&l=english&cc=us"
        $searchRes = Invoke-WebRequest -Uri $searchUrl -UseBasicParsing -TimeoutSec 15
        $search = $searchRes.Content | ConvertFrom-Json
        if ($search.items -and $search.items.Count -gt 0) {
            $lower = $name.Trim().ToLowerInvariant()
            $match = $search.items | Where-Object { $_.name.ToLowerInvariant() -eq $lower } | Select-Object -First 1
            if (-not $match) {
                # Steam store search often returns an unrelated first hit for
                # non-Steam games (GW2 -> "Train Simulator" DLC etc.). Only
                # accept a fuzzy first result when it actually shares words with
                # the query; otherwise treat as "no Steam metadata" so the game
                # keeps its real name and is classified by the franchise/keyword
                # maps instead of being poisoned by an unrelated title.
                $first = $search.items[0]
                if ($first) {
                    $ft = @(($first.name.ToLowerInvariant() -replace '[^a-z0-9]+', ' ') -split '\s+' | Where-Object { $_.Length -ge 3 })
                    $qt = @(($lower -replace '[^a-z0-9]+', ' ') -split '\s+' | Where-Object { $_.Length -ge 3 })
                    if ($qt.Count -gt 0 -and $ft.Count -gt 0) {
                        $overlap = 0
                        foreach ($t in $qt) { if ($ft -contains $t) { $overlap++ } }
                        $threshold = [Math]::Max(1, [Math]::Floor($qt.Count * 0.5))
                        if ($overlap -ge $threshold) { $match = $first }
                    }
                }
            }
            $r.AppId = "$($match.id)"
            $r.Name = [string]$match.name
            Start-Sleep -Milliseconds 200
            $detailsUrl = "https://store.steampowered.com/api/appdetails?appids=$($match.id)&l=english"
            $detailsRes = Invoke-WebRequest -Uri $detailsUrl -UseBasicParsing -TimeoutSec 15
            $details = $detailsRes.Content | ConvertFrom-Json
            $entry = $details."$($match.id)"
            if ($entry -and $entry.success) {
                if ($entry.data.name) { $r.Name = [string]$entry.data.name }
                $r.Genres = @($entry.data.genres | ForEach-Object { $_.description })
                try { $r.SteamIcon = [string]$entry.data.icon } catch { }
                try {
                    $rd = [string]$entry.data.release_date.date
                    $dt = [datetime]::Parse($rd, [System.Globalization.CultureInfo]::GetCultureInfo('en-US'))
                    $r.Date = $dt.ToString('yyyy-MM-dd')
                } catch { $r.Date = [string]$entry.data.release_date.date }
                $r.Desc = [string]$entry.data.short_description
            }
        }
    } catch {}
    if ($r.Genres.Count -eq 0 -and -not $r.AppId) { $steamCache[$key] = $null; return $null }
    $steamCache[$key] = @{
        genres = @($r.Genres); date = $r.Date; desc = $r.Desc; appid = $r.AppId; name = $r.Name; steamicon = $r.SteamIcon
    }
    return $r
}

# ---------------------------------------------------------------- IGDB (optional, for accurate franchises)
$igdbCachePath = Join-Path $groupsRoot '_igdb_cache.json'
$igdbCache = @{}
if (Test-Path $igdbCachePath) {
    try {
        $raw = Get-Content $igdbCachePath -Raw | ConvertFrom-Json
        foreach ($p in $raw.PSObject.Properties) { $igdbCache[$p.Name] = $p.Value }
    } catch { $igdbCache = @{} }
}
$igdbId = $null; $igdbSecret = $null
$igdbKeysFile = Join-Path $PSScriptRoot 'igdb_keys.txt'
if (Test-Path $igdbKeysFile) {
    foreach ($line in (Get-Content $igdbKeysFile)) {
        if ($line -match 'client_id\s*=\s*(\S+)') { $igdbId = $Matches[1] }
        if ($line -match 'client_secret\s*=\s*(\S+)') { $igdbSecret = $Matches[1] }
    }
}
$igdbToken = $null
if ($igdbId -and $igdbSecret) {
    $tokPath = Join-Path $groupsRoot '_igdb_token.json'
    if (Test-Path $tokPath) {
        try { $tok = Get-Content $tokPath -Raw | ConvertFrom-Json; if ($tok.expires -gt [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()) { $igdbToken = $tok.token } } catch {}
    }
    if (-not $igdbToken) {
        try {
            $tres = Invoke-WebRequest -UseBasicParsing -Method Post -TimeoutSec 20 -Body @{
                client_id = $igdbId; client_secret = $igdbSecret; grant_type = 'client_credentials'
            } -Uri 'https://id.twitch.tv/oauth2/token' | ConvertFrom-Json
            $igdbToken = $tres.access_token
            @{ token = $igdbToken; expires = ([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() + $tres.expires_in - 3600) } |
                ConvertTo-Json | Set-Content -Encoding UTF8 $tokPath
            Write-Host 'IGDB connected (accurate franchises + release dates enabled).'
        } catch { Write-Warning 'IGDB keys found but token fetch failed; falling back to keyword franchises.' }
    }
}

function Get-IgdbInfo([string]$name) {
    if (-not $igdbToken) { return $null }
    $key = $name.Trim().ToLowerInvariant()
    if ($igdbCache.ContainsKey($key)) { return $igdbCache[$key] }
    $r = $null
    try {
        $body = 'search "' + ($name -replace '"', ' ') + '"; fields name,franchise.name,franchises.name,first_release_date,summary,cover.image_id; limit 5;'
        $req = [System.Net.HttpWebRequest]::Create('https://api.igdb.com/v4/games')
        $req.Method = 'POST'
        $req.ContentType = 'text/plain'
        $req.Timeout = 20000
        $req.Headers.Add('Client-ID', $igdbId)
        $req.Headers.Add('Authorization', "Bearer $igdbToken")
        $bytes = [Text.Encoding]::UTF8.GetBytes($body)
        $req.ContentLength = $bytes.Length
        $s = $req.GetRequestStream(); $s.Write($bytes, 0, $bytes.Length); $s.Close()
        $resp = $req.GetResponse()
        $text = (New-Object IO.StreamReader($resp.GetResponseStream())).ReadToEnd()
        $resp.Close()
        Start-Sleep -Milliseconds 260
        $items = $text | ConvertFrom-Json
        if ($items -and $items.Count -gt 0) {
            $lo = $name.Trim().ToLowerInvariant()
            $g = $items | Where-Object { $_.name.ToLowerInvariant() -eq $lo } | Select-Object -First 1
            if (-not $g) { $g = $items[0] }
            $date = $null
            if ($g.first_release_date) {
                try { $date = ([DateTimeOffset]::FromUnixTimeSeconds([int64]$g.first_release_date)).UtcDateTime.ToString('yyyy-MM-dd') } catch {}
            }
            $r = @{
                date = $date
                franchise = $null; summary = $null; cover = $null
            }
            if ($g.franchise -and $g.franchise.name) { $r.franchise = [string]$g.franchise.name }
            elseif ($g.franchises -and $g.franchises.Count -gt 0) { $r.franchise = [string]$g.franchises[0].name }
            if ($g.summary) { $r.summary = ([string]$g.summary) }
            if ($g.cover -and $g.cover.image_id) { $r.cover = [string]$g.cover.image_id }
        }
    } catch {}
    $igdbCache[$key] = $r
    return $r
}

function Map-SteamGenre([string[]]$genres) {
    if (-not $genres -or $genres.Count -eq 0) { return $null }
    $g = ($genres -join ' ').ToLowerInvariant()
    if ($g -match 'racing') { return 'Sports & Racing' }
    if ($g -match 'sports') { return 'Sports & Racing' }
    if ($g -match 'massively multiplayer|mmo') { return 'MMO & Online' }
    if ($g -match 'rpg') { return 'Adventure & RPG' }
    if ($g -match 'strategy') { return 'Strategy & Sim' }
    if ($g -match 'simulation') { return 'Strategy & Sim' }
    if ($g -match 'action') { return 'Action & Combat' }
    if ($g -match 'adventure') { return 'Adventure & RPG' }
    if ($g -match 'casual') { return 'Chill & Story' }
    if ($g -match 'indie') { return 'Platformers & Indie' }
    return $null
}

function Save-SteamCache {
    try { $steamCache | ConvertTo-Json -Depth 6 | Set-Content -Encoding UTF8 $steamCachePath } catch {}
}

# Steam playtime: minutes per appid from userdata localconfig.vdf
function Get-SteamPlaytime {
    $result = @{}
    if (-not $sp -or -not (Test-Path (Join-Path $sp 'userdata'))) { return $result }
    foreach ($u in (Get-ChildItem (Join-Path $sp 'userdata') -Directory -ErrorAction SilentlyContinue)) {
        $lc = Join-Path $u.FullName 'config\localconfig.vdf'
        if (-not (Test-Path $lc)) { continue }
        try {
            $text = Get-Content $lc -Raw
            foreach ($m in [regex]::Matches($text, '"(\d+)"\s*\{[^{}]*?"Playtime"\s*"([\d.]+)"')) {
                $appid = $m.Groups[1].Value
                $mins = [double]$m.Groups[2].Value
                if ($steamManifestByAppId.ContainsKey($appid)) {
                    $name = $steamManifestByAppId[$appid].ToLowerInvariant()
                    if (-not $result.ContainsKey($name) -or $mins -gt $result[$name]) { $result[$name] = $mins }
                }
            }
        } catch {}
    }
    return $result
}

function Get-CleanFile([string]$s) {
    return ($s -replace '[\\/:*?"<>|]', ' ' -replace '\s+', ' ').Trim()
}

# ---------------------------------------------------------------- Main Game Processing & Classification
$all     = @()
$byGroup = @{}
foreach ($cat in $catOrder) { $byGroup[$cat] = @() }

$processedEntries = @()

# ---------------------------------------------------------------- unknown desktop shortcuts: interactive game picker
# Desktop shortcuts are only games if they match a known genre keyword OR the user
# ticked them in the picker. Answers are remembered in _known_games.json so the
# picker only appears when NEW unrecognized shortcuts show up.
$kwAll = @()
foreach ($k in $cats.Keys) { $kwAll += $cats[$k].kw }

$pickPath = Join-Path $groupsRoot '_known_games.json'
$picks = @{}
if (-not (Test-Path $pickPath)) {
    # first run on a fresh machine: start from the curated seed shipped in tools\
    $pseed = Join-Path $PSScriptRoot 'known_games_seed.json'
    if (Test-Path $pseed) { try { Copy-Item $pseed $pickPath -Force } catch {} }
}
if (Test-Path $pickPath) {
    try { $rawP = Get-Content $pickPath -Raw | ConvertFrom-Json; foreach ($p in $rawP.PSObject.Properties) { $picks[[string]$p.Name] = [bool]$p.Value } } catch { $picks = @{} }
}
function Save-Picks { try { $picks | ConvertTo-Json | Set-Content -Encoding UTF8 $pickPath } catch {} }

function Show-GamePicker([string[]]$labels) {
    try { Add-Type -AssemblyName System.Windows.Forms } catch { return $null }
    try { Add-Type -AssemblyName System.Drawing } catch {}
    $form = New-Object System.Windows.Forms.Form
    $form.Text = 'Radial Launcher - first time setup'
    $form.Size = New-Object System.Drawing.Size(470,570)
    $form.StartPosition = 'CenterScreen'
    $form.TopMost = $true
    $form.FormBorderStyle = 'FixedDialog'
    $form.MaximizeBox = $false
    $lbl = New-Object System.Windows.Forms.Label
    $lbl.Text = 'Tick every desktop app below that is actually a GAME.'
    $lbl.AutoSize = $true
    $lbl.Location = New-Object System.Drawing.Point(12,14)
    $sub = New-Object System.Windows.Forms.Label
    $sub.Text = 'Unticked apps (Discord, converters, tools...) stay out of the wheels.'
    $sub.AutoSize = $true
    $sub.Location = New-Object System.Drawing.Point(12,36)
    $list = New-Object System.Windows.Forms.CheckedListBox
    $list.CheckOnClick = $true
    $list.Location = New-Object System.Drawing.Point(12,62)
    $list.Size = New-Object System.Drawing.Size(430,410)
    foreach ($l in $labels) { [void]$list.Items.Add($l) }
    $ok = New-Object System.Windows.Forms.Button
    $ok.Text = 'Save'
    $ok.Location = New-Object System.Drawing.Point(254,486)
    $ok.Add_Click({ $form.DialogResult = [System.Windows.Forms.DialogResult]::OK; $form.Close() })
    $cancel = New-Object System.Windows.Forms.Button
    $cancel.Text = 'Skip'
    $cancel.Location = New-Object System.Drawing.Point(344,486)
    $cancel.Add_Click({ $form.DialogResult = [System.Windows.Forms.DialogResult]::Cancel; $form.Close() })
    $form.AcceptButton = $ok
    [void]$form.Controls.AddRange(@($lbl,$sub,$list,$ok,$cancel))
    if ($form.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $out = @()
        for ($i = 0; $i -lt $list.Items.Count; $i++) { if ($list.GetItemChecked($i)) { $out += [string]$list.Items[$i] } }
        return $out
    }
    return $null
}

$unknownLnks = @()
foreach ($dlnk in $desktopShortcuts) {
    $dlbl = Get-Label $dlnk.Name
    $dlow = $dlbl.ToLowerInvariant()
    $skipIt = $false
    foreach ($ex in $exclude) { if ($dlow -match $ex) { $skipIt = $true; break } }
    if (-not $skipIt) { foreach ($ex in $excludeLnk) { if ($dlow -match $ex) { $skipIt = $true; break } } }
    if ($skipIt -or $dlow -match '^minecraft') { continue }
    if ($picks.ContainsKey($dlbl)) { continue }                 # already answered
    $known = $false
    foreach ($kw in $kwAll) { if ($dlow -match $kw) { $known = $true; break } }
    if (-not $known) { $unknownLnks += $dlbl }
}
$unknownLnks = @($unknownLnks | Sort-Object -Unique)
if ($unknownLnks.Count -gt 0 -and -not $NoPick) {
    $chosen = Show-GamePicker $unknownLnks
    if ($chosen -ne $null) {
        foreach ($u in $unknownLnks) { $picks[$u] = ($chosen -contains $u) }
        Save-Picks
    }
    # 'Skip' = unanswered; they will be asked again on the next run
}

foreach ($lnk in $scanned) {
    $isEpic    = if ($lnk.PSObject.Properties['IsEpic']) { [bool]$lnk.IsEpic } else { $false }
    $rawLabel  = if ($isEpic -and $lnk.PSObject.Properties['EpicDisplayName'] -and $lnk.EpicDisplayName) { [string]$lnk.EpicDisplayName } else { Get-Label $lnk.Name }
    $folderName = if ($lnk.PSObject.Properties['FolderName']) { [string]$lnk.FolderName } else { $null }
    $steamTitle = if ($lnk.PSObject.Properties['SteamTitle']) { [string]$lnk.SteamTitle } else { $null }
    $knownAppId = if ($lnk.PSObject.Properties['AppId']) { [string]$lnk.AppId } else { $null }
    $isSteam    = if ($lnk.PSObject.Properties['IsSteam']) { [bool]$lnk.IsSteam } else { $false }

    # Exclusions (Epic entries come from Epic's own "games" category, so they are already vetted)
    $lower = $rawLabel.ToLowerInvariant()
    $hasSource = $steamTitle -or $folderName -or $knownAppId -or $isEpic
    if (-not $isEpic) {
        $exList = $exclude
        if (-not $hasSource) { $exList = $exclude + $excludeLnk }   # risky generic tails: desktop shortcuts only
        $excluded = $false
        foreach ($ex in $exList) { if ($lower -match $ex) { $excluded = $true; break } }
        # the Minecraft launcher IS the game - un-exclude it
        if ($excluded -and $lower -match '^minecraft') { $excluded = $false }
        if ($excluded) { continue }
        # desktop shortcuts must look like games (or have been confirmed by the user)
        if (-not $hasSource) {
            $isGame = $false
            foreach ($kw in $kwAll) { if ($lower -match $kw) { $isGame = $true; break } }
            if (-not $isGame -and -not ($picks.ContainsKey($rawLabel) -and $picks[$rawLabel])) { continue }
        }
    }

    # Prefer official Steam title if known, else folder name for generic exes, else raw label
    $displayLabel = $rawLabel
    if ($steamTitle) {
        $displayLabel = $steamTitle
    } elseif ($folderName -and ($rawLabel.Length -le 4 -or $rawLabel -match '^(game|launch|play|start|shipping)$')) {
        $displayLabel = $folderName
    }

    # Clean title for keyword matching
    $cleanLabel = Clean-GameTitle $displayLabel

    # Check steam manifest resolution if not already tagged (never for Epic entries)
    if (-not $isSteam -and -not $isEpic) {
        $ext = [IO.Path]::GetExtension($lnk.Name).ToLowerInvariant()
        if ($ext -eq '.url') {
            $aid = Get-SteamAppIdFromUrl $lnk.FullName
            if ($aid) {
                $isSteam = $true
                $knownAppId = $aid
                if ($steamManifestByAppId.ContainsKey($aid)) {
                    $steamTitle = $steamManifestByAppId[$aid]
                    $displayLabel = $steamTitle
                    $cleanLabel = Clean-GameTitle $displayLabel
                }
            }
        } else {
            # Check by folder or name in steam manifests
            if ($folderName -and $steamManifestByFolder.ContainsKey($folderName.ToLowerInvariant())) {
                $info = $steamManifestByFolder[$folderName.ToLowerInvariant()]
                $isSteam = $true
                $knownAppId = $info.AppId
                $displayLabel = $info.Name
                $cleanLabel = Clean-GameTitle $displayLabel
            } elseif ($steamManifestByName.ContainsKey($lower)) {
                $info = $steamManifestByName[$lower]
                $isSteam = $true
                $knownAppId = $info.AppId
                $displayLabel = $info.Name
                $cleanLabel = Clean-GameTitle $displayLabel
            }
        }
    }

    # placeholder Steam manifest names ('appid_2073250') -> real store title
    if (-not $isEpic -and $displayLabel -match '^appid[ _](\d+)$') {
        $real = Get-SteamNameById $Matches[1]
        if ($real) {
            if (-not $knownAppId) { $knownAppId = $Matches[1] }
            $isSteam = $true
            $displayLabel = $real
            $steamTitle = $real
            $cleanLabel = Clean-GameTitle $displayLabel
        }
    }

    $epicNs = $null; $epicItemId = $null; $epicApp = $null; $epicUrl = $null; $epicExe = $null; $epicDir = $null
    if ($isEpic) {
        if ($lnk.PSObject.Properties['EpicNamespace']) { $epicNs = [string]$lnk.EpicNamespace }
        if ($lnk.PSObject.Properties['EpicItemId']) { $epicItemId = [string]$lnk.EpicItemId }
        if ($lnk.PSObject.Properties['EpicAppName']) { $epicApp = [string]$lnk.EpicAppName }
        if ($lnk.PSObject.Properties['EpicUrl']) { $epicUrl = [string]$lnk.EpicUrl }
        if ($lnk.PSObject.Properties['EpicExe']) { $epicExe = [string]$lnk.EpicExe }
        if ($lnk.PSObject.Properties['EpicInstallDir']) { $epicDir = [string]$lnk.EpicInstallDir }
    }

    $entry = [pscustomobject]@{
        Label         = $displayLabel
        CleanLabel    = $cleanLabel
        Path          = $lnk.FullName
        FolderName    = $folderName
        Date          = $null
        Desc          = $null
        AppId         = $knownAppId
        Franchise     = $null
        Universe      = $null
        Cover         = $null
        Category      = $null
        IsSteam       = $isSteam
        SteamIcon     = $null
        IsEpic        = $isEpic
        EpicNamespace = $epicNs
        EpicItemId    = $epicItemId
        EpicAppName   = $epicApp
        EpicUrl       = $epicUrl
        Icon          = $epicExe
        WorkingDir    = $epicDir
    }

    # Fetch Steam Store metadata
    $queryName = if ($steamTitle) { $steamTitle } elseif ($folderName) { $folderName } else { $cleanLabel }
    $si = Get-SteamInfo $queryName
    if (-not $si -and $cleanLabel -ne $queryName) { $si = Get-SteamInfo $cleanLabel }
    if ($si) {
        if (-not $entry.AppId) { $entry.AppId = $si.AppId }
        if ($si.Date) { $entry.Date = $si.Date }
        if ($si.Desc) { $entry.Desc = $si.Desc }
        # hand-curated description fixes win over Steam store lookups
        if ($descOverrides.ContainsKey($displayLabel.ToLowerInvariant())) { $entry.Desc = $descOverrides[$displayLabel.ToLowerInvariant()] }
        if ($descOverrides.ContainsKey($rawLabel.ToLowerInvariant())) { $entry.Desc = $descOverrides[$rawLabel.ToLowerInvariant()] }
        if ($si.Name -and $displayLabel -eq $rawLabel -and $si.Name.ToLowerInvariant() -eq $queryName.Trim().ToLowerInvariant()) {
            $entry.Label = $si.Name
            $entry.CleanLabel = Clean-GameTitle $si.Name
        }
        if ($si.SteamIcon) { $entry.SteamIcon = $si.SteamIcon }
    }

    # IGDB enrichment if token available
    if ($igdbToken) {
        $ii = Get-IgdbInfo $entry.CleanLabel
        if ($ii) {
            if ($ii.date -and -not $entry.Date) { $entry.Date = [string]$ii.date }
            if ($ii.franchise) { $entry.Franchise = [string]$ii.franchise }
            if ($ii.summary -and -not $entry.Desc) { $entry.Desc = ([string]$ii.summary) }
            if ($ii.cover) { $entry.Cover = [string]$ii.cover }
        }
    }

    # Known franchise matching
    if (-not $entry.Franchise) {
        $candNames = @($entry.CleanLabel, $entry.Label, $rawLabel, $folderName) | Where-Object { $_ }
        foreach ($fn in $franchiseDefs.Keys) {
            $def = $franchiseDefs[$fn]
            $matched = $false
            foreach ($cn in $candNames) {
                $cnClean = (Clean-GameTitle $cn).ToLowerInvariant()
                $cnRaw = $cn.ToLowerInvariant()
                if ($cnClean -match $def.pattern -or $cnRaw -match $def.pattern) {
                    $entry.Franchise = $fn
                    if ($def.uni) { $entry.Universe = $def.uni }
                    if ($def.cat) { $entry.Category = $def.cat }
                    $matched = $true
                    break
                }
            }
            if ($matched) { break }
        }
    }

    $processedEntries += $entry
}

# Dynamic series stem clustering for remaining unassigned entries
$unmatched = $processedEntries | Where-Object { -not $_.Franchise }
$stemGroups = @{}
foreach ($u in $unmatched) {
    $stem = Get-PrefixStem $u.CleanLabel
    if (-not $stemGroups.ContainsKey($stem)) { $stemGroups[$stem] = @() }
    $stemGroups[$stem] += $u
}
foreach ($st in $stemGroups.Keys) {
    if ($stemGroups[$st].Count -gt 1) {
        foreach ($u in $stemGroups[$st]) {
            $u.Franchise = $st
        }
    }
}

# ---------------------------------------------------------------- Route to genre wheels
foreach ($entry in $processedEntries) {
    $assignedCat = $entry.Category
    if (-not $assignedCat) {
        # Check genre keyword match against clean label and raw label
        $candSearch = ($entry.CleanLabel + ' ' + $entry.Label).ToLowerInvariant()
        foreach ($cat in $catOrder) {
            if ($cat -eq 'Other Games') { continue }
            $kws = $cats[$cat].kw
            $hit = $false
            foreach ($kw in $kws) {
                if ($candSearch -match $kw) { $hit = $true; break }
            }
            if ($hit) { $assignedCat = $cat; break }
        }
    }

    if (-not $assignedCat) {
        $si = Get-SteamInfo $entry.CleanLabel
        if ($si -and $si.Genres.Count -gt 0) {
            $steamCat = Map-SteamGenre $si.Genres
            if ($steamCat -and $byGroup.ContainsKey($steamCat)) {
                $assignedCat = $steamCat
            }
        }
    }

    # Any game that didn't match a specific genre falls back to 'Other Games' so NO game is dropped
    if (-not $assignedCat) {
        $assignedCat = 'Other Games'
    }

    $entry.Category = $assignedCat
    $byGroup[$assignedCat] += $entry
    $all += $entry
}

Save-SteamCache

# ---------------------------------------------------------------- artwork download (Steam headers, IGDB covers)
$artDir = Join-Path $groupsRoot 'Art'
New-Item -ItemType Directory -Force -Path $artDir | Out-Null
$artDone = 0
foreach ($e in $all) {
    $safe = Get-CleanFile $e.Label
    $artFile = Join-Path $artDir ($safe + '.jpg')
    if (Test-Path $artFile) { continue }
    $url = $null
    if ($e.SteamIcon -and $e.AppId) { $url = "https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/apps/$($e.AppId)/$($e.SteamIcon).jpg" }
    elseif ($e.AppId) { $url = "https://cdn.cloudflare.steamstatic.com/steam/apps/$($e.AppId)/header.jpg" }
    elseif ($e.Cover) { $url = "https://images.igdb.com/igdb/image/upload/t_720p/$($e.Cover).jpg" }
    if (-not $url) { continue }
    try {
        Invoke-WebRequest -Uri $url -UseBasicParsing -OutFile $artFile -TimeoutSec 25
        $artDone++
    } catch { }
}
if ($artDone -gt 0) { Write-Host ("Artwork downloaded: {0} covers." -f $artDone) }

# Steam playtime -> _playtime.json (minutes per name)
$play = Get-SteamPlaytime
try { $play | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $groupsRoot '_playtime.json') } catch {}
if ($play.Count -gt 0) { Write-Host ("Steam playtime imported for {0} games." -f $play.Count) }

# ---------------------------------------------------------------- Global Franchise Clustering & Pop-Outs
$frCluster = @{}     # franchise -> list of entries
foreach ($e in $all) {
    if ($e.Franchise) {
        $k = $e.Franchise
        if (-not $frCluster.ContainsKey($k)) { $frCluster[$k] = @() }
        $frCluster[$k] += $e
    }
}

$theme = $Theme.ToLowerInvariant()
if (@('neon','glass','vivid','stealth','capri','glitch') -notcontains $theme) { $theme = 'glass' }
$icoScript = Join-Path $PSScriptRoot 'make-genre-ico.ps1'
$ws = New-Object -ComObject WScript.Shell
$created = @()

# build the item list for one wheel: series primaries get their franchise
# members attached (pop-out slices); other members are skipped here
function Build-Items($entries) {
    $out = @()
    $seen = @{}
    $localFr = @{}
    foreach ($e in @($entries)) {
        if ($e.Franchise) {
            if (-not $localFr.ContainsKey($e.Franchise)) { $localFr[$e.Franchise] = @() }
            $localFr[$e.Franchise] += $e
        }
    }

    foreach ($e in @($entries)) {
        if ($seen.ContainsKey($e.Path.ToLowerInvariant())) { continue }
        $seen[$e.Path.ToLowerInvariant()] = $true

        $k = $e.Franchise
        $cl = $null
        if ($k -and $localFr.ContainsKey($k)) { $cl = @($localFr[$k]) }
        if ($cl -and $cl.Count -gt 1) {
            # Sort series: by series number first, then release date, undated entries last
            $ordered = @($cl | Sort-Object {
                $num = Get-SeriesNum $_.Label
                $d = 0
                if ($_.PSObject.Properties['Date'] -and $_.Date) {
                    $dv = [string]$_.Date
                    if ($dv -match '^(\d{4})') { $d = [double]$Matches[1] }
                }
                if ($num) {
                    ($num * 10000) + $d
                } elseif ($d -gt 0) {
                    $d
                } else {
                    999999
                }
            })

            # Primary slice: title matching franchise name exactly, else unnumbered/base game, else earliest
            $primary = $ordered | Where-Object { $_.Label -ieq $k -or (Clean-GameTitle $_.Label) -ieq $k } | Select-Object -First 1
            if (-not $primary) {
                $primary = $ordered | Where-Object { (Get-SeriesNum $_.Label) -eq $null } | Select-Object -First 1
            }
            if (-not $primary) { $primary = $ordered[0] }

            if ($e -ne $primary) { continue }
            $others = @($ordered | Where-Object { $_ -ne $primary })
            foreach ($o in $others) { $seen[$o.Path.ToLowerInvariant()] = $true }

            $out += [pscustomobject]@{
                Label         = $primary.Label
                Path          = $primary.Path
                AppId         = $primary.AppId
                IsSteam       = $primary.IsSteam
                Franchise     = $others
                Date          = $primary.Date
                Universe      = $primary.Universe
                Desc          = $primary.Desc
                IsEpic        = $primary.IsEpic
                EpicNamespace = $primary.EpicNamespace
                EpicItemId    = $primary.EpicItemId
                EpicAppName   = $primary.EpicAppName
                EpicUrl       = $primary.EpicUrl
                Icon          = $primary.Icon
                WorkingDir    = $primary.WorkingDir
            }
        } else {
            $out += [pscustomobject]@{
                Label         = $e.Label
                Path          = $e.Path
                AppId         = $e.AppId
                IsSteam       = $e.IsSteam
                Date          = $e.Date
                Desc          = $e.Desc
                Universe      = $e.Universe
                IsEpic        = $e.IsEpic
                EpicNamespace = $e.EpicNamespace
                EpicItemId    = $e.EpicItemId
                EpicAppName   = $e.EpicAppName
                EpicUrl       = $e.EpicUrl
                Icon          = $e.Icon
                WorkingDir    = $e.WorkingDir
            }
        }
    }
    return ,@($out)
}

# Steam games detected from the library manifests must be started THROUGH Steam, otherwise
# Steamworks games fail with "failed to initialize steam". The launcher mangles raw steam:// paths
# (it treats them as relative file paths), so each game gets a tiny .url file that opens
# steam://rungameid/<id>; the wheel points at that file and keeps the exe only as the icon.
function Get-LaunchEntry($it) {
    $path = $it.Path; $icon = $null; $wd = $null
    # Epic games always launch through Epic's protocol handler - never through Steam
    $isEpic = $it.PSObject.Properties['IsEpic'] -and $it.IsEpic
    if ($isEpic) {
        $ns = ''; $itemId = ''; $app = ''
        if ($it.PSObject.Properties['EpicNamespace']) { $ns = [string]$it.EpicNamespace }
        if ($it.PSObject.Properties['EpicItemId']) { $itemId = [string]$it.EpicItemId }
        if ($it.PSObject.Properties['EpicAppName']) { $app = [string]$it.EpicAppName }
        $url = if ($it.PSObject.Properties['EpicUrl'] -and $it.EpicUrl) { [string]$it.EpicUrl } else { "com.epicgames.launcher://apps/${ns}%3A${itemId}%3A${app}?action=launch&silent=true" }
        $linkDir = Join-Path $groupsRoot '_epic_links'
        New-Item -ItemType Directory -Force -Path $linkDir | Out-Null
        $base = (Get-CleanFile ([string]$it.Label)).Trim().TrimEnd('.')
        if (-not $base) { $base = (Get-CleanFile $app).Trim().TrimEnd('.') }
        if (-not $base) { $base = 'EpicGame' }
        $urlFile = Join-Path $linkDir ($base + '.url')
        if (Test-Path -LiteralPath $urlFile) {
            $old = ''
            try { $old = Get-Content -LiteralPath $urlFile -Raw -ErrorAction SilentlyContinue } catch { }
            # Reuse/overwrite our own link for this game; only pick a suffixed name
            # when the file belongs to a different game with the same label.
            if ($old -and ($old -notmatch [regex]::Escape("apps/${ns}%3A${itemId}%3A"))) {
                $suffix = $itemId
                if ($suffix.Length -gt 8) { $suffix = $suffix.Substring(0, 8) }
                $urlFile = Join-Path $linkDir ($base + '-' + $suffix + '.url')
            }
        }
        [IO.File]::WriteAllText($urlFile, "[InternetShortcut]`r`nURL=$url`r`n", [Text.Encoding]::ASCII)
        if ($it.PSObject.Properties['Icon'] -and $it.Icon) { $icon = [string]$it.Icon }
        if ($it.PSObject.Properties['WorkingDir'] -and $it.WorkingDir) { $wd = [string]$it.WorkingDir }
        return [pscustomobject]@{ Path = $urlFile; Icon = $icon; WorkingDir = $wd }
    }
    $isSteam = $it.PSObject.Properties['IsSteam'] -and $it.IsSteam
    $aid = if ($it.PSObject.Properties['AppId']) { [string]$it.AppId } else { '' }
    if ($isSteam -and $aid -match '^\d+$' -and $path -match '\.exe$') {
        $linkDir = Join-Path $groupsRoot '_steam_links'
        New-Item -ItemType Directory -Force -Path $linkDir | Out-Null
        $urlFile = Join-Path $linkDir "$aid.url"
        Set-Content -Path $urlFile -Value "[InternetShortcut]`r`nURL=steam://rungameid/$aid`r`n" -Encoding ASCII
        $icon = $path
        $path = $urlFile
    }
    return [pscustomobject]@{ Path = $path; Icon = $icon; WorkingDir = $wd }
}

function Write-Wheel([string]$name, [string]$accent, $items, [string]$center = 'back', [bool]$desktopLink = $false) {
    if (-not $items -or @($items).Count -eq 0) { return }
    $dir = Join-Path $groupsRoot $name
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $jsonPath = Join-Path $dir 'radial.json'

    $wheelTheme = $script:theme
    if ($script:catTheme.ContainsKey($name)) { $wheelTheme = $script:catTheme[$name] }

    # serialize items (+ franchise pop-outs)
    $jsonItems = @()
    foreach ($it in @($items)) {
        $le = Get-LaunchEntry $it
        $obj = [ordered]@{ label = $it.Label; path = $le.Path }
        if ($le.Icon) { $obj.icon = $le.Icon }
        if ($le.WorkingDir) { $obj.workingDir = $le.WorkingDir }
        if ($it.PSObject.Properties['Date'] -and $it.Date) { $obj.date = [string]$it.Date }
        if ($it.PSObject.Properties['Desc'] -and $it.Desc) {
            $obj.desc = ([string]$it.Desc -replace '\s+', ' ')
            if ($obj.desc.Length -gt 220) { $obj.desc = $obj.desc.Substring(0, 220) }
        }
        if ($it.PSObject.Properties['Universe'] -and $it.Universe) { $obj.universe = [string]$it.Universe }
        if ($it.PSObject.Properties['Franchise'] -and $it.Franchise -and $it.Franchise.Count -gt 0) {
            $obj.franchise = @($it.Franchise | ForEach-Object {
                $fle = Get-LaunchEntry $_
                $fo = [ordered]@{ label = $_.Label; path = $fle.Path }
                if ($fle.Icon) { $fo.icon = $fle.Icon }
                if ($fle.WorkingDir) { $fo.workingDir = $fle.WorkingDir }
                if ($_.PSObject.Properties['Date'] -and $_.Date) { $fo.date = [string]$_.Date }
                $fo
            })
        }
        $jsonItems += $obj
    }

    $json = [ordered]@{
        group  = $name
        accent = $accent
        theme  = $wheelTheme
        icon   = 'wheel.ico'
        center = $center
        items  = $jsonItems
    }
    $json | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 $jsonPath

    # genre glyph icon (falls back to the app icon if drawing fails)
    $style  = 'wheel'
    if ($script:iconStyles.ContainsKey($name)) { $style = $script:iconStyles[$name] }
    $icoPath = Join-Path $dir 'wheel.ico'
    if ((-not (Test-Path $icoPath)) -or $ForceIcons) {
        try {
            & $icoScript -Style $style -Accent $accent -Out $icoPath | Out-Null
        } catch {
            Write-Warning ("icon for '{0}' failed: {1}" -f $name, $_.Exception.Message)
        }
    }

    # desktop shortcut: only the hub gets one; stale genre lnk files are removed
    if ($desktopLink) {
        $lnkPath  = Join-Path $desktop ("$name.lnk")
        $shortcut = $ws.CreateShortcut($lnkPath)
        $shortcut.TargetPath = $exe
        $shortcut.Arguments = ('--open "{0}"' -f $jsonPath)
        $shortcut.Description = "Radial wheel: $name (double-click to open)"
        if (Test-Path $icoPath) { $shortcut.IconLocation = "$icoPath,0" }
        else { $shortcut.IconLocation = "$exe,0" }
        $shortcut.Save()
    } elseif (Test-Path (Join-Path $desktop ("$name.lnk"))) {
        Remove-Item (Join-Path $desktop ("$name.lnk")) -Force -ErrorAction SilentlyContinue
    }

    $script:created += [pscustomobject]@{ Name = $name; Count = @($items).Count; Icon = $style }
}

# genre wheels: no desktop icon, centre = Back
foreach ($cat in $catOrder) { Write-Wheel $cat $cats[$cat].accent (Build-Items $byGroup[$cat]) 'back' $false }
Write-Wheel 'All Games' '#5865F2' (Build-Items $all) 'back' $false

# ---------------------------------------------------------------- the hub: one desktop wheel containing every genre
$hubItems = @()
foreach ($cat in ($catOrder + @('All Games'))) {
    $subJson = Join-Path $groupsRoot ($cat + '\radial.json')
    if (-not (Test-Path $subJson)) { continue }
    try {
        $sub = Get-Content $subJson -Raw | ConvertFrom-Json
        $n = @($sub.items).Count
        if ($n -eq 0 -or -not $n) { continue }
        $hubItems += [pscustomobject]@{
            Label = [string]$cat
            Icon  = ('..\' + $cat + '\wheel.ico')
            Wheel = [string]$cat
        }
    } catch { }
}

if ($hubItems.Count -gt 0) {
    $hubDir = Join-Path $groupsRoot 'Games'
    New-Item -ItemType Directory -Force -Path $hubDir | Out-Null
    $hubJson = Join-Path $hubDir 'radial.json'
    $hubTheme = $theme
    if ($catTheme.ContainsKey('Games')) { $hubTheme = $catTheme['Games'] }
    $json = [ordered]@{
        group  = 'Games'
        accent = '#B48EFF'
        theme  = $hubTheme
        icon   = 'wheel.ico'
        center = 'gamble'
        items  = @($hubItems | ForEach-Object { [ordered]@{ label = $_.Label; icon = $_.Icon; wheel = $_.Wheel } })
    }
    $json | ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 $hubJson

    $hubIco = Join-Path $hubDir 'wheel.ico'
    if ((-not (Test-Path $hubIco)) -or $ForceIcons) {
        try { & $icoScript -Style 'wheel' -Accent '#B48EFF' -Out $hubIco | Out-Null } catch { }
    }
    $hubLnk = Join-Path $desktop 'Games.lnk'
    $shortcut = $ws.CreateShortcut($hubLnk)
    $shortcut.TargetPath = $exe
    $shortcut.Arguments = ('--open "{0}"' -f $hubJson)
    $shortcut.Description = "Radial Launcher: every genre wheel in one hub (centre dice = gamble)"
    if (Test-Path $hubIco) { $shortcut.IconLocation = "$hubIco,0" }
    else { $shortcut.IconLocation = "$exe,0" }
    $shortcut.Save()

    Write-Host 'Hub wheel ready: Games.lnk opens the master wheel (genres inside, centre dice = GAMBLE).'
}

# ---------------------------------------------------------------- report
$created | ForEach-Object { Write-Host ("{0,-26} {1,3} items  [{2}]" -f $_.Name, $_.Count, $_.Icon) }
$frTotal = 0
foreach ($k in $frCluster.Keys) { $frTotal += [Math]::Max(0, @($frCluster[$k]).Count - 1) }
Write-Host ("Non-game shortcuts skipped, {0} game shortcuts total ({1} hidden inside franchise pop-outs)." -f $all.Count, $frTotal)
Write-Host ("Desktop icon: Games.lnk (hub) -> {0}" -f $desktop)
# ---------------------------------------------------------------- backdrop backfill (Steam heroes + SGDB for non-Steam games)
# Runs in background so the launcher opens immediately while art downloads.
try {
    $bdScript = Join-Path $PSScriptRoot 'get-backdrops.ps1'
    if (Test-Path $bdScript) {
        Start-Process -FilePath "powershell.exe" -ArgumentList "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$bdScript`"" -WindowStyle Hidden
    }
} catch { }
