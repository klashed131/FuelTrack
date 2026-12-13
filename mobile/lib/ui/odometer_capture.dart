import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import 'package:ft_vision/ft_vision.dart';
import '../odometer_reader.dart';
import 'camera_page.dart';

/// Odometer reading: live scanner (auto focus/macro, reads continuously, captures by itself) with a one-tap confirm.
/// Falls back to the photo camera on iPhones older than iOS 16 / XS.
Future<OdometerCapture?> captureOdometer(BuildContext context,
    {required String title, required Map<String, dynamic> vehicle, double? lastKm, double? gpsKmSinceLast}) async {
  final digits = (vehicle['odometerDigitCount'] as num?)?.toInt() ?? 6;
  if (await FtVision.scannerSupported()) {
    final expected = (lastKm != null && gpsKmSinceLast != null) ? lastKm + gpsKmSinceLast : null;
    final scan = await FtVision.scanOdometer(
        title: title, minDigits: (digits - 2).clamp(3, 7).toInt(), maxDigits: (digits + 1).clamp(4, 8).toInt(), lastKm: lastKm, expectedKm: expected);
    if (scan == null || !context.mounted) return null;
    if (scan.photoPath != null) {
      final texts = scan.texts.map((t) => VisionText(t, scan.steady ? 0.95 : 0.8, 0, 0)).toList();
      // Live reading → check it; no live reading → use what was read from the photo
      var r = OdometerReader.assess(scan.value, lastKm: lastKm, gpsKmSinceLast: gpsKmSinceLast, steady: scan.steady);
      if (!scan.steady && texts.isNotEmpty) {
        final fromPhoto = OdometerReader.read(texts, digits: digits, lastKm: lastKm, gpsKmSinceLast: gpsKmSinceLast);
        if (fromPhoto.value != null && (scan.value == null || fromPhoto.value == scan.value)) r = fromPhoto;
      }
      return Navigator.push<OdometerCapture>(context, MaterialPageRoute(builder: (_) =>
          ConfirmReadingPage(photo: scan.photoPath!, result: r, texts: texts, box: const Rect.fromLTWH(0, 0, 1, 1))));
    }
  }
  if (!context.mounted) return null;
  return Navigator.push<OdometerCapture>(context, MaterialPageRoute(builder: (_) => CameraPage(
      mode: CameraMode.odometer, title: title, digits: digits, lastKm: lastKm, gpsKmSinceLast: gpsKmSinceLast)));
}
