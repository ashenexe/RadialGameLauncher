@echo off
title Radial Launcher - Theme Studio
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Theme Studio.ps1"
if errorlevel 1 pause
