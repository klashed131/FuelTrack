// v0.13.13 (agreed 20 Dec 2026): live item camera, in the spirit of Google Lens.
// Point the camera: every few seconds Tarahum AI looks at the view and marks each item with its type, brand, condition and
// value. Tap an item to capture just that item (cropped); tap the round button to capture the whole view. The camera stays
// open: keep shooting, every photo is read in full by Tarahum AI in the background. "Done" goes back to the list.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'dart:io';
import 'dart:math' as math;
import 'dart:typed_data';

import 'package:camera/camera.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart' hide Text;
import 'package:flutter/services.dart';
import 'package:image/image.dart' as img;
import 'package:path/path.dart' as p;
import 'package:path_provider/path_provider.dart';

import '../api.dart';
import '../i18n.dart';
import 't.dart';

const _cyan = Color(0xFF22D3EE);
const _violet = Color(0xFF8B5CF6);

class _Seen {
  final Rect box; // 0..1 of the upright frame
  final String type;
  final String? brand;
  final int? score;
  final num? lo, hi;
  final bool branded;
  _Seen(this.box, this.type, this.brand, this.score, this.lo, this.hi, this.branded);
}

class LiveItemCamera extends StatefulWidget {
  /// Called with each photo as soon as it is taken (the list starts reading it straight away).
  final void Function(String path) onShot;
  const LiveItemCamera({super.key, required this.onShot});

  @override
  State<LiveItemCamera> createState() => _LiveItemCameraState();
}

class _LiveItemCameraState extends State<LiveItemCamera> with TickerProviderStateMixin {
  CameraController? _c;
  String? _error;
  List<_Seen> _seen = const [];
  bool _sending = false, _shooting = false, _streaming = false;
  DateTime _lastSent = DateTime.fromMillisecondsSinceEpoch(0);
  CameraImage? _latest;
  String? _note;
  int _shots = 0;
  String? _lastThumb;
  String? _flashLabel;
  late final AnimationController _scan = AnimationController(vsync: this, duration: const Duration(milliseconds: 2200))..repeat();
  Timer? _tick;

  bool get _liveSupported => Platform.isIOS;

  @override
  void initState() {
    super.initState();
    _open();
  }

  Future<void> _open() async {
    try {
      final cams = await availableCameras();
      final back = cams.firstWhere((c) => c.lensDirection == CameraLensDirection.back, orElse: () => cams.first);
      final c = CameraController(back, ResolutionPreset.veryHigh, enableAudio: false,
          imageFormatGroup: Platform.isIOS ? ImageFormatGroup.bgra8888 : ImageFormatGroup.jpeg);
      await c.initialize();
      try { await c.setFlashMode(FlashMode.off); } catch (_) {}
      if (!mounted) { await c.dispose(); return; }
      setState(() => _c = c);
      await _startStream();
      _tick = Timer.periodic(const Duration(milliseconds: 600), (_) => _maybeSend());
    } catch (e) {
      if (mounted) setState(() => _error = '$e');
    }
  }

  Future<void> _startStream() async {
    final c = _c;
    if (c == null || !_liveSupported || _streaming) return;
    try {
      await c.startImageStream((f) => _latest = f);
      _streaming = true;
    } catch (_) {}
  }

  Future<void> _stopStream() async {
    final c = _c;
    if (c == null || !_streaming) return;
    try { await c.stopImageStream(); } catch (_) {}
    _streaming = false;
  }

  /// One small frame every ~3 s (the server also limits it) while the camera is open.
  Future<void> _maybeSend() async {
    final f = _latest;
    if (f == null || _sending || _shooting || DateTime.now().difference(_lastSent) < const Duration(seconds: 3)) return;
    _sending = true;
    _lastSent = DateTime.now();
    try {
      final plane = f.planes.first;
      final jpg = await compute(_frameToJpeg, _Frame(Uint8List.fromList(plane.bytes), f.width, f.height, plane.bytesPerRow,
          _c?.description.sensorOrientation ?? 90));
      final dir = await getTemporaryDirectory();
      final path = p.join(dir.path, 'live_frame.jpg');
      await File(path).writeAsBytes(jpg, flush: true);
      final r = await Api.multipart('/api/ai/live-scan', {}, path, field: 'frame').timeout(const Duration(seconds: 20));
      if (!mounted || r is! Map) return;
      if (r['ok'] == true) {
        final list = <_Seen>[];
        for (final x in (r['items'] as List? ?? const [])) {
          final b = (x['box'] as List).map((v) => (v as num).toDouble() / 1000).toList();
          list.add(_Seen(Rect.fromLTRB(b[1], b[0], b[3], b[2]), '${x['type']}', x['brand'] as String?, (x['score'] as num?)?.toInt(),
              x['valueLowAed'] as num?, x['valueHighAed'] as num?, x['branded'] == true));
        }
        setState(() { _seen = list; _note = null; });
      } else if (r['message'] != null) {
        setState(() => _note = '${r['message']}');
      }
    } catch (_) {
      // no connection for a moment: the next frame tries again
    } finally {
      _sending = false;
    }
  }

  /// Takes a photo; when an item was tapped, keeps only that item (with a small margin).
  Future<void> _shoot([_Seen? item]) async {
    final c = _c;
    if (c == null || _shooting) return;
    setState(() { _shooting = true; _flashLabel = item?.type ?? tr('Whole view'); });
    HapticFeedback.mediumImpact();
    try {
      await _stopStream();
      final shot = await c.takePicture();
      unawaited(_startStream());
      final dir = await getApplicationDocumentsDirectory();
      final dest = p.join(dir.path, 'photos', 'item_${DateTime.now().millisecondsSinceEpoch}.jpg');
      await Directory(p.dirname(dest)).create(recursive: true);
      final bytes = await File(shot.path).readAsBytes();
      final out = await compute(_cropJpeg, _Crop(bytes, item?.box));
      await File(dest).writeAsBytes(out, flush: true);
      widget.onShot(dest);
      if (mounted) setState(() { _shots++; _lastThumb = dest; });
    } catch (e) {
      if (mounted) ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text('$e')));
      unawaited(_startStream());
    } finally {
      await Future.delayed(const Duration(milliseconds: 350));
      if (mounted) setState(() { _shooting = false; _flashLabel = null; });
    }
  }

  @override
  void dispose() {
    _tick?.cancel();
    _scan.dispose();
    final c = _c;
    if (c != null) { if (_streaming) { c.stopImageStream().catchError((_) {}); } c.dispose(); }
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final c = _c;
    return Scaffold(
      backgroundColor: Colors.black,
      body: _error != null
          ? Center(child: Padding(padding: const EdgeInsets.all(24), child: Text(_error!, style: const TextStyle(color: Colors.white))))
          : c == null
              ? const Center(child: CircularProgressIndicator(color: _cyan))
              : LayoutBuilder(builder: (context, box) {
                  final screen = Size(box.maxWidth, box.maxHeight);
                  // preview is landscape in the plugin; upright it is height x width
                  final pv = c.value.previewSize ?? const Size(1920, 1080);
                  final pw = math.min(pv.width, pv.height), ph = math.max(pv.width, pv.height);
                  final scale = math.max(screen.width / pw, screen.height / ph);
                  final dx = (screen.width - pw * scale) / 2, dy = (screen.height - ph * scale) / 2;
                  Rect toScreen(Rect r) => Rect.fromLTRB(dx + r.left * pw * scale, dy + r.top * ph * scale, dx + r.right * pw * scale, dy + r.bottom * ph * scale);
                  return Stack(children: [
                    Positioned.fill(child: ClipRect(child: OverflowBox(
                      maxWidth: pw * scale, maxHeight: ph * scale,
                      child: SizedBox(width: pw * scale, height: ph * scale, child: CameraPreview(c)),
                    ))),
                    // scanning line
                    if (_liveSupported)
                      AnimatedBuilder(animation: _scan, builder: (_, __) => Positioned(
                        left: 0, right: 0, top: screen.height * (.12 + .7 * _scan.value),
                        child: Container(height: 2, decoration: BoxDecoration(
                          gradient: LinearGradient(colors: [Colors.transparent, _cyan.withOpacity(.85), Colors.transparent]),
                          boxShadow: [BoxShadow(color: _cyan.withOpacity(.6), blurRadius: 12)])),
                      )),
                    // tap anywhere: the item under the finger (smallest box), or the whole view
                    Positioned.fill(child: GestureDetector(
                      behavior: HitTestBehavior.translucent,
                      onTapUp: (d) {
                        _Seen? hit;
                        for (final s in _seen) {
                          if (toScreen(s.box).contains(d.localPosition) && (hit == null || s.box.width * s.box.height < hit.box.width * hit.box.height)) hit = s;
                        }
                        if (hit != null) _shoot(hit);
                      },
                    )),
                    for (final s in _seen) _itemBox(s, toScreen(s.box)),
                    if (_shooting) Positioned.fill(child: IgnorePointer(child: Container(color: Colors.white.withOpacity(.18)))),
                    _topBar(),
                    _bottomBar(),
                    if (_flashLabel != null)
                      Positioned(top: MediaQuery.of(context).padding.top + 70, left: 0, right: 0,
                        child: Center(child: _glass(Text('✦ ${tr('Captured')}: $_flashLabel',
                            style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800))))),
                  ]);
                }),
    );
  }

  Widget _glass(Widget child, {EdgeInsets pad = const EdgeInsets.symmetric(horizontal: 12, vertical: 8)}) => ClipRRect(
        borderRadius: BorderRadius.circular(14),
        child: Container(
          padding: pad,
          decoration: BoxDecoration(
            color: const Color(0xFF0B1220).withOpacity(.62),
            borderRadius: BorderRadius.circular(14),
            border: Border.all(color: _cyan.withOpacity(.45)),
            boxShadow: [BoxShadow(color: _cyan.withOpacity(.25), blurRadius: 18)],
          ),
          child: child,
        ),
      );

  Widget _itemBox(_Seen s, Rect r) {
    final value = s.lo == null ? null : s.hi != null && s.hi != s.lo ? '${s.lo!.round()}–${s.hi!.round()} AED' : '${s.lo!.round()} AED';
    return Positioned.fromRect(
      rect: r,
      child: IgnorePointer(child: Stack(clipBehavior: Clip.none, children: [
        Positioned.fill(child: CustomPaint(painter: _Brackets())),
        Positioned(left: 0, top: -2, child: Transform.translate(offset: const Offset(0, -46), child: ConstrainedBox(
          constraints: BoxConstraints(maxWidth: math.max(160, r.width)),
          child: _glass(Column(crossAxisAlignment: CrossAxisAlignment.start, mainAxisSize: MainAxisSize.min, children: [
            Text('✦ ${s.type}${s.brand != null && s.brand!.isNotEmpty ? ' · ${s.brand}' : ''}', maxLines: 1, overflow: TextOverflow.ellipsis,
                style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800, fontSize: 13)),
            Text([if (s.score != null) '${tr('Condition')} ${s.score}%', if (value != null) value].join('  ·  '),
                style: const TextStyle(color: _cyan, fontWeight: FontWeight.w700, fontSize: 12)),
          ]), pad: const EdgeInsets.symmetric(horizontal: 10, vertical: 5)),
        ))),
      ])),
    );
  }

  Widget _topBar() => Positioned(
        top: MediaQuery.of(context).padding.top + 8, left: 12, right: 12,
        child: Row(children: [
          _glass(Row(mainAxisSize: MainAxisSize.min, children: [
            Container(width: 8, height: 8, decoration: BoxDecoration(color: _liveSupported ? const Color(0xFF34D399) : Colors.grey, shape: BoxShape.circle,
                boxShadow: [if (_liveSupported) const BoxShadow(color: Color(0xFF34D399), blurRadius: 8)])),
            const SizedBox(width: 8),
            Text(_liveSupported ? '✦ Tarahum AI · ${tr('Live')}' : '✦ Tarahum AI', style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800)),
          ])),
          const Spacer(),
          if (_note != null) Flexible(child: _glass(Text(_note!, maxLines: 2, style: const TextStyle(color: Colors.white70, fontSize: 11)))),
        ]),
      );

  Widget _bottomBar() => Positioned(
        left: 0, right: 0, bottom: 0,
        child: Container(
          padding: EdgeInsets.fromLTRB(18, 14, 18, MediaQuery.of(context).padding.bottom + 14),
          decoration: const BoxDecoration(gradient: LinearGradient(begin: Alignment.bottomCenter, end: Alignment.topCenter,
              colors: [Color(0xCC000000), Colors.transparent])),
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            Text(_liveSupported ? tr('Tap an item to capture just that item, or the round button for the whole view.') : tr('Take photos one after another, then tap Done.'),
                textAlign: TextAlign.center, style: const TextStyle(color: Colors.white70, fontSize: 12)),
            const SizedBox(height: 12),
            Row(mainAxisAlignment: MainAxisAlignment.spaceBetween, children: [
              SizedBox(width: 64, height: 64, child: _lastThumb == null ? null : Stack(children: [
                ClipRRect(borderRadius: BorderRadius.circular(12), child: Image.file(File(_lastThumb!), width: 64, height: 64, fit: BoxFit.cover)),
                Positioned(right: -2, top: -2, child: Container(
                  padding: const EdgeInsets.symmetric(horizontal: 7, vertical: 2),
                  decoration: BoxDecoration(gradient: const LinearGradient(colors: [_violet, _cyan]), borderRadius: BorderRadius.circular(10)),
                  child: Text('$_shots', style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800, fontSize: 12)))),
              ])),
              GestureDetector(
                onTap: () => _shoot(),
                child: Container(
                  width: 78, height: 78,
                  decoration: BoxDecoration(shape: BoxShape.circle, border: Border.all(color: Colors.white, width: 4),
                      boxShadow: [BoxShadow(color: _cyan.withOpacity(.55), blurRadius: 22)]),
                  child: Padding(padding: const EdgeInsets.all(5), child: Container(decoration: const BoxDecoration(shape: BoxShape.circle,
                      gradient: LinearGradient(colors: [_violet, _cyan])))),
                ),
              ),
              SizedBox(width: 64, child: TextButton(
                onPressed: () => Navigator.pop(context),
                child: Text(tr('Done'), style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800, fontSize: 16)),
              )),
            ]),
          ]),
        ),
      );
}

class _Brackets extends CustomPainter {
  @override
  void paint(Canvas canvas, Size s) {
    final glow = Paint()..color = _cyan.withOpacity(.35)..strokeWidth = 7..style = PaintingStyle.stroke..maskFilter = const MaskFilter.blur(BlurStyle.normal, 5);
    final line = Paint()..color = _cyan..strokeWidth = 3..style = PaintingStyle.stroke..strokeCap = StrokeCap.round;
    final l = math.min(26.0, math.min(s.width, s.height) / 3);
    final path = Path()
      ..moveTo(0, l)..lineTo(0, 0)..lineTo(l, 0)
      ..moveTo(s.width - l, 0)..lineTo(s.width, 0)..lineTo(s.width, l)
      ..moveTo(s.width, s.height - l)..lineTo(s.width, s.height)..lineTo(s.width - l, s.height)
      ..moveTo(l, s.height)..lineTo(0, s.height)..lineTo(0, s.height - l);
    canvas.drawPath(path, glow);
    canvas.drawPath(path, line);
    canvas.drawRect(Offset.zero & s, Paint()..color = _cyan.withOpacity(.06));
  }

  @override
  bool shouldRepaint(covariant CustomPainter oldDelegate) => false;
}

// ------------------------------------------------------------------ image work in a background isolate
class _Frame {
  final Uint8List bytes;
  final int width, height, rowStride, rotation;
  _Frame(this.bytes, this.width, this.height, this.rowStride, this.rotation);
}

/// iPhone camera frame (BGRA, sensor orientation) → upright JPEG, about 640 px on the long side.
Uint8List _frameToJpeg(_Frame f) {
  var im = img.Image.fromBytes(width: f.width, height: f.height, bytes: f.bytes.buffer, rowStride: f.rowStride,
      numChannels: 4, order: img.ChannelOrder.bgra);
  if (im.width > im.height) im = img.copyRotate(im, angle: f.rotation == 270 ? 270 : 90);
  im = img.copyResize(im, width: im.width >= im.height ? 640 : null, height: im.height > im.width ? 640 : null, interpolation: img.Interpolation.average);
  return Uint8List.fromList(img.encodeJpg(im, quality: 70));
}

class _Crop {
  final Uint8List bytes;
  final Rect? box;
  _Crop(this.bytes, this.box);
}

/// The photo turned upright; when an item was tapped, only that item with a margin. Long side at most 1600 px.
Uint8List _cropJpeg(_Crop c) {
  var im = img.decodeJpg(c.bytes);
  if (im == null) return c.bytes;
  im = img.bakeOrientation(im);
  final b = c.box;
  if (b != null) {
    final mx = b.width * .08, my = b.height * .08;
    final l = ((b.left - mx).clamp(0.0, 1.0) * im.width).round(), t = ((b.top - my).clamp(0.0, 1.0) * im.height).round();
    final r = ((b.right + mx).clamp(0.0, 1.0) * im.width).round(), btm = ((b.bottom + my).clamp(0.0, 1.0) * im.height).round();
    if (r - l > 40 && btm - t > 40) im = img.copyCrop(im, x: l, y: t, width: r - l, height: btm - t);
  }
  if (math.max(im.width, im.height) > 1600) {
    im = img.copyResize(im, width: im.width >= im.height ? 1600 : null, height: im.height > im.width ? 1600 : null, interpolation: img.Interpolation.average);
  }
  return Uint8List.fromList(img.encodeJpg(im, quality: 80));
}
