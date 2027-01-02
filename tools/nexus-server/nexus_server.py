# Tarahum Nexus Server - watches and repairs everything on the Tarahum server computer.
# v1.0 (agreed with Faraz Moula, 2 Jan 2027). (c) Faraz Moula. All rights reserved.
#
# Runs on its own (Windows Task Scheduler, SYSTEM, at start-up), separately from Tarahum Logistics and Tarahum BMS, so it keeps
# watching when one of them is down. Every 30 seconds it checks each part; it repairs only what was agreed:
#   - restart a part that stopped or stopped answering (at most 3 times an hour per part)
#   - run an overdue backup (Logistics and BMS)
#   - clear old LOG and TEMP files when the disk is low (never records, databases or backups)
#   - last resort: restart the computer at night (03:00-04:00) if a part keeps failing for 30 minutes (at most once a day)
# It never touches anything while an upgrade is running or while a part was stopped on purpose.
# What it sees goes to state\status.json (the Nexus Server monitor), events.jsonl (timeline) and history.jsonl (charts);
# problems and fixes are sent to Tarahum Logistics, which shows them in the Nexus bell, as a red banner and on the phone.
import ctypes, json, os, re, socket, ssl, subprocess, sys, time, urllib.request, urllib.error
from datetime import datetime, timedelta
from pathlib import Path

HOME = Path(os.environ.get('TARAHUM_NEXUS_HOME', r'C:\TarahumNexus\Server'))
STATE = HOME / 'state'
CFG_FILE = HOME / 'config.json'
VERSION = '1.1'
WIN = os.name == 'nt'
NOWIN = 0x08000000 if WIN else 0   # CREATE_NO_WINDOW
OPEN = urllib.request.build_opener(urllib.request.ProxyHandler({}))

DEFAULT = {
    'logistics_url': 'http://127.0.0.1:5080', 'logistics_service': 'FuelTrack Server',
    'bms_url': 'http://127.0.0.1:8765', 'bms_task': 'Tarahum BMS AutoStart', 'bms_dir': r'C:\TarahumNexus\BMS',
    'tunnel_service': 'FuelTrackRemoteAccess', 'site': 'https://tarahum-nexus.com', 'https_task': 'Tarahum BMS Local HTTPS',
    'sql_service': '', 'logistics_backup_dir': r'C:\FuelTrack\backups\daily', 'logistics_logs': [r'C:\FuelTrack\logs'],
    'allow': {'restart': True, 'backup': True, 'disk': True, 'night_restart': True},
    'check_seconds': 30, 'summary_hour': 8,
}


def now():
    return datetime.now()


def cfg():
    c = json.loads(json.dumps(DEFAULT))
    try:
        c.update(json.loads(CFG_FILE.read_text(encoding='utf-8-sig')))
    except Exception:
        pass
    return c


def run(args, timeout=30):
    """A Windows command; (exit code, text). Never raises."""
    try:
        p = subprocess.run(args, capture_output=True, text=True, timeout=timeout, creationflags=NOWIN)
        return p.returncode, (p.stdout or '') + (p.stderr or '')
    except Exception as e:
        return 99, str(e)


def ps(script, timeout=40):
    return run(['powershell.exe', '-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', script], timeout)


def http(url, timeout=8, data=None, headers=None):
    """(status or 0, milliseconds, body)."""
    t = time.monotonic()
    try:
        req = urllib.request.Request(url, data=data, headers=headers or {'User-Agent': 'TarahumNexusServer/' + VERSION})
        if url.startswith('http://'):
            r = OPEN.open(req, timeout=timeout)
        else:
            ctx = ssl._create_unverified_context() if '://127.' in url or '://localhost' in url else ssl.create_default_context()
            r = urllib.request.urlopen(req, timeout=timeout, context=ctx)
        with r:
            return r.status, int((time.monotonic() - t) * 1000), r.read(200000)
    except urllib.error.HTTPError as e:
        return e.code, int((time.monotonic() - t) * 1000), b''
    except Exception:
        return 0, int((time.monotonic() - t) * 1000), b''


def https_addresses():
    """v1.1: the tablet HTTPS (Caddy) listens on the office address written in its own settings (bind), not on 127.0.0.1."""
    out = []
    try:
        st = json.loads((Path(os.environ.get('ProgramData', r'C:\ProgramData')) / 'Tarahum_BMS_HTTPS' / 'state.json').read_text(encoding='utf-8-sig'))
        if st.get('IP'): out.append(str(st['IP']))
    except Exception:
        pass
    try:
        out += [a for a in socket.gethostbyname_ex(socket.gethostname())[2] if not a.startswith('169.254.')]
    except Exception:
        pass
    out.append('127.0.0.1')
    return list(dict.fromkeys(out))


def https_up():
    return any(tcp(a, 443) for a in https_addresses())


def tcp(host, port, timeout=2):
    try:
        with socket.create_connection((host, port), timeout=timeout):
            return True
    except Exception:
        return False


# ------------------------------------------------------------------ Windows facts
def service(name):
    """('running' | 'stopped' | 'missing' | other, pid)."""
    if not name:
        return 'missing', 0
    code, out = run(['sc.exe', 'queryex', name], 15)
    if code != 0 and 'does not exist' in out.lower() or '1060' in out:
        return 'missing', 0
    st = re.search(r'STATE\s*:\s*\d+\s+(\w+)', out)
    pid = re.search(r'PID\s*:\s*(\d+)', out)
    return (st.group(1).lower() if st else 'unknown'), int(pid.group(1)) if pid else 0


def task_state(name):
    code, out = ps(f"$t=Get-ScheduledTask -TaskName '{name}' -ErrorAction SilentlyContinue; if($t){{$t.State}}else{{'missing'}}", 30)
    return out.strip().splitlines()[-1].strip().lower() if out.strip() else 'unknown'


def listeners(port):
    """PIDs listening on a port."""
    code, out = run(['netstat.exe', '-ano', '-p', 'TCP'], 15)
    pids = set()
    for line in out.splitlines():
        m = re.search(r'\s[\d.]+:(\d+)\s+[\d.]+:0\s+LISTENING\s+(\d+)', line)
        if m and int(m.group(1)) == port:
            pids.add(int(m.group(2)))
    return sorted(pids)


def mem_mb(pid):
    if not pid:
        return None
    code, out = run(['tasklist.exe', '/FI', f'PID eq {pid}', '/FO', 'CSV', '/NH'], 15)
    m = re.search(r'"([\d.,\s]+)\s*K"', out)
    return round(int(re.sub(r'\D', '', m.group(1))) / 1024) if m else None


class _MEM(ctypes.Structure):
    _fields_ = [('dwLength', ctypes.c_ulong), ('dwMemoryLoad', ctypes.c_ulong), ('ullTotalPhys', ctypes.c_ulonglong), ('ullAvailPhys', ctypes.c_ulonglong),
                ('ullTotalPageFile', ctypes.c_ulonglong), ('ullAvailPageFile', ctypes.c_ulonglong), ('ullTotalVirtual', ctypes.c_ulonglong),
                ('ullAvailVirtual', ctypes.c_ulonglong), ('ullAvailExtendedVirtual', ctypes.c_ulonglong)]


_cpu_prev = None


def system():
    global _cpu_prev
    out = {'disk_free_gb': None, 'disk_total_gb': None, 'mem_used_gb': None, 'mem_total_gb': None, 'cpu': None, 'uptime_h': None}
    try:
        import shutil
        d = shutil.disk_usage('C:\\' if WIN else '/')
        out['disk_free_gb'], out['disk_total_gb'] = round(d.free / 1e9, 1), round(d.total / 1e9, 1)
    except Exception:
        pass
    if WIN:
        try:
            m = _MEM(); m.dwLength = ctypes.sizeof(_MEM); ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(m))
            out['mem_total_gb'] = round(m.ullTotalPhys / 1e9, 1); out['mem_used_gb'] = round((m.ullTotalPhys - m.ullAvailPhys) / 1e9, 1)
            ft = [ctypes.c_ulonglong() for _ in range(3)]
            ctypes.windll.kernel32.GetSystemTimes(*[ctypes.byref(x) for x in ft])
            idle, kern, user = (x.value for x in ft)
            if _cpu_prev:
                di, dk, du = idle - _cpu_prev[0], kern - _cpu_prev[1], user - _cpu_prev[2]
                out['cpu'] = round(100 * (1 - di / max(1, dk + du)))
            _cpu_prev = (idle, kern, user)
            out['uptime_h'] = round(ctypes.windll.kernel32.GetTickCount64() / 3.6e6, 1)
        except Exception:
            pass
    return out


def newest(folder, pattern='*'):
    try:
        files = [f for f in Path(folder).glob(pattern) if f.is_file()]
        return max((f.stat().st_mtime for f in files), default=None)
    except Exception:
        return None


def upgrading():
    """An upgrade or an install is running - nothing is repaired meanwhile (the upgrade stops and starts parts itself)."""
    if (HOME / 'pause').exists():
        try:
            until = datetime.fromisoformat((HOME / 'pause').read_text().strip())
            if until > now():
                return 'paused from the Nexus Server monitor'
            (HOME / 'pause').unlink()
        except Exception:
            return 'paused'
    code, out = ps("Get-CimInstance Win32_Process -Filter \"Name='cmd.exe' or Name='powershell.exe' or Name='python.exe' or Name='pythonw.exe'\" | ForEach-Object { $_.CommandLine }", 40)
    if re.search(r'(Upgrade|Go[_\- ]Back|bms_quick_install|Setup_Nexus_Server|Tarahum_Nexus_Server_Setup|Configure_AutoStart|Manage_HTTPS)', out, re.I):
        return 'an upgrade is running'
    return None


# ------------------------------------------------------------------ memory of what happened
class Memo:
    def __init__(self):
        STATE.mkdir(parents=True, exist_ok=True)
        self.path = STATE / 'memo.json'
        try:
            self.d = json.loads(self.path.read_text())
        except Exception:
            self.d = {}
        self.d.setdefault('fails', {}); self.d.setdefault('restarts', {}); self.d.setdefault('since', {})
        self.d.setdefault('outbox', []); self.d.setdefault('fixes_week', [])

    def save(self):
        tmp = self.path.with_suffix('.tmp'); tmp.write_text(json.dumps(self.d)); os.replace(tmp, self.path)


def event(memo, level, part, title, text='', fixed=None):
    """One line on the timeline, and (for problems and fixes) a message for the Nexus bell / phone / red banner."""
    e = {'at': now().isoformat(timespec='seconds'), 'level': level, 'part': part, 'title': title, 'text': text, 'fixed': fixed}
    try:
        with open(STATE / 'events.jsonl', 'a', encoding='utf-8') as f:
            f.write(json.dumps(e, ensure_ascii=False) + '\n')
    except Exception:
        pass
    if level in ('problem', 'fixed', 'failed', 'summary', 'ok'):
        memo.d['outbox'].append(e)
        memo.d['outbox'] = memo.d['outbox'][-200:]
    if fixed:
        memo.d['fixes_week'].append(e['at'])


def send_outbox(c, memo):
    """Messages go to Tarahum Logistics (bell, push, red banner). Kept and sent later if Logistics is down."""
    if not memo.d['outbox']:
        return
    try:
        key = (HOME / 'key.txt').read_text().strip()
    except Exception:
        return
    left = []
    for e in memo.d['outbox']:
        body = json.dumps({**e, 'key': key}).encode()
        code, _, _ = http(c['logistics_url'] + '/api/nexus-server/event', 10, body, {'Content-Type': 'application/json', 'User-Agent': 'TarahumNexusServer'})
        if code != 200:
            left.append(e)
    memo.d['outbox'] = left[-200:]


def trim_jsonl(path, days):
    try:
        cut = (now() - timedelta(days=days)).isoformat()
        lines = [l for l in path.read_text(encoding='utf-8').splitlines() if l[8:9] == '-' and json.loads(l).get('at', '') >= cut]
        path.write_text('\n'.join(lines) + ('\n' if lines else ''), encoding='utf-8')
    except Exception:
        pass


# ------------------------------------------------------------------ checks
def check_all(c, memo, full):
    parts = {}
    # Tarahum Logistics
    st, pid = service(c['logistics_service'])
    code, ms, _ = http(c['logistics_url'] + '/api/health', 20)
    parts['logistics'] = {'name': 'Tarahum Logistics', 'service': st, 'ok': code == 200, 'ms': ms if code == 200 else None, 'mem_mb': mem_mb(pid)}
    # Tarahum BMS
    code, ms, body = http(c['bms_url'] + '/api/server/health', 20)   # BMS's own health answer (no sign-in needed)
    try:
        h = json.loads(body or b'{}'); code = 200 if code == 200 and h.get('application') == 'tarahum-bms' and not h.get('stopping') else (code or 0) and 503
    except Exception:
        code = 503 if code else 0
    bpid = (listeners(int(c['bms_url'].rsplit(':', 1)[1])) or [0])[0]
    parts['bms'] = {'name': 'Tarahum BMS', 'ok': code == 200, 'ms': ms if code == 200 else None, 'mem_mb': mem_mb(bpid),
                    'stopped_on_purpose': (Path(c['bms_dir']) / 'server_data' / 'server_stop_requested').exists(),
                    'listeners': len(listeners(int(c['bms_url'].rsplit(':', 1)[1])))}
    # Database (SQL Server used by Logistics)
    sql = c.get('sql_service') or ''
    if not sql:
        code, out = run(['sc.exe', 'query', 'state=', 'all'], 20)
        names = re.findall(r'SERVICE_NAME:\s*(MSSQL\$?\S*)', out)
        sql = next((n for n in names if 'SQLEXPRESS' in n.upper()), names[0] if names else '')
        c['sql_service'] = sql
    sst, spid = service(sql)
    parts['sql'] = {'name': 'Database (SQL Server)', 'service': sst, 'ok': sst == 'running', 'mem_mb': mem_mb(spid)}
    # BMS size
    try:
        parts['bms']['db_mb'] = round((Path(c['bms_dir']) / 'server_data' / 'tarahum.db').stat().st_size / 1e6, 1)
    except Exception:
        pass
    # Website from outside (Cloudflare tunnel) - every 2 minutes
    tst, tpid = service(c['tunnel_service'])
    prev = memo.d.get('site', {})
    if full or not prev:
        code, ms, _ = http(c['site'].rstrip('/') + '/api/health', 15)
        net = code == 200 or http('https://www.cloudflare.com/cdn-cgi/trace', 8)[0] == 200
        prev = {'ok': code == 200, 'ms': ms if code == 200 else None, 'internet': net}
        memo.d['site'] = prev
    parts['website'] = {'name': 'Website (tarahum-nexus.com)', 'service': tst, 'ok': prev.get('ok', False) and tst == 'running',
                        'ms': prev.get('ms'), 'internet': prev.get('internet', True), 'mem_mb': mem_mb(tpid)}
    # Tablet HTTPS (BMS camera pages)
    parts['https'] = {'name': 'Tablet HTTPS (BMS)', 'ok': https_up(), 'task': None}
    # Backups
    lb = newest(c['logistics_backup_dir'], 'FuelTrack-*.bak')
    bb = newest(Path(c['bms_dir']) / 'server_data' / 'Backups', 'Database_*.db')
    age = lambda t: round((time.time() - t) / 3600, 1) if t else None
    parts['backup'] = {'name': 'Backups', 'logistics_h': age(lb), 'bms_h': age(bb),
                       'ok': (age(lb) is not None and age(lb) < 30) and (age(bb) is not None and age(bb) < 30)}
    return parts


# ------------------------------------------------------------------ repairs
def can_restart(memo, part):
    hour_ago = time.time() - 3600
    memo.d['restarts'][part] = [t for t in memo.d['restarts'].get(part, []) if t > hour_ago]
    return len(memo.d['restarts'][part]) < 3


def restart(c, memo, part, parts):
    memo.d['restarts'].setdefault(part, []).append(time.time())
    if part == 'logistics':
        st = parts['logistics'].get('service')
        code, out = ps(f"Restart-Service -Name '{c['logistics_service']}' -Force" if st == 'running' else f"Start-Service -Name '{c['logistics_service']}'", 120)
        ok = wait(lambda: http(c['logistics_url'] + '/api/health', 10)[0] == 200, 150)
    elif part == 'bms':
        # BMS's own start task runs it and starts it again when it stops; a BMS that runs but does not answer is ended,
        # so that task brings it back clean.
        pids = listeners(int(c['bms_url'].rsplit(':', 1)[1]))
        if pids:
            for p in pids:
                if p > 4:
                    run(['taskkill.exe', '/PID', str(p), '/T', '/F'], 30)
            time.sleep(8)
        if task_state(c['bms_task']) != 'running':
            ps(f"Start-ScheduledTask -TaskName '{c['bms_task']}'", 40)
        ok = wait(lambda: b'tarahum-bms' in http(c['bms_url'] + '/api/server/health', 10)[2], 150)
    elif part == 'sql':
        ps(f"Start-Service -Name '{c['sql_service']}'", 120)
        ok = wait(lambda: service(c['sql_service'])[0] == 'running', 90)
    elif part == 'website':
        ps(f"Restart-Service -Name '{c['tunnel_service']}' -Force" if service(c['tunnel_service'])[0] == 'running' else f"Start-Service -Name '{c['tunnel_service']}'", 90)
        ok = wait(lambda: http(c['site'].rstrip('/') + '/api/health', 15)[0] == 200, 120)
        memo.d['site'] = {}
    elif part == 'https':
        ps(f"Start-ScheduledTask -TaskName '{c['https_task']}'", 40)
        ok = wait(https_up, 60)
    else:
        ok = False
    return ok


def wait(test, seconds):
    end = time.time() + seconds
    while time.time() < end:
        try:
            if test():
                return True
        except Exception:
            pass
        time.sleep(5)
    return False


def clear_disk(c):
    """Only old log and temp files (14+ days). Never databases, records or backups."""
    cut = time.time() - 14 * 86400; freed = 0
    folders = list(c.get('logistics_logs') or []) + [str(Path(c['bms_dir']) / 'AutoStart' / 'Logs'), str(Path(c['bms_dir']) / 'server_data' / 'AutoStart_Logs'),
                                                      str(HOME / 'logs'), os.path.join(os.environ.get('ProgramData', r'C:\ProgramData'), 'Tarahum_BMS_HTTPS', 'logs')]
    for folder in folders:
        for f in Path(folder).glob('**/*') if Path(folder).is_dir() else []:
            try:
                if f.is_file() and f.suffix.lower() in ('.log', '.txt', '.tmp', '.json') and f.stat().st_mtime < cut:
                    freed += f.stat().st_size; f.unlink()
            except Exception:
                pass
    tmp = Path(os.environ.get('SystemRoot', r'C:\Windows')) / 'Temp'
    for f in list(tmp.glob('TarahumBMS_Upgrade_*')) + list(tmp.glob('FuelTrack-Upgrade*')):
        try:
            if f.stat().st_mtime < time.time() - 2 * 86400:
                if f.is_dir():
                    import shutil; shutil.rmtree(f, ignore_errors=True)
                else:
                    freed += f.stat().st_size; f.unlink()
        except Exception:
            pass
    return round(freed / 1e6)


def backup_logistics(c):
    try:
        key = (HOME / 'key.txt').read_text().strip()
    except Exception:
        return False
    code, _, _ = http(c['logistics_url'] + '/api/nexus-server/backup-now', 600, json.dumps({'key': key}).encode(), {'Content-Type': 'application/json'})
    return code == 200


def backup_bms(c):
    # the same Python (and package folder) the BMS start task uses
    py = Path(c.get('bms_python') or (Path(c['bms_dir']) / '.venv' / 'Scripts' / 'python.exe'))
    if not py.exists():
        py = Path(sys.executable)
    env = dict(os.environ, TARAHUM_DATA_DIR=str(Path(c['bms_dir']) / 'server_data'), TARAHUM_NO_SERVER='1', PYTHONNOUSERSITE='1')
    if c.get('bms_pythonpath'):
        env['PYTHONPATH'] = c['bms_pythonpath']
    try:
        p = subprocess.run([str(py), '-B', '-c', 'import server;server.daily_database_backup()'], cwd=c['bms_dir'], env=env, capture_output=True, timeout=600, creationflags=NOWIN)
        return p.returncode == 0
    except Exception:
        return False


# ------------------------------------------------------------------ one round
LABEL = {'logistics': 'Tarahum Logistics', 'bms': 'Tarahum BMS', 'sql': 'The database (SQL Server)', 'website': 'The website tarahum-nexus.com', 'https': 'Tablet HTTPS (BMS)'}


def round_once(c, memo, full):
    parts = check_all(c, memo, full)
    reason = None
    for key in ('sql', 'logistics', 'bms', 'website', 'https'):   # the database first - Logistics needs it
        p = parts[key]
        if key == 'website' and not p.get('internet', True):
            p['note'] = 'no internet on this computer'
            continue
        if key == 'bms' and p.get('stopped_on_purpose'):
            p['note'] = 'stopped on purpose'
            continue
        fails = memo.d['fails'].get(key, 0)
        if p['ok']:
            if fails >= 2:
                event(memo, 'ok', key, f'{LABEL[key]} is working again')
            memo.d['fails'][key] = 0; memo.d['since'].pop(key, None)
            continue
        fails += 1; memo.d['fails'][key] = fails
        memo.d['since'].setdefault(key, time.time())
        if fails == 2:
            event(memo, 'problem', key, f'{LABEL[key]} is not answering', 'Found by the Nexus Server check.')
        # a part that is not running at all is started after 2 checks (about 1 minute) - nothing is ended;
        # a part that runs but answers slowly (busy with a big report or export) gets 6 checks (about 3 minutes) before a restart,
        # so nobody's work is cut off by a short busy moment
        need = 2
        if key == 'logistics' and p.get('service') == 'running' and tcp('127.0.0.1', int(c['logistics_url'].rsplit(':', 1)[1])):
            need = 6
        if key == 'bms' and p.get('listeners'):
            need = 6
        if fails >= need and c['allow'].get('restart'):
            reason = reason or upgrading()
            if reason:
                p['note'] = 'repair waits: ' + reason
                continue
            if not can_restart(memo, key):
                p['note'] = 'restarted 3 times this hour - waiting'
                continue
            t0 = time.time(); ok = restart(c, memo, key, parts)
            if ok:
                event(memo, 'fixed', key, f'{LABEL[key]} was restarted and works again', f'Back in {int(time.time() - t0)} s.', fixed=True)
                memo.d['fails'][key] = 0; memo.d['since'].pop(key, None); p['ok'] = True; p['note'] = 'fixed just now'
            else:
                event(memo, 'failed', key, f'{LABEL[key]} could not be restarted', 'The Nexus Server will try again. Please check the server computer.')
    # backups overdue (checked every 10 minutes, at most one try per 6 hours)
    if full and c['allow'].get('backup') and not upgrading():
        b = parts['backup']
        last = memo.d.get('backup_try', 0)
        if time.time() - last > 6 * 3600:
            did = []
            if b['logistics_h'] is None or b['logistics_h'] > 30:
                memo.d['backup_try'] = time.time(); did.append(('Logistics', backup_logistics(c)))
            if b['bms_h'] is None or b['bms_h'] > 30:
                memo.d['backup_try'] = time.time(); did.append(('BMS', backup_bms(c)))
            for name, ok in did:
                if ok:
                    event(memo, 'fixed', 'backup', f'{name} backup was overdue - made now', fixed=True)
                else:
                    event(memo, 'failed', 'backup', f'{name} backup is overdue and could not be made', 'Open Settings → Health & backups.')
    # disk low
    s = parts['_system'] = system()
    if full and c['allow'].get('disk') and s['disk_free_gb'] is not None and s['disk_total_gb']:
        low = s['disk_free_gb'] < 8 or s['disk_free_gb'] / s['disk_total_gb'] < 0.08
        if low and time.time() - memo.d.get('disk_try', 0) > 6 * 3600:
            memo.d['disk_try'] = time.time(); mb = clear_disk(c)
            event(memo, 'fixed' if mb else 'problem', 'disk', f'Disk space is low ({s["disk_free_gb"]} GB free)',
                  f'{mb} MB of old log files were cleared.' if mb else 'No old log files to clear - more space is needed.', fixed=bool(mb))
    # last resort: restart the computer at night
    if c['allow'].get('night_restart') and 3 <= now().hour < 4:
        # v1.1: only the core parts can restart the computer - never the tablet HTTPS or the website (an internet or network problem is not fixed by a restart)
        stuck = [k for k, t in memo.d['since'].items() if k in ('logistics', 'bms', 'sql') and time.time() - t > 1800]
        if stuck and time.time() - memo.d.get('reboot', 0) > 86400 and not upgrading():
            memo.d['reboot'] = time.time()
            event(memo, 'fixed', 'computer', 'The server computer is restarting (night, last resort)',
                  ', '.join(LABEL.get(k, k) for k in stuck) + ' kept failing for more than 30 minutes.', fixed=True)
            memo.save(); send_outbox(c, memo)
            run(['shutdown.exe', '/r', '/t', '120', '/c', 'Tarahum Nexus Server: restart to repair ' + ', '.join(stuck)], 20)
    return parts


def score(parts):
    keys = ['logistics', 'bms', 'sql', 'website', 'https', 'backup']
    w = {'logistics': 25, 'bms': 25, 'sql': 20, 'website': 15, 'https': 5, 'backup': 10}
    return round(sum(w[k] for k in keys if parts.get(k, {}).get('ok')))


def write_status(c, memo, parts, started):
    week = (now() - timedelta(days=7)).isoformat()
    memo.d['fixes_week'] = [t for t in memo.d['fixes_week'] if t >= week]
    status = {'version': VERSION, 'at': now().isoformat(timespec='seconds'), 'started': started, 'every': c['check_seconds'],
              'score': score(parts), 'fixes_week': len(memo.d['fixes_week']), 'system': parts.get('_system', {}),
              'parts': {k: v for k, v in parts.items() if not k.startswith('_')}, 'allow': c['allow'],
              'paused': (HOME / 'pause').read_text().strip() if (HOME / 'pause').exists() else None}
    tmp = STATE / 'status.tmp'; tmp.write_text(json.dumps(status, ensure_ascii=False), encoding='utf-8'); os.replace(tmp, STATE / 'status.json')
    return status


def daily_summary(c, memo, status):
    today = now().date().isoformat()
    if now().hour >= int(c.get('summary_hour', 8)) and memo.d.get('summary_day') != today:
        memo.d['summary_day'] = today
        p = status['parts']; s = status['system']
        down = [v['name'] for v in p.values() if not v.get('ok')]
        text = (f"Health {status['score']}%. " + ('All parts running. ' if not down else 'Needs attention: ' + ', '.join(down) + '. ')
                + f"{status['fixes_week']} fix(es) by itself in 7 days. Disk free {s.get('disk_free_gb')} GB. "
                + f"Backups: Logistics {p['backup'].get('logistics_h')} h ago, BMS {p['backup'].get('bms_h')} h ago.")
        event(memo, 'summary', 'summary', 'Nexus Server – daily health', text)


def main():
    started = now().isoformat(timespec='seconds')
    (HOME / 'logs').mkdir(parents=True, exist_ok=True); STATE.mkdir(parents=True, exist_ok=True)
    memo = Memo(); n = 0
    event(memo, 'info', 'server', 'Nexus Server started', f'Version {VERSION}')
    while True:
        c = cfg(); full = n % 4 == 0   # heavier checks every 2 minutes
        try:
            parts = round_once(c, memo, full)
            status = write_status(c, memo, parts, started)
            if n % 10 == 0:   # one point on the charts every 5 minutes
                with open(STATE / 'history.jsonl', 'a', encoding='utf-8') as f:
                    f.write(json.dumps({'at': status['at'], 'score': status['score'], 'cpu': status['system'].get('cpu'), 'mem': status['system'].get('mem_used_gb'),
                                        **{k + '_ms': v.get('ms') for k, v in status['parts'].items()}}) + '\n')
            daily_summary(c, memo, status)
            send_outbox(c, memo)
            if n % 720 == 0:
                trim_jsonl(STATE / 'history.jsonl', 8); trim_jsonl(STATE / 'events.jsonl', 60)
        except Exception as e:
            try:
                with open(HOME / 'logs' / ('nexus_' + now().strftime('%Y-%m-%d') + '.log'), 'a', encoding='utf-8') as f:
                    f.write(f'{now().isoformat()} {type(e).__name__}: {e}\n')
            except Exception:
                pass
        memo.save(); n += 1
        time.sleep(max(10, int(c.get('check_seconds', 30))))


if __name__ == '__main__':
    if '--once' in sys.argv:   # one round, printed (used by the setup check)
        c = cfg(); memo = Memo(); p = round_once(c, memo, True); print(json.dumps(write_status(c, memo, p, now().isoformat()), indent=1)); memo.save()
    else:
        main()
