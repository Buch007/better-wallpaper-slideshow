@echo off
title Better Wallpaper Setup Builder
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install-BetterWallpaper.ps1"
if %ERRORLEVEL% NEQ 0 (
  echo.
  echo Installation encountered an error.
  pause
)
