@echo off
title FuelTrack Server Control
set "FT_SELF=%~f0"
net session >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -FilePath $env:FT_SELF -Verb RunAs"
  exit /b
)
start "" powershell -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -Command "$t=[IO.File]::ReadAllText($env:FT_SELF); $a=$t.IndexOf('#'+'#FT_SCRIPT'); Invoke-Expression $t.Substring($a)"
exit /b
