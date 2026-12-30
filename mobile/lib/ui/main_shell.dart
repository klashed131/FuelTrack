// v0.11 redesign: bottom tabs (Home · Trips · Allowance · Top-ups · More), so trips are one tap away.
// (c) 2026 Faraz Moula. All rights reserved.
import 'package:flutter/material.dart' hide Text;
import '../app_state.dart';
import '../fleet_service.dart';
import '../i18n.dart';
import 'allowance_page.dart';
import 'ask_ai_page.dart';
import 'approvals_page.dart';
import 'dart:async';
import 'fleet_pages.dart';
import 'fleet_today.dart';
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
import 'onboarding_page.dart';
import 'my_performance_page.dart';
import 'fuel_statement.dart' show AskAiPage;

class MainShell extends StatefulWidget {
  const MainShell({super.key});
  @override
  State<MainShell> createState() => _MainShellState();
}

class _MainShellState extends State<MainShell> {
  int _tab = 0;
  int _visit = 0;   // other tabs reload each time they are opened

  /// Fleet drivers and helpers (not office staff) get only the fleet screens (agreed 20 Dec 2026).
  static bool fleetOnly() {
    final me = AppState.I.me;
    final fr = me?['fleetRole'] as String? ?? FleetService.I.role;
    return (fr == 'Driver' || fr == 'Helper') && !isOfficeRole(me?['role'] as String?);
  }

  /// v0.17.24: fleet supervisors (not office managers) get the fleet services first.
  static bool supervisor() {
    final me = AppState.I.me;
    final fr = me?['fleetRole'] as String? ?? FleetService.I.role;
    return fr == 'Supervisor' && !isOfficeRole(me?['role'] as String?);
  }

  @override
  Widget build(BuildContext context) {
    if (fleetOnly()) return const FleetShell();
    if (supervisor()) return const SupervisorShell();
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
        TarahumAiCorner(page: const ['home', 'trips', 'allowance', 'topups', 'me'][_tab.clamp(0, 4)]),   // v0.17.17: same corner as the portal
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
        item(Icons.auto_awesome, 'Tarahum AI', 'Ask anything: your work, the app, Tarahum', const AskAiPage()),   // v0.16
        item(Icons.emoji_events_outlined, 'My performance', 'Your score, tips and Top of the month', const MyPerformancePage()),
        if (AppState.I.me?['hasJobRoles'] == true)   // v0.17.32: display, reception, assisting staff and donor calls
          item(Icons.task_alt, 'My daily work', 'What you did today - or just tell Tarahum AI', const PortalPage(route: 'work', title: 'My daily work')),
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
        // v0.17.3: the supervisors' to-do list (documents, oil change, ENOC statement, fines, planning tomorrow)
        if (office || FleetService.I.office)
          item(Icons.checklist_rtl_outlined, 'To-do', 'Renewals, oil change, ENOC statement, fines, planning', const PortalPage(route: 'todo', title: 'To-do')),
        // v0.16.1: vehicle care (bills, inspections, weekly checklist) for office staff and vehicle inspectors
        if (office || FleetService.I.office || AppState.I.me?['isVehicleInspector'] == true)
          item(Icons.build_circle_outlined, 'Vehicle care', 'Bills, costs, weekly inspections and checklist', const PortalPage(route: 'care', title: 'Vehicle care')),
        if (FleetService.I.role == 'Driver')
          item(Icons.gavel_outlined, 'My road fines', 'Fines the office put on your record', const MyFinesPage()),
        item(Icons.settings_outlined, 'Settings', 'Language, home location, password, app version', const SettingsPage()),
      ]),
    );
  }
}


/// The app for fleet drivers and helpers: today, schedule, my days (reports and same-day corrections), more.
class FleetShell extends StatefulWidget {
  const FleetShell({super.key});
  @override
  State<FleetShell> createState() => _FleetShellState();
}

class _FleetShellState extends State<FleetShell> {
  int _tab = 0;
  int _visit = 0;
  Timer? _alerts;

  @override
  void initState() {
    super.initState();
    // new assignments from the office: phone alert while the app is active, on any tab
    _alerts = Timer.periodic(const Duration(seconds: 90), (_) { if (WidgetsBinding.instance.lifecycleState == AppLifecycleState.resumed) FleetAlerts.check().catchError((_) => <Map<String, dynamic>>[]); });
    // v0.17.21: drivers and helpers sign the agreement too (the fleet screens never asked them)
    WidgetsBinding.instance.addPostFrameCallback((_) async {
      await Future.delayed(const Duration(milliseconds: 600));
      if (mounted) await Onboarding.ensure(context, showTour: false, agreementOnly: true);
    });
  }

  @override
  void dispose() {
    _alerts?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final page = switch (_tab) {
      0 => FleetTodayPage(key: ValueKey('today$_visit')),
      1 => FleetSchedulePage(key: ValueKey('sched$_visit')),
      2 => FleetMyDaysPage(key: ValueKey('days$_visit')),
      _ => Scaffold(
          appBar: AppBar(title: const BrandTitle('More')),
          body: ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: [
            for (final (icon, title, sub, Widget p) in <(IconData, String, String, Widget)>[
              (Icons.auto_awesome, 'Tarahum AI', 'Ask anything: your work, the app, Tarahum', const AskAiPage()),   // v0.16
              (Icons.emoji_events_outlined, 'My performance', 'Your score, tips and Top of the month', const MyPerformancePage()),
              if (AppState.I.me?['hasJobRoles'] == true)
                (Icons.task_alt, 'My daily work', 'What you did today - or just tell Tarahum AI', const PortalPage(route: 'work', title: 'My daily work')),
              if (AppState.I.me?['isVehicleInspector'] == true)
                (Icons.build_circle_outlined, 'Vehicle care', 'Weekly inspections and checklist', const PortalPage(route: 'care', title: 'Vehicle care')),
              (Icons.notifications_outlined, 'Notifications', 'Updates and alerts', const NotificationsPage()),
              (Icons.settings_outlined, 'Settings', 'Language, password, app version', const SettingsPage()),
            ])
              Padding(
                padding: const EdgeInsets.only(bottom: 10),
                child: Panel(
                  padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 14),
                  onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => p)),
                  child: Row(children: [
                    Icon(icon, color: Brand.primary), const SizedBox(width: 12),
                    Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      Text(title, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                      Text(sub, style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                    ])),
                    const Icon(Icons.chevron_right),
                  ]),
                ),
              ),
          ]),
        ),
    };
    return Scaffold(
      body: Stack(children: [page, TarahumAiCorner(page: const ['fleet', 'fleet?t=schedule', 'fleet?t=drivers', 'me'][_tab.clamp(0, 3)])]),   // v0.17.17
      bottomNavigationBar: NavigationBar(
        selectedIndex: _tab,
        height: 68,
        onDestinationSelected: (i) => setState(() { _tab = i; _visit++; }),
        destinations: [
          NavigationDestination(icon: const Icon(Icons.local_shipping_outlined), selectedIcon: const Icon(Icons.local_shipping), label: tr('Today')),
          NavigationDestination(icon: const Icon(Icons.calendar_month_outlined), selectedIcon: const Icon(Icons.calendar_month), label: tr('Schedule')),
          NavigationDestination(icon: const Icon(Icons.description_outlined), selectedIcon: const Icon(Icons.description), label: tr('My days')),
          NavigationDestination(icon: const Icon(Icons.more_horiz), label: tr('More')),
        ],
      ),
    );
  }
}


/// v0.17.24 (agreed with Faraz Moula, 28 Dec 2026): the app for fleet supervisors - all the fleet services
/// (Dashboard, To-do, Today, Donors, and the rest under More). Start trip and My fuel are under More only for
/// supervisors who drive their own car for work.
class SupervisorShell extends StatefulWidget {
  const SupervisorShell({super.key});
  @override
  State<SupervisorShell> createState() => _SupervisorShellState();
}

class _SupervisorShellState extends State<SupervisorShell> {
  int _tab = 0;
  static const _tabs = [
    ('fleet?t=dashboard', 'Dashboard', Icons.space_dashboard_outlined, Icons.space_dashboard),
    ('fleet?t=todo', 'To-do', Icons.checklist_rtl_outlined, Icons.checklist_rtl),
    ('fleet?t=today', 'Today', Icons.today_outlined, Icons.today),
    ('fleet?t=schedule', 'Donors', Icons.volunteer_activism_outlined, Icons.volunteer_activism),
  ];

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addPostFrameCallback((_) async {
      await Future.delayed(const Duration(milliseconds: 600));
      if (mounted) await Onboarding.ensure(context, showTour: false, agreementOnly: true);
    });
  }

  Widget _more(BuildContext context) {
    final car = AppState.I.me?['isDriver'] == true;
    Widget item(IconData icon, String title, String sub, Widget page) => Padding(
          padding: const EdgeInsets.only(bottom: 10),
          child: Panel(
            padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 14),
            onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => page)),
            child: Row(children: [
              Icon(icon, color: Brand.primary), const SizedBox(width: 12),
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
        const SectionTitle('Fleet'),
        item(Icons.badge_outlined, 'Drivers', 'Drivers, helpers and their days', const PortalPage(route: 'fleet?t=drivers', title: 'Drivers')),
        item(Icons.warehouse_outlined, 'Warehouse', 'Items received from the vans', const PortalPage(route: 'fleet?t=warehouse', title: 'Warehouse')),
        item(Icons.bar_chart_outlined, 'Reports', 'Day reports, collections, rejected items', const PortalPage(route: 'fleet?t=reports', title: 'Reports')),
        item(Icons.local_shipping_outlined, 'Vehicles & costs', 'Vans, cars, fines and running costs', const PortalPage(route: 'fleet?t=vehicles', title: 'Vehicles & costs')),
        item(Icons.build_circle_outlined, 'Vehicle care', 'Bills, inspections and weekly checklist', const PortalPage(route: 'care', title: 'Vehicle care')),
        if (car) ...[
          const SizedBox(height: 8),
          const SectionTitle('My car'),
          item(Icons.play_circle_outline, 'Start a trip · My fuel', 'Your own trips and fuel', const _MyCarPage()),
          item(Icons.route_outlined, 'My trips', 'Trips you recorded', const MyTripsPage()),
          item(Icons.local_gas_station_outlined, 'Top-ups', 'Fuel card top-up requests', const RequestsPage()),
          item(Icons.receipt_long, 'Fuel bill', 'Photo of a fuel receipt', const ReceiptPage()),
        ],
        const SizedBox(height: 8),
        const SectionTitle('Me'),
        item(Icons.auto_awesome, 'Tarahum AI', 'Ask anything, or start a live call', const AskAiPage()),
        item(Icons.emoji_events_outlined, 'My performance', 'Your score, tips and Top of the month', const MyPerformancePage()),
        if (AppState.I.me?['hasJobRoles'] == true)
          item(Icons.task_alt, 'My daily work', 'What you did today - or just tell Tarahum AI', const PortalPage(route: 'work', title: 'My daily work')),
        item(Icons.notifications_outlined, 'Notifications', 'Updates, approvals and alerts', const NotificationsPage()),
        item(Icons.settings_outlined, 'Settings', 'Language, password, app version', const SettingsPage()),
      ]),
    );
  }

  @override
  Widget build(BuildContext context) {
    final onPortal = _tab < _tabs.length;
    return Scaffold(
      body: Stack(children: [
        // one portal page for the four fleet tabs: switching only changes the section
        Offstage(offstage: !onPortal, child: PortalPage(route: _tabs[onPortal ? _tab : 0].$1, title: _tabs[onPortal ? _tab : 0].$2)),
        if (!onPortal) _more(context),
        if (!onPortal) const TarahumAiCorner(page: 'me'),   // the portal tabs have the portal's own Tarahum AI
      ]),
      bottomNavigationBar: NavigationBar(
        selectedIndex: _tab,
        height: 68,
        onDestinationSelected: (i) => setState(() => _tab = i),
        destinations: [
          for (final t in _tabs) NavigationDestination(icon: Icon(t.$3), selectedIcon: Icon(t.$4), label: tr(t.$2)),
          NavigationDestination(icon: const Icon(Icons.more_horiz), label: tr('More')),
        ],
      ),
    );
  }
}

/// The personal-car home (Start trip, My fuel) for a supervisor who drives his own car.
class _MyCarPage extends StatelessWidget {
  const _MyCarPage();
  @override
  Widget build(BuildContext context) => const HomePage();
}
