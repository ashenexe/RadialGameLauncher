@echo off
title Radial Launcher - choose a wheel theme
echo.
echo  Radial Launcher - pick a theme for all your wheels
echo  1^) glass    - frosted glass (default, clean)
echo  2^) neon     - dark with glowing accents
echo  3^) vivid    - colorful rainbow slices
echo  4^) stealth  - almost black, minimal
echo.
choice /c 1234 /n /m "Pick 1-4: "
set PICK=%ERRORLEVEL%
set THEME=glass
if "%PICK%"=="1" set THEME=glass
if "%PICK%"=="2" set THEME=neon
if "%PICK%"=="3" set THEME=vivid
if "%PICK%"=="4" set THEME=stealth
echo.
echo  Rebuilding your wheels with the "%THEME%" theme...
echo  (this rescans the desktop ^(not games^) so run it or Generate Wheels whenever)
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\make-game-groups.ps1" -Theme %THEME%
echo.
pause
