import 'dart:convert';
import 'dart:io';
import 'package:camera/camera.dart';
import 'package:flutter/material.dart' hide Text;
import 't.dart';
import 'package:flutter/services.dart';
import 'package:ft_vision/ft_vision.dart';
import 'package:path/path.dart' as p;
import 'package:path_provider/path_provider.dart';
import '../odometer_reader.dart';
import 'theme.dart';
import '../i18n.dart';

/// Result of an odometer photo.
class OdometerCapture {
  final String? photoPath;   // v0.13.27: null when the driver typed the number and the camera gave no picture
  final double? ocrValue;
  final OcrConfidence confidence;
  final double? expected;
  final double confirmed;
  final List<VisionText> texts;
  final Rect box;
  OdometerCapture(this.photoPath, this.ocrValue, this.confidence, this.expected, this.confirmed, this.texts, this.box);

  bool get edited => ocrValue == null || (ocrValue! - confirmed).abs() > 0.5;
  String get textsJson => jsonEncode(texts.map((t) => {'text': t.text, 'confidence': t.confidence, 'frame': t.rank}).toList());
  String get confidenceName => switch (confidence) {
        OcrConfidence.high => 'High', OcrConfidence.medium => 'Medium', OcrConfidence.low => 'Low', _ => 'None' };
}

enum CameraMode { odometer, receipt, setupBox, odometerAi }

/// Camera with a guide box. Odometer mode reads only what is inside the box.
class CameraPage extends StatefulWidget {
  final CameraMode mode;
  final String title;
  final Rect? box;                 // normalised 0..1 (from the car's odometer profile)
  final int? digits;
  final double? lastKm;
  final double? gpsKmSinceLast;
  final String style;
  const CameraPage({super.key, required this.mode, required this.title, this.box, this.digits, this.lastKm, this.gpsKmSinceLast, this.style = ''});

  @override
  State<CameraPage> createState() => _CameraPageState();
}

class _CameraPageState extends State<CameraPage> {
  CameraController? _cam;
  String? _error;
  bool _busy = false;
  bool _torch = false;
  late Rect _box;

  @override
  void initState() {
    super.initState();
    _box = widget.box != null && widget.box!.width > 0.05
        ? widget.box!
        : widget.mode == CameraMode.receipt
            ? const Rect.fromLTWH(0.06, 0.08, 0.88, 0.84)
            : const Rect.fromLTWH(0.15, 0.42, 0.70, 0.14);
    _init();
  }

  Future<void> _init() async {
    try {
      final cams = await availableCameras();
      final back = cams.firstWhere((c) => c.lensDirection == CameraLensDirection.back, orElse: () => cams.first);
      final c = CameraController(back, ResolutionPreset.veryHigh, enableAudio: false, imageFormatGroup: ImageFormatGroup.jpeg);
      await c.initialize();
      await c.setFocusMode(FocusMode.auto);
      if (!mounted) return;
      setState(() => _cam = c);
    } on CameraException catch (e) {
      setState(() => _error = e.code == 'CameraAccessDenied'
          ? (Platform.isAndroid ? 'Camera access is off. Open Settings → Apps → Tarahum Logistics → Permissions → Camera.' : 'Camera access is off. Open iPhone Settings → Tarahum Logistics → Camera.')
          : 'Camera error: ${e.description}');
    }
  }

  @override
  void dispose() {
    _cam?.dispose();
    super.dispose();
  }

  Future<void> _capture() async {
    final c = _cam;
    if (c == null || _busy) return;
    setState(() => _busy = true);
    HapticFeedback.mediumImpact();
    try {
      final shot = await c.takePicture();
      final dir = await getApplicationDocumentsDirectory();
      final dest = p.join(dir.path, 'photos', '${DateTime.now().millisecondsSinceEpoch}.jpg');
      await Directory(p.dirname(dest)).create(recursive: true);
      await File(shot.path).copy(dest);
      if (_torch) await c.setFlashMode(FlashMode.off);

      if (!mounted) return;
      // v0.17.41 (Android, same as iPhone): one tap - the whole photo goes to Tarahum AI
      if (widget.mode == CameraMode.odometerAi) {
        Navigator.pop(context, dest);
        return;
      }
      if (widget.mode == CameraMode.setupBox) {
        Navigator.pop(context, (dest, _box));
        return;
      }
      if (widget.mode == CameraMode.receipt) {
        final texts = await FtVision.recognize(dest);
        if (!mounted) return;
        Navigator.pop(context, (dest, texts.where((t) => t.rank == 0).map((t) => t.text).join('\n')));
        return;
      }
      // Odometer: read inside the box (a little margin helps when the box is tight)
      const m = 0.03;
      final texts = await FtVision.recognize(dest,
          x: (_box.left - m).clamp(0.0, 1.0).toDouble(), y: (_box.top - m).clamp(0.0, 1.0).toDouble(),
          w: (_box.width + 2 * m).clamp(0.0, 1.0).toDouble(), h: (_box.height + 2 * m).clamp(0.0, 1.0).toDouble());
      final r = OdometerReader.read(texts, digits: widget.digits, lastKm: widget.lastKm, gpsKmSinceLast: widget.gpsKmSinceLast, style: widget.style);
      if (!mounted) return;
      final confirmed = await Navigator.push<OdometerCapture>(
          context, MaterialPageRoute(builder: (_) => ConfirmReadingPage(photo: dest, result: r, texts: texts, box: _box)));
      if (confirmed != null && mounted) Navigator.pop(context, confirmed);
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text('Could not take the photo: $e')));
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = _cam;
    final hint = switch (widget.mode) {
      CameraMode.odometer => 'Fit the odometer numbers inside the box',
      CameraMode.receipt => 'Fit the whole fuel receipt inside the frame',
      CameraMode.setupBox => 'Move and resize the box over the odometer (drag the corner)',
      CameraMode.odometerAi => 'Point at the odometer and tap the button',
    };
    return Scaffold(
      backgroundColor: Colors.black,
      appBar: AppBar(
        backgroundColor: Colors.black, foregroundColor: Colors.white, title: Text(widget.title, style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w700)),
        actions: [
          if (c != null)
            IconButton(
              icon: Icon(_torch ? Icons.flash_on : Icons.flash_off),
              onPressed: () async {
                _torch = !_torch;
                await c.setFlashMode(_torch ? FlashMode.torch : FlashMode.off);
                setState(() {});
              },
            ),
        ],
      ),
      body: _error != null
          ? Center(child: Padding(padding: const EdgeInsets.all(24), child: Text(_error!, style: const TextStyle(color: Colors.white), textAlign: TextAlign.center)))
          : c == null
              ? const Center(child: CircularProgressIndicator())
              : Column(children: [
                  Expanded(
                    child: Center(
                      child: AspectRatio(
                        aspectRatio: 1 / c.value.aspectRatio,
                        child: LayoutBuilder(builder: (context, size) {
                          final W = size.maxWidth, H = size.maxHeight;
                          final rect = Rect.fromLTWH(_box.left * W, _box.top * H, _box.width * W, _box.height * H);
                          return Stack(children: [
                            Positioned.fill(child: CameraPreview(c)),
                            Positioned.fill(child: CustomPaint(painter: _Shade(rect))),
                            Positioned.fromRect(
                              rect: rect,
                              child: GestureDetector(
                                onPanUpdate: widget.mode == CameraMode.receipt ? null : (d) => setState(() {
                                  _box = _box.shift(Offset(d.delta.dx / W, d.delta.dy / H));
                                  _box = Rect.fromLTWH(_box.left.clamp(0.0, 1 - _box.width).toDouble(), _box.top.clamp(0.0, 1 - _box.height).toDouble(), _box.width, _box.height);
                                }),
                                child: Container(decoration: BoxDecoration(border: Border.all(color: Brand.accent, width: 3), borderRadius: BorderRadius.circular(10))),
                              ),
                            ),
                            if (widget.mode != CameraMode.receipt)
                              Positioned(
                                left: rect.right - 22, top: rect.bottom - 22,
                                child: GestureDetector(
                                  onPanUpdate: (d) => setState(() {
                                    final w = (_box.width + d.delta.dx / W).clamp(0.15, 1 - _box.left).toDouble();
                                    final h = (_box.height + d.delta.dy / H).clamp(0.05, 1 - _box.top).toDouble();
                                    _box = Rect.fromLTWH(_box.left, _box.top, w, h);
                                  }),
                                  child: Container(width: 36, height: 36,
                                      decoration: BoxDecoration(color: Brand.accent, shape: BoxShape.circle, border: Border.all(color: Colors.white, width: 2)),
                                      child: const Icon(Icons.open_in_full, size: 18, color: Colors.white)),
                                ),
                              ),
                          ]);
                        }),
                      ),
                    ),
                  ),
                  Padding(padding: const EdgeInsets.fromLTRB(16, 10, 16, 4), child: Text(hint, style: const TextStyle(color: Colors.white70), textAlign: TextAlign.center)),
                  SafeArea(
                    top: false,
                    child: Padding(
                      padding: const EdgeInsets.all(16),
                      child: GestureDetector(
                        onTap: _capture,
                        child: Container(
                          width: 76, height: 76,
                          decoration: BoxDecoration(shape: BoxShape.circle, border: Border.all(color: Colors.white, width: 4)),
                          child: Center(child: _busy
                              ? const CircularProgressIndicator(color: Colors.white)
                              : Container(width: 60, height: 60, decoration: const BoxDecoration(color: Colors.white, shape: BoxShape.circle))),
                        ),
                      ),
                    ),
                  ),
                ]),
    );
  }
}

class _Shade extends CustomPainter {
  final Rect hole;
  _Shade(this.hole);
  @override
  void paint(Canvas canvas, Size size) {
    final path = Path()
      ..addRect(Offset.zero & size)
      ..addRRect(RRect.fromRectAndRadius(hole, const Radius.circular(10)))
      ..fillType = PathFillType.evenOdd;
    canvas.drawPath(path, Paint()..color = Colors.black54);
  }

  @override
  bool shouldRepaint(_Shade old) => old.hole != hole;
}

/// Shows what was read; the driver confirms or corrects it.
class ConfirmReadingPage extends StatefulWidget {
  final String? photo;
  final OdometerResult result;
  final List<VisionText> texts;
  final Rect box;
  final bool typed;   // opened from "Type it": empty number, keyboard ready
  const ConfirmReadingPage({super.key, required this.photo, required this.result, required this.texts, required this.box, this.typed = false});
  @override
  State<ConfirmReadingPage> createState() => _ConfirmReadingState();
}

class _ConfirmReadingState extends State<ConfirmReadingPage> {
  late final TextEditingController _ctl =
      TextEditingController(text: widget.typed ? '' : widget.result.value?.toStringAsFixed(0) ?? '');

  @override
  Widget build(BuildContext context) {
    final r = widget.result;
    final (color, label) = switch (r.confidence) {
      OcrConfidence.high => (Brand.ok, 'Read clearly'),
      OcrConfidence.medium => (Brand.warn, 'Please check'),
      OcrConfidence.low => (Brand.bad, 'Not sure'),
      _ => (Brand.bad, 'Could not read'),
    };
    return Scaffold(
      appBar: AppBar(title: Text(widget.typed ? 'Type the odometer reading' : 'Confirm odometer')),
      body: ListView(padding: const EdgeInsets.all(20), children: [
        if (widget.photo != null) ClipRRect(borderRadius: BorderRadius.circular(14), child: Image.file(File(widget.photo!), height: 220, fit: BoxFit.cover)),
        const SizedBox(height: 18),
        if (!widget.typed) Row(children: [
          Container(padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
              decoration: BoxDecoration(color: color.withOpacity(.12), borderRadius: BorderRadius.circular(99)),
              child: Text(label, style: TextStyle(color: color, fontWeight: FontWeight.w600))),
          const SizedBox(width: 10),
          Expanded(child: Text(r.message, style: const TextStyle(color: Brand.ink2))),
        ]),
        const SizedBox(height: 16),
        TextField(
          controller: _ctl, autofocus: widget.typed || r.confidence != OcrConfidence.high,
          keyboardType: TextInputType.number, inputFormatters: [FilteringTextInputFormatter.digitsOnly],
          style: const TextStyle(fontSize: 40, fontWeight: FontWeight.w700, letterSpacing: 2, fontFeatures: [FontFeature.tabularFigures()]),
          textAlign: TextAlign.center,
          decoration: InputDecoration(suffixText: 'km', border: OutlineInputBorder()),
        ),
        if (r.expected != null) Padding(padding: const EdgeInsets.only(top: 8), child: Text('${tr('Expected about')} ${r.expected!.toStringAsFixed(0)} ${tr('km')}', textAlign: TextAlign.center, style: const TextStyle(color: Brand.ink2))),
        const SizedBox(height: 24),
        FilledButton(
          style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
          onPressed: () {
            final v = double.tryParse(_ctl.text);
            // v0.13.34: say why nothing happens (the button did nothing on an empty number)
            if (v == null || v <= 0) { snack(context, 'Type the odometer number first.', error: true); return; }
            Navigator.pop(context, OdometerCapture(widget.photo, r.value, r.confidence, r.expected, v, widget.texts, widget.box));
          },
          child: const Text('Confirm reading', style: TextStyle(fontSize: 17)),
        ),
        TextButton(onPressed: () => Navigator.pop(context), child: Text(widget.typed ? 'Back to the camera' : 'Retake photo')),
      ]),
    );
  }
}
