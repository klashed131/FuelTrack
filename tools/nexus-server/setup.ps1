# Tarahum Nexus Server - setup (agreed with Faraz Moula, 2 Jan 2027). (c) Faraz Moula. All rights reserved.
# One server for everything: Tarahum Logistics, Tarahum BMS, the database and the website on this computer, watched and repaired
# by the Nexus Server. Nothing is changed until every check passes and "YES" is typed. If a final check fails, everything is put back.
param([string]$Payload)
$ErrorActionPreference = 'Stop'
$NX = 'C:\TarahumNexus'; $SRV = Join-Path $NX 'Server'; $NEWBMS = Join-Path $NX 'BMS'
$LogSvc = 'FuelTrack Server'; $TunSvc = 'FuelTrackRemoteAccess'; $BmsTask = 'Tarahum BMS AutoStart'; $HttpsTask = 'Tarahum BMS Local HTTPS'; $WdTask = 'Tarahum Nexus Server'
$Stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
New-Item -ItemType Directory -Force -Path $NX | Out-Null
$LogFile = Join-Path $NX "Nexus_Server_Setup_$Stamp.log"
function Log($t) { Add-Content -LiteralPath $LogFile -Value ("{0:HH:mm:ss} {1}" -f (Get-Date), $t) }
function Ok($t) { Write-Host "  OK    $t" -ForegroundColor Green; Log "OK $t" }
function Info($t) { Write-Host "  ..    $t" -ForegroundColor Gray; Log "INFO $t" }
function Warn($t) { Write-Host "  WARN  $t" -ForegroundColor Yellow; Log "WARN $t" }
function Bad($t) { Write-Host "  STOP  $t" -ForegroundColor Red; Log "STOP $t"; $script:Blocks++ }
function Head($t) { Write-Host ""; Write-Host $t -ForegroundColor Cyan; Log "== $t" }
function HttpCode($u, $t = 10) { try { (Invoke-WebRequest -Uri $u -UseBasicParsing -TimeoutSec $t).StatusCode } catch { try { [int]$_.Exception.Response.StatusCode } catch { 0 } } }
function BmsUp { try { $r = Invoke-RestMethod -Uri 'http://127.0.0.1:8765/api/server/health' -TimeoutSec 3; return ($r.application -eq 'tarahum-bms' -and -not $r.stopping) } catch { return $false } }
function Listeners($port) { @(Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue | Where-Object { [int]$_.OwningProcess -gt 4 } | Select-Object -ExpandProperty OwningProcess -Unique) }
function Cmdline($procId) { (Get-CimInstance Win32_Process -Filter "ProcessId=$procId" -ErrorAction SilentlyContinue).CommandLine }
function WaitFor([scriptblock]$test, [int]$sec) { $end = (Get-Date).AddSeconds($sec); while ((Get-Date) -lt $end) { try { if (& $test) { return $true } } catch { }; Start-Sleep -Seconds 2 }; return $false }
function DbCounts($py, $dir) {
    $code = "import sqlite3,sys;c=sqlite3.connect(sys.argv[1]);r=c.execute('PRAGMA quick_check').fetchone()[0];h=c.execute('SELECT COUNT(*) FROM households').fetchone()[0];s=c.execute('SELECT COUNT(*) FROM submissions').fetchone()[0];print(r,h,s)"
    $out = & $py -B -c $code (Join-Path $dir 'server_data\tarahum.db') 2>&1
    return ([string]$out).Trim()
}
$script:Blocks = 0

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "  TARAHUM NEXUS SERVER - SETUP  VERSION 4" -ForegroundColor Cyan
Write-Host "  Step 1: check everything (nothing is changed)" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan

# ------------------------------------------------------------------ 1. checks only
Head '1. Checking this computer (nothing is changed)'
$id = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { Bad 'Run this file as administrator.' } else { Ok 'Running as administrator' }

# Tarahum Logistics
$svc = Get-CimInstance Win32_Service -Filter "Name='$LogSvc'" -ErrorAction SilentlyContinue
$LogRoot = $null
if (-not $svc) { Bad "Tarahum Logistics service ($LogSvc) is not installed on this computer." }
else {
    $exe = ($svc.PathName -replace '^"([^"]+)".*$', '$1').Trim('"')
    $LogRoot = Split-Path -Parent (Split-Path -Parent $exe); if (-not (Test-Path (Join-Path $LogRoot 'version.txt'))) { $LogRoot = Split-Path -Parent $exe }
    if ($svc.State -ne 'Running') { Bad "Tarahum Logistics service is $($svc.State) - start it first." } else { Ok "Tarahum Logistics service is running ($LogRoot)" }
    $ver = try { (Get-Content (Join-Path $LogRoot 'version.txt') -ErrorAction Stop | Select-Object -First 1).Trim() } catch { '' }
    if (-not $ver -or [version]($ver -replace '[^\d.]', '') -lt [version]'0.22.1') { Bad "Tarahum Logistics is version '$ver' - run Tarahum_Logistics_Upgrade_0.22.1.bat (or newer) first." } else { Ok "Tarahum Logistics version $ver" }
}
if ((HttpCode 'http://127.0.0.1:5080/api/health') -eq 200) { Ok 'Tarahum Logistics answers (port 5080)' } else { Bad 'Tarahum Logistics does not answer on port 5080.' }
$l5080 = Listeners 5080
if ($l5080.Count -gt 1) { Bad "More than one program uses port 5080 (PIDs $($l5080 -join ', '))." } elseif ($l5080.Count -eq 1) { Ok 'Port 5080: one program only' }

# Tarahum BMS - where it is
$cands = @()
$cands += $NEWBMS
foreach ($u in Get-ChildItem 'C:\Users' -Directory -ErrorAction SilentlyContinue) { $cands += (Join-Path $u.FullName 'Desktop\Tarahum_Donation'); $cands += (Join-Path $u.FullName 'OneDrive\Desktop\Tarahum_Donation') }
$found = @($cands | Select-Object -Unique | Where-Object { Test-Path (Join-Path $_ 'server.py') -PathType Leaf } | Where-Object { Test-Path (Join-Path $_ 'server_data\tarahum.db') -PathType Leaf })
$Moved = $false; $OldBms = $null
if ($found.Count -eq 0) { Bad 'Tarahum BMS folder (with server.py and its database) was not found.' }
elseif ($found -contains $NEWBMS -and $found.Count -gt 1) { Bad "Tarahum BMS is in two places ($($found -join ' and ')). Nothing can be decided safely - ask for help." }
elseif ($found -contains $NEWBMS) { $Moved = $true; $OldBms = $NEWBMS; Ok "Tarahum BMS is already in $NEWBMS" }
else { $OldBms = $found[0]; Ok "Tarahum BMS found: $OldBms (it will move to $NEWBMS)"
    if (Test-Path -LiteralPath $NEWBMS) { Bad "The folder $NEWBMS already exists (left from an earlier try?). Rename it, then run this again." } }
$Py = $null
if ($OldBms) {
    # the same Python the BMS start task uses: AutoStart\startup-config.json PythonExe, else the running BMS program, else .venv
    $PyUserSite = $null
    try { $sc = Get-Content (Join-Path $OldBms 'AutoStart\startup-config.json') -Raw -ErrorAction Stop | ConvertFrom-Json; if ($sc.PythonExe -and (Test-Path ([string]$sc.PythonExe))) { $Py = [string]$sc.PythonExe }; if ($sc.PSObject.Properties['PythonUserSite'] -and $sc.PythonUserSite) { $PyUserSite = [string]$sc.PythonUserSite } } catch { }
    if (-not $Py) { try { $lp = @(Listeners 8765); if ($lp.Count -eq 1) { $pp = (Get-Process -Id $lp[0] -ErrorAction Stop).Path; if ($pp -match 'python') { $Py = $pp } } } catch { } }
    if (-not $Py) { $v = Join-Path $OldBms '.venv\Scripts\python.exe'; if (Test-Path $v) { $Py = $v } }
    if (-not $Py) { Bad 'The Python that runs BMS was not found (AutoStart\startup-config.json has no working PythonExe).' } else { Ok "BMS Python found: $Py" }
    # after the move: a Python inside the BMS folder moves with it; a Python installed elsewhere stays where it is
    $NewPy = if ($Py -and $Py.StartsWith($OldBms, [StringComparison]::OrdinalIgnoreCase)) { $NEWBMS + $Py.Substring($OldBms.Length) } else { $Py }
    $NewPyUserSite = if ($PyUserSite -and $PyUserSite.StartsWith($OldBms, [StringComparison]::OrdinalIgnoreCase)) { $NEWBMS + $PyUserSite.Substring($OldBms.Length) } else { $PyUserSite }
    try { $build = (Get-Content (Join-Path $OldBms 'BMS_Release_Manifest.json') -Raw | ConvertFrom-Json).build_id } catch { $build = '' }
    $cn = [int](([regex]::Match([string]$build, 'C(\d+)$')).Groups[1].Value + '0') / 10
    if ($cn -lt 80) { Bad "Tarahum BMS is '$build' - run Tarahum_BMS_Upgrade_C80.bat (or newer) first (it knows the new folder)." } else { Ok "Tarahum BMS build $build" }
    if (BmsUp) { Ok 'Tarahum BMS answers (port 8765)' } else { Bad 'Tarahum BMS does not answer on port 8765 - start it first.' }
    $l8765 = Listeners 8765
    if ($l8765.Count -ne 1) { Bad "Port 8765 should have exactly one program, it has $($l8765.Count)." }
    else { $cl = Cmdline $l8765[0]; if ($cl -and $cl -notlike "*$OldBms*" -and $cl -notlike '*python*') { Bad "Port 8765 is used by another program: $cl" } else { Ok 'Port 8765: one program only (Tarahum BMS)' } }
    $dups = @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match 'server\.py|Tarahum_Desktop' -and $_.Name -match 'python' })
    $desk = @($dups | Where-Object { $_.CommandLine -match 'Tarahum_Desktop' })
    if ($desk.Count) { Warn "The old BMS desktop control window is open ($($desk.Count)) - it will be closed (no duplicate servers)." } else { Ok 'No old BMS desktop window running' }
    $task = Get-ScheduledTask -TaskName $BmsTask -ErrorAction SilentlyContinue
    if (-not $task) { Bad "The BMS start task '$BmsTask' is not installed." } else {
        $arg = ($task.Actions | Select-Object -First 1).Arguments
        $OrigAction = $task.Actions | Select-Object -First 1
        if ($arg -like "*$OldBms*") { Ok "BMS start task points to $OldBms" } else { Bad "The BMS start task points somewhere else: $arg" }
    }
    if ($Py -and (Test-Path $Py)) {
        $cnt = DbCounts $Py $OldBms
        if ($cnt -match '^ok (\d+) (\d+)$') { $BeforeCounts = $cnt; Ok "BMS database is healthy: $($Matches[1]) households, $($Matches[2]) distributions" } else { Bad "BMS database check failed: $cnt" }
    }
    $OwnerSid = $null
    try { $prof = Get-CimInstance Win32_UserProfile -ErrorAction Stop | Where-Object { $_.LocalPath -and $OldBms.StartsWith($_.LocalPath.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1; if ($prof) { $OwnerSid = $prof.SID } } catch { }
    if (-not $Moved) { if ($OwnerSid) { Ok "Privacy: the new folder will be open only to this Windows account ($OwnerSid), Administrators and the system - as on the Desktop now" } else { Bad 'Could not find which Windows account owns the BMS folder (needed to keep the ID scans private).' } }
    $size = [math]::Round(((Get-ChildItem $OldBms -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum) / 1GB, 2)
    $free = [math]::Round((Get-PSDrive C).Free / 1GB, 1)
    if (-not $Moved -and $free -lt ($size * 2 + 2)) { Bad "Not enough disk space: $free GB free, $([math]::Round($size*2+2,1)) GB needed." } else { Ok "Disk space: $free GB free (BMS folder $size GB)" }
}
if (Get-ScheduledTask -TaskName $HttpsTask -ErrorAction SilentlyContinue) { Ok 'Tablet HTTPS task is installed (not changed - it does not depend on the BMS folder)' } else { Warn 'Tablet HTTPS task not found - the monitor will show it as not answering.' }
$tun = Get-Service -Name $TunSvc -ErrorAction SilentlyContinue
if ($tun -and $tun.Status -eq 'Running') { Ok 'Website tunnel service is running' } elseif ($tun) { Warn 'Website tunnel service is not running.' } else { Warn 'Website tunnel service not found.' }
$sql = Get-Service -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'MSSQL*' } | Sort-Object { $_.Name -notlike '*SQLEXPRESS*' } | Select-Object -First 1
if ($sql -and $sql.Status -eq 'Running') { Ok "Database service $($sql.Name) is running" } else { Bad 'The SQL Server database service is not running.' }
$busy = @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match 'Upgrade|Go_Back' -and $_.ProcessId -ne $PID -and $_.Name -match 'cmd|powershell|python' })
if ($busy.Count) { Bad 'An upgrade window is open - finish it first.' } else { Ok 'No upgrade running' }
if (Get-ScheduledTask -TaskName $WdTask -ErrorAction SilentlyContinue) { Info 'The Nexus Server is already installed - it will be updated.' }

if ($script:Blocks -gt 0) {
    Write-Host ""; Write-Host "  $($script:Blocks) problem(s) above must be solved first. NOTHING was changed." -ForegroundColor Red
    Write-Host "  Report: $LogFile"; exit 1
}
Write-Host ""
Write-Host "  All checks passed. The setup will now:" -ForegroundColor Green
if (-not $Moved) {
    Write-Host "   - copy Tarahum BMS to $NEWBMS while it keeps working (about 20-60 minutes for $size GB - staff can keep working)"
    Write-Host "   - then stop BMS for about 1-3 minutes, copy the last changes, and start it from the new folder" }
Write-Host "   - keep the old BMS folder as a backup copy (renamed, not deleted)"
Write-Host "   - remove the old control windows and shortcuts (no duplicate servers)"
Write-Host "   - install the Nexus Server (watching and repairing every 30 seconds)"
Write-Host "   - check everything again; if anything fails, put everything back"
Write-Host ""
$yes = Read-Host '  Type YES to continue (anything else cancels)'
if ($yes -cne 'YES') { Write-Host '  Cancelled. Nothing was changed.'; exit 1 }

# ------------------------------------------------------------------ 2. the change (with rollback)
$done = @{}
function Rollback($why) {
    Head "Something did not pass: $why"
    Write-Host '  Putting everything back...' -ForegroundColor Yellow
    try { if (Get-ScheduledTask -TaskName $WdTask -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $WdTask -ErrorAction SilentlyContinue; if ($done.wdNew) { Unregister-ScheduledTask -TaskName $WdTask -Confirm:$false } } } catch { }
    if ($done.marker) { Remove-Item -LiteralPath (Join-Path $SRV 'installed.txt') -Force -ErrorAction SilentlyContinue; Ok 'Nexus Server marked as not installed (upgrades work as before)' }
    if ($done.moved) {
        try { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $NEWBMS 'BMS_Server_Control.ps1') -Action Stop -InstallDir $NEWBMS | Out-Null } catch { }
        WaitFor { (Listeners 8765).Count -eq 0 } 60 | Out-Null
        if ($done.renamed) { try { Rename-Item -LiteralPath $done.renamed -NewName (Split-Path $OldBms -Leaf); Ok 'Old BMS folder name restored' } catch { Warn "Rename back failed: $($_.Exception.Message)" } }
        if ($done.task) { try { Set-ScheduledTask -TaskName $BmsTask -Action $OrigAction | Out-Null; Ok 'BMS start task is exactly as before again' } catch { Warn "Start task: $($_.Exception.Message)" } }
    }
    if ($done.copyStarted -and (Test-Path -LiteralPath $NEWBMS)) { try { Rename-Item -LiteralPath $NEWBMS -NewName ("BMS_not_used_$Stamp") -ErrorAction Stop; Info "The unfinished copy was renamed BMS_not_used_$Stamp (not used, can be deleted later)" } catch { Warn "Could not rename the unfinished copy $NEWBMS - rename it before running the setup again." } }
    try { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $OldBms 'BMS_Server_Control.ps1') -Action Start -InstallDir $OldBms | Out-Null } catch { }
    if (WaitFor { BmsUp } 120) { Ok 'Tarahum BMS runs from its old folder again' } else { Warn 'Tarahum BMS did not answer yet - restart the computer if it stays down.' }
    if ($done.https) { try { Copy-Item -LiteralPath $done.https -Destination (Join-Path $env:ProgramData 'Tarahum_BMS_HTTPS\state.json') -Force; Ok 'Tablet HTTPS settings put back' } catch { } }
    foreach ($m in $done.shortcuts) { try { Move-Item -LiteralPath $m.to -Destination $m.from -Force } catch { } }
    foreach ($m in $done.relinks) { try { Copy-Item -LiteralPath $m.copy -Destination $m.file -Force } catch { } }
    foreach ($n in $done.names) { try { & sc.exe config $n.svc DisplayName= $n.name | Out-Null } catch { } }
    Write-Host ""; Write-Host "  Everything was put back. Report: $LogFile" -ForegroundColor Yellow
    exit 1
}

try {
    if (-not $Moved) {
        Head '2. Moving Tarahum BMS'
        # the new folder is private first: this Windows account, Administrators and the system only (like the Desktop)
        New-Item -ItemType Directory -Force -Path $NEWBMS | Out-Null; $done.copyStarted = $true
        & icacls.exe $NEWBMS /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' "*$($OwnerSid):(OI)(CI)F" /Q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Could not make the new BMS folder private.' }
        Ok 'New folder created - private (this account, Administrators, system)'
        Info "Copying $size GB while BMS keeps working - this takes a while, do not close this window..."
        & robocopy.exe $OldBms $NEWBMS /E /COPY:DAT /DCOPY:T /R:1 /W:1 /MT:8 /NFL /NDL /NP /NJH /NJS | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Copy failed (robocopy $LASTEXITCODE)." }
        Ok 'First copy done (BMS was working all the time)'
        foreach ($p in @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match 'Tarahum_Desktop' -and $_.Name -match 'python' })) { Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue; Info "Old BMS desktop window closed (PID $($p.ProcessId))" }
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $OldBms 'BMS_Server_Control.ps1') -Action Stop -InstallDir $OldBms
        if (-not (WaitFor { (Listeners 8765).Count -eq 0 -and -not (BmsUp) } 90)) { throw 'Tarahum BMS did not stop.' }
        Ok 'Tarahum BMS stopped for the last copy'
        $done.moved = $true
        $BeforeCounts = DbCounts $Py $OldBms   # counted now, so records saved today before YES are included
        if ($BeforeCounts -notmatch '^ok \d+ \d+$') { throw "BMS database check failed before the last copy: $BeforeCounts" }
        & robocopy.exe $OldBms $NEWBMS /MIR /COPY:DAT /DCOPY:T /R:2 /W:2 /NFL /NDL /NP /NJH /NJS | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Last copy failed (robocopy $LASTEXITCODE)." }
        $a = @(Get-ChildItem $OldBms -Recurse -File -Force).Count; $b = @(Get-ChildItem $NEWBMS -Recurse -File -Force).Count
        $h1 = (Get-FileHash (Join-Path $OldBms 'server_data\tarahum.db')).Hash; $h2 = (Get-FileHash (Join-Path $NEWBMS 'server_data\tarahum.db')).Hash
        if ($a -ne $b -or $h1 -ne $h2) { throw "The copy is not complete ($a / $b files, database same: $($h1 -eq $h2))." }
        Ok "Copied: $b files, database identical"
        foreach ($f in @('startup-config.json', 'autostart-config.json')) {
            $path = Join-Path $NEWBMS "AutoStart\$f"; if (-not (Test-Path $path)) { continue }
            $j = Get-Content $path -Raw | ConvertFrom-Json
            $j.InstallDir = $NEWBMS
            if ($j.PythonExe) { $j.PythonExe = ([string]$j.PythonExe).Replace($OldBms, $NEWBMS) }
            if ($j.PSObject.Properties['PythonUserSite'] -and $j.PythonUserSite) { $j.PythonUserSite = ([string]$j.PythonUserSite).Replace($OldBms, $NEWBMS) }
            ($j | ConvertTo-Json) | Set-Content -LiteralPath $path -Encoding UTF8
        }
        $env:PYTHONNOUSERSITE = '1'; if ($NewPyUserSite) { $env:PYTHONPATH = $NewPyUserSite }   # same Python settings as the BMS start task
        # every saved address of the old folder (database, settings files) now points to the new folder - the copy only
        $fix = & $NewPy -B (Join-Path $Payload 'path_fix.py') $NEWBMS $OldBms fix 2>&1
        Log "path_fix: $fix"
        try { $fj = "$fix" | ConvertFrom-Json } catch { throw "Updating the saved folder addresses failed: $fix" }
        $nDb = ($fj.db.PSObject.Properties | Measure-Object -Property Value -Sum).Sum; $nF = ($fj.files.PSObject.Properties | Measure-Object -Property Value -Sum).Sum
        Ok "Saved addresses of the old folder updated: $([int]$nDb) in the database, $([int]$nF) in settings files"
        foreach ($p in $fj.db.PSObject.Properties) { Info "  database $($p.Name): $($p.Value)" }
        foreach ($p in $fj.files.PSObject.Properties) { Info "  file $($p.Name): $($p.Value)" }
        Remove-Item -LiteralPath (Join-Path $NEWBMS 'server_data\server_stop_requested') -Force -ErrorAction SilentlyContinue
        $nargs = ([string]$OrigAction.Arguments).Replace($OldBms, $NEWBMS)
        $act = if ($OrigAction.WorkingDirectory) { New-ScheduledTaskAction -Execute $OrigAction.Execute -Argument $nargs -WorkingDirectory ([string]$OrigAction.WorkingDirectory).Replace($OldBms, $NEWBMS) } else { New-ScheduledTaskAction -Execute $OrigAction.Execute -Argument $nargs }
        Set-ScheduledTask -TaskName $BmsTask -Action $act | Out-Null; $done.task = $true
        Ok "BMS start task now runs $NEWBMS"
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $NEWBMS 'BMS_Server_Control.ps1') -Action Start -InstallDir $NEWBMS
        if (-not (WaitFor { BmsUp } 300)) { throw 'Tarahum BMS did not start from the new folder.' }
        $l = Listeners 8765; $cl = if ($l.Count -eq 1) { Cmdline $l[0] } else { '' }
        $after = DbCounts $NewPy $NEWBMS
        if ($after -ne $BeforeCounts) { throw "Database counts differ after the move ($BeforeCounts / $after)." }
        Ok "Tarahum BMS runs from $NEWBMS - same households and distributions ($after)"
        $left = & $NewPy -B (Join-Path $Payload 'path_fix.py') $NEWBMS $OldBms check 2>&1
        Log "path_fix check: $left"
        try { $lj = "$left" | ConvertFrom-Json } catch { throw "Checking the saved folder addresses failed: $left" }
        if ([int]$lj.left -ne 0) { throw "$($lj.left) saved address(es) still point to the old folder: $left" }
        Ok 'Nothing in BMS points to the old folder any more (database and settings checked)'
        $photoTest = & $NewPy -B (Join-Path $Payload 'photo_check.py') $NEWBMS 2>&1
        if ("$photoTest".Trim() -match '^(\d+) 0$') { Ok "Handover photos: all $($Matches[1]) open from the new folder" } else { throw "Some handover photos would not open from the new folder ($photoTest)." }
        # the tablet HTTPS settings remember the BMS folder (used only when HTTPS is repaired or its address is updated)
        $hs = Join-Path $env:ProgramData 'Tarahum_BMS_HTTPS\state.json'
        if (Test-Path -LiteralPath $hs) {
            try {
                $hj = Get-Content -LiteralPath $hs -Raw | ConvertFrom-Json
                if ($hj.BMSFolder -and $hj.BMSFolder -ne $NEWBMS) {
                    Copy-Item -LiteralPath $hs -Destination "$hs.before_nexus_$Stamp" -Force; $done.https = "$hs.before_nexus_$Stamp"
                    $hj.BMSFolder = $NEWBMS; ($hj | ConvertTo-Json -Depth 12) | Set-Content -LiteralPath $hs -Encoding UTF8
                    Ok 'Tablet HTTPS settings now point to the new BMS folder'
                } else { Ok 'Tablet HTTPS settings already correct' }
            } catch { Warn "Tablet HTTPS settings could not be updated: $($_.Exception.Message) (tablets still work; only 'Repair HTTPS' would ask for the folder)" }
        }
        $newName = "Tarahum_Donation_OLD_COPY_not_used_$Stamp"
        try { Rename-Item -LiteralPath $OldBms -NewName $newName -ErrorAction Stop; $done.renamed = Join-Path (Split-Path $OldBms) $newName; Ok "Old folder kept as a backup: $newName" }
        catch { Warn "The old folder could not be renamed (a file is open): $($_.Exception.Message). It is not used any more." }
    }

    Head '3. Removing the old control windows and shortcuts (no duplicates)'
    $keep = Join-Path $NX "Old_Shortcuts_$Stamp"; $done.shortcuts = @(); $done.relinks = @()
    $desks = @((Join-Path $env:PUBLIC 'Desktop'), (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs'))
    foreach ($u in Get-ChildItem 'C:\Users' -Directory -ErrorAction SilentlyContinue) { $desks += (Join-Path $u.FullName 'Desktop'); $desks += (Join-Path $u.FullName 'OneDrive\Desktop'); $desks += (Join-Path $u.FullName 'AppData\Roaming\Microsoft\Windows\Start Menu\Programs') }
    $wsh = New-Object -ComObject WScript.Shell; $retargeted = 0
    foreach ($d in $desks) {
        if (-not (Test-Path $d)) { continue }
        foreach ($f in Get-ChildItem $d -File -Recurse -Depth 3 -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in '.lnk', '.bat', '.cmd', '.url' }) {
            if ($f.Name -match 'Upgrade|Go[_ \-]?Back|Checkup|Export|Setup|Recovery') { continue }   # upgrade and tool files are never moved
            $lnk = $null; $target = ''
            if ($f.Extension -eq '.lnk') { try { $lnk = $wsh.CreateShortcut($f.FullName); $target = $lnk.TargetPath + ' ' + $lnk.Arguments + ' ' + $lnk.WorkingDirectory } catch { } }
            elseif ($f.Extension -in '.bat', '.cmd') { try { $target = Get-Content -LiteralPath $f.FullName -Raw -ErrorAction Stop } catch { } }
            $control = $f.Name -match 'FuelTrack Server Control|BMS.*Server Control|Tarahum_Desktop|Donation Management Server|Tarahum BMS Server' -or ($OldBms -and $target -like "*$OldBms*" -and $target -match 'Tarahum_Desktop|Server_Control|BMS_Run|server\.py')
            if ($control) {
                New-Item -ItemType Directory -Force -Path $keep | Out-Null
                $to = Join-Path $keep ($f.Name); Move-Item -LiteralPath $f.FullName -Destination $to -Force
                $done.shortcuts += @{ from = $f.FullName; to = $to }; Info "Old control shortcut moved away: $($f.FullName)"
            } elseif ($lnk -and $OldBms -and -not $Moved -and $target -like "*$OldBms*") {
                # any other shortcut into the BMS folder (made by hand) now opens the same thing in the new folder
                $copy = Join-Path $NX ("$($f.BaseName)_before_move_$Stamp.lnk"); Copy-Item -LiteralPath $f.FullName -Destination $copy -Force; $done.relinks += @{ file = $f.FullName; copy = $copy }
                $lnk.TargetPath = $lnk.TargetPath.Replace($OldBms, $NEWBMS); $lnk.Arguments = $lnk.Arguments.Replace($OldBms, $NEWBMS); $lnk.WorkingDirectory = $lnk.WorkingDirectory.Replace($OldBms, $NEWBMS); $lnk.Save()
                $retargeted++; Info "Shortcut now opens the new BMS folder: $($f.FullName)"
            } elseif ($f.Extension -in '.bat', '.cmd' -and $OldBms -and -not $Moved -and $target -like "*$OldBms*") {
                Warn "A batch file still names the old BMS folder - check it: $($f.FullName)"
            }
        }
    }
    if ($retargeted) { Ok "$retargeted shortcut(s) re-pointed to the new BMS folder" }
    Ok "Old shortcuts: $($done.shortcuts.Count) moved to $keep"
    $done.names = @(@{ svc = $LogSvc; name = $svc.DisplayName }); if ($tun) { $done.names += @{ svc = $TunSvc; name = $tun.DisplayName } }
    & sc.exe config $LogSvc DisplayName= "Tarahum Nexus - Logistics" | Out-Null
    if ($tun) { & sc.exe config $TunSvc DisplayName= "Tarahum Nexus - Website" | Out-Null }
    Ok 'Windows services named Tarahum Nexus - Logistics / Website'

    Head '4. Installing the Nexus Server'
    # V4: the folder is made private FIRST and the files are written after, so every file gets SYSTEM + Administrators access by itself.
    # (V3 locked the folder after copying - the files already inside were left with no access, so the watchdog could not even open itself.)
    New-Item -ItemType Directory -Force -Path $SRV | Out-Null
    if (@(Get-ChildItem -LiteralPath $SRV -Force -ErrorAction SilentlyContinue).Count -gt 0 -or -not (Test-Path -LiteralPath (Join-Path $SRV 'config.json'))) {
        & takeown.exe /F $SRV /R /A /D Y 2>&1 | Out-Null            # files left by an earlier try: Administrators take them back
        & icacls.exe $SRV /reset /T /C /Q 2>&1 | Out-Null
    }
    & icacls.exe $SRV /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' /Q | Out-Null   # SYSTEM and Administrators only - the folder, inherited by all inside
    if ($LASTEXITCODE -ne 0) { throw 'Could not set the access of the Nexus Server folder.' }
    New-Item -ItemType Directory -Force -Path (Join-Path $SRV 'state'), (Join-Path $SRV 'logs') | Out-Null
    Copy-Item -LiteralPath (Join-Path $Payload 'nexus_server.py') -Destination (Join-Path $SRV 'nexus_server.py') -Force
    $keyFile = Join-Path $SRV 'key.txt'
    if (-not (Test-Path $keyFile)) { $bytes = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes); [IO.File]::WriteAllText($keyFile, (-join ($bytes | ForEach-Object { $_.ToString('x2') }))) }
    foreach ($f in @('nexus_server.py', 'key.txt')) { try { $null = [IO.File]::ReadAllBytes((Join-Path $SRV $f)) } catch { throw "The Nexus Server file $f cannot be read after setting its access: $($_.Exception.Message)" } }
    Ok 'Nexus Server folder ready (SYSTEM and Administrators only, every file readable)'
    $bdir = try { ((Get-Content (Join-Path $LogRoot 'app\appsettings.json') -Raw -ErrorAction Stop | ConvertFrom-Json).Backup.Folder) } catch { $null }
    $cfg = [ordered]@{ logistics_url = 'http://127.0.0.1:5080'; logistics_service = $LogSvc; bms_url = 'http://127.0.0.1:8765'; bms_task = $BmsTask; bms_dir = $NEWBMS; bms_python = $NewPy; bms_pythonpath = $NewPyUserSite
        tunnel_service = $TunSvc; site = 'https://tarahum-nexus.com'; https_task = $HttpsTask; sql_service = $sql.Name
        logistics_backup_dir = $(if ($bdir) { Join-Path $bdir 'daily' } else { Join-Path $LogRoot 'backups\daily' }); logistics_logs = @((Join-Path $LogRoot 'logs'))
        allow = [ordered]@{ restart = $true; backup = $true; disk = $true; night_restart = $true }; check_seconds = 30; summary_hour = 8 }
    ($cfg | ConvertTo-Json -Depth 4) | Set-Content -LiteralPath (Join-Path $SRV 'config.json') -Encoding UTF8
    $wpy = $NewPy
    $trial = Join-Path $env:TEMP ("NexusTrial_$Stamp"); New-Item -ItemType Directory -Force -Path $trial | Out-Null
    Copy-Item -LiteralPath (Join-Path $SRV 'nexus_server.py') -Destination $trial
    $tc = Get-Content (Join-Path $SRV 'config.json') -Raw | ConvertFrom-Json; $tc.allow.restart = $false; $tc.allow.backup = $false; $tc.allow.disk = $false; $tc.allow.night_restart = $false
    ($tc | ConvertTo-Json -Depth 5) | Set-Content -LiteralPath (Join-Path $trial 'config.json') -Encoding UTF8
    $env:TARAHUM_NEXUS_HOME = $trial; $sw = [Diagnostics.Stopwatch]::StartNew()
    $trialOut = & $wpy -B (Join-Path $trial 'nexus_server.py') --once 2>&1 | Out-String
    $trialCode = $LASTEXITCODE; $sw.Stop(); Remove-Item Env:\TARAHUM_NEXUS_HOME -ErrorAction SilentlyContinue
    Log "trial round ($([int]$sw.Elapsed.TotalSeconds) s, exit $trialCode): $trialOut"
    try { [IO.Directory]::Delete($trial, $true) } catch { }
    if ($trialCode -ne 0 -or $trialOut -notmatch '"score"') { throw "The Nexus Server trial check failed: $(($trialOut -split "`n" | Select-Object -Last 6) -join ' ')" }
    Ok "Nexus Server trial check passed ($([int]$sw.Elapsed.TotalSeconds) s, no repairs made)"
    $FirstWait = [math]::Max(300, [int]$sw.Elapsed.TotalSeconds * 3 + 60)
    if (Get-ScheduledTask -TaskName $WdTask -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $WdTask -ErrorAction SilentlyContinue; Unregister-ScheduledTask -TaskName $WdTask -Confirm:$false } else { $done.wdNew = $true }
    $done.wdNew = $true
    $act = New-ScheduledTaskAction -Execute $wpy -Argument ('-B "' + (Join-Path $SRV 'nexus_server.py') + '"') -WorkingDirectory $SRV
    $trg = New-ScheduledTaskTrigger -AtStartup
    $pri = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $set = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
    Register-ScheduledTask -TaskName $WdTask -Action $act -Trigger $trg -Principal $pri -Settings $set -Description 'Tarahum Nexus Server - watches and repairs Tarahum Logistics, Tarahum BMS, the database and the website.' -Force | Out-Null
    Start-ScheduledTask -TaskName $WdTask
    $st = Join-Path $SRV 'state\status.json'
    Info "Waiting for the Nexus Server's first report (up to $FirstWait s)..."
    if (-not (WaitFor { (Test-Path $st) -and ((Get-Date) - (Get-Item $st).LastWriteTime).TotalSeconds -lt 120 } $FirstWait)) {
        $why = @(); try { $why += 'Task result: ' + (Get-ScheduledTaskInfo -TaskName $WdTask -ErrorAction Stop).LastTaskResult } catch { }
        $why += @(Get-Content (Join-Path $SRV 'logs\*.log') -Tail 5 -ErrorAction SilentlyContinue)
        throw "The Nexus Server did not start (no status written). $($why -join ' | ')" }
    Ok 'Nexus Server is running (checks every 30 seconds)'
    $done.marker = -not (Test-Path (Join-Path $SRV 'installed.txt'))
    Set-Content -LiteralPath (Join-Path $SRV 'installed.txt') -Value "Installed $(Get-Date -Format o). BMS: $NEWBMS"

    Head '5. Final checks'
    if ((HttpCode 'http://127.0.0.1:5080/api/health') -ne 200) { throw 'Tarahum Logistics does not answer.' } else { Ok 'Tarahum Logistics answers' }
    if (-not (BmsUp)) { throw 'Tarahum BMS does not answer.' } else { Ok 'Tarahum BMS answers' }
    if ((Listeners 8765).Count -ne 1) { throw 'Port 8765 should have exactly one program.' } else { Ok 'One BMS server only (no duplicate)' }
    if ((Listeners 5080).Count -ne 1) { throw 'Port 5080 should have exactly one program.' } else { Ok 'One Logistics server only (no duplicate)' }
    $s = Get-Content $st -Raw | ConvertFrom-Json
    if (-not $s.parts.logistics.ok -or -not $s.parts.bms.ok) { throw 'The Nexus Server does not see Logistics and BMS working.' } else { Ok "Nexus Server sees everything: health $($s.score)%" }
    $k = (Get-Content $keyFile -Raw).Trim()
    try { Invoke-RestMethod -Method Post -Uri 'http://127.0.0.1:5080/api/nexus-server/event' -ContentType 'application/json' -Body (@{ key = $k; level = 'info'; part = 'server'; title = 'Nexus Server installed' } | ConvertTo-Json) -TimeoutSec 15 | Out-Null; Ok 'Nexus Server can send alerts to Tarahum Nexus' }
    catch { throw "Tarahum Logistics does not accept the Nexus Server alerts: $($_.Exception.Message)" }
    if ((HttpCode 'https://tarahum-nexus.com/api/health' 20) -eq 200) { Ok 'Website https://tarahum-nexus.com answers from the internet' } else { Warn 'The website did not answer from here (internet?). The Nexus Server will keep checking.' }
}
catch { Rollback $_.Exception.Message }

try { $desk = [Environment]::GetFolderPath('CommonDesktopDirectory'); Set-Content -Path (Join-Path $desk 'Tarahum Nexus Server.url') -Value "[InternetShortcut]`r`nURL=https://tarahum-nexus.com/nexus#server`r`n" -Encoding ASCII } catch { }
Write-Host ""
Write-Host "==========================================================" -ForegroundColor Green
Write-Host "  DONE. One Tarahum Nexus Server runs everything." -ForegroundColor Green
Write-Host "  Monitor: https://tarahum-nexus.com/nexus#server (desktop shortcut 'Tarahum Nexus Server')" -ForegroundColor Green
Write-Host "  Report: $LogFile" -ForegroundColor Green
Write-Host "==========================================================" -ForegroundColor Green
exit 0
