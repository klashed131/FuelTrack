import 'dart:math';
import 'package:ft_vision/ft_vision.dart';

enum OcrConfidence { none, low, medium, high }

class OdometerResult {
  final double? value;
  final OcrConfidence confidence;
  final double? expected;
  final String message;
  OdometerResult(this.value, this.confidence, this.expected, this.message);
}

/// Picks the odometer number out of what Apple Vision read inside the marked box.
/// Same rules as the server: fix O→0 / S→5 / B→8, ignore trip meters (decimals) and wrong digit counts,
/// never accept a value below the last reading, prefer the value closest to last reading + GPS km.
class OdometerReader {
  static const _fix = {
    'O': '0', 'o': '0', 'D': '0', 'Q': '0', 'I': '1', 'l': '1', 'i': '1', '|': '1', '!': '1',
    'S': '5', 's': '5', 'B': '8', 'Z': '2', 'z': '2', 'G': '6', 'b': '6', 'T': '7', 'g': '9', 'q': '9',
  };

  static final _unit = RegExp(r'(^|[^A-Za-z])(km|kms|mi|miles|odo)(?![A-Za-z/])', caseSensitive: false);
  static final _speed = RegExp(r'(km\s*/\s*h|kmh|mph|km/l|l/100|/h)', caseSensitive: false);
  // trip meter, range, average, clock, temperature, fuel economy: never the odometer
  static final _reject = RegExp(r'(trip|range|avg|ave|dte|fuel|temp|°|%|:|eco)', caseSensitive: false);

  /// True when "km" / "mi" / "ODO" is written in the same text (the strongest sign it is the odometer).
  static bool hasUnit(String text) => _unit.hasMatch(text) && !_speed.hasMatch(text);

  static Iterable<double> extractNumbers(String text, int? digits) sync* {
    if (_speed.hasMatch(text) || _reject.hasMatch(text)) return;
    text = text.replaceAll(RegExp(r'(odometer|odo|total|kms|km|miles|mi)', caseSensitive: false), ' ')
        .replaceAllMapped(RegExp(r'(\d) (?=\d)'), (m) => m[1]!);   // "84 354" → "84354"
    text = text.replaceAllMapped(RegExp(r'(\d{1,3})[,.](\d{3})(?!\d)'), (m) => '${m[1]}${m[2]}'); // "84,354"
    for (final m in RegExp(r"[0-9A-Za-z|!.,' ]+").allMatches(text)) {
      final word = m.group(0)!.trim();
      if (word.isEmpty) continue;
      final nDigits = word.split('').where((c) => RegExp(r'\d').hasMatch(c)).length;
      final nLetters = word.split('').where((c) => RegExp(r'[A-Za-z]').hasMatch(c)).length;
      if (nDigits == 0 || nLetters > nDigits) continue;
      if (RegExp(r'\d[.,]\d$').hasMatch(word)) continue; // trip meter like 312.4
      final sb = StringBuffer();
      for (final ch in word.split('')) {
        if (RegExp(r'\d').hasMatch(ch)) {
          sb.write(ch);
        } else if (_fix.containsKey(ch)) {
          sb.write(_fix[ch]);
        }
      }
      final s = sb.toString();
      if (s.length < 3 || s.length > 7) continue;
      if (digits != null && s.length != digits && s.replaceFirst(RegExp(r'^0+'), '').length > digits) continue;
      if (digits != null && s.length < digits - 2) continue;
      final v = double.tryParse(s);
      if (v != null) yield v;
    }
  }

  /// Confidence for a value from the live scanner.
  static OdometerResult assess(double? value, {double? lastKm, double? gpsKmSinceLast, bool steady = false}) {
    final expected = (lastKm != null && gpsKmSinceLast != null) ? (lastKm + gpsKmSinceLast).roundToDouble() : null;
    if (value == null) {
      return OdometerResult(null, OcrConfidence.none, expected, 'Type the odometer reading shown in the photo.');
    }
    final tolerance = max(20.0, (gpsKmSinceLast ?? 0) * 0.2);
    final within = expected == null || (value - expected).abs() <= tolerance;
    final below = lastKm != null && value < lastKm - 1;
    if (below) return OdometerResult(value, OcrConfidence.low, expected, 'This is lower than the last reading. Please check carefully.');
    if (!within) {
      return OdometerResult(value, OcrConfidence.low, expected,
          'This is far from the expected ~${expected.toStringAsFixed(0)} km. Please check carefully.');
    }
    return steady
        ? OdometerResult(value, OcrConfidence.high, expected, 'Read clearly. Please confirm.')
        : OdometerResult(value, OcrConfidence.medium, expected, 'Check the number matches the photo, then confirm.');
  }

  static OdometerResult read(List<VisionText> texts, {int? digits, double? lastKm, double? gpsKmSinceLast, String style = ''}) {
    final expected = (lastKm != null && gpsKmSinceLast != null) ? (lastKm + gpsKmSinceLast).roundToDouble() : null;
    final tolerance = max(20.0, (gpsKmSinceLast ?? 0) * 0.2);
    final frames = texts.map((t) => t.rank).toSet().length.clamp(1, 3);
    final byValue = <double, List<VisionText>>{};
    for (final t in texts) {
      for (final v in extractNumbers(t.text, style == 'Mechanical' && digits != null ? digits + 1 : digits)) {
        byValue.putIfAbsent(v, () => []).add(t);
        // rolling drums: the coloured right-most drum is tenths, so also try the number without it
        if (style == 'Mechanical' && v >= 10) byValue.putIfAbsent((v / 10).floorToDouble(), () => []).add(t);
      }
    }
    final scored = <MapEntry<double, double>>[];
    final info = <double, (int, double)>{};
    byValue.forEach((v, list) {
      final votes = list.map((e) => e.rank).toSet().length;
      final conf = list.map((e) => e.confidence).reduce((a, b) => a + b) / list.length;
      double score = conf * 0.4 + votes / frames * 0.3;
      if (list.any((e) => hasUnit(e.text))) score += 0.35;   // "84354 km"
      if (lastKm != null && v > lastKm + 20000) return;
      if (lastKm != null && v < lastKm) return;
      if (expected != null) {
        final diff = (v - expected).abs();
        score += max(0.0, 1 - diff / (tolerance * 3)) * 0.3;
      } else {
        score += 0.15;
      }
      scored.add(MapEntry(v, score));
      info[v] = (votes, conf);
    });
    if (scored.isEmpty) {
      return OdometerResult(null, OcrConfidence.none, expected,
          'Could not read the odometer. Move closer, avoid glare, and keep the numbers inside the box — or type the reading.');
    }
    scored.sort((a, b) => b.value.compareTo(a.value));
    final best = scored.first.key;
    final (votes, conf) = info[best]!;
    final agreement = votes / frames;
    final within = expected == null || (best - expected).abs() <= tolerance;
    final clear = scored.length == 1 || scored[0].value - scored[1].value > 0.1;
    OcrConfidence level;
    if (within && conf >= 0.8 && clear && agreement >= 0.6) {
      level = OcrConfidence.high;
    } else if (within && conf >= 0.5) {
      level = OcrConfidence.medium;
    } else {
      level = OcrConfidence.low;
    }
    final msg = switch (level) {
      OcrConfidence.high => 'Reading looks correct. Please confirm.',
      OcrConfidence.medium => 'Please check the number before confirming.',
      _ => expected != null && !within
          ? 'This is far from the expected ~${expected.toStringAsFixed(0)} km. Check carefully or retake the photo.'
          : 'Not sure about this reading. Please check it or retake the photo.',
    };
    return OdometerResult(best, level, expected, msg);
  }
}
