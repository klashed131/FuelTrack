import 'package:flutter/material.dart' hide Text;
import 'package:flutter/services.dart';
import 'package:ft_vision/ft_vision.dart';
import 't.dart';
import '../odometer_reader.dart';
import 'camera_page.dart';
import '../i18n.dart';

/// Odometer reading: live scanner (auto focus/macro, reads continuously, captures by itself) with a one-tap confirm.
/// The iPhone scanner works on every supported iPhone; Android uses the photo camera.
Future<OdometerCapture?> captureOdometer(BuildContext context,
    {required String title, required Map<String, dynamic> vehicle, double? lastKm, double? gpsKmSinceLast}) async {
  final digits = (vehicle['odometerDigitCount'] as num?)?.toInt() ?? 6;
  final style = '${vehicle['odometerDisplayType'] ?? ''}';
  if (await FtVision.scannerSupported()) {
    final expected = (lastKm != null && gpsKmSinceLast != null) ? lastKm + gpsKmSinceLast : null;
    // "Retake" on the check screen opens the scanner again right here – the trip details already
    // chosen (car, official/personal, purpose…) stay; only Cancel in the scanner leaves.
    while (true) {
    OdometerScan? scan;
    try {
      scan = await FtVision.scanOdometer(
        title: tr(title), minDigits: (digits - 2).clamp(3, 7).toInt(), maxDigits: (digits + 1).clamp(4, 8).toInt(), lastKm: lastKm, expectedKm: expected, lang: AppLang.code.value, style: style);
    } catch (e) {
      if (context.mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(e is PlatformException ? (e.message ?? '$e') : '$e')));
      return null;
    }
    if (scan == null || !context.mounted) return null;
    final sc = scan;
    if (sc.photoPath != null) {
      final texts = sc.texts.map((t) => VisionText(t, sc.steady ? 0.95 : 0.8, 0, 0)).toList();
      // Live reading → check it; no live reading → use what was read from the photo
      // No "different from the last reading" warnings for the driver (another car, a swapped car…):
      // the office sees a note on the trip instead. The driver only checks the number against the photo.
      var r = OdometerReader.assess(sc.value, steady: sc.steady);
      if (sc.miles) {
        r = OdometerResult(r.value, OcrConfidence.low, r.expected,
            'This odometer seems to show miles (mi). FuelTrack works in km. Check the display unit, or tell the office this car counts in miles.');
      }
      if (!sc.steady && texts.isNotEmpty) {
        final fromPhoto = OdometerReader.read(texts, digits: digits, style: style);
        if (fromPhoto.value != null && (sc.value == null || fromPhoto.value == sc.value)) r = fromPhoto;
      }
      final got = await Navigator.push<OdometerCapture>(context, MaterialPageRoute(builder: (_) =>
          ConfirmReadingPage(photo: sc.photoPath!, result: r, texts: texts, box: const Rect.fromLTWH(0, 0, 1, 1))));
      if (got != null || !context.mounted) return got;
      continue;   // retake
    }
    break;
    }
  }
  if (!context.mounted) return null;
  return Navigator.push<OdometerCapture>(context, MaterialPageRoute(builder: (_) => CameraPage(
      mode: CameraMode.odometer, title: title, digits: digits, lastKm: lastKm, gpsKmSinceLast: gpsKmSinceLast, style: style)));
}
