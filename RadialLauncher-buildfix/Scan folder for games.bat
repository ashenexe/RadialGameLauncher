@echo off
setlocal
cd /d "%~dp0"
echo.
echo === Radial Launcher - Scan a Folder for Games ===
echo.
set "FOLDER="
set /p FOLDER="Enter the folder path to scan (e.g. C:\Games): "
if "%FOLDER%"=="" (
    echo No folder entered.
    pause
    exit /b
)
echo.
echo Scanning: %FOLDER%
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "tools\make-game-groups.ps1" -Folders "%FOLDER%"
echo.
echo Done. Check your Desktop for the new wheel icons.
echo.
pause