@echo off
cd /d "%~dp0"
taskkill /im RadialLauncher.exe /f >nul 2>&1
powershell -NoProfile -ExecutionPolicy Bypass -Command "& { try { & .\build.ps1 *>&1 | Tee-Object build-log.txt; if (-not (Test-Path .\RadialLauncher.exe)) { exit 1 } } catch { $_ | Out-String | Tee-Object -Append build-log.txt; exit 1 } }"
if errorlevel 1 (
  echo.
  echo BUILD FAILED - send build-log.txt
  pause
  exit /b 1
)
powershell -NoProfile -ExecutionPolicy Bypass -File "tools\make-game-groups.ps1"
echo.
echo Done. Open the Games icon on your desktop.
pause
