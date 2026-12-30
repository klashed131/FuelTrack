// First sign-in steps: agreement and signature, the car and its registration card (Mulkiya),
// a welcome screen and a short guided tour. Also the signature pad and paper scanner used elsewhere.
import '../fleet_service.dart';
import 'dart:convert';
import 'dart:io';
import 'dart:ui' as ui;
import 'package:flutter/material.dart' hide Text;
import 'package:flutter/widgets.dart' as w;
import 'package:ft_vision/ft_vision.dart';
import 'package:image_picker/image_picker.dart';
import 'package:flutter/gestures.dart';
import 't.dart';
import '../api.dart';
import '../app_state.dart';
import '../db.dart';
import '../i18n.dart';
import 'camera_page.dart';
import 'car_setup_page.dart';
import 'login_page.dart';
import 'theme.dart';

/// The home screen's context, so the tour can be replayed from Settings.
BuildContext? homeContext;

class Onboarding {
  static bool _running = false;
  static bool _cardLater = false; // "add the registration card later" chosen in this session

  /// Runs any step the employee still has to do. Returns true when the employee may record trips
  /// (agreement signed, or not required for this account). Safe to call often.
  static Future<bool> ensure(BuildContext context, {bool showTour = true, bool forTrip = false, bool agreementOnly = false}) async {
    if (_running) return false;
    _running = true;
    try {
      Map<String, dynamic> st;
      try {
        st = Map<String, dynamic>.from(await Api.get('/api/onboarding'));
      } catch (e) {
        // No connection: allow only someone who has already signed on this phone
        if (await LocalDb.get('agreementSigned') == true) return true;
        if (context.mounted) {
          snack(context, 'The agreement could not be loaded. Connect to the internet and try again. You must sign it before recording trips.', error: true);
        }
        return false;
      }
      var didSteps = false;
      if (st['needsAgreement'] == true) {
        if (st['agreement'] == null || !context.mounted) return false;
        final ok = await Navigator.push<bool>(context, MaterialPageRoute(fullscreenDialog: true,
            builder: (_) => AgreementPage(agreement: Map<String, dynamic>.from(st['agreement']))));
        if (ok != true) return false;
        didSteps = true;
        st = Map<String, dynamic>.from(await Api.get('/api/onboarding'));
      }
      await LocalDb.put('agreementSigned', true);
      if (agreementOnly) return true;   // v0.17.21: fleet drivers and helpers (Tarahum vans): the agreement only
      var tripsBlocked = false;
      if (st['needsCar'] == true && st['noCarForWork'] != true) {
        if (!context.mounted) return false;
        if (forTrip || !_cardLater) {
          final r = await Navigator.push<Object?>(context, MaterialPageRoute(fullscreenDialog: true,
              builder: (_) => CarOnboardingPage(car: st['car'] == null ? null : Map<String, dynamic>.from(st['car']), allowLater: true)));
          if (r == true) {
            didSteps = true;
          } else {
            _cardLater = true;
            tripsBlocked = true;
            if (r != 'later') return false;
          }
        } else {
          tripsBlocked = true;
        }
      }
      if (tripsBlocked && forTrip) {
        if (context.mounted) snack(context, 'Upload your car registration card (Mulkiya) before recording trips.', error: true);
        return false;
      }
      if (didSteps) await AppState.I.pull().catchError((_) {});
      if (showTour && st['tourAppDone'] != true && context.mounted) {
        await Navigator.push(context, MaterialPageRoute(fullscreenDialog: true, builder: (_) => const WelcomePage()));
        if (context.mounted) await AppTour.start(context);
      }
      return !tripsBlocked;
    } catch (_) {
      return false;
    } finally {
      _running = false;
    }
  }
}

// ---------------------------------------------------------------- agreement

class AgreementPage extends StatefulWidget {
  final Map<String, dynamic> agreement;
  const AgreementPage({super.key, required this.agreement});
  @override
  State<AgreementPage> createState() => _AgreementPageState();
}

class _AgreementPageState extends State<AgreementPage> {
  late Map<String, dynamic> _a = widget.agreement;
  List<String> get _statements => (_a['statements'] as List? ?? const []).map((e) => '$e').toList();
  late List<bool> _ticks = List.filled(_statements.length, false);

  @override
  void initState() {
    super.initState();
    AppLang.code.addListener(_reload);
  }

  @override
  void dispose() {
    AppLang.code.removeListener(_reload);
    super.dispose();
  }

  Future<void> _reload() async {
    try {
      final st = await Api.get('/api/onboarding');
      if (st is Map && st['agreement'] is Map && mounted) {
        setState(() { _a = Map<String, dynamic>.from(st['agreement']); if (_ticks.length != _statements.length) _ticks = List.filled(_statements.length, false); });
      }
    } catch (_) {}
  }
  final _decl = TextEditingController();
  final _pad = GlobalKey<SignaturePadState>();
  bool _busy = false;

  Future<void> _sign() async {
    if (_ticks.contains(false)) { snack(context, 'Tick every statement to continue.', error: true); return; }
    final png = await _pad.currentState?.toPng();
    if (png == null) { snack(context, 'Please sign inside the box.', error: true); return; }
    setState(() => _busy = true);
    try {
      final r = await Api.post('/api/onboarding/sign', {
        'language': _a['language'] ?? AppLang.code.value, 'tickedCount': _ticks.length,
        'declaration': _decl.text.trim().isEmpty ? null : _decl.text.trim(),
        'signaturePng': png, 'device': '${Platform.operatingSystem} app',
      });
      AppState.I.me?['locationConsentUtc'] = DateTime.now().toUtc().toIso8601String();
      if (!mounted) return;
      snack(context, '${tr('Signed · reference')} ${r is Map ? r['referenceNo'] ?? '' : ''}');
      Navigator.pop(context, true);
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final a = _a;
    final emp = Map<String, dynamic>.from(a['employee'] ?? {});
    return PopScope(
      canPop: false,
      child: Scaffold(
        appBar: AppBar(automaticallyImplyLeading: false, title: const Text('Agreement'), actions: const [LangSwitch()]),
        body: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 40), children: [
          const _Steps(1),
          const SizedBox(height: 10),
          w.Text('${a['title'] ?? ''}', style: const TextStyle(fontSize: 21, fontWeight: FontWeight.w800, color: Brand.navy)),
          const SizedBox(height: 4),
          Text('Version ${a['versionNo']}.0 · Please read the agreement, tick each statement and sign at the end.',
              style: const TextStyle(color: Brand.ink2)),
          const SizedBox(height: 12),
          Panel(padding: const EdgeInsets.all(12), child: Column(children: [
            _who('Employee name', emp['fullName']), _who('Employee ID', emp['employeeNo']),
            _who('Job title', emp['jobTitle']), _who('Department', emp['department']),
          ])),
          const SizedBox(height: 12),
          Container(
            decoration: BoxDecoration(color: const Color(0xFFF8FAFC), border: Border.all(color: Brand.line), borderRadius: BorderRadius.circular(14)),
            padding: const EdgeInsets.fromLTRB(14, 4, 14, 14),
            child: MarkdownText('${a['body'] ?? ''}'),
          ),
          const SizedBox(height: 14),
          // v0.13.26: one tick for all the statements
          Container(
            decoration: BoxDecoration(color: const Color(0xFFEEF2FF), border: Border.all(color: const Color(0xFFC7D2FE)), borderRadius: BorderRadius.circular(12)),
            child: CheckboxListTile(
              tristate: true,
              value: _ticks.every((t) => t) ? true : _ticks.any((t) => t) ? null : false,
              controlAffinity: ListTileControlAffinity.leading, contentPadding: const EdgeInsets.symmetric(horizontal: 6),
              onChanged: (_) => setState(() { final v = !_ticks.every((t) => t); _ticks = List.filled(_statements.length, v); }),
              title: w.Text(_a['language'] == 'ar' ? 'تحديد الكل: قرأت جميع البنود أدناه وأوافق عليها' : 'Select all: I have read and agree to all the statements below',
                  style: const TextStyle(fontSize: 14.5, fontWeight: FontWeight.w700, height: 1.35)),
            ),
          ),
          const SizedBox(height: 4),
          for (var i = 0; i < _statements.length; i++)
            CheckboxListTile(
              value: _ticks[i], contentPadding: EdgeInsets.zero, controlAffinity: ListTileControlAffinity.leading,
              onChanged: (v) => setState(() => _ticks[i] = v == true),
              title: w.Text(_statements[i], style: const TextStyle(fontSize: 14.5, height: 1.35)),
            ),
          const SizedBox(height: 8),
          TextField(controller: _decl, maxLines: 2,
              decoration: InputDecoration(labelText: tr('Declaration of interests (write "None" if there is nothing to declare)'))),
          const SizedBox(height: 16),
          Row(children: [
            const Expanded(child: Text('Your signature', style: TextStyle(fontWeight: FontWeight.w700))),
            TextButton(onPressed: () => _pad.currentState?.clear(), child: const Text('Clear')),
          ]),
          SignaturePad(key: _pad),
          const SizedBox(height: 4),
          const Text('Sign with your finger inside the box.', style: TextStyle(color: Brand.ink2, fontSize: 12)),
          const SizedBox(height: 18),
          FilledButton.icon(
            onPressed: _busy ? null : _sign, icon: const Icon(Icons.draw_outlined),
            style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
            label: Text(_busy ? 'Saving…' : 'Sign and continue'),
          ),
          const SizedBox(height: 8),
          TextButton(onPressed: () async {
            await Api.logout();
            await FleetService.I.reset();
            if (context.mounted) Navigator.of(context).pushAndRemoveUntil(MaterialPageRoute(builder: (_) => const LoginPage()), (_) => false);
          }, child: const Text('Sign out')),
        ]),
      ),
    );
  }

  Widget _who(String label, Object? v) => Padding(
        padding: const EdgeInsets.symmetric(vertical: 3),
        child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          SizedBox(width: 120, child: Text(label, style: const TextStyle(color: Brand.ink2, fontSize: 13))),
          Expanded(child: w.Text('${v ?? '—'}', style: const TextStyle(fontWeight: FontWeight.w600))),
        ]),
      );
}

class _Steps extends StatelessWidget {
  final int at;
  const _Steps(this.at);
  @override
  Widget build(BuildContext context) {
    const names = ['Agreement', 'Your car', 'Start'];
    return Wrap(spacing: 6, runSpacing: 6, children: [
      for (var i = 0; i < 3; i++)
        Container(
          padding: const EdgeInsets.symmetric(horizontal: 11, vertical: 5),
          decoration: BoxDecoration(
            color: i + 1 == at ? Brand.navy : i + 1 < at ? const Color(0xFFDCFCE7) : const Color(0xFFEEF2F7),
            borderRadius: BorderRadius.circular(99)),
          child: Text('${i + 1}. ${tr(names[i])}${i + 1 < at ? ' ✓' : ''}',
              style: TextStyle(fontSize: 12.5, color: i + 1 == at ? Colors.white : i + 1 < at ? const Color(0xFF166534) : Brand.ink2)),
        ),
    ]);
  }
}

/// Small markdown renderer for the agreement: headings, paragraphs, **bold** and tables.
class MarkdownText extends StatelessWidget {
  final String md;
  const MarkdownText(this.md, {super.key});

  static List<TextSpan> _spans(String s, TextStyle base) {
    final out = <TextSpan>[];
    final parts = s.split('**');
    for (var i = 0; i < parts.length; i++) {
      if (parts[i].isEmpty) continue;
      out.add(TextSpan(text: parts[i], style: i.isOdd ? base.copyWith(fontWeight: FontWeight.w700) : base));
    }
    return out;
  }

  @override
  Widget build(BuildContext context) {
    const base = TextStyle(fontSize: 14, height: 1.5, color: Brand.ink);
    final kids = <Widget>[];
    final lines = md.replaceAll('\r', '').split('\n');
    for (var i = 0; i < lines.length; i++) {
      final l = lines[i].trim();
      if (l.isEmpty) continue;
      if (l.startsWith('#')) {
        kids.add(Padding(padding: const EdgeInsets.only(top: 14, bottom: 4),
            child: w.Text(l.replaceFirst(RegExp(r'^#+\s*'), ''), style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w800, color: Brand.navy))));
      } else if (l.startsWith('|')) {
        final rows = <List<String>>[];
        while (i < lines.length && lines[i].trim().startsWith('|')) {
          final cells = lines[i].trim().split('|').map((c) => c.trim()).toList();
          cells.removeAt(0);
          if (cells.isNotEmpty && cells.last.isEmpty) cells.removeLast();
          if (!cells.every((c) => RegExp(r'^:?-{2,}:?$').hasMatch(c))) rows.add(cells);
          i++;
        }
        i--;
        if (rows.isEmpty) continue;
        final head = rows.first;
        for (final r in rows.skip(1)) {
          kids.add(Container(
            margin: const EdgeInsets.only(top: 8), padding: const EdgeInsets.all(10),
            decoration: BoxDecoration(color: Colors.white, border: Border.all(color: Brand.line), borderRadius: BorderRadius.circular(10)),
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              for (var c = 0; c < r.length; c++)
                Padding(padding: const EdgeInsets.only(bottom: 3), child: RichText(text: TextSpan(children: [
                  if (c > 0 && c < head.length) TextSpan(text: '${head[c]}: ', style: base.copyWith(color: Brand.ink2, fontSize: 13)),
                  ..._spans(r[c], c == 0 ? base.copyWith(fontWeight: FontWeight.w700) : base.copyWith(fontSize: 13)),
                ]))),
            ]),
          ));
        }
      } else {
        kids.add(Padding(padding: const EdgeInsets.only(top: 6), child: RichText(text: TextSpan(children: _spans(l, base)))));
      }
    }
    return Column(crossAxisAlignment: CrossAxisAlignment.start, children: kids);
  }
}

// ---------------------------------------------------------------- signature pad

class SignaturePad extends StatefulWidget {
  final double height;
  const SignaturePad({super.key, this.height = 180});
  @override
  State<SignaturePad> createState() => SignaturePadState();
}

class SignaturePadState extends State<SignaturePad> {
  final List<List<Offset>> _strokes = [];
  Size _size = Size.zero;

  void clear() => setState(() => _strokes.clear());
  bool get isEmpty => _strokes.fold<int>(0, (n, s) => n + s.length) < 8;

  /// The signature as a PNG data URL, or null when nothing (or almost nothing) was drawn.
  Future<String?> toPng() async {
    if (isEmpty || _size == Size.zero) return null;
    const scale = 2.0;
    final rec = ui.PictureRecorder();
    final canvas = Canvas(rec)..scale(scale);
    canvas.drawRect(Offset.zero & _size, Paint()..color = Colors.white);
    _SigPainter(_strokes).paint(canvas, _size);
    final img = await rec.endRecording().toImage((_size.width * scale).round(), (_size.height * scale).round());
    final bytes = await img.toByteData(format: ui.ImageByteFormat.png);
    if (bytes == null) return null;
    return 'data:image/png;base64,${base64Encode(bytes.buffer.asUint8List())}';
  }

  @override
  Widget build(BuildContext context) => LayoutBuilder(builder: (_, c) {
        _size = Size(c.maxWidth, widget.height);
        // The eager recognizer wins every touch inside the box, so the page stays still while signing.
        return RawGestureDetector(
          gestures: {
            EagerGestureRecognizer: GestureRecognizerFactoryWithHandlers<EagerGestureRecognizer>(() => EagerGestureRecognizer(), (_) {}),
          },
          child: Listener(
            behavior: HitTestBehavior.opaque,
            onPointerDown: (e) => setState(() => _strokes.add([e.localPosition])),
            onPointerMove: (e) {
              if (_strokes.isEmpty) return;
              final p = e.localPosition;
              if (p.dx < 0 || p.dy < 0 || p.dx > _size.width || p.dy > _size.height) return;
              setState(() => _strokes.last.add(p));
            },
            child: Container(
              height: widget.height, width: double.infinity,
              decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(12),
                  border: Border.all(color: const Color(0xFF94A3B8), width: 1.4)),
              child: ClipRRect(borderRadius: BorderRadius.circular(12), child: CustomPaint(painter: _SigPainter(_strokes))),
            ),
          ),
        );
      });
}

class _SigPainter extends CustomPainter {
  final List<List<Offset>> strokes;
  _SigPainter(this.strokes);
  @override
  void paint(Canvas canvas, Size size) {
    final p = Paint()..color = const Color(0xFF0B1F4D)..strokeWidth = 2.6..strokeCap = StrokeCap.round..strokeJoin = StrokeJoin.round..style = PaintingStyle.stroke;
    for (final s in strokes) {
      if (s.length == 1) { canvas.drawCircle(s.first, 1.3, p..style = PaintingStyle.fill); p.style = PaintingStyle.stroke; continue; }
      final path = Path()..moveTo(s.first.dx, s.first.dy);
      for (final o in s.skip(1)) { path.lineTo(o.dx, o.dy); }
      canvas.drawPath(path, p);
    }
  }
  @override
  bool shouldRepaint(covariant _SigPainter old) => true;
}

// ---------------------------------------------------------------- paper scanner

/// Gets a paper document (receipt, registration card): scan it with the camera, or choose a photo already on the phone.
/// Returns (photo path, recognised text) or null.
Future<(String, String)?> scanPaper(BuildContext context, String title) async {
  final choice = await showModalBottomSheet<String>(
    context: context,
    builder: (ctx) => SafeArea(child: Column(mainAxisSize: MainAxisSize.min, children: [
      ListTile(title: Text(title, style: const TextStyle(fontWeight: FontWeight.w700))),
      ListTile(leading: const Icon(Icons.document_scanner_outlined), title: const Text('Take a photo'), onTap: () => Navigator.pop(ctx, 'camera')),
      ListTile(leading: const Icon(Icons.photo_library_outlined), title: const Text('Choose from photos'), onTap: () => Navigator.pop(ctx, 'gallery')),
      const SizedBox(height: 8),
    ])),
  );
  if (choice == null || !context.mounted) return null;
  if (choice == 'gallery') {
    final x = await ImagePicker().pickImage(source: ImageSource.gallery, maxWidth: 2400, maxHeight: 2400, imageQuality: 90);
    if (x == null) return null;
    final texts = await FtVision.recognize(x.path).catchError((_) => <VisionText>[]);
    return (x.path, texts.where((t) => t.rank == 0).map((t) => t.text).join('\n'));
  }
  final doc = await FtVision.scanDocument().catchError((_) => null);
  if (doc != null) {
    final texts = await FtVision.recognize(doc);
    return (doc, texts.where((t) => t.rank == 0).map((t) => t.text).join('\n'));
  }
  if (!context.mounted || Platform.isIOS) return null;   // iPhone: the document scanner was cancelled
  if (!context.mounted) return null;
  return Navigator.push<(String, String)>(context, MaterialPageRoute(builder: (_) => CameraPage(mode: CameraMode.receipt, title: title)));
}

Future<String> photoDataUrl(String path) async {
  final small = await FtVision.shrink(path, maxSide: 1600);
  return 'data:image/jpeg;base64,${base64Encode(await File(small).readAsBytes())}';
}

// ---------------------------------------------------------------- car + registration card

class CarOnboardingPage extends StatefulWidget {
  final Map<String, dynamic>? car;
  final bool allowLater;
  const CarOnboardingPage({super.key, this.car, this.allowLater = false});
  @override
  State<CarOnboardingPage> createState() => _CarOnboardingPageState();
}

class _CarOnboardingPageState extends State<CarOnboardingPage> {
  Map<String, dynamic>? _car;
  String? _photo, _text;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _car = widget.car ?? AppState.I.vehicles.firstOrNull;
  }

  Future<void> _addCar() async {
    final ok = await Navigator.push<bool>(context, MaterialPageRoute(builder: (_) => CarSetupPage(existing: _car)));
    if (ok == true && mounted) setState(() => _car = AppState.I.vehicles.firstOrNull);
  }

  Future<void> _scan() async {
    final r = await scanPaper(context, 'Registration card (Mulkiya)');
    if (r != null && mounted) setState(() { _photo = r.$1; _text = r.$2; });
  }

  Future<void> _save() async {
    if (_car == null) { snack(context, 'Register your car first.', error: true); return; }
    if (_photo == null) { snack(context, 'Take a photo of the registration card (Mulkiya).', error: true); return; }
    setState(() => _busy = true);
    try {
      final r = await Api.post('/api/vehicles/${_car!['id']}/registration-card', {'photo': await photoDataUrl(_photo!), 'ocrText': _text});
      if (!mounted) return;
      snack(context, r is Map && r['plateMatch'] == false
          ? 'Saved. The plate number could not be read on the card, so the office will check it.'
          : 'Car registered');
      Navigator.pop(context, true);
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _noCar() async {
    final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
      title: const Text('No car for work?'),
      content: const Text('Choose this only if you never use your own car for Tarahum work. You can register a car later from Settings.'),
      actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Confirm'))],
    ));
    if (ok != true) return;
    try {
      await Api.post('/api/onboarding/no-car', {'noCar': true});
      if (mounted) Navigator.pop(context, true);
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    }
  }

  @override
  Widget build(BuildContext context) => PopScope(
        canPop: false,
        child: Scaffold(
          appBar: AppBar(automaticallyImplyLeading: false, title: const Text('Your car')),
          body: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 40), children: [
            const _Steps(2),
            const SizedBox(height: 12),
            const Text('Register your car', style: TextStyle(fontSize: 22, fontWeight: FontWeight.w800, color: Brand.navy)),
            const SizedBox(height: 4),
            const Text('Enter the car you use for Tarahum work, and upload a clear photo of its registration card (Mulkiya). The fuel card is linked to this plate.',
                style: TextStyle(color: Brand.ink2)),
            const SizedBox(height: 16),
            Panel(
              onTap: _addCar,
              child: Row(children: [
                Icon(_car == null ? Icons.add_circle_outline : Icons.directions_car, color: Brand.primary, size: 30),
                const SizedBox(width: 12),
                Expanded(child: _car == null
                    ? const Text('Add your car', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16))
                    : Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                        w.Text('${_car!['make']} ${_car!['model']}', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                        w.Text('${_car!['plateNumber']}', style: const TextStyle(color: Brand.ink2)),
                      ])),
                Text(_car == null ? '' : 'Edit', style: const TextStyle(color: Brand.primary)),
              ]),
            ),
            const SizedBox(height: 12),
            Panel(
              onTap: _scan,
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Row(children: [
                  Icon(_photo == null ? Icons.document_scanner_outlined : Icons.check_circle, color: _photo == null ? Brand.primary : Brand.ok, size: 30),
                  const SizedBox(width: 12),
                  Expanded(child: Text(_photo == null ? 'Photo of registration card (Mulkiya)' : 'Registration card photo added',
                      style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16))),
                  Text(_photo == null ? 'Scan' : 'Retake', style: const TextStyle(color: Brand.primary)),
                ]),
                if (_photo != null) ...[
                  const SizedBox(height: 10),
                  ClipRRect(borderRadius: BorderRadius.circular(10), child: Image.file(File(_photo!), height: 160, width: double.infinity, fit: BoxFit.cover)),
                ],
              ]),
            ),
            const SizedBox(height: 22),
            FilledButton(
              onPressed: _busy ? null : _save, style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
              child: Text(_busy ? 'Saving…' : 'Save and continue'),
            ),
            const SizedBox(height: 6),
            if (widget.allowLater)
              OutlinedButton(
                onPressed: () => Navigator.pop(context, 'later'),
                style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(50)),
                child: const Text('Add the registration card later'),
              ),
            if (widget.allowLater)
              const Padding(padding: EdgeInsets.only(top: 6), child: Text('You can use the app, but trips can only be recorded after the registration card is uploaded.',
                  textAlign: TextAlign.center, style: TextStyle(color: Brand.ink2, fontSize: 12.5))),
            TextButton(onPressed: _noCar, child: const Text("I don't use my car for Tarahum work")),
          ]),
        ),
      );
}

// ---------------------------------------------------------------- welcome + tour

class WelcomePage extends StatelessWidget {
  const WelcomePage({super.key});
  @override
  Widget build(BuildContext context) {
    final name = (AppState.I.me?['fullName'] as String? ?? '').split(' ').first;
    return Scaffold(
      body: Container(
        decoration: const BoxDecoration(gradient: LinearGradient(begin: Alignment.topCenter, end: Alignment.bottomCenter,
            colors: [Color(0xFF0B1F4D), Color(0xFF1D3B8B)])),
        child: SafeArea(child: Padding(
          padding: const EdgeInsets.all(24),
          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            const Spacer(),
            Image.asset('assets/brand/logo_white.png', height: 64, errorBuilder: (_, __, ___) => const SizedBox(height: 64)),
            const SizedBox(height: 28),
            w.Text('${tr('Welcome')}, $name', style: const TextStyle(color: Colors.white, fontSize: 30, fontWeight: FontWeight.w800)),
            const SizedBox(height: 10),
            const Text('You are all set. Take a one-minute tour to see how to record trips, add fuel bills and request top-ups.',
                style: TextStyle(color: Color(0xFFCBD5F5), fontSize: 16, height: 1.45)),
            const Spacer(flex: 2),
            FilledButton(
              onPressed: () => Navigator.pop(context),
              style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56), backgroundColor: Colors.white, foregroundColor: Brand.navy),
              child: const Text('Start the tour', style: TextStyle(fontSize: 17)),
            ),
            TextButton(
              onPressed: () { AppTour.markDone(); Navigator.pop(context); AppTour.skipNext = true; },
              child: const Text('Skip', style: TextStyle(color: Colors.white70)),
            ),
          ]),
        )),
      ),
    );
  }
}

/// Step-by-step highlights over the home screen. Widgets register their GlobalKey in [AppTour.keys].
class AppTour {
  static final keys = <String, GlobalKey>{
    'start': GlobalKey(), 'fuel': GlobalKey(), 'card': GlobalKey(), 'bill': GlobalKey(),
    'claim': GlobalKey(), 'missed': GlobalKey(), 'bell': GlobalKey(), 'settings': GlobalKey(),
  };
  static bool skipNext = false;

  static const steps = <(String, String, String)>[
    ('', 'Welcome to Tarahum Logistics', 'This short tour shows where everything is. Tap Next, or Skip at any time.'),
    ('start', 'Start a trip', 'Before you drive for work, tap Start trip and scan the odometer. Tap Stop when you arrive. Only work trips, never personal driving.'),
    ('fuel', 'My fuel', 'Your fuel statement: odometer km minus recorded work km are personal km. It shows whether you owe Tarahum fuel for them. Tap Help to ask Tarahum AI.'),
    ('card', 'Card and top-ups', 'Your fuel card balance. Request a top-up here before it runs low. It is your responsibility to request on time.'),
    ('bill', 'Fuel bills', 'After every fill with the card, photograph the ENOC bill within 3 days. The app reads it for you.'),
    ('claim', 'Fuel reimbursement', 'Only if you paid fuel with your own money: claim it here within 30 days with the original tax invoice.'),
    ('missed', 'Forgot a trip?', 'Add a missed work trip within 7 days. Your manager approves it.'),
    ('bell', 'Notifications', 'Approvals, questions from your manager and top-ups appear here.'),
    ('settings', 'Settings', 'Language, your car, your signed agreement, and this tour again.'),
  ];

  static void markDone() => Api.post('/api/onboarding/tour', {'where': 'app'}).catchError((_) => null);

  static Future<void> start(BuildContext context) async {
    if (skipNext) { skipNext = false; return; }
    final steps = AppTour.steps.where((s) => s.$1.isEmpty || keys[s.$1]?.currentContext != null).toList();
    var i = 0;
    while (i >= 0 && i < steps.length && context.mounted) {
      final key = keys[steps[i].$1];
      final ctx = key?.currentContext;
      if (ctx != null) {
        await Scrollable.ensureVisible(ctx, alignment: .3, duration: const Duration(milliseconds: 250));
        await Future.delayed(const Duration(milliseconds: 80));
      }
      if (!context.mounted) return;
      final r = await Navigator.push<int>(context, PageRouteBuilder(opaque: false, barrierDismissible: false,
          pageBuilder: (_, __, ___) => _TourStep(rect: _rectOf(key), title: steps[i].$2, text: steps[i].$3, index: i, count: steps.length)));
      if (r == null || r == 0) break; // skip
      i += r;
    }
    markDone();
  }

  static Rect? _rectOf(GlobalKey? k) {
    final box = k?.currentContext?.findRenderObject() as RenderBox?;
    if (box == null || !box.hasSize) return null;
    return (box.localToGlobal(Offset.zero) & box.size).inflate(6);
  }
}

class _TourStep extends StatelessWidget {
  final Rect? rect;
  final String title, text;
  final int index, count;
  const _TourStep({required this.rect, required this.title, required this.text, required this.index, required this.count});

  @override
  Widget build(BuildContext context) {
    final size = MediaQuery.of(context).size;
    final below = rect == null || rect!.center.dy < size.height * .55;
    final tip = Material(
      color: Colors.white, borderRadius: BorderRadius.circular(16), elevation: 8,
      child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 14, 10, 8),
        child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text(title, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 17)),
          const SizedBox(height: 6),
          Text(text, style: const TextStyle(color: Brand.ink2, height: 1.4)),
          const SizedBox(height: 6),
          Row(children: [
            w.Text('${index + 1} / $count', style: const TextStyle(color: Brand.ink2, fontSize: 12)),
            const Spacer(),
            TextButton(onPressed: () => Navigator.pop(context, 0), child: const Text('Skip')),
            if (index > 0) TextButton(onPressed: () => Navigator.pop(context, -1), child: const Text('Back')),
            FilledButton(onPressed: () => Navigator.pop(context, 1), child: Text(index == count - 1 ? 'Done' : 'Next')),
          ]),
        ]),
      ),
    );
    return Stack(children: [
      Positioned.fill(child: CustomPaint(painter: _Hole(rect))),
      if (rect == null)
        Center(child: Padding(padding: const EdgeInsets.all(24), child: tip))
      else
        Positioned(
          left: 16, right: 16,
          top: below ? (rect!.bottom + 12).clamp(0, size.height - 240).toDouble() : null,
          bottom: below ? null : (size.height - rect!.top + 12).clamp(0, size.height - 240).toDouble(),
          child: tip,
        ),
    ]);
  }
}

class _Hole extends CustomPainter {
  final Rect? r;
  _Hole(this.r);
  @override
  void paint(Canvas canvas, Size size) {
    final bg = Path()..addRect(Offset.zero & size);
    if (r != null) bg.addRRect(RRect.fromRectAndRadius(r!, const Radius.circular(16)));
    bg.fillType = PathFillType.evenOdd;
    canvas.drawPath(bg, Paint()..color = const Color(0xB3081633));
    if (r != null) {
      canvas.drawRRect(RRect.fromRectAndRadius(r!, const Radius.circular(16)),
          Paint()..color = const Color(0xFFC9A86A)..style = PaintingStyle.stroke..strokeWidth = 3);
    }
  }
  @override
  bool shouldRepaint(covariant _Hole old) => old.r != r;
}
