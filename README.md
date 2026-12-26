# Radial Launcher

A game launcher for Windows that turns your desktop into a game wheel. Right-click a folder or icon and your games fan out around it, emote-wheel style.

## Features

- **Radial wheel:** pick a game from a ring of artwork around a central hub.
- **Card view:** search and sort your library in a grid or list.
- **Game detection:** finds installed games, including Steam titles.
- **Franchise grouping:** uses Wikidata to group games in the same series, even when their titles differ.
- **Preview card:** hero art, stats and a description for the selected game.
- **Now Playing:** streams a 30-second soundtrack preview from Deezer, with iTunes as a fallback. Nothing is downloaded; only metadata and cover art are cached.

## Requirements

- Windows 10 or 11
- .NET SDK (to build from source)
- An internet connection for franchise data and music previews

## Build and run

```bash
git clone <your-repo-url>
cd <repo-folder>
dotnet run -c Release
```

To generate game groups:

```powershell
powershell -ExecutionPolicy Bypass -File tools/make-game-groups.ps1
```

## Controls

| Key | Action |
| --- | --- |
| Arrows / mouse | Navigate |
| Enter | Select |
| Esc | Cancel |

## Troubleshooting

- **A Steam game fails to initialize:** run the generator again so it creates a `steam://` link for the game instead of launching the `.exe` directly.
- **Wrong music track:** soundtrack matching is automatic and can pick unrelated songs for some titles.

## Contributing

Issues and pull requests are welcome.
