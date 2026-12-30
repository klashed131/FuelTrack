// v0.17.22 (agreed with Faraz Moula, 27 Dec 2026): Tarahum AI live voice call on the iPhone - full screen, talk and it answers
// at once, interrupt it any time, any language. The same call screen as the portal (live.html), shown in a web view so the
// iPhone's echo cancelling keeps the loudspeaker voice out of the microphone. (c) 2026 Faraz Moula. All rights reserved.
import 'dart:convert';
import 'package:wakelock_plus/wakelock_plus.dart';
import 'package:flutter/material.dart' hide Text;
import 'package:flutter/services.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:webview_flutter/webview_flutter.dart';
import 'package:webview_flutter_wkwebview/webview_flutter_wkwebview.dart';
import 't.dart';
import '../api.dart';
import '../i18n.dart';

/// What the call returns to the chat: what was said (and the reports), and a screen to open.
class LiveCallResult {
  final List<Map<String, dynamic>> turns;
  final String? open;
  LiveCallResult(this.turns, this.open);
}

class LiveCallPage extends StatefulWidget {
  final String? page;
  const LiveCallPage({super.key, this.page});
  static Future<LiveCallResult?> open(BuildContext context, {String? page}) =>
      Navigator.push<LiveCallResult>(context, PageRouteBuilder(opaque: true, transitionDuration: const Duration(milliseconds: 280),
          pageBuilder: (_, __, ___) => LiveCallPage(page: page),
          transitionsBuilder: (_, a, __, child) => FadeTransition(opacity: a, child: ScaleTransition(scale: Tween(begin: .97, end: 1.0).animate(a), child: child))));
  @override
  State<LiveCallPage> createState() => _LiveCallPageState();
}

class _LiveCallPageState extends State<LiveCallPage> {
  static const _store = FlutterSecureStorage();
  WebViewController? _c;
  String? _err;
  final List<Map<String, dynamic>> _turns = [];

  @override
  void initState() {
    super.initState();
    WakelockPlus.enable();   // v0.17.37: the screen does not dim or lock during the call
    _start();
  }

  @override
  void dispose() {
    WakelockPlus.disable();
    super.dispose();
  }

  Future<void> _start({String? voice}) async {
    setState(() => _err = null);
    voice ??= await _store.read(key: 'ai_live_voice') ?? 'Umbriel';
    await _store.write(key: 'ai_live_voice', value: voice);
    try {
      final tk = await Api.post('/api/assistant/live/ticket', {'page': widget.page ?? 'app', 'voice': voice});
      final base = (Api.baseUrl ?? Api.permanentUrl).replaceAll(RegExp(r'/+$'), '');
      final url = '$base/live.html?v=4#t=${tk['ticket']}&voice=${Uri.encodeComponent(voice)}&lang=${AppLang.isAr ? 'ar' : 'en'}';
      late final PlatformWebViewControllerCreationParams params;
      if (WebViewPlatform.instance is WebKitWebViewPlatform) {
        params = WebKitWebViewControllerCreationParams(allowsInlineMediaPlayback: true, mediaTypesRequiringUserAction: const <PlaybackMediaTypes>{});
      } else {
        params = const PlatformWebViewControllerCreationParams();
      }
      final c = WebViewController.fromPlatformCreationParams(params, onPermissionRequest: (r) => r.grant())
        ..setJavaScriptMode(JavaScriptMode.unrestricted)
        ..setBackgroundColor(const Color(0xFF0B1023))
        ..addJavaScriptChannel('TAI', onMessageReceived: (m) => _onMsg(m.message));
      await c.loadRequest(Uri.parse(url));
      if (mounted) setState(() => _c = c);
    } catch (e) {
      if (mounted) setState(() => _err = '$e');
    }
  }

  void _onMsg(String raw) {
    Map<String, dynamic> m;
    try { m = Map<String, dynamic>.from(jsonDecode(raw) as Map); } catch (_) { return; }
    final turns = ((m['turns'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    if (m['type'] == 'retry') {
      _turns.addAll(turns);
      setState(() => _c = null);
      _start(voice: m['voice'] as String?);
    } else if (m['type'] == 'close') {
      _turns.addAll(turns);
      Navigator.of(context).pop(LiveCallResult(_turns, m['open'] as String?));
    }
  }

  Future<void> _close() async {
    // the page sends what was said, then closes the call
    try { await _c?.runJavaScript('window.taiEnd && window.taiEnd()'); } catch (_) {}
    await Future.delayed(const Duration(milliseconds: 400));
    if (mounted && ModalRoute.of(context)?.isCurrent == true) Navigator.of(context).pop(LiveCallResult(_turns, null));
  }

  @override
  Widget build(BuildContext context) => AnnotatedRegion<SystemUiOverlayStyle>(
        value: SystemUiOverlayStyle.light,
        child: PopScope(
          canPop: false,
          onPopInvokedWithResult: (didPop, _) { if (!didPop) _close(); },
          child: Scaffold(
            backgroundColor: const Color(0xFF0B1023),
            body: _c != null
                ? WebViewWidget(controller: _c!)
                : Center(child: Padding(padding: const EdgeInsets.all(28), child: Column(mainAxisSize: MainAxisSize.min, children: [
                    Container(width: 96, height: 96, padding: const EdgeInsets.all(10), decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(28)),
                        child: Image.asset('assets/brand/emblem.png')),
                    const SizedBox(height: 22),
                    if (_err == null) const CircularProgressIndicator(color: Color(0xFF7DD3FC))
                    else ...[
                      Text(_err!.replaceFirst('Exception: ', ''), textAlign: TextAlign.center, style: const TextStyle(color: Color(0xFFE2E8F0), fontSize: 15)),
                      const SizedBox(height: 16),
                      Row(mainAxisSize: MainAxisSize.min, children: [
                        TextButton(onPressed: () => Navigator.pop(context), child: Text('Close', style: const TextStyle(color: Color(0xFFBAE6FD)))),
                        const SizedBox(width: 8),
                        FilledButton(onPressed: _start, child: Text('Try again')),
                      ]),
                    ],
                  ]))),
          ),
        ),
      );
}
