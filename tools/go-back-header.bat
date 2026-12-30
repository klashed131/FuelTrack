@echo off
setlocal
title FuelTrack - go back to a previous version
set "FT_SELF=%~f0"
net session >nul 2>&1
if errorlevel 1 (
  echo  FuelTrack Go Back needs administrator permission. Please click "Yes".
  powershell -NoProfile -Command "Start-Process -FilePath $env:FT_SELF -Verb RunAs"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "$t=[IO.File]::ReadAllText($env:FT_SELF); $a=$t.IndexOf('#'+'#FT_SCRIPT'); Invoke-Expression $t.Substring($a)"
exit /b
