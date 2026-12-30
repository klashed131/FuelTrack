import 'package:flutter/material.dart' hide Text;
import 't.dart';
import 'package:flutter_map/flutter_map.dart';
import 'package:latlong2/latlong.dart';
import '../geo.dart';
import 'theme.dart';
import 'office_layer.dart';

class MapStop {
  final double lat, lng;
  final String? name;
  MapStop(this.lat, this.lng, this.name);
}

/// Route map used on the live trip screen, the trip summary and trip details.
/// Free OpenStreetMap data (CARTO map style).
class TripMap extends StatelessWidget {
  final List<TrackPoint> points;
  final List<MapStop> stops;
  final LatLng? current;          // live position (blue dot)
  final bool showEnd;             // red end marker on the last point
  final MapController? controller;
  final bool interactive;
  const TripMap({super.key, required this.points, this.stops = const [], this.current, this.showEnd = false, this.controller, this.interactive = true});

  @override
  Widget build(BuildContext context) {
    final line = points.where((p) => p.acc == null || p.acc! <= 60).map((p) => LatLng(p.lat, p.lng)).toList();
    final all = [...line, if (current != null) current!, ...stops.map((s) => LatLng(s.lat, s.lng))];
    final distinct = all.toSet().length >= 2;
    final center = current ?? (line.isNotEmpty ? line.last : const LatLng(25.2048, 55.2708)); // Dubai if nothing yet
    return FlutterMap(
      mapController: controller,
      options: MapOptions(
        initialCenter: center,
        initialZoom: 15,
        initialCameraFit: distinct ? CameraFit.bounds(bounds: LatLngBounds.fromPoints(all), padding: const EdgeInsets.all(48), maxZoom: 17) : null,
        interactionOptions: InteractionOptions(flags: interactive ? InteractiveFlag.all & ~InteractiveFlag.rotate : InteractiveFlag.none),
      ),
      children: [
        TileLayer(
          // OpenStreetMap standard streets (free, no key; identifies the app as their policy asks)
          urlTemplate: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
          userAgentPackageName: 'ae.tarahum.fueltrack',
          maxZoom: 19,
        ),
        const OfficeLayer(),
        if (line.length >= 2)
          PolylineLayer(polylines: [
            Polyline(points: line, strokeWidth: 7, color: Colors.white),
            Polyline(points: line, strokeWidth: 4.5, color: Brand.primary),
          ]),
        MarkerLayer(markers: [
          if (line.isNotEmpty) _dot(line.first, Brand.ok, 'Start'),
          for (final s in stops) _pin(LatLng(s.lat, s.lng), s.name),
          if (showEnd && line.length >= 2) _dot(line.last, Brand.bad, 'End'),
          if (current != null)
            Marker(point: current!, width: 30, height: 30, child: Container(
              decoration: BoxDecoration(color: Brand.primary, shape: BoxShape.circle, border: Border.all(color: Colors.white, width: 4),
                  boxShadow: const [BoxShadow(color: Colors.black26, blurRadius: 8)]))),
        ]),
        const Align(
          alignment: Alignment.bottomLeft,
          child: Padding(padding: EdgeInsets.all(4),
              child: Text('© OpenStreetMap contributors', style: TextStyle(fontSize: 9, color: Colors.black54))),
        ),
      ],
    );
  }

  Marker _dot(LatLng p, Color c, String label) => Marker(point: p, width: 22, height: 22,
      child: Tooltip(message: label, child: Container(decoration: BoxDecoration(color: c, shape: BoxShape.circle, border: Border.all(color: Colors.white, width: 3)))));

  Marker _pin(LatLng p, String? name) => Marker(point: p, width: 36, height: 36, alignment: Alignment.topCenter,
      child: Tooltip(message: name ?? 'Stop', child: const Icon(Icons.location_on, color: Color(0xFFF59E0B), size: 36)));
}
