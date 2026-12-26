# Radial Launcher

A Fortnite-emote-wheel-style app launcher for Windows. Open a folder (or the desktop) and a
wheel appears at your cursor: the group stays in the center, every launchable item is a slice
around it. Point at a slice, click, done.

![themes](https://img.shields.io/badge/themes-neon%20%7C%20glass%20%7C%20vivid%20%7C%20stealth-blue)
![platform](https://img.shields.io/badge/platform-Windows%2010%2F11-lightgrey)
![.NET](https://img.shields.io/badge/.NET%20Framework-4.x-purple)

```
              ╭───────────╮
              │  center   │      group name / icon stays in the middle
        ╭─────┼───────────┼─────╮
        │ DS1 │   Dark    │ DS2 │   each item is a slice
        ╰─────┼───────────┼─────╯
              │  Souls    │
              ╰───────────╯
```

## Features

- **Double-click = regenerate** — run `RadialLauncher.exe` with no arguments and it re-scans your
  shortcuts, re-fetches Steam info/art/playtime, rebuilds every wheel, then opens the hub. (Or
  `--generate` to regenerate and exit. `Games.lnk` reopens the hub instantly.)
- **One hub wheel for everything** — a single `Games.lnk` on the desktop holds every genre;
  clicking a genre slice opens that wheel *inside* the same window, and the centre circle (or
  `Esc`/`Backspace`) goes back.
- **🎮 GAMBLE dice** — the hub wheel's centre is a holographic dice. Click it and 6 random games
  from your whole library are rolled into a temporary **Random** wheel (Space/G works too).
- **Living Covers** — hovering a game fills the centre circle with its real cover art (slow Ken
  Burns drift), shows its name on the circle, and a description card appears under the wheel with
  **playtime, release year and universe chip**.
- **Adaptive atmosphere** — the wheel recolours itself from the hovered game's artwork (the whole
  palette tracks the cover), and per-wheel animations react to your Theme Studio speed setting.
- **Franchise pop-outs** — games from the same series (Dark Souls, Zelda, CoD, Resident Evil, …)
  cluster into one big slice with a `+N` badge; hovering it pops the rest of the series out as
  smaller animated slices beyond the wheel's edge. Each launches its own game.
- **Franchises as constellations** — every series is a star system: a glowing star on the parent
  slice, thin star-lines to each game, twinkling planet-stars on the pop-out anchors.
- **Multiverse franchises** — games that share a universe (Soulsborne, Rockstar's worlds, …) are
  connected by animated dashed star-lines across the wheel.
- **Playtime pill** — hover a series (or one of its pop-out games) and a pill shows your Steam
  playtime ("12.4 h") just beyond the fan.
- **Franchise timeline (T)** — select a series and press `T` for its entire history as a wheel:
  release dates, chronological order, remasters and sequels side by side.
- **Chronological order (C)** — toggle every wheel between natural name order and release-date
  order (franchise fans included).
- **Gaming Wrapped (W)** — a report wheel of your most-played games by Steam playtime.
- **Voice commands (hold V)** — push-to-talk: hold `V`, say a game or franchise name, and its
  wheel opens with the slice lit. Uses the Windows speech engine, no cloud calls.
- **Theme Studio** — `tools\Theme Studio.bat` opens sliders/pickers for geometry, colours,
  animation easing/speed, fonts, accent, adaptive artwork and sounds, saved to
  `Documents\Game Groups\theme.json`.
- **Emote-wheel interaction** — selection is by angle from the center, with a dead zone so you
  don't misfire in the middle.
- **Pagination** — groups with more than 10 items split into 8-per-page pages; scroll with the
  mouse wheel, dots show under the wheel.
- **Keyboard** — `1`–`9` launch directly, arrow keys + `Enter` cycle and launch,
  `PageUp`/`PageDown` switch pages, `Esc`/`Backspace` steps back between wheels.
- **Themes** — `neon`, `glass`, `vivid`, `stealth` (per-wheel, set `theme` in `radial.json`, or
  run `Choose theme.bat` to rebuild everything in a different look).
- **High-quality icons** — extracts the real 256 px icon resource from each executable (not the
  blurry 32 px system icon).
- **Custom icons** — drop any PNG/JPG/ICO onto a wheel's icon; it's converted to a multi-size
  `.ico` automatically.
- **Genre wheel generator** — scan your desktop shortcuts into per-genre wheels (Souls, Horror,
  Racing, Zelda, …) with a unique glyph icon per genre — with Steam Store metadata, cover-art
  downloads and Steam playtime import; IGDB keys unlock publisher-accurate franchises.
- **No SDK installs** — builds with the C# compiler that ships with Windows (`.NET Framework 4.x`).
- **Right-click integration** (optional) — `--install` adds "Open Radial Menu" to folder
  right-click menus (HKCU, no admin needed).

## Requirements

- Windows 10 / 11
- .NET Framework 4.x (ships with Windows — nothing to install)
- To rebuild from source: PowerShell 5+ (built in) and `csc.exe`
  (at `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`)

## Getting started

### Option A — Use the prebuilt binary

1. Download `RadialLauncher.exe` from the [Releases](../../releases) page.
2. Double-click it → your game wheels regenerate (Steam info, covers, playtime) and the hub
   wheel opens. First run takes a minute; after that everything is cached.

### Option B — Build from source

```powershell
git clone https://github.com/<you>/radial-launcher.git
cd radial-launcher
.\build.ps1
# -> RadialLauncher.exe
```

### Option C — Right-click integration

```powershell
.\RadialLauncher.exe --install      # adds "Open Radial Menu" to folder right-click
.\RadialLauncher.exe --uninstall    # removes it
```

## Usage

| Command | What it does |
|---|---|
| `RadialLauncher.exe` | Regenerate wheels + open the hub wheel |
| `RadialLauncher.exe --demo` | Demo wheel (built-in Windows tools) |
| `RadialLauncher.exe --generate` | Regenerate wheels, then exit |
| `RadialLauncher.exe <folder>` | Wheel for that folder's launchable contents |
| `RadialLauncher.exe <group.json>` | Wheel from a config file |
| `RadialLauncher.exe "game.lnk"` | Wheel for the folder a shortcut points to |
| `RadialLauncher.exe --install` | Add **Open Radial Menu** to folder right-click (HKCU, no admin) |
| `RadialLauncher.exe --uninstall` | Remove the right-click entry |

### Interacting with the wheel

- **Launch:** move toward a slice and click.
- **Franchise slices:** hover a slice with a `+N` badge to pop the series out; click the small
  slices to launch those games. Constellation lines link the series, and a playtime pill shows
  your hours on the hovered game.
- **Living Covers:** hover any game — its cover fills the centre circle, the wheel recolours to
  match the art, and a description card slides in below (description, playtime, year, universe).
- **Centre circle:** on the hub wheel it's the GAMBLE dice; on genre wheels it goes back.
- **Close:** `Esc` steps back between wheels (and closes on the first), right-click or clicking
  outside closes instantly.
- **Pages:** mouse-wheel scrolls through pages (page dots under the wheel).
- **Keyboard:**
  - `1`–`9` launch directly; arrows + `Enter` cycle and launch; `PageUp`/`PageDown` switch pages.
  - `Space`/`G` rolls the dice on the hub.
  - `T` — franchise timeline of the hovered series (chronological history).
  - `C` — toggle chronological/release-date order for the current wheel.
  - `W` — open the Gaming Wrapped wheel.
  - `V` (hold) — voice command: say a game or franchise name.

## Configuring a group

Drop a `radial.json` inside a folder (or point at any `group.json`) to control exactly what
appears. See `examples/dark-souls.json`:

```json
{
  "group": "Dark Souls",
  "accent": "#FF7A2E",
  "theme": "glass",
  "icon": "wheel.ico",
  "items": [
    { "label": "Dark Souls 1", "path": "C:/Games/DS1/DarkSoulsRemastered.exe" },
    { "label": "Dark Souls 3", "path": "C:/Games/DS3/DarkSoulsIII.exe",
      "args": "-nosplash", "workingDir": "C:/Games/DS3" },
    { "label": "Elden Ring", "path": "C:/Games/EldenRing/eldenring.exe",
      "franchise": [
        { "label": "Nightreign", "path": "C:/Games/EldenRing NR/nightreign.exe" }
      ] }
  ]
}
```

- `path`, `args`, `workingDir`, `icon` are relative to the config's folder when not absolute.
- `icon` accepts `.png/.ico/.jpg/...`; anything else uses the icon Windows Explorer would
  show (exe / shortcut / folder icons).
- `accent` tints hover highlights, the bloom and the center ring.
- `theme` is one of `neon`, `glass`, `vivid`, `stealth`.
- `franchise` on an item adds pop-out sub-slices that appear when the parent is hovered
  (used for game series — the generator fills this automatically).
- A slice may carry `"wheel": "Name"` instead of `path`: clicking it opens the wheel
  `Documents\Game Groups\Name\radial.json` inside the same window
  (`"center": "gamble"` on the hub adds the dice, `"center": "back"` makes the
  centre circle go back).

## Generating genre wheels from your desktop

Double-click **`Generate Wheels.bat`**, **or just double-click `RadialLauncher.exe`**. This scans
your Desktop (and the Public Desktop) for `.lnk` shortcuts **plus every Steam library folder it
can detect automatically**, groups games into per-genre wheels (Souls, Horror, Racing, Zelda, …),
writes `radial.json` files under `Documents\Game Groups\<genre>\`, and creates ONE desktop icon:
**`Games.lnk`** — the hub wheel that contains all genres. Series games (Dark Souls, Zelda,
Call of Duty, …) are grouped into franchise pop-outs automatically. Your original shortcuts
are never moved or deleted.

While scanning it also:

- pulls genres, release dates and descriptions from the **Steam Store API** (no key needed,
  cached),
- downloads **cover art** for every game to `Game Groups\Art\` — those covers power the Living
  Covers centre circle,
- imports your **Steam playtime** (minutes per game) into `_playtime.json` — this feeds the
  playtime pill and Gaming Wrapped,
- with **IGDB keys** (optional): clusters franchises using IGDB's actual `franchise` database and
  gets release dates/summaries/covers from IGDB for non-Steam games too.
- asks **Wikidata** (free, no key) for franchise/series membership — works even with no IGDB keys.

Franchise priority order: **manual override → Wikidata → IGDB → built-in keyword map.**

### Franchise overrides (always win)

`Documents\Game Groups\_franchise_overrides.json` lets you pin a franchise by hand; it is
created automatically with examples the first time you generate. Keys are either the game's
shortcut label or `appid:<steamAppId>`:

```json
{ "Bloodborne": "Soulsborne", "appid:374320": "Dark Souls" }
```

Wikidata results are cached in `Documents\Game Groups\_wikidata_cache.json` (90-day expiry:
only successful matches and confirmed no-matches are cached), and the generator ends by
printing which games it matched via Steam ID / name search and which stayed unmatched, so
you know what to override. Run `make-game-groups.ps1 -RefreshFranchises` to force a fresh
Wikidata lookup. If Wikidata is unreachable the generator silently falls back to the next
source and keeps working.

### IGDB keys (optional, more accurate franchises)

Drop two lines into `tools\igdb_keys.txt` (free account at igdb.com → API access):

```
client_id = abc123...
client_secret = def456...
```

Without keys the generator falls back to its built-in keyword list + release-date sorting;
with keys IGDB fills in franchises Wikidata could not resolve (priority: overrides →
Wikidata → IGDB → keywords) and provides dates/summaries/covers for non-Steam games.

Also available: **`Scan folder for games.bat`** / **`Scan folder for games (GUI).bat`** to
classify non-Steam game folders, **`Choose theme.bat`** to rebuild all wheels in another
theme, and **`Theme Studio.bat`** for colours/geometry/animation/sounds.

Options:

```powershell
.\tools\make-game-groups.ps1 -Theme glass      # theme for all wheels
.\tools\make-game-groups.ps1 -ForceIcons       # regenerate wheel.ico (overwrites custom icons)
.\tools\make-game-groups.ps1 -Folders "D:\MyGames"   # classify extra game folders too
```

### Custom icons

Replace a wheel's icon with any image:

```powershell
.\tools\set-wheel-icon.ps1 -Group "Souls & Sword-Slingers" -Icon "C:\path\to\pic.png"
```

Or drag an image onto `tools\Drop image here.bat`. Or just drop a file named `wheel.ico` /
`custom.ico` into the group folder and edit the `"icon"` line in `radial.json`.

## Source layout

```
src/Program.cs          entry point, arg parsing, generate-on-launch
src/Config.cs           group/item model, folder scan, JSON config, launching,
                        ui theme, artwork/colour helpers, playtime, launch log
src/Icons.cs            shell icon extraction (256 px) + image loading (cached)
src/WheelView.cs        the wheel: geometry, hit-testing, hover, drawing, themes,
                        living covers, constellations, playtime pill, info card
src/RadialWindow.cs     transparent fullscreen overlay window, navigation keys,
                        timeline / order / wrapped wheels, push-to-talk
src/Voice.cs            System.Speech push-to-talk recognizer (hold V)
src/ShellIntegration.cs HKCU "Open Radial Menu" registry entry
src/Native.cs           P/Invoke: DPI, shell icons, tool-window style
build.ps1               one-command build (uses Windows' built-in csc.exe)
tools/make-icon.ps1          generates assets/app.ico
tools/make-game-groups.ps1   genre wheel generator (Steam + IGDB + art + playtime)
tools/make-genre-ico.ps1     per-genre glyph icon generator
tools/set-wheel-icon.ps1     convert an image to a wheel icon
tools/Theme Studio.bat       Theme Studio GUI (geometry/colors/animation/sounds)
```

## Credits

Created by **ashen.exe**. Radial Launcher v4.0.

Built with C# / WPF on .NET Framework, compiled with the C# compiler that ships with Windows.

Contributions, issues and pull requests are welcome.