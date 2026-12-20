import 'dart:convert';
import 'package:path/path.dart' as p;
import 'package:sqflite/sqflite.dart';

/// Everything is saved on the phone first, so the app works with no signal. Sync sends it to the server later.
class LocalDb {
  static Database? _db;

  static Future<Database> get db async {
    if (_db != null) return _db!;
    final path = p.join(await getDatabasesPath(), 'fueltrack.db');
    _db = await openDatabase(path, version: 5, onUpgrade: (d, from, to) async {
      if (from < 2) await _v2(d);
      if (from < 3) await _v3(d);
      if (from < 4) await _v4(d);
      if (from < 5) await _v5(d);
    }, onCreate: (d, _) async {
      await d.execute('''CREATE TABLE trips(
        id TEXT PRIMARY KEY, vehicle_id TEXT, purpose TEXT, status TEXT,
        start_utc TEXT, end_utc TEXT, start_lat REAL, start_lng REAL, start_place TEXT,
        end_lat REAL, end_lng REAL, end_place TEXT, start_reading_id TEXT, end_reading_id TEXT,
        idle_alerts INTEGER DEFAULT 0, mock INTEGER DEFAULT 0, gps_km REAL, odo_km REAL, litres REAL, cost REAL,
        synced INTEGER DEFAULT 0)''');
      await d.execute('''CREATE TABLE points(
        id INTEGER PRIMARY KEY AUTOINCREMENT, trip_id TEXT, t TEXT, lat REAL, lng REAL, acc REAL, speed REAL, mock INTEGER, synced INTEGER DEFAULT 0)''');
      await d.execute('CREATE INDEX ix_points_trip ON points(trip_id)');
      await d.execute('''CREATE TABLE stops(
        id TEXT PRIMARY KEY, trip_id TEXT, lat REAL, lng REAL, place TEXT, arrived TEXT, left_utc TEXT, synced INTEGER DEFAULT 0)''');
      await d.execute('''CREATE TABLE readings(
        id TEXT PRIMARY KEY, vehicle_id TEXT, trip_id TEXT, kind TEXT, captured_utc TEXT, lat REAL, lng REAL,
        ocr_value REAL, ocr_conf TEXT, ocr_texts TEXT, expected REAL, confirmed REAL, photo_path TEXT,
        synced INTEGER DEFAULT 0, photo_synced INTEGER DEFAULT 0)''');
      await d.execute('''CREATE TABLE receipts(
        id TEXT PRIMARY KEY, vehicle_id TEXT, card_id TEXT, receipt_no TEXT, station TEXT, receipt_utc TEXT, grade TEXT,
        litres REAL, price REAL, total REAL, full_tank INTEGER, odometer REAL, lat REAL, lng REAL, ocr_text TEXT, edited INTEGER,
        photo_path TEXT, synced INTEGER DEFAULT 0, photo_synced INTEGER DEFAULT 0)''');
      await d.execute('CREATE TABLE kv(key TEXT PRIMARY KEY, value TEXT)');
      await _v2(d);
      await _v3(d);
      await _v4(d);
    });
    return _db!;
  }

  /// v0.9.7: official / personal, from home / to home, destination — chosen when the trip starts.
  static Future<void> _v2(Database d) async {
    for (final c in ['is_personal INTEGER DEFAULT 0', 'from_home INTEGER DEFAULT 0', 'to_home INTEGER DEFAULT 0', 'destination TEXT']) {
      try { await d.execute('ALTER TABLE trips ADD COLUMN $c'); } catch (_) {}
    }
  }

  /// v0.10.2: trip started away from Tarahum: ToTarahum / WorkPlace / NotWork.
  static Future<void> _v3(Database d) async {
    try { await d.execute('ALTER TABLE trips ADD COLUMN away_choice TEXT'); } catch (_) {}
  }

  /// v0.13.6: bill photos of the last 30 days are sent again (older versions marked a photo sent when iOS had moved it
  /// after an app update). Sending one again is safe: the server keeps one photo per bill.
  static Future<void> _v5(Database d) async {
    final since = DateTime.now().toUtc().subtract(const Duration(days: 30)).toIso8601String();
    try { await d.rawUpdate("UPDATE receipts SET photo_synced = 0 WHERE photo_path IS NOT NULL AND receipt_utc >= ?", [since]); } catch (_) {}
  }

  /// v0.12 (point 38): a fuel bill the staff member paid from their own pocket.
  static Future<void> _v4(Database d) async {
    try { await d.execute('ALTER TABLE receipts ADD COLUMN personal INTEGER DEFAULT 0'); } catch (_) {}
  }

  static Future<void> put(String key, Object? value) async =>
      (await db).insert('kv', {'key': key, 'value': jsonEncode(value)}, conflictAlgorithm: ConflictAlgorithm.replace);

  static Future<dynamic> get(String key) async {
    final r = await (await db).query('kv', where: 'key = ?', whereArgs: [key]);
    return r.isEmpty ? null : jsonDecode(r.first['value'] as String);
  }

  static Future<int> pendingCount() async {
    final d = await db;
    final t = Sqflite.firstIntValue(await d.rawQuery("SELECT COUNT(*) FROM trips WHERE synced = 0 AND status != 'Active'")) ?? 0;
    final r = Sqflite.firstIntValue(await d.rawQuery('SELECT COUNT(*) FROM receipts WHERE synced = 0 OR photo_synced = 0')) ?? 0;
    final ph = Sqflite.firstIntValue(await d.rawQuery("SELECT COUNT(*) FROM readings WHERE photo_synced = 0 AND photo_path IS NOT NULL")) ?? 0;
    return t + r + (ph > 0 && t == 0 ? 1 : 0);
  }

  static Future<void> clearAll() async {
    final d = await db;
    for (final t in ['trips', 'points', 'stops', 'readings', 'receipts', 'kv']) {
      await d.delete(t);
    }
  }
}
