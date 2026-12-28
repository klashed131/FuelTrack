// v0.17.16 (agreed with Faraz Moula, 27 Dec 2026): Tarahum AI chat in the app - knows the screen it was opened from, makes
// reports (tables), drafts notifications that are sent only after Send, listens (hold-free: tap the mic to start and stop),
// answers aloud in the chosen voice when the question was spoken, and introduces itself once at the start of a chat.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'dart:io';
import 'package:flutter/material.dart' hide Text;
import 'package:flutter/services.dart';
import 'dart:typed_data';
import 'package:webview_flutter/webview_flutter.dart';
import 'package:share_plus/share_plus.dart';
import 'dart:convert';
import 'dart:math' as math;
import 'package:audioplayers/audioplayers.dart';
import 'package:flutter_tts/flutter_tts.dart';
import 'package:path_provider/path_provider.dart';
import 'package:record/record.dart';
import 'package:image_picker/image_picker.dart';
import 'package:file_picker/file_picker.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 't.dart';
import '../api.dart';
import '../i18n.dart';
import '../app_state.dart';
import 'live_call_page.dart';
import 'theme.dart';
import 'my_performance_page.dart';
import 'my_trips_page.dart';
import 'allowance_page.dart';
import 'requests_page.dart';
import 'notifications_page.dart';
import 'settings_page.dart';
import 'fuel_statement.dart';

class _Msg {
  final bool me;
  String text;
  final List<String> screens;
  final Map<String, dynamic>? table;
  final Map<String, dynamic>? notify;
  final bool voice;
  int? sent;
  bool readNote = false;
  // v0.17.32: what Tarahum AI saved or made from this answer
  Map<String, dynamic>? work, reminder, donors, file;
  List<_AiFile> files = const [];
  String? done;
  _Msg(this.me, this.text, {this.screens = const [], this.table, this.notify, this.voice = false});
}

/// v0.17.32: a photo or PDF sent to Tarahum AI (vehicle papers, a bill, a fine, the ENOC statement, a donor list)
class _AiFile {
  final String path, name, mime;
  _AiFile(this.path, this.name, this.mime);
}

/// A chat with Tarahum AI about the app, the person's work and Tarahum.
class AskAiPage extends StatefulWidget {
  final String? first;
  /// The screen it was opened from (e.g. "performance", "trips", "fleet"), so the questions and answers fit that screen.
  final String? page;
  const AskAiPage({super.key, this.first, this.page});
  @override
  State<AskAiPage> createState() => _AskAiPageState();
}

class _AskAiPageState extends State<AskAiPage> with TickerProviderStateMixin {
  final _msgs = <_Msg>[];
  List<String> _follow = [];
  final _box = TextEditingController();
  final _scroll = ScrollController();
  bool _busy = false;
  List<_AiFile> _files = [];
  bool _listening = false;
  bool _introduced = false;
  List<String> _starters = const [];
  final _rec = AudioRecorder();
  DateTime? _recStart;
  Timer? _tick;
  final _tts = FlutterTts();
  static const _store = FlutterSecureStorage();
  final _player = AudioPlayer();
  String _gvoice = 'Kore';   // v0.17.17: natural voice (Gemini); 'device' = the phone's own voices
  bool _device = false;
  bool _loud = true;   // v0.17.19: answers through the loudspeaker (switch to the earpiece in the header)
  List<Map<String, dynamic>> _natural = const [];
  String? _voiceName, _voiceLocale;
  double _rate = .5;
  late final AnimationController _orb = AnimationController(vsync: this, duration: const Duration(seconds: 6))..repeat();
  late final AnimationController _dots = AnimationController(vsync: this, duration: const Duration(milliseconds: 1100))..repeat();

  @override
  void initState() {
    super.initState();
    if (widget.first != null) WidgetsBinding.instance.addPostFrameCallback((_) => _ask(widget.first!));
    Api.get('/api/assistant/starters?lang=${AppLang.isAr ? 'ar' : 'en'}&page=${Uri.encodeComponent(widget.page ?? 'home')}').then((r) {
      if (mounted) setState(() => _starters = ((r as List?) ?? const []).map((e) => '$e').toList());
    }).catchError((_) {});
    () async {
      _voiceName = await _store.read(key: 'ai_voice_name'); _voiceLocale = await _store.read(key: 'ai_voice_locale');
      _rate = .5;
      _gvoice = await _store.read(key: 'ai_gvoice') ?? 'Kore'; _device = (await _store.read(key: 'ai_device')) == '1';
      _loud = (await _store.read(key: 'ai_loud')) != '0'; if (mounted) setState(() {});
    }();
    Api.get('/api/assistant/voices?lang=${AppLang.isAr ? 'ar' : 'en'}').then((r) { _natural = ((r as List?) ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList(); }).catchError((_) {});
  }

  @override
  void dispose() {
    _seq++; _tick?.cancel(); _rec.dispose(); _tts.stop(); _player.dispose(); _orb.dispose(); _dots.dispose();
    super.dispose();
  }

  static const _screens = <String, (String, IconData)>{
    'my-performance': ('My performance', Icons.emoji_events_outlined), 'leaderboard': ('Top of the month', Icons.leaderboard_outlined),
    'trips': ('My trips', Icons.route_outlined), 'allowance': ('Vehicle allowance', Icons.payments_outlined), 'topups': ('Top-up requests', Icons.local_gas_station_outlined),
    'statement': ('My fuel statement', Icons.account_balance_wallet_outlined), 'help': ('Help', Icons.help_outline),
    'notifications': ('Notifications', Icons.notifications_outlined), 'settings': ('Settings', Icons.settings_outlined),
  };
  Widget? _page(String k) => switch (k) {
        'my-performance' => const MyPerformancePage(), 'leaderboard' => const MyPerformancePage(top: true), 'trips' => const MyTripsPage(),
        'allowance' => const AllowancePage(), 'topups' => const RequestsPage(), 'statement' => const FuelStatementPage(), 'help' => const HelpPage(),
        'notifications' => const NotificationsPage(), 'settings' => const SettingsPage(), _ => null,
      };

  Future<void> _ask(String q, {bool voice = false, String? lang}) async {
    q = q.trim();
    if ((q.isEmpty && _files.isEmpty) || _busy) return;
    // v0.17.20: "read me the report / read it" reads the last answer and its table aloud instead of asking again
    final last = _msgs.reversed.where((m) => !m.me && !m.readNote).firstOrNull;
    if (last != null && _readRe.hasMatch(q)) {
      setState(() {
        _msgs.add(_Msg(true, q, voice: voice)); _box.clear(); _follow = [];
        _msgs.add(_Msg(false, '🔊 ${tr('Reading it to you now. Tap ■ on the speaker to stop.')}')..readNote = true);
      });
      _down();
      _speak(_readable(last));
      return;
    }
    final first = _msgs.isEmpty;
    final history = [for (final m in _msgs) {'role': m.me ? 'me' : 'ai', 'text': m.text}];
    final files = _files; _files = [];
    setState(() { _msgs.add(_Msg(true, q.isEmpty ? '📎 ${files.map((f) => f.name).join(', ')}' : q, voice: voice)); _busy = true; _follow = []; _box.clear(); });
    _down();
    _Msg ans;
    try {
      final enc = [for (final f in files) {'name': f.name, 'mime': f.mime, 'data': base64Encode(await File(f.path).readAsBytes())}];
      final r = await Api.post('/api/assistant/chat', {'question': q, 'history': history, 'lang': AppLang.isAr ? 'ar' : 'en', 'page': widget.page ?? 'app', 'files': enc});
      Map<String, dynamic>? mp(String k) => r[k] is Map ? Map<String, dynamic>.from(r[k]) : null;
      ans = _Msg(false, '${r['answer']}'.replaceAll('**', ''),
          screens: ((r['screens'] as List?) ?? const []).map((e) => '$e').where(_screens.containsKey).toList(),
          table: r['table'] is Map ? Map<String, dynamic>.from(r['table']) : null,
          notify: r['notify'] is Map ? Map<String, dynamic>.from(r['notify']) : null)
        ..work = mp('work')..reminder = mp('reminder')..donors = mp('donors')..file = mp('file')..files = files;
      _follow = ((r['followUps'] as List?) ?? const []).map((e) => '$e').toList();
    } catch (e) {
      ans = _Msg(false, '${tr('Tarahum AI could not answer right now.')} $e');
    }
    // it introduces itself once at the start of a chat: written for a typed question, spoken for a spoken one
    final intro = first && !_introduced;
    _introduced = true;
    // v0.17.22: no introduction - it just answers
    if (!mounted) return;
    setState(() { _msgs.add(ans); _busy = false; });
    // v0.17.22: the first part of the answer is made in the background, so 🔊 starts at once
    if (!voice && !_device && ans.text.isNotEmpty) { final c = _chunks(ans.text); if (c.isNotEmpty) Api.postBytes('/api/assistant/speak', {'text': c.first, 'voice': _gvoice}).catchError((_) => <int>[]); }
    _down();
    if (voice) _speak(ans.text, intro: intro, lang: lang);
  }

  static final _readRe = RegExp(r'^\s*(please\s+|can you\s+|could you\s+)?(read|speak|say)\b(\s+(it|this|that|me|out|aloud|loud|again|the|report|table|answer|list|to me|for me|please))*\s*[.!?]*\s*$|^\s*(اقرأ|اقرا|إقرأ|اقرئ)(\s|لي|ها|ه|التقرير|الجدول)*\s*[.!؟]*\s*$|پڑھ', caseSensitive: false);

  String _readable(_Msg m) {
    var t = m.text;
    final tb = m.table;
    final rows = ((tb?['rows'] as List?) ?? const []).map((r) => (r as List).toList()).toList();
    if (tb != null && rows.isNotEmpty) {
      final cols = ((tb['columns'] as List?) ?? const []).map((e) => '$e').toList();
      t += '\n${tb['title']}. ${rows.length} ${tr('rows')}.';
      for (var i = 0; i < rows.length && i < 10; i++) {
        final parts = <String>[];
        for (var j = 0; j < cols.length && j < rows[i].length; j++) { final v = rows[i][j]; if (v != null && '$v'.isNotEmpty) parts.add('${tr(cols[j])}: $v'); }
        t += '\n${i + 1}. ${parts.join(', ')}.';
      }
      if (rows.length > 10) t += '\n${tr('And')} ${rows.length - 10} ${tr('more rows. The full list is in the PDF or Excel.')}';
    }
    return t;
  }

  /// v0.17.20: short parts — the first one is made and played at once while the next ones are made (no long wait)
  static List<String> _chunks(String t) {
    final parts = t.replaceAll(RegExp(r'[*#]'), '').replaceAll(RegExp(r'^[-•] ', multiLine: true), '').split(RegExp(r'(?<=[.!?؟\n])\s+')).map((x) => x.trim()).where((x) => x.isNotEmpty);
    final out = <String>[]; var cur = '';
    for (final p in parts) {
      final lim = out.isEmpty ? 90 : 380;
      if (cur.isNotEmpty && ('$cur $p').length > lim) { out.add(cur); cur = p; } else { cur = cur.isEmpty ? p : '$cur $p'; }
    }
    if (cur.isNotEmpty) out.add(cur);
    return out.take(12).toList();
  }

  int _seq = 0;
  String? _voiceErr;

  void _down() => WidgetsBinding.instance.addPostFrameCallback((_) {
        if (_scroll.hasClients) _scroll.animateTo(_scroll.position.maxScrollExtent + 300, duration: const Duration(milliseconds: 300), curve: Curves.easeOut);
      });

  // ---- voice in: tap the mic to start, tap again to stop (stops by itself after 60 s)
  Future<void> _mic() async {
    if (_listening) return _stopMic();
    if (_busy) return;
    if (!await _rec.hasPermission()) { if (mounted) snack(context, 'Allow the microphone for Tarahum Logistics in the phone settings.', error: true); return; }
    await _tts.stop();
    final dir = await getTemporaryDirectory();
    final path = '${dir.path}/ask_${DateTime.now().millisecondsSinceEpoch}.wav';
    await _rec.start(const RecordConfig(encoder: AudioEncoder.wav, sampleRate: 16000, numChannels: 1), path: path);
    HapticFeedback.mediumImpact();
    _recStart = DateTime.now();
    _tick = Timer.periodic(const Duration(milliseconds: 300), (_) {
      if (!mounted) return;
      setState(() {});
      if (DateTime.now().difference(_recStart!).inSeconds >= 60) _stopMic();
    });
    setState(() => _listening = true);
  }

  Future<void> _stopMic() async {
    _tick?.cancel();
    final path = await _rec.stop();
    final secs = DateTime.now().difference(_recStart ?? DateTime.now()).inMilliseconds / 1000;
    setState(() => _listening = false);
    if (path == null || secs < 0.7) return;
    setState(() => _busy = true);
    try {
      final r = await Api.multipart('/api/assistant/voice', {}, path, field: 'file');
      setState(() => _busy = false);
      await _ask('${r['text']}', voice: true, lang: '${r['lang'] ?? ''}');
    } catch (e) {
      if (mounted) { setState(() => _busy = false); snack(context, '$e', error: true); }
    } finally {
      unawaited(File(path).delete().then((_) => null).catchError((_) => null));
    }
  }

  // ---- voice out
  /// The recorder switches the iPhone to call mode (earpiece); before speaking the sound goes back to the loudspeaker (or the earpiece if chosen).
  Future<void> _route() async {
    try {
      await _player.setAudioContext(AudioContextConfig(route: _loud ? AudioContextConfigRoute.speaker : AudioContextConfigRoute.earpiece, focus: AudioContextConfigFocus.gain).build());
    } catch (_) {}
    try {
      await _tts.setIosAudioCategory(IosTextToSpeechAudioCategory.playAndRecord, [
        if (_loud) IosTextToSpeechAudioCategoryOptions.defaultToSpeaker,
        IosTextToSpeechAudioCategoryOptions.allowBluetooth, IosTextToSpeechAudioCategoryOptions.allowBluetoothA2DP,
      ], IosTextToSpeechAudioMode.defaultMode);
    } catch (_) {}
  }

  /// v0.17.22: the live voice call; afterwards what was said (and the reports) is in the chat.
  Future<void> _live() async {
    _seq++; await _tts.stop(); await _player.stop();
    if (!mounted) return;
    final r = await LiveCallPage.open(context, page: widget.page);
    if (r == null || !mounted) return;
    final turns = r.turns.where((t) => '${t['text'] ?? ''}'.isNotEmpty || t['table'] != null).toList();
    if (turns.isNotEmpty) {
      setState(() {
        _msgs.add(_Msg(false, '📞 ${tr('Live call')}')..readNote = true);
        for (final t in turns) {
          if (t['role'] == 'me') { _msgs.add(_Msg(true, '${t['text']}', voice: true)); }
          else { _msgs.add(_Msg(false, t['table'] != null ? '' : '${t['text']}', table: t['table'] is Map ? Map<String, dynamic>.from(t['table'] as Map) : null)); }
        }
        _introduced = true; _follow = [];
      });
      _down();
    }
    if (r.open != null) { final p = _page(r.open!); if (p != null && mounted) Navigator.push(context, MaterialPageRoute(builder: (_) => p)); }
  }

  Future<void> _toggleLoud() async {
    setState(() => _loud = !_loud);
    await _store.write(key: 'ai_loud', value: _loud ? '1' : '0');
    await _route();
    if (mounted) snack(context, _loud ? 'Answers play on the loudspeaker' : 'Answers play on the earpiece');
  }

  Future<void> _speak(String text, {bool intro = false, String? lang, String? voice}) async {
    _seq++;
    await _tts.stop(); await _player.stop();
    await _route();
    // v0.17.17: a natural voice first (Gemini, made on the server); the phone's own voice when that is not available
    final seq = ++_seq;
    if (!_device || voice != null) {
      final ar = RegExp(r'[\u0600-\u06FF]').hasMatch(text);
      const hello = '';
      final chunks = _chunks((intro ? hello : '') + text);
      Future<List<int>?> make(String c) => Api.postBytes('/api/assistant/speak', {'text': c, 'voice': voice ?? _gvoice}).then<List<int>?>((b) => b).catchError((_) => null);
      final jobs = <Future<List<int>?>>[if (chunks.isNotEmpty) make(chunks[0]), if (chunks.length > 1) make(chunks[1])];
      var played = 0;
      for (var i = 0; i < chunks.length; i++) {
        final b = await jobs[i];
        if (seq != _seq) return;
        if (b == null || b.isEmpty) break;
        if (i + 2 < chunks.length) jobs.add(make(chunks[i + 2]));
        final done = Completer<void>();
        final sub = _player.onPlayerComplete.listen((_) { if (!done.isCompleted) done.complete(); });
        final sub2 = _player.onPlayerStateChanged.listen((st) { if (st == PlayerState.stopped && !done.isCompleted) done.complete(); });
        try {
          await _player.setPlaybackRate(1.0);   // natural voices at their own natural pace
          // iPhone: a WAV plays reliably from a file with its .wav name (raw bytes were refused, so the phone voice was used every time)
          final f = File('${(await getTemporaryDirectory()).path}/tai_${seq}_$i.wav');
          await f.writeAsBytes(b, flush: true);
          await _player.play(DeviceFileSource(f.path, mimeType: 'audio/wav'));
          played++;
          await done.future;
        } catch (e) { _voiceErr = '$e'; break; } finally { await sub.cancel(); await sub2.cancel(); }
        if (seq != _seq) return;
      }
      if (played > 0) return;
      if (mounted) snack(context, _voiceErr != null ? '${tr('The natural voice could not play')}: $_voiceErr' : tr('The natural voice is not available from the server right now; using the phone voice.'), error: _voiceErr != null);
      _voiceErr = null;
    }
    final ar = RegExp(r'[\u0600-\u06FF]').hasMatch(text);
    final ur = ar && RegExp(r'[ٹڈڑںےۓ]').hasMatch(text);
    final want = (lang != null && lang.isNotEmpty) ? lang : (ur ? 'ur' : ar ? 'ar' : 'en');
    final locale = {'ar': 'ar-SA', 'ur': 'ur-PK', 'hi': 'hi-IN'}[want] ?? 'en-US';
    const hello = '';
    if (want != 'en' && !(_voiceLocale?.toLowerCase().startsWith(want) ?? false)) {
      final has = await _tts.isLanguageAvailable(locale) == true;
      if (!has) { if (mounted) snack(context, want == 'ur' ? 'This iPhone has no Urdu voice. Choose a natural voice (Kore, Puck…) in Voice settings.' : 'This iPhone has no voice for this language. Choose a natural voice in Voice settings.', error: true); return; }
    }
    if (_voiceName != null && _voiceLocale != null && _voiceLocale!.toLowerCase().startsWith(want)) {
      await _tts.setVoice({'name': _voiceName!, 'locale': _voiceLocale!});
    } else {
      await _tts.setLanguage(locale);
    }
    await _tts.setSpeechRate(0.5);   // the iPhone's normal speaking pace
    // voices misread "Tarahum": it is spelled the way it is said (Ta-RAA-hum) and "AI" as two letters
    String sayable(String t) => t.replaceAll(RegExp(r'تراحم\s*AI'), 'تَراحُم إيه آي').replaceAll('تراحم', 'تَراحُم')
        .replaceAll(RegExp(r'Tarahum\s*AI', caseSensitive: false), 'Ta-raa-hum A.I.').replaceAll(RegExp(r'Tarahum', caseSensitive: false), 'Ta-raa-hum')
        .replaceAll(RegExp(r'\bAI\b'), 'A.I.');
    await _tts.speak(sayable((intro ? hello : '') + text.replaceAll(RegExp(r'[*#•]'), '')));
  }

  Future<void> _voiceSettings() async {
    final all = ((await _tts.getVoices) as List? ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final list = all.where((v) => RegExp(r'^(en|ar|ur|hi)').hasMatch('${v['locale']}')).toList()
      ..sort((a, b) => '${a['locale']}${a['name']}'.compareTo('${b['locale']}${b['name']}'));
    if (!mounted) return;
    await showModalBottomSheet(context: context, showDragHandle: true, isScrollControlled: true, builder: (c) => StatefulBuilder(builder: (c, set) => SafeArea(child: SizedBox(
      height: MediaQuery.of(c).size.height * .7,
      child: Column(children: [
        Padding(padding: const EdgeInsets.fromLTRB(16, 0, 16, 8), child: Row(children: [
          const Icon(Icons.record_voice_over_outlined, color: Brand.primary), const SizedBox(width: 8),
          Text('Voice', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 17)), const Spacer(),
        ])),
        Padding(padding: const EdgeInsets.symmetric(horizontal: 16), child: Text('Spoken questions are answered aloud; typed questions in writing.', style: const TextStyle(color: Brand.ink2, fontSize: 12.5))),
        const Divider(),
        Expanded(child: ListView(children: [
        Padding(padding: const EdgeInsets.fromLTRB(16, 4, 16, 0), child: Text('Natural voices (Tarahum AI)', style: const TextStyle(fontWeight: FontWeight.w800, color: Brand.primary))),
        for (final v in _natural)
          ListTile(
            dense: true,
            leading: Icon(!_device && _gvoice == v['name'] ? Icons.radio_button_checked : Icons.radio_button_off, color: Brand.primary),
            title: w(Text('${v['label']}')),
            trailing: IconButton(icon: const Icon(Icons.play_circle_outline), onPressed: () => _speak(AppLang.isAr ? 'هكذا سيبدو صوتي.' : 'This is how I will sound.', intro: true, voice: '${v['name']}')),
            onTap: () async { await _store.write(key: 'ai_gvoice', value: '${v['name']}'); await _store.write(key: 'ai_device', value: '0'); set(() { _gvoice = '${v['name']}'; _device = false; }); },
          ),
        Padding(padding: const EdgeInsets.fromLTRB(16, 8, 16, 0), child: Text('Device voice', style: const TextStyle(fontWeight: FontWeight.w800, color: Brand.ink2))),
        ListTile(leading: Icon(_device && _voiceName == null ? Icons.radio_button_checked : Icons.radio_button_off, color: Brand.primary), title: Text('Automatic (matches the language)'),
            onTap: () async { await _store.delete(key: 'ai_voice_name'); await _store.delete(key: 'ai_voice_locale'); await _store.write(key: 'ai_device', value: '1'); set(() { _voiceName = null; _voiceLocale = null; _device = true; }); }),
          for (final v in list)
            ListTile(
              dense: true,
              leading: Icon(_device && _voiceName == v['name'] ? Icons.radio_button_checked : Icons.radio_button_off, color: Brand.primary),
              title: w(Text('${v['name']}')), subtitle: w(Text('${v['locale']}')),
              trailing: IconButton(icon: const Icon(Icons.play_circle_outline), onPressed: () async {
                await _tts.setVoice({'name': '${v['name']}', 'locale': '${v['locale']}'}); await _tts.setSpeechRate(0.5);
                await _tts.speak('${v['locale']}'.startsWith('ar') ? 'مرحباً، أنا تَراحُم إيه آي.' : "Hello, I'm Ta-raa-hum A.I.");
              }),
              onTap: () async {
                await _store.write(key: 'ai_voice_name', value: '${v['name']}'); await _store.write(key: 'ai_voice_locale', value: '${v['locale']}'); await _store.write(key: 'ai_device', value: '1');
                set(() { _voiceName = '${v['name']}'; _voiceLocale = '${v['locale']}'; _device = true; });
              },
            ),
        ])),
      ]),
    ))));
  }

  Widget w(Widget x) => x;

  /// Urdu and Arabic answers are laid out right to left (English names inside them stay in the right order).
  static TextDirection _dir(String t) {
    for (final r in t.runes) {
      if ((r >= 0x0600 && r <= 0x06FF) || (r >= 0x0750 && r <= 0x077F) || (r >= 0xFB50 && r <= 0xFEFF)) return TextDirection.rtl;
      if ((r >= 0x41 && r <= 0x5A) || (r >= 0x61 && r <= 0x7A)) return TextDirection.ltr;
    }
    return TextDirection.ltr;
  }

  Future<void> _send(_Msg m, TextEditingController title, TextEditingController text) async {
    final to = ((m.notify!['to'] as List?) ?? const []).map((e) => '${(e as Map)['id']}').toList();
    try {
      final r = await Api.post('/api/assistant/notify', {'to': to, 'title': title.text, 'text': text.text});
      setState(() => m.sent = (r['sent'] as num?)?.toInt() ?? to.length);
    } catch (e) { if (mounted) snack(context, '$e', error: true); }
  }

  // ---- drawing
  // the Tarahum emblem with a turning light ring is Tarahum AI's face
  Widget _orbW(double size, {bool busy = false}) => SizedBox(width: size + 4, height: size + 4, child: Stack(alignment: Alignment.center, children: [
        AnimatedBuilder(animation: _orb, builder: (_, __) => Transform.rotate(
          angle: _orb.value * 6.283 * (busy ? 4 : 1),
          child: Container(width: size + 4, height: size + 4, decoration: BoxDecoration(borderRadius: BorderRadius.circular(size * .32),
              gradient: const SweepGradient(colors: [Color(0xFF38BDF8), Color(0xFF6366F1), Color(0xFFA855F7), Color(0xFFF59E0B), Color(0xFF38BDF8)]),
              boxShadow: [BoxShadow(color: const Color(0xFF6366F1).withOpacity(.35), blurRadius: size * .3)])),
        )),
        Container(width: size, height: size, padding: EdgeInsets.all(size * .1),
            decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(size * .3)),
            child: Image.asset('assets/brand/emblem.png', fit: BoxFit.contain)),
      ]));

  Widget _typing(String label) => Row(children: [
        _orbW(22, busy: true), const SizedBox(width: 8),
        Container(
          padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
          decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(16), border: Border.all(color: Brand.line)),
          child: Row(mainAxisSize: MainAxisSize.min, children: [
            for (var i = 0; i < 3; i++)
              AnimatedBuilder(animation: _dots, builder: (_, __) {
                final t = ((_dots.value - i * .15) % 1.0);
                final up = t < .4 ? (t < .2 ? t / .2 : (.4 - t) / .2) : 0.0;
                return Container(margin: const EdgeInsets.symmetric(horizontal: 2), width: 7, height: 7,
                    transform: Matrix4.translationValues(0, -5 * up, 0),
                    decoration: BoxDecoration(shape: BoxShape.circle, color: [const Color(0xFF6366F1), const Color(0xFF0EA5E9), const Color(0xFF10B981)][i].withOpacity(.4 + .6 * up)));
              }),
            const SizedBox(width: 8),
            Text(label, style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
          ]),
        ),
      ]);

  Widget _bubble(_Msg m, int i) {
    final mw = MediaQuery.of(context).size.width * .84;
    final body = Column(crossAxisAlignment: m.me ? CrossAxisAlignment.end : CrossAxisAlignment.start, mainAxisSize: MainAxisSize.min, children: [
      Container(
        padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10),
        constraints: BoxConstraints(maxWidth: mw),
        decoration: BoxDecoration(
          gradient: m.me ? const LinearGradient(colors: [Color(0xFF4F46E5), Color(0xFF0284C7)]) : null,
          color: m.me ? null : Colors.white,
          borderRadius: BorderRadiusDirectional.only(topStart: Radius.circular(m.me ? 16 : 4), topEnd: Radius.circular(m.me ? 4 : 16),
              bottomStart: const Radius.circular(16), bottomEnd: const Radius.circular(16)).resolve(Directionality.of(context)),
          border: m.me ? null : Border.all(color: Brand.line),
          boxShadow: const [BoxShadow(color: Color(0x0F0F172A), blurRadius: 4, offset: Offset(0, 1))],
        ),
        child: SelectableText(m.text + (m.voice ? '  🎤' : ''), textDirection: _dir(m.text), style: TextStyle(color: m.me ? Colors.white : Brand.ink, height: 1.4)),
      ),
      if (!m.me) Row(mainAxisSize: MainAxisSize.min, children: [
        IconButton(visualDensity: VisualDensity.compact, iconSize: 18, tooltip: tr('Listen'), icon: const Icon(Icons.volume_up_outlined, color: Brand.ink2), onPressed: () => _speak(m.text)),
        IconButton(visualDensity: VisualDensity.compact, iconSize: 18, tooltip: tr('Copy'), icon: const Icon(Icons.copy_rounded, color: Brand.ink2),
            onPressed: () { Clipboard.setData(ClipboardData(text: m.text)); snack(context, 'Copied'); }),
      ]),
      if (m.table != null) _tableW(m.table!),
      if (m.notify != null) _notifyW(m),
      if (m.work != null || m.reminder != null || m.donors != null || (m.file != null && m.file!['canFile'] == true && m.file!['kind'] != 'other')) _actW(m),
      if (m.screens.isNotEmpty) Padding(padding: const EdgeInsets.only(top: 6), child: Wrap(spacing: 6, runSpacing: 6, children: [
        for (final k in m.screens)
          ActionChip(avatar: Icon(_screens[k]!.$2, size: 16, color: Brand.ok), label: Text('${tr(_screens[k]!.$1)} →'),
              onPressed: () { final p = _page(k); if (p != null) Navigator.push(context, MaterialPageRoute(builder: (_) => p)); }),
      ])),
    ]);
    return TweenAnimationBuilder<double>(
      key: ValueKey('m$i'), tween: Tween(begin: 0, end: 1), duration: const Duration(milliseconds: 320), curve: Curves.easeOutCubic,
      builder: (_, v, child) => Opacity(opacity: v, child: Transform.translate(offset: Offset(0, 12 * (1 - v)), child: child)),
      child: Padding(padding: const EdgeInsets.only(bottom: 12), child: Row(
        mainAxisAlignment: m.me ? MainAxisAlignment.end : MainAxisAlignment.start, crossAxisAlignment: CrossAxisAlignment.start,
        children: [if (!m.me) ...[Padding(padding: const EdgeInsets.only(top: 6), child: _orbW(22)), const SizedBox(width: 8)], Flexible(child: body)],
      )),
    );
  }

  Widget _tableW(Map<String, dynamic> t) {
    final cols = ((t['columns'] as List?) ?? const []).map((e) => '$e').toList();
    final rows = ((t['rows'] as List?) ?? const []).map((r) => (r as List).toList()).toList();
    String cell(dynamic v) => v == null ? '' : v is num ? (v == v.roundToDouble() ? v.toInt().toString() : v.toStringAsFixed(2)) : '$v';
    return Container(
      margin: const EdgeInsets.only(top: 6), padding: const EdgeInsets.all(10),
      constraints: BoxConstraints(maxWidth: MediaQuery.of(context).size.width * .84),
      decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(14), border: Border.all(color: const Color(0xFFE0E7FF))),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text('📊 ${t['title']}', style: const TextStyle(fontWeight: FontWeight.w800)),
        Text('${t['subtitle'] ?? ''} · ${rows.length} ${tr('rows')}', style: const TextStyle(color: Brand.ink2, fontSize: 12)),
        const SizedBox(height: 6),
        // v0.17.19: View, PDF and Excel as on the portal
        if (rows.isNotEmpty) Wrap(spacing: 6, runSpacing: 6, children: [
          _expBtn('View', null, const Color(0xFFF1F5F9), const Color(0xFF0F172A), () => _export(t, 'html')),
          _expBtn('PDF', Icons.download_rounded, const Color(0xFF2563EB), Colors.white, () => _export(t, 'pdf')),
          _expBtn('Excel', Icons.download_rounded, const Color(0xFF15803D), Colors.white, () => _export(t, 'xlsx')),
        ]),
        const SizedBox(height: 8),
        if (rows.isEmpty) Text('Nothing found for this period.', style: const TextStyle(color: Brand.ink2))
        else ConstrainedBox(constraints: const BoxConstraints(maxHeight: 360), child: SingleChildScrollView(child: Table(
          // all columns fit the width and long text wraps: no sideways scrolling
          columnWidths: {for (var i = 0; i < cols.length; i++) i: FlexColumnWidth(cols[i].toLowerCase().contains('item') || cols[i].toLowerCase().contains('name') || cols[i].toLowerCase().contains('note') ? 2.2 : 1)},
          defaultVerticalAlignment: TableCellVerticalAlignment.middle,
          children: [
            TableRow(decoration: const BoxDecoration(color: Color(0xFFEEF2FF)), children: [
              for (final c in cols) Padding(padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 8),
                  child: w(Text(c.toUpperCase(), style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 11, color: Color(0xFF64748B), letterSpacing: .4)))),
            ]),
            for (final r in rows.take(150)) TableRow(decoration: const BoxDecoration(border: Border(bottom: BorderSide(color: Color(0xFFF1F5F9)))), children: [
              for (var i = 0; i < cols.length; i++) Padding(padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 8),
                  child: w(Text(i < r.length ? cell(r[i]) : '', style: const TextStyle(fontSize: 12.5)))),
            ]),
          ],
        ))),
        if (rows.length > 150) Text('Showing 150 rows here; the PDF and Excel have all rows.', style: const TextStyle(color: Brand.ink2, fontSize: 11.5)),
      ]),
    );
  }

  Widget _expBtn(String label, IconData? icon, Color bg, Color fg, Future<void> Function() on) => _BusyBtn(label: label, icon: icon, bg: bg, fg: fg, on: on);

  Map<String, dynamic> _model(Map<String, dynamic> t) {
    final cols = ((t['columns'] as List?) ?? const []).map((e) => '$e').toList();
    final rows = ((t['rows'] as List?) ?? const []).map((r) => (r as List).map((v) => v == null ? '' : '$v').toList()).toList();
    return {'title': t['title'], 'subtitle': t['subtitle'], 'lang': AppLang.code.value, 'fileName': t['title'],
      'sections': [{'heading': t['title'], 'columns': [for (final c in cols) {'h': c}], 'rows': [for (final r in rows) {'cells': r}]}],
      'note': 'Made by Tarahum AI from the system data.'};
  }

  /// View opens the report inside the app; PDF and Excel open the share sheet (Save to Files, WhatsApp, Mail…).
  Future<void> _export(Map<String, dynamic> t, String fmt) async {
    final m = _model(t);
    try {
      if (fmt == 'html') {
        final html = utf8.decode(await Api.postBytes('/api/export?format=html', m));
        if (mounted) Navigator.push(context, MaterialPageRoute(builder: (_) => _DocViewPage(title: '${t['title']}', html: html)));
        return;
      }
      List<int> bytes;
      var ext = fmt;
      try { bytes = await Api.postBytes('/api/export?format=$fmt', m); }
      catch (_) {
        if (fmt != 'pdf') rethrow;
        // the server PC could not print a PDF: open the report page, where it can be printed or shared as PDF
        final html = utf8.decode(await Api.postBytes('/api/export?format=html', m));
        if (mounted) Navigator.push(context, MaterialPageRoute(builder: (_) => _DocViewPage(title: '${t['title']}', html: html, printPdf: true)));
        return;
      }
      final safe = '${t['title'] ?? 'Report'}'.replaceAll(RegExp(r'[^A-Za-z0-9 _\-\u0600-\u06FF]'), '').trim();
      final f = File('${(await getTemporaryDirectory()).path}/${safe.isEmpty ? 'Report' : safe}.$ext');
      await f.writeAsBytes(bytes, flush: true);
      final box = context.findRenderObject() as RenderBox?;
      await Share.shareXFiles([XFile(f.path)], sharePositionOrigin: box == null ? null : box.localToGlobal(Offset.zero) & box.size);
    } catch (e) {
      if (mounted) snack(context, '${tr('Could not make the file')}: $e', error: true);
    }
  }

  // v0.17.32: the day's work and reminders are saved already; a donor list and a document wait for one tap
  Widget _actW(_Msg m) {
    Widget box(List<Widget> c) => Container(margin: const EdgeInsets.only(top: 8), padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(color: const Color(0xFFF5F7FF), borderRadius: BorderRadius.circular(14), border: Border.all(color: const Color(0xFFE0E7FF))),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: c));
    if (m.done != null) return box([Text('✅ ${m.done}', style: const TextStyle(fontWeight: FontWeight.w700))]);
    if (m.work != null) {
      final ks = ((m.work!['kpis'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e)).toList();
      return box([Text('✅ ${tr('Saved to your daily work')}', style: const TextStyle(fontWeight: FontWeight.w800)),
        for (final k in ks) Text('• ${AppLang.isAr && k['labelAr'] != null ? k['labelAr'] : k['label']}: ${k['kind'] == 'check' ? ((k['value'] ?? 0) > 0 ? '✓' : '—') : (k['value'] ?? 0)}')]);
    }
    if (m.reminder != null) {
      final at = DateTime.tryParse('${m.reminder!['remindUtc'] ?? ''}')?.toLocal();
      return box([Text(at != null ? '⏰ ${tr('Reminder set')} · ${at.hour.toString().padLeft(2, '0')}:${at.minute.toString().padLeft(2, '0')}' : '📝 ${tr('Note saved')}', style: const TextStyle(fontWeight: FontWeight.w800)),
        Text('${m.reminder!['text']}')]);
    }
    if (m.donors != null) {
      final d = m.donors!; final list = ((d['list'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e)).toList();
      return box([Text('📋 ${tr('Donor list')} · ${list.length} · ${d['date']}${d['driverName'] != null ? ' · ${d['driverName']}' : ''}', style: const TextStyle(fontWeight: FontWeight.w800)),
        for (final x in list.take(12)) Text('• ${x['name']}${(x['address'] ?? '') != '' ? ' – ${x['address']}' : ''}${(x['phone'] ?? '') != '' ? ' · ${x['phone']}' : ''}', style: const TextStyle(fontSize: 13)),
        if (list.length > 12) Text('+${list.length - 12}', style: const TextStyle(color: Brand.ink2)),
        const SizedBox(height: 8),
        FilledButton.icon(icon: const Icon(Icons.playlist_add), label: Text('${tr('Add the donors')} (${list.length})'), onPressed: () async {
          var n = 0;
          for (final (i, x) in list.indexed) {
            try { await Api.post('/api/fleet/jobs', {'date': d['date'], 'driverId': d['driverId'], 'donorName': x['name'], 'donorPhone': x['phone'], 'address': x['address'], 'mapLink': x['mapLink'], 'items': x['items'], 'notes': x['notes'], 'sequence': i + 1}); n++; }
            catch (e) { if (mounted) snack(context, '${x['name']}: $e'); }
          }
          setState(() => m.done = '$n ${tr('donors added for')} ${d['date']}');
        })]);
    }
    final f = m.file!;
    final kind = '${f['kind']}';
    final papers = kind == 'registration' || kind == 'insurance';
    return box([
      Text('🗂️ ${tr(const {'registration': 'Registration card (mulkiya)', 'insurance': 'Insurance', 'bill': 'Workshop / fuel bill', 'fine': 'Fine or Salik', 'enoc': 'ENOC VIP statement'}[kind] ?? 'Document')}${f['plate'] != null ? ' · ${f['plate']}' : ''}',
          style: const TextStyle(fontWeight: FontWeight.w800)),
      if (f['summary'] != null) Text('${f['summary']}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
      if (papers && f['vehicleId'] == null) Text(tr('The vehicle was not found: file it from Vehicle care > the vehicle > Papers.'), style: const TextStyle(color: Brand.warn, fontSize: 13)),
      const SizedBox(height: 8),
      if (!papers || f['vehicleId'] != null) FilledButton.icon(icon: const Icon(Icons.drive_folder_upload_outlined),
        label: Text(tr(papers ? 'File it to the vehicle papers' : kind == 'bill' ? 'File the bill' : kind == 'fine' ? 'Add the fine' : 'Upload the statement')),
        onPressed: () async {
          try {
            final path = m.files.first.path;
            if (papers) { await Api.multipart('/api/care/vehicles/${f['vehicleId']}/papers', {'kind': kind == 'registration' ? 'Registration' : 'Insurance'}, path, field: 'files'); }
            else if (kind == 'bill') { await Api.multipart('/api/care/bills', {}, path, field: 'files'); }
            else if (kind == 'fine') { await Api.multipart('/api/fleet/fines/read', {}, path, field: 'files'); }
            else { await Api.multipart('/api/fleet/vip-statement', {}, path, field: 'file'); }
            setState(() => m.done = tr('Filed – Tarahum AI fills the details'));
          } catch (e) { if (mounted) snack(context, '$e'); }
        }),
    ]);
  }

  Future<void> _attach() async {
    final how = await showModalBottomSheet<String>(context: context, builder: (c) => SafeArea(child: Column(mainAxisSize: MainAxisSize.min, children: [
      ListTile(leading: const Icon(Icons.photo_camera_outlined), title: Text(tr('Take a photo')), onTap: () => Navigator.pop(c, 'cam')),
      ListTile(leading: const Icon(Icons.photo_library_outlined), title: Text(tr('Photo or screenshot')), onTap: () => Navigator.pop(c, 'gal')),
      ListTile(leading: const Icon(Icons.picture_as_pdf_outlined), title: Text(tr('PDF file')), onTap: () => Navigator.pop(c, 'pdf')),
    ])));
    if (how == null) return;
    final add = <_AiFile>[];
    if (how == 'pdf') {
      final r = await FilePicker.platform.pickFiles(type: FileType.custom, allowedExtensions: ['pdf']);
      final p = r?.files.single.path; if (p != null) add.add(_AiFile(p, r!.files.single.name, 'application/pdf'));
    } else {
      final x = await ImagePicker().pickImage(source: how == 'cam' ? ImageSource.camera : ImageSource.gallery, maxWidth: 2200, imageQuality: 85);
      if (x != null) add.add(_AiFile(x.path, x.name, 'image/jpeg'));
    }
    if (add.isNotEmpty) setState(() => _files = [..._files, ...add].take(3).toList());
  }

  Widget _notifyW(_Msg m) {
    final n = m.notify!;
    if (m.sent != null) {
      return Container(margin: const EdgeInsets.only(top: 6), padding: const EdgeInsets.all(10),
          decoration: BoxDecoration(color: const Color(0xFFECFDF5), borderRadius: BorderRadius.circular(14), border: Border.all(color: const Color(0xFFA7F3D0))),
          child: Text('✓ ${tr('Sent to')} ${m.sent} ${tr(m.sent == 1 ? 'person' : 'people')}', style: const TextStyle(color: Color(0xFF047857), fontWeight: FontWeight.w700)));
    }
    final to = ((n['to'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final title = TextEditingController(text: '${n['title'] ?? ''}'), text = TextEditingController(text: '${n['text'] ?? ''}');
    return StatefulBuilder(builder: (c, set) => Container(
      margin: const EdgeInsets.only(top: 6), padding: const EdgeInsets.all(10),
      constraints: BoxConstraints(maxWidth: MediaQuery.of(context).size.width * .84),
      decoration: BoxDecoration(color: const Color(0xFFFFFBEB), borderRadius: BorderRadius.circular(14), border: Border.all(color: const Color(0xFFFDE68A))),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text('🔔 ${tr('Notification draft')} – ${tr('not sent yet')}', style: const TextStyle(fontWeight: FontWeight.w800)),
        const SizedBox(height: 6),
        if (to.isEmpty) Text('Nobody found. Write the full name and ask again.', style: const TextStyle(color: Brand.bad))
        else Wrap(spacing: 6, runSpacing: 6, children: [
          for (final p in to) InputChip(label: w(Text('${p['name']}')), onDeleted: () => set(() { (n['to'] as List).removeWhere((x) => (x as Map)['id'] == p['id']); })),
        ]),
        const SizedBox(height: 6),
        TextField(controller: title, decoration: const InputDecoration(isDense: true)),
        const SizedBox(height: 6),
        TextField(controller: text, minLines: 2, maxLines: 5, decoration: const InputDecoration(isDense: true)),
        const SizedBox(height: 8),
        Align(alignment: AlignmentDirectional.centerEnd, child: FilledButton.icon(
          onPressed: to.isEmpty ? null : () => _send(m, title, text), icon: const Icon(Icons.send, size: 18), label: w(Text('${tr('Send')} (${to.length})')))),
      ]),
    ));
  }

  // ---- the same look as the portal's Tarahum AI panel
  Widget _glassBtn(IconData i, String tip, VoidCallback on, {bool on2 = false}) => Padding(
        padding: const EdgeInsetsDirectional.only(start: 6),
        child: Tooltip(message: tr(tip), child: InkWell(
          onTap: on, borderRadius: BorderRadius.circular(10),
          child: Container(width: 36, height: 36, alignment: Alignment.center,
            decoration: BoxDecoration(color: Colors.white.withOpacity(on2 ? .28 : .12), borderRadius: BorderRadius.circular(10), border: Border.all(color: Colors.white.withOpacity(on2 ? .5 : .16))),
            child: Icon(i, size: 19, color: const Color(0xFFE0F2FE))),
        )),
      );

  Widget _header(BuildContext context) => Container(
        decoration: const BoxDecoration(gradient: LinearGradient(colors: [Color(0xFF0B1023), Color(0xFF1E1B4B), Color(0xFF082F49)])),
        child: Stack(children: [
          // the moving light behind the header (aurora), as on the portal
          Positioned.fill(child: AnimatedBuilder(animation: _orb, builder: (_, __) {
            final t = _orb.value * 6.283;
            return CustomPaint(painter: _Aurora(t));
          })),
          SafeArea(bottom: false, child: Padding(
            padding: const EdgeInsets.fromLTRB(14, 10, 10, 14),
            child: Row(children: [
              _orbW(40), const SizedBox(width: 12),
              Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text('Tarahum AI', style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800, fontSize: 17)),
                const SizedBox(height: 2),
                Row(children: [
                  AnimatedBuilder(animation: _dots, builder: (_, __) => Container(width: 7, height: 7, decoration: BoxDecoration(shape: BoxShape.circle,
                      color: const Color(0xFF22C55E).withOpacity(.4 + .6 * (1 - (_dots.value - .5).abs() * 2)), boxShadow: const [BoxShadow(color: Color(0xFF22C55E), blurRadius: 6)]))),
                  const SizedBox(width: 6),
                  Text('Ask anything', style: const TextStyle(color: Color(0xFFBAE6FD), fontSize: 12.5)),
                ]),
              ])),
              _glassBtn(_loud ? Icons.volume_up_rounded : Icons.phone_in_talk_rounded, _loud ? 'Loudspeaker' : 'Earpiece', _toggleLoud, on2: !_loud),
              _glassBtn(Icons.tune_rounded, 'Voice', _voiceSettings),
              _glassBtn(Icons.edit_outlined, 'New chat', () { _seq++; _tts.stop(); _player.stop(); setState(() { _msgs.clear(); _follow = []; _introduced = false; }); }),
              _glassBtn(Icons.close_rounded, 'Close', () { _seq++; _tts.stop(); _player.stop(); Navigator.maybePop(context); }),
            ]),
          )),
        ]),
      );

  Widget _chip(String q, int i) => TweenAnimationBuilder<double>(
        tween: Tween(begin: 0, end: 1), duration: Duration(milliseconds: 300 + i * 90),
        builder: (_, v, child) => Opacity(opacity: v, child: Transform.translate(offset: Offset(0, 8 * (1 - v)), child: child)),
        child: InkWell(
          onTap: () => _ask(q), borderRadius: BorderRadius.circular(20),
          child: Container(
            padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 7),
            decoration: BoxDecoration(color: const Color(0xCCEEF2FF), borderRadius: BorderRadius.circular(20), border: Border.all(color: const Color(0xFFC7D2FE))),
            child: Text(q, style: const TextStyle(color: Color(0xFF3730A3), fontSize: 13)),
          ),
        ),
      );

  @override
  Widget build(BuildContext context) {
    final secs = _listening && _recStart != null ? DateTime.now().difference(_recStart!).inSeconds : 0;
    final first = '${AppState.I.me?['fullName'] ?? ''}'.split(' ').first;
    return AnnotatedRegion<SystemUiOverlayStyle>(value: SystemUiOverlayStyle.light, child: Scaffold(
      backgroundColor: const Color(0xFFF8FAFC),
      body: Column(children: [
        _header(context),
        Expanded(child: Container(
          decoration: const BoxDecoration(gradient: LinearGradient(begin: Alignment.topRight, end: Alignment.bottomLeft, colors: [Color(0xFFF0F9FF), Color(0xFFF8FAFC), Color(0xFFF1F3FF)])),
          child: ListView(controller: _scroll, padding: const EdgeInsets.all(14), children: [
            if (_msgs.isEmpty) ...[
              TweenAnimationBuilder<double>(tween: Tween(begin: 0, end: 1), duration: const Duration(milliseconds: 400),
                builder: (_, v, child) => Opacity(opacity: v, child: Transform.translate(offset: Offset(0, 10 * (1 - v)), child: child)),
                child: Container(
                  padding: const EdgeInsets.all(12),
                  decoration: BoxDecoration(borderRadius: BorderRadius.circular(16), border: Border.all(color: const Color(0xFFE0E7FF)),
                      gradient: const LinearGradient(colors: [Colors.white, Color(0xFFF5F7FF)]), boxShadow: const [BoxShadow(color: Color(0x144F46E5), blurRadius: 20, offset: Offset(0, 6))]),
                  child: Row(children: [
                    _orbW(54), const SizedBox(width: 12),
                    Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      w(Text('${tr('Hello')} $first 👋', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15))),
                      const SizedBox(height: 2),
                      Text("Answers, reports, messages, translation – type, tap 🎤, or start a live call.", style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                    ])),
                  ]),
                )),
              const SizedBox(height: 10),
              Text('Try:', style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
              const SizedBox(height: 6),
              Wrap(spacing: 6, runSpacing: 6, children: [for (var i = 0; i < _starters.length; i++) _chip(_starters[i], i)]),
            ],
            for (var i = 0; i < _msgs.length; i++) _bubble(_msgs[i], i),
            if (_busy) _typing(tr(_listening ? 'Listening…' : 'Thinking…')),
            // follow-up questions: full-width pills, as on the portal
            if (_follow.isNotEmpty && !_busy) for (var i = 0; i < _follow.length; i++) Padding(padding: const EdgeInsets.only(top: 8), child: TweenAnimationBuilder<double>(
              tween: Tween(begin: 0, end: 1), duration: Duration(milliseconds: 300 + i * 90),
              builder: (_, v, child) => Opacity(opacity: v, child: Transform.translate(offset: Offset(0, 8 * (1 - v)), child: child)),
              child: InkWell(onTap: () => _ask(_follow[i]), borderRadius: BorderRadius.circular(20), child: Container(
                width: double.infinity, padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10),
                decoration: BoxDecoration(color: const Color(0xCCEEF2FF), borderRadius: BorderRadius.circular(20), border: Border.all(color: const Color(0xFFC7D2FE))),
                child: Directionality(textDirection: _dir(_follow[i]), child: Text(_follow[i], textAlign: TextAlign.center, style: const TextStyle(color: Color(0xFF3730A3), fontSize: 13.5, fontWeight: FontWeight.w600))))))),
          ]),
        )),
        SafeArea(top: false, child: Container(
          padding: const EdgeInsets.fromLTRB(12, 10, 12, 4),
          decoration: const BoxDecoration(color: Colors.white, border: Border(top: BorderSide(color: Color(0xFFEEF2F7)))),
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            if (_files.isNotEmpty) Padding(padding: const EdgeInsets.only(bottom: 6), child: Wrap(spacing: 6, children: [
              for (final f in _files) InputChip(avatar: Icon(f.mime == 'application/pdf' ? Icons.picture_as_pdf_outlined : Icons.image_outlined, size: 16),
                  label: Text(f.name.length > 22 ? '${f.name.substring(0, 22)}…' : f.name), onDeleted: () => setState(() => _files = _files.where((x) => x != f).toList())),
            ])),
            Row(children: [
              GestureDetector(
                onTap: _live,
                child: Container(width: 44, height: 44, margin: const EdgeInsetsDirectional.only(end: 8),
                  decoration: const BoxDecoration(shape: BoxShape.circle, gradient: LinearGradient(colors: [Color(0xFF4F46E5), Color(0xFF0284C7)])),
                  child: const Icon(Icons.graphic_eq_rounded, color: Colors.white)),
              ),
              GestureDetector(
                onTap: _mic,
                child: AnimatedContainer(
                  duration: const Duration(milliseconds: 250), width: 44, height: 44,
                  decoration: BoxDecoration(shape: BoxShape.circle, color: _listening ? Brand.bad : const Color(0xFFEEF2FF), border: Border.all(color: _listening ? Brand.bad : const Color(0xFFC7D2FE)),
                      boxShadow: _listening ? [BoxShadow(color: Brand.bad.withOpacity(.45), blurRadius: 4.0 + (secs % 2) * 10, spreadRadius: (secs % 2) * 4.0)] : null),
                  child: Icon(_listening ? Icons.stop_rounded : Icons.mic_none_rounded, color: _listening ? Colors.white : const Color(0xFF4338CA)),
                ),
              ),
              const SizedBox(width: 4),
              IconButton(tooltip: tr('Attach a photo or PDF'), onPressed: _busy ? null : _attach, icon: const Icon(Icons.attach_file_rounded, color: Color(0xFF4338CA))),
              Expanded(child: TextField(controller: _box, minLines: 1, maxLines: 4, textInputAction: TextInputAction.send, onSubmitted: (v) => _ask(v),
                  decoration: InputDecoration(
                    hintText: _listening ? '${tr('Listening… tap ■ to stop')}  0:${secs.toString().padLeft(2, '0')}' : tr('Type or speak your question…'),
                    isDense: true, filled: true, fillColor: Colors.white, contentPadding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
                    enabledBorder: OutlineInputBorder(borderRadius: BorderRadius.circular(22), borderSide: const BorderSide(color: Color(0xFFE2E8F0))),
                    focusedBorder: OutlineInputBorder(borderRadius: BorderRadius.circular(22), borderSide: const BorderSide(color: Color(0xFF6366F1), width: 1.5))))),
              const SizedBox(width: 8),
              GestureDetector(
                onTap: _busy ? null : () => _ask(_box.text),
                child: Container(width: 44, height: 44,
                  decoration: const BoxDecoration(shape: BoxShape.circle, gradient: LinearGradient(colors: [Color(0xFF4F46E5), Color(0xFF0284C7)]),
                      boxShadow: [BoxShadow(color: Color(0x594F46E5), blurRadius: 14, offset: Offset(0, 5))]),
                  child: const Icon(Icons.arrow_forward_rounded, color: Colors.white)),
              ),
            ]),
            const SizedBox(height: 6),
            Text('Tarahum Logistics · developed by Faraz Moula', style: const TextStyle(color: Color(0xFF94A3B8), fontSize: 10.5)),
          ]),
        )),
      ]),
    ));
  }
}

/// The soft moving light behind the header.
class _Aurora extends CustomPainter {
  final double t;
  _Aurora(this.t);
  @override
  void paint(Canvas c, Size s) {
    void blob(double x, double y, double r, Color col) => c.drawCircle(Offset(x, y), r, Paint()..shader = RadialGradient(colors: [col, col.withOpacity(0)]).createShader(Rect.fromCircle(center: Offset(x, y), radius: r)));
    blob(s.width * (.3 + .08 * math.sin(t)), s.height * .45, s.height * 1.1, const Color(0x8C6366F1));
    blob(s.width * (.75 + .06 * math.cos(t)), s.height * .6, s.height * .95, const Color(0x7338BDF8));
    blob(s.width * (.55 + .05 * math.sin(t * 2)), s.height * .15, s.height * .7, const Color(0x59A855F7));
  }
  @override
  bool shouldRepaint(_Aurora o) => o.t != t;
}

/// v0.17.17 (asked 27 Dec 2026): Tarahum AI's corner in the app, the same as the portal - the emblem button bottom-right on every
/// screen, and two questions about that screen that pop up beside it (× hides them for that screen).
class TarahumAiCorner extends StatefulWidget {
  final String page;
  const TarahumAiCorner({super.key, required this.page});
  @override
  State<TarahumAiCorner> createState() => _TarahumAiCornerState();
}

class _TarahumAiCornerState extends State<TarahumAiCorner> with TickerProviderStateMixin {
  static final Map<String, List<String>> _cache = {};
  static final Set<String> _hidden = {};
  List<String> _q = const [];
  bool _show = false;
  late final AnimationController _ring = AnimationController(vsync: this, duration: const Duration(seconds: 4))..repeat();
  late final AnimationController _glow = AnimationController(vsync: this, duration: const Duration(milliseconds: 3200))..repeat(reverse: true);

  @override
  void initState() { super.initState(); _load(); }
  @override
  void didUpdateWidget(TarahumAiCorner old) { super.didUpdateWidget(old); if (old.page != widget.page) { setState(() => _show = false); _load(); } }
  @override
  void dispose() { _ring.dispose(); _glow.dispose(); super.dispose(); }

  Future<void> _load() async {
    final p = widget.page;
    if (_hidden.contains(p)) return;
    var q = _cache[p];
    if (q == null) {
      try {
        final r = await Api.get('/api/assistant/starters?lang=${AppLang.isAr ? 'ar' : 'en'}&page=${Uri.encodeComponent(p)}');
        q = ((r as List?) ?? const []).map((e) => '$e').toList();
        _cache[p] = q;
      } catch (_) { return; }
    }
    await Future.delayed(const Duration(milliseconds: 1500));
    if (!mounted || widget.page != p || _hidden.contains(p)) return;
    setState(() { _q = q!.take(2).toList(); _show = _q.isNotEmpty; });
  }

  void _open([String? first]) {
    setState(() => _show = false);
    Navigator.push(context, PageRouteBuilder(
      transitionDuration: const Duration(milliseconds: 320),
      pageBuilder: (_, __, ___) => AskAiPage(page: widget.page, first: first),
      transitionsBuilder: (_, a, __, child) => FadeTransition(opacity: a, child: SlideTransition(
          position: Tween(begin: const Offset(0, .08), end: Offset.zero).animate(CurvedAnimation(parent: a, curve: Curves.easeOutCubic)), child: child)),
    ));
  }

  Widget _logo(double s) => SizedBox(width: s + 6, height: s + 6, child: Stack(alignment: Alignment.center, children: [
        AnimatedBuilder(animation: _ring, builder: (_, __) => Transform.rotate(angle: _ring.value * 6.283, child: Container(
          width: s + 6, height: s + 6,
          decoration: BoxDecoration(borderRadius: BorderRadius.circular(s * .34), gradient: const SweepGradient(colors: [Color(0xFF38BDF8), Color(0xFF6366F1), Color(0xFFA855F7), Color(0xFFF59E0B), Color(0xFF38BDF8)])),
        ))),
        Container(width: s, height: s, padding: EdgeInsets.all(s * .11), decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(s * .3)),
            child: AnimatedBuilder(animation: _glow, builder: (_, child) => Transform.scale(scale: 1 + _glow.value * .06, child: child), child: Image.asset('assets/brand/emblem.png', fit: BoxFit.contain))),
      ]));

  @override
  Widget build(BuildContext context) {
    final rtl = Directionality.of(context) == TextDirection.rtl;
    return PositionedDirectional(
      end: 14, bottom: 14,
      child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.end, children: [
        if (_show) ...[
          GestureDetector(
            onTap: () { _hidden.add(widget.page); setState(() => _show = false); },
            child: Container(width: 30, height: 30, margin: const EdgeInsets.only(bottom: 8), alignment: Alignment.center,
              decoration: BoxDecoration(shape: BoxShape.circle, gradient: const LinearGradient(colors: [Color(0xFF1E1B4B), Color(0xFF1E3A5F)]),
                  border: Border.all(color: const Color(0x66A5B4FC)), boxShadow: const [BoxShadow(color: Color(0x334F46E5), blurRadius: 10, offset: Offset(0, 3))]),
              child: const Icon(Icons.close_rounded, size: 16, color: Colors.white)),
          ),
          for (var i = 0; i < _q.length; i++)
            TweenAnimationBuilder<double>(
              key: ValueKey('${widget.page}$i'), tween: Tween(begin: 0, end: 1), duration: Duration(milliseconds: 380 + i * 180), curve: Curves.easeOutBack,
              builder: (_, v, child) => Opacity(opacity: v.clamp(0, 1), child: Transform.translate(offset: Offset(0, 14 * (1 - v)), child: Transform.scale(scale: .9 + .1 * v, alignment: rtl ? Alignment.centerLeft : Alignment.centerRight, child: child))),
              child: GestureDetector(
                onTap: () => _open(_q[i]),
                child: Container(
                  margin: const EdgeInsets.only(bottom: 8),
                  constraints: BoxConstraints(maxWidth: MediaQuery.of(context).size.width * .78),
                  padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10),
                  decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(20), border: Border.all(color: const Color(0xFFE2E8F0)),
                      boxShadow: const [BoxShadow(color: Color(0x1F0F172A), blurRadius: 18, offset: Offset(0, 6))]),
                  child: Text(_q[i], style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 13.5, color: Brand.ink)),
                ),
              ),
            ),
        ],
        AnimatedBuilder(
          animation: _glow,
          builder: (_, child) => Container(
            decoration: BoxDecoration(borderRadius: BorderRadius.circular(40), boxShadow: [
              BoxShadow(color: Color.lerp(const Color(0x664F46E5), const Color(0x660284C7), _glow.value)!, blurRadius: 18 + 8 * _glow.value, offset: const Offset(0, 6)),
            ]),
            child: child,
          ),
          child: Material(
            color: Colors.transparent,
            child: InkWell(
              borderRadius: BorderRadius.circular(40),
              onTap: () => _open(),
              child: Ink(
                padding: const EdgeInsetsDirectional.fromSTEB(7, 7, 16, 7),
                decoration: BoxDecoration(borderRadius: BorderRadius.circular(40), border: Border.all(color: const Color(0x5938BDF8)),
                    gradient: const LinearGradient(colors: [Color(0xFF0F172A), Color(0xFF1E1B4B), Color(0xFF0C4A6E)])),
                child: Row(mainAxisSize: MainAxisSize.min, children: [
                  _logo(30), const SizedBox(width: 9),
                  Text('Tarahum AI', style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800, fontSize: 15)),
                ]),
              ),
            ),
          ),
        ),
      ]),
    );
  }
}


class _BusyBtn extends StatefulWidget {
  final String label; final IconData? icon; final Color bg, fg; final Future<void> Function() on;
  const _BusyBtn({required this.label, this.icon, required this.bg, required this.fg, required this.on});
  @override
  State<_BusyBtn> createState() => _BusyBtnState();
}

class _BusyBtnState extends State<_BusyBtn> {
  bool _b = false;
  @override
  Widget build(BuildContext context) => InkWell(
        onTap: _b ? null : () async { setState(() => _b = true); try { await widget.on(); } finally { if (mounted) setState(() => _b = false); } },
        borderRadius: BorderRadius.circular(10),
        child: Container(
          padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 8),
          decoration: BoxDecoration(color: widget.bg, borderRadius: BorderRadius.circular(10), border: Border.all(color: widget.bg == const Color(0xFFF1F5F9) ? const Color(0xFFE2E8F0) : widget.bg)),
          child: Row(mainAxisSize: MainAxisSize.min, children: [
            if (_b) SizedBox(width: 14, height: 14, child: CircularProgressIndicator(strokeWidth: 2, color: widget.fg))
            else if (widget.icon != null) Icon(widget.icon, size: 16, color: widget.fg),
            if (_b || widget.icon != null) const SizedBox(width: 6),
            Text(tr(widget.label), style: TextStyle(color: widget.fg, fontWeight: FontWeight.w700, fontSize: 13)),
          ]),
        ),
      );
}

class _DocViewPage extends StatefulWidget {
  final String title, html; final bool printPdf;
  const _DocViewPage({required this.title, required this.html, this.printPdf = false});
  @override
  State<_DocViewPage> createState() => _DocViewPageState();
}

class _DocViewPageState extends State<_DocViewPage> {
  final _c = WebViewController();
  @override
  void initState() {
    super.initState();
    _c.setJavaScriptMode(JavaScriptMode.unrestricted);
    _c.loadHtmlString(widget.html);
  }
  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: Text(widget.title), actions: [
          IconButton(tooltip: tr('Print or save as PDF'), icon: const Icon(Icons.print_outlined), onPressed: () => _c.runJavaScript('window.print()')),
        ]),
        body: Column(children: [
          if (widget.printPdf) Container(width: double.infinity, color: const Color(0xFFFFFBEB), padding: const EdgeInsets.all(10),
              child: Text('Tap the printer button, then share or save as PDF.', style: const TextStyle(fontSize: 12.5))),
          Expanded(child: WebViewWidget(controller: _c)),
        ]),
      );
}
