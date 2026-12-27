// v0.17.21: the Tarahum office on every map in the app — its logo and the "at the office" circle (500 m by default).
// The location comes from the server (Settings → Tarahum office location). (c) 2026 Faraz Moula. All rights reserved.
import 'package:flutter/material.dart' hide Text;
import 'package:flutter_map/flutter_map.dart';
import 'package:latlong2/latlong.dart';
import 't.dart';
import '../api.dart';
import '../i18n.dart';

class Office {
  static final ValueNotifier<(LatLng, double)?> where = ValueNotifier(null);
  static Future<void>? _loading;
  static Future<void> load() => _loading ??= () async {
        try {
          final o = await Api.get('/api/office');
          if (o is Map && o['lat'] is num && o['lng'] is num) {
            where.value = (LatLng((o['lat'] as num).toDouble(), (o['lng'] as num).toDouble()), ((o['radiusM'] as num?) ?? 500).toDouble());
          }
        } catch (_) { _loading = null; }
      }();
}

/// Put as a child of any FlutterMap (after the tiles).
class OfficeLayer extends StatefulWidget {
  const OfficeLayer({super.key});
  @override
  State<OfficeLayer> createState() => _OfficeLayerState();
}

class _OfficeLayerState extends State<OfficeLayer> {
  @override
  void initState() { super.initState(); Office.load(); }

  @override
  Widget build(BuildContext context) => ValueListenableBuilder<(LatLng, double)?>(
        valueListenable: Office.where,
        builder: (_, o, __) {
          if (o == null) return const SizedBox.shrink();
          final (p, r) = o;
          return Stack(children: [
            CircleLayer(circles: [CircleMarker(point: p, radius: r, useRadiusInMeter: true, color: const Color(0x126366F1), borderColor: const Color(0xFF4F46E5), borderStrokeWidth: 1.5)]),
            MarkerLayer(markers: [
              Marker(point: p, width: 150, height: 40, child: Tooltip(
                message: tr('Tarahum office'),
                child: Row(mainAxisAlignment: MainAxisAlignment.center, children: [
                  Container(width: 32, height: 32, padding: const EdgeInsets.all(3),
                      decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(9), border: Border.all(color: const Color(0xFF4F46E5), width: 2),
                          boxShadow: const [BoxShadow(color: Colors.black26, blurRadius: 6)]),
                      child: Image.asset('assets/brand/emblem.png')),
                  const SizedBox(width: 4),
                  Flexible(child: Container(padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 3),
                      decoration: BoxDecoration(color: Colors.white.withOpacity(.92), borderRadius: BorderRadius.circular(7)),
                      child: Text('Tarahum office', overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 11, fontWeight: FontWeight.w700, color: Color(0xFF1E1B4B))))),
                ]),
              )),
            ]),
          ]);
        },
      );
}
