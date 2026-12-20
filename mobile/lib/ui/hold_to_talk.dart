// Hold-to-talk voice notes (v0.12, point 31): the driver holds the button, speaks in any language (English, Arabic, Urdu),
// lets go, and the note is sent. The server keeps the recording and turns it into English and Arabic text.
// No typing for drivers. Same on iPhone and Android.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'dart:io';
import 'package:flutter/material.dart' hide Text;
import 'package:path_provider/path_provider.dart';
import 'package:record/record.dart';
import 'package:uuid/uuid.dart';
import '../api.dart';
import '../fleet_service.dart';
import '../i18n.dart';
import 't.dart';
import 'theme.dart';

/// A spoken note, once it is on the server.
class VoiceResult {
  final String id;
  final String? text;      // in the app's language when ready, otherwise null
  final String? message;   // why there is no text yet (from the server)
  /// What Tarahum AI understood about the stop: {outcome, newDate, rejectReason} (v0.13), or null.
  final Map<String, dynamic>? hint;
  const VoiceResult(this.id, this.text, [this.message, this.hint]);
}

class HoldToTalk extends StatefulWidget {
  final String label;
  final String? jobId;
  final String? itemId;
  final ValueChanged<VoiceResult> onSaved;
  final bool compact;
  const HoldToTalk({super.key, this.label = 'Hold to talk', this.jobId, this.itemId, required this.onSaved, this.compact = false});

  @override
  State<HoldToTalk> createState() => _HoldToTalkState();
}

class _HoldToTalkState extends State<HoldToTalk> {
  final _rec = AudioRecorder();
  bool _recording = false;
  bool _sending = false;
  DateTime? _started;
  Timer? _tick;
  String? _path;

  @override
  void dispose() {
    _tick?.cancel();
    _rec.dispose();
    super.dispose();
  }

  Future<void> _start() async {
    if (_sending || _recording) return;
    if (!await _rec.hasPermission()) {
      if (mounted) snack(context, 'Allow the microphone for Tarahum Logistics in the phone settings.', error: true);
      return;
    }
    final dir = await getTemporaryDirectory();
    // WAV (16 kHz mono): read reliably by the free Gemini speech-to-text; a 30 s note is about 1 MB
    _path = '${dir.path}/voice_${DateTime.now().millisecondsSinceEpoch}.wav';
    await _rec.start(const RecordConfig(encoder: AudioEncoder.wav, sampleRate: 16000, numChannels: 1), path: _path!);
    _started = DateTime.now();
    _tick = Timer.periodic(const Duration(milliseconds: 500), (_) { if (mounted) setState(() {}); });
    if (mounted) setState(() => _recording = true);
  }

  Future<void> _stop() async {
    if (!_recording) return;
    _tick?.cancel();
    final path = await _rec.stop() ?? _path;
    final secs = DateTime.now().difference(_started ?? DateTime.now()).inMilliseconds / 1000;
    setState(() => _recording = false);
    if (path == null) return;
    if (secs < 0.8) {   // a tap, not a note
      unawaited(File(path).delete().catchError((_) => File(path)));
      if (mounted) snack(context, 'Hold the button while you speak, then let go.');
      return;
    }
    setState(() => _sending = true);
    final id = const Uuid().v4();
    try {
      // one retry on a weak signal (the id makes a resend safe)
      Map<String, dynamic> r;
      try {
        r = await FleetService.I.uploadVoice(path, id, jobId: widget.jobId, itemId: widget.itemId);
      } catch (_) {
        await Future.delayed(const Duration(seconds: 2));
        r = await FleetService.I.uploadVoice(path, id, jobId: widget.jobId, itemId: widget.itemId);
      }
      String? pick(Map m) => (AppLang.isAr ? (m['textAr'] ?? m['textEn']) : (m['textEn'] ?? m['textAr'])) as String?;
      var text = pick(r);
      // the server may still be turning it into text: look again for a few seconds
      for (var i = 0; text == null && r['sttReady'] != false && i < 3; i++) {
        await Future.delayed(const Duration(seconds: 2));
        try { r = await FleetService.I.voice(id); text = pick(r); } catch (_) { break; }
      }
      final msg = text == null ? (r['message'] as String? ?? tr('Voice note saved')) : null;
      final hint = r['hint'] is Map ? Map<String, dynamic>.from(r['hint'] as Map) : null;
      widget.onSaved(VoiceResult(id, text, msg, hint));
      if (msg != null && mounted) snack(context, msg, error: r['sttReady'] == false);
      unawaited(File(path).delete().catchError((_) => File(path)));
    } catch (e) {
      if (mounted) {
        snack(context, e is ApiException && (e.status == 404 || e.status == 405)
            ? tr('Voice notes need the office server upgrade (version 0.12 or later). Ask the admin to run the upgrade file.')
            : e.toString(), error: true);
      }
    } finally {
      if (mounted) setState(() => _sending = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final secs = _recording && _started != null ? DateTime.now().difference(_started!).inSeconds : 0;
    final color = _recording ? Brand.bad : Brand.primary;
    return GestureDetector(
      onLongPressStart: (_) => _start(),
      onLongPressEnd: (_) => _stop(),
      onLongPressCancel: _stop,
      child: AnimatedContainer(
        duration: const Duration(milliseconds: 150),
        height: widget.compact ? 44 : 56,
        padding: const EdgeInsets.symmetric(horizontal: 14),
        decoration: BoxDecoration(
          color: color.withOpacity(_recording ? .16 : .08),
          borderRadius: BorderRadius.circular(14),
          border: Border.all(color: color.withOpacity(.5), width: _recording ? 2 : 1),
        ),
        child: Row(mainAxisSize: widget.compact ? MainAxisSize.min : MainAxisSize.max, mainAxisAlignment: MainAxisAlignment.center, children: [
          if (_sending)
            const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2))
          else
            Icon(_recording ? Icons.mic : Icons.mic_none_rounded, color: color),
          const SizedBox(width: 8),
          Flexible(child: Text(
            _sending ? 'Sending…' : _recording ? '${tr('Recording… let go to send')} $secs s' : widget.label,
            style: TextStyle(color: color, fontWeight: FontWeight.w700), overflow: TextOverflow.ellipsis,
          )),
        ]),
      ),
    );
  }
}
