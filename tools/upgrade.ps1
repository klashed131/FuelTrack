##FT_SCRIPT
# =====================================================================
#  FuelTrack one-click install / upgrade
#  Runs from FuelTrack-Upgrade-vX.bat (the new version is packed inside it).
#  - stops the running server
#  - backs up code, app and database
#  - installs the new code (keeps your settings and database history)
#  - updates the database structure if the new version needs it
#  - builds, installs/starts the "FuelTrack Server" Windows service
#  - checks it is running; rolls back to the previous version if not
# =====================================================================
$ErrorActionPreference = 'Stop'
$Version     = '__VERSION__'
$Root        = 'C:\FuelTrack'
$Src         = Join-Path $Root 'source'
$App         = Join-Path $Root 'app'
$OldApp      = Join-Path $Root 'app.previous'
$Backups     = Join-Path $Root 'backups'
$Logs        = Join-Path $Root 'logs'
$ServerProj  = Join-Path $Src 'src\FuelTrack.Server'
$ServiceName = 'FuelTrack Server'
$Port        = 5080
$Stamp       = Get-Date -Format 'yyyyMMdd-HHmmss'
$Work        = Join-Path $env:TEMP "FuelTrackUpgrade-$Stamp"

New-Item -ItemType Directory -Force -Path $Root, $Backups, $Logs | Out-Null
$LogFile = Join-Path $Logs "upgrade-$Stamp.log"
try { $Host.UI.RawUI.WindowTitle = "FuelTrack - install / upgrade to v$Version" } catch { }

function Write-Log([string]$t) { Add-Content -Path $LogFile -Value ("{0}  {1}" -f (Get-Date -Format 'HH:mm:ss'), $t) -Encoding UTF8 }
function Step([string]$n, [string]$t) { Write-Host ""; Write-Host " [$n] $t" -ForegroundColor Cyan; Write-Log "== [$n] $t" }
function Ok([string]$t)   { Write-Host "      OK  $t" -ForegroundColor Green; Write-Log "OK $t" }
function Info([string]$t) { Write-Host "      $t" -ForegroundColor Gray;  Write-Log $t }
function Warn([string]$t) { Write-Host "      !   $t" -ForegroundColor Yellow; Write-Log "WARN $t" }

# Runs a program, writes its output to the log, returns @{ Code; Out }
function Run([string]$exe, [string[]]$argList, [string]$cwd = $Root) {
    Write-Log "> $exe $($argList -join ' ')   (in $cwd)"
    Push-Location $cwd
    $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try {
        $out = & $exe @argList 2>&1 | ForEach-Object { "$_" }
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $prev; Pop-Location }
    if ($out) { Add-Content -Path $LogFile -Value $out -Encoding UTF8 }
    return @{ Code = $code; Out = ($out -join "`n") }
}

function Sql([string]$query, [string]$db = 'master') {
    $cs = "Server=$SqlServer;Database=$db;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=15"
    $c = New-Object System.Data.SqlClient.SqlConnection $cs
    $c.Open()
    try { $cmd = $c.CreateCommand(); $cmd.CommandText = $query; $cmd.CommandTimeout = 900; return $cmd.ExecuteScalar() }
    finally { $c.Close() }
}

function Copy-Tree([string]$from, [string]$to, [string[]]$extra) {
    $a = @($from, $to, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:2', '/W:1') + $extra
    $r = Run 'robocopy.exe' $a
    if ($r.Code -ge 8) { throw "Copying files failed (robocopy code $($r.Code)). See log." }
}

function Wait-Healthy([int]$seconds) {
    $until = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $until) {
        try { return Invoke-RestMethod -Uri "http://127.0.0.1:$Port/api/health" -TimeoutSec 5 } catch { Start-Sleep -Seconds 2 }
    }
    return $null
}

function Stop-FuelTrack {
    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -ne 'Stopped') { Stop-Service -Name $ServiceName -Force; Info 'Stopped the FuelTrack service.' }
    # Also stop a server started by hand with "dotnet run"
    $procs = Get-CimInstance Win32_Process | Where-Object {
        ($_.Name -eq 'FuelTrack.Server.exe') -or ($_.Name -eq 'dotnet.exe' -and $_.CommandLine -match 'FuelTrack\.Server')
    }
    foreach ($p in $procs) { try { Stop-Process -Id $p.ProcessId -Force; Info "Stopped running server (process $($p.ProcessId))." } catch { } }
    # Anything else running from the app folder (e.g. an old copy started by hand)
    Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path -like "$App\*" } |
        ForEach-Object { try { Stop-Process -Id $_.Id -Force; Info "Stopped $($_.ProcessName) (was using the app folder)." } catch { } }
    # Wait until the server process has really exited (the service can report Stopped a moment earlier)
    $until = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $until -and (Get-Process -Name 'FuelTrack.Server' -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 500 }
    Start-Sleep -Seconds 2
}

# Puts the files of $from into the app folder, file by file (works even if a window has the folder open).
function Install-AppFiles([string]$from) {
    for ($i = 1; $i -le 5; $i++) {
        $r = Run 'robocopy.exe' @($from, $App, '/MIR', '/XD', 'data', 'logs', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:3', '/W:2')
        if ($r.Code -lt 8) { return }
        Info "Some files are still in use - trying again ($i/5)..."
        Stop-FuelTrack
        Start-Sleep -Seconds 3
    }
    throw "Windows would not let FuelTrack replace the files in $App. Close FuelTrack Server Control and any window showing that folder, then run this file again."
}

$rollbackPossible = $false
$success = $false
# v0.22.1: the Tarahum Nexus Server does not repair anything while this upgrade runs (it stops and starts the server itself)
$NexusHome = 'C:\TarahumNexus\Server'; $NexusOn = Test-Path (Join-Path $NexusHome 'installed.txt')
if ($NexusOn) { try { Set-Content -LiteralPath (Join-Path $NexusHome 'pause') -Value (Get-Date).AddMinutes(45).ToString('yyyy-MM-ddTHH:mm:ss') } catch { } }
try {
    Write-Host ""
    Write-Host "  =============================================" -ForegroundColor White
    Write-Host "    FuelTrack  -  install / upgrade to v$Version" -ForegroundColor White
    Write-Host "  =============================================" -ForegroundColor White
    Write-Log "FuelTrack upgrade to v$Version"

    # ---------------------------------------------------------------
    Step '1/9' 'Checking this computer'
    $sdks = (Run 'dotnet' @('--list-sdks')).Out
    if ($sdks -notmatch '(?m)^8\.') { throw '.NET 8 SDK is not installed. Install it from https://dotnet.microsoft.com/download/dotnet/8.0 and run this file again.' }
    Ok '.NET 8 SDK found'

    $sqlSvc = Get-Service -Name 'MSSQL*' -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'MSSQL$*' -or $_.Name -eq 'MSSQLSERVER' } | Select-Object -First 1
    if (-not $sqlSvc) { throw 'SQL Server is not installed. Install SQL Server Express (Basic) and run this file again.' }
    if ($sqlSvc.Status -ne 'Running') { Start-Service $sqlSvc.Name; Info "Started $($sqlSvc.Name)." }
    Ok "SQL Server running ($($sqlSvc.Name))"
    # v0.17.64 (asked 30 Dec 2026): quick system check before anything changes
    $free = [math]::Round((Get-PSDrive -Name ($Root.Substring(0,1))).Free / 1GB, 1)
    if ($free -lt 3) { throw "Only $free GB free on drive $($Root.Substring(0,1)): - free at least 3 GB (backup + build) and run this file again. Nothing changed." }
    Ok "Disk space: $free GB free"

    $efExe = Join-Path $env:USERPROFILE '.dotnet\tools\dotnet-ef.exe'
    if (-not (Test-Path $efExe)) {
        Info 'Installing the database tool (dotnet-ef 8.0.11)...'
        $r = Run 'dotnet' @('tool', 'install', '--global', 'dotnet-ef', '--version', '8.0.11')
        if (-not (Test-Path $efExe)) { throw "Could not install dotnet-ef. $($r.Out)" }
    }
    Ok 'Database tool ready'

    # ---------------------------------------------------------------
    Step '2/9' "Unpacking FuelTrack v$Version"
    New-Item -ItemType Directory -Force -Path $Work | Out-Null
    $payload = $t.Substring($t.LastIndexOf('#' + '#FT_PAYLOAD') + 12).Trim()
    $zipPath = Join-Path $Work 'fueltrack.zip'
    [IO.File]::WriteAllBytes($zipPath, [Convert]::FromBase64String($payload))
    Expand-Archive -Path $zipPath -DestinationPath $Work -Force
    $NewSrc = Join-Path $Work 'FuelTrack'
    if (-not (Test-Path (Join-Path $NewSrc 'src\FuelTrack.Server\FuelTrack.Server.csproj'))) { throw 'The upgrade package looks damaged. Please download it again.' }
    Ok 'Unpacked'

    # ---------------------------------------------------------------
    Step '3/9' 'Finding your current installation'
    $oldMigrations = $null; $oldSettings = $null
    if (Test-Path (Join-Path $ServerProj 'Migrations')) {
        Ok "Installed copy found in $Src"
    } else {
        # First time: look for the copy that was run by hand (e.g. on the Desktop)
        $places = @("$env:USERPROFILE\Desktop", "$env:USERPROFILE\OneDrive\Desktop", "$env:USERPROFILE\Downloads", "$env:USERPROFILE\Documents") | Where-Object { Test-Path $_ }
        $found = Get-ChildItem -Path $places -Directory -Recurse -Filter 'Migrations' -ErrorAction SilentlyContinue |
                 Where-Object { $_.Parent.Name -eq 'FuelTrack.Server' } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($found) {
            $oldMigrations = $found.FullName
            $s = Join-Path $found.Parent.FullName 'appsettings.json'
            if (Test-Path $s) { $oldSettings = $s }
            Ok "Found your earlier copy: $($found.Parent.FullName)"
        } else {
            Info 'No earlier copy found - this is a fresh install.'
        }
    }

    # Connection settings (from your existing settings file if there is one)
    $settingsFile = if (Test-Path (Join-Path $ServerProj 'appsettings.json')) { Join-Path $ServerProj 'appsettings.json' } elseif ($oldSettings) { $oldSettings } else { Join-Path $NewSrc 'src\FuelTrack.Server\appsettings.json' }
    $cfg = Get-Content $settingsFile -Raw | ConvertFrom-Json
    $conn = $cfg.ConnectionStrings.Default
    $SqlServer = if ($conn -match '(?i)(?:Server|Data Source)\s*=\s*([^;]+)') { $Matches[1].Trim() } else { 'localhost\SQLEXPRESS' }
    $DbName    = if ($conn -match '(?i)(?:Database|Initial Catalog)\s*=\s*([^;]+)') { $Matches[1].Trim() } else { 'FuelTrack' }
    $dbExists = [bool](Sql "SELECT CASE WHEN DB_ID(N'$DbName') IS NULL THEN 0 ELSE 1 END")
    Ok "Database: $DbName on $SqlServer $(if ($dbExists) { '(exists)' } else { '(will be created)' })"
    if ($dbExists) {
        # v0.17.64: the database is checked before the upgrade (a damaged database is never upgraded)
        try { Sql "DBCC CHECKDB([$DbName]) WITH PHYSICAL_ONLY, NO_INFOMSGS" | Out-Null; Ok 'Database check: no damage found' }
        catch { throw "The database check found a problem: $($_.Exception.Message). Nothing changed - send this to Faraz." }
        $before = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/api/health" -TimeoutSec 5 -ErrorAction SilentlyContinue
        if ($before) { Ok "Current server running: v$($before.version)" } else { Warn 'The current server is not answering (it will be started after the upgrade).' }
    }

    # ---------------------------------------------------------------
    Step '4/9' 'Preparing (the server keeps running meanwhile)'
    # v0.17.13: the server is only stopped for the last minute (install + start), not during backup and building
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'; $env:DOTNET_NOLOGO = '1'
    Ok 'Ready'

    # ---------------------------------------------------------------
    Step '5/9' 'Backing up'
    $bk = Join-Path $Backups $Stamp
    New-Item -ItemType Directory -Force -Path $bk | Out-Null
    if (Test-Path $Src) { Copy-Tree $Src (Join-Path $bk 'source') @('/XD', 'bin', 'obj') ; Ok 'Code backed up' }
    # v0.17.13: the program only (not the photos and documents in 'data', which an upgrade never changes)
    if (Test-Path $App) { Copy-Tree $App (Join-Path $bk 'app') @('/XD', 'data', 'logs') ; Ok 'Installed program backed up (photos and documents stay where they are)' }
    if ($dbExists) {
        $bakName = "${DbName}_$Stamp.bak"
        Sql "BACKUP DATABASE [$DbName] TO DISK = N'$bakName' WITH INIT, COPY_ONLY" | Out-Null
        $bakDir = Sql "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))"
        Sql "RESTORE VERIFYONLY FROM DISK = N'$bakDir\$bakName'" | Out-Null
        Ok "Database backed up and verified: $bakDir\$bakName"
        Set-Content -Path (Join-Path $bk 'database-backup.txt') -Value "$bakDir\$bakName"
        try { Copy-Item "$bakDir\$bakName" (Join-Path $bk 'database.bak') -Force; Ok 'Database copy kept with this backup' } catch { Warn "The database copy stays in $bakDir only: $($_.Exception.Message)" }
    }
    $prevVer = if (Test-Path (Join-Path $Root 'version.txt')) { (Get-Content (Join-Path $Root 'version.txt') -Raw).Trim() } else { 'unknown' }
    Set-Content -Path (Join-Path $bk 'version.txt') -Value $prevVer
    Set-Content -Path (Join-Path $bk 'database-name.txt') -Value "$SqlServer|$DbName"
    Ok "Full backup of v$prevVer saved: $bk"
    # keep the 10 most recent backups
    Get-ChildItem $Backups -Directory | Sort-Object Name -Descending | Select-Object -Skip 10 | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

    # ---------------------------------------------------------------
    Step '6/9' 'Installing the new code'
    # Mirror the new code, but never touch your database history (Migrations) or your settings
    Copy-Tree $NewSrc $Src @('/XD', 'Migrations', 'bin', 'obj', '/XF', 'appsettings.json')
    if (-not (Test-Path (Join-Path $ServerProj 'appsettings.json'))) {
        $from = if ($oldSettings) { $oldSettings } else { Join-Path $NewSrc 'src\FuelTrack.Server\appsettings.json' }
        Copy-Item $from (Join-Path $ServerProj 'appsettings.json')
    }
    if ($oldMigrations -and -not (Test-Path (Join-Path $ServerProj 'Migrations'))) {
        Copy-Item $oldMigrations (Join-Path $ServerProj 'Migrations') -Recurse
        Info 'Copied your database history (Migrations) from the earlier copy.'
    }
    Ok "Code updated in $Src"

    # ---------------------------------------------------------------
    Step '7/9' 'Building and updating the database structure'
    # v0.17.13: one build (Release) used by the database tool and the publish, instead of three separate builds
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $rb = Run 'dotnet' @('build', $ServerProj, '-c', 'Release', '--nologo', '-v', 'q') $Src
    if ($rb.Code -ne 0) { throw "Building the new version failed. See log: $LogFile" }
    Ok "New version built ($([int]$sw.Elapsed.TotalSeconds) s)"
    $migDir = Join-Path $ServerProj 'Migrations'
    if (-not (Test-Path $migDir)) {
        $tables = if ($dbExists) { Sql "SELECT COUNT(*) FROM [$DbName].sys.tables" } else { 0 }
        if ($tables -gt 0) { throw "The database '$DbName' already has tables but the database history (Migrations folder) was not found. Copy your old FuelTrack folder to the Desktop and run this again, or contact support." }
        $r = Run $efExe @('migrations', 'add', 'Initial', '--no-build', '--configuration', 'Release') $ServerProj
        if ($r.Code -ne 0) { throw "Creating the database setup failed. See log: $LogFile" }
        Ok 'Database setup created'
    } else {
        $r = Run $efExe @('migrations', 'has-pending-model-changes', '--no-build', '--configuration', 'Release') $ServerProj
        if ($r.Code -eq 0 -and $r.Out -notmatch 'Changes have been made') {
            Ok 'No database changes needed'
        } else {
            # New version changes the database (or the check is not available): prepare the update.
            $name = ("Upgrade_v" + ($Version -replace '[^0-9]', '_') + "_" + $Stamp) -replace '-', '_'
            $r2 = Run $efExe @('migrations', 'add', $name, '--no-build', '--configuration', 'Release') $ServerProj
            if ($r2.Code -ne 0) { throw "Preparing the database update failed (the new version may not have built). See log: $LogFile" }
            Ok "Database update prepared ($name) - it is applied when the server starts"
        }
    }

    # Database login for the Windows service (runs as Local System)
    Sql "IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'NT AUTHORITY\SYSTEM') CREATE LOGIN [NT AUTHORITY\SYSTEM] FROM WINDOWS;" | Out-Null
    if (-not $dbExists) { Sql "CREATE DATABASE [$DbName]" | Out-Null }
    Sql "IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'NT AUTHORITY\SYSTEM') CREATE USER [NT AUTHORITY\SYSTEM] FOR LOGIN [NT AUTHORITY\SYSTEM]; ALTER ROLE db_owner ADD MEMBER [NT AUTHORITY\SYSTEM];" $DbName | Out-Null
    Ok 'Database access for the service is set'

    # ---------------------------------------------------------------
    Step '8/9' 'Building and installing'
    $stage = Join-Path $Work 'publish'
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $r = Run 'dotnet' @('publish', $ServerProj, '-c', 'Release', '-o', $stage, '--nologo', '--no-restore', '-v', 'q') $Src
    if ($r.Code -ne 0) { $r = Run 'dotnet' @('publish', $ServerProj, '-c', 'Release', '-o', $stage, '--nologo') $Src }   # safety: full publish
    if ($r.Code -ne 0) { throw "Building the new version failed. See log: $LogFile" }
    Ok "Ready to install ($([int]$sw.Elapsed.TotalSeconds) s)"
    Info 'Stopping the server for the switch-over (about a minute)...'
    Stop-FuelTrack
    $appBackup = Join-Path $bk 'app'
    $rollbackPossible = Test-Path (Join-Path $appBackup 'FuelTrack.Server.exe')
    New-Item -ItemType Directory -Force -Path $App | Out-Null
    Install-AppFiles $stage
    Ok "Installed to $App"

    $exe = Join-Path $App 'FuelTrack.Server.exe'
    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if (-not $svc) {
        New-Service -Name $ServiceName -BinaryPathName "`"$exe`"" -DisplayName 'FuelTrack Server' -StartupType Automatic -Description 'FuelTrack fuel card & trip tracking server and dashboard' | Out-Null
        Run 'sc.exe' @('failure', $ServiceName, 'reset=', '86400', 'actions=', 'restart/5000/restart/10000/restart/60000') | Out-Null
        Ok 'Windows service created (starts automatically with Windows)'
    }
    if (-not (Get-NetFirewallRule -DisplayName "FuelTrack $Port" -ErrorAction SilentlyContinue)) {
        New-NetFirewallRule -DisplayName "FuelTrack $Port" -Direction Inbound -Protocol TCP -LocalPort $Port -Action Allow | Out-Null
        Ok "Firewall opened for port $Port (office network access)"
    }

    # ---------------------------------------------------------------
    Step '9/9' 'Starting and checking'
    $startTime = Get-Date
    try { Start-Service -Name $ServiceName } catch { Warn "Windows reported: $($_.Exception.Message)" }
    $health = Wait-Healthy 90
    if (-not $health) {
        $events = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $startTime } -ErrorAction SilentlyContinue |
                  Where-Object { $_.ProviderName -match 'FuelTrack|\.NET Runtime|Application Error' } | Select-Object -First 3
        foreach ($e in $events) { Write-Log $e.Message; Warn (($e.Message -split "`n")[0..4] -join ' ') }
        throw 'The new version did not start.'
    }
    Ok "FuelTrack is running - server v$($health.version)"
    # v0.17.64 (asked 30 Dec 2026): system check of the new version - database, files, portal and sign-in
    $deep = $null
    for ($i = 0; $i -lt 10 -and -not $deep; $i++) { try { $deep = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/api/health/deep" -TimeoutSec 20 } catch { Start-Sleep -Seconds 3 } }
    if ($deep) {
        foreach ($c in $deep.checks) { if ($c.ok) { Ok "$($c.name): $($c.detail)" } else { Warn "$($c.name): $($c.detail)" } }
        if (-not $deep.ok) { throw 'The system check of the new version failed (see above).' }
    } else { throw 'The new version did not answer the system check.' }
    try { $p = Invoke-WebRequest -Uri "http://127.0.0.1:$Port/" -UseBasicParsing -TimeoutSec 15; if ($p.StatusCode -ne 200) { throw "status $($p.StatusCode)" }; Ok 'Portal page opens' } catch { throw "The portal page does not open: $($_.Exception.Message)" }
    try { Invoke-WebRequest -Uri "http://127.0.0.1:$Port/api/auth/login" -Method Post -ContentType 'application/json' -Body '{"username":"system-check","password":"x"}' -UseBasicParsing -TimeoutSec 15 | Out-Null; Ok 'Sign-in answers' }
    catch { $code = [int]$_.Exception.Response.StatusCode; if ($code -ge 400 -and $code -lt 500) { Ok 'Sign-in answers (test sign-in refused, as it should be)' } else { throw "Sign-in does not work (answer $code)." } }
    Set-Content -Path (Join-Path $Root 'version.txt') -Value $Version
    if (Test-Path $OldApp) { Remove-Item $OldApp -Recurse -Force -ErrorAction SilentlyContinue }

    # v0.21.1: the desktop shortcut opens the website Tarahum Nexus (https), not http://localhost
    try {
        $desk = [Environment]::GetFolderPath('Desktop')
        Remove-Item (Join-Path $desk 'FuelTrack Dashboard.url') -Force -ErrorAction SilentlyContinue
        Set-Content -Path (Join-Path $desk 'Tarahum Nexus.url') -Value "[InternetShortcut]`r`nURL=https://tarahum-nexus.com/`r`n" -Encoding ASCII
    } catch { }

    # v0.17.88 (agreed 31 Dec 2026): Tarahum Nexus - tarahum-nexus.com (and www) on the same Cloudflare tunnel as tarahumdrive.com
    try {
        $cfg = Join-Path $Root 'cloudflared\config.yml'
        if (Test-Path $cfg) {
            $y = Get-Content -Raw $cfg
            $tid = ([regex]::Match($y, '(?m)^tunnel:\s*(\S+)')).Groups[1].Value
            if ($y -notmatch 'tarahum-nexus\.com') {
                $add = "  - hostname: tarahum-nexus.com`r`n    service: http://127.0.0.1:$Port`r`n  - hostname: www.tarahum-nexus.com`r`n    service: http://127.0.0.1:$Port`r`n"
                $y = $y -replace '(?m)^(\s*-\s*service:\s*http_status:404)', ($add + '$1')
                [IO.File]::WriteAllText($cfg, $y, (New-Object Text.UTF8Encoding($false)))
                if (Get-Service -Name 'FuelTrackRemoteAccess' -ErrorAction SilentlyContinue) { Restart-Service -Name 'FuelTrackRemoteAccess' -Force -ErrorAction SilentlyContinue }
                Ok 'Tarahum Nexus address added to the tunnel: tarahum-nexus.com'
            } else { Ok 'Tarahum Nexus address is on the tunnel' }
            if ($tid) {
                $note = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Tarahum Nexus - one Cloudflare step.txt'
                $txt = "Tarahum Nexus - the last step (once), after buying tarahum-nexus.com in Cloudflare:`r`n`r`n" +
                       "1. Cloudflare -> tarahum-nexus.com -> DNS -> Records -> Add record`r`n" +
                       "2. Type: CNAME   Name: @   Target: $tid.cfargotunnel.com   Proxy: ON (orange cloud) -> Save`r`n" +
                       "3. Add record again: Type: CNAME   Name: www   Target: $tid.cfargotunnel.com   Proxy: ON -> Save`r`n`r`n" +
                       "Then open https://tarahum-nexus.com  (Logistics: /logistics   BMS: /bms)`r`n" +
                       "Until then Nexus also opens at https://tarahumdrive.com/nexus`r`n"
                [IO.File]::WriteAllText($note, $txt, (New-Object Text.UTF8Encoding($false)))
                Info "Cloudflare step for tarahum-nexus.com saved on the Desktop: 'Tarahum Nexus - one Cloudflare step.txt'"
            }
        } else { Info 'Tarahum Nexus: the permanent address (Server Control) is not set up on this computer - skipped' }
    } catch { Warn "Tarahum Nexus address: $($_.Exception.Message)" }

    # Server Control window (start / stop / restart / remote access) + desktop shortcut
    # v0.22.1: not with the Tarahum Nexus Server - it runs and watches everything (no second control, no duplicate server)
    if ($NexusOn) {
        foreach ($old in @((Join-Path ([Environment]::GetFolderPath('Desktop')) 'FuelTrack Server Control.lnk'), (Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'FuelTrack Server Control.lnk'))) { Remove-Item -LiteralPath $old -Force -ErrorAction SilentlyContinue }
        Ok 'Tarahum Nexus Server runs the server (no separate Server Control)'
    } else { try {
        $ctl = Join-Path $Root 'FuelTrack Server Control.bat'
        $hdr = Get-Content -Raw (Join-Path $Src 'tools\control-header.bat')
        $ps  = Get-Content -Raw (Join-Path $Src 'tools\server-control.ps1')
        [IO.File]::WriteAllText($ctl, ($hdr -replace "`r?`n", "`r`n") + ($ps -replace "`r?`n", "`r`n"), (New-Object Text.UTF8Encoding($false)))
        $sh = New-Object -ComObject WScript.Shell
        $s = $sh.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'FuelTrack Server Control.lnk'))
        $s.TargetPath = $ctl; $s.WorkingDirectory = $Root; $s.Description = 'Start, stop or restart the FuelTrack server'
        $s.IconLocation = "$env:SystemRoot\System32\imageres.dll,109"
        $s.Save()
        Ok 'Desktop shortcut: FuelTrack Server Control'
    } catch { Warn "Could not create the Server Control shortcut: $($_.Exception.Message)" } }
    # v0.17.64: "FuelTrack Go Back" puts back the version from before an upgrade
    try {
        $gb = Join-Path $Root 'FuelTrack Go Back.bat'
        $hdr = Get-Content -Raw (Join-Path $Src 'tools\go-back-header.bat')
        $ps  = Get-Content -Raw (Join-Path $Src 'tools\go-back.ps1')
        [IO.File]::WriteAllText($gb, ($hdr -replace "`r?`n", "`r`n") + ($ps -replace "`r?`n", "`r`n"), (New-Object Text.UTF8Encoding($false)))
        Copy-Item $gb (Join-Path ([Environment]::GetFolderPath('Desktop')) 'FuelTrack Go Back.bat') -Force
        Ok 'Desktop: FuelTrack Go Back (puts back the previous version if ever needed)'
    } catch { Warn "Could not create FuelTrack Go Back: $($_.Exception.Message)" }
    $success = $true
}
catch {
    Write-Host ""
    Write-Host "  PROBLEM: $($_.Exception.Message)" -ForegroundColor Red
    Write-Log "ERROR $($_.Exception.Message)`n$($_.ScriptStackTrace)"
    if ($rollbackPossible) {
        Write-Host "  Going back to the previous version..." -ForegroundColor Yellow
        try {
            Stop-FuelTrack
            Install-AppFiles $appBackup
            Start-Service -Name $ServiceName
            if (Wait-Healthy 60) { Write-Host "  The previous version is running again. Nothing was lost." -ForegroundColor Yellow }
        } catch { Write-Host "  Could not restore automatically: $($_.Exception.Message)" -ForegroundColor Red }
    } elseif ((Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) -and (Test-Path (Join-Path $App 'FuelTrack.Server.exe'))) {
        # Failed before the new version was installed: start the current version again
        try { Start-Service -Name $ServiceName; if (Wait-Healthy 60) { Write-Host "  Your current version is running again. Nothing was changed." -ForegroundColor Yellow } } catch { }
    }
    Write-Host ""
    Write-Host "  Please send this file to support:" -ForegroundColor Yellow
    Write-Host "  $LogFile" -ForegroundColor Yellow
}
finally {
    if (Test-Path $Work) { Remove-Item $Work -Recurse -Force -ErrorAction SilentlyContinue }
    if ($NexusOn) { Remove-Item -LiteralPath (Join-Path $NexusHome 'pause') -Force -ErrorAction SilentlyContinue }
}

if ($success) {
    Write-Host ""
    Write-Host "  =============================================" -ForegroundColor Green
    Write-Host "    Done!  FuelTrack v$Version is running." -ForegroundColor Green
    Write-Host "    Tarahum Nexus:  https://tarahum-nexus.com" -ForegroundColor Green
    Write-Host "    (a 'FuelTrack Dashboard' shortcut is on your desktop)" -ForegroundColor Green
    Write-Host "    Backup of the previous version: $bk" -ForegroundColor Green
    Write-Host "    To go back: run 'FuelTrack Go Back' on the desktop" -ForegroundColor Green
    Write-Host "  =============================================" -ForegroundColor Green
    if ($env:FT_UNATTENDED -ne '1') { Start-Process "https://tarahum-nexus.com/" }
}
# v0.20.0: a change made by the developer Tarahum AI runs this without anyone at the screen - it writes the result and closes
if ($env:FT_RESULT) { try { Set-Content -Path $env:FT_RESULT -Value ($(if ($success) { 'ok' } else { 'failed' }) + "`n" + $LogFile) -Encoding UTF8 } catch { } }
if ($env:FT_UNATTENDED -eq '1') { exit 0 }
Write-Host ""
Read-Host "  Press Enter to close"
