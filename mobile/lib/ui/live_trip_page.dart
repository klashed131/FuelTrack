import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import 'package:flutter_map/flutter_map.dart';
import 'package:latlong2/latlong.dart';
import '../trip_service.dart';
import 'theme.dart';
import 'trip_map.dart';

/// Full-screen live map while a trip is running. Follows the car; the route draws itself as you drive.
class LiveTripPage extends StatefulWidget {
  final Future<void> Function() onStop;
  const LiveTripPage({super.key, required this.onStop});
  @override
  State<LiveTripPage> createState() => _LiveTripPageState();
}

class _LiveTripPageState extends State<LiveTripPage> {
  final _map = MapController();
  bool _follow = true;
  bool _ready = false;

  @override
  void initState() {
    super.initState();
    TripService.I.addListener(_onUpdate);
  }

  @override
  void dispose() {
    TripService.I.removeListener(_onUpdate);
    super.dispose();
  }

  void _onUpdate() {
    if (!mounted) return;
    if (!TripService.I.running) { Navigator.maybePop(context); return; }
    setState(() {});
    final p = TripService.I.lastPosition;
    if (_follow && _ready && p != null) {
      _map.move(LatLng(p.latitude, p.longitude), _map.camera.zoom < 13 ? 15 : _map.camera.zoom);
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = TripService.I;
    if (!t.running) return const Scaffold(body: Center(child: Text('No trip running')));
    final p = t.lastPosition;
    final start = DateTime.tryParse(t.active!['start_utc'] as String? ?? '')?.toLocal();
    final mins = start == null ? 0 : DateTime.now().difference(start).inMinutes;
    final speed = p == null || p.speed < 0 ? null : p.speed * 3.6;
    return Scaffold(
      // SizedBox.expand: the layers always cover the whole screen (a Scaffold body is only *allowed* to be full height)
      body: SizedBox.expand(child: Stack(children: [
        Positioned.fill(child: Listener(
          onPointerDown: (_) { if (_follow) setState(() => _follow = false); },
          child: TripMap(
            controller: _map,
            points: t.track,
            current: p == null ? null : LatLng(p.latitude, p.longitude),
            stops: t.stops.map((s) => MapStop((s['lat'] as num).toDouble(), (s['lng'] as num).toDouble(), s['place'] as String?)).toList(),
          ),
        )),
        // Top: back + figures
        Positioned(top: 0, left: 0, right: 0, child: SafeArea(bottom: false, child: Padding(
          padding: const EdgeInsets.all(12),
          child: Row(children: [
            _round(Icons.arrow_back, () => Navigator.pop(context)),
            const SizedBox(width: 10),
            Expanded(child: Container(
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 10),
              decoration: BoxDecoration(color: Brand.navy.withOpacity(.92), borderRadius: BorderRadius.circular(16)),
              child: Row(mainAxisAlignment: MainAxisAlignment.spaceBetween, children: [
                _stat('${km1(t.liveKm)} km', 'distance'),
                _stat('${mins ~/ 60}h ${mins % 60}m', 'time'),
                _stat(speed == null ? '—' : speed.toStringAsFixed(0), 'km/h'),
                _stat('${t.stops.length}', 'stops'),
              ]),
            )),
          ]),
        ))),
        // Re-centre
        if (!_follow)
          Positioned(right: 16, bottom: 110 + MediaQuery.of(context).padding.bottom, child: _round(Icons.my_location, () {
            setState(() => _follow = true);
            if (p != null) _map.move(LatLng(p.latitude, p.longitude), 16);
          })),
        // Bottom: stop
        Positioned(left: 16, right: 16, bottom: 0, child: SafeArea(top: false, child: Padding(
          padding: const EdgeInsets.only(bottom: 12),
          child: FilledButton.icon(
            onPressed: () async {
              Navigator.pop(context);
              await widget.onStop();
            },
            icon: const Icon(Icons.stop_rounded, size: 28),
            style: FilledButton.styleFrom(backgroundColor: Brand.bad, minimumSize: const Size.fromHeight(58)),
            label: const Text('Stop trip', style: TextStyle(fontSize: 18)),
          ),
        ))),
      ])),
    );
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    WidgetsBinding.instance.addPostFrameCallback((_) => _ready = true);
  }

  Widget _stat(String v, String l) => Column(mainAxisSize: MainAxisSize.min, children: [
        Text(v, style: const TextStyle(color: Colors.white, fontSize: 18, fontWeight: FontWeight.w700)),
        Text(l, style: const TextStyle(color: Colors.white60, fontSize: 11)),
      ]);

  Widget _round(IconData icon, VoidCallback onTap) => Material(
        color: Colors.white, shape: const CircleBorder(), elevation: 3,
        child: InkWell(customBorder: const CircleBorder(), onTap: onTap, child: Padding(padding: const EdgeInsets.all(12), child: Icon(icon, color: Brand.ink))),
      );
}
