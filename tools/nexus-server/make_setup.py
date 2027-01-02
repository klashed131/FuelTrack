# Builds Tarahum_Nexus_Server_Setup.bat: one file, asks for administrator rights, carries setup.ps1 + nexus_server.py inside.
import base64, io, zipfile, pathlib, sys
here = pathlib.Path(__file__).parent
FILES = ('update_watchdog.ps1', 'nexus_server.py') if '--update' in sys.argv else ('setup.ps1', 'nexus_server.py', 'photo_check.py', 'path_fix.py')
buf = io.BytesIO()
with zipfile.ZipFile(buf, 'w', zipfile.ZIP_DEFLATED) as z:
    for f in FILES:
        z.write(here / f, f)
payload = base64.b64encode(buf.getvalue()).decode()
head0 = r'''@echo off
setlocal
title Tarahum Nexus Server - setup
rem Tarahum Nexus Server setup (c) Faraz Moula. All rights reserved. Checks everything first; nothing changes until you type YES.
net session >nul 2>&1
if errorlevel 1 (
  echo Asking for administrator permission...
  powershell.exe -NoLogo -NoProfile -Command "Start-Process -FilePath 'cmd.exe' -ArgumentList '/c ""%~f0""' -Verb RunAs"
  exit /b
)
set "WORK=%TEMP%\TarahumNexusSetup_%RANDOM%%RANDOM%"
mkdir "%WORK%" >nul 2>&1
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -Command "$t=[IO.File]::ReadAllText('%~f0');$i=$t.LastIndexOf('::PAYLOAD::');$b=[Convert]::FromBase64String($t.Substring($i+11).Trim());[IO.File]::WriteAllBytes('%WORK%\p.zip',$b);Expand-Archive -LiteralPath '%WORK%\p.zip' -DestinationPath '%WORK%' -Force"
if not exist "%WORK%\setup.ps1" (echo The setup could not be unpacked. Nothing changed. & pause & exit /b 1)
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%WORK%\setup.ps1" -Payload "%WORK%"
set "RC=%ERRORLEVEL%"
rmdir /s /q "%WORK%" >nul 2>&1
echo.
pause
exit /b %RC%
'''
head = head0
if '--update' in sys.argv:
    head = (head0.replace('title Tarahum Nexus Server - setup', 'title Tarahum Nexus Server - update 1.1')
            .replace('rem Tarahum Nexus Server setup (c) Faraz Moula. All rights reserved. Checks everything first; nothing changes until you type YES.', 'rem Tarahum Nexus Server watchdog update 1.1 (c) Faraz Moula. All rights reserved. Only the watchdog changes.')
            .replace('"%WORK%\\setup.ps1"', '"%WORK%\\update_watchdog.ps1"').replace('The setup could not be unpacked', 'The update could not be unpacked'))
    assert 'update_watchdog.ps1' in head
args = [a for a in sys.argv[1:] if not a.startswith('--')]
out = pathlib.Path(args[0] if args else ('Tarahum_Nexus_Server_Update_1.1.bat' if '--update' in sys.argv else 'Tarahum_Nexus_Server_Setup.bat'))
out.write_bytes((head.replace('\n', '\r\n') + '::PAYLOAD::\r\n' + payload + '\r\n').encode('ascii'))
print('built', out, out.stat().st_size // 1024, 'KB')
