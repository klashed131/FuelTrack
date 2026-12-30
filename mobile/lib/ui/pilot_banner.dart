// v0.17.66 (asked by Faraz Moula, 30 Dec 2026): while pilot mode is on and this user is a pilot user, an orange
// "PILOT MODE – test data" strip shows on every screen. Everything done then is removed when pilot mode is switched off.
// © Faraz Moula. All rights reserved.
import 'dart:async';
import 'package:flutter/material.dart';
import '../api.dart';
import '../i18n.dart';

class PilotBanner extends StatefulWidget {
  final Widget child;
  const PilotBanner({super.key, required this.child});
  @override
  State<PilotBanner> createState() => _PilotBannerState();
}

class _PilotBannerState extends State<PilotBanner> with WidgetsBindingObserver {
  bool _on = false;
  Timer? _timer;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    _check();
    _timer = Timer.periodic(const Duration(seconds: 60), (_) => _check());
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (state == AppLifecycleState.resumed) _check();
  }

  Future<void> _check() async {
    if (!Api.loggedIn) { if (_on && mounted) setState(() => _on = false); return; }
    try {
      final r = await Api.get('/api/pilot');
      final on = r is Map && r['on'] == true && r['me'] == true;
      if (mounted && on != _on) setState(() => _on = on);
    } catch (_) {}
  }

  @override
  void dispose() {
    _timer?.cancel();
    WidgetsBinding.instance.removeObserver(this);
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    if (!_on) return widget.child;
    final ar = AppLang.code.value == 'ar';
    return Column(children: [
      Material(
        color: const Color(0xFFEA580C),
        child: SafeArea(
          bottom: false,
          child: Padding(
            padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 6),
            child: Row(children: [
              const Icon(Icons.science_outlined, color: Colors.white, size: 18),
              const SizedBox(width: 8),
              Expanded(child: Text(ar ? 'وضع التجربة – بيانات اختبار (تُحذف عند إيقاف وضع التجربة)' : 'PILOT MODE – test data (removed when pilot mode is switched off)',
                  style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w700, fontSize: 13))),
            ]),
          ),
        ),
      ),
      Expanded(child: MediaQuery.removePadding(context: context, removeTop: true, child: widget.child)),
    ]);
  }
}
