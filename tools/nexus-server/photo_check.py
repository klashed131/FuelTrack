# Used by the Nexus Server setup after moving BMS: every saved handover photo must open from the new folder. Prints "<photos> <not found>".
import sys, sqlite3, pathlib
bms = pathlib.Path(sys.argv[1]); sys.path.insert(0, str(bms))
import bms_stock
bms_stock.PHOTO_DIR = bms / 'server_data' / 'Beneficiary_Photos'
c = sqlite3.connect(str(bms / 'server_data' / 'tarahum.db'))
rows = c.execute('SELECT path FROM bms_handover_photos').fetchall() if c.execute("SELECT 1 FROM sqlite_master WHERE name='bms_handover_photos'").fetchone() else []
bad = [r[0] for r in rows if not (bms_stock.here(r[0]) or pathlib.Path('')).is_file() or str(bms_stock.here(r[0])).lower().find(str(bms).lower()) != 0]
print(len(rows), len(bad))
