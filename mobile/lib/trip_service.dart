import 'dart:async';
import 'dart:io';
import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';
import 'package:geocoding/geocoding.dart';
import 'package:geolocator/geolocator.dart';
import 'package:timezone/data/latest.dart' as tzdata;
import 'package:timezone/timezone.dart' as tz;
import 'package:uuid/uuid.dart';
import 'api.dart';
import 'app_state.dart';
import 'i18n.dart';
import 'db.dart';
import 'geo.dart';

const uuid = Uuid();
String nowUtc() => DateTime.now().toUtc().toIso8601String();

/// Local notifications (idle alert, "data received").
class Notify {
  static final plugin = FlutterLocalNotificationsPlugin();
  static const idleId = 100;

  static Future<void> init() async {
    tzdata.initializeTimeZones();
    await plugin.initialize(const InitializationSettings(
        android: AndroidInitializationSettings('@drawable/ic_stat_fueltrack'),
        iOS: DarwinInitializationSettings(requestAlertPermission: true, requestBadgePermission: true, requestSoundPermission: true)));
    if (Platform.isAndroid) {
      // Android 13+ asks before showing notifications
      try {
        await plugin.resolvePlatformSpecificImplementation<AndroidFlutterLocalNotificationsPlugin>()?.requestNotificationsPermission();
      } catch (_) {}
    }
  }

  static const _details = NotificationDetails(
      android: AndroidNotificationDetails('fueltrack', 'Tarahum Logistics',
          channelDescription: 'Approvals, top-ups, findings and trip alerts', importance: Importance.high, priority: Priority.high),
      iOS: DarwinNotificationDetails(presentAlert: true, presentSound: true, interruptionLevel: InterruptionLevel.timeSensitive));

  static Future<void> show(int id, String title, String body) => plugin.show(id, tr(title), tr(body), _details);

  static Future<void> _lock = Future.value();
  /// v0.13.35: a notice from the office pops up on the phone once only. Every check (bell, Today, fleet) uses this one list,
  /// one check at a time, and a notice keeps one phone id, so it replaces itself instead of stacking.
  static Future<void> once(Map<String, dynamic> n) {
    final run = _lock.then((_) async {
      final id = '${n['id']}';
      final seen = ((await LocalDb.get('alerted') as List?)?.cast<String>() ?? <String>[]).toList();
      if (seen.contains(id)) return;
      seen.add(id);
      await LocalDb.put('alerted', seen.length > 500 ? seen.sublist(seen.length - 500) : seen);
      // v0.13.38: with the app open the notice shows inside the app (banner and bell) only - not also in the phone's
      // notification panel. The panel is for when the app is in the background.
      if (WidgetsBinding.instance.lifecycleState == AppLifecycleState.resumed) return;
      final link = '${n['link'] ?? ''}';
      // the same donor keeps the same phone alert: a change replaces the older alert
      final key = link.startsWith('fleet:') ? link : id;
      try { await show(1000 + (key.hashCode & 0x7fff), '${n['title']}', '${n['body']}'); } catch (_) {}
    });
    _lock = run.catchError((_) {});
    return run;
  }

  /// Re-armed every time the car moves. If the car stops moving, it fires after [minutes].
  static Future<void> armIdle(int minutes) async {
    await plugin.cancel(idleId);
    await plugin.zonedSchedule(
      idleId, tr('Still on your trip?'),
      tr('You haven\'t moved for $minutes minutes. If you have arrived and finished, open Tarahum Logistics and stop the trip.'),
      tz.TZDateTime.now(tz.UTC).add(Duration(minutes: minutes)), _details,
      uiLocalNotificationDateInterpretation: UILocalNotificationDateInterpretation.absoluteTime,
      androidScheduleMode: AndroidScheduleMode.inexactAllowWhileIdle,
    );
  }

  static Future<void> cancelIdle() async { await plugin.cancel(idleId); await plugin.cancel(tarahumId); }

  /// v0.11: parked at Tarahum for 10 minutes with the trip still running → "End your trip?".
  static const tarahumId = 101;
  static Future<void> armAtTarahum() async {
    await plugin.cancel(tarahumId);
    await plugin.zonedSchedule(
      tarahumId, tr('Back at Tarahum?'),
      tr('You have been at Tarahum for 10 minutes and your trip is still running. Open Tarahum Logistics and end the trip.'),
      tz.TZDateTime.now(tz.UTC).add(const Duration(minutes: 10)), _details,
      uiLocalNotificationDateInterpretation: UILocalNotificationDateInterpretation.absoluteTime,
      androidScheduleMode: AndroidScheduleMode.inexactAllowWhileIdle,
    );
  }
  static Future<void> cancelAtTarahum() => plugin.cancel(tarahumId);
}

/// Records the trip in the background: GPS route, automatic stops with place names, live distance.
class TripService extends ChangeNotifier {
  static final TripService I = TripService._();
  TripService._();

  Map<String, dynamic>? active;     // the running trip row
  double liveKm = 0;
  List<Map<String, dynamic>> stops = [];
  StreamSubscription<Position>? _sub;
  Position? _last;
  final List<TrackPoint> _track = [];

  static const stopMinutes = 4;      // parked this long = a stop
  static const stopRadiusM = 200.0;

  bool get running => active != null;
  List<TrackPoint> get track => List.unmodifiable(_track);
  Position? get lastPosition => _last;
  /// Current speed in km/h (null when the GPS has no speed yet or the reading is old).
  double? get speedNow {
    final p = _last;
    if (p == null || p.speed < 0 || DateTime.now().difference(p.timestamp).inSeconds > 20) return null;
    return p.speed * 3.6;
  }
  /// Highest speed so far on this trip (seen on two GPS updates in a row).
  double topSpeed = 0;
  double? _prevSpeed;

  /// Resume a trip that was running when the app was closed.
  Future<void> restore() async {
    final d = await LocalDb.db;
    final r = await d.query('trips', where: "status = 'Active'", limit: 1);
    if (r.isEmpty) return;
    active = Map<String, dynamic>.from(r.first);
    final pts = await d.query('points', where: 'trip_id = ?', whereArgs: [active!['id']], orderBy: 't');
    _track..clear()..addAll(pts.map((p) => TrackPoint(DateTime.parse(p['t'] as String), p['lat'] as double, p['lng'] as double, p['acc'] as double?)));
    _meter.reset();
    topSpeed = 0;
    _prevSpeed = null;
    for (final t in [..._track]..sort((a, b) => a.t.compareTo(b.t))) { _meter.add(t); }
    liveKm = _meter.km;
    stops = (await d.query('stops', where: 'trip_id = ?', whereArgs: [active!['id']], orderBy: 'arrived')).map((e) => Map<String, dynamic>.from(e)).toList();
    await _startStream();
    notifyListeners();
  }

  static Future<String?> ensurePermission() async {
    if (!await Geolocator.isLocationServiceEnabled()) {
      return Platform.isAndroid ? 'Turn on Location in the phone settings.' : 'Turn on Location Services in iPhone Settings.';
    }
    var p = await Geolocator.checkPermission();
    if (p == LocationPermission.denied) p = await Geolocator.requestPermission();
    if (p == LocationPermission.denied || p == LocationPermission.deniedForever) {
      return Platform.isAndroid
          ? 'Tarahum Logistics needs location access to record trips. Open Settings → Apps → Tarahum Logistics → Permissions → Location → "Allow only while using the app".'
          : 'Tarahum Logistics needs location access to record trips. Open Settings → Tarahum Logistics → Location → "Always".';
    }
    // Android keeps recording through the trip notification (foreground service), so "while using" is enough there.
    if (p == LocationPermission.whileInUse && Platform.isIOS) {
      // iOS asks for "Always" separately; trips still record while the app is open or recently used.
      p = await Geolocator.requestPermission();
    }
    return null;
  }

  /// Location for the start/end of a trip. Uses a fresh fix the phone already has (no waiting);
  /// otherwise asks for one, but never waits more than 6 seconds.
  static Future<Position?> currentPosition() async {
    bool fresh(Position? p) => p != null && DateTime.now().difference(p.timestamp).inSeconds < 90 && p.accuracy <= 100;
    final mine = I._last;
    if (fresh(mine)) return mine;
    try {
      final known = await Geolocator.getLastKnownPosition();
      if (fresh(known)) return known;
    } catch (_) {}
    try {
      return await Geolocator.getCurrentPosition(locationSettings: const LocationSettings(accuracy: LocationAccuracy.high))
          .timeout(const Duration(seconds: 6));
    } catch (_) {
      return await Geolocator.getLastKnownPosition();
    }
  }

  static Future<String?> placeName(double lat, double lng) async {
    try {
      final list = await placemarkFromCoordinates(lat, lng).timeout(const Duration(seconds: 8));
      if (list.isEmpty) return null;
      final p = list.first;
      final parts = <String>[
        if ((p.name ?? '').isNotEmpty && !RegExp(r'^\d').hasMatch(p.name!)) p.name!,
        if ((p.subLocality ?? '').isNotEmpty) p.subLocality!,
        if ((p.locality ?? '').isNotEmpty) p.locality!,
      ];
      return parts.toSet().take(2).join(', ');
    } catch (_) {
      return null;
    }
  }

  Future<void> start({required String vehicleId, required String readingId, required Position at, TripIntent? intent}) async {
    final id = uuid.v4();
    final row = {
      'id': id, 'vehicle_id': vehicleId, 'status': 'Active', 'start_utc': nowUtc(),
      'is_personal': intent?.personal == true ? 1 : 0, 'from_home': intent?.fromHome == true ? 1 : 0,
      'purpose': intent?.purpose, 'destination': intent?.destination, 'away_choice': intent?.awayChoice,
      'start_lat': at.latitude, 'start_lng': at.longitude, 'start_reading_id': readingId, 'synced': 0,
      'mock': at.isMocked ? 1 : 0,
    };
    final d = await LocalDb.db;
    await d.insert('trips', row);
    await d.update('readings', {'trip_id': id}, where: 'id = ?', whereArgs: [readingId]);
    active = Map<String, dynamic>.from(row);
    _track.clear();
    _meter.reset();
    topSpeed = 0;
    _prevSpeed = null;
    stops = [];
    liveKm = 0;
    _last = null;
    await _addPoint(at);
    await _startStream();
    notifyListeners();
    placeName(at.latitude, at.longitude).then((name) async {
      if (name == null || active?['id'] != id) return;
      active!['start_place'] = name;
      await d.update('trips', {'start_place': name}, where: 'id = ?', whereArgs: [id]);
      notifyListeners();
    });
  }

  Future<void> _startStream() async {
    await _sub?.cancel();
    final LocationSettings settings = Platform.isAndroid
        ? AndroidSettings(
            accuracy: LocationAccuracy.best,
            distanceFilter: 15,
            intervalDuration: const Duration(seconds: 5),
            foregroundNotificationConfig: ForegroundNotificationConfig(
              notificationTitle: tr('Tarahum Logistics is recording your trip'),
              notificationText: tr('Your route is recorded until you stop the trip.'),
              notificationIcon: const AndroidResource(name: 'ic_stat_fueltrack', defType: 'drawable'),
              enableWakeLock: true,
              setOngoing: true,
            ),
          )
        : AppleSettings(
            accuracy: LocationAccuracy.bestForNavigation,
            activityType: ActivityType.automotiveNavigation,
            distanceFilter: 15,
            pauseLocationUpdatesAutomatically: false,
            showBackgroundLocationIndicator: true,
            allowBackgroundLocationUpdates: true,
          );
    _sub = Geolocator.getPositionStream(locationSettings: settings).listen(_onPosition, onError: (_) {});
    await Notify.armIdle(AppState.I.idleMinutes);
  }

  Future<void> _onPosition(Position p) async {
    if (active == null) return;
    final prev = _last;
    // A long gap between updates while staying in the same place = the car was parked there (a stop).
    if (prev != null) {
      final gap = p.timestamp.difference(prev.timestamp);
      final movedM = haversineKm(prev.latitude, prev.longitude, p.latitude, p.longitude) * 1000;
      if (gap.inMinutes >= stopMinutes && movedM < stopRadiusM) {
        await _addStop(prev, prev.timestamp, p.timestamp);
      }
    }
    await _addPoint(p);
    _sendLive(p);
    await _checkAtTarahum(p);
    // Re-arm the idle alarm at most every 30 s (it was being reset on every GPS update).
    final now = DateTime.now();
    if (_lastArm == null || now.difference(_lastArm!).inSeconds >= 30) {
      _lastArm = now;
      await Notify.armIdle(AppState.I.idleMinutes);
    }
  }

  DateTime? _lastArm, _lastNotify, _lastLive;
  bool _atTarahum = false;
  Map? _office;

  /// Arms the reminder once when the car arrives at Tarahum (within 300 m); cancels it when the car leaves (over 400 m).
  Future<void> _checkAtTarahum(Position p) async {
    if (_office == null) {
      final o = await LocalDb.get('office_location');
      if (o is Map && o['lat'] != null) {
        _office = o;
      } else {
        try {
          final r = await Api.get('/api/route/office');
          _office = {'lat': r['officeLat'], 'lng': r['officeLng']};
          await LocalDb.put('office_location', _office);
        } catch (_) { return; }
      }
    }
    final m = haversineKm(p.latitude, p.longitude, (_office!['lat'] as num).toDouble(), (_office!['lng'] as num).toDouble()) * 1000;
    // trips starting at Tarahum: only once the car has been away and comes back
    final startedHere = active != null && active!['start_lat'] != null &&
        haversineKm((active!['start_lat'] as num).toDouble(), (active!['start_lng'] as num).toDouble(),
            (_office!['lat'] as num).toDouble(), (_office!['lng'] as num).toDouble()) * 1000 <= 300 &&
        DateTime.now().difference(DateTime.tryParse('${active!['start_utc']}') ?? DateTime.now()).inMinutes < 15;
    if (m <= 300 && !_atTarahum && !startedHere) {
      _atTarahum = true;
      await Notify.armAtTarahum();
    } else if (m > 400 && _atTarahum) {
      _atTarahum = false;
      await Notify.cancelAtTarahum();
    }
  }

  /// Tells the office where the car is while a trip runs (managers see it in "My team"). Fire and forget.
  void _sendLive(Position p) {
    final now = DateTime.now();
    if (_lastLive != null && now.difference(_lastLive!).inSeconds < 60) return;
    _lastLive = now;
    Api.post('/api/sync/live', {
      'tripId': active?['id'], 'lat': p.latitude, 'lng': p.longitude, 'speedKmh': p.speed >= 0 ? p.speed * 3.6 : null,
    }).catchError((_) => null);
  }
  Timer? _pendingNotify;
  final TrackMeter _meter = TrackMeter();

  /// Screen updates while driving: at most one per second.
  void _notifySoon() {
    final now = DateTime.now();
    if (_lastNotify == null || now.difference(_lastNotify!).inMilliseconds >= 1000) {
      _lastNotify = now;
      notifyListeners();
    } else {
      _pendingNotify ??= Timer(const Duration(seconds: 1), () {
        _pendingNotify = null;
        _lastNotify = DateTime.now();
        notifyListeners();
      });
    }
  }

  Future<void> _addPoint(Position p) async {
    final d = await LocalDb.db;
    await d.insert('points', {
      'trip_id': active!['id'], 't': p.timestamp.toUtc().toIso8601String(), 'lat': p.latitude, 'lng': p.longitude,
      'acc': p.accuracy, 'speed': p.speed >= 0 ? p.speed * 3.6 : null, 'mock': p.isMocked ? 1 : 0, 'synced': 0,
    });
    if (p.isMocked && active!['mock'] != 1) {
      active!['mock'] = 1;
      await d.update('trips', {'mock': 1}, where: 'id = ?', whereArgs: [active!['id']]);
    }
    final tp = TrackPoint(p.timestamp.toUtc(), p.latitude, p.longitude, p.accuracy);
    _track.add(tp);
    _meter.add(tp);
    if (p.speed >= 0 && p.accuracy <= 30) {
      final v = p.speed * 3.6;
      if (_prevSpeed != null && v <= 250) {
        final both = v < _prevSpeed! ? v : _prevSpeed!;
        if (both > topSpeed) topSpeed = both;
      }
      _prevSpeed = v;
    }
    _last = p;
    liveKm = _meter.km;
    _notifySoon();
  }

  Future<void> _addStop(Position at, DateTime from, DateTime to) async {
    final d = await LocalDb.db;
    final stop = {
      'id': uuid.v4(), 'trip_id': active!['id'], 'lat': at.latitude, 'lng': at.longitude,
      'arrived': from.toUtc().toIso8601String(), 'left_utc': to.toUtc().toIso8601String(), 'synced': 0,
    };
    await d.insert('stops', stop);
    stops.add(Map<String, dynamic>.from(stop));
    if (to.difference(from).inMinutes >= AppState.I.idleMinutes) {
      active!['idle_alerts'] = (active!['idle_alerts'] as int? ?? 0) + 1;
      await d.update('trips', {'idle_alerts': active!['idle_alerts']}, where: 'id = ?', whereArgs: [active!['id']]);
    }
    notifyListeners();
    final name = await placeName(at.latitude, at.longitude);
    if (name != null) {
      stop['place'] = name;
      await d.update('stops', {'place': name}, where: 'id = ?', whereArgs: [stop['id']]);
      final i = stops.indexWhere((s) => s['id'] == stop['id']);
      if (i >= 0) stops[i]['place'] = name;
      notifyListeners();
    }
  }

  /// GPS km since this car's last odometer reading (used to tell the odometer reader what to expect).
  double get kmSoFar => liveKm;

  /// Ends GPS recording and returns the figures for the summary screen (the trip is saved only on Confirm).
  Future<Map<String, dynamic>> finish({required String readingId, required double startOdo, required double endOdo, Position? at}) async {
    await _sub?.cancel();
    _sub = null;
    await Notify.cancelIdle();
    _atTarahum = false;
    _stopLive();
    final d = await LocalDb.db;
    final id = active!['id'] as String;
    if (at != null) await _addPoint(at);
    // Place name: wait at most 1.5 s; if the lookup is slower it is filled in afterwards.
    String? endName;
    if (at != null) {
      final lookup = placeName(at.latitude, at.longitude);
      endName = await lookup.timeout(const Duration(milliseconds: 1500), onTimeout: () => null);
      if (endName == null) {
        lookup.then((n) async {
          if (n == null) return;
          await (await LocalDb.db).update('trips', {'end_place': n}, where: 'id = ? AND end_place IS NULL', whereArgs: [id]);
        });
      }
    }
    final speeds = speedStats(await d.query('points', columns: ['t', 'speed', 'acc'], where: 'trip_id = ?', whereArgs: [id], orderBy: 't'));
    final vehicle = AppState.I.vehicle(active!['vehicle_id'] as String?)!;
    final odoKm = (endOdo - startOdo).clamp(0, 100000).toDouble();
    final gpsKm = liveKm;
    final tol = (AppState.I.config['odometerGpsTolerancePct'] as num?)?.toDouble() ?? 15;
    final km = odoKm > 0 ? odoKm : gpsKm;
    final l100 = AppState.I.lPer100(vehicle);
    final litres = km * l100 / 100;
    final price = AppState.I.price(vehicle['fuelGrade'] as String? ?? 'Special95') ?? 0;
    final cost = litres * price;
    final diffKm = odoKm - gpsKm;
    final mismatch = odoKm > 0 && gpsKm > 0 && (diffKm.abs() / (odoKm > gpsKm ? odoKm : gpsKm) * 100) > tol && diffKm.abs() > 3;
    final update = {
      'end_utc': nowUtc(), 'end_lat': at?.latitude, 'end_lng': at?.longitude, 'end_place': endName,
      'end_reading_id': readingId, 'gps_km': gpsKm, 'odo_km': odoKm, 'litres': litres, 'cost': cost,
    };
    await d.update('trips', update, where: 'id = ?', whereArgs: [id]);
    await d.update('readings', {'trip_id': id}, where: 'id = ?', whereArgs: [readingId]);
    active!.addAll(update);
    return {
      'tripId': id, 'startPlace': active!['start_place'] ?? 'Start', 'endPlace': endName ?? 'End',
      'stops': stops.map((s) => s['place'] ?? 'Stop').toList(), 'km': km, 'gpsKm': gpsKm, 'odoKm': odoKm,
      'litres': litres, 'cost': cost, 'price': price, 'l100': l100, 'mismatch': mismatch,
      'maxSpeed': speeds.max, 'avgSpeed': speeds.avg,
      'startUtc': active!['start_utc'], 'endUtc': update['end_utc'],
      'points': List<TrackPoint>.from(_track),
      'stopPoints': stops.map((s) => {'lat': s['lat'], 'lng': s['lng'], 'place': s['place']}).toList(),
    };
  }

  /// Driver confirmed the summary: the trip is complete and queued for sync.
  Future<void> confirm(TripEnd end) async {
    final d = await LocalDb.db;
    await d.update('trips', {'status': 'Completed', 'purpose': end.purpose, 'is_personal': end.personal ? 1 : 0, 'to_home': end.toHome ? 1 : 0},
        where: 'id = ?', whereArgs: [active!['id']]);
    active = null;
    stops = [];
    liveKm = 0;
    _track.clear();
    _meter.reset();
    topSpeed = 0;
    _prevSpeed = null;
    notifyListeners();
  }

  /// Cancel a trip started by mistake (nothing is sent to the server).
  void _stopLive() {
    _lastLive = null;
    Api.post('/api/sync/live', {'lat': 0, 'lng': 0, 'stop': true}).catchError((_) => null);
  }

  Future<void> cancel() async {
    _stopLive();
    await _sub?.cancel();
    _sub = null;
    await Notify.cancelIdle();
    _atTarahum = false;
    final d = await LocalDb.db;
    final id = active!['id'];
    await d.delete('points', where: 'trip_id = ?', whereArgs: [id]);
    await d.delete('stops', where: 'trip_id = ?', whereArgs: [id]);
    await d.delete('readings', where: 'trip_id = ?', whereArgs: [id]);
    await d.delete('trips', where: 'id = ?', whereArgs: [id]);
    active = null;
    stops = [];
    liveKm = 0;
    _track.clear();
    _meter.reset();
    topSpeed = 0;
    _prevSpeed = null;
    notifyListeners();
  }
}

/// What the driver chose when starting the trip.
class TripIntent {
  final bool personal;
  final String? purpose;
  final String? destination;
  final bool fromHome;
  /// Started away from Tarahum (not from home): ToTarahum, WorkPlace or NotWork.
  final String? awayChoice;
  const TripIntent({required this.personal, this.purpose, this.destination, this.fromHome = false, this.awayChoice});
}

/// What the driver confirmed when ending the trip.
class TripEnd {
  final bool personal;
  final String? purpose;
  final bool toHome;
  const TripEnd({required this.personal, this.purpose, this.toHome = false});
}
