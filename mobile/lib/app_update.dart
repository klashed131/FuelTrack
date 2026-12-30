// App version, "new version available" and (iPhone apps installed with AltStore) the 7-day renewal warning.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:io';
import 'package:flutter/material.dart' hide Text;
import 'package:ft_vision/ft_vision.dart';
import 'package:url_launcher/url_launcher.dart';
import 'api.dart';
import 'i18n.dart';
import 'ui/t.dart';
import 'ui/theme.dart';

class AppUpdate extends ChangeNotifier {
  AppUpdate._();
  static final I = AppUpdate._();

  String version = '';
  String build = '';
  DateTime? expires; // iPhone (AltStore): iOS stops opening the app after this moment until it is renewed
  String? latestVersion, latestBuild, androidUrl;
  DateTime? _checked;

  /// "0.9.3 (42)"
  String get label => version.isEmpty ? '' : (build.isEmpty ? version : '$version ($build)');

  /// Whole days left before the app must be renewed (iPhone only).
  int? get daysLeft {
    final e = expires;
    if (e == null) return null;
    return e.difference(DateTime.now()).inHours ~/ 24;
  }

  bool get needsRenewal => (daysLeft ?? 99) <= 3;

  bool get updateAvailable {
    if (latestVersion == null || version.isEmpty) return false;
    if (Platform.isIOS) {
      final lb = int.tryParse(latestBuild ?? ''), b = int.tryParse(build);
      if (lb != null && b != null) return lb > b;
    }
    return _compare(latestVersion!, version, build) > 0;
  }

  /// Compares "0.9.3" / "0.9.3+42" against this app's version and build.
  static int _compare(String latest, String version, String build) {
    List<int> parts(String v) => v.split(RegExp(r'[.+ ()]')).where((x) => x.isNotEmpty).map((x) => int.tryParse(x) ?? 0).toList();
    final a = parts(latest), b = parts(version);
    if (latest.contains('+') || latest.contains('(')) b.add(int.tryParse(build) ?? 0);
    for (var i = 0; i < a.length || i < b.length; i++) {
      final x = i < a.length ? a[i] : 0, y = i < b.length ? b[i] : 0;
      if (x != y) return x > y ? 1 : -1;
    }
    return 0;
  }

  /// Reads the app's own details once, then asks the server for the latest version (at most every 30 minutes).
  Future<void> check({bool force = false}) async {
    if (version.isEmpty) {
      final i = await FtVision.appInfo();
      version = '${i['version'] ?? ''}';
      build = '${i['build'] ?? ''}';
      expires = DateTime.tryParse('${i['expires'] ?? ''}')?.toLocal();
      notifyListeners();
    }
    if (!force && _checked != null && DateTime.now().difference(_checked!).inMinutes < 30) return;
    try {
      final r = await Api.get('/api/app/latest');
      if (r is Map) {
        final p = r[Platform.isIOS ? 'iphone' : 'android'];
        if (p is Map) {
          latestVersion = p['version'] as String?;
          latestBuild = p['build'] as String?;
          androidUrl = p['url'] as String?;
        }
        _checked = DateTime.now();
        notifyListeners();
      }
    } catch (_) {}
  }

  static Future<void> openAltStore() async {
    for (final s in ['altstore-classic://', 'altstore://']) {
      try {
        if (await launchUrl(Uri.parse(s), mode: LaunchMode.externalApplication)) return;
      } catch (_) {}
    }
  }
}

/// Shown at the top of the home screen when the app needs renewing (iPhone) or a new version is available.
class UpdateBanner extends StatelessWidget {
  const UpdateBanner({super.key});

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: AppUpdate.I,
      builder: (context, _) {
        final u = AppUpdate.I;
        final items = <Widget>[];
        if (Platform.isIOS && u.needsRenewal) {
          final d = u.daysLeft ?? 0;
          items.add(_box(
            color: Brand.warn,
            icon: Icons.autorenew,
            title: d <= 0 ? tr('Tarahum Logistics must be renewed today') : '${tr('Tarahum Logistics must be renewed in')} $d ${tr(d == 1 ? 'day' : 'days')}',
            text: 'Open AltStore and tap Refresh All, or connect to the office Wi-Fi. If it is not renewed, the app will not open until it is.',
            button: 'Open AltStore',
            onTap: AppUpdate.openAltStore,
          ));
        }
        if (u.updateAvailable) {
          items.add(_box(
            color: Brand.primary,
            icon: Icons.system_update,
            title: '${tr('New version available')}: ${u.latestVersion}${Platform.isIOS && u.latestBuild != null ? ' (${u.latestBuild})' : ''}',
            text: Platform.isIOS ? 'Open AltStore → My Apps and tap Update next to Tarahum Logistics. Your trips and sign-in are kept.' : 'Download and install the update. Your trips and sign-in are kept.',
            button: Platform.isIOS ? 'Open AltStore' : 'Download update',
            onTap: Platform.isIOS
                ? AppUpdate.openAltStore
                : () async {
                    final url = u.androidUrl ?? '${Api.baseUrl ?? ''}/app/android';
                    await launchUrl(Uri.parse(url), mode: LaunchMode.externalApplication);
                  },
          ));
        }
        if (items.isEmpty) return const SizedBox.shrink();
        return Padding(padding: const EdgeInsets.only(bottom: 14), child: Column(children: items));
      },
    );
  }

  Widget _box({required Color color, required IconData icon, required String title, required String text, required String button, required VoidCallback onTap}) {
    return Container(
      margin: const EdgeInsets.only(bottom: 8),
      padding: const EdgeInsets.all(14),
      decoration: BoxDecoration(color: color.withOpacity(.08), borderRadius: BorderRadius.circular(16), border: Border.all(color: color.withOpacity(.35))),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          Icon(icon, color: color),
          const SizedBox(width: 10),
          Expanded(child: Text(title, style: TextStyle(fontWeight: FontWeight.w800, color: color, fontSize: 15))),
        ]),
        const SizedBox(height: 6),
        Text(text, style: const TextStyle(color: Brand.ink2, fontSize: 13)),
        const SizedBox(height: 8),
        Align(
          alignment: AlignmentDirectional.centerEnd,
          child: FilledButton.tonal(onPressed: onTap, child: Text(button)),
        ),
      ]),
    );
  }
}
