// The full management portal inside the app (managers, procurement, finance, admin, super user):
// same pages and permissions as tarahum-nexus.com/logistics, signed in automatically with the app's sign-in.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:convert';
import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart' hide Text;
import 'package:url_launcher/url_launcher.dart';
import 'package:webview_flutter/webview_flutter.dart';
import 'package:webview_flutter_wkwebview/webview_flutter_wkwebview.dart';
import 'package:webview_flutter_android/webview_flutter_android.dart';
import '../api.dart';
import '../i18n.dart';
import 't.dart';
import 'theme.dart';

/// Portal sections offered as shortcuts in the app.
const portalSections = <(String, String, IconData)>[
  ('overview', 'Overview', Icons.dashboard_outlined),
  ('trips', 'Trips', Icons.route_outlined),
  ('bills', 'Fuel bills', Icons.receipt_long_outlined),
  ('topups', 'Top-up requests', Icons.credit_card_outlined),
  ('reimbursements', 'Fuel reimbursements', Icons.request_quote_outlined),
  ('allowance', 'Vehicle allowance', Icons.payments_outlined),
  ('flags', 'Findings', Icons.warning_amber_outlined),
  ('reports', 'Reports', Icons.bar_chart_outlined),
  ('employees', 'Employees', Icons.people_outline),
  ('agreements', 'Agreements', Icons.description_outlined),
  ('vehicles', 'Cars', Icons.directions_car_outlined),
  ('cards', 'Fuel cards', Icons.credit_card),
  ('prices', 'Fuel prices', Icons.local_gas_station_outlined),
  ('settings', 'Settings', Icons.settings_outlined),
];

class PortalPage extends StatefulWidget {
  final String route;
  final String title;
  const PortalPage({super.key, this.route = 'overview', this.title = 'Management'});

  @override
  State<PortalPage> createState() => _PortalPageState();
}

class _PortalPageState extends State<PortalPage> {
  late final WebViewController _c;
  bool _signedIn = false;
  int _progress = 0;
  String? _error;

  String get _base => Api.baseUrl ?? '';

  @override
  void initState() {
    super.initState();
    // v0.17.26: the microphone works inside the portal (the mic on every text box)
    late final PlatformWebViewControllerCreationParams params;
    if (WebViewPlatform.instance is WebKitWebViewPlatform) {
      params = WebKitWebViewControllerCreationParams(allowsInlineMediaPlayback: true, mediaTypesRequiringUserAction: const <PlaybackMediaTypes>{});
    } else {
      params = const PlatformWebViewControllerCreationParams();
    }
    _c = WebViewController.fromPlatformCreationParams(params, onPermissionRequest: (r) => r.grant())
      ..setJavaScriptMode(JavaScriptMode.unrestricted)
      ..setBackgroundColor(const Color(0xFFF3F5FA))
      ..setNavigationDelegate(NavigationDelegate(
        onProgress: (p) { if (mounted) setState(() => _progress = p); },
        onPageFinished: (_) => _signIn(),
        onWebResourceError: (e) {
          if (e.isForMainFrame ?? true) { if (mounted) setState(() => _error = e.description); }
        },
        onNavigationRequest: (r) {
          final u = r.url;
          if (u.startsWith(_base) || u.startsWith('about:') || u.startsWith('blob:') || u.startsWith('data:')) return NavigationDecision.navigate;
          launchUrl(Uri.parse(u), mode: LaunchMode.externalApplication);   // other sites, maps, files open outside
          return NavigationDecision.prevent;
        },
      ));
    final p = _c.platform;
    if (p is AndroidWebViewController) {
      // file inputs (imports, uploads) on Android
      p.setOnShowFileSelector((params) async {
        final r = await FilePicker.platform.pickFiles(allowMultiple: params.mode == FileSelectorMode.openMultiple);
        return r?.files.where((f) => f.path != null).map((f) => Uri.file(f.path!).toString()).toList() ?? <String>[];
      });
    }
    _c.loadRequest(Uri.parse('$_base/logistics/#/login'));
  }

  /// v0.17.24: the supervisors' tabs reuse one portal page and only change the section (no new sign-in)
  @override
  void didUpdateWidget(PortalPage old) {
    super.didUpdateWidget(old);
    if (old.route != widget.route && _signedIn) _c.runJavaScript("location.hash = '#/${widget.route}';").catchError((_) {});
  }

  /// Hands the app's sign-in and language to the portal once, then opens the section.
  Future<void> _signIn() async {
    if (_signedIn) return;
    _signedIn = true;
    final t = Api.tokens;
    final js = '''
      try {
        localStorage.setItem('ft_remember', '1');
        localStorage.setItem('ft_access', ${jsonEncode(t.$1 ?? '')});
        localStorage.setItem('ft_refresh', ${jsonEncode(t.$2 ?? '')});
        localStorage.setItem('ft_lang', ${jsonEncode(AppLang.code.value)});
        localStorage.setItem('ft_card_later', '1');
        localStorage.removeItem('ft_me');
        sessionStorage.setItem('ft_card_later', '1');
      } catch (e) {}
      location.replace('/logistics/#/${widget.route}');
      location.reload();
    ''';
    try {
      await _c.runJavaScript(js);
    } catch (_) {}
  }

  @override
  Widget build(BuildContext context) {
    return PopScope(
      canPop: false,
      onPopInvokedWithResult: (didPop, _) async {
        if (didPop) return;
        if (await _c.canGoBack()) {
          await _c.goBack();
        } else if (context.mounted) {
          Navigator.of(context).pop();
        }
      },
      child: Scaffold(
        appBar: AppBar(
          title: Text(widget.title),
          actions: [
            IconButton(tooltip: tr('Reload'), icon: const Icon(Icons.refresh), onPressed: () { setState(() => _error = null); _c.reload(); }),
            IconButton(
              tooltip: tr('Open in browser'),
              icon: const Icon(Icons.open_in_browser),
              onPressed: () async {
                final u = await _c.currentUrl();
                await launchUrl(Uri.parse(u ?? _base), mode: LaunchMode.externalApplication);
              },
            ),
          ],
          bottom: _progress < 100
              ? PreferredSize(preferredSize: const Size.fromHeight(2), child: LinearProgressIndicator(value: _progress / 100, minHeight: 2))
              : null,
        ),
        body: _base.isEmpty || _error != null
            ? Center(
                child: Padding(
                  padding: const EdgeInsets.all(24),
                  child: Column(mainAxisSize: MainAxisSize.min, children: [
                    const Icon(Icons.cloud_off, size: 48, color: Brand.ink2),
                    const SizedBox(height: 12),
                    const Text('The portal could not be opened. Check the internet connection and try again.', textAlign: TextAlign.center),
                    const SizedBox(height: 12),
                    FilledButton(onPressed: () { setState(() => _error = null); _signedIn = false; _c.loadRequest(Uri.parse('$_base/logistics/#/login')); }, child: const Text('Try again')),
                  ]),
                ),
              )
            : SafeArea(top: false, child: WebViewWidget(controller: _c)),
      ),
    );
  }
}

/// Grid of portal sections shown in the app for office roles and the super user.
class ManagementPage extends StatelessWidget {
  const ManagementPage({super.key});

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: const Text('Management')),
      body: GridView.count(
        padding: const EdgeInsets.all(16),
        crossAxisCount: 3,
        mainAxisSpacing: 12,
        crossAxisSpacing: 12,
        childAspectRatio: .95,
        children: [
          for (final (route, label, icon) in portalSections)
            Panel(
              padding: const EdgeInsets.all(10),
              onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => PortalPage(route: route, title: label))),
              child: Column(mainAxisAlignment: MainAxisAlignment.center, children: [
                Icon(icon, color: Brand.primary, size: 28),
                const SizedBox(height: 8),
                Text(label, textAlign: TextAlign.center, maxLines: 2, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 13)),
              ]),
            ),
        ],
      ),
    );
  }
}

