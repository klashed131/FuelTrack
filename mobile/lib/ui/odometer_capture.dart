import 'package:flutter/material.dart' hide Text;
import 'package:flutter/foundation.dart' show compute;
import 'package:flutter/services.dart';
import 'package:ft_vision/ft_vision.dart';
import 't.dart';
import '../odometer_reader.dart';
import 'camera_page.dart';
import '../i18n.dart';
import '../api.dart';
import 'package:intl/intl.dart' hide TextDirection;
import 'theme.dart';
import 'dart:io';
import 'package:image/image.dart' as img;

/// v0.17.40: photos whose number Tarahum AI already read (no second AI check after Confirm)
final Set<String> _aiRead = {};

/// Odometer reading: live scanner (auto focus/macro, reads continuously, captures by itself) with a one-tap confirm.
/// The iPhone scanner works on every supported iPhone; Android uses the photo camera.
Future<OdometerCapture?> captureOdometer(BuildContext context,
    {required String title, required Map<String, dynamic> vehicle, double? lastKm, double? gpsKmSinceLast}) async {
  // v0.13.7: after the scan, Tarahum AI reads the same photo; when it reads a different number the driver chooses
  while (true) {
    OdometerCapture? cap;
    // v0.17.54: never fail silently - say what went wrong and let the driver type the number with the photo
    try {
      cap = await _scanOdometer(context, title: title, vehicle: vehicle, lastKm: lastKm, gpsKmSinceLast: gpsKmSinceLast);
    } catch (e) {
      if (!context.mounted) return null;
      ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text('${tr('Odometer photo problem')}: $e')));
      cap = await Navigator.push<OdometerCapture>(context, MaterialPageRoute(builder: (_) => ConfirmReadingPage(photo: null,
          result: OdometerResult(null, OcrConfidence.none, null, 'Type the odometer reading.'), texts: const [], box: const Rect.fromLTWH(0, 0, 1, 1), typed: true)));
    }
    if (cap == null || !context.mounted) return cap;
    if (cap.photoPath == null) return cap;   // typed without a picture: nothing for Tarahum AI to check
    if (_aiRead.remove(cap.photoPath)) { if (await _sane(context, cap, lastKm, gpsKmSinceLast)) return cap; if (!context.mounted) return null; continue; }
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

const _liveScanner = false;

Future<OdometerCapture?> _scanOdometer(BuildContext context,
    {required String title, required Map<String, dynamic> vehicle, double? lastKm, double? gpsKmSinceLast}) async {
  final digits = (vehicle['odometerDigitCount'] as num?)?.toInt() ?? 6;
  final style = '${vehicle['odometerDisplayType'] ?? ''}';
  // v0.17.53 (30 Dec 2026): the live scanner is off on both phones - the driver takes an ordinary photo, Tarahum AI finds,
  // crops and reads the ODO. (The live scanner took photos by itself and read whatever was in view.)
  if (_liveScanner && await FtVision.scannerSupported()) {
    final expected = (lastKm != null && gpsKmSinceLast != null) ? lastKm + gpsKmSinceLast : null;
    // "Retake" on the check screen opens the scanner again right here – the trip details already
    // chosen (car, official/personal, purpose…) stay; only Cancel in the scanner leaves.
    while (true) {
    OdometerScan? scan;
    try {
      scan = await FtVision.scanOdometer(
        title: tr(title), minDigits: (digits - 2).clamp(3, 7).toInt(), maxDigits: (digits + 1).clamp(4, 8).toInt(), lastKm: lastKm, expectedKm: expected, lang: AppLang.code.value, style: style, ai: true);
    } catch (e) {
      if (context.mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(e is PlatformException ? (e.message ?? '$e') : '$e')));
      return null;
    }
    if (scan == null || !context.mounted) return null;
    final sc = scan;
    if (sc.manual) {
      if (sc.fullPath != null) _del(sc.fullPath!);
      // v0.13.27: "Type it" opens the number to type right away (with the photo the camera saw, when there is one)
      final got = await Navigator.push<OdometerCapture>(context, MaterialPageRoute(builder: (_) => ConfirmReadingPage(photo: sc.photoPath,
          result: OdometerResult(null, OcrConfidence.none, expected, 'Type the odometer reading.'), texts: const [], box: const Rect.fromLTWH(0, 0, 1, 1), typed: true)));
      if (got != null || !context.mounted) return got;
      continue;   // back to the camera
    }
    // v0.17.40: one tap - Tarahum AI finds the ODO in the whole photo, reads it, and the photo is cropped to it
    if (sc.fullPath != null) {
      Object? got;
      try { got = await _aiOneTap(context, sc, expected, digits); } catch (_) { got = null; }
      if (got == 'cancel' || !context.mounted) return null;
      if (got is OdometerCapture) return got;
      if (got == 'retake') continue;
      // got == null: AI not reachable - carry on with the phone's own reading below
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
  // v0.17.55 (30 Dec 2026, iPhone and Android the same): the driver takes the photo; the confirm screen opens at once,
  // Tarahum AI reads in the background, the number fills in and the photo is cropped to it on the phone (native, fast).
  final expected = (lastKm != null && gpsKmSinceLast != null) ? lastKm + gpsKmSinceLast : null;
  while (true) {
    final dest = await Navigator.push<String>(context, MaterialPageRoute(builder: (_) => CameraPage(
        mode: CameraMode.odometerAi, title: title, digits: digits, lastKm: lastKm, gpsKmSinceLast: gpsKmSinceLast, style: style)));
    if (dest == null || !context.mounted) return null;
    final got = await Navigator.push<OdometerCapture>(context, MaterialPageRoute(builder: (_) =>
        OdometerAiPage(photo: dest, digits: digits, expected: expected, lastKm: lastKm, gpsKmSinceLast: gpsKmSinceLast, style: style)));
    if (!context.mounted) return null;
    if (got != null) return got;
    // back / "Retake photo": straight back to the camera
  }
}

/// v0.17.55: confirm screen that opens the moment the photo is taken. Tarahum AI reads in the background;
/// the driver can type meanwhile. When the answer comes the number fills in and the photo is cropped to the odometer.
class OdometerAiPage extends StatefulWidget {
  final String photo;
  final int digits;
  final double? expected, lastKm, gpsKmSinceLast;
  final String style;
  const OdometerAiPage({super.key, required this.photo, required this.digits, this.expected, this.lastKm, this.gpsKmSinceLast, this.style = ''});
  @override
  State<OdometerAiPage> createState() => _OdometerAiPageState();
}

class _OdometerAiPageState extends State<OdometerAiPage> {
  final _ctl = TextEditingController();
  late String _shown = widget.photo;
  String? _cropped;
  bool _reading = true, _noOdo = false, _typed = false;
  double? _aiValue;
  OcrConfidence _conf = OcrConfidence.none;
  String _note = 'Tarahum AI is reading the odometer…';

  @override
  void initState() {
    super.initState();
    _read();
  }

  @override
  void dispose() {
    _ctl.dispose();
    super.dispose();
  }

  void _fill(double v, OcrConfidence c, String note) {
    _aiValue = v;
    _conf = c;
    _note = note;
    if (!_typed) _ctl.text = v.toStringAsFixed(0);
  }

  Future<void> _read() async {
    Map<String, dynamic>? r;
    String small = widget.photo;
    try {
      small = await FtVision.shrink(widget.photo, maxSide: 1600);
      r = Map<String, dynamic>.from(await Api.multipart('/api/ai/read-odometer', {'digits': widget.digits.toString()}, small, field: 'photo')
          .timeout(const Duration(seconds: 20)) as Map);
    } catch (_) {}
    if (small != widget.photo) _del(small);
    if (!mounted) return;
    if (r == null || r['status'] == null) {
      // Tarahum AI not reachable: the phone reads the photo itself
      try {
        final texts = await FtVision.recognize(widget.photo);
        final res = OdometerReader.read(texts, digits: widget.digits, lastKm: widget.lastKm, gpsKmSinceLast: widget.gpsKmSinceLast, style: widget.style);
        if (!mounted) return;
        if (res.value != null) {
          _fill(res.value!, OcrConfidence.low, 'Read by the phone (Tarahum AI not reachable). Check every digit against the photo.');
        } else {
          _note = 'Could not read the number. Type it from the photo.';
        }
      } catch (_) {
        _note = 'Could not read the number. Type it from the photo.';
      }
      if (mounted) setState(() => _reading = false);
      return;
    }
    if (r['showsOdometer'] == false) {
      setState(() { _reading = false; _noOdo = true; _note = 'Tarahum AI cannot see the odometer in this photo. Retake it, or type the number (the office will check).'; });
      return;
    }
    final km = (r['km'] as num?)?.toDouble();
    final guess = km ?? (r['guess'] as num?)?.toDouble();
    if (guess != null) {
      _fill(guess, km != null ? OcrConfidence.high : OcrConfidence.low,
          km != null ? 'Read by Tarahum AI. Please confirm.' : 'Not fully clear – check every digit against the photo.');
    } else {
      _note = 'Tarahum AI could not read the number. Type it from the photo.';
    }
    setState(() => _reading = false);
    final box = (r['box'] as List?)?.map((e) => (e as num).toDouble()).toList();
    if (box != null && box.length == 4) {
      final out = await FtVision.cropBox(widget.photo, box);
      if (out != null && mounted) setState(() { _cropped = out; _shown = out; });
    }
  }

  void _confirm() {
    final v = double.tryParse(_ctl.text);
    if (v == null || v <= 0) { snack(context, 'Type the odometer number first.', error: true); return; }
    final photo = _cropped ?? widget.photo;
    if (_cropped != null) _del(widget.photo);
    _aiRead.add(photo);   // already read here - no second check
    Navigator.pop(context, OdometerCapture(photo, _aiValue, _conf, widget.expected, v, const [], const Rect.fromLTWH(0, 0, 1, 1)));
  }

  void _retake() {
    if (_cropped != null) _del(_cropped!);
    _del(widget.photo);
    Navigator.pop(context);
  }

  @override
  Widget build(BuildContext context) {
    final (color, label) = _reading
        ? (Brand.primary, 'Reading…')
        : _noOdo
            ? (Brand.bad, 'No odometer')
            : switch (_conf) {
                OcrConfidence.high => (Brand.ok, 'Read clearly'),
                OcrConfidence.medium => (Brand.warn, 'Please check'),
                OcrConfidence.low => (Brand.warn, 'Please check'),
                _ => (Brand.bad, 'Could not read'),
              };
    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, _) { if (!didPop) _retake(); },
      child: Scaffold(
        appBar: AppBar(title: const Text('Confirm odometer')),
        body: ListView(padding: const EdgeInsets.all(20), children: [
          ClipRRect(borderRadius: BorderRadius.circular(14), child: Container(color: Colors.black, height: 210, alignment: Alignment.center,
              child: Image.file(File(_shown), key: ValueKey(_shown), fit: BoxFit.contain, cacheWidth: 1400, gaplessPlayback: true))),
          const SizedBox(height: 14),
          Row(children: [
            Container(padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
                decoration: BoxDecoration(color: color.withOpacity(.12), borderRadius: BorderRadius.circular(99)),
                child: Row(mainAxisSize: MainAxisSize.min, children: [
                  if (_reading) ...[SizedBox(width: 12, height: 12, child: CircularProgressIndicator(strokeWidth: 2, color: color)), const SizedBox(width: 6)],
                  Text(label, style: TextStyle(color: color, fontWeight: FontWeight.w600)),
                ])),
            const SizedBox(width: 10),
            Expanded(child: Text(_note, style: const TextStyle(color: Brand.ink2))),
          ]),
          const SizedBox(height: 14),
          TextField(
            controller: _ctl,
            onChanged: (_) => _typed = true,
            keyboardType: TextInputType.number, inputFormatters: [FilteringTextInputFormatter.digitsOnly],
            style: const TextStyle(fontSize: 40, fontWeight: FontWeight.w700, letterSpacing: 2, fontFeatures: [FontFeature.tabularFigures()]),
            textAlign: TextAlign.center,
            decoration: InputDecoration(suffixText: 'km', hintText: _reading ? '······' : null, border: const OutlineInputBorder()),
          ),
          if (widget.expected != null) Padding(padding: const EdgeInsets.only(top: 8),
              child: Text('${tr('Expected about')} ${widget.expected!.toStringAsFixed(0)} ${tr('km')}', textAlign: TextAlign.center, style: const TextStyle(color: Brand.ink2))),
          const SizedBox(height: 22),
          FilledButton(style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)), onPressed: _confirm,
              child: const Text('Confirm reading', style: TextStyle(fontSize: 17))),
          TextButton(onPressed: _retake, child: const Text('Retake photo')),
        ]),
      ),
    );
  }
}

/// v0.17.40: Tarahum AI reads the whole photo, picks the ODO (not trip, speed or clock), and the saved photo is cropped to it.
/// Returns an OdometerCapture, 'retake' (→ the caller retakes by returning to the camera), 'cancel', or null (AI not reachable).
Future<Object?> _aiOneTap(BuildContext context, OdometerScan sc, double? expected, int digits) async {
  final full = sc.fullPath!;
  // Android photos can be turned by an EXIF tag: make the picture upright (and not over 2400 px) so Tarahum AI's box fits it
  // v0.17.53: the photo is made upright, and a small copy (1600 px) is sent to Tarahum AI so the answer comes fast;
  // the crop is cut from the full-size photo so the number stays sharp
  // v0.17.54: compute() with a top-level function - a closure here carried the page's Navigator into the
  // background isolate, which failed and silently sent the driver back to the vehicle page
  String? small;
  try { small = await compute(_upright, full); } catch (_) {}
  if (!context.mounted) return 'cancel';
  final nav = Navigator.of(context);
  var skipped = false;
  showDialog(context: context, barrierDismissible: false, builder: (_) => AlertDialog(
    content: Column(mainAxisSize: MainAxisSize.min, children: [
      ClipRRect(borderRadius: BorderRadius.circular(10), child: Image.file(File(full), height: 150, fit: BoxFit.cover, cacheWidth: 600)),
      const SizedBox(height: 14),
      Row(children: [
        const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.4)), const SizedBox(width: 14),
        Expanded(child: Text(tr('Tarahum AI is reading the odometer…'))),
      ]),
    ]),
    actions: [TextButton(onPressed: () { skipped = true; nav.pop(); }, child: Text(tr('Skip')))],
  ));
  Map<String, dynamic>? r;
  try {
    r = Map<String, dynamic>.from(await Api.multipart('/api/ai/read-odometer', {'digits': digits.toString()}, small ?? full, field: 'photo')
        .timeout(const Duration(seconds: 20)) as Map);
  } catch (_) {}
  if (small != null) _del(small);
  if (!skipped && context.mounted) nav.pop();
  if (!context.mounted) return 'cancel';
  if (skipped || r == null || r['status'] == null) { if (sc.photoPath != null) _del(full); return null; }
  if (r['showsOdometer'] == false) {
    await showDialog(context: context, builder: (_) => AlertDialog(
      icon: const Icon(Icons.no_photography_outlined, color: Colors.red, size: 36),
      title: Text(tr('No odometer in this photo')),
      content: Text(tr('Tarahum AI cannot see the odometer in this photo. Take the photo of the odometer, so the km can be checked.')),
      actions: [FilledButton(onPressed: () => Navigator.pop(context), child: Text(tr('Retake')))],
    ));
    _del(full);
    return 'retake';
  }
  final km = (r['km'] as num?)?.toDouble();
  final guess = km ?? (r['guess'] as num?)?.toDouble();
  final box = (r['box'] as List?)?.map((e) => (e as num).toDouble()).toList();
  // crop the whole photo to the odometer number (with room around it); without a box the phone's crop is used
  String photo = sc.photoPath ?? full;
  if (box != null && box.length == 4) {
    String? out;
    try { out = await compute(_cropJob, <Object>[full, box]); } catch (_) {}
    if (out != null) { photo = out; if (sc.photoPath != null) _del(sc.photoPath!); }
  }
  if (photo != full) _del(full);
  if (!context.mounted) return 'cancel';
  final r2 = guess == null
      ? OdometerResult(null, OcrConfidence.none, expected, 'Tarahum AI could not read the number. Type it from the photo.')
      : km != null
          ? OdometerResult(guess, OcrConfidence.high, expected, 'Read by Tarahum AI. Please confirm.')
          : OdometerResult(guess, OcrConfidence.low, expected, 'Not fully clear – check every digit against the photo.');
  final got = await Navigator.push<OdometerCapture>(context, MaterialPageRoute(builder: (_) =>
      ConfirmReadingPage(photo: photo, result: r2, texts: const [], box: const Rect.fromLTWH(0, 0, 1, 1), typed: guess == null)));
  if (got == null) return 'retake';
  _aiRead.add(got.photoPath ?? '');
  return got;
}

void _del(String p) { try { File(p).deleteSync(); } catch (_) {} }

String? _cropJob(List<Object> a) => _cropTo(a[0] as String, (a[1] as List).map((e) => (e as num).toDouble()).toList());

/// Crops [path] to [b] = [ymin, xmin, ymax, xmax] (0..1) with room around the number; enlarges small crops.
String? _cropTo(String path, List<double> b) {
  try {
    final src = img.decodeJpg(File(path).readAsBytesSync());
    if (src == null) return null;
    final W = src.width.toDouble(), H = src.height.toDouble();
    var x0 = b[1] * W, y0 = b[0] * H, x1 = b[3] * W, y1 = b[2] * H;
    final bw = x1 - x0, bh = y1 - y0;
    if (bw < 8 || bh < 4) return null;
    final double px = bw * 0.25 > bh ? bw * 0.25 : bh, py = bh * 0.9;
    x0 -= px; x1 += px; y0 -= py; y1 += py;
    // at least 2.2 : 1, so the number has a little of the display around it
    if ((x1 - x0) < (y1 - y0) * 2.2) { final add = ((y1 - y0) * 2.2 - (x1 - x0)) / 2; x0 -= add; x1 += add; }
    x0 = x0.clamp(0.0, W - 1).toDouble(); y0 = y0.clamp(0.0, H - 1).toDouble(); x1 = x1.clamp(x0 + 1, W).toDouble(); y1 = y1.clamp(y0 + 1, H).toDouble();
    var out = img.copyCrop(src, x: x0.round(), y: y0.round(), width: (x1 - x0).round(), height: (y1 - y0).round());
    if (out.width < 1000) out = img.copyResize(out, width: 1000, interpolation: img.Interpolation.cubic);
    final dest = path.replaceFirst('odofull-', 'odometer-');
    File(dest == path ? '$path.odo.jpg' : dest).writeAsBytesSync(img.encodeJpg(out, quality: 90));
    return dest == path ? '$path.odo.jpg' : dest;
  } catch (_) {
    return null;
  }
}

/// Makes the photo upright (EXIF), keeps it at most 3200 px, and writes a 1600 px copy for Tarahum AI. Returns the copy's path.
String? _upright(String path) {
  try {
    var im = img.decodeJpg(File(path).readAsBytesSync());
    if (im == null) return null;
    im = img.bakeOrientation(im);
    final side = im.width > im.height ? im.width : im.height;
    if (side > 3200) im = im.width >= im.height ? img.copyResize(im, width: 3200) : img.copyResize(im, height: 3200);
    File(path).writeAsBytesSync(img.encodeJpg(im, quality: 92));
    if (side <= 1700) return null;
    final sm = im.width >= im.height ? img.copyResize(im, width: 1600) : img.copyResize(im, height: 1600);
    final dest = '$path.ai.jpg';
    File(dest).writeAsBytesSync(img.encodeJpg(sm, quality: 85));
    return dest;
  } catch (_) {
    return null;
  }
}
