// v0.15 (agreed with Faraz Moula, 24 Dec 2026), Phase 2 for staff with their own or a Tarahum car:
//  - working days 07:00-16:00: a drive the motion sensor noticed with no trip recorded -> "Was it Tarahum work?" on the phone
//    (add it as a missed trip, or mark it personal); while driving with no trip -> "Driving for Tarahum? Start the trip."
//  - days off: only a reminder to record any Tarahum trip. No location is recorded or sent for any of this.
// Runs only after the person has signed clause 7.1A of the staff agreement. (c) 2026 Faraz Moula. All rights reserved.
import 'dart:io';
import 'package:flutter/foundation.dart';
import 'package:ft_vision/ft_vision.dart';
import 'app_state.dart';
import 'db.dart';
import 'fleet_service.dart';
import 'trip_service.dart';

class DriveDetector extends ChangeNotifier {
  static final I = DriveDetector._();
  DriveDetector._();

  /// Keep the phone's "wake me when I move" watch on (the reminders need the app awake). No location is kept for it.
  static bool get wantWake => Platform.isIOS && FleetService.I.driveReminders && AppState.I.vehicles.isNotEmpty && FleetService.I.role != 'Driver';

  /// Drives waiting for an answer: {from, to} (UTC ISO)
  List<Map<String, dynamic>> pending = [];
  DateTime _last = DateTime(2000);

  static bool _workDay(DateTime local) => local.weekday >= DateTime.monday && local.weekday <= DateTime.friday;
  static DateTime _dubai(DateTime utc) => utc.toUtc().add(const Duration(hours: 4));

  Future<void> load() async {
    final p = await LocalDb.get('drives_pending');
    if (p is List) pending = p.map((e) => Map<String, dynamic>.from(e as Map)).toList();
    notifyListeners();
  }

  /// Called when the app starts, comes to the front, or is woken by the phone moving.
  Future<void> check({bool force = false}) async {
    if (!Platform.isIOS) return;
    if (!wantWake) return;
    if (!force && DateTime.now().difference(_last).inSeconds < 50) return;
    _last = DateTime.now();
    final now = DateTime.now();
    final drives = await FtVision.motionDrives(now.subtract(const Duration(hours: 30)), now);
    if (drives.isEmpty) return;
    final seen = ((await LocalDb.get('drives_seen') as List?)?.cast<String>() ?? <String>[]).toSet();
    final trips = await _tripTimes(now.subtract(const Duration(hours: 31)));
    var changed = false;
    for (final (from, to) in drives) {
      final key = '${from.millisecondsSinceEpoch ~/ 60000}';
      final ongoing = now.difference(to).inMinutes < 3;
      final dl = _dubai(from.toUtc()), dlEnd = _dubai(to.toUtc());
      final recorded = TripService.I.running || trips.any((t) => t.$1.isBefore(to.add(const Duration(minutes: 3))) && t.$2.isAfter(from.subtract(const Duration(minutes: 3))));
      if (recorded) continue;
      final inHours = _workDay(dl) && (dl.hour >= 7 && dl.hour < 16 || dlEnd.hour >= 7 && dlEnd.hour < 16);
      if (ongoing) {
        // driving right now with no trip: one nudge every 45 minutes in working hours
        if (inHours) {
          final last = DateTime.tryParse('${await LocalDb.get('drives_nudge') ?? ''}');
          if (last == null || now.difference(last).inMinutes >= 45) {
            await LocalDb.put('drives_nudge', now.toIso8601String());
            await Notify.show(410, 'Driving for Tarahum?', 'If this drive is for Tarahum work, start the trip in Tarahum Logistics.');
          }
        }
        continue;
      }
      if (seen.contains(key)) continue;
      seen.add(key);
      if (inHours && to.difference(from).inMinutes >= 5) {
        pending.add({'from': from.toUtc().toIso8601String(), 'to': to.toUtc().toIso8601String()});
        changed = true;
        await Notify.show(411, 'A drive with no trip recorded',
            'You drove ${_hm(dl)}-${_hm(dlEnd)} and no trip was recorded. Was it Tarahum work? Open the app to add it or mark it personal.');
      } else if (!_workDay(dl)) {
        // day off: a reminder only, once a day
        final day = '${dl.year}-${dl.month}-${dl.day}';
        if (await LocalDb.get('drives_offday') != day) {
          await LocalDb.put('drives_offday', day);
          await Notify.show(412, 'Day off', 'If you drove for Tarahum today, record it as a missed trip within 3 days.');
        }
      }
    }
    await LocalDb.put('drives_seen', seen.length > 400 ? seen.toList().sublist(seen.length - 400) : seen.toList());
    // older than 3 days can't be added as a missed trip any more
    pending.removeWhere((p) => DateTime.now().toUtc().difference(DateTime.parse('${p['from']}')).inDays >= 3);
    if (changed) { await LocalDb.put('drives_pending', pending); notifyListeners(); }
  }

  Future<void> answer(Map<String, dynamic> d) async {
    pending.removeWhere((p) => p['from'] == d['from']);
    await LocalDb.put('drives_pending', pending);
    notifyListeners();
  }

  static String _hm(DateTime d) => '${d.hour.toString().padLeft(2, '0')}:${d.minute.toString().padLeft(2, '0')}';

  Future<List<(DateTime, DateTime)>> _tripTimes(DateTime since) async {
    try {
      final d = await LocalDb.db;
      final rows = await d.query('trips', columns: ['start_utc', 'end_utc'], where: 'start_utc >= ?', whereArgs: [since.toUtc().toIso8601String()]);
      return rows.map((r) {
        final a = DateTime.tryParse('${r['start_utc']}');
        final b = DateTime.tryParse('${r['end_utc'] ?? ''}') ?? DateTime.now();
        return a == null ? null : (a, b);
      }).whereType<(DateTime, DateTime)>().toList();
    } catch (_) { return []; }
  }
}
