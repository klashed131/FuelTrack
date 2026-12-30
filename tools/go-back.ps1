##FT_SCRIPT
# FuelTrack / Tarahum Logistics - Go Back (asked by Faraz Moula, 30 Dec 2026).
# Puts back the version from before an upgrade, from the backups every upgrade makes in C:\FuelTrack\backups.
#   1 = program only: your data stays exactly as it is now (normally all you need)
#   2 = program AND database: the database goes back to the moment of that backup (anything entered later is lost;
#       a safety copy of today's database is made first). (c) 2026 Faraz Moula. All rights reserved.
$ErrorActionPreference = 'Stop'
$Root = 'C:\FuelTrack'; $App = Join-Path $Root 'app'; $Src = Join-Path $Root 'source'; $Backups = Join-Path $Root 'backups'
$ServiceName = 'FuelTrack Server'; $Port = 5080
function Ok([string]$t) { Write-Host "      OK  $t" -ForegroundColor Green }
function Info([string]$t) { Write-Host "      $t" -ForegroundColor Gray }
function Sql([string]$server, [string]$query) {
    $c = New-Object System.Data.SqlClient.SqlConnection "Server=$server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=15"
    $c.Open(); try { $cmd = $c.CreateCommand(); $cmd.CommandText = $query; $cmd.CommandTimeout = 1800; return $cmd.ExecuteScalar() } finally { $c.Close() }
}
function Stop-FT {
    $s = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($s -and $s.Status -ne 'Stopped') { Stop-Service -Name $ServiceName -Force }
    Get-Process -Name 'FuelTrack.Server' -ErrorAction SilentlyContinue | ForEach-Object { try { Stop-Process -Id $_.Id -Force } catch { } }
    Start-Sleep -Seconds 3
}
function Health([int]$sec) { $u = (Get-Date).AddSeconds($sec); while ((Get-Date) -lt $u) { try { return Invoke-RestMethod "http://127.0.0.1:$Port/api/health" -TimeoutSec 5 } catch { Start-Sleep 2 } }; return $null }
try {
    Write-Host ""; Write-Host "  =============================================" -ForegroundColor White
    Write-Host "    FuelTrack - go back to a previous version" -ForegroundColor White; Write-Host "  =============================================" -ForegroundColor White
    $cur = if (Test-Path (Join-Path $Root 'version.txt')) { (Get-Content (Join-Path $Root 'version.txt') -Raw).Trim() } else { 'unknown' }
    Write-Host "  Installed now: v$cur"; Write-Host ""
    $list = @(Get-ChildItem $Backups -Directory -ErrorAction SilentlyContinue | Where-Object { Test-Path (Join-Path $_.FullName 'app\FuelTrack.Server.exe') } | Sort-Object Name -Descending)
    if ($list.Count -eq 0) { throw "No backups found in $Backups." }
    for ($i = 0; $i -lt [Math]::Min($list.Count, 10); $i++) {
        $b = $list[$i]; $v = if (Test-Path (Join-Path $b.FullName 'version.txt')) { (Get-Content (Join-Path $b.FullName 'version.txt') -Raw).Trim() } else { '?' }
        $db = if (Test-Path (Join-Path $b.FullName 'database.bak')) { 'program + database' } elseif (Test-Path (Join-Path $b.FullName 'database-backup.txt')) { 'program + database (in SQL backup folder)' } else { 'program only' }
        $when = [datetime]::ParseExact($b.Name, 'yyyyMMdd-HHmmss', $null).ToString('dd MMM yyyy HH:mm')
        Write-Host ("   {0,2}.  v{1,-10} backed up {2}   ({3})" -f ($i + 1), $v, $when, $db)
    }
    Write-Host ""
    $n = Read-Host "  Which backup? Type its number (1 = the newest), or press Enter to cancel"
    if (-not $n) { Write-Host "  Cancelled. Nothing changed."; return }
    $b = $list[[int]$n - 1]; if (-not $b) { throw 'No such number.' }
    Write-Host ""
    Write-Host "   1 = Program only - all data stays as it is now (recommended)"
    Write-Host "   2 = Program AND database - data goes back to $($b.Name); anything entered after that is LOST"
    $mode = Read-Host "  Type 1 or 2"
    if ($mode -notin @('1', '2')) { Write-Host "  Cancelled. Nothing changed."; return }
    $bakFile = $null; $server = $null; $dbName = $null
    if ($mode -eq '2') {
        $bakFile = if (Test-Path (Join-Path $b.FullName 'database.bak')) { Join-Path $b.FullName 'database.bak' } elseif (Test-Path (Join-Path $b.FullName 'database-backup.txt')) { (Get-Content (Join-Path $b.FullName 'database-backup.txt') -Raw).Trim() } else { $null }
        if (-not $bakFile -or -not (Test-Path $bakFile)) { throw 'This backup has no database copy. Choose 1 (program only) or another backup.' }
        $nf = Join-Path $b.FullName 'database-name.txt'
        if (Test-Path $nf) { $server, $dbName = (Get-Content $nf -Raw).Trim().Split('|') }
        else { $cfg = Get-Content (Join-Path $App 'appsettings.json') -Raw | ConvertFrom-Json; $cs = $cfg.ConnectionStrings.Default
               $server = if ($cs -match '(?i)(?:Server|Data Source)\s*=\s*([^;]+)') { $Matches[1].Trim() } else { 'localhost\SQLEXPRESS' }
               $dbName = if ($cs -match '(?i)(?:Database|Initial Catalog)\s*=\s*([^;]+)') { $Matches[1].Trim() } else { 'FuelTrack' } }
        $ok = Read-Host "  The database $dbName will go back to $($b.Name). Type RESTORE to continue"
        if ($ok -cne 'RESTORE') { Write-Host "  Cancelled. Nothing changed."; return }
    }
    # a safety backup of what is installed now (so this can be undone too)
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'; $safe = Join-Path $Backups $stamp
    New-Item -ItemType Directory -Force -Path $safe | Out-Null
    robocopy $App (Join-Path $safe 'app') /MIR /XD data logs /NFL /NDL /NJH /NJS /NP /R:2 /W:1 | Out-Null
    Set-Content (Join-Path $safe 'version.txt') $cur
    Ok "Safety copy of v$cur made: $safe"
    if ($mode -eq '2') {
        Sql $server "BACKUP DATABASE [$dbName] TO DISK = N'${dbName}_before_goback_$stamp.bak' WITH INIT, COPY_ONLY" | Out-Null
        $bd = Sql $server "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))"
        Set-Content (Join-Path $safe 'database-backup.txt') "$bd\${dbName}_before_goback_$stamp.bak"; Set-Content (Join-Path $safe 'database-name.txt') "$server|$dbName"
        Ok "Safety copy of today's database made"
    }
    Info 'Stopping FuelTrack...'; Stop-FT
    if ($mode -eq '2') {
        # SQL Server reads the file itself: put a copy where it can read it
        $bd = Sql $server "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))"
        $use = $bakFile
        if (-not $bakFile.StartsWith($bd, [StringComparison]::OrdinalIgnoreCase)) { $use = Join-Path $bd "goback_$stamp.bak"; Copy-Item $bakFile $use -Force }
        Sql $server "RESTORE VERIFYONLY FROM DISK = N'$use'" | Out-Null
        Sql $server "ALTER DATABASE [$dbName] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; RESTORE DATABASE [$dbName] FROM DISK = N'$use' WITH REPLACE; ALTER DATABASE [$dbName] SET MULTI_USER;" | Out-Null
        Ok "Database put back to $($b.Name)"
        # the code and its database history go back too, so the next upgrade continues from the right place
        if (Test-Path (Join-Path $b.FullName 'source')) { robocopy (Join-Path $b.FullName 'source') $Src /MIR /XD bin obj /NFL /NDL /NJH /NJS /NP /R:2 /W:1 | Out-Null; Ok 'Code and database history put back' }
    }
    $r = robocopy (Join-Path $b.FullName 'app') $App /MIR /XD data logs /NFL /NDL /NJH /NJS /NP /R:3 /W:2
    if ($LASTEXITCODE -ge 8) { throw "Copying the program back failed (robocopy $LASTEXITCODE)." }
    $v = if (Test-Path (Join-Path $b.FullName 'version.txt')) { (Get-Content (Join-Path $b.FullName 'version.txt') -Raw).Trim() } else { 'unknown' }
    Ok "Program v$v put back"
    Start-Service -Name $ServiceName
    $h = Health 90
    if (-not $h) { throw "FuelTrack did not start after going back. The safety copy is in $safe." }
    Set-Content (Join-Path $Root 'version.txt') $v
    Write-Host ""; Write-Host "  =============================================" -ForegroundColor Green
    Write-Host "    Done. FuelTrack v$($h.version) is running." -ForegroundColor Green
    Write-Host "    (To undo this, run Go Back again and choose the newest backup.)" -ForegroundColor Green
    Write-Host "  =============================================" -ForegroundColor Green
}
catch {
    Write-Host ""; Write-Host "  PROBLEM: $($_.Exception.Message)" -ForegroundColor Red
    try { if ((Get-Service -Name $ServiceName -ErrorAction SilentlyContinue).Status -ne 'Running') { Start-Service -Name $ServiceName } } catch { }
}
Write-Host ""; Read-Host "  Press Enter to close"
