import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import 'package:intl/intl.dart';
import '../db.dart';
import '../geo.dart';
import 'theme.dart';
import 'trip_map.dart';

/// A past trip from this phone: route map, stops and figures.
class TripDetailPage extends StatefulWidget {
  final Map<String, Object?> trip;
  const TripDetailPage({super.key, required this.trip});
  @override
  State<TripDetailPage> createState() => _TripDetailPageState();
}

class _TripDetailPageState extends State<TripDetailPage> {
  List<TrackPoint>? _points;
  List<Map<String, Object?>> _stops = [];
  ({double? max, double? avg}) _speed = (max: null, avg: null);

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final d = await LocalDb.db;
    final id = widget.trip['id'];
    final pts = await d.query('points', where: 'trip_id = ?', whereArgs: [id], orderBy: 't');
    _stops = await d.query('stops', where: 'trip_id = ?', whereArgs: [id], orderBy: 'arrived');
    _speed = speedStats(pts);
    setState(() => _points = pts.map((p) => TrackPoint(DateTime.parse(p['t'] as String), p['lat'] as double, p['lng'] as double, p['acc'] as double?)).toList());
  }

  @override
  Widget build(BuildContext context) {
    final t = widget.trip;
    final start = DateTime.tryParse(t['start_utc'] as String? ?? '')?.toLocal();
    final end = DateTime.tryParse(t['end_utc'] as String? ?? '')?.toLocal();
    final km = (t['odo_km'] as num?)?.toDouble() ?? (t['gps_km'] as num?)?.toDouble();
    return Scaffold(
      appBar: AppBar(title: Text(start == null ? 'Trip' : DateFormat('d MMM, HH:mm').format(start))),
      body: ListView(padding: const EdgeInsets.all(16), children: [
        ClipRRect(
          borderRadius: BorderRadius.circular(18),
          child: SizedBox(height: 320, child: _points == null
              ? const Center(child: CircularProgressIndicator())
              : TripMap(points: _points!, showEnd: true,
                  stops: _stops.map((s) => MapStop((s['lat'] as num).toDouble(), (s['lng'] as num).toDouble(), s['place'] as String?)).toList())),
        ),
        const SizedBox(height: 14),
        Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text([t['start_place'] ?? 'Start', ..._stops.map((s) => s['place'] ?? 'Stop'), t['end_place'] ?? 'End'].join('  →  '),
              style: const TextStyle(fontWeight: FontWeight.w600, height: 1.4)),
          const SizedBox(height: 8),
          Text('${start == null ? '' : DateFormat.Hm().format(start)} – ${end == null ? '' : DateFormat.Hm().format(end)}'
              '${t['purpose'] == null ? '' : ' · ${t['purpose']}'}', style: const TextStyle(color: Brand.ink2)),
        ])),
        const SizedBox(height: 12),
        Row(children: [
          Expanded(child: _fig('${km1(km)} km', 'Distance')),
          const SizedBox(width: 10),
          Expanded(child: _fig('${km1(t['litres'] as num?)} L', 'Fuel')),
          const SizedBox(width: 10),
          Expanded(child: _fig(aed(t['cost'] as num?), 'AED')),
        ]),
        const SizedBox(height: 10),
        Row(children: [
          Expanded(child: _fig(_speed.max == null ? '—' : '${_speed.max!.toStringAsFixed(0)} km/h', 'Top speed')),
          const SizedBox(width: 10),
          Expanded(child: _fig(_speed.avg == null ? '—' : '${_speed.avg!.toStringAsFixed(0)} km/h', 'Average while moving')),
        ]),
        const SizedBox(height: 8),
        Text('Odometer ${km1(t['odo_km'] as num?)} km · GPS ${km1(t['gps_km'] as num?)} km · ${(t['synced'] as int? ?? 0) == 1 ? 'sent to office ✓' : 'waiting to send'}',
            style: const TextStyle(color: Brand.ink2, fontSize: 13)),
      ]),
    );
  }

  Widget _fig(String v, String l) => Panel(padding: const EdgeInsets.all(14), child: Column(children: [
        Text(v, style: const TextStyle(fontSize: 19, fontWeight: FontWeight.w700)),
        Text(l, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
      ]));
}
