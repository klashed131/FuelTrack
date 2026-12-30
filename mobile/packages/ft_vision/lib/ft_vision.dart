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
  final bool manual;        // the driver pressed "Type it"
  final String? fullPath;   // v0.17.40: the whole photo (one-tap mode), for Tarahum AI
  OdometerScan(this.photoPath, this.value, this.steady, this.texts, {this.miles = false, this.manual = false, this.fullPath});
}

/// Apple Vision / VisionKit (on-device, works offline).
class FtVision {
  static const _channel = MethodChannel('ft_vision');

  /// v0.13.53 (iPhone): road km and minutes WITH LIVE TRAFFIC from Apple Maps, for each target {id, lat, lng}.
  /// Returns id -> (km, minutes); empty on Android or when Apple does not answer.
  static Future<Map<String, (double, double)>> eta(double fromLat, double fromLng, List<Map<String, dynamic>> to) async {
    try {
      final r = await _channel.invokeMethod<List<dynamic>>('eta', {'fromLat': fromLat, 'fromLng': fromLng, 'to': to});
      return {
        for (final e in r ?? const [])
          if (e is Map) '${e['id']}': ((e['km'] as num).toDouble(), (e['min'] as num).toDouble())
      };
    } catch (_) {
      return {};
    }
  }

  /// v0.13.52 (iPhone): wake the app again after it was closed, when the phone moves (working-hours recording).
  /// Returns the location permission: "Always", "WhenInUse", "Denied" or "NotDetermined".
  /// v0.15: drives (phone in a vehicle) from the motion sensor between two times. iPhone only; empty elsewhere.
  static Future<List<(DateTime, DateTime)>> motionDrives(DateTime from, DateTime to) async {
    try {
      final r = await _channel.invokeMethod<List>('motionDrives', {'fromMs': from.millisecondsSinceEpoch.toDouble(), 'toMs': to.millisecondsSinceEpoch.toDouble()});
      return (r ?? []).map((e) {
        final m = Map<String, dynamic>.from(e as Map);
        return (DateTime.fromMillisecondsSinceEpoch((m['from'] as num).toInt()), DateTime.fromMillisecondsSinceEpoch((m['to'] as num).toInt()));
      }).toList();
    } catch (_) { return []; }
  }

  /// v0.15: this phone's Apple push token, or null (the build has no push entitlement yet, or the user said no)
  static Future<String?> pushToken() async {
    try { return await _channel.invokeMethod<String>('pushToken'); } catch (_) { return null; }
  }

  /// v0.15: iPhone Low Power Mode is on (location after the app is closed is slowed down). False elsewhere.
  static Future<bool> lowPower() async {
    try { return await _channel.invokeMethod<bool>('lowPower') ?? false; } catch (_) { return false; }
  }

  static Future<String> dutyWake(bool on) async {
    try { return await _channel.invokeMethod<String>('dutyWake', {'on': on}) ?? 'NotDetermined'; } catch (_) { return 'NotDetermined'; }
  }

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
  static Future<OdometerScan?> scanOdometer({required String title, int minDigits = 4, int maxDigits = 7, double? lastKm, double? expectedKm, String lang = 'en', String style = '', bool ai = false}) async {
    final res = await _channel.invokeMethod<Map<dynamic, dynamic>>('scanOdometer', {
      'title': title, 'minDigits': minDigits, 'maxDigits': maxDigits, 'lastKm': lastKm, 'expectedKm': expectedKm, 'lang': lang, 'style': style, 'ai': ai,
    });
    if (res == null) return null;
    final m = Map<String, dynamic>.from(res);
    return OdometerScan(m['path'] as String?, m['value'] == null ? null : double.tryParse('${m['value']}'),
        m['steady'] == true, ((m['texts'] as List?) ?? const []).map((e) => '$e').toList(), miles: m['miles'] == true, manual: m['manual'] == true, fullPath: m['full'] as String?);
  }

  /// v0.13.14: live item camera (iPhone). Each photo is given to [onShot] as soon as it is taken (path, and the item's
  /// name when one was tapped). Returns how many photos were taken.
  static Future<int> scanItems({required String baseUrl, required String token, String lang = 'en',
      required void Function(String path, String title, String live) onShot}) async {
    _channel.setMethodCallHandler((call) async {
      if (call.method == 'itemShot') {
        final m = Map<String, dynamic>.from(call.arguments as Map);
        onShot('${m['path']}', '${m['title'] ?? ''}', '${m['live'] ?? ''}');
      }
      return null;
    });
    try {
      return await _channel.invokeMethod<int>('scanItems', {'baseUrl': baseUrl, 'token': token, 'lang': lang}) ?? 0;
    } finally {
      _channel.setMethodCallHandler(null);
    }
  }

  /// Smaller copy of a photo for uploading (keeps the original). Falls back to the original path.
  static Future<String> shrink(String path, {int maxSide = 1600}) async {
    try {
      return await _channel.invokeMethod<String>('shrink', {'path': path, 'maxSide': maxSide}) ?? path;
    } catch (_) {
      return path;
    }
  }

  /// v0.17.55: crops a photo to [box] = [ymin, xmin, ymax, xmax] (0..1) on the phone itself (fast, little memory). Null when it cannot.
  static Future<String?> cropBox(String path, List<double> box) async {
    try {
      return await _channel.invokeMethod<String>('cropBox', {'path': path, 'box': box});
    } catch (_) {
      return null;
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
