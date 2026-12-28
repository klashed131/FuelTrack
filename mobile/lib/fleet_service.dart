// Fleet working day (vans / pickups), v0.10 step A.
// Records the route all day while the driver's day is running and sends it to the office in small batches.
// Points are kept on the phone until the server has them, so a weak signal loses nothing.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'dart:io';
import 'package:flutter/foundation.dart';
import 'package:ft_vision/ft_vision.dart';
import 'package:geolocator/geolocator.dart';
import 'package:image/image.dart' as img;
import 'api.dart';
import 'app_state.dart';
import 'db.dart';
import 'i18n.dart';
import 'drive_detector.dart';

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

  // ------------------------------------------------------------ v0.13.52 working hours (fleet drivers)
  /// Today's working-hours window from the server ({date, fromUtc, toUtc}) - only for a fleet driver with donors today.
  Map<String, dynamic>? duty;
  /// v0.15: the person signed clause 7.1A (drive reminders from the motion sensor)
  bool driveReminders = false;
  /// Location permission as iOS reports it ("Always" is needed to carry on after the app is closed).
  String locationPermission = '';
  final List<Map<String, dynamic>> _dutyOut = [];
  Timer? _dutyStart;
  bool get dutyToday => duty != null && duty!['date'] == _dubaiDate();
  bool get dutyNow {
    if (!dutyToday || recording) return false;
    final now = DateTime.now().toUtc();
    final from = DateTime.tryParse('${duty!['fromUtc']}'), to = DateTime.tryParse('${duty!['toUtc']}');
    return from != null && to != null && now.isAfter(from) && now.isBefore(to);
  }
  static String _dubaiDate() => DateTime.now().toUtc().add(const Duration(hours: 4)).toIso8601String().substring(0, 10);

  /// Starts or stops the GPS for the collection day / working hours, and the "wake me after the app is closed" watch.
  Future<void> _syncGps() async {
    final need = recording || dutyNow;
    if (need && _sub == null) await _startStream();
    if (!need && _sub != null) { await _sendDuty(); await _stopStream(); }
    // v0.15: also while the person has a Tarahum car (work hours)
    // v0.15: also while the person has a Tarahum car (work hours), and to wake the drive reminders (no location is kept for those)
    if (Platform.isIOS) locationPermission = await FtVision.dutyWake(((role == 'Driver' || duty?['kind'] == 'custody') && (dutyToday || recording)) || DriveDetector.wantWake);
    _dutyStart?.cancel();
    if (dutyToday && !need) {
      final from = DateTime.tryParse('${duty!['fromUtc']}');
      final wait = from?.difference(DateTime.now().toUtc());
      if (wait != null && !wait.isNegative && wait.inHours < 12) _dutyStart = Timer(wait + const Duration(seconds: 5), () => unawaited(_syncGps()));
    }
  }

  // ------------------------------------------------------------ v0.13.53 driving time with live traffic (iPhone: Apple Maps)
  /// jobId -> (road km, minutes with traffic, when asked). Only iPhones fill it; Android keeps the estimate.
  final Map<String, (double, double, DateTime)> etas = {};
  DateTime _etaAll = DateTime(2000), _etaNext = DateTime(2000);

  /// The donor the van is driving to (or will go to next).
  String? get nextJobId => ((day?['live'] as Map?)?['next'] as Map?)?['id'] as String? ?? (day?['current'] as Map?)?['id'] as String?;

  /// all: every donor still to visit (the list page, every minute); otherwise only the next donor (every 30 s, also in
  /// the background). The answers go to the office too.
  Future<void> refreshEtas({bool all = false}) async {
    if (!Platform.isIOS || day == null || last == null) return;
    final now = DateTime.now();
    // v0.13.54: next donor every 30 s, the whole list every minute (Apple allows about 50 a minute per phone)
    if (now.difference(all ? _etaAll : _etaNext).inSeconds < (all ? 55 : 25)) return;
    final jobs = ((day!['jobs'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e as Map))
        .where((j) => j['status'] == 'Pending' && j['lat'] != null).toList();
    final want = all ? jobs.take(12).toList() : jobs.where((j) => j['id'] == nextJobId).toList();
    if (want.isEmpty) return;
    if (all) _etaAll = now; else _etaNext = now;
    if (all) _etaNext = now;
    final r = await FtVision.eta(last!.latitude, last!.longitude,
        [for (final j in want) {'id': j['id'], 'lat': (j['lat'] as num).toDouble(), 'lng': (j['lng'] as num).toDouble()}]);
    if (r.isEmpty) return;
    r.forEach((id, v) => etas[id] = (v.$1, v.$2, now));
    notifyListeners();
    try {
      await Api.post('/api/fleet/day/${day!['id']}/etas', [
        for (final e in r.entries) {'jobId': e.key, 'km': e.value.$1, 'minutes': e.value.$2, 'utc': now.toUtc().toIso8601String()}
      ]);
    } catch (_) {}
  }

  /// (km, minutes, live traffic?) from Apple Maps when asked in the last 10 minutes.
  (double, int)? etaFor(String id) {
    final e = etas[id];
    if (e == null || DateTime.now().difference(e.$3).inMinutes > 10) return null;
    return (e.$1, e.$2.round());
  }

  Future<void> _sendDuty() async {
    if (_dutyOut.isEmpty) return;
    try {
      while (_dutyOut.isNotEmpty) {
        final batch = _dutyOut.take(200).toList();
        await Api.post('/api/fleet/duty/points', batch);
        _dutyOut.removeRange(0, batch.length);
      }
    } catch (_) {}
    await LocalDb.put('fleet_duty_out', _dutyOut);
  }

  /// After sign-in / app start: what the server knows, plus anything saved on the phone.
  /// v0.13.31: bumped on sign-out, so pages drop what they kept for the previous person
  static int epoch = 0;

  /// v0.13.31: sign-out - nothing of this person's fleet day stays in memory
  Future<void> reset() async {
    await _stopStream();
    day = null; role = 'None'; kmToday = 0; last = null; duty = null; etas.clear();
    _outbox.clear(); _dutyOut.clear(); _dutyStart?.cancel();
    if (Platform.isIOS) unawaited(FtVision.dutyWake(false));
    epoch++;
    notifyListeners();
  }

  /// v0.13.31: GPS points of a day that ended without a connection; sent when the phone is online again
  Future<void> _sendLate() async {
    final late = await LocalDb.get('fleet_late');
    if (late is! Map || late.isEmpty) return;
    final left = <String, dynamic>{};
    for (final e in late.entries) {
      final pts = (e.value as List).map((x) => Map<String, dynamic>.from(x as Map)).toList();
      try {
        for (var i = 0; i < pts.length; i += 200) {
          await Api.post('/api/fleet/day/${e.key}/points', pts.sublist(i, i + 200 > pts.length ? pts.length : i + 200));
        }
      } catch (_) { left[e.key as String] = pts; }
    }
    await LocalDb.put('fleet_late', left);
  }

  Future<void> restore() async {
    unawaited(_sendLate());
    role = AppState.I.me?['fleetRole'] as String? ?? 'None';
    final saved = await LocalDb.get('fleet_day');
    if (saved is Map) day = Map<String, dynamic>.from(saved);
    final ob = await LocalDb.get('fleet_outbox');
    if (ob is List) _outbox..clear()..addAll(ob.map((e) => Map<String, dynamic>.from(e as Map)));
    final k = await LocalDb.get('fleet_km');
    if (k is num) kmToday = k.toDouble();
    driveReminders = await LocalDb.get('drive_reminders') == true;   // v0.15
    final du = await LocalDb.get('fleet_duty');
    if (du is Map) duty = Map<String, dynamic>.from(du);
    final dob = await LocalDb.get('fleet_duty_out');
    if (dob is List) _dutyOut..clear()..addAll(dob.map((e) => Map<String, dynamic>.from(e as Map)));
    await _syncGps();
    notifyListeners();
    unawaited(refresh());
  }

  DateTime _lateTried = DateTime(2000);
  Future<void> refresh() async {
    if (DateTime.now().difference(_lateTried).inMinutes >= 5) { _lateTried = DateTime.now(); unawaited(_sendLate()); }
    try {
      final r = Map<String, dynamic>.from(await Api.get('/api/fleet/me') as Map);
      role = r['fleetRole'] as String? ?? 'None';
      office = r['office'] == true;
      final a = r['activeDay'];
      final wasRecording = recording;
      day = a is Map ? Map<String, dynamic>.from(a) : null;
      await LocalDb.put('fleet_day', day);
      driveReminders = r['driveReminders'] == true;
      await LocalDb.put('drive_reminders', driveReminders);
      final du = r['duty'];
      duty = du is Map ? Map<String, dynamic>.from(du) : null;
      await LocalDb.put('fleet_duty', duty);
      if (!recording && wasRecording) await _stopStream();
      await _syncGps();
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
    unawaited(_sendDuty());
    await _startStream();
    notifyListeners();
  }

  Future<Map<String, dynamic>> endDay({required double odometerKm, String? photoPath, Position? at, String? earlyReason}) async {
    final id = day!['id'];
    // v0.13.31: the route not sent yet no longer stops the day from ending: it is kept and sent later
    try { await _send(force: true); } catch (_) {}
    final r = Map<String, dynamic>.from(await Api.form('/api/fleet/day/$id/end', {
      'odometerKm': odometerKm, 'lat': at?.latitude, 'lng': at?.longitude,
      if (earlyReason != null) 'early': true, if (earlyReason != null) 'reason': earlyReason,   // v0.17.34: ended early (van broke down, switching vans)
    }, photoPath: photoPath) as Map);
    if (_outbox.isNotEmpty) {
      final late = Map<String, dynamic>.from((await LocalDb.get('fleet_late') as Map?) ?? {});
      late['$id'] = [...((late['$id'] as List?) ?? []), ..._outbox];
      await LocalDb.put('fleet_late', late);
      unawaited(_sendLate());
    }
    await _stopStream();
    day = null;
    await LocalDb.put('fleet_day', null);
    await LocalDb.put('fleet_outbox', <Map<String, dynamic>>[]);
    _outbox.clear();
    unawaited(_syncGps());   // v0.13.52: back to working-hours recording until 16:00
    notifyListeners();
    return r;
  }

  Future<void> arrive(String jobId) async {
    final p = last ?? await Geolocator.getLastKnownPosition();
    await Api.post('/api/fleet/jobs/$jobId/arrive', {'lat': p?.latitude, 'lng': p?.longitude});
    await refresh();
  }

  Future<void> outcome(String jobId, {required String status, String? note, String? rescheduleDate, bool? vehicleFull, String? photoPath,
      String? rejectReason, String? voiceId}) async {
    await Api.form('/api/fleet/jobs/$jobId/outcome', {
      'status': status, 'note': note, 'rescheduleDate': rescheduleDate, 'vehicleFull': vehicleFull, 'rejectReason': rejectReason, 'voiceId': voiceId,
    }, photoPath: photoPath);
    await refresh();
  }

  // ------------------------------------------------------------ v0.12: stop steps, items, voice notes, reports
  /// The current stop (the one the van is driving to or working at), as the server works it out.
  Map<String, dynamic>? get current => day?['current'] is Map ? Map<String, dynamic>.from(day!['current'] as Map) : null;
  /// End day is allowed only when every stop has an outcome.
  /// Worked out on the phone from the stops too, so the button never stays locked when every stop is done
  /// (the server checks again when the day is ended).
  bool get canEnd {
    final d = day;
    if (d == null) return false;
    if (((d['itemsToClear'] as num?) ?? 0) > 0) return false;   // v0.17.34: items still need the team's answer
    if (d['canEnd'] == true) return true;
    final jobs = d['jobs'];
    if (jobs is! List) return false;
    return jobs.every((j) => j is Map && !const {'Pending', 'Arrived', 'Loading'}.contains(j['status']));
  }

  /// The team was let in: loading starts (ends the waiting time).
  Future<void> startLoading(String jobId) async {
    await Api.post('/api/fleet/jobs/$jobId/loading');
    await refresh();
  }

  /// Every call to a donor from the app is counted, then the phone dials.
  Future<void> logCall(String jobId) async {
    try { await Api.post('/api/fleet/jobs/$jobId/call'); } catch (_) {}
  }

  /// Reorders the stops still to do: 'nearest' or 'farthest' first.
  /// v0.13.31: the driver picks the donor to go to next (the planned order stays the default)
  Future<void> chooseNext(String jobId) async {
    final r = await Api.post('/api/fleet/day/${day!['id']}/next', {'jobId': jobId});
    if (r is Map) day = Map<String, dynamic>.from(r);
    await LocalDb.put('fleet_day', day);
    notifyListeners();
  }

  // ------------------------------------------------------------ v0.14.4: back to the office to unload (van full)
  /// The trip back to the office that is running now (Driving / Unloading), or null.
  Map<String, dynamic>? get unload => day?['unload'] is Map ? Map<String, dynamic>.from(day!['unload'] as Map) : null;

  Future<void> _unload(String what, [Object? body]) async {
    final r = await Api.post('/api/fleet/day/${day!['id']}/unload$what', body ?? {});
    if (r is Map) day = Map<String, dynamic>.from(r);
    await LocalDb.put('fleet_day', day);
    notifyListeners();
  }
  Future<void> startUnload({String reason = 'Button', String? afterJobId}) => _unload('', {'reason': reason, 'afterJobId': afterJobId});
  Future<void> unloadArrived() => _unload('/arrived');
  Future<void> unloadDone() => _unload('/done');
  Future<void> unloadCancel() => _unload('/cancel');

  /// v0.13.31: a closed donor of the running day is opened again (to go back, add items or change the outcome)
  Future<void> reopen(String jobId) async {
    await Api.post('/api/fleet/jobs/$jobId/reopen', {});
    await refresh();
  }

  Future<void> order(String mode) async {
    final r = await Api.post('/api/fleet/day/${day!['id']}/order', {'mode': mode});
    if (r is Map) day = Map<String, dynamic>.from(r);
    await LocalDb.put('fleet_day', day);
    notifyListeners();
  }

  /// One photo of the items: the groups found (or one empty group to fill in when the AI is not set up).
  /// (AI set up, the groups found, why they were not recognised when that happened)
  Future<(bool, List<Map<String, dynamic>>, String?)> itemPhoto(String jobId, String photoPath, String photoId,
      {String? focus, String? live, String? capUtc, double? capLat, double? capLng}) async {
    // v0.15: a small preview (360 px) goes with the photo, so lists in the portal and the app load fast
    List<int>? thumb;
    try { thumb = await compute(makeThumb, await File(photoPath).readAsBytes()); } catch (_) {}
    final r = Map<String, dynamic>.from(await Api.multipart('/api/fleet/jobs/$jobId/items/photo', {
      'photoId': photoId, if (focus != null && focus.isNotEmpty) 'focus': focus, if (live != null && live.isNotEmpty) 'live': live,
      // v0.15: when and where the photo was taken, so it is saved under the donor the team was really at
      if (capUtc != null) 'capUtc': capUtc, if (capLat != null) 'capLat': '$capLat', if (capLng != null) 'capLng': '$capLng',
    }, photoPath, field: 'photo', bytes: thumb == null ? null : {'thumb': thumb}) as Map);
    return (r['aiReady'] == true, (r['items'] as List).map((e) => Map<String, dynamic>.from(e as Map)).toList(), r['aiMessage'] as String?);
  }

  Future<List<Map<String, dynamic>>> items(String jobId) async =>
      (await Api.get('/api/fleet/jobs/$jobId/items') as List).map((e) => Map<String, dynamic>.from(e as Map)).toList();

  Future<Map<String, dynamic>> updateItem(String id, Map<String, dynamic> change) async =>
      Map<String, dynamic>.from(await Api.put('/api/fleet/items/$id', change) as Map);

  Future<Map<String, dynamic>> addItem(String jobId, Map<String, dynamic> item) async =>
      Map<String, dynamic>.from(await Api.post('/api/fleet/jobs/$jobId/items', item) as Map);

  Future<void> deleteItem(String id) => Api.delete('/api/fleet/items/$id');

  /// v0.13.49: "is this the same item as the one on the other photo?" Returns the stop's items afterwards.
  Future<List<Map<String, dynamic>>> answerDuplicate(String id, bool same) async =>
      ((await Api.post('/api/fleet/items/$id/duplicate', {'same': same})) as List).map((e) => Map<String, dynamic>.from(e as Map)).toList();

  /// A voice note's current state (its text once the server has it).
  Future<Map<String, dynamic>> voice(String id) async => Map<String, dynamic>.from(await Api.get('/api/fleet/voice/$id') as Map);

  /// Uploads a voice note (made on the phone with its own id, so a resend is stored once). Returns the note with its text when ready.
  Future<Map<String, dynamic>> uploadVoice(String path, String voiceId, {String? jobId, String? itemId}) async =>
      Map<String, dynamic>.from(await Api.multipart('/api/fleet/voice', {'voiceId': voiceId, 'jobId': jobId, 'itemId': itemId}, path, field: 'audio') as Map);

  /// Saves the day's branded report on the server (English or Arabic).
  Future<void> generateReport(String dayId, {required bool arabic}) async {
    await Api.post('/api/fleet/days/$dayId/report?lang=${arabic ? 'ar' : 'en'}');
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
              notificationTitle: tr('Tarahum Logistics is recording your working day'),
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
      if (recording && p != null && DateTime.now().difference(p.timestamp).inSeconds > 55) {
        _outbox.add({'utc': DateTime.now().toUtc().toIso8601String(), 'lat': p.latitude, 'lng': p.longitude, 'speedKmh': 0.0, 'accuracyM': p.accuracy});
      }
      await _send();
      if (recording) unawaited(refreshEtas());
      if (!recording) {
        if (p != null && dutyNow && DateTime.now().difference(p.timestamp).inSeconds > 55) {
          _dutyOut.add({'utc': DateTime.now().toUtc().toIso8601String(), 'lat': p.latitude, 'lng': p.longitude, 'speedKmh': 0.0, 'accuracyM': p.accuracy});
        }
        await _sendDuty();
        if (!dutyNow) await _syncGps();   // 16:00: working hours over
      }
    });
  }

  Future<void> _stopStream() async {
    await _sub?.cancel();
    _sub = null;
    _timer?.cancel();
    _timer = null;
  }

  Future<void> _onPosition(Position p) async {
    if (!recording) {
      // v0.13.52: working hours outside the collection day
      if (!dutyNow || p.accuracy > 80) return;
      last = p;
      _dutyOut.add({'utc': p.timestamp.toUtc().toIso8601String(), 'lat': p.latitude, 'lng': p.longitude,
        'speedKmh': p.speed >= 0 ? p.speed * 3.6 : null, 'accuracyM': p.accuracy});
      if (_dutyOut.length % 10 == 0) await LocalDb.put('fleet_duty_out', _dutyOut);
      if (_dutyOut.length >= 30) unawaited(_sendDuty());
      return;
    }
    if (p.accuracy > 80) return;
    unawaited(refreshEtas());   // v0.13.54: while driving, the next donor's time with traffic every 30 s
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

/// v0.15: a small JPEG preview of a photo (runs in the background so the screen stays smooth)
List<int>? makeThumb(List<int> bytes) {
  final im = img.decodeImage(Uint8List.fromList(bytes));
  if (im == null) return null;
  final small = im.width >= im.height ? img.copyResize(im, width: 360) : img.copyResize(im, height: 360);
  return img.encodeJpg(small, quality: 70);
}
