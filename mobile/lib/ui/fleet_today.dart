// v0.13.4 "Today" for fleet drivers and helpers (agreed 20 Dec 2026): the working-day card, the next donor (call / navigate),
// a live mini map, the day so far, what needs attention, today's donors before the start, tomorrow, and new assignments.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'package:flutter/material.dart' hide Text;
import 'package:intl/intl.dart' hide TextDirection;
import 'package:geolocator/geolocator.dart';
import 'package:url_launcher/url_launcher.dart';
import '../api.dart';
import '../db.dart';
import '../fleet_service.dart';
import '../i18n.dart';
import '../trip_service.dart';
import 'fleet_items_page.dart';
import 'fleet_map.dart';
import 'nav_map_page.dart';
import 'fleet_pages.dart';
import 'notifications_page.dart';
import 't.dart';
import 'theme.dart';

String _ymd(DateTime d) => DateFormat('yyyy-MM-dd').format(d);
String _mins(num? m) {
  if (m == null) return '—';
  final v = m.round();
  return v >= 60 ? '${v ~/ 60}h ${(v % 60).toString().padLeft(2, '0')}m' : '$v min';
}

class FleetTodayPage extends StatefulWidget {
  const FleetTodayPage({super.key});
  @override
  State<FleetTodayPage> createState() => _FleetTodayPageState();
}

class _FleetTodayPageState extends State<FleetTodayPage> {
  // v0.13.30: the last loaded picture is kept while the app runs, so coming back to Today shows it at once (map, numbers)
  // and it is refreshed in the background - it no longer stays empty until a manual refresh
  static Map<String, dynamic>? _keptDay;
  static List<Map<String, dynamic>> _keptToday = [], _keptTomorrow = [], _keptNews = [];
  static int _keptEpoch = FleetService.epoch;
  // v0.13.31: what was kept belongs to the person signed in before - dropped after a sign-out
  static void _checkEpoch() {
    if (_keptEpoch == FleetService.epoch) return;
    _keptEpoch = FleetService.epoch; _keptDay = null; _keptToday = []; _keptTomorrow = []; _keptNews = [];
  }
  final bool _fresh = (() { _checkEpoch(); return true; })();
  Map<String, dynamic>? _day = _keptDay;                 // running day with route and stops
  List<Map<String, dynamic>> _today = _keptToday;        // today's donors (before the day starts)
  List<Map<String, dynamic>> _tomorrow = _keptTomorrow;
  List<Map<String, dynamic>> _news = _keptNews;          // new assignments not read yet
  Timer? _t;

  @override
  void initState() {
    super.initState();
    FleetService.I.addListener(_changed);
    _load();
    _t = Timer.periodic(const Duration(seconds: 60), (_) { if (WidgetsBinding.instance.lifecycleState == AppLifecycleState.resumed) _load(); });   // v0.13.31: every minute, only when on screen
  }

  @override
  void dispose() {
    _t?.cancel();
    FleetService.I.removeListener(_changed);
    super.dispose();
  }

  void _changed() { if (mounted) setState(() {}); }

  Future<void> _load() async {
    final f = FleetService.I;
    // everything is asked for at the same time; one failing part no longer blanks the others
    final now = DateTime.now();
    List<Map<String, dynamic>> jobsOf(dynamic r) => ((r?['jobs'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e)).toList();
    final a = Api.get('/api/fleet/schedule?date=${_ymd(now)}').then<dynamic>((v) => v).catchError((_) => null);
    final b = Api.get('/api/fleet/schedule?date=${_ymd(now.add(const Duration(days: 1)))}').then<dynamic>((v) => v).catchError((_) => null);
    final n = FleetAlerts.check().then<List<Map<String, dynamic>>?>((v) => v).catchError((_) => null);
    try { await f.refresh(); } catch (_) {}
    final id = f.day?['id'];
    Map<String, dynamic>? d;
    if (id != null) {
      try { d = Map<String, dynamic>.from(await Api.get('/api/fleet/days/$id') as Map); } catch (_) { d = _day?['id'] == id ? _day : null; }
    }
    final ra = await a, rb = await b, rn = await n;
    if (!mounted) return;
    setState(() {
      _day = _keptDay = d;
      if (ra != null) _today = _keptToday = jobsOf(ra);
      if (rb != null) _tomorrow = _keptTomorrow = jobsOf(rb);
      if (rn != null) _news = _keptNews = rn;
    });
  }

  Future<void> _call(Map j) async {
    final phone = '${j['donorPhone'] ?? ''}'.replaceAll(' ', '');
    if (phone.isEmpty) return;
    unawaited(FleetService.I.logCall(j['id'] as String));
    await launchUrl(Uri.parse('tel:$phone'));
  }

  Future<void> _navigate(Map j) => openNavigation(context, j);   // v0.14.4: TomTom map in the app

  Future<void> _openDay() async {
    await Navigator.push(context, MaterialPageRoute(builder: (_) => const FleetDayPage()));
    _load();
  }

  @override
  Widget build(BuildContext context) {
    final f = FleetService.I;
    final d = _day;
    final running = f.running && d != null;
    final jobs = d == null ? const <Map<String, dynamic>>[] : (d['jobs'] as List).map((e) => Map<String, dynamic>.from(e)).toList();
    final next = running ? jobs.where((j) => j['id'] == ((d['live'] as Map?)?['next']?['id'] ?? (d['current'] as Map?)?['id'])).firstOrNullX : null;
    final attention = running ? (d['attention'] as List? ?? const []).map((e) => Map<String, dynamic>.from(e)).toList() : const <Map<String, dynamic>>[];
    return Scaffold(
      appBar: AppBar(title: const BrandTitle('Today'), actions: [
        IconButton(onPressed: () async { await Navigator.push(context, MaterialPageRoute(builder: (_) => const NotificationsPage())); _load(); },
            icon: Badge(isLabelVisible: _news.isNotEmpty, label: Text('${_news.length}'), child: const Icon(Icons.notifications_outlined))),
      ]),
      body: RefreshIndicator(
        onRefresh: _load,
        child: ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: [
          // v0.13.52: working-hours notice (fleet drivers on days with donors)
          if (f.dutyToday)
            Padding(
              padding: const EdgeInsets.only(bottom: 10),
              child: Container(
                padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 10),
                decoration: BoxDecoration(color: const Color(0xFFF1F5F9), borderRadius: BorderRadius.circular(12)),
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Row(children: [
                    const Icon(Icons.my_location, size: 16, color: Brand.ink2), const SizedBox(width: 8),
                    const Expanded(child: Text('Your location is recorded today 07:00–16:00 (work days with donors), and while your collection day runs.',
                        style: TextStyle(fontSize: 12.5, color: Brand.ink2))),
                  ]),
                  if (f.locationPermission == 'WhenInUse' || f.locationPermission == 'Denied') ...[
                    const SizedBox(height: 6),
                    const Text('Set Location to "Always" for Tarahum Logistics, so recording carries on when the app is closed.',
                        style: TextStyle(fontSize: 12.5, color: Brand.warn, fontWeight: FontWeight.w600)),
                    TextButton.icon(onPressed: () => Geolocator.openAppSettings(), icon: const Icon(Icons.settings_outlined, size: 18), label: const Text('Open settings')),
                  ],
                ]),
              ),
            ),
          // new assignments from the office
          // v0.13.44: notices stay in the bell only (they also showed here as cards, so the driver saw them twice)
          for (final n in _news.take(0))
            Padding(
              padding: const EdgeInsets.only(bottom: 10),
              child: Panel(
                padding: const EdgeInsets.all(12),
                child: Row(children: [
                  const Icon(Icons.campaign_outlined, color: Brand.primary),
                  const SizedBox(width: 10),
                  Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Text('${n['title']}', style: const TextStyle(fontWeight: FontWeight.w800)),
                    Text('${n['body']}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                  ])),
                  IconButton(onPressed: () async { await FleetAlerts.read(n['id'] as String); _load(); }, icon: const Icon(Icons.close, size: 18)),
                ]),
              ),
            ),
          const FleetHomeCard(),
          if (running) ...[
            // v0.14.4: going back to the office to unload
            if (d['unload'] is Map)
              Panel(
                padding: const EdgeInsets.all(14),
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Row(children: [
                    const Icon(Icons.warehouse_outlined, color: Brand.warn), const SizedBox(width: 8),
                    Expanded(child: Text(d['unload']['stage'] == 'Driving' ? tr('Going to the office to unload') : tr('Unloading at the office'),
                        style: const TextStyle(color: Brand.warn, fontWeight: FontWeight.w800))),
                  ]),
                  const SizedBox(height: 10),
                  Row(children: [
                    if (d['unload']['stage'] == 'Driving') ...[
                      Expanded(child: OutlinedButton.icon(
                          onPressed: () => openNavigation(context, {'lat': d['unload']['lat'], 'lng': d['unload']['lng']}, title: tr('Tarahum office')),
                          icon: const Icon(Icons.navigation_outlined), label: const Text('Navigate'))),
                      const SizedBox(width: 8),
                    ],
                    Expanded(child: FilledButton(onPressed: _openDay, child: const Text('Open'))),
                  ]),
                ]),
              ),
            // next donor
            if (next != null)
              Panel(
                padding: const EdgeInsets.all(14),
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Row(children: [
                    Text(tr('Next donor'), style: const TextStyle(color: Brand.ink2, fontWeight: FontWeight.w700, fontSize: 12.5)),
                    const Spacer(),
                    if ((d['live'] as Map?)?['next']?['etaMinutes'] != null)
                      Text('${tr('ETA')} ${(d['live'] as Map)['next']['etaMinutes']} min', style: const TextStyle(color: Brand.primary, fontWeight: FontWeight.w800)),
                  ]),
                  const SizedBox(height: 4),
                  Text('${next['donorName']}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
                  if ((next['address'] ?? '') != '') Text('${next['address']}', style: const TextStyle(color: Brand.ink2)),
                  if ((next['items'] ?? '') != '') Text('${next['items']}', style: const TextStyle(fontSize: 13)),
                  if (next['legPlannedKm'] != null)
                    Text('${km1(next['legPlannedKm'] as num?)} km · ~${_mins(next['legPlannedMinutes'] as num?)}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                  const SizedBox(height: 10),
                  Row(children: [
                    if ((next['donorPhone'] ?? '') != '') ...[
                      Expanded(child: OutlinedButton.icon(onPressed: () => _call(next), icon: const Icon(Icons.call), label: const Text('Call'))),
                      const SizedBox(width: 8),
                    ],
                    Expanded(child: OutlinedButton.icon(onPressed: () => _navigate(next), icon: const Icon(Icons.navigation_outlined), label: const Text('Navigate'))),
                    const SizedBox(width: 8),
                    Expanded(child: FilledButton(onPressed: _openDay, child: const Text('Open'))),
                  ]),
                ]),
              ),
            const SizedBox(height: 12),
            // live mini map
            FleetRouteMap(
              data: FleetRouteMap.fromDay(d),
              onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => FleetMapPage(data: FleetRouteMap.fromDay(d), title: tr('Today\'s route')))),
            ),
            const SizedBox(height: 12),
            // day so far
            Text(tr('Day so far'), style: const TextStyle(fontWeight: FontWeight.w800)),
            const SizedBox(height: 8),
            GridView.count(
              crossAxisCount: 2, shrinkWrap: true, physics: const NeverScrollableScrollPhysics(), mainAxisSpacing: 8, crossAxisSpacing: 8, childAspectRatio: 2.7,
              children: [
                FleetStat(Icons.route_outlined, '${km1(f.kmToday > 0 ? f.kmToday : d['gpsKm'] as num?)} km', tr('driven today')),
                FleetStat(Icons.schedule, _mins(d['totalMinutes'] as num?), '${tr('out since')} ${DateFormat.Hm().format(DateTime.parse('${d['startUtc']}${'${d['startUtc']}'.endsWith('Z') ? '' : 'Z'}').toLocal())}'),
                FleetStat(Icons.people_alt_outlined, '${d['jobsDone']} / ${d['jobsTotal']}', tr('donors done'), color: Brand.ok),
                FleetStat(Icons.inventory_2_outlined, '${d['itemsCollected'] ?? 0}', tr('items collected'), color: Brand.ok),
                FleetStat(Icons.hourglass_bottom, _mins(d['waitingMinutes'] as num?), tr('waiting for donors'), color: Brand.warn),
                FleetStat(Icons.payments_outlined, '${((d['valueLowAed'] as num?) ?? 0).toStringAsFixed(0)} AED', tr('estimated value'), color: Brand.gold),
              ],
            ),
            // needs attention
            if (attention.isNotEmpty) ...[
              const SizedBox(height: 12),
              Text(tr('Needs attention'), style: const TextStyle(fontWeight: FontWeight.w800, color: Brand.bad)),
              const SizedBox(height: 8),
              for (final a in attention)
                Padding(
                  padding: const EdgeInsets.only(bottom: 8),
                  child: Panel(
                    padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
                    onTap: () async {
                      final j = jobs.where((x) => x['id'] == a['jobId']).firstOrNullX;
                      if (j != null && (a['kind'] == 'items' || a['kind'] == 'untested')) {
                        await Navigator.push(context, MaterialPageRoute(builder: (_) => FleetItemsPage(job: j)));
                        _load();
                      } else {
                        await _openDay();
                      }
                    },
                    child: Row(children: [
                      Icon(switch (a['kind']) { 'waiting' => Icons.hourglass_top, 'untested' => Icons.power_off, 'nopin' => Icons.location_off_outlined, 'odometer' => Icons.speed, _ => Icons.checklist },
                          color: Brand.warn),
                      const SizedBox(width: 10),
                      Expanded(child: Text('${a['text']}')),
                      const Icon(Icons.chevron_right),
                    ]),
                  ),
                ),
            ],
          ] else if (_today.isNotEmpty) ...[
            Text('${tr('Today\'s donors')} (${_today.length})', style: const TextStyle(fontWeight: FontWeight.w800)),
            const SizedBox(height: 8),
            for (final e in _today.asMap().entries)
              Padding(
                padding: const EdgeInsets.only(bottom: 8),
                child: Panel(
                  padding: const EdgeInsets.all(12),
                  child: Row(children: [
                    CircleAvatar(radius: 14, backgroundColor: Brand.line, child: Text('${e.key + 1}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 12))),
                    const SizedBox(width: 10),
                    Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      Text('${e.value['donorName']}', style: const TextStyle(fontWeight: FontWeight.w700)),
                      if ((e.value['address'] ?? '') != '') Text('${e.value['address']}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                      if ((e.value['items'] ?? '') != '') Text('${e.value['items']}', style: const TextStyle(fontSize: 12.5)),
                    ])),
                  ]),
                ),
              ),
          ],
          // tomorrow
          const SizedBox(height: 12),
          Panel(
            padding: const EdgeInsets.all(14),
            onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const FleetSchedulePage())),
            child: Row(children: [
              const Icon(Icons.event_outlined, color: Brand.primary),
              const SizedBox(width: 10),
              Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(tr('Tomorrow'), style: const TextStyle(fontWeight: FontWeight.w800)),
                Text(_tomorrow.isEmpty ? tr('No donors planned yet.')
                    : '${_tomorrow.length} ${tr('donors')} · ${tr('first')}: ${_tomorrow.first['donorName']}${(_tomorrow.first['address'] ?? '') != '' ? ' (${_tomorrow.first['address']})' : ''}',
                    style: const TextStyle(color: Brand.ink2, fontSize: 13)),
              ])),
              const Icon(Icons.chevron_right),
            ]),
          ),
        ]),
      ),
    );
  }
}

extension _FirstOrNull<T> on Iterable<T> {
  T? get firstOrNullX { for (final x in this) { return x; } return null; }
}

/// New assignments from the office: shown on Today, and as a phone alert (once each) while the app is active.
class FleetAlerts {
  static Future<List<Map<String, dynamic>>> check() async {
    final list = (await Api.get('/api/notifications') as List).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final fresh = list.where((n) => n['isRead'] != true && '${n['link'] ?? ''}'.startsWith('fleet:')).toList();
    for (final n in fresh) { await Notify.once(n); }   // v0.13.35: once per notice, shared with the bell's check
    return fresh;
  }

  static Future<void> read(String id) async {
    try { await Api.post('/api/notifications/$id/read', {}); } catch (_) {}
  }
}
