import 'dart:convert';
import 'dart:io';
import 'package:sqflite/sqflite.dart';
import 'package:ft_vision/ft_vision.dart';
import 'package:path_provider/path_provider.dart';
import 'app_update.dart';
import 'api.dart';
import 'app_state.dart';
import 'db.dart';

/// Sends finished trips, GPS points, odometer readings, fuel bills and photos to the server.
/// Safe to run again and again: every record has an id made on the phone, so nothing is duplicated.
class SyncService {
  static bool _running = false;

  static String _iso(String? s) => s ?? '';

  static Future<String?> run({bool quiet = false}) async {
    if (_running) return null;
    _running = true;
    try {
      final d = await LocalDb.db;
      String? message;

      final trips = await d.query('trips', where: "synced = 0 AND status != 'Active'");
      final receipts = await d.query('receipts', where: 'synced = 0');
      if (trips.isNotEmpty || receipts.isNotEmpty) {
        final tripIds = trips.map((t) => t['id'] as String).toList();
        final inList = tripIds.isEmpty ? "''" : tripIds.map((e) => "'$e'").join(',');
        final readings = await d.query('readings', where: "synced = 0 AND (trip_id IN ($inList) OR trip_id IS NULL)");
        final stops = await d.query('stops', where: 'trip_id IN ($inList)');
        final points = await d.query('points', where: 'synced = 0 AND trip_id IN ($inList)', orderBy: 't');

        final body = {
          'deviceId': await _deviceId(),
          'platform': Platform.isIOS ? 'iOS ${Platform.operatingSystemVersion}' : Platform.isAndroid ? 'Android ${Platform.operatingSystemVersion}' : Platform.operatingSystem,
          'appVersion': AppUpdate.I.label.isEmpty ? '0.9' : AppUpdate.I.label,
          'odometerReadings': readings.map((r) => {
                'id': r['id'], 'vehicleId': r['vehicle_id'], 'tripId': r['trip_id'], 'kind': r['kind'],
                'capturedUtc': _iso(r['captured_utc'] as String?), 'lat': r['lat'], 'lng': r['lng'],
                'ocrValueKm': r['ocr_value'], 'ocrConfidence': r['ocr_conf'] ?? 'None',
                'ocrTexts': r['ocr_texts'] == null ? null : jsonDecode(r['ocr_texts'] as String),
                'expectedValueKm': r['expected'], 'confirmedValueKm': r['confirmed'],
              }).toList(),
          'trips': trips.map((t) => {
                'id': t['id'], 'vehicleId': t['vehicle_id'], 'purpose': t['purpose'], 'clientOrProject': null,
                'status': t['status'], 'startUtc': t['start_utc'], 'endUtc': t['end_utc'],
                'startLat': t['start_lat'], 'startLng': t['start_lng'], 'startPlace': t['start_place'],
                'endLat': t['end_lat'], 'endLng': t['end_lng'], 'endPlace': t['end_place'],
                'startOdometerReadingId': t['start_reading_id'], 'endOdometerReadingId': t['end_reading_id'],
                'idleAlertsCount': t['idle_alerts'] ?? 0, 'mockLocationDetected': (t['mock'] ?? 0) == 1,
                'isPersonal': (t['is_personal'] ?? 0) == 1, 'startedFromHome': (t['from_home'] ?? 0) == 1,
                'endedAtHome': (t['to_home'] ?? 0) == 1, 'destination': t['destination'], 'awayChoice': t['away_choice'],
              }).toList(),
          'stops': stops.map((s) => {
                'id': s['id'], 'tripId': s['trip_id'], 'lat': s['lat'], 'lng': s['lng'], 'placeName': s['place'],
                'arrivedUtc': s['arrived'], 'leftUtc': s['left_utc'], 'note': null,
              }).toList(),
          'gpsPoints': points.map((p) => {
                'tripId': p['trip_id'], 't': p['t'], 'lat': p['lat'], 'lng': p['lng'], 'acc': p['acc'],
                'speed': p['speed'], 'mock': (p['mock'] ?? 0) == 1,
              }).toList(),
          'receipts': receipts.map((r) => {
                'id': r['id'], 'vehicleId': r['vehicle_id'], 'fuelCardId': r['card_id'], 'receiptNumber': r['receipt_no'],
                'stationName': r['station'], 'receiptUtc': r['receipt_utc'], 'fuelGrade': r['grade'],
                'litres': r['litres'], 'pricePerLitre': r['price'], 'totalAed': r['total'], 'isFullTank': (r['full_tank'] ?? 0) == 1, 'isPersonal': (r['personal'] ?? 0) == 1,
                'odometerKm': r['odometer'], 'uploadLat': r['lat'], 'uploadLng': r['lng'], 'ocrRawText': r['ocr_text'],
                'wasEdited': (r['edited'] ?? 0) == 1,
              }).toList(),
        };

        final res = Map<String, dynamic>.from(await Api.post('/api/sync/push', body));
        final batch = d.batch();
        for (final id in tripIds) {
          batch.update('trips', {'synced': 1}, where: 'id = ?', whereArgs: [id]);
          batch.update('points', {'synced': 1}, where: 'trip_id = ?', whereArgs: [id]);
          batch.update('stops', {'synced': 1}, where: 'trip_id = ?', whereArgs: [id]);
        }
        for (final r in readings) {
          batch.update('readings', {'synced': 1}, where: 'id = ?', whereArgs: [r['id']]);
        }
        for (final r in receipts) {
          batch.update('receipts', {'synced': 1}, where: 'id = ?', whereArgs: [r['id']]);
        }
        await batch.commit(noResult: true);
        message = res['message'] as String?;
        final errors = (res['errors'] as List?)?.cast<String>() ?? const [];
        if (errors.isNotEmpty && message == null) message = errors.first;
      }

      await AppState.I.pull();
      await AppState.I.refreshPending();
      AppState.I.setSynced(message);
      await _uploadPhotos(d);
      return message ?? (quiet ? null : 'Everything is up to date.');
    } finally {
      _running = false;
    }
  }

  /// v0.13.6: iOS moves the app's folder when the app is updated or reinstalled, so a saved photo path can go stale.
  /// The photo is then found again by its file name in the current folder.
  static Future<String?> _findPhoto(String path) async {
    if (File(path).existsSync()) return path;
    final name = path.split('/').last;
    final docs = await getApplicationDocumentsDirectory();
    for (final c in ['${docs.path}/photos/$name', '${docs.path}/$name']) {
      if (File(c).existsSync()) return c;
    }
    return null;
  }

  static Future<void> _uploadPhotos(Database d) async {
    for (final r in await d.query('readings', where: 'synced = 1 AND photo_synced = 0 AND photo_path IS NOT NULL')) {
      final path = await _findPhoto(r['photo_path'] as String);
      if (path == null) {
        await d.update('readings', {'photo_synced': 1}, where: 'id = ?', whereArgs: [r['id']]);
        continue;
      }
      try {
        await Api.upload('/api/files/odometer/${r['id']}', await FtVision.shrink(path, maxSide: 1600));
        await d.update('readings', {'photo_synced': 1}, where: 'id = ?', whereArgs: [r['id']]);
      } catch (_) {/* try again next sync */}
    }
    for (final r in await d.query('receipts', where: 'synced = 1 AND photo_synced = 0 AND photo_path IS NOT NULL')) {
      final path = await _findPhoto(r['photo_path'] as String);
      if (path == null) {
        // v0.13.6: never marked as sent without sending; the bill shows "photo missing" on the phone instead
        await d.update('receipts', {'photo_synced': 2}, where: 'id = ?', whereArgs: [r['id']]);
        continue;
      }
      try {
        // receipts keep more detail so the small print stays readable
        await Api.upload('/api/files/receipt/${r['id']}', await FtVision.shrink(path, maxSide: 2200));
        await d.update('receipts', {'photo_synced': 1, 'photo_path': path}, where: 'id = ?', whereArgs: [r['id']]);
      } catch (_) {/* try again next sync */}
    }
  }

  static Future<String> _deviceId() async {
    var id = await LocalDb.get('deviceId');
    if (id is! String) {
      id = DateTime.now().microsecondsSinceEpoch.toRadixString(36);
      await LocalDb.put('deviceId', id);
    }
    return id;
  }
}
