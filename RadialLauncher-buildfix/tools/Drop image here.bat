@echo off
setlocal
if "%~1"=="" (
    echo Drag and drop an image (.png/.jpg/.ico) onto this file.
    pause
    exit /b
)
set "IMG=%~1"
echo.
echo Image: %IMG%
echo.
set "GROUP="
set /p GROUP="Enter the wheel group name (e.g. Souls ^& Sword-Slingers): "
if "%GROUP%"=="" (
    echo No group entered.
    pause
    exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0set-wheel-icon.ps1" -Group "%GROUP%" -Icon "%IMG%"
echo.
pause