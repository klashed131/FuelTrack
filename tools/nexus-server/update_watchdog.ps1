# Tarahum Nexus Server - update the watchdog only (1.0 -> 1.1). Nothing in Logistics or BMS is changed. (c) Faraz Moula. All rights reserved.
param([string]$Payload)
$ErrorActionPreference = 'Stop'
$SRV = 'C:\TarahumNexus\Server'; $WdTask = 'Tarahum Nexus Server'
function Ok($t) { Write-Host "  OK    $t" -ForegroundColor Green }
function Bad($t) { Write-Host "  STOP  $t" -ForegroundColor Red }
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "  TARAHUM NEXUS SERVER - UPDATE TO 1.1 (watchdog only)" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
if (-not (Test-Path (Join-Path $SRV 'installed.txt')) -or -not (Get-ScheduledTask -TaskName $WdTask -ErrorAction SilentlyContinue)) { Bad 'The Nexus Server is not installed on this computer. Nothing changed.'; exit 1 }
$file = Join-Path $SRV 'nexus_server.py'; $keep = Join-Path $SRV 'nexus_server_before_1.1.py'
$new = [IO.File]::ReadAllBytes((Join-Path $Payload 'nexus_server.py'))
Stop-ScheduledTask -TaskName $WdTask -ErrorAction SilentlyContinue
Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object { $_.CommandLine -match 'nexus_server\.py' -and $_.Name -match 'python' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Seconds 2
Copy-Item -LiteralPath $file -Destination $keep -Force
[IO.File]::WriteAllBytes($file, $new)
if ([Convert]::ToBase64String([IO.File]::ReadAllBytes($file)) -ne [Convert]::ToBase64String($new)) { Copy-Item $keep $file -Force; Start-ScheduledTask -TaskName $WdTask; Bad 'The new file could not be written. The old watchdog runs again.'; exit 1 }
Ok 'Watchdog 1.1 in place (1.0 kept as nexus_server_before_1.1.py)'
$st = Join-Path $SRV 'state\status.json'; $t0 = Get-Date
Start-ScheduledTask -TaskName $WdTask
$good = $false
for ($i = 0; $i -lt 100; $i++) {
    Start-Sleep -Seconds 3
    try { $s = Get-Content $st -Raw | ConvertFrom-Json; if ((Get-Item $st).LastWriteTime -gt $t0 -and $s.version -eq '1.1') { $good = $true; break } } catch { }
}
if (-not $good) {
    Stop-ScheduledTask -TaskName $WdTask -ErrorAction SilentlyContinue; Copy-Item $keep $file -Force; Start-ScheduledTask -TaskName $WdTask
    Bad 'Watchdog 1.1 did not report within 5 minutes - the old watchdog 1.0 runs again. Nothing else changed.'; exit 1
}
Ok "Watchdog 1.1 is running - health $($s.score)%"
foreach ($p in 'logistics', 'bms', 'sql', 'website', 'https') { $x = $s.parts.$p; if ($x) { Write-Host ("        {0,-28} {1}" -f $x.name, $(if ($x.ok) { 'OK' } else { 'not answering' })) } }
Write-Host ""
Write-Host "  DONE. Only the Nexus Server watchdog was updated." -ForegroundColor Green
exit 0
