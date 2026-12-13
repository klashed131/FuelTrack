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
        $m = Select-String -Path $TunnelLog -Pattern 'https://[a-z0-9-]+\.trycloudflare\.com' -AllMatches -ErrorAction SilentlyContinue | Select-Object -Last 1
        if ($m) { return $m.Matches[-1].Value }
    }
    return $null
}

# ---------- window
$form = New-Object System.Windows.Forms.Form
$form.Text = 'FuelTrack Server Control'
$form.ClientSize = New-Object System.Drawing.Size(560, 640)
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
$card2 = New-Card 392 176
New-Label $card2 'REMOTE ACCESS (use the app / dashboard outside the office)' 20 16 480 18 8.5 ([System.Drawing.FontStyle]::Bold) $Ink2 | Out-Null
$lblTunnel = New-Label $card2 'Off' 20 40 480 26 12.5 ([System.Drawing.FontStyle]::Bold)
$lnkUrl = New-Object System.Windows.Forms.LinkLabel
$lnkUrl.SetBounds(20, 70, 480, 22); $lnkUrl.Font = New-Object System.Drawing.Font($FontUI, 10); $lnkUrl.LinkColor = $Blue; $lnkUrl.Text = ''
$card2.Controls.Add($lnkUrl)
$btnTunnelOn  = New-Btn $card2 'Turn on'   20  112 150 44 $Navy2
$btnTunnelOff = New-Btn $card2 'Turn off'  185 112 150 44 (C '#E5E9F2') $Ink
$btnCopy      = New-Btn $card2 'Copy link' 350 112 150 44 $Gold $Navy

# --- footer
$btnLogs    = New-Btn $form 'Logs'    20  584 100 32 (C '#E5E9F2') $Ink
$btnBackups = New-Btn $form 'Backups' 128 584 100 32 (C '#E5E9F2') $Ink
$foot = New-Label $form ([char]0x00A9 + ' 2026 Faraz Moula. All rights reserved.') 240 590 300 22 8.5 ([System.Drawing.FontStyle]::Regular) $Ink2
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
    $tp = Get-TunnelProcess
    if ($tp) { Stop-Process -Id $tp.Id -Force -ErrorAction SilentlyContinue }
    else {
        $r = [System.Windows.Forms.MessageBox]::Show($form, 'Close the other cloudflared window too?', 'FuelTrack', 'YesNo', 'Question')
        if ($r -eq 'Yes') { Get-Process -Name cloudflared -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue }
    }
    Remove-Item $TunnelPid, $TunnelUrlF -ErrorAction SilentlyContinue
    Refresh-Status
})

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 4000
$timer.Add_Tick({ Refresh-Status })
$form.Add_Shown({ Refresh-Status; $timer.Start() })
[void]$form.ShowDialog()
$timer.Stop()
