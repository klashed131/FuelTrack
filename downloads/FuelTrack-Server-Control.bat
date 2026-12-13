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
##FT_SCRIPT
# FuelTrack Server Control - start / stop / restart the FuelTrack server and remote access.
# (c) 2026 Faraz Moula. All rights reserved.
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

$ServiceName = 'FuelTrack Server'
$Port        = 5080
$Root        = 'C:\FuelTrack'
$ToolsDir    = Join-Path $Root 'tools'
$LogsDir     = Join-Path $Root 'logs'
$TunnelLog   = Join-Path $LogsDir 'remote-access.log'
$TunnelPid   = Join-Path $Root 'remote-access.pid'
$TunnelUrlF  = Join-Path $Root 'remote-access.url'
# Permanent remote access (named Cloudflare tunnel, runs as its own Windows service)
$PermHost    = 'tarahumdrive.com'
$PermHostWww = 'www.tarahumdrive.com'
$PermSvcName = 'FuelTrackRemoteAccess'
$PermName    = 'fueltrack'
$CfDir       = Join-Path $Root 'cloudflared'
$SetupLog    = Join-Path $LogsDir 'remote-access-setup.log'
New-Item -ItemType Directory -Force -Path $Root, $ToolsDir, $LogsDir | Out-Null
Set-Location $Root
try {
    $installed = Join-Path $Root 'FuelTrack Server Control.bat'
    if ($env:FT_SELF -and (Test-Path $env:FT_SELF) -and ((Resolve-Path $env:FT_SELF).Path -ne $installed)) {
        Copy-Item -LiteralPath $env:FT_SELF -Destination $installed -Force
        $sh = New-Object -ComObject WScript.Shell
        $lnk = $sh.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'FuelTrack Server Control.lnk'))
        $lnk.TargetPath = $installed; $lnk.WorkingDirectory = $Root; $lnk.Description = 'Start, stop or restart the FuelTrack server'
        $lnk.IconLocation = "$env:SystemRoot\System32\imageres.dll,109"; $lnk.Save()
    }
} catch { }

# ---------- colours (Tarahum navy / gold, FuelTrack blue)
function C([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }
$Navy = C '#0D1B42'; $Navy2 = C '#13275F'; $Gold = C '#C4A47A'; $Blue = C '#2563EB'
$Green = C '#059669'; $Red = C '#DC2626'; $Amber = C '#B45309'; $Ink = C '#0D1733'; $Ink2 = C '#4B5876'; $Bg = C '#F3F5FA'; $Line = C '#E3E8F2'
$FontUI = 'Segoe UI'

# ---------- helpers
function Get-Svc { Get-Service -Name $ServiceName -ErrorAction SilentlyContinue }
# Health check: straight to 127.0.0.1 (not "localhost", which tries IPv6 first and is slow on Windows)
# and without the Windows proxy settings.
function Get-Health {
    try {
        $req = [System.Net.HttpWebRequest]::Create("http://127.0.0.1:$Port/api/health")
        $req.Proxy = $null; $req.Timeout = 4000; $req.ReadWriteTimeout = 4000
        $res = $req.GetResponse()
        try { $body = (New-Object IO.StreamReader($res.GetResponseStream())).ReadToEnd() } finally { $res.Close() }
        $obj = $body | ConvertFrom-Json
        if (-not $obj) { $obj = [pscustomobject]@{ version = '?' } }
        return $obj
    } catch { return $null }
}
function Wait-Ui([int]$ms) { $end = (Get-Date).AddMilliseconds($ms); while ((Get-Date) -lt $end) { [System.Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 50 } }
function Wait-Healthy([int]$seconds) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) { $h = Get-Health; if ($h) { return $h }; Wait-Ui 1000 }
    return $null
}
function Find-Cloudflared {
    $c = Get-Command cloudflared -ErrorAction SilentlyContinue
    if ($c) { return $c.Source }
    foreach ($p in @("$ToolsDir\cloudflared.exe", "${env:ProgramFiles(x86)}\cloudflared\cloudflared.exe", "$env:ProgramFiles\cloudflared\cloudflared.exe")) { if (Test-Path $p) { return $p } }
    return $null
}
function Get-TunnelProcess {
    if (Test-Path $TunnelPid) {
        $id = (Get-Content $TunnelPid -ErrorAction SilentlyContinue | Select-Object -First 1)
        if ($id) { $p = Get-Process -Id $id -ErrorAction SilentlyContinue; if ($p -and $p.ProcessName -like 'cloudflared*') { return $p } }
    }
    return $null
}
function Get-TunnelUrl {
    if (Test-Path $TunnelLog) {
        $m = [regex]::Matches((Read-Shared $TunnelLog), 'https://[a-z0-9-]+\.trycloudflare\.com')
        if ($m.Count -gt 0) { return $m[$m.Count - 1].Value }
    }
    return $null
}

function Get-PermSvc { Get-Service -Name $PermSvcName -ErrorAction SilentlyContinue }
function Test-Url([string]$url, [int]$ms = 3000) {
    try {
        $req = [System.Net.HttpWebRequest]::Create($url); $req.Timeout = $ms; $req.ReadWriteTimeout = $ms
        $res = $req.GetResponse(); $ok = ([int]$res.StatusCode -eq 200); $res.Close(); return $ok
    } catch { return $false }
}
# internet check of the permanent address, at most every 30 seconds (keeps the window responsive)
$script:permOk = $false; $script:permChecked = [DateTime]::MinValue
function Test-PermOk {
    if (((Get-Date) - $script:permChecked).TotalSeconds -ge 30 -or -not $script:permOk) {
        if (((Get-Date) - $script:permChecked).TotalSeconds -ge 8) {
            $script:permOk = Test-Url "https://$PermHost/api/health" 3000; $script:permChecked = Get-Date
        }
    }
    return $script:permOk
}
# Reads a text file that another program may still be writing; never returns null
function Read-Shared([string]$path) {
    try {
        $fs = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
        try { return [string](New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Close() }
    } catch { return '' }
}
function Write-SetupLog([string]$t) { Add-Content -Path $SetupLog -Value ("{0}  {1}" -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $t) -Encoding UTF8 }
# Runs cloudflared and returns @{ Code; Out (stdout); Err (stderr) } while keeping the window responsive
function Invoke-Cf([string]$exe, [string[]]$cfArgs, [int]$timeout = 120) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $exe
    $psi.Arguments = ($cfArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    Write-SetupLog "> cloudflared $($psi.Arguments)"
    $p = [System.Diagnostics.Process]::Start($psi)
    $o = $p.StandardOutput.ReadToEndAsync(); $e = $p.StandardError.ReadToEndAsync()
    $end = (Get-Date).AddSeconds($timeout)
    while (-not $p.HasExited -and (Get-Date) -lt $end) { Wait-Ui 300 }
    if (-not $p.HasExited) { try { $p.Kill() } catch { }; Write-SetupLog 'timed out'; return @{ Code = -1; Out = ''; Err = 'timed out' } }
    $p.WaitForExit()
    $r = @{ Code = $p.ExitCode; Out = [string]$o.Result; Err = [string]$e.Result }
    Write-SetupLog ("exit {0}`n{1}`n{2}" -f $r.Code, $r.Out, $r.Err)
    return $r
}
function Ensure-Cloudflared {
    $target = Join-Path $ToolsDir 'cloudflared.exe'
    if (Test-Path $target) { return $target }
    $cf = Find-Cloudflared
    if ($cf) { Copy-Item $cf $target -Force; return $target }
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe' -OutFile $target
    return $target
}

# ---------- window
$form = New-Object System.Windows.Forms.Form
$form.Text = 'FuelTrack Server Control'
$form.ClientSize = New-Object System.Drawing.Size(560, 690)
$form.StartPosition = 'CenterScreen'
$form.FormBorderStyle = 'FixedSingle'
$form.MaximizeBox = $false
$form.BackColor = $Bg
$form.Font = New-Object System.Drawing.Font($FontUI, 10)
$iconPath = Join-Path $Root 'app\wwwroot\img\favicon.png'
# Pictures are read into memory so the files are not kept open (otherwise upgrades can't replace them)
function Load-Image([string]$path) { $ms = New-Object IO.MemoryStream(, [IO.File]::ReadAllBytes($path)); return [System.Drawing.Image]::FromStream($ms) }
if (Test-Path $iconPath) { try { $bmp = New-Object System.Drawing.Bitmap (Load-Image $iconPath); $form.Icon = [System.Drawing.Icon]::FromHandle($bmp.GetHicon()) } catch { } }

# header
$header = New-Object System.Windows.Forms.Panel
$header.SetBounds(0, 0, 560, 128)
$header.BackColor = $Navy
$header.Add_Paint({ param($s, $e)
    $r = New-Object System.Drawing.Rectangle(0, 0, $s.Width, $s.Height)
    $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush($r, $Navy2, $Navy, 20)
    $e.Graphics.FillRectangle($br, $r)
    $e.Graphics.FillRectangle((New-Object System.Drawing.SolidBrush($Gold)), 0, $s.Height - 4, $s.Width, 4)
})
$form.Controls.Add($header)
$logoPath = Join-Path $Root 'app\wwwroot\img\logo-white.png'
if (Test-Path $logoPath) {
    $logo = New-Object System.Windows.Forms.PictureBox
    $logo.SetBounds(24, 22, 230, 58); $logo.SizeMode = 'Zoom'; $logo.BackColor = [System.Drawing.Color]::Transparent
    try { $logo.Image = Load-Image $logoPath } catch { }
    $header.Controls.Add($logo)
}
$title = New-Object System.Windows.Forms.Label
$title.Text = "FUELTRACK`nSERVER CONTROL"; $title.ForeColor = $Gold; $title.BackColor = [System.Drawing.Color]::Transparent
$title.Font = New-Object System.Drawing.Font($FontUI, 10, [System.Drawing.FontStyle]::Bold)
$title.TextAlign = 'MiddleRight'; $title.SetBounds(330, 30, 206, 46)
$header.Controls.Add($title)
$sub = New-Object System.Windows.Forms.Label
$sub.Text = 'Tarahum Charity Foundation'; $sub.ForeColor = (C '#B9C5EA'); $sub.BackColor = [System.Drawing.Color]::Transparent
$sub.Font = New-Object System.Drawing.Font($FontUI, 9); $sub.SetBounds(26, 92, 300, 20)
$header.Controls.Add($sub)

function New-Card([int]$y, [int]$h) {
    $p = New-Object System.Windows.Forms.Panel
    $p.SetBounds(20, $y, 520, $h); $p.BackColor = [System.Drawing.Color]::White
    $p.Add_Paint({ param($s, $e) $e.Graphics.DrawRectangle((New-Object System.Drawing.Pen($Line)), 0, 0, $s.Width - 1, $s.Height - 1) })
    $form.Controls.Add($p); return $p
}
function New-Label($parent, [string]$text, [int]$x, [int]$y, [int]$w, [int]$h, [float]$size = 10, $style = [System.Drawing.FontStyle]::Regular, $color = $Ink) {
    $l = New-Object System.Windows.Forms.Label
    $l.Text = $text; $l.SetBounds($x, $y, $w, $h); $l.ForeColor = $color
    $l.Font = New-Object System.Drawing.Font($FontUI, $size, $style)
    $parent.Controls.Add($l); return $l
}
function New-Btn($parent, [string]$text, [int]$x, [int]$y, [int]$w, [int]$h, $back, $fore = [System.Drawing.Color]::White) {
    $b = New-Object System.Windows.Forms.Button
    $b.Text = $text; $b.SetBounds($x, $y, $w, $h)
    $b.FlatStyle = 'Flat'; $b.FlatAppearance.BorderSize = 0; $b.BackColor = $back; $b.ForeColor = $fore
    $b.Font = New-Object System.Drawing.Font($FontUI, 10.5, [System.Drawing.FontStyle]::Bold)
    $b.Cursor = [System.Windows.Forms.Cursors]::Hand
    $parent.Controls.Add($b); return $b
}

# --- server card
$card1 = New-Card 148 230
New-Label $card1 'SERVER' 20 16 200 18 8.5 ([System.Drawing.FontStyle]::Bold) $Ink2 | Out-Null
$dot = New-Object System.Windows.Forms.Panel
$dot.SetBounds(20, 46, 18, 18); $dot.BackColor = [System.Drawing.Color]::White
$dot.Tag = $Amber
$dot.Add_Paint({ param($s, $e)
    $e.Graphics.SmoothingMode = 'AntiAlias'
    $e.Graphics.FillEllipse((New-Object System.Drawing.SolidBrush($s.Tag)), 1, 1, 15, 15)
})
$card1.Controls.Add($dot)
$lblState  = New-Label $card1 'Checking...' 46 40 450 30 15 ([System.Drawing.FontStyle]::Bold)
$lblDetail = New-Label $card1 '' 22 76 480 40 9.5 ([System.Drawing.FontStyle]::Regular) $Ink2
$btnStart   = New-Btn $card1 'Start'   20  124 150 46 $Green
$btnStop    = New-Btn $card1 'Stop'    185 124 150 46 $Red
$btnRestart = New-Btn $card1 'Restart' 350 124 150 46 $Blue
$btnDash    = New-Btn $card1 'Open dashboard' 20 180 480 36 (C '#EEF3FF') $Blue

# --- remote access card
$card2 = New-Card 392 222
New-Label $card2 'REMOTE ACCESS (use the app / dashboard outside the office)' 20 16 480 18 8.5 ([System.Drawing.FontStyle]::Bold) $Ink2 | Out-Null
$lblTunnel = New-Label $card2 'Off' 20 40 480 26 12.5 ([System.Drawing.FontStyle]::Bold)
$lnkUrl = New-Object System.Windows.Forms.LinkLabel
$lnkUrl.SetBounds(20, 70, 480, 22); $lnkUrl.Font = New-Object System.Drawing.Font($FontUI, 10); $lnkUrl.LinkColor = $Blue; $lnkUrl.Text = ''
$card2.Controls.Add($lnkUrl)
$btnTunnelOn  = New-Btn $card2 'Turn on'   20  112 150 44 $Navy2
$btnTunnelOff = New-Btn $card2 'Turn off'  185 112 150 44 (C '#E5E9F2') $Ink
$btnCopy      = New-Btn $card2 'Copy link' 350 112 150 44 $Gold $Navy
$btnPerm      = New-Btn $card2 "Set up permanent address  ($PermHost)" 20 166 480 38 (C '#EEF3FF') $Blue

# --- footer
$btnLogs    = New-Btn $form 'Logs'    20  634 100 32 (C '#E5E9F2') $Ink
$btnBackups = New-Btn $form 'Backups' 128 634 100 32 (C '#E5E9F2') $Ink
$foot = New-Label $form ([char]0x00A9 + ' 2026 Faraz Moula. All rights reserved.') 240 640 300 22 8.5 ([System.Drawing.FontStyle]::Regular) $Ink2
$foot.TextAlign = 'MiddleRight'

$tip = New-Object System.Windows.Forms.ToolTip
$tip.SetToolTip($btnRestart, 'Stop and start the server again')
$tip.SetToolTip($btnTunnelOn, 'Creates a temporary internet link to this server. The link changes every time it is turned on.')

# ---------- refresh
$script:busy = $false
function Set-State([string]$text, $color, [string]$detail) {
    $lblState.Text = $text; $dot.Tag = $color; $dot.Invalidate(); $lblDetail.Text = $detail
}
function Refresh-Status {
    if ($script:busy) { return }
    $svc = Get-Svc
    $h = Get-Health
    if (-not $svc) {
        if ($h) { Set-State 'Running (not as a service)' $Amber "Server v$($h.version) is running from a window. Run the latest FuelTrack-Upgrade file once to install it as a service." }
        else { Set-State 'Not installed' $Red 'Run the latest FuelTrack-Upgrade file once on this PC to install the server.' }
        $btnStart.Enabled = $false; $btnStop.Enabled = $false; $btnRestart.Enabled = $false
    } elseif ($svc.Status -eq 'Running' -and $h) {
        $ver = ''; if (Test-Path (Join-Path $Root 'version.txt')) { $ver = (Get-Content (Join-Path $Root 'version.txt') | Select-Object -First 1) }
        Set-State 'Running' $Green ("Server v$($h.version)  -  http://localhost:$Port  -  starts by itself with Windows")
        $btnStart.Enabled = $false; $btnStop.Enabled = $true; $btnRestart.Enabled = $true
    } elseif ($svc.Status -eq 'Running') {
        Set-State 'Starting...' $Amber 'The service is running but the server is not answering yet.'
        $btnStart.Enabled = $false; $btnStop.Enabled = $true; $btnRestart.Enabled = $true
    } else {
        Set-State 'Stopped' $Red 'Staff phones and the dashboard cannot connect until you press Start.'
        $btnStart.Enabled = $true; $btnStop.Enabled = $false; $btnRestart.Enabled = $true
    }
    $btnDash.Enabled = [bool]$h

    $perm = Get-PermSvc
    $btnPerm.Visible = -not $perm
    if ($perm) {
        $url = "https://$PermHost"
        $lnkUrl.Text = $url
        if ($perm.Status -eq 'Running') {
            if (-not $h) { $lblTunnel.Text = 'On - waiting for the server'; $lblTunnel.ForeColor = $Amber }
            elseif (Test-PermOk) { $lblTunnel.Text = 'On - permanent address'; $lblTunnel.ForeColor = $Green }
            else { $lblTunnel.Text = 'Connecting...'; $lblTunnel.ForeColor = $Amber }
            $btnTunnelOn.Enabled = $false; $btnTunnelOff.Enabled = $true
        } else {
            $lblTunnel.Text = 'Off (permanent address is set up)'; $lblTunnel.ForeColor = $Ink2
            $btnTunnelOn.Enabled = $true; $btnTunnelOff.Enabled = $false
        }
        $btnCopy.Enabled = $true
        return
    }
    $tp = Get-TunnelProcess
    $other = Get-Process -Name cloudflared -ErrorAction SilentlyContinue | Where-Object { -not $tp -or $_.Id -ne $tp.Id }
    if ($tp) {
        $url = Get-TunnelUrl
        if ($url) { $lblTunnel.Text = 'On'; $lblTunnel.ForeColor = $Green; $lnkUrl.Text = $url; Set-Content -Path $TunnelUrlF -Value $url }
        else { $lblTunnel.Text = 'Connecting...'; $lblTunnel.ForeColor = $Amber; $lnkUrl.Text = '' }
        $btnTunnelOn.Enabled = $false; $btnTunnelOff.Enabled = $true; $btnCopy.Enabled = [bool]$url
    } elseif ($other) {
        $lblTunnel.Text = 'On (started from another window)'; $lblTunnel.ForeColor = $Amber; $lnkUrl.Text = 'The link is shown in that cloudflared window.'
        $btnTunnelOn.Enabled = $false; $btnTunnelOff.Enabled = $true; $btnCopy.Enabled = $false
    } else {
        $lblTunnel.Text = 'Off'; $lblTunnel.ForeColor = $Ink2; $lnkUrl.Text = 'Phones can only connect on the office Wi-Fi.'
        $btnTunnelOn.Enabled = $true; $btnTunnelOff.Enabled = $false; $btnCopy.Enabled = $false
    }
}
function Busy([string]$text) { $script:busy = $true; Set-State $text $Amber ''; $form.Cursor = [System.Windows.Forms.Cursors]::WaitCursor; foreach ($b in @($btnStart, $btnStop, $btnRestart)) { $b.Enabled = $false }; Wait-Ui 50 }
function Done { $script:busy = $false; $form.Cursor = [System.Windows.Forms.Cursors]::Default; Refresh-Status }
function Fail([string]$msg) { [System.Windows.Forms.MessageBox]::Show($form, $msg, 'FuelTrack', 'OK', 'Warning') | Out-Null }

# ---------- actions
$btnStart.Add_Click({
    Busy 'Starting...'
    try { Start-Service -Name $ServiceName -ErrorAction Stop; if (-not (Wait-Healthy 60)) { Fail "The service started but the server did not answer within 60 seconds. Check the Logs folder." } }
    catch { Fail "Could not start: $($_.Exception.Message)" }
    Done
})
$btnStop.Add_Click({
    $r = [System.Windows.Forms.MessageBox]::Show($form, "Stop the FuelTrack server?`n`nStaff phones will keep their trips and send them when it is started again.", 'FuelTrack', 'YesNo', 'Question')
    if ($r -ne 'Yes') { return }
    Busy 'Stopping...'
    try { Stop-Service -Name $ServiceName -Force -ErrorAction Stop } catch { Fail "Could not stop: $($_.Exception.Message)" }
    Done
})
$btnRestart.Add_Click({
    Busy 'Restarting...'
    try { Restart-Service -Name $ServiceName -Force -ErrorAction Stop; if (-not (Wait-Healthy 60)) { Fail "The server did not answer within 60 seconds after restarting. Check the Logs folder." } }
    catch { Fail "Could not restart: $($_.Exception.Message)" }
    Done
})
$btnDash.Add_Click({ Start-Process "http://localhost:$Port/" })
$lnkUrl.Add_LinkClicked({ if ($lnkUrl.Text -like 'https://*') { Start-Process $lnkUrl.Text } })
$btnCopy.Add_Click({ if ($lnkUrl.Text -like 'https://*') { [System.Windows.Forms.Clipboard]::SetText($lnkUrl.Text); $btnCopy.Text = 'Copied'; Wait-Ui 1200; $btnCopy.Text = 'Copy link' } })
$btnLogs.Add_Click({ Start-Process explorer.exe $LogsDir })
$btnBackups.Add_Click({ $p = Join-Path $Root 'backups'; New-Item -ItemType Directory -Force -Path $p | Out-Null; Start-Process explorer.exe $p })

$btnTunnelOn.Add_Click({
    if (Get-PermSvc) {
        try { Start-Service -Name $PermSvcName -ErrorAction Stop } catch { Fail "Could not start remote access: $($_.Exception.Message)" }
        Wait-Ui 3000; Refresh-Status; return
    }
    $cf = Find-Cloudflared
    if (-not $cf) {
        $r = [System.Windows.Forms.MessageBox]::Show($form, "Remote access needs Cloudflare's small 'cloudflared' program (free). Download it now?", 'FuelTrack', 'YesNo', 'Question')
        if ($r -ne 'Yes') { return }
        $lblTunnel.Text = 'Downloading cloudflared...'; Wait-Ui 50
        try {
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe' -OutFile "$ToolsDir\cloudflared.exe"
            $cf = "$ToolsDir\cloudflared.exe"
        } catch { Fail "Download failed: $($_.Exception.Message)"; Refresh-Status; return }
    }
    Remove-Item $TunnelLog -ErrorAction SilentlyContinue
    $p = Start-Process -FilePath $cf -ArgumentList @('tunnel', '--no-autoupdate', '--url', "http://localhost:$Port") -WindowStyle Hidden -RedirectStandardError $TunnelLog -RedirectStandardOutput "$TunnelLog.out" -PassThru
    Set-Content -Path $TunnelPid -Value $p.Id
    $lblTunnel.Text = 'Connecting...'; $lblTunnel.ForeColor = $Amber
    $end = (Get-Date).AddSeconds(40)
    while ((Get-Date) -lt $end -and -not (Get-TunnelUrl)) { Wait-Ui 500 }
    $url = Get-TunnelUrl
    Refresh-Status
    if ($url) {
        [System.Windows.Forms.Clipboard]::SetText($url)
        [System.Windows.Forms.MessageBox]::Show($form, "Remote access is on.`n`n$url`n`nThe link is copied. Enter it as the server address in the FuelTrack app (Settings) when you are outside the office.`nIt stays on after you close this window, until the PC restarts or you press Turn off.", 'FuelTrack', 'OK', 'Information') | Out-Null
    } else { Fail 'Could not get a link from Cloudflare. Check the internet connection and try again.' }
})
$btnTunnelOff.Add_Click({
    if (Get-PermSvc) {
        $r = [System.Windows.Forms.MessageBox]::Show($form, "Turn off remote access?`n`nPhones outside the office will not be able to send trips until it is turned on again. (Office Wi-Fi keeps working.)", 'FuelTrack', 'YesNo', 'Question')
        if ($r -eq 'Yes') { try { Stop-Service -Name $PermSvcName -Force -ErrorAction Stop } catch { Fail "Could not stop: $($_.Exception.Message)" } }
        Refresh-Status; return
    }
    $tp = Get-TunnelProcess
    if ($tp) { Stop-Process -Id $tp.Id -Force -ErrorAction SilentlyContinue }
    else {
        $r = [System.Windows.Forms.MessageBox]::Show($form, 'Close the other cloudflared window too?', 'FuelTrack', 'YesNo', 'Question')
        if ($r -eq 'Yes') { Get-Process -Name cloudflared -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue }
    }
    Remove-Item $TunnelPid, $TunnelUrlF -ErrorAction SilentlyContinue
    Refresh-Status
})

$btnPerm.Add_Click({
    $msg = "This sets up the permanent address:`n`n    https://$PermHost`n`n" +
           "1. A browser opens the Cloudflare sign-in page.`n" +
           "2. Sign in, click 'tarahumdrive.com', then click 'Authorize'.`n" +
           "3. Come back to this window - it finishes by itself (about 1 minute).`n`n" +
           "After this, remote access starts by itself with Windows and the address never changes.`n`nContinue?"
    $r = [System.Windows.Forms.MessageBox]::Show($form, $msg, 'FuelTrack - permanent address', 'YesNo', 'Information')
    if ($r -ne 'Yes') { return }
    $timer.Stop(); $form.Cursor = [System.Windows.Forms.Cursors]::WaitCursor
    $btnPerm.Enabled = $false
    function Say([string]$t) { $lblTunnel.Text = $t; $lblTunnel.ForeColor = $Amber; Write-SetupLog "== $t"; Wait-Ui 50 }
    try {
        New-Item -ItemType Directory -Force -Path $CfDir | Out-Null
        Say 'Getting cloudflared...'
        $cf = Ensure-Cloudflared

        # 1. Sign in to Cloudflare (once): saves cert.pem in the user profile
        $cert = Join-Path $env:USERPROFILE '.cloudflared\cert.pem'
        if (-not (Test-Path $cert)) {
            Say 'Waiting for you to sign in to Cloudflare in the browser...'
            $lnkUrl.Text = 'If no browser opened, open https://dash.cloudflare.com and try again.'
            $loginLog = Join-Path $LogsDir 'cloudflare-login.log'
            Remove-Item $loginLog, "$loginLog.out" -ErrorAction SilentlyContinue
            $lp = Start-Process -FilePath $cf -ArgumentList @('tunnel', 'login') -WindowStyle Hidden -RedirectStandardError $loginLog -RedirectStandardOutput "$loginLog.out" -PassThru
            $end = (Get-Date).AddMinutes(10); $shown = $false
            while (-not $lp.HasExited -and (Get-Date) -lt $end -and -not (Test-Path $cert)) {
                if (-not $shown -and (Test-Path $loginLog)) {
                    $m = [regex]::Match((Read-Shared $loginLog), 'https://dash\.cloudflare\.com/argotunnel\S+')
                    if ($m.Success) { $lnkUrl.Text = $m.Value; $shown = $true; Say 'Sign in to Cloudflare in the browser (or click the link below)...' }
                }
                Wait-Ui 500
            }
            Wait-Ui 2000
            if (-not $lp.HasExited) { try { $lp.Kill() } catch { } }
            if (-not (Test-Path $cert)) { throw "Cloudflare sign-in was not completed. Press the button again and click 'Authorize' in the browser." }
        }
        Copy-Item $cert (Join-Path $CfDir 'cert.pem') -Force

        # 2. Tunnel (create once, re-use afterwards)
        Say 'Creating the tunnel...'
        function Find-Tunnel {
            $l = Invoke-Cf $cf @('tunnel', '--origincert', (Join-Path $CfDir 'cert.pem'), 'list', '--output', 'json') 90
            if ($l.Code -ne 0 -or -not $l.Out.Trim()) { return $null }
            return @($l.Out | ConvertFrom-Json) | Where-Object { $_.name -eq $PermName } | Select-Object -First 1
        }
        $t = Find-Tunnel
        if (-not $t) {
            $c = Invoke-Cf $cf @('tunnel', '--origincert', (Join-Path $CfDir 'cert.pem'), 'create', $PermName) 90
            if ($c.Code -ne 0) { throw "Cloudflare could not create the tunnel: $($c.Err.Trim())" }
            $t = Find-Tunnel
        }
        if (-not $t) { throw 'The tunnel was created but could not be found. Press the button again.' }
        $id = $t.id
        $cred = Join-Path $CfDir "$id.json"
        $profileCred = Join-Path $env:USERPROFILE ".cloudflared\$id.json"
        if (Test-Path $profileCred) { Copy-Item $profileCred $cred -Force }
        if (-not (Test-Path $cred)) {
            $tk = Invoke-Cf $cf @('tunnel', '--origincert', (Join-Path $CfDir 'cert.pem'), 'token', '--cred-file', $cred, $PermName) 90
            if (-not (Test-Path $cred)) { throw "Could not get the tunnel key from Cloudflare: $($tk.Err.Trim())" }
        }

        # 3. Address tarahumdrive.com (+ www) -> this tunnel
        Say "Pointing $PermHost to this server..."
        $d = Invoke-Cf $cf @('tunnel', '--origincert', (Join-Path $CfDir 'cert.pem'), 'route', 'dns', '--overwrite-dns', $PermName, $PermHost) 90
        if ($d.Code -ne 0) { throw "Cloudflare could not set the address: $($d.Err.Trim())" }
        $dw = Invoke-Cf $cf @('tunnel', '--origincert', (Join-Path $CfDir 'cert.pem'), 'route', 'dns', '--overwrite-dns', $PermName, $PermHostWww) 90
        if ($dw.Code -ne 0) { Write-SetupLog "www address not set (not needed): $($dw.Err.Trim())" }

        # 4. Settings file
        $cfg = Join-Path $CfDir 'config.yml'
        $yaml = @(
            "tunnel: $id",
            "credentials-file: '$cred'",
            "logfile: '$(Join-Path $LogsDir 'remote-access-permanent.log')'",
            'ingress:',
            "  - hostname: $PermHost",
            "    service: http://127.0.0.1:$Port",
            "  - hostname: $PermHostWww",
            "    service: http://127.0.0.1:$Port",
            '  - service: http_status:404'
        ) -join "`r`n"
        [IO.File]::WriteAllText($cfg, $yaml, (New-Object Text.UTF8Encoding($false)))

        # 5. Windows service (starts with Windows, restarts if it stops)
        Say 'Installing remote access as a Windows service...'
        $old = Get-PermSvc
        if ($old) { Stop-Service $PermSvcName -Force -ErrorAction SilentlyContinue; & sc.exe delete $PermSvcName | Out-Null; Wait-Ui 1500 }
        $bin = "`"$cf`" tunnel --no-autoupdate --config `"$cfg`" run"
        New-Service -Name $PermSvcName -DisplayName 'FuelTrack Remote Access' -BinaryPathName $bin -StartupType Automatic -Description "Permanent internet address https://$PermHost for FuelTrack (Cloudflare tunnel)" | Out-Null
        & sc.exe failure $PermSvcName reset= 86400 actions= restart/5000/restart/10000/restart/60000 | Out-Null

        # the temporary link is no longer needed
        $tp = Get-TunnelProcess; if ($tp) { Stop-Process -Id $tp.Id -Force -ErrorAction SilentlyContinue }
        Remove-Item $TunnelPid, $TunnelUrlF -ErrorAction SilentlyContinue
        Start-Service $PermSvcName

        # 6. Check it from the internet
        Say "Checking https://$PermHost ..."
        $ok = $false; $end = (Get-Date).AddSeconds(120)
        while ((Get-Date) -lt $end -and -not $ok) { $ok = Test-Url "https://$PermHost/api/health" 4000; if (-not $ok) { Wait-Ui 3000 } }
        $form.Cursor = [System.Windows.Forms.Cursors]::Default
        if ($ok) {
            [System.Windows.Forms.Clipboard]::SetText("https://$PermHost")
            [System.Windows.Forms.MessageBox]::Show($form, "Done! FuelTrack can now be reached from anywhere at:`n`n    https://$PermHost`n`nIt starts by itself with Windows and never changes.`nThe FuelTrack app uses this address automatically.", 'FuelTrack', 'OK', 'Information') | Out-Null
        } else {
            [System.Windows.Forms.MessageBox]::Show($form, "Everything is set up. The new address can take a few minutes to work the first time.`n`nTry https://$PermHost in a browser in 5 minutes.", 'FuelTrack', 'OK', 'Information') | Out-Null
        }
    } catch {
        Write-SetupLog "ERROR $($_.Exception.Message)"
        $form.Cursor = [System.Windows.Forms.Cursors]::Default
        Fail ("Setup did not finish: " + $_.Exception.Message + "`n`nDetails are in logs\remote-access-setup.log")
    }
    $btnPerm.Enabled = $true
    $timer.Start(); Refresh-Status
})

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 4000
$timer.Add_Tick({ Refresh-Status })
$form.Add_Shown({ Refresh-Status; $timer.Start() })
[void]$form.ShowDialog()
$timer.Stop()
