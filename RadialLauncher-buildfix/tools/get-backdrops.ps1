# Downloads fullscreen backdrop art into Documents\Game Groups\Backdrops for every
# game in _steam_cache.json.
#
# v3: adds SteamGridDB as a second source:
#   1. Steam library_hero.jpg (CDN) for the cached appid  (as before)
#   2. Steam store-search to find an appid for non-Steam labels  (as in v2)
#   3. SteamGridDB heroes/steam/{appid} for games whose Steam hero is missing
#      (the _backdrop_miss.json entries - retried once on SGDB, then cached)
#   4. SteamGridDB search + heroes/game/{id} for labels with no appid at all
#      (Zelda, Minecraft, osu!lazer, ...) - needs tools\sgdb_keys.txt
# SGDB resolutions (id / miss) are cached in _backdrop_gameids.json.
#
# Safe to run repeatedly - existing files are never re-downloaded or modified.
param([switch]$Force, [string]$Only)   # -Only 'subname' runs the pass for matching labels only

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch {}

$groupsRoot = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Game Groups'
$bdDir      = Join-Path $groupsRoot 'Backdrops'
New-Item -ItemType Directory -Force -Path $bdDir | Out-Null

# diagnostic log: overwritten each run so friends can just send one file
$logPath = Join-Path $groupsRoot '_backdrop_log.txt'
function Log([string]$msg) {
    try { Add-Content -Path $logPath -Value ('[' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '] ' + $msg) -Encoding UTF8 } catch {}
}
try { Set-Content -Path $logPath -Value ('[' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '] get-backdrops started' + $(if ($Only) { " (-Only '$Only')" }) + $(if ($Force) { ' (-Force)' })) -Encoding UTF8 } catch {}
trap { Log ('FATAL: ' + $_.Exception.Message) }   # log then rethrow so the run still terminates loudly

$missPath   = Join-Path $groupsRoot '_backdrop_miss.json'
$resolvedPath = Join-Path $groupsRoot '_backdrop_appids.json'
$sgdbCachePath = Join-Path $groupsRoot '_backdrop_gameids.json'

$miss = @{}
if ((Test-Path $missPath) -and -not $Force) {
    try { $raw = Get-Content $missPath -Raw | ConvertFrom-Json; foreach ($p in $raw.PSObject.Properties) { $miss[$p.Name] = $p.Value } } catch { $miss = @{} }
}

$resolved = @{}
if (Test-Path $resolvedPath) {
    try { $raw = Get-Content $resolvedPath -Raw | ConvertFrom-Json; foreach ($p in $raw.PSObject.Properties) { $resolved[$p.Name] = $p.Value } } catch { $resolved = @{} }
}
function Save-Resolved { try { $resolved | ConvertTo-Json | Set-Content -Encoding UTF8 $resolvedPath } catch {} }

$sgdbCache = @{}
if (Test-Path $sgdbCachePath) {
    try { $raw = Get-Content $sgdbCachePath -Raw | ConvertFrom-Json; foreach ($p in $raw.PSObject.Properties) { $sgdbCache[$p.Name] = $p.Value } } catch { $sgdbCache = @{} }
}
function Save-SgdbCache { try { $sgdbCache | ConvertTo-Json | Set-Content -Encoding UTF8 $sgdbCachePath } catch {} }

# user-editable alias map: cache-key -> full searchable game name
# ("p 4 g" -> "Persona 4 Golden"), used when a label is an abbreviation
$aliasPath = Join-Path $groupsRoot '_backdrop_aliases.json'
$aliases = @{}
if (-not (Test-Path $aliasPath)) {
    # first run on a fresh machine: start from the curated seed shipped in tools\
    $seed = Join-Path $PSScriptRoot 'aliases_seed.json'
    if (Test-Path $seed) { try { Copy-Item $seed $aliasPath -Force } catch {} }
}
if (Test-Path $aliasPath) {
    try { $raw = Get-Content $aliasPath -Raw | ConvertFrom-Json; foreach ($p in $raw.PSObject.Properties) { $aliases[$p.Name] = $p.Value } } catch { $aliases = @{} }
}

# ---------------------------------------------------------------- SGDB key
$sgdbKey = $null
$keysFile = Join-Path $PSScriptRoot 'sgdb_keys.txt'
if (Test-Path $keysFile) {
    foreach ($line in (Get-Content $keysFile)) {
        if ($line -match 'api_key\s*=\s*(\S+)') { $sgdbKey = $Matches[1] }
    }
}
$sgdbHeaders = $null
if ($sgdbKey) { $sgdbHeaders = @{ Authorization = 'Bearer ' + $sgdbKey } }
if ($sgdbKey) { Log 'SGDB key: loaded from sgdb_keys.txt' } else { Log 'SGDB key: NOT FOUND - tools\sgdb_keys.txt missing or unreadable; only Steam hero art will work' }
$sgdbLive = $false   # flipped on at the first successful SGDB call

function Get-CleanFile([string]$s) {
    return ($s -replace '[\\/:*?"<>|]', ' ' -replace '\s+', ' ').Trim()
}

# strict match: lowercase, strip diacritics, strip everything except a-z0-9
# (mojibake junk like 'br-tal' -> 'brtal' cannot be fixed, use an id alias for those)
function Get-Norm([string]$s) {
    if (-not $s) { return '' }
    $l = $s.ToLowerInvariant()
    try {
        $decomposed = $l.Normalize([System.Text.NormalizationForm]::FormD)
        $clean = ''
        foreach ($c in $decomposed.ToCharArray()) {
            if ([Globalization.CharUnicodeInfo]::GetUnicodeCategory($c) -ne [Globalization.UnicodeCategory]::NonSpacingMark) { $clean += $c }
        }
        $l = $clean
    } catch { }
    return (($l -replace '[^a-z0-9]', ''))
}

# ---------------------------------------------------------------- Steam store-search (no key)
function Find-AppId([string]$label) {
    $norm = Get-Norm $label
    if (-not $norm) { return $null }
    $term = [Uri]::EscapeDataString($label)
    try {
        $r = Invoke-RestMethod -Uri "https://store.steampowered.com/api/storesearch/?term=$term&cc=us&l=en" -UseBasicParsing -TimeoutSec 20
    } catch { return $null }
    $hits = @()
    foreach ($it in @($r.items)) {
        if ((Get-Norm $it.name) -eq $norm) { $hits += [string]$it.id }
    }
    if ($hits.Count -eq 1) { return $hits[0] }
    return $null
}

# ---------------------------------------------------------------- SteamGridDB
# true on first OK, fatal on key errors so we never cache bogus "misses"
function Assert-SgdbOk([string]$json, [string]$context) {
    $obj = $json | ConvertFrom-Json
    if ($obj.success) { return $obj }
    $msg = ''
    try { $msg = [string]$obj.error } catch {}
    if ($msg -match 'auth|key|token|forbidden|403') { throw "SteamGridDB rejected the API key ($context): $msg" }
    return $null
}

# initials of a game name: first alnum char of each token ("Persona 4 Golden" -> "p4g")
function Get-Initials([string]$s) {
    if (-not $s) { return '' }
    $out = ''
    foreach ($m in [regex]::Matches($s.ToLowerInvariant(), '[a-z0-9]+')) { $out += $m.Value.Substring(0, 1) }
    return $out
}

function Find-SgdbId([string]$label, [bool]$exactOnly = $false) {
    if (-not $sgdbHeaders) { return $null }
    $norm = Get-Norm $label
    if (-not $norm) { return $null }
    $term = [Uri]::EscapeDataString($label)
    try {
        $resp = Invoke-WebRequest -Uri "https://www.steamgriddb.com/api/v2/search/autocomplete/$term" -Headers $sgdbHeaders -UseBasicParsing -TimeoutSec 20
    } catch { return $null }
    try { $ok = Assert-SgdbOk $resp.Content 'search' } catch { throw }
    if (-not $ok) { return $null }
    $exact = $null; $bestRelaxed = $null; $bestLen = [int]::MaxValue; $bestInit = $null; $initLen = [int]::MaxValue
    foreach ($g in @($ok.data)) {
        $dn = Get-Norm $g.name
        if ($dn -eq $norm) { if (-not $exact) { $exact = [string]$g.id } continue }
        if ($exactOnly) { continue }   # appid known: no guessing, prevents 'metal shell' -> 'METAL' style mix-ups
        if ($dn.StartsWith($norm) -or $dn.Contains($norm) -or $norm.StartsWith($dn) -or $norm.Contains($dn)) {
            if ($dn.Length -lt $bestLen) { $bestRelaxed = [string]$g.id; $bestLen = $dn.Length }
        }
        else {
            # acronym tier: "p4g" matches "Persona 4 Golden" by initials;
            # also by initials-suffix ("asbr" -> JoJo's ... All-Star Battle R)
            $ini = Get-Initials $g.name
            if ($ini -ne $dn -and ($ini -eq $norm -or ($norm.Length -ge 3 -and $ini.EndsWith($norm)))) {
                if ($ini.Length -lt $initLen) { $bestInit = [string]$g.id; $initLen = $ini.Length }
            }
        }
    }
    if ($exact) { return $exact }
    if ($bestRelaxed) { return $bestRelaxed }
    return $bestInit   # shortened labels ("p4g", "asbr") win via initials
}

# returns hero image url for an SGDB game id, or $null
function Get-SgdbHero([string]$sgdbId) {
    if (-not $sgdbHeaders) { return $null }
    try {
        $resp = Invoke-WebRequest -Uri "https://www.steamgriddb.com/api/v2/heroes/game/$sgdbId" -Headers $sgdbHeaders -UseBasicParsing -TimeoutSec 20
    } catch { return $null }
    try { $ok = Assert-SgdbOk $resp.Content 'heroes/game' } catch { throw }
    if (-not $ok -or -not $ok.data) { return $null }
    foreach ($h in @($ok.data)) {
        if (-not $h.nsfw -and $h.url) { return [string]$h.url }
    }
    return $null
}

# returns hero image url via SGDB's steam index for a steam appid, or $null
function Get-SgdbHeroBySteam([string]$appid) {
    if (-not $sgdbHeaders -or -not $appid) { return $null }
    try {
        $resp = Invoke-WebRequest -Uri "https://www.steamgriddb.com/api/v2/heroes/steam/$appid" -Headers $sgdbHeaders -UseBasicParsing -TimeoutSec 20
    } catch { return $null }
    try { $ok = Assert-SgdbOk $resp.Content 'heroes/steam' } catch { throw }
    if (-not $ok -or -not $ok.data) { return $null }
    foreach ($h in @($ok.data)) {
        if (-not $h.nsfw -and $h.url) { return [string]$h.url }
    }
    return $null
}

function Get-Backdrop([string]$url, [string]$dest) {
    $tmp = Join-Path $env:TEMP 'bd_sgdb.jpg'
    try {
        Invoke-WebRequest -Uri $url -UseBasicParsing -OutFile $tmp -TimeoutSec 30
        Move-Item $tmp $dest -Force
        return $true
    } catch { return $false }
}

$cachePath = Join-Path $groupsRoot '_steam_cache.json'
if (-not (Test-Path $cachePath)) { throw "_steam_cache.json not found - run make-game-groups.ps1 first" }

$raw = Get-Content $cachePath -Raw | ConvertFrom-Json
$done = 0; $skipped = 0; $fail = 0; $res = 0; $sgdbDone = 0; $sgdbFail = 0

foreach ($p in $raw.PSObject.Properties) {
    $label = $p.Name
    if ($Only -and ($label -notlike ('*' + $Only + '*'))) { continue }
    $v = $p.Value

    # cache shapes: null/empty, plain array (genres only), or object with appid
    $appid = $null
    if ($null -ne $v -and -not ($v -is [array])) {
        try { $appid = [string]$v.appid } catch { $appid = $null }
        if ($appid -eq '' -or $appid -eq '0') { $appid = $null }
    }

    # resolve non-Steam labels via store-search (cached)
    if (-not $appid) {
        $rk = $label.Trim().ToLowerInvariant()
        $haveRes = $resolved.ContainsKey($rk)
        if ($haveRes -and -not $Force) {
            $rv = $resolved[$rk]
            if ($rv -and "$rv" -ne 'false') { $appid = [string]$rv }
        } else {
            $found = Find-AppId $label
            $resolved[$rk] = if ($found) { $found } else { $false }
            $res++
            if ($found) { $appid = $found }
            if (($res % 10) -eq 0) { Save-Resolved }
        }
    }

    $name   = Get-CleanFile $label
    $bdFile = Join-Path $bdDir ($name + '.jpg')
    if ((Test-Path $bdFile) -and -not $Force) { $skipped++; continue }

    $tmpFile = Join-Path $env:TEMP ('bd_' + ($name -replace '[^\w]', '' ) + '.jpg')
    $gotIt = $false

    # ---- source 1+2: Steam CDN hero for a known appid (unless SGDB retry is pending)
    if ($appid -and ((-not $miss.ContainsKey($appid)) -or $Force)) {
        $url = "https://cdn.cloudflare.steamstatic.com/steam/apps/$appid/library_hero.jpg"
        try {
            Invoke-WebRequest -Uri $url -UseBasicParsing -OutFile $tmpFile -TimeoutSec 25
            Move-Item $tmpFile $bdFile -Force
            $done++; $gotIt = $true
        } catch {
            $url2 = "https://cdn.cloudflare.steamstatic.com/steam/apps/$appid/header_2x.jpg"
            try {
                Invoke-WebRequest -Uri $url2 -UseBasicParsing -OutFile $tmpFile -TimeoutSec 25
                Move-Item $tmpFile $bdFile -Force
                $done++; $gotIt = $true
            } catch {
                # last resort: even a 460x215 header is better than no art for the slice thumbnail
                $url3 = "https://cdn.cloudflare.steamstatic.com/steam/apps/$appid/header.jpg"
                try {
                    Invoke-WebRequest -Uri $url3 -UseBasicParsing -OutFile $tmpFile -TimeoutSec 20
                    Move-Item $tmpFile $bdFile -Force
                    $done++; $gotIt = $true
                } catch { $miss[$appid] = $true }
            }
        }
    }

    # ---- source 3: SGDB hero via steam appid (covers CDN misses + header_2x fallback)
    if (-not $gotIt -and $appid -and $sgdbHeaders) {
        $skey = 'steam:' + $appid
        $haveSgdb = $sgdbCache.ContainsKey($skey)
        if (-not $haveSgdb -or $sgdbCache[$skey] -or ($Force -and -not $sgdbCache[$skey])) {
            try {
                $sgdbLive = $true
                $hurl = Get-SgdbHeroBySteam $appid
                if ($hurl -and (Get-Backdrop $hurl $bdFile)) { $sgdbDone++; $gotIt = $true }
                elseif (-not $sgdbCache.ContainsKey($skey)) { $sgdbCache[$skey] = $false; $sgdbFail++ }
            } catch {
                Write-Host ('SGDB key check failed: ' + $_.Exception.Message)
                Log ('SGDB key check failed (steam:' + $appid + '): ' + $_.Exception.Message)
                break   # dead key: stop immediately, nothing bogus was cached yet
            }
        }
    }

    # ---- source 4: SGDB search by label (Zelda-style non-Steam games)
    if (-not $gotIt -and $sgdbHeaders) {
        $skey = $label.Trim().ToLowerInvariant()
        $haveSgdb = $sgdbCache.ContainsKey($skey)
        $haveAlias = $aliases.ContainsKey($skey)          # alias always wins over a cached id
        if ($haveAlias -or -not $haveSgdb -or $sgdbCache[$skey] -or ($Force -and -not $sgdbCache[$skey])) {
            try {
                $sgdbLive = $true
                $searchLabel = $label
                if ($aliases.ContainsKey($skey)) { $searchLabel = [string]$aliases[$skey] }   # abbreviation -> full name / id route
                $gid = $null; $hurl = $null
                if ($searchLabel -match '^\d+$') {
                    $gid = $searchLabel                       # alias holds a raw SGDB game id - no search
                    $hurl = Get-SgdbHero $gid
                } elseif ($searchLabel -match '^steam:(\d+)$') {
                    $hurl = Get-SgdbHeroBySteam $Matches[1]   # alias routes straight to SGDB's steam index
                } else {
                    $gid = Find-SgdbId $searchLabel ([bool]$appid)   # appid known -> exact matches only
                    if ($gid) { $hurl = Get-SgdbHero $gid }
                }
                if ($hurl -and (Get-Backdrop $hurl $bdFile)) {
                    $sgdbDone++; $gotIt = $true
                    $sgdbCache[$skey] = if ($gid) { $gid } else { $searchLabel }   # remembered for fast reruns
                    Log ("SGDB ok: '{0}' -> {1}" -f $label, ($sgdbCache[$skey]))
                } elseif ($gid) { $sgdbFail++ }
                else { Log ("SGDB miss: '{0}' (no id found for '{1}')" -f $label, $searchLabel) }
            } catch {
                Write-Host ('SGDB key check failed: ' + $_.Exception.Message)
                Log ("SGDB key check failed (search '{0}'): {1}" -f $label, $_.Exception.Message)
                break
            }
        } elseif ($sgdbCache[$skey]) {
            try {
                $sgdbLive = $true
                $cachedId = [string]$sgdbCache[$skey]
                if ($cachedId -match '^steam:(\d+)$') { $hurl = Get-SgdbHeroBySteam $Matches[1] }
                else { $hurl = Get-SgdbHero $cachedId }
                if ($hurl -and (Get-Backdrop $hurl $bdFile)) { $sgdbDone++; $gotIt = $true }
            } catch {
                Write-Host ('SGDB key check failed: ' + $_.Exception.Message)
                Log ("SGDB key check failed (cached '{0}'): {1}" -f $label, $_.Exception.Message)
                break
            }
        }
    }

    if (-not $gotIt) { $sgdbFail++ }
    if (($sgdbDone % 10) -eq 0 -and ($done -gt 0 -or $sgdbDone -gt 0)) { Save-SgdbCache }
}

Save-Resolved
try { $miss | ConvertTo-Json | Set-Content -Encoding UTF8 $missPath } catch {}
Save-SgdbCache

$summary = "Backdrops: steam heroes {0}, SGDB heroes {1}, already present {2}, store-search resolved {3}, still missing {4}." -f $done, $sgdbDone, $skipped, $res, $sgdbFail
Write-Host $summary
Log $summary
Log 'get-backdrops finished'

