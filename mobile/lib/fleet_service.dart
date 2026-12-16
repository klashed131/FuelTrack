// Fleet working day (vans / pickups), v0.10 step A.
// Records the route all day while the driver's day is running and sends it to the office in small batches.
// Points are kept on the phone until the server has them, so a weak signal loses nothing.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'dart:io';
import 'package:flutter/foundation.dart';
import 'package:geolocator/geolocator.dart';
import 'api.dart';
import 'app_state.dart';
import 'db.dart';
import 'i18n.dart';

class FleetService extends ChangeNotifier {
  static final FleetService I = FleetService._();
  FleetService._();

  /// Fleet role from the server: None | Driver | Helper | Supervisor.
  String role = 'None';
  bool office = false;
  /// The running day (driver or helper), as the server sends it.
  Map<String, dynamic>? day;
  Position? last;
  double kmToday = 0;

  StreamSubscription<Position>? _sub;
  Timer? _timer;
  final List<Map<String, dynamic>> _outbox = [];
  bool _sending = false;

  bool get inFleet => role != 'None';
  bool get running => day != null && day!['status'] == 'Active';
  /// True when this phone records the route (the driver's phone, not the helpers').
  bool get recording => running && _isDriver;
  bool get _isDriver => day != null && day!['driverId'] == AppState.I.me?['id'];

  /// After sign-in / app start: what the server knows, plus anything saved on the phone.
  Future<void> restore() async {
    role = AppState.I.me?['fleetRole'] as String? ?? 'None';
    final saved = await LocalDb.get('fleet_day');
    if (saved is Map) day = Map<String, dynamic>.from(saved);
    final ob = await LocalDb.get('fleet_outbox');
    if (ob is List) _outbox..clear()..addAll(ob.map((e) => Map<String, dynamic>.from(e as Map)));
    final k = await LocalDb.get('fleet_km');
    if (k is num) kmToday = k.toDouble();
    if (recording) await _startStream();
    notifyListeners();
    unawaited(refresh());
  }

  Future<void> refresh() async {
    try {
      final r = Map<String, dynamic>.from(await Api.get('/api/fleet/me') as Map);
      role = r['fleetRole'] as String? ?? 'None';
      office = r['office'] == true;
      final a = r['activeDay'];
      final wasRecording = recording;
      day = a is Map ? Map<String, dynamic>.from(a) : null;
      await LocalDb.put('fleet_day', day);
      if (recording && !wasRecording) await _startStream();
      if (!recording && wasRecording) await _stopStream();
      notifyListeners();
    } catch (_) {}
  }

  Future<void> startDay({required String vehicleId, String? helper1, String? helper2, required double odometerKm, String? photoPath, Position? at}) async {
    final r = await Api.form('/api/fleet/day/start', {
      'vehicleId': vehicleId, 'helper1Id': helper1, 'helper2Id': helper2, 'odometerKm': odometerKm, 'lat': at?.latitude, 'lng': at?.longitude,
    }, photoPath: photoPath);
    day = Map<String, dynamic>.from(r as Map);
    kmToday = 0;
    _outbox.clear();
    await LocalDb.put('fleet_day', day);
    await LocalDb.put('fleet_outbox', _outbox);
    await LocalDb.put('fleet_km', 0);
    last = at;
    await _startStream();
    notifyListeners();
  }

  Future<Map<String, dynamic>> endDay({required double odometerKm, String? photoPath, Position? at}) async {
    final id = day!['id'];
    await _send(force: true);
    final r = Map<String, dynamic>.from(await Api.form('/api/fleet/day/$id/end', {
      'odometerKm': odometerKm, 'lat': at?.latitude, 'lng': at?.longitude,
    }, photoPath: photoPath) as Map);
    await _stopStream();
    day = null;
    await LocalDb.put('fleet_day', null);
    await LocalDb.put('fleet_outbox', <Map<String, dynamic>>[]);
    _outbox.clear();
    notifyListeners();
    return r;
  }

  Future<void> arrive(String jobId) async {
    final p = last ?? await Geolocator.getLastKnownPosition();
    await Api.post('/api/fleet/jobs/$jobId/arrive', {'lat': p?.latitude, 'lng': p?.longitude});
    await refresh();
  }

  Future<void> outcome(String jobId, {required String status, String? note, String? rescheduleDate, bool? vehicleFull, String? photoPath}) async {
    await Api.form('/api/fleet/jobs/$jobId/outcome', {
      'status': status, 'note': note, 'rescheduleDate': rescheduleDate, 'vehicleFull': vehicleFull,
    }, photoPath: photoPath);
    await refresh();
  }

  // ------------------------------------------------------------ route recording
  Future<void> _startStream() async {
    await _sub?.cancel();
    final LocationSettings settings = Platform.isAndroid
        ? AndroidSettings(
            accuracy: LocationAccuracy.best,
            distanceFilter: 20,
            intervalDuration: const Duration(seconds: 10),
            foregroundNotificationConfig: ForegroundNotificationConfig(
              notificationTitle: tr('FuelTrack is recording your working day'),
              notificationText: tr('Your route is recorded until you end the day at Tarahum.'),
              notificationIcon: const AndroidResource(name: 'ic_stat_fueltrack', defType: 'drawable'),
              enableWakeLock: true,
              setOngoing: true,
            ),
          )
        : AppleSettings(
            accuracy: LocationAccuracy.bestForNavigation,
            activityType: ActivityType.automotiveNavigation,
            distanceFilter: 20,
            pauseLocationUpdatesAutomatically: false,
            showBackgroundLocationIndicator: true,
            allowBackgroundLocationUpdates: true,
          );
    _sub = Geolocator.getPositionStream(locationSettings: settings).listen(_onPosition, onError: (_) {});
    // a heartbeat every minute, so long stops are recorded even when the phone does not move
    _timer?.cancel();
    _timer = Timer.periodic(const Duration(seconds: 60), (_) async {
      final p = last;
      if (p != null && DateTime.now().difference(p.timestamp).inSeconds > 55) {
        _outbox.add({'utc': DateTime.now().toUtc().toIso8601String(), 'lat': p.latitude, 'lng': p.longitude, 'speedKmh': 0.0, 'accuracyM': p.accuracy});
      }
      await _send();
    });
  }

  Future<void> _stopStream() async {
    await _sub?.cancel();
    _sub = null;
    _timer?.cancel();
    _timer = null;
  }

  Future<void> _onPosition(Position p) async {
    if (!recording) return;
    if (p.accuracy > 80) return;
    final prev = last;
    if (prev != null) {
      final d = Geolocator.distanceBetween(prev.latitude, prev.longitude, p.latitude, p.longitude) / 1000;
      final h = p.timestamp.difference(prev.timestamp).inMilliseconds / 3600000;
      if (h <= 0 || d / h < 160) kmToday += d;
    }
    last = p;
    _outbox.add({'utc': p.timestamp.toUtc().toIso8601String(), 'lat': p.latitude, 'lng': p.longitude,
      'speedKmh': p.speed >= 0 ? p.speed * 3.6 : null, 'accuracyM': p.accuracy});
    if (_outbox.length % 10 == 0) {
      await LocalDb.put('fleet_outbox', _outbox);
      await LocalDb.put('fleet_km', kmToday);
    }
    notifyListeners();
    if (_outbox.length >= 30) unawaited(_send());
  }

  Future<void> _send({bool force = false}) async {
    if (_sending || day == null || _outbox.isEmpty) return;
    _sending = true;
    try {
      while (_outbox.isNotEmpty) {
        final batch = _outbox.take(200).toList();
        await Api.post('/api/fleet/day/${day!['id']}/points', batch);
        _outbox.removeRange(0, batch.length);
      }
      await LocalDb.put('fleet_outbox', _outbox);
      await LocalDb.put('fleet_km', kmToday);
    } catch (_) {
      // kept on the phone; sent with the next batch
      await LocalDb.put('fleet_outbox', _outbox);
      if (force) rethrow;
    } finally {
      _sending = false;
    }
  }
}
