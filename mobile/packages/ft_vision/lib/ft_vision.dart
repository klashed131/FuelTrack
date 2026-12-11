import 'package:flutter/services.dart';

/// One piece of text found by Apple Vision. [rank] 0 = best guess, 1–2 = alternatives.
class VisionText {
  final String text;
  final double confidence;
  final int rank;
  final int line;
  VisionText(this.text, this.confidence, this.rank, this.line);
}

/// Apple Vision (on-device, works offline) text recognition.
class FtVision {
  static const _channel = MethodChannel('ft_vision');

  /// Reads text inside a region of a photo. Region values are 0..1 of the (upright) photo.
  static Future<List<VisionText>> recognize(String path,
      {double x = 0, double y = 0, double w = 1, double h = 1}) async {
    final res = await _channel.invokeMethod<List<dynamic>>('recognize', {'path': path, 'x': x, 'y': y, 'w': w, 'h': h});
    return (res ?? const [])
        .map((e) => Map<String, dynamic>.from(e as Map))
        .map((m) => VisionText(m['text'] as String, (m['confidence'] as num).toDouble(), m['rank'] as int, m['line'] as int))
        .toList();
  }
}
