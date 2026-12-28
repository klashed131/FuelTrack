// v0.17.26 (agreed with Faraz Moula, 28 Dec 2026): a mic in every text box - speak any language, Tarahum AI writes it in English or
// Arabic (the app's language) into the box. (c) 2026 Faraz Moula. All rights reserved.
import 'dart:convert';
import 'dart:io';
import 'package:flutter/material.dart' hide Text;
import 'package:path_provider/path_provider.dart';
import 'package:record/record.dart';
import '../api.dart';
import '../i18n.dart';
import 't.dart';
import 'theme.dart';

class MicButton extends StatefulWidget {
  final TextEditingController controller;
  final VoidCallback? onText;
  const MicButton({super.key, required this.controller, this.onText});
  @override
  State<MicButton> createState() => _MicButtonState();
}

class _MicButtonState extends State<MicButton> {
  static final _rec = AudioRecorder();
  static _MicButtonState? _active;
  bool _on = false, _busy = false;

  Future<void> _tap() async {
    if (_busy) return;
    if (_on) return _stop();
    if (_active != null && _active != this) await _active!._stop();
    if (!await _rec.hasPermission()) { if (mounted) snack(context, tr('Allow the microphone to speak into the box.'), error: true); return; }
    final path = '${(await getTemporaryDirectory()).path}/dictate_${DateTime.now().millisecondsSinceEpoch}.m4a';
    await _rec.start(const RecordConfig(encoder: AudioEncoder.aacLc, sampleRate: 16000, numChannels: 1, bitRate: 48000), path: path);
    _active = this;
    setState(() => _on = true);
    Future.delayed(const Duration(minutes: 2), () { if (_on && mounted) _stop(); });
  }

  Future<void> _stop() async {
    final path = await _rec.stop();
    if (_active == this) _active = null;
    if (!mounted) return;
    setState(() { _on = false; _busy = true; });
    try {
      if (path == null) return;
      final bytes = await File(path).readAsBytes();
      final r = await Api.post('/api/assistant/dictate', {'audio': base64Encode(bytes), 'mime': 'audio/mp4', 'lang': AppLang.isAr ? 'ar' : 'en'});
      final text = '${r['text'] ?? ''}'.trim();
      if (text.isNotEmpty) {
        final c = widget.controller;
        final v = c.text;
        final sel = c.selection.isValid ? c.selection : TextSelection.collapsed(offset: v.length);
        final before = v.substring(0, sel.start), after = v.substring(sel.end);
        final sep = before.isNotEmpty && !before.endsWith(' ') ? ' ' : '';
        c.value = TextEditingValue(text: '$before$sep$text$after', selection: TextSelection.collapsed(offset: (before + sep + text).length));
        widget.onText?.call();
      }
    } catch (e) {
      if (mounted) snack(context, '$e'.replaceFirst('Exception: ', ''), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  void dispose() { if (_active == this) { _rec.stop(); _active = null; } super.dispose(); }

  @override
  Widget build(BuildContext context) => IconButton(
        tooltip: tr('Speak – it is written for you'),
        onPressed: _tap,
        icon: _busy
            ? const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2))
            : AnimatedContainer(
                duration: const Duration(milliseconds: 200), width: 32, height: 32,
                decoration: BoxDecoration(shape: BoxShape.circle, color: _on ? Brand.bad : const Color(0xFFEEF2FF), border: Border.all(color: _on ? Brand.bad : const Color(0xFFC7D2FE))),
                child: Icon(_on ? Icons.stop_rounded : Icons.mic_none_rounded, size: 18, color: _on ? Colors.white : const Color(0xFF4338CA))),
      );
}
