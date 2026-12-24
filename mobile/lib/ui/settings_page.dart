import '../fleet_service.dart';
import 'dart:io';
import 'package:intl/intl.dart' hide TextDirection;
import '../i18n.dart';
import '../app_update.dart';
import 'portal_page.dart';
import 'package:flutter/material.dart' hide Text;
import 't.dart';
import 'package:url_launcher/url_launcher.dart';
import '../api.dart';
import '../app_state.dart';
import '../db.dart';
import '../trip_service.dart';
import 'car_setup_page.dart';
import 'login_page.dart';
import 'onboarding_page.dart';
import 'theme.dart';
import 'places.dart';
import 'fuel_statement.dart';

class SettingsPage extends StatefulWidget {
  const SettingsPage({super.key});
  @override
  State<SettingsPage> createState() => _SettingsPageState();
}

class _SettingsPageState extends State<SettingsPage> {

  @override
  Widget build(BuildContext context) {
    final s = AppState.I;
    return Scaffold(
      appBar: AppBar(title: const Text('Settings')),
      body: ListView(padding: const EdgeInsets.all(16), children: [
        Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('${s.me?['fullName'] ?? ''}', style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700)),
          Text('${s.me?['employeeNo'] ?? ''} · ${s.organization}', style: const TextStyle(color: Brand.ink2)),
        ])),
        const SizedBox(height: 12),
        Panel(
          padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
          child: Row(children: [
            const Icon(Icons.translate, color: Brand.primary),
            const SizedBox(width: 12),
            const Expanded(child: Text('Language', style: TextStyle(fontWeight: FontWeight.w600))),
            const LangSwitch(),
          ]),
        ),
        const SizedBox(height: 12),
        for (final v in s.vehicles)
          Padding(padding: const EdgeInsets.only(bottom: 8), child: Panel(
            onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => CarSetupPage(existing: v))),
            child: Row(children: [
              const Icon(Icons.directions_car, color: Brand.primary), const SizedBox(width: 12),
              Expanded(child: Text('${v['make']} ${v['model']} · ${v['plateNumber']}\n${gradeNames[v['fuelGrade']] ?? ''} · tank ${v['tankCapacityLitres']} L',
                  style: const TextStyle(height: 1.4))),
              const Icon(Icons.chevron_right),
            ]),
          )),
        if (s.vehicles.isEmpty)
          OutlinedButton.icon(onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const CarSetupPage())),
              icon: const Icon(Icons.add), label: const Text('Set up my car')),
        const SizedBox(height: 12),
        const HomeLocationTile(),
        const SizedBox(height: 16),
        Panel(
          padding: const EdgeInsets.all(16),
          onTap: () async {
            final ok = await Api.findServer();
            if (context.mounted) {
              snack(context, ok ? 'Connected to ${Api.baseUrl!.replaceFirst('https://', '')}' : 'No connection: ${Api.lastError ?? 'unknown reason'}', error: !ok);
            }
          },
          child: Row(children: [
            Container(width: 40, height: 40, decoration: BoxDecoration(color: Brand.soft, borderRadius: BorderRadius.circular(12)),
                child: const Icon(Icons.cloud_done_outlined, color: Brand.primary)),
            const SizedBox(width: 12),
            const Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('Server', style: TextStyle(color: Brand.ink2, fontSize: 12)),
              Text('tarahumdrive.com', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
              Text('Tap to test the connection', style: TextStyle(color: Brand.ink2, fontSize: 12)),
            ])),
          ]),
        ),
        const SizedBox(height: 16),
        ListTile(contentPadding: EdgeInsets.zero, leading: const Icon(Icons.help_outline), title: const Text('Help'),   // v0.14.0
            subtitle: const Text('FAQs and Ask Tarahum AI'), trailing: const Icon(Icons.chevron_right),
            onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const HelpPage()))),
        ListTile(contentPadding: EdgeInsets.zero, leading: const Icon(Icons.tour_outlined), title: const Text('Show the app tour again'),
            onTap: () { Navigator.pop(context); Future.delayed(const Duration(milliseconds: 400), () { if (homeContext?.mounted == true) AppTour.start(homeContext!); }); }),
        ListTile(contentPadding: EdgeInsets.zero, leading: const Icon(Icons.description_outlined), title: const Text('My signed agreement'),
            subtitle: const Text('Opens the signed form'),
            onTap: () async {
              try {
                final mine = await Api.get('/api/onboarding/signatures/mine');
                if (mine is! List || mine.isEmpty) { if (context.mounted) snack(context, 'You have not signed the agreement yet.', error: true); return; }
                final r = await Api.post('/api/onboarding/signatures/${mine.first['id']}/link');
                final u = Api.baseUrl;
                if (u != null && r is Map) await launchUrl(Uri.parse('$u${r['path']}'), mode: LaunchMode.externalApplication);
              } catch (e) {
                if (context.mounted) snack(context, e.toString(), error: true);
              }
            }),
        ListTile(contentPadding: EdgeInsets.zero, leading: const Icon(Icons.open_in_browser), title: const Text('Open web portal'),
            subtitle: const Text('Requests, documents and reports in the browser'),
            onTap: () { if (Api.baseUrl != null) Navigator.push(context, MaterialPageRoute(builder: (_) => const PortalPage(route: 'me', title: 'Web portal'))); }),
        ListTile(contentPadding: EdgeInsets.zero, leading: const Icon(Icons.logout, color: Brand.bad), title: const Text('Sign out', style: TextStyle(color: Brand.bad)),
            onTap: () async {
              if (TripService.I.running) { snack(context, 'Stop the running trip first.', error: true); return; }
              // v0.13.31: a running fleet day is ended first (its route and stops would be lost)
              if (FleetService.I.running) { snack(context, 'End the fleet day first.', error: true); return; }
              final late = await LocalDb.get('fleet_late');
              final pending = await LocalDb.pendingCount() + (late is Map && late.isNotEmpty ? 1 : 0);
              if (!context.mounted) return;
              final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
                title: const Text('Sign out?'),
                content: Text(pending > 0 ? '$pending item(s) have not been sent yet and will be deleted from this phone.' : 'You can sign in again any time.'),
                actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
                  TextButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Sign out'))]));
              if (ok != true) return;
              await Api.logout();
              await LocalDb.clearAll();
              await FleetService.I.reset();
              if (context.mounted) Navigator.of(context).pushAndRemoveUntil(MaterialPageRoute(builder: (_) => const LoginPage()), (_) => false);
            }),
        if (Platform.isIOS && AppUpdate.I.expires != null)
          ListTile(contentPadding: EdgeInsets.zero, leading: Icon(Icons.autorenew, color: AppUpdate.I.needsRenewal ? Brand.warn : Brand.ok),
              title: Text('${tr('App works until')} ${DateFormat('d MMM yyyy, HH:mm').format(AppUpdate.I.expires!)}'),
              subtitle: const Text('Renewed automatically by AltStore on the office Wi-Fi, or tap to open AltStore'),
              onTap: AppUpdate.openAltStore),
        const SizedBox(height: 30),
        Text('Tarahum Logistics ${AppUpdate.I.label} · ${s.organization}\n$copyright\nDeveloped by $developer',
            textAlign: TextAlign.center, style: const TextStyle(color: Brand.ink2, fontSize: 12, height: 1.5)),
      ]),
    );
  }
}
