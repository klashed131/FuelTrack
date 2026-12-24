// v0.15 (agreed with Faraz Moula, 24 Dec 2026): tells the person on the home screen when the phone is set up in a way that
// loses data: location not "Always", Low Power Mode, things still waiting to upload, the server not answering.
// Admins also see when the server has problems listed on the portal's Problems page.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'dart:io';
import 'package:flutter/material.dart' hide Text;
import 'package:ft_vision/ft_vision.dart';
import 'package:geolocator/geolocator.dart';
import 'package:path_provider/path_provider.dart';
import '../api.dart';
import '../app_state.dart';
import '../sync.dart';
import '../i18n.dart';
import 't.dart';
import 'theme.dart';

class PhoneHealthBanner extends StatefulWidget {
  const PhoneHealthBanner({super.key});
  @override
  State<PhoneHealthBanner> createState() => _PhoneHealthBannerState();
}

class _Issue {
  final IconData icon; final Color color; final String title, text; final String? action; final VoidCallback? onTap;
  _Issue(this.icon, this.color, this.title, this.text, {this.action, this.onTap});
}

class _PhoneHealthBannerState extends State<PhoneHealthBanner> with WidgetsBindingObserver {
  List<_Issue> _issues = [];
  Timer? _t;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    _check();
    _t = Timer.periodic(const Duration(seconds: 60), (_) => _check());
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState s) { if (s == AppLifecycleState.resumed) _check(); }

  @override
  void dispose() { WidgetsBinding.instance.removeObserver(this); _t?.cancel(); super.dispose(); }

  Future<int> _waitingPhotos() async {
    try {
      final dir = Directory('${(await getApplicationDocumentsDirectory()).path}/pending_items');
      if (!await dir.exists()) return 0;
      return dir.listSync().whereType<File>().where((f) => f.path.endsWith('.jpg')).length;
    } catch (_) { return 0; }
  }

  Future<void> _check() async {
    final out = <_Issue>[];
    try {
      final p = await Geolocator.checkPermission();
      if (p == LocationPermission.denied || p == LocationPermission.deniedForever) {
        out.add(_Issue(Icons.location_off_outlined, Brand.bad, tr('Location is off for this app'),
            tr('Trips and collections can\'t be recorded. Turn location on for Tarahum Logistics.'), action: tr('Settings'), onTap: () => Geolocator.openAppSettings()));
      } else if (p == LocationPermission.whileInUse && Platform.isIOS) {
        out.add(_Issue(Icons.location_searching, Brand.warn, tr('Location: set it to "Always"'),
            tr('With "While using the app", the route stops when the phone is locked or the app is closed.'), action: tr('Settings'), onTap: () => Geolocator.openAppSettings()));
      }
    } catch (_) {}
    if (await FtVision.lowPower()) {
      out.add(_Issue(Icons.battery_saver_outlined, Brand.warn, tr('Low Power Mode is on'),
          tr('The iPhone slows down location in the background. Turn it off while driving for Tarahum.')));
    }
    final waiting = AppState.I.pending + await _waitingPhotos();
    if (waiting > 0) {
      out.add(_Issue(Icons.cloud_upload_outlined, Brand.primary, '$waiting ${tr(waiting == 1 ? 'thing is waiting to upload' : 'things are waiting to upload')}',
          tr('Keep the app open with internet for a moment. Nothing is lost: it is sent by itself.'),
          action: tr('Send now'), onTap: () => SyncService.run(quiet: true)));
    }
    final ok = Api.lastOkUtc, fail = Api.lastNetFailUtc;
    if (fail != null && (ok == null || fail.isAfter(ok)) && DateTime.now().toUtc().difference(ok ?? DateTime(2000)).inMinutes >= 3) {
      out.add(_Issue(Icons.cloud_off_outlined, Brand.bad, tr('The Tarahum server can\'t be reached'),
          tr('Check the internet. Your data is saved on the phone and sent when the server answers.')));
    }
    if (AppState.I.me?['role'] == 'Admin' || AppState.I.me?['role'] == 'Developer') {
      try {
        final s = await Api.get('/api/problems/summary');
        final n = (s is Map ? s['open'] as num? : null)?.toInt() ?? 0;
        if (n > 0) {
          out.add(_Issue(Icons.report_problem_outlined, (s['errors'] as num? ?? 0) > 0 ? Brand.bad : Brand.warn,
              '$n ${tr(n == 1 ? 'problem on the server' : 'problems on the server')}', tr('Open the portal > Problems to see what failed.')));
        }
      } catch (_) {}
    }
    if (mounted) setState(() => _issues = out);
  }

  @override
  Widget build(BuildContext context) {
    if (_issues.isEmpty) return const SizedBox.shrink();
    return Padding(
      padding: const EdgeInsets.only(bottom: 14),
      child: Column(children: [
        for (final i in _issues)
          Container(
            margin: const EdgeInsets.only(bottom: 8),
            padding: const EdgeInsets.fromLTRB(12, 10, 8, 10),
            decoration: BoxDecoration(color: i.color.withOpacity(.08), borderRadius: BorderRadius.circular(14), border: Border.all(color: i.color.withOpacity(.35))),
            child: Row(children: [
              Icon(i.icon, color: i.color), const SizedBox(width: 10),
              Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(i.title, style: TextStyle(fontWeight: FontWeight.w800, color: i.color)),
                Text(i.text, style: const TextStyle(fontSize: 12.5, color: Brand.ink2)),
              ])),
              if (i.action != null) TextButton(onPressed: () { i.onTap?.call(); Future.delayed(const Duration(seconds: 3), _check); }, child: Text(i.action!)),
            ]),
          ),
      ]),
    );
  }
}
