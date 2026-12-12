import 'dart:math';

class TrackPoint {
  final DateTime t;
  final double lat, lng;
  final double? acc;
  TrackPoint(this.t, this.lat, this.lng, [this.acc]);
}

double haversineKm(double lat1, double lng1, double lat2, double lng2) {
  double rad(double d) => d * pi / 180;
  final dLat = rad(lat2 - lat1), dLng = rad(lng2 - lng1);
  final a = sin(dLat / 2) * sin(dLat / 2) + cos(rad(lat1)) * cos(rad(lat2)) * sin(dLng / 2) * sin(dLng / 2);
  return 2 * 6371.0088 * asin(min(1.0, sqrt(a)));
}

/// Same clean-up as the server: skips inaccurate points, impossible jumps and parked "drift".
/// Top speed and average moving speed (km/h) from saved GPS points (columns t, speed, acc).
/// Same rules as the server: inaccurate points ignored, top speed must show on two points in a row.
({double? max, double? avg}) speedStats(List<Map<String, Object?>> rows) {
  final pts = rows.where((r) {
    final v = (r['speed'] as num?)?.toDouble();
    final a = (r['acc'] as num?)?.toDouble() ?? 0;
    return v != null && v >= 0 && v <= 250 && a <= 30;
  }).toList();
  if (pts.isEmpty) return (max: null, avg: null);
  double sp(Map<String, Object?> r) => (r['speed'] as num).toDouble();
  double top = pts.length == 1 ? sp(pts.first) : 0;
  for (var i = 1; i < pts.length; i++) {
    final both = min(sp(pts[i - 1]), sp(pts[i]));
    if (both > top) top = both;
  }
  final moving = pts.map(sp).where((v) => v > 5).toList();
  return (max: top, avg: moving.isEmpty ? null : moving.reduce((a, b) => a + b) / moving.length);
}

/// Same rules as [trackKm], but adds one point at a time (used while driving).
class TrackMeter {
  TrackPoint? _last;
  double km = 0;
  void reset() { _last = null; km = 0; }
  void add(TrackPoint p) {
    if (p.acc != null && p.acc! > 50) return;
    final last = _last;
    if (last == null) { _last = p; return; }
    final step = haversineKm(last.lat, last.lng, p.lat, p.lng);
    final hours = p.t.difference(last.t).inMilliseconds / 3600000.0;
    if (hours <= 0) return;
    if (step / hours > 220) return;
    final noiseM = max(15.0, max(last.acc ?? 0, p.acc ?? 0));
    if (step * 1000 < noiseM) return;
    km += step;
    _last = p;
  }
}

double trackKm(List<TrackPoint> points) {
  final pts = [...points]..sort((a, b) => a.t.compareTo(b.t));
  TrackPoint? last;
  double km = 0;
  for (final p in pts) {
    if (p.acc != null && p.acc! > 50) continue;
    if (last == null) { last = p; continue; }
    final step = haversineKm(last.lat, last.lng, p.lat, p.lng);
    final hours = p.t.difference(last.t).inMilliseconds / 3600000.0;
    if (hours <= 0) continue;
    if (step / hours > 220) continue;
    final noiseM = max(15.0, max(last.acc ?? 0, p.acc ?? 0));
    if (step * 1000 < noiseM) continue;
    km += step;
    last = p;
  }
  return km;
}
