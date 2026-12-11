@echo off
setlocal
title FuelTrack install / upgrade
set "FT_SELF=%~f0"
net session >nul 2>&1
if errorlevel 1 (
  echo.
  echo  FuelTrack needs administrator permission to install. Please click "Yes".
  powershell -NoProfile -Command "Start-Process -FilePath $env:FT_SELF -Verb RunAs"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "$t=[IO.File]::ReadAllText($env:FT_SELF); $a=$t.IndexOf('#'+'#FT_SCRIPT'); $b=$t.LastIndexOf('#'+'#FT_PAYLOAD'); Invoke-Expression $t.Substring($a, $b-$a)"
exit /b
