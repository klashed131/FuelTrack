// v0.14.4 (agreed with Faraz Moula, 24 Dec 2026): the way to a donor (or back to the office) inside the app on TomTom's map
// with live traffic, loaded through the Tarahum server so the TomTom key never comes to the phone. The road route is drawn,
// the van moves on it, km and minutes left update as he drives. Google Maps / Apple Maps open the same place when wanted.
// No spoken turn-by-turn (that needs TomTom's paid navigation kit): Google Maps is one tap away for that.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'dart:math' as math;
import 'package:flutter/material.dart' hide Text;
import 'package:flutter_map/flutter_map.dart';
import 'package:geolocator/geolocator.dart';
import 'package:latlong2/latlong.dart';
import 'package:url_launcher/url_launcher.dart';
import '../api.dart';
import '../fleet_service.dart';
import '../i18n.dart';
import 't.dart';
import 'theme.dart';
import 'office_layer.dart';

/// Opens the in-app map when the place has a location; otherwise Google Maps with the map link or address (as before).
Future<void> openNavigation(BuildContext context, Map j, {String? title}) async {
  if (j['lat'] != null && j['lng'] != null) {
    await Navigator.push(context, MaterialPageRoute(builder: (_) => NavMapPage(
        lat: (j['lat'] as num).toDouble(), lng: (j['lng'] as num).toDouble(), name: title ?? '${j['donorName'] ?? ''}', address: j['address'] as String?)));
    return;
  }
  final Uri u = (j['mapLink'] ?? '') != ''
      ? Uri.parse(j['mapLink'] as String)
      : Uri.parse('https://www.google.com/maps/dir/?api=1&destination=${Uri.encodeComponent('${j['address'] ?? ''}')}&travelmode=driving');
  await launchUrl(u, mode: LaunchMode.externalApplication);
}

class NavMapPage extends StatefulWidget {
  final double lat, lng;
  final String name;
  final String? address;
  const NavMapPage({super.key, required this.lat, required this.lng, required this.name, this.address});
  @override
  State<NavMapPage> createState() => _NavMapPageState();
}

class _NavMapPageState extends State<NavMapPage> {
  final _map = MapController();
  bool _tomtom = false, _traffic = true, _follow = true, _loading = true, _ready = false;
  List<LatLng> _route = [];
  List<double> _cum = [];   // km from the start of the route to each point
  double? _routeKm, _routeMin, _delayMin;
  String? _source, _error;
  Position? _here;
  StreamSubscription<Position>? _sub;
  Timer? _timer;
  DateTime _lastFetch = DateTime(2000);

  LatLng get _dest => LatLng(widget.lat, widget.lng);

  /// The day's other donors with a pin: (place, name, "x km · y min" from the van, done).
  List<(LatLng, String, String?, bool)> _others(LatLng? here) {
    final jobs = ((FleetService.I.day?['jobs'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e as Map));
    final out = <(LatLng, String, String?, bool)>[];
    for (final j in jobs) {
      if (j['lat'] == null || j['lng'] == null) continue;
      final p = LatLng((j['lat'] as num).toDouble(), (j['lng'] as num).toDouble());
      if ((p.latitude - widget.lat).abs() < 1e-5 && (p.longitude - widget.lng).abs() < 1e-5) continue;
      final done = ['Collected', 'Cancelled', 'Rejected', 'NotAvailable', 'Rescheduled'].contains(j['status']);
      String? far;
      if (here != null && !done) {
        final km = const Distance().as(LengthUnit.Meter, here, p) / 1000 * 1.3;
        far = '≈ ${km.toStringAsFixed(1)} km · ${(km / 38 * 60).round()} ${tr('min')}';
      }
      final n = '${j['donorName'] ?? ''}'.split(' ').take(2).join(' ');
      out.add((p, n, far, done));
    }
    return out;
  }

  @override
  void initState() {
    super.initState();
    _start();
  }

  Future<void> _start() async {
    try { _tomtom = ((await Api.get('/api/map/info')) as Map)['tomtom'] == true; } catch (_) {}
    _here = FleetService.I.last ?? await Geolocator.getLastKnownPosition();
    try { _here = await Geolocator.getCurrentPosition(locationSettings: const LocationSettings(accuracy: LocationAccuracy.high, timeLimit: Duration(seconds: 8))); } catch (_) {}
    await _fetch();
    _sub = Geolocator.getPositionStream(locationSettings: const LocationSettings(accuracy: LocationAccuracy.bestForNavigation, distanceFilter: 8)).listen(_onPos);
    _timer = Timer.periodic(const Duration(seconds: 60), (_) => _fetch());   // fresh traffic every minute
  }

  @override
  void dispose() {
    _sub?.cancel();
    _timer?.cancel();
    super.dispose();
  }

  Future<void> _fetch() async {
    final h = _here;
    if (h == null) { setState(() { _loading = false; _error = tr('Waiting for your location…'); }); return; }
    _lastFetch = DateTime.now();
    try {
      final r = Map<String, dynamic>.from(await Api.get('/api/map/route?fromLat=${h.latitude}&fromLng=${h.longitude}&toLat=${widget.lat}&toLng=${widget.lng}') as Map);
      final pts = (r['points'] as List).map((p) => LatLng((p[0] as num).toDouble(), (p[1] as num).toDouble())).toList();
      final cum = <double>[0];
      for (var i = 1; i < pts.length; i++) {
        cum.add(cum.last + Geolocator.distanceBetween(pts[i - 1].latitude, pts[i - 1].longitude, pts[i].latitude, pts[i].longitude) / 1000);
      }
      if (!mounted) return;
      setState(() {
        _route = pts; _cum = cum; _routeKm = (r['km'] as num?)?.toDouble(); _routeMin = (r['minutes'] as num?)?.toDouble();
        _delayMin = (r['delayMinutes'] as num?)?.toDouble(); _source = r['source'] as String?; _error = null; _loading = false;
      });
      if (!_ready) { _ready = true; _fit(); }
    } catch (e) {
      if (mounted) setState(() { _loading = false; _error = tr('The route could not be loaded. Use Google Maps.'); });
    }
  }

  void _fit() {
    final pts = [..._route, _dest, if (_here != null) LatLng(_here!.latitude, _here!.longitude)];
    if (pts.length < 2) return;
    try { _map.fitCamera(CameraFit.bounds(bounds: LatLngBounds.fromPoints(pts), padding: const EdgeInsets.fromLTRB(40, 60, 40, 220), maxZoom: 16)); } catch (_) {}
  }

  void _onPos(Position p) {
    if (!mounted) return;
    setState(() => _here = p);
    if (_follow) {
      try { _map.move(LatLng(p.latitude, p.longitude), math.max(_map.camera.zoom, 15)); } catch (_) {}
    }
    // off the drawn route by more than 120 m: ask for a new route (at most every 20 s)
    if (_route.isNotEmpty && _nearest(p).$2 > 120 && DateTime.now().difference(_lastFetch).inSeconds > 20) _fetch();
  }

  /// (index of the nearest route point, metres away)
  (int, double) _nearest(Position p) {
    var best = 0; var bd = double.infinity;
    for (var i = 0; i < _route.length; i++) {
      final d = Geolocator.distanceBetween(p.latitude, p.longitude, _route[i].latitude, _route[i].longitude);
      if (d < bd) { bd = d; best = i; }
    }
    return (best, bd);
  }

  (double km, int min)? get _left {
    if (_route.length < 2 || _routeKm == null) return null;
    final h = _here;
    if (h == null) return (_routeKm!, (_routeMin ?? 0).round());
    final (i, _) = _nearest(h);
    final total = _cum.last <= 0 ? 1.0 : _cum.last;
    final km = (_cum.last - _cum[i]) * (_routeKm! / total);
    final min = (_routeMin ?? 0) * (km / (_routeKm! <= 0 ? 1 : _routeKm!));
    return (km, min.round());
  }

  Future<void> _google() => launchUrl(Uri.parse('https://www.google.com/maps/dir/?api=1&destination=${widget.lat},${widget.lng}&travelmode=driving'),
      mode: LaunchMode.externalApplication);
  Future<void> _apple() => launchUrl(Uri.parse('https://maps.apple.com/?daddr=${widget.lat},${widget.lng}&dirflg=d'), mode: LaunchMode.externalApplication);

  @override
  Widget build(BuildContext context) {
    final here = _here == null ? null : LatLng(_here!.latitude, _here!.longitude);
    final left = _left;
    final base = Api.baseUrl ?? '';
    final headers = Api.authHeaders;
    final passed = here == null || _route.isEmpty ? <LatLng>[] : _route.sublist(0, _nearest(_here!).$1 + 1);
    final ahead = here == null || _route.isEmpty ? _route : _route.sublist(_nearest(_here!).$1);
    return Scaffold(
      appBar: AppBar(title: Text(widget.name, overflow: TextOverflow.ellipsis), actions: [
        if (_tomtom) IconButton(
          tooltip: tr('Traffic'),
          onPressed: () => setState(() => _traffic = !_traffic),
          icon: Icon(Icons.traffic_outlined, color: _traffic ? Brand.bad : Brand.ink2)),
      ]),
      body: Stack(children: [
        FlutterMap(
          mapController: _map,
          options: MapOptions(
            initialCenter: here ?? _dest,
            initialZoom: 14,
            interactionOptions: const InteractionOptions(flags: InteractiveFlag.all & ~InteractiveFlag.rotate),
            onPositionChanged: (camera, hasGesture) { if (hasGesture && _follow) setState(() => _follow = false); },
          ),
          children: [
            if (_tomtom)
              TileLayer(urlTemplate: '$base/api/map/tile/basic/{z}/{x}/{y}.png', tileProvider: NetworkTileProvider(headers: headers),
                  userAgentPackageName: 'ae.tarahum.fueltrack', maxZoom: 20)
            else
              TileLayer(urlTemplate: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png', userAgentPackageName: 'ae.tarahum.fueltrack', maxZoom: 19),
            if (_tomtom && _traffic)
              TileLayer(urlTemplate: '$base/api/map/tile/traffic/{z}/{x}/{y}.png', tileProvider: NetworkTileProvider(headers: headers),
                  userAgentPackageName: 'ae.tarahum.fueltrack', maxZoom: 20),
            const OfficeLayer(),
            if (passed.length >= 2) PolylineLayer(polylines: [Polyline(points: passed, strokeWidth: 6, color: const Color(0xFF94A3B8))]),
            if (ahead.length >= 2) PolylineLayer(polylines: [
              Polyline(points: ahead, strokeWidth: 10, color: Colors.white),
              Polyline(points: ahead, strokeWidth: 6, color: Brand.primary),
            ]),
            // v0.17.34 (asked 28 Dec 2026): the day's other donors too, with their name and how far they are from the van (as in the portal)
            MarkerLayer(markers: [
              for (final j in _others(here))
                Marker(point: j.$1, width: 150, height: 58, alignment: Alignment.topCenter, child: Column(mainAxisSize: MainAxisSize.min, children: [
                  Container(padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 2),
                    decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(8), boxShadow: const [BoxShadow(color: Colors.black26, blurRadius: 4)]),
                    child: Column(mainAxisSize: MainAxisSize.min, children: [
                      Text(j.$2, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontSize: 11, fontWeight: FontWeight.w800, color: j.$4 ? Brand.ok : Brand.ink)),
                      if (j.$3 != null) Text(j.$3!, style: const TextStyle(fontSize: 10, color: Brand.primary, fontWeight: FontWeight.w700)),
                    ])),
                  Icon(j.$4 ? Icons.check_circle : Icons.location_on, size: 22, color: j.$4 ? Brand.ok : const Color(0xFFF59E0B)),
                ])),
              Marker(point: _dest, width: 160, height: 72, alignment: Alignment.topCenter,
                  child: Column(mainAxisSize: MainAxisSize.min, children: [
                    Container(padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3), decoration: BoxDecoration(color: Brand.bad, borderRadius: BorderRadius.circular(8)),
                        child: Text(widget.name, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(color: Colors.white, fontSize: 12, fontWeight: FontWeight.w800))),
                    const Icon(Icons.location_on, color: Brand.bad, size: 40),
                  ])),
              if (here != null)
                Marker(point: here, width: 40, height: 40, child: Transform.rotate(
                  angle: ((_here!.heading.isFinite && _here!.heading >= 0) ? _here!.heading : 0) * math.pi / 180,
                  child: Container(
                    decoration: BoxDecoration(color: Brand.primary, shape: BoxShape.circle, border: Border.all(color: Colors.white, width: 3),
                        boxShadow: const [BoxShadow(color: Colors.black38, blurRadius: 8)]),
                    child: const Icon(Icons.navigation, color: Colors.white, size: 20)))),
            ]),
            Align(alignment: Alignment.bottomLeft, child: Padding(
              padding: const EdgeInsets.only(left: 6, bottom: 200),
              child: Text(_tomtom ? '© TomTom' : '© OpenStreetMap', style: const TextStyle(fontSize: 10, color: Colors.black54)))),
          ],
        ),
        if (!_follow)
          Positioned(right: 14, bottom: 210, child: FloatingActionButton.small(
            heroTag: 'recenter',
            onPressed: () { setState(() => _follow = true); if (here != null) _map.move(here, math.max(_map.camera.zoom, 15)); },
            child: const Icon(Icons.my_location))),
        Positioned(left: 12, right: 12, bottom: 12, child: SafeArea(top: false, child: Panel(
          padding: const EdgeInsets.all(14),
          child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(widget.name, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 17)),
            if ((widget.address ?? '') != '') Text(widget.address!, style: const TextStyle(color: Brand.ink2, fontSize: 13), maxLines: 1, overflow: TextOverflow.ellipsis),
            const SizedBox(height: 6),
            if (_loading) const LinearProgressIndicator()
            else if (_error != null) Text(_error!, style: const TextStyle(color: Brand.warn))
            else if (left != null) Row(children: [
              Text(left.$1 < 1 ? '${(left.$1 * 1000).round()} m' : '${left.$1.toStringAsFixed(1)} km',
                  style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800, color: Brand.primary)),
              const SizedBox(width: 12),
              Text('${left.$2} ${tr('min')}', style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800)),
              const SizedBox(width: 10),
              Expanded(child: Text(
                _source == 'TomTom' ? ((_delayMin ?? 0) >= 1 ? '${tr('with traffic')} (+${_delayMin!.round()} ${tr('min')})' : tr('with traffic')) : tr('estimate'),
                style: TextStyle(color: (_delayMin ?? 0) >= 5 ? Brand.bad : Brand.ink2, fontSize: 12.5))),
            ]),
            const SizedBox(height: 10),
            Row(children: [
              Expanded(child: FilledButton.icon(onPressed: _google, icon: const Icon(Icons.navigation_outlined), label: const Text('Google Maps'))),
              const SizedBox(width: 8),
              Expanded(child: OutlinedButton.icon(onPressed: _apple, icon: const Icon(Icons.map_outlined), label: const Text('Apple Maps'))),
            ]),
          ]),
        ))),
      ]),
    );
  }
}
