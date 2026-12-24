import 'package:flutter/material.dart' hide Text;
import 'package:flutter/services.dart';
import 'package:ft_vision/ft_vision.dart';
import 't.dart';
import '../odometer_reader.dart';
import 'camera_page.dart';
import '../i18n.dart';
import '../api.dart';
import 'package:intl/intl.dart' hide TextDirection;
import 'theme.dart';

/// Odometer reading: live scanner (auto focus/macro, reads continuously, captures by itself) with a one-tap confirm.
/// The iPhone scanner works on every supported iPhone; Android uses the photo camera.
Future<OdometerCapture?> captureOdometer(BuildContext context,
    {required String title, required Map<String, dynamic> vehicle, double? lastKm, double? gpsKmSinceLast}) async {
  // v0.13.7: after the scan, Tarahum AI reads the same photo; when it reads a different number the driver chooses
  while (true) {
    final cap = await _scanOdometer(context, title: title, vehicle: vehicle, lastKm: lastKm, gpsKmSinceLast: gpsKmSinceLast);
    if (cap == null || !context.mounted) return cap;
    if (cap.photoPath == null) return cap;   // typed without a picture: nothing for Tarahum AI to check
    final checked = await _aiCheck(context, cap, (vehicle['odometerDigitCount'] as num?)?.toInt());
    if (!context.mounted) return null;
    if (checked == null) continue;   // retake
    if (await _sane(context, checked, lastKm, gpsKmSinceLast)) return checked;
    if (!context.mounted) return null;
  }
}

/// v0.13.34: a number that cannot be right at the end (below the start, or far more km than were driven) is checked once.
/// Typed numbers are checked too (they used to go straight through). True = use it, false = retake.
Future<bool> _sane(BuildContext context, OdometerCapture cap, double? startKm, double? gpsKm) async {
  if (startKm == null || startKm <= 0) return true;
  final f = NumberFormat('#,##0');
  final km = cap.confirmed - startKm;
  String? why;
  if (km < 0) {
    why = '${f.format(cap.confirmed)} km ${tr('is less than the start reading')} (${f.format(startKm)} km).';
  } else if (gpsKm != null && gpsKm >= 1 && km > gpsKm * 1.6 + 30) {
    why = '${f.format(km)} km ${tr('since the start, but the GPS shows about')} ${f.format(gpsKm)} km.';
  }
  if (why == null) return true;
  final ok = await showDialog<bool>(context: context, barrierDismissible: false, builder: (c) => AlertDialog(
    title: Text(tr('Check the odometer')),
    content: Text('$why ${tr('Is the number right?')}'),
    actions: [
      TextButton(onPressed: () => Navigator.pop(c, false), child: Text(tr('Retake'))),
      FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(tr('It is right'))),
    ],
  ));
  return ok == true;
}

/// Tarahum AI reads the odometer photo (about 5-15 s, can be skipped). Returns the capture to use, or null to retake.
Future<OdometerCapture?> _aiCheck(BuildContext context, OdometerCapture cap, int? digits) async {
  var skipped = false;
  final nav = Navigator.of(context);
  showDialog(context: context, barrierDismissible: false, builder: (_) => AlertDialog(
    content: Row(children: [
      const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.4)), const SizedBox(width: 14),
      Expanded(child: Text(tr('Tarahum AI is checking the odometer number…'))),
    ]),
    actions: [TextButton(onPressed: () { skipped = true; nav.pop(); }, child: Text(tr('Skip')))],
  ));
  Map<String, dynamic>? r;
  try {
    r = Map<String, dynamic>.from(await Api.multipart('/api/ai/read-odometer', {'digits': digits?.toString()}, cap.photoPath!, field: 'photo')
        .timeout(const Duration(seconds: 30)) as Map);
  } catch (_) {}
  if (skipped || !context.mounted) return cap;
  nav.pop();
  // v0.15: the photo shows no odometer at all (e.g. a seat or clothes): retake, or keep the typed number for the office to check
  if (r?['showsOdometer'] == false) {
    final c = await showDialog<String>(context: context, barrierDismissible: false, builder: (_) => AlertDialog(
      icon: const Icon(Icons.no_photography_outlined, color: Colors.red, size: 36),
      title: Text(tr('No odometer in this photo')),
      content: Text(tr('Tarahum AI cannot see the odometer in this photo. Take the photo of the odometer, so the km can be checked.')),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context, 'keep'), child: Text(tr('Keep it (the office will check)'))),
        FilledButton(onPressed: () => Navigator.pop(context, 'retake'), child: Text(tr('Retake'))),
      ],
    ));
    if (c != 'keep') return null;
    return cap;
  }
  final ai = (r?['km'] as num?)?.toDouble();
  if (r?['ok'] != true || ai == null || (ai - cap.confirmed).abs() <= 1) return cap;
  final f = NumberFormat('#,##0');
  final choice = await showDialog<String>(context: context, barrierDismissible: false, builder: (_) => AlertDialog(
    title: Row(children: [const TarahumAiChip(), const SizedBox(width: 8), Expanded(child: Text(tr('Check the odometer')))]),
    content: Text('${tr('Tarahum AI reads')} ${f.format(ai)} km ${tr('on this photo, but')} ${f.format(cap.confirmed)} km ${tr('was entered. Which one is on the odometer?')}'),
    actions: [
      TextButton(onPressed: () => Navigator.pop(context, 'retake'), child: Text(tr('Retake'))),
      TextButton(onPressed: () => Navigator.pop(context, 'mine'), child: Text('${f.format(cap.confirmed)} km')),
      FilledButton(onPressed: () => Navigator.pop(context, 'ai'), child: Text('${f.format(ai)} km')),
    ],
  ));
  if (choice == 'retake' || choice == null) return null;
  if (choice == 'mine') return cap;
  return OdometerCapture(cap.photoPath, cap.ocrValue, cap.confidence, cap.expected, ai, cap.texts, cap.box);
}

Future<OdometerCapture?> _scanOdometer(BuildContext context,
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
    if (sc.manual) {
      // v0.13.27: "Type it" opens the number to type right away (with the photo the camera saw, when there is one)
      final got = await Navigator.push<OdometerCapture>(context, MaterialPageRoute(builder: (_) => ConfirmReadingPage(photo: sc.photoPath,
          result: OdometerResult(null, OcrConfidence.none, expected, 'Type the odometer reading.'), texts: const [], box: const Rect.fromLTWH(0, 0, 1, 1), typed: true)));
      if (got != null || !context.mounted) return got;
      continue;   // back to the camera
    }
    if (sc.photoPath != null) {
      final texts = sc.texts.map((t) => VisionText(t, sc.steady ? 0.95 : 0.8, 0, 0)).toList();
      // Live reading → check it; no live reading → use what was read from the photo
      // No "different from the last reading" warnings for the driver (another car, a swapped car…):
      // the office sees a note on the trip instead. The driver only checks the number against the photo.
      var r = OdometerReader.assess(sc.value, steady: sc.steady);
      if (sc.miles) {
        r = OdometerResult(r.value, OcrConfidence.low, r.expected,
            'This odometer seems to show miles (mi). Tarahum Logistics works in km. Check the display unit, or tell the office this car counts in miles.');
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
