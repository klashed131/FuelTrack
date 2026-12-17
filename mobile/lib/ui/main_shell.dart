// v0.11 redesign: bottom tabs (Home · Trips · Allowance · Top-ups · More), so trips are one tap away.
// (c) 2026 Faraz Moula. All rights reserved.
import 'package:flutter/material.dart' hide Text;
import '../app_state.dart';
import '../fleet_service.dart';
import '../i18n.dart';
import 'allowance_page.dart';
import 'approvals_page.dart';
import 'home_page.dart';
import 'missed_trip_page.dart';
import 'my_trips_page.dart';
import 'notifications_page.dart';
import 'portal_page.dart';
import 'receipt_page.dart';
import 'reimbursement_page.dart';
import 'requests_page.dart';
import 'settings_page.dart';
import 't.dart';
import 'team_page.dart';
import 'theme.dart';

class MainShell extends StatefulWidget {
  const MainShell({super.key});
  @override
  State<MainShell> createState() => _MainShellState();
}

class _MainShellState extends State<MainShell> {
  int _tab = 0;
  int _visit = 0;   // other tabs reload each time they are opened

  @override
  Widget build(BuildContext context) {
    Widget other() => switch (_tab) {
          1 => MyTripsPage(key: ValueKey('trips$_visit')),
          2 => AllowancePage(key: ValueKey('allow$_visit')),
          3 => RequestsPage(key: ValueKey('topups$_visit')),
          _ => MorePage(key: ValueKey('more$_visit')),
        };
    return Scaffold(
      body: Stack(children: [
        Offstage(offstage: _tab != 0, child: TickerMode(enabled: _tab == 0, child: const HomePage())),
        if (_tab != 0) other(),
      ]),
      bottomNavigationBar: NavigationBar(
        selectedIndex: _tab,
        height: 68,
        onDestinationSelected: (i) => setState(() { _tab = i; _visit++; }),
        destinations: [
          NavigationDestination(icon: const Icon(Icons.home_outlined), selectedIcon: const Icon(Icons.home), label: tr('Home')),
          NavigationDestination(icon: const Icon(Icons.route_outlined), selectedIcon: const Icon(Icons.route), label: tr('Trips')),
          NavigationDestination(icon: const Icon(Icons.payments_outlined), selectedIcon: const Icon(Icons.payments), label: tr('Allowance')),
          NavigationDestination(icon: const Icon(Icons.local_gas_station_outlined), selectedIcon: const Icon(Icons.local_gas_station), label: tr('Top-ups')),
          NavigationDestination(icon: const Icon(Icons.more_horiz), label: tr('More')),
        ],
      ),
    );
  }
}

/// "More": everything that is not a tab.
class MorePage extends StatelessWidget {
  const MorePage({super.key});

  @override
  Widget build(BuildContext context) {
    final office = isOfficeRole(AppState.I.me?['role'] as String?);
    Widget item(IconData icon, String title, String sub, Widget page) => Padding(
          padding: const EdgeInsets.only(bottom: 10),
          child: Panel(
            padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 14),
            onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => page)),
            child: Row(children: [
              Icon(icon, color: Brand.primary),
              const SizedBox(width: 12),
              Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(title, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                Text(sub, style: const TextStyle(color: Brand.ink2, fontSize: 13)),
              ])),
              const Icon(Icons.chevron_right),
            ]),
          ),
        );
    return Scaffold(
      appBar: AppBar(title: const BrandTitle('More')),
      body: ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: [
        item(Icons.receipt_long, 'Fuel bill', 'Photo of a fuel receipt', const ReceiptPage()),
        item(Icons.request_quote_outlined, 'Fuel reimbursement', 'Fuel you paid yourself', const ReimbursementPage()),
        item(Icons.edit_calendar_outlined, 'Forgot to record a trip?', 'Add it later for approval', const MissedTripPage()),
        item(Icons.notifications_outlined, 'Notifications', 'Updates, approvals and alerts', const NotificationsPage()),
        if (office) ...[
          item(Icons.fact_check_outlined, 'Approvals', 'Top-up requests waiting for you', const ApprovalsPage()),
          item(Icons.groups_outlined, 'My team', 'Card balances, fuel used, locations and trips', const TeamPage()),
          item(Icons.admin_panel_settings_outlined, 'Management', 'Everything in the portal: employees, cars, cards, findings, reports, settings', const ManagementPage()),
        ],
        if (FleetService.I.office && !office)
          item(Icons.local_shipping_outlined, 'Fleet', 'Live vehicles, donors and daily logs', const PortalPage(route: 'fleet', title: 'Fleet')),
        item(Icons.settings_outlined, 'Settings', 'Language, home location, password, app version', const SettingsPage()),
      ]),
    );
  }
}
