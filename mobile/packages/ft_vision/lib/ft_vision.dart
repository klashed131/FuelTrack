import 'package:flutter/services.dart';

/// One piece of text found by Apple Vision. [rank] 0 = best guess, 1–2 = alternatives.
class VisionText {
  final String text;
  final double confidence;
  final int rank;
  final int line;
  VisionText(this.text, this.confidence, this.rank, this.line);
}

/// Result of the live odometer scanner.
class OdometerScan {
  final String? photoPath;
  final double? value;      // null = driver chose to type it
  final bool steady;        // captured automatically after a steady reading
  final List<String> texts; // everything the scanner saw in the box
  final bool miles;         // "mi" / "miles" was seen next to the number
  OdometerScan(this.photoPath, this.value, this.steady, this.texts, {this.miles = false});
}

/// Apple Vision / VisionKit (on-device, works offline).
class FtVision {
  static const _channel = MethodChannel('ft_vision');

  /// Reads text inside a region of a saved photo. Region values are 0..1 of the (upright) photo.
  static Future<List<VisionText>> recognize(String path, {double x = 0, double y = 0, double w = 1, double h = 1}) async {
    final res = await _channel.invokeMethod<List<dynamic>>('recognize', {'path': path, 'x': x, 'y': y, 'w': w, 'h': h});
    return (res ?? const [])
        .map((e) => Map<String, dynamic>.from(e as Map))
        .map((m) => VisionText(m['text'] as String, (m['confidence'] as num).toDouble(), m['rank'] as int, m['line'] as int))
        .toList();
  }

  /// True on iPhones that support the live scanner (iOS 16+, iPhone XS / XR or newer).
  static Future<bool> scannerSupported() async {
    try {
      return await _channel.invokeMethod<bool>('scannerSupported') ?? false;
    } catch (_) {
      return false;
    }
  }

  /// Live odometer scanner. Returns null if cancelled.
  static Future<OdometerScan?> scanOdometer({required String title, int minDigits = 4, int maxDigits = 7, double? lastKm, double? expectedKm, String lang = 'en', String style = ''}) async {
    final res = await _channel.invokeMethod<Map<dynamic, dynamic>>('scanOdometer', {
      'title': title, 'minDigits': minDigits, 'maxDigits': maxDigits, 'lastKm': lastKm, 'expectedKm': expectedKm, 'lang': lang, 'style': style,
    });
    if (res == null) return null;
    final m = Map<String, dynamic>.from(res);
    return OdometerScan(m['path'] as String?, m['value'] == null ? null : double.tryParse('${m['value']}'),
        m['steady'] == true, ((m['texts'] as List?) ?? const []).map((e) => '$e').toList(), miles: m['miles'] == true);
  }

  /// Smaller copy of a photo for uploading (keeps the original). Falls back to the original path.
  static Future<String> shrink(String path, {int maxSide = 1600}) async {
    try {
      return await _channel.invokeMethod<String>('shrink', {'path': path, 'maxSide': maxSide}) ?? path;
    } catch (_) {
      return path;
    }
  }

  /// The app's own version, build and (iPhone apps installed with AltStore) the date it must be renewed by.
  static Future<Map<String, dynamic>> appInfo() async {
    try {
      final r = await _channel.invokeMethod<Map<dynamic, dynamic>>('appInfo');
      return r == null ? {} : Map<String, dynamic>.from(r);
    } catch (_) {
      return {};
    }
  }

  /// Apple's document scanner (finds the receipt edges and flattens it). Returns the photo path or null.
  static Future<String?> scanDocument() => _channel.invokeMethod<String>('scanDocument');
}
