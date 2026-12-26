@echo off
setlocal
cd /d "%~dp0"
echo.
echo === Radial Launcher - Genre Wheel Generator ===
echo.
echo Scanning your Desktop for game shortcuts...
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "tools\make-game-groups.ps1"
echo.
echo Done. Check your Desktop for the new wheel icons.
echo.
pause