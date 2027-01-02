# Tarahum Nexus Server setup: after BMS is copied to its new folder, nothing may still point to the old folder.
#   python path_fix.py <new BMS folder> <old BMS folder> fix     -> rewrites the old folder address to the new one (copy only)
#   python path_fix.py <new BMS folder> <old BMS folder> check   -> counts what still points to the old folder
# It looks at EVERY text value in EVERY table of the BMS database, and at the BMS settings files (json, txt, cfg, ini) outside
# the backup folders. Backups and the old folder itself are never changed. Prints one JSON line.
import json, re, sqlite3, sys
from pathlib import Path

new, old, mode = sys.argv[1].rstrip('\\/'), sys.argv[2].rstrip('\\/'), sys.argv[3]
NEW = Path(new)
# the old folder written three ways: C:\x\y   C:/x/y   C:\\x\\y (inside json) - each becomes the new folder written the same way.
# It must be followed by \ / " ' or the end, so "Tarahum_Donation_OLD_COPY" is never touched.
forms = [(old.replace('\\', '\\\\'), new.replace('\\', '\\\\')), (old, new), (old.replace('\\', '/'), new.replace('\\', '/'))]
pairs = [(re.compile(re.escape(o) + r'(?=[\\/"\']|$)', re.I), n) for o, n in forms]
olds = {o for o, _ in forms}

def swap(text):
    n = 0
    for p, rep in pairs:
        text, k = p.subn(lambda m: rep, text); n += k
    return text, n

out = {'mode': mode, 'db': {}, 'files': {}, 'left': 0}
db = NEW / 'server_data' / 'tarahum.db'
c = sqlite3.connect(str(db)); c.row_factory = sqlite3.Row
try:
    for (t,) in c.execute("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'").fetchall():
        cols = [r[1] for r in c.execute(f'PRAGMA table_info("{t}")') if (r[2] or '').upper() in ('', 'TEXT') or 'CHAR' in (r[2] or '').upper() or 'CLOB' in (r[2] or '').upper()]
        for col in cols:
            like = ' OR '.join(f'instr(lower(CAST("{col}" AS TEXT)), ?)>0' for _ in olds)
            rows = c.execute(f'SELECT rowid AS _r, "{col}" AS v FROM "{t}" WHERE {like}', [o.lower() for o in olds]).fetchall()
            if not rows: continue
            changed = 0
            for r in rows:
                if not isinstance(r['v'], str): continue
                v, k = swap(r['v'])
                if k and mode == 'fix':
                    c.execute(f'UPDATE "{t}" SET "{col}"=? WHERE rowid=?', (v, r['_r'])); changed += 1
                elif k: changed += 1
            if changed: out['db'][f'{t}.{col}'] = changed
    if mode == 'fix': c.commit()
finally:
    c.close()

skip = {'.venv', 'Backups', 'Verified_Backups', 'Upgrade_Backups', 'Donation_Records', 'Identity_Images', 'Beneficiary_Photos', 'Stock_Photos', '__pycache__', 'Deleted_Records'}
for f in NEW.rglob('*'):
    if not f.is_file() or f.suffix.lower() not in ('.json', '.txt', '.cfg', '.ini', '.conf') or any(part in skip for part in f.relative_to(NEW).parts): continue
    if f.stat().st_size > 5_000_000: continue
    try:
        raw = f.read_bytes(); bom = raw.startswith(b'\xef\xbb\xbf'); text = raw.decode('utf-8-sig')
    except Exception:
        continue
    new_text, k = swap(text)
    if k:
        out['files'][str(f.relative_to(NEW))] = k
        if mode == 'fix':
            f.write_bytes((b'\xef\xbb\xbf' if bom else b'') + new_text.encode('utf-8'))
out['left'] = 0 if mode == 'fix' else sum(out['db'].values()) + sum(out['files'].values())
print(json.dumps(out))
