// Fleet (vans / pickups) screens, v0.10 step A.
// Drivers: start the working day (vehicle, helpers, odometer), work through today's donors
// (call, navigate, arrived, collected / not available / rescheduled / cancelled / rejected), end the day at Tarahum.
// Helpers: see the day and schedule. Everyone in the fleet: schedule for any day, past or future.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';
import 'package:flutter/material.dart' hide Text;
import 'package:geolocator/geolocator.dart';
import 'package:image_picker/image_picker.dart';
import 'package:intl/intl.dart' hide TextDirection;
import 'package:url_launcher/url_launcher.dart';
import 'package:webview_flutter/webview_flutter.dart';
import '../api.dart';
import '../fleet_service.dart';
import '../i18n.dart';
import '../trip_service.dart';
import 'fleet_items_page.dart';
import 'fleet_map.dart';
import 'hold_to_talk.dart';
import 'nav_map_page.dart';
import 'odometer_capture.dart';
import 'portal_page.dart';
import 't.dart';
import 'theme.dart';
import 'net_photo.dart';
import 'mic_button.dart';

String _ymd(DateTime d) => DateFormat('yyyy-MM-dd').format(d);
String _hm(dynamic utc) {
  var t = '${utc ?? ''}';
  // the server's times are UTC; some come without the "Z", which the phone would read as local time
  if (t.isNotEmpty && !RegExp(r'(Z|[+-]\d\d:?\d\d)$').hasMatch(t)) t = '${t}Z';
  final d = DateTime.tryParse(t);
  return d == null ? '—' : DateFormat.Hm().format(d.toLocal());
}
String _mins(num? m) {
  if (m == null) return '—';
  final v = m.round();
  return v >= 60 ? '${v ~/ 60}h ${(v % 60).toString().padLeft(2, '0')}m' : '$v ${tr('min')}';
}

const _statusLabel = {
  'Pending': ('Planned', Brand.ink2), 'Arrived': ('Waiting for donor', Brand.warn), 'Loading': ('Loading', Brand.ok), 'Collected': ('Collected', Brand.ok),
  'NotAvailable': ('Not available', Brand.warn), 'Rescheduled': ('Rescheduled', Brand.warn), 'Cancelled': ('Cancelled', Brand.bad), 'Rejected': ('Rejected', Brand.bad),
};

Widget _chip(String status) {
  final (label, color) = _statusLabel[status] ?? (status, Brand.ink2);
  return Container(
    padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
    decoration: BoxDecoration(color: color.withOpacity(.12), borderRadius: BorderRadius.circular(99)),
    child: Text(label, style: TextStyle(color: color, fontWeight: FontWeight.w700, fontSize: 12.5)),
  );
}

// =====================================================================================================
// Home card
// =====================================================================================================
class FleetHomeCard extends StatefulWidget {
  const FleetHomeCard({super.key});
  @override
  State<FleetHomeCard> createState() => _FleetHomeCardState();
}

class _FleetHomeCardState extends State<FleetHomeCard> {
  static List<Map<String, dynamic>>? _kept;   // v0.13.30: shown at once when coming back, then refreshed
  static int _keptEpoch = FleetService.epoch;   // v0.13.31: dropped after a sign-out
  List<Map<String, dynamic>>? _today = (() { if (_keptEpoch != FleetService.epoch) { _keptEpoch = FleetService.epoch; _kept = null; } return _kept; })();

  @override
  void initState() {
    super.initState();
    FleetService.I.addListener(_changed);
    _load();
  }

  @override
  void dispose() {
    FleetService.I.removeListener(_changed);
    super.dispose();
  }

  void _changed() { if (mounted) setState(() {}); }

  Future<void> _load() async {
    try { await FleetService.I.refresh(); } catch (_) {}
    try {
      final r = await Api.get('/api/fleet/schedule?date=${_ymd(DateTime.now())}');
      if (mounted) setState(() => _today = _kept = (r['jobs'] as List).map((e) => Map<String, dynamic>.from(e)).toList());
    } catch (_) {}
  }

  @override
  Widget build(BuildContext context) {
    final f = FleetService.I;
    if (!f.inFleet && !f.office) return const SizedBox.shrink();
    if (f.role == 'Supervisor' || (!f.inFleet && f.office)) {
      return Padding(padding: const EdgeInsets.only(bottom: 14), child: Panel(
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 14),
        onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const PortalPage(route: 'fleet', title: 'Fleet'))),
        child: const Row(children: [
          Icon(Icons.local_shipping_outlined, color: Brand.primary), SizedBox(width: 12),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('Fleet', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
            Text('Live vehicles, donors and daily logs', style: TextStyle(color: Brand.ink2, fontSize: 13)),
          ])),
          Icon(Icons.chevron_right),
        ]),
      ));
    }
    final jobs = _today ?? const [];
    final done = jobs.where((j) => !['Pending', 'Arrived', 'Loading'].contains(j['status'])).length;
    final running = f.running;
    final isDriver = f.role == 'Driver';
    return Padding(
      padding: const EdgeInsets.only(bottom: 14),
      child: HeroPanel(
        gradient: Brand.blueGradient,
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Row(children: [
            const Icon(Icons.local_shipping_rounded, color: Colors.white),
            const SizedBox(width: 8),
            Expanded(child: Text(running ? 'Working day running' : 'Today\'s collections',
                style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800, fontSize: 18))),
            if (running) const Icon(Icons.circle, color: Color(0xFF34D399), size: 12),
          ]),
          const SizedBox(height: 8),
          Text(_today == null ? 'Loading…' : '$done / ${jobs.length} ${tr('donors done')}', style: const TextStyle(color: Color(0xFFDCE6FF))),
          if (running) Text('${f.day?['vehicle']?['plateNo'] ?? ''} · ${tr('out since')} ${_hm(f.day?['startUtc'])}', style: const TextStyle(color: Color(0xFFDCE6FF))),
          const SizedBox(height: 14),
          if (running)
            FilledButton.icon(
              style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54), backgroundColor: Colors.white, foregroundColor: Brand.navy),
              onPressed: () async { await Navigator.push(context, MaterialPageRoute(builder: (_) => const FleetDayPage())); _load(); },
              icon: const Icon(Icons.list_alt_rounded), label: const Text('Open today\'s donors', style: TextStyle(fontSize: 16)),
            )
          else if (isDriver)
            FilledButton.icon(
              style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54), backgroundColor: Colors.white, foregroundColor: Brand.navy),
              onPressed: () async { await Navigator.push(context, MaterialPageRoute(builder: (_) => const FleetStartPage())); _load(); },
              icon: const Icon(Icons.play_arrow_rounded), label: const Text('Start working day', style: TextStyle(fontSize: 16)),
            ),
          const SizedBox(height: 8),
          TextButton(
            style: TextButton.styleFrom(foregroundColor: Colors.white),
            onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const FleetSchedulePage())),
            child: const Text('Schedule: today, past and upcoming days'),
          ),
        ]),
      ),
    );
  }
}

// =====================================================================================================
// Start the day
// =====================================================================================================
class FleetStartPage extends StatefulWidget {
  const FleetStartPage({super.key});
  @override
  State<FleetStartPage> createState() => _FleetStartPageState();
}

class _FleetStartPageState extends State<FleetStartPage> {
  List<Map<String, dynamic>>? _vehicles, _crew;
  String? _vehicle, _h1, _h2, _error;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final v = await Api.get('/api/fleet/vehicles');
      final c = await Api.get('/api/fleet/crew');
      setState(() {
        _vehicles = (v as List).map((e) => Map<String, dynamic>.from(e)).toList();
        _crew = (c as List).map((e) => Map<String, dynamic>.from(e)).where((e) => e['fleetRole'] == 'Helper').toList();
      });
    } catch (e) {
      setState(() => _error = e.toString());
    }
  }

  Future<void> _start() async {
    final v = _vehicles!.firstWhere((x) => x['id'] == _vehicle);
    if (v['inUseBy'] != null) { snack(context, '${tr('This vehicle is already out with')} ${v['inUseBy']}.', error: true); return; }
    final perm = await TripService.ensurePermission();
    if (perm != null) { if (mounted) snack(context, perm, error: true); return; }
    final posF = TripService.currentPosition();
    if (!mounted) return;
    final cap = await captureOdometer(context, title: 'Start of day: odometer', vehicle: v);   // v0.13.6: no earlier reading used
    if (cap == null || !mounted) return;
    setState(() => _busy = true);
    try {
      await FleetService.I.startDay(vehicleId: _vehicle!, helper1: _h1, helper2: _h2, odometerKm: cap.confirmed, photoPath: cap.photoPath, at: await posF);
      if (!mounted) return;
      Navigator.pushReplacement(context, MaterialPageRoute(builder: (_) => const FleetDayPage()));
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final vs = _vehicles, crew = _crew;
    return Scaffold(
      appBar: AppBar(title: const Text('Start working day')),
      body: _error != null
          ? Center(child: Padding(padding: const EdgeInsets.all(24), child: Text(_error!)))
          : vs == null || crew == null
              ? const Center(child: CircularProgressIndicator())
              : ListView(padding: const EdgeInsets.all(20), children: [
                  const Text('Vehicle', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                  const SizedBox(height: 8),
                  if (vs.isEmpty) const Text('No vehicles yet. Ask the fleet supervisor to add them.', style: TextStyle(color: Brand.ink2)),
                  ...vs.map((v) => Padding(
                        padding: const EdgeInsets.only(bottom: 8),
                        child: Panel(
                          padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
                          onTap: v['inUseBy'] != null ? null : () => setState(() => _vehicle = v['id']),
                          child: Row(children: [
                            Icon(_vehicle == v['id'] ? Icons.radio_button_checked : Icons.radio_button_off,
                                color: v['inUseBy'] != null ? Brand.line : Brand.primary),
                            const SizedBox(width: 12),
                            Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                              Text('${v['plateNo']}', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                              Text('${v['name'] ?? ''} · ${tr(v['type'] ?? '')} · ${tr(v['fuel'] ?? '')}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                              if (v['inUseBy'] != null) Text('${tr('Out with')} ${v['inUseBy']}', style: const TextStyle(color: Brand.warn, fontSize: 13)),
                            ])),
                          ]),
                        ),
                      )),
                  const SizedBox(height: 16),
                  const Text('Helpers with you today', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                  const SizedBox(height: 8),
                  _helperBox('Helper 1', _h1, (x) => setState(() { _h1 = x; if (_h2 == x) _h2 = null; }), crew),
                  const SizedBox(height: 10),
                  _helperBox('Helper 2', _h2, (x) => setState(() => _h2 = x), crew.where((c) => c['id'] != _h1).toList()),
                  const SizedBox(height: 24),
                  FilledButton.icon(
                    style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(58)),
                    onPressed: _vehicle == null || _busy ? null : _start,
                    icon: _busy ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2, color: Colors.white)) : const Icon(Icons.speed),
                    label: const Text('Scan odometer and start', style: TextStyle(fontSize: 17)),
                  ),
                  const SizedBox(height: 8),
                  const Text('The route is recorded until you end the day back at Tarahum.', textAlign: TextAlign.center, style: TextStyle(color: Brand.ink2, fontSize: 13)),
                ]),
    );
  }

  Widget _helperBox(String label, String? value, ValueChanged<String?> onChanged, List<Map<String, dynamic>> crew) =>
      DropdownButtonFormField<String?>(
        value: value,
        isExpanded: true,
        decoration: InputDecoration(labelText: tr(label), border: const OutlineInputBorder()),
        items: [
          DropdownMenuItem<String?>(value: null, child: Text('— none —')),
          // v0.17.55: a helper already out with another driver cannot be chosen, and says with whom
          ...crew.map((c) => c['outWith'] == null
              ? DropdownMenuItem<String?>(value: c['id'] as String, child: Text('${c['fullName']}'))
              : DropdownMenuItem<String?>(value: c['id'] as String, enabled: false,
                  child: Text('${c['fullName']} – ${tr('out with')} ${c['outWith']}', style: const TextStyle(color: Brand.ink2)))),
        ],
        onChanged: onChanged,
      );
}

// =====================================================================================================
// The running day: donors, call, navigate, arrived, outcome, end of day
// =====================================================================================================
class FleetDayPage extends StatefulWidget {
  const FleetDayPage({super.key});
  @override
  State<FleetDayPage> createState() => _FleetDayPageState();
}

/// v0.12: the stage of the current stop, as the driver sees it.
const _stageLabel = {
  'Driving': ('On the way', Icons.local_shipping_outlined, Brand.primary),
  'Nearby': ('Nearly there', Icons.near_me_outlined, Brand.primary),
  'Waiting': ('Waiting for the donor', Icons.hourglass_top_rounded, Brand.warn),
  'Loading': ('Loading', Icons.inventory_2_outlined, Brand.ok),
};

class _FleetDayPageState extends State<FleetDayPage> {
  Timer? _t;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    FleetService.I.addListener(_changed);
    FleetService.I.refresh();
    _t = Timer.periodic(const Duration(seconds: 30), (_) {
      if (WidgetsBinding.instance.lifecycleState != AppLifecycleState.resumed) return;
      FleetService.I.refresh();
      FleetService.I.refreshEtas(all: true);   // v0.13.54: Apple Maps with live traffic (every minute)
    });
    Future.delayed(const Duration(seconds: 2), () => FleetService.I.refreshEtas(all: true));   // v0.13.31: not while the app is in the background
  }

  @override
  void dispose() {
    _t?.cancel();
    FleetService.I.removeListener(_changed);
    super.dispose();
  }

  void _changed() { if (mounted) setState(() {}); }

  Future<void> _run(Future<void> Function() f) async {
    setState(() => _busy = true);
    try { await f(); } catch (e) { if (mounted) snack(context, e.toString(), error: true); }
    if (mounted) setState(() => _busy = false);
  }

  Future<String?> _askEarly(int open) async {
    String? pick; final other = TextEditingController();
    const reasons = ['The van broke down', 'Switching to another van', 'No time left today', 'Other'];
    return showModalBottomSheet<String>(context: context, isScrollControlled: true, builder: (c) => StatefulBuilder(builder: (c, set) => Padding(
      padding: EdgeInsets.fromLTRB(20, 16, 20, 20 + MediaQuery.of(c).viewInsets.bottom),
      child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text(tr('End the day early?'), style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
        const SizedBox(height: 4),
        Text('$open ${tr('donor(s) not visited yet. They stay with you for today and join your next van when you start again; the supervisors are told.')}', style: const TextStyle(color: Brand.ink2)),
        const SizedBox(height: 10),
        for (final r in reasons) RadioListTile<String>(contentPadding: EdgeInsets.zero, dense: true, value: r, groupValue: pick, title: Text(tr(r)), onChanged: (v) => set(() => pick = v)),
        if (pick == 'Other') TextField(controller: other, decoration: InputDecoration(labelText: tr('Why?'))),
        const SizedBox(height: 10),
        Row(children: [
          Expanded(child: OutlinedButton(onPressed: () => Navigator.pop(c), child: Text(tr('Not yet')))),
          const SizedBox(width: 10),
          Expanded(child: FilledButton(onPressed: pick == null || (pick == 'Other' && other.text.trim().isEmpty) ? null
              : () => Navigator.pop(c, pick == 'Other' ? other.text.trim() : pick), child: Text(tr('Scan odometer and end')))),
        ]),
      ]),
    )));
  }

  /// v0.17.41: one list of every donor whose items still need the driver's answer
  Future<void> _openItemsList() async {
    await Navigator.push(context, MaterialPageRoute(builder: (_) => const DayItemsCheckPage()));
    await FleetService.I.refresh();
    if (mounted) setState(() {});
  }

  Future<void> _endDay() async {
    final f = FleetService.I;
    final d = f.day!;
    final toClear = ((d['itemsOpen'] as num?) ?? 0).toInt();
    final open = (d['jobs'] as List).where((j) => _isOpen(j['status'] as String)).length;
    String? early;
    // v0.17.34 (asked 28 Dec 2026): the day can end early with a reason (van broke down, switching vans): the donors not
    // visited stay with him for today and join his next van, and the supervisors are told
    if (open > 0) {
      early = await _askEarly(open);
      if (early == null || !mounted) return;
    } else if (toClear > 0) {
      // v0.17.41 (asked 29 Dec 2026): never blocks - a reminder; what is left goes to the supervisor
      final go = await showDialog<String>(context: context, builder: (c) => AlertDialog(
        title: Text(tr('Items not checked')),
        content: Text('$toClear ${tr('item(s) are not checked yet. You can check them now, or end the day and the supervisor checks them at the office.')}'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, 'check'), child: Text(tr('Check now'))),
          FilledButton(onPressed: () => Navigator.pop(c, 'end'), child: Text(tr('End the day'))),
        ],
      ));
      if (!mounted || go == null) return;
      if (go == 'check') { await _openItemsList(); return; }
    }
    if (early == null) {
      final ok = await showDialog<bool>(context: context, builder: (c) => AlertDialog(
        title: const Text('End the working day?'),
        content: const Text('End the day only when you are back at Tarahum.'),
        actions: [TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Not yet')),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Scan odometer and end'))],
      ));
      if (ok != true || !mounted) return;
    }
    final v = Map<String, dynamic>.from(d['vehicle'] as Map);
    final cap = await captureOdometer(context, title: 'End of day: odometer', vehicle: v,
        lastKm: (d['startOdometerKm'] as num?)?.toDouble(), gpsKmSinceLast: f.kmToday);
    if (cap == null || !mounted) return;
    final dayId = '${d['id']}';
    final helpers = ((d['helpers'] as List?) ?? []).map((h) => Map<String, dynamic>.from(h as Map)).where((h) => h['id'] != null).toList();
    await _run(() async {
      final r = await f.endDay(odometerKm: cap.confirmed, photoPath: cap.photoPath, at: await TripService.currentPosition(), earlyReason: early);
      if (!mounted) return;
      // v0.13.41: the driver rates each helper for the day (part of the helper's score)
      if (helpers.isNotEmpty) await rateHelpers(context, dayId, helpers);
      if (!mounted) return;
      await Navigator.pushReplacement(context, MaterialPageRoute(builder: (_) => FleetDaySummaryPage(day: r)));
    });
  }

  @override
  Widget build(BuildContext context) {
    final f = FleetService.I;
    final d = f.day;
    if (d == null) {
      return Scaffold(appBar: AppBar(title: const Text('Working day')),
          body: const Center(child: Padding(padding: EdgeInsets.all(24), child: Text('No working day is running.'))));
    }
    final jobs = (d['jobs'] as List).map((e) => Map<String, dynamic>.from(e)).toList();
    final driver = f.recording;
    final helpers = (d['helpers'] as List).map((h) => h['name']).join(', ');
    final un = f.unload;   // v0.14.4
    final cur = un != null ? null : f.current;
    final rest = jobs.where((j) => j['id'] != cur?['id']).toList();
    return Scaffold(
      appBar: AppBar(title: const Text('Today\'s donors'), actions: [
        if (driver && jobs.where((j) => j['status'] == 'Pending').length > 1)
          PopupMenuButton<String>(
            icon: const Icon(Icons.swap_vert_rounded),
            tooltip: tr('Order of stops'),
            onSelected: (m) => _run(() => f.order(m)),
            itemBuilder: (_) => [
              PopupMenuItem(value: 'nearest', child: Text('Nearest first')),
              PopupMenuItem(value: 'farthest', child: Text('Farthest first')),
            ],
          ),
      ]),
      body: RefreshIndicator(
        onRefresh: f.refresh,
        child: ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: [
          HeroPanel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('${d['vehicle']?['plateNo'] ?? ''} · ${d['vehicle']?['name'] ?? ''}', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800, fontSize: 16)),
            const SizedBox(height: 4),
            Text('${tr('Driver')}: ${d['driverName']}${helpers.isEmpty ? '' : ' · ${tr('Helpers')}: $helpers'}', maxLines: 2, overflow: TextOverflow.ellipsis, style: const TextStyle(color: Color(0xFFB9C5EA), fontSize: 12.5)),
            const SizedBox(height: 12),
            Row(children: [
              _stat(_hm(d['startUtc']), 'time out'),
              _stat(driver ? km1(f.kmToday) : km1(d['gpsKm'] as num?), 'km today'),
              _stat('${d['jobsDone']}/${d['jobsTotal']}', 'donors done'),
              _stat('${d['itemsCollected'] ?? 0}', 'items'),
            ]),
          ])),
          const SizedBox(height: 14),
          // v0.17.34 (asked 28 Dec 2026): what needs the team's answer today - cleared before the day can end
          ...(() {
            final att = ((d['attention'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).where((a) => a['kind'] != 'odometer').toList();
            if (att.isEmpty) return <Widget>[];
            return [Panel(
              padding: const EdgeInsets.all(12),
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Row(children: [const Icon(Icons.priority_high_rounded, color: Brand.warn), const SizedBox(width: 6),
                  Expanded(child: Text(tr('Needs your attention'), style: const TextStyle(fontWeight: FontWeight.w800, color: Brand.warn)))]),
                for (final a in att) InkWell(
                  onTap: a['jobId'] == null ? null : () async {
                    final j = jobs.firstWhere((x) => x['id'] == a['jobId'], orElse: () => <String, dynamic>{});
                    if (j.isEmpty) return;
                    if (a['kind'] == 'items') { await _openItemsList(); return; }
                    if (['untested', 'duplicate'].contains(a['kind'])) { await Navigator.push(context, MaterialPageRoute(builder: (_) => FleetItemsPage(job: j))); await f.refresh(); }
                  },
                  child: Padding(padding: const EdgeInsets.symmetric(vertical: 6), child: Row(children: [
                    Icon(a['kind'] == 'duplicate' ? Icons.copy_all_outlined : a['kind'] == 'untested' ? Icons.electrical_services : a['kind'] == 'items' ? Icons.fact_check_outlined : Icons.info_outline, size: 20, color: Brand.ink2),
                    const SizedBox(width: 8),
                    Expanded(child: Text(tr('${a['text']}'), style: const TextStyle(fontSize: 13.5))),
                    if (['items', 'untested', 'duplicate'].contains(a['kind'])) const Icon(Icons.chevron_right, color: Brand.ink2),
                  ])),
                ),
              ]),
            ), const SizedBox(height: 12)];
          })(),
          if (jobs.isEmpty) const Panel(child: Text('No donors planned for you today. The supervisor adds them in the portal.', style: TextStyle(color: Brand.ink2))),
          if (un != null) _unloadCard(un, driver)
          else if (cur != null) _currentCard(cur, driver),
          // v0.14.4 / v0.17.32 (agreed 28 Dec 2026): van full - back to the office to unload, then out again; right under the current donor
          if (driver && un == null && jobs.any((j) => j['status'] == 'Pending')) ...[
            const SizedBox(height: 8),
            OutlinedButton.icon(
              style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(52), foregroundColor: Brand.warn, side: const BorderSide(color: Brand.warn, width: 1.4)),
              onPressed: _busy ? null : _askUnload,
              icon: const Icon(Icons.warehouse_outlined),
              label: Text(tr('Van full: go to the office to unload'), style: const TextStyle(fontSize: 15.5, fontWeight: FontWeight.w700)),
            ),
            const SizedBox(height: 12),
          ],
          if (cur != null && rest.isNotEmpty) const Padding(padding: EdgeInsets.fromLTRB(4, 6, 4, 8),
              child: Text('Other stops today', style: TextStyle(fontWeight: FontWeight.w800, color: Brand.ink2))),
          if (driver && rest.any((j) => j['status'] == 'Pending')) const Padding(padding: EdgeInsets.fromLTRB(4, 0, 4, 10),
              child: Text('Follow the planned order, or tap "Go here next" on any donor who is ready now.', style: TextStyle(color: Brand.ink2, fontSize: 12.5))),
          // v0.13.44: the nearest donor not visited yet is suggested next (the driver can still pick any other)
          if (driver && un == null) ...(() {
            final nx = _nearest(jobs, cur);
            if (nx == null) return <Widget>[];
            return [Panel(
              padding: const EdgeInsets.all(14),
              child: Row(children: [
                const Icon(Icons.near_me, color: Brand.ok), const SizedBox(width: 10),
                Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text(tr('Also near'), style: const TextStyle(color: Brand.ok, fontWeight: FontWeight.w800, fontSize: 12.5)),
                  Text('${nx['donorName']}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
                  Text('≈ ${_away(nx)}${(nx['address'] ?? '') != '' ? ' · ${nx['address']}' : ''}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                ])),
                FilledButton(onPressed: _busy ? null : () => _goNext(nx), child: const Text('Go here next')),
              ]),
            ), const SizedBox(height: 12)];
          })(),
          // v0.13.44: only what the driver still has to do, unless he chooses to see the closed ones
          // v0.17.34: one even row (it no longer breaks onto two lines)
          Padding(padding: const EdgeInsets.only(bottom: 8), child: SegmentedButton<String>(
            showSelectedIcon: false,
            style: SegmentedButton.styleFrom(visualDensity: VisualDensity.compact, textStyle: const TextStyle(fontSize: 13, fontWeight: FontWeight.w700)),
            segments: [
              for (final f in const [('todo', 'To do'), ('done', 'Collected'), ('other', 'Not collected')])
                ButtonSegment(value: f.$1, label: FittedBox(fit: BoxFit.scaleDown, child: Text('${tr(f.$2)} (${rest.where((j) => _bucket(j) == f.$1).length})', maxLines: 1))),
            ],
            selected: {_show},
            onSelectionChanged: (v) => setState(() => _show = v.first),
          )),
          // v0.17.16 (agreed 27 Dec 2026): to-do donors nearest first from where the van is now, the closest marked
          if (_show == 'todo' && rest.where((j) => _bucket(j) == 'todo' && _trip(j) != null).length > 1)
            Padding(padding: const EdgeInsets.fromLTRB(4, 4, 4, 8), child: Row(children: [
              Text(tr('Nearby donors'), style: const TextStyle(fontWeight: FontWeight.w800, color: Brand.primary, fontSize: 15)),
              const Spacer(),
              Text(tr('Sorted by distance'), style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
            ])),
          ...statusSections(
            rest.where((j) => _bucket(j) == _show).toList()
              ..sort((a, b) => _show != 'todo' ? 0 : ((_trip(a)?.$1 ?? 9999).compareTo(_trip(b)?.$1 ?? 9999))),
            (j) => _jobCard(jobs.indexOf(j) + 1, j, driver, closest: _show == 'todo' && j['id'] == _closestId(rest))),
          if (rest.where((j) => _bucket(j) == _show).isEmpty) Padding(padding: const EdgeInsets.all(12),
              child: Text(tr(_show == 'todo' ? 'No other donors to visit.' : 'Nothing here.'), style: const TextStyle(color: Brand.ink2))),
          const SizedBox(height: 18),
          if (driver)
            OutlinedButton.icon(
              style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(56), foregroundColor: f.canEnd ? Brand.bad : Brand.ink2),
              onPressed: _busy ? null : _endDay,
              icon: Icon(f.canEnd ? Icons.flag_rounded : Icons.flag_outlined),
              label: Text(f.canEnd ? 'Back at Tarahum: end the day' : 'End the day early (van broke down, switching…)', style: const TextStyle(fontSize: 15)),
            ),
        ]),
      ),
    );
  }

  Widget _stat(String v, String l) => Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        FittedBox(fit: BoxFit.scaleDown, alignment: AlignmentDirectional.centerStart, child: Text(v, maxLines: 1, style: const TextStyle(color: Colors.white, fontSize: 18, fontWeight: FontWeight.w800))),
        Text(l, maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(color: Color(0xFFB9C5EA), fontSize: 11.5)),
      ]));

  /// v0.13.44: about how far by road and how long from where the van is now (Dubai city driving; slower in rush hours).
  /// Navigate opens Google Maps with live traffic for the exact route.
  (double km, int min)? _trip(Map<String, dynamic> j) {
    // v0.13.53: Apple Maps' answer with live traffic when the iPhone has one
    final live = FleetService.I.etaFor('${j['id']}');
    if (live != null) return live;
    // v0.13.54: the server's time with traffic (TomTom / Google) for phones without Apple Maps
    final at = DateTime.tryParse('${j['etaUtc'] ?? ''}');
    if (at != null && j['etaKm'] != null && DateTime.now().toUtc().difference(at.toUtc()).inMinutes < 3) {
      final left = (j['etaMinutes'] as num).toDouble() - DateTime.now().toUtc().difference(at.toUtc()).inSeconds / 60;
      return ((j['etaKm'] as num).toDouble(), left < 0 ? 0 : left.round());
    }
    final here = FleetService.I.last;
    if (here == null || j['lat'] == null) return null;
    final m = Geolocator.distanceBetween(here.latitude, here.longitude, (j['lat'] as num).toDouble(), (j['lng'] as num).toDouble());
    final km = m / 1000 * 1.35;
    final h = DateTime.now().toUtc().add(const Duration(hours: 4)).hour;
    final speed = (h >= 7 && h < 10) || (h >= 16 && h < 20) ? 28.0 : 38.0;
    return (km, (km / speed * 60 + 3).round());
  }
  String? _away(Map<String, dynamic> j) {
    final t = _trip(j);
    if (t == null) return null;
    final km = t.$1 < 1 ? '${(t.$1 * 1000).round()} m' : '${t.$1.toStringAsFixed(1)} km';
    return FleetService.I.etaFor('${j['id']}') != null ? '$km · ${t.$2} ${tr('min')} ${tr('with traffic')}' : '$km · ${t.$2} ${tr('min')}';
  }
  String _show = 'todo';
  /// the nearest donor not visited yet (suggested as the next stop)
  Map<String, dynamic>? _nearest(List<Map<String, dynamic>> jobs, Map<String, dynamic>? cur) {
    final open = jobs.where((j) => j['status'] == 'Pending' && j['id'] != cur?['id'] && _trip(j) != null).toList();
    if (open.isEmpty) return null;
    open.sort((a, b) => _trip(a)!.$1.compareTo(_trip(b)!.$1));
    return open.first;
  }

  /// v0.12: the stop the van is driving to or working at, with one big button for the next step.
  Widget _currentCard(Map<String, dynamic> j, bool driver) {
    final stage = j['stage'] as String? ?? 'Driving';
    final (label, icon, color) = _stageLabel[stage] ?? ('On the way', Icons.local_shipping_outlined, Brand.primary);
    final away = _away(j);
    final mins = j['stageMinutes'] as num?;
    Widget big(String text, IconData ic, VoidCallback? on, {Color? bg}) => FilledButton.icon(
          style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(58), backgroundColor: bg),
          onPressed: _busy ? null : on, icon: Icon(ic), label: Text(text, style: const TextStyle(fontSize: 16.5)));
    return Panel(
      padding: const EdgeInsets.all(16),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Container(
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
          decoration: BoxDecoration(color: color.withOpacity(.1), borderRadius: BorderRadius.circular(12)),
          child: Row(children: [
            Icon(icon, color: color), const SizedBox(width: 8),
            Expanded(child: Text(label, style: TextStyle(color: color, fontWeight: FontWeight.w800, fontSize: 15.5))),
            if (mins != null) Text(_mins(mins), style: TextStyle(color: color, fontWeight: FontWeight.w700)),
          ]),
        ),
        const SizedBox(height: 12),
        // v0.17.28 (agreed 28 Dec 2026): the nearest donor is chosen as the next stop; the driver can pick another
        if (driver && (stage == 'Driving' || stage == 'Nearby')) Padding(padding: const EdgeInsets.only(bottom: 6), child: Row(children: [
          const Icon(Icons.near_me, size: 16, color: Brand.ok), const SizedBox(width: 4),
          Expanded(child: Text(tr('Nearest donor – suggested next'), style: const TextStyle(color: Brand.ok, fontWeight: FontWeight.w700, fontSize: 12.5))),
          TextButton(onPressed: _busy ? null : _chooseOther, child: Text(tr('Choose another'))),
        ])),
        Text('${j['donorName']}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 19)),
        if ((j['address'] ?? '') != '') Padding(padding: const EdgeInsets.only(top: 4), child: Text('${j['address']}', style: const TextStyle(color: Brand.ink2))),
        if ((j['items'] ?? '') != '') Padding(padding: const EdgeInsets.only(top: 6),
            child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
              const Icon(Icons.inventory_2_outlined, size: 18, color: Brand.gold), const SizedBox(width: 6),
              Expanded(child: Text('${j['items']}')),
            ])),
        if ((j['notes'] ?? '') != '') Padding(padding: const EdgeInsets.only(top: 6), child: Text('${j['notes']}', style: const TextStyle(color: Brand.warn, fontSize: 13))),
        if (stage == 'Driving' || stage == 'Nearby') Padding(padding: const EdgeInsets.only(top: 8), child: Text([
          if (j['legPlannedKm'] != null) '${tr('About')} ${km1(j['legPlannedKm'] as num?)} km',
          if (j['legPlannedMinutes'] != null) _mins(j['legPlannedMinutes'] as num?),
          if (j['legFuelAed'] != null) '${tr('fuel')} ≈ ${(j['legFuelAed'] as num).toStringAsFixed(2)} ${tr('AED')}',
          if (away != null) '${tr('now')} $away ${tr('away')}',
        ].join(' · '), style: const TextStyle(color: Brand.ink2, fontSize: 13))),
        if (j['pinCorrected'] == true) const Padding(padding: EdgeInsets.only(top: 4),
            child: Text('Location from your last visit here', style: TextStyle(color: Brand.ok, fontSize: 12.5))),
        if ((j['callCount'] ?? 0) > 0) Padding(padding: const EdgeInsets.only(top: 4),
            child: Text('${tr('Calls')}: ${j['callCount']}', style: const TextStyle(color: Brand.ink2, fontSize: 12.5))),
        if ((j['itemsCollected'] ?? 0) > 0 || (j['itemsRejected'] ?? 0) > 0) Padding(padding: const EdgeInsets.only(top: 4),
            child: Text('${tr('Items')}: ${j['itemsCollected'] ?? 0} · ${tr('rejected')}: ${j['itemsRejected'] ?? 0}', style: const TextStyle(color: Brand.ink2, fontSize: 12.5))),
        const SizedBox(height: 12),
        Row(children: [
          if ((j['donorPhone'] ?? '') != '') Expanded(child: OutlinedButton.icon(
              style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48)),
              onPressed: () => _call(j), icon: const Icon(Icons.call, size: 18), label: const Text('Call'))),
          if ((j['donorPhone'] ?? '') != '') const SizedBox(width: 8),
          Expanded(child: OutlinedButton.icon(
              style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48)),
              onPressed: () => _navigate(j), icon: const Icon(Icons.navigation_outlined, size: 18), label: const Text('Navigate'))),
        ]),
        if (driver) ...[
          const SizedBox(height: 10),
          if (stage == 'Driving' || stage == 'Nearby')
            big('At the door', Icons.place, () => _run(() => FleetService.I.arrive(j['id']))),
          if (stage == 'Waiting')
            big('Let in: start loading', Icons.login_rounded, () => _run(() => FleetService.I.startLoading(j['id'])), bg: Brand.ok),
          if (stage == 'Loading')
            big('Photos of items', Icons.photo_camera, () => _items(j), bg: Brand.ok),
          const SizedBox(height: 8),
          SizedBox(width: double.infinity, child: OutlinedButton.icon(
            style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(50)),
            onPressed: _busy ? null : () => _outcome(j),
            icon: const Icon(Icons.task_alt), label: Text(stage == 'Loading' ? 'Done here' : 'Not collected / other outcome'),
          )),
        ] else if (stage == 'Loading' || stage == 'Waiting') ...[
          const SizedBox(height: 10),
          big('Photos of items', Icons.photo_camera, () => _items(j), bg: Brand.ok),
        ],
      ]),
    );
  }

  /// v0.17.28: every donor still to visit with road km and minutes from the van, nearest first; tap one to go there next.
  Future<void> _chooseOther() async {
    final day = FleetService.I.day;
    if (day == null) return;
    List<dynamic> opts;
    try { opts = (await Api.get('/api/fleet/day/${day['id']}/next-options')) as List<dynamic>; } catch (e) { if (mounted) snack(context, '$e', error: true); return; }
    if (!mounted) return;
    final jobs = ((day['jobs'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final pick = await showModalBottomSheet<String>(context: context, showDragHandle: true, isScrollControlled: true, builder: (ctx) => SafeArea(child: ConstrainedBox(
      constraints: BoxConstraints(maxHeight: MediaQuery.of(ctx).size.height * .75),
      child: ListView(shrinkWrap: true, padding: const EdgeInsets.fromLTRB(16, 0, 16, 16), children: [
        Text(tr('Where to next?'), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
        Text(tr('Nearest first, from where the van is now'), style: const TextStyle(color: Brand.ink2, fontSize: 13)),
        const SizedBox(height: 10),
        for (final o in opts.map((e) => Map<String, dynamic>.from(e as Map))) Padding(padding: const EdgeInsets.only(bottom: 8), child: Panel(
          padding: const EdgeInsets.all(12),
          onTap: o['current'] == true ? () => Navigator.pop(ctx) : () => Navigator.pop(ctx, '${o['id']}'),
          child: Row(children: [
            Icon(o['current'] == true ? Icons.near_me : Icons.home_outlined, color: o['current'] == true ? Brand.ok : Brand.primary), const SizedBox(width: 10),
            Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('${o['donorName']}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15.5)),
              if ((o['address'] ?? '') != '') Text('${o['address']}', style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
              Text(o['km'] == null ? tr('No map location') : '${km1(o['km'] as num?)} km · ${(o['minutes'] as num?)?.round() ?? '?'} ${tr('min')}${o['road'] == true ? '' : ' (≈)'}',
                  style: TextStyle(color: o['current'] == true ? Brand.ok : Brand.ink, fontWeight: FontWeight.w700)),
            ])),
            if (o['current'] == true) Text(tr('Next now'), style: const TextStyle(color: Brand.ok, fontWeight: FontWeight.w800, fontSize: 12))
            else const Icon(Icons.chevron_right),
          ]),
        )),
      ]),
    )));
    if (pick == null) return;
    final j = jobs.firstWhere((x) => '${x['id']}' == pick, orElse: () => {'id': pick, 'donorName': ''});
    await _goNext(j);
  }

  static String _hm(Object? utc) {
    final t = DateTime.tryParse('$utc')?.toLocal();
    return t == null ? '' : '${t.hour.toString().padLeft(2, '0')}:${t.minute.toString().padLeft(2, '0')}';
  }

  static (IconData, Color) _stIcon(String status) => switch (status) {
        'Collected' => (Icons.check_circle_outline, Brand.ok),
        'Rejected' || 'Cancelled' || 'NotAvailable' => (Icons.cancel_outlined, Brand.bad),
        'Rescheduled' => (Icons.event_repeat, Brand.warn),
        'Arrived' => (Icons.hourglass_top, Brand.warn),
        'Loading' => (Icons.inventory_2_outlined, Brand.primary),
        _ => (Icons.home_outlined, Brand.primary),
      };

  String? _closestId(List<Map<String, dynamic>> l) {
    final o = l.where((j) => _bucket(j) == 'todo' && _trip(j) != null).toList();
    if (o.length < 2) return null;
    o.sort((a, b) => _trip(a)!.$1.compareTo(_trip(b)!.$1));
    return '${o.first['id']}';
  }

  Widget _jobCard(int n, Map<String, dynamic> j, bool driver, {bool closest = false}) {
    final status = j['status'] as String;
    final open = _isOpen(status);
    final away = open ? _away(j) : null;
    return Padding(
      padding: const EdgeInsets.only(bottom: 12),
      child: Container(
        decoration: closest ? BoxDecoration(borderRadius: BorderRadius.circular(18), border: Border.all(color: Brand.primary, width: 2)) : null,
        child: Panel(
        padding: const EdgeInsets.all(16),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            // v0.13.49: an icon for the donor's state, with the stop number on it
            Stack(clipBehavior: Clip.none, children: [
              CircleAvatar(radius: 17, backgroundColor: _stIcon(status).$2.withOpacity(.14), child: Icon(_stIcon(status).$1, size: 19, color: _stIcon(status).$2)),
              PositionedDirectional(end: -4, bottom: -4, child: Container(
                padding: const EdgeInsets.symmetric(horizontal: 5, vertical: 1),
                decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(8), border: Border.all(color: Brand.line)),
                child: Text('$n', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 10.5)))),
            ]),
            const SizedBox(width: 12),
            Expanded(child: Text('${j['donorName']}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16))),
            if (closest) Container(
              margin: const EdgeInsetsDirectional.only(end: 6),
              padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 3),
              decoration: BoxDecoration(color: Brand.primary, borderRadius: BorderRadius.circular(20)),
              child: Text(tr('closest'), style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w800, fontSize: 12))),
            _chip(status),
          ]),
          if ((j['address'] ?? '') != '') Padding(padding: const EdgeInsets.only(top: 6), child: Row(children: [
            const Icon(Icons.place_outlined, size: 17, color: Brand.ink2), const SizedBox(width: 6),
            Expanded(child: Text('${j['address']}', style: const TextStyle(color: Brand.ink2))),
          ])),
          // v0.13.52: the route checked once when he set off to this donor (Google Maps with live traffic, or road distance)
          if (status == 'Pending' && j['legStartUtc'] != null && j['legPlannedKm'] != null)
            Padding(padding: const EdgeInsets.only(top: 6), child: Row(children: [
              const Icon(Icons.route_outlined, size: 17, color: Brand.primary), const SizedBox(width: 6),
              Expanded(child: Text(
                '${tr('Road')}: ${(j['legPlannedKm'] as num).toStringAsFixed(1)} km'
                '${j['legPlannedMinutes'] != null ? ' · ≈ ${(j['legPlannedMinutes'] as num).round()} min' : ''}'
                '${j['legRouteSource'] == 'Google Maps' || j['legRouteSource'] == 'TomTom' ? ' ${tr('with traffic')}' : ''}'
                ' (${j['legRouteSource'] ?? tr('estimate')}, ${tr('checked')} ${_hm(j['legStartUtc'])})',
                style: const TextStyle(color: Brand.primary, fontWeight: FontWeight.w600, fontSize: 12.5))),
            ])),
          if ((j['items'] ?? '') != '' && open) Padding(padding: const EdgeInsets.only(top: 6),
              child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
                const Icon(Icons.inventory_2_outlined, size: 18, color: Brand.gold), const SizedBox(width: 6),
                Expanded(child: Text('${j['items']}')),
              ])),
          if (away != null) Padding(padding: const EdgeInsets.only(top: 6), child: Row(children: [
            const Icon(Icons.route_outlined, size: 17, color: Brand.primary), const SizedBox(width: 6),
            Text('≈ $away ${tr('from you')}', style: const TextStyle(color: Brand.primary, fontWeight: FontWeight.w700, fontSize: 13)),
          ])),
          // v0.13.45: a map link (short Google link) is a location too: Navigate opens it; the server fills the distance in shortly
          if (open && j['lat'] == null && (j['mapLink'] ?? '') == '') Padding(padding: const EdgeInsets.only(top: 6), child: Text(tr('No map location for this donor: call to get it.'), style: const TextStyle(color: Brand.warn, fontSize: 12.5))),
          if (open && j['lat'] == null && (j['mapLink'] ?? '') != '') Padding(padding: const EdgeInsets.only(top: 6), child: Text(tr('Map link saved: tap Navigate. Distance shows once the location is read.'), style: const TextStyle(color: Brand.ink2, fontSize: 12.5))),
          if (!open) Padding(padding: const EdgeInsets.only(top: 6),
              child: Text([
                if (j['arrivedUtc'] != null) '${tr('Arrived')} ${_hm(j['arrivedUtc'])} · ${_mins(j['minutesThere'] as num?)}',
                if ((j['itemsCollected'] ?? 0) > 0) '${j['itemsCollected']} ${tr('items')}',
                if (j['rescheduleDate'] != null) '${tr('New date')}: ${j['rescheduleDate']}',
                if (((AppLang.isAr ? j['outcomeNoteAr'] : null) ?? j['outcomeNote'] ?? '') != '') (AppLang.isAr ? j['outcomeNoteAr'] : null) ?? j['outcomeNote'],
              ].join(' · '), style: const TextStyle(color: Brand.ink2, fontSize: 13))),
          if (open) ...[
            const SizedBox(height: 10),
            Wrap(spacing: 8, runSpacing: 8, children: [
              if ((j['donorPhone'] ?? '') != '')
                OutlinedButton.icon(onPressed: () => _call(j), icon: const Icon(Icons.call, size: 18), label: const Text('Call')),
              if (j['lat'] != null || (j['mapLink'] ?? '') != '' || (j['address'] ?? '') != '')
                OutlinedButton.icon(onPressed: () => _navigate(j), icon: const Icon(Icons.navigation_outlined, size: 18), label: const Text('Navigate')),
              if (driver && status == 'Pending')
                FilledButton.tonalIcon(onPressed: _busy ? null : () => _goNext(j),
                    icon: const Icon(Icons.near_me_outlined, size: 18), label: const Text('Go here next')),
              if (driver)
                OutlinedButton.icon(onPressed: _busy ? null : () => _outcome(j),
                    icon: const Icon(Icons.task_alt, size: 18), label: const Text('Other outcome')),
            ]),
          ],
          // v0.13.31: a closed donor can be looked at, changed or opened again during the day
          if (!open) ...[
            const SizedBox(height: 10),
            Wrap(spacing: 8, runSpacing: 8, children: [
              if ((j['itemsCollected'] ?? 0) > 0 || (j['itemsRejected'] ?? 0) > 0)
                OutlinedButton.icon(onPressed: () => _items(j), icon: const Icon(Icons.inventory_2_outlined, size: 18), label: const Text('Items')),
              if (driver)
                OutlinedButton.icon(onPressed: _busy ? null : () => _outcome(j),
                    icon: const Icon(Icons.edit_outlined, size: 18), label: const Text('Change outcome')),
              if (driver)
                OutlinedButton.icon(onPressed: _busy ? null : () => _reopen(j),
                    icon: const Icon(Icons.replay_rounded, size: 18), label: const Text('Reopen')),
            ]),
          ],
        ]),
      ),
      ),
    );
  }

  // ------------------------------------------------------------ v0.14.4: back to the office to unload
  Future<void> _askUnload() async {
    final cur = FleetService.I.current;
    final busy = cur != null && cur['status'] != 'Pending';
    final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
      icon: const Icon(Icons.warehouse_outlined, color: Brand.warn, size: 36),
      title: const Text('Go to the office to unload?'),
      content: Text(busy
          ? '${cur!['donorName']}: ${tr('finish this donor first if you loaded items. If not, the donor goes back to your list.')}'
          : tr('The drive back and the unloading are saved as their own trip. The office is told you are coming.')),
      actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Go to unload'))]));
    if (ok == true) await _run(() => FleetService.I.startUnload());
  }

  Widget _unloadCard(Map<String, dynamic> u, bool driver) {
    final stage = '${u['stage']}';
    final driving = stage == 'Driving';
    final color = driving ? Brand.warn : Brand.primary;
    final office = {'lat': u['lat'], 'lng': u['lng'], 'donorName': tr('Tarahum office')};
    // km and minutes from where the phone is now (road ≈ straight line × 1.35, Dubai city speeds)
    String? away;
    final here = FleetService.I.last;
    if (driving && here != null && u['lat'] != null) {
      final km = Geolocator.distanceBetween(here.latitude, here.longitude, (u['lat'] as num).toDouble(), (u['lng'] as num).toDouble()) / 1000 * 1.35;
      final h = DateTime.now().toUtc().add(const Duration(hours: 4)).hour;
      final min = km < 0.3 ? 0 : (km / ((h >= 7 && h < 10) || (h >= 16 && h < 20) ? 28.0 : 38.0) * 60 + 2).round();
      away = '${km < 1 ? '${(km * 1000).round()} m' : '${km.toStringAsFixed(1)} km'} · $min ${tr('min')}';
    }
    Widget big(String text, IconData ic, VoidCallback? on, {Color? bg}) => FilledButton.icon(
          style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(58), backgroundColor: bg),
          onPressed: _busy ? null : on, icon: Icon(ic), label: Text(text, style: const TextStyle(fontSize: 16.5)));
    return Panel(
      padding: const EdgeInsets.all(16),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Container(
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
          decoration: BoxDecoration(color: color.withOpacity(.1), borderRadius: BorderRadius.circular(12)),
          child: Row(children: [
            Icon(driving ? Icons.local_shipping_outlined : Icons.warehouse_outlined, color: color), const SizedBox(width: 8),
            Expanded(child: Text(driving ? 'Going to the office to unload' : 'Unloading at the office',
                style: TextStyle(color: color, fontWeight: FontWeight.w800, fontSize: 15.5))),
            Text(_mins((driving ? u['driveMinutes'] : u['unloadMinutes']) as num?), style: TextStyle(color: color, fontWeight: FontWeight.w700)),
          ]),
        ),
        const SizedBox(height: 12),
        Text(tr('Tarahum office'), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 19)),
        Padding(padding: const EdgeInsets.only(top: 4), child: Text([
          if (u['reason'] == 'VehicleFull') tr('Van full'),
          '${tr('left at')} ${_hm(u['startUtc'])}',
          if (u['arrivedUtc'] != null) '${tr('arrived')} ${_hm(u['arrivedUtc'])}',
          if (driving && u['plannedKm'] != null) '${tr('About')} ${km1(u['plannedKm'] as num?)} km',
          if (away != null) '${tr('now')} $away ${tr('away')}',
        ].join(' · '), style: const TextStyle(color: Brand.ink2, fontSize: 13))),
        const SizedBox(height: 4),
        const Text('Saved as its own trip. The next donor\'s drive starts from the office.', style: TextStyle(color: Brand.ink2, fontSize: 12.5)),
        const SizedBox(height: 12),
        if (driving) SizedBox(width: double.infinity, child: OutlinedButton.icon(
            style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(48)),
            onPressed: () => openNavigation(context, office, title: tr('Tarahum office')),
            icon: const Icon(Icons.navigation_outlined, size: 18), label: const Text('Navigate'))),
        if (driver) ...[
          const SizedBox(height: 10),
          if (driving) ...[
            big('At the office', Icons.place, () => _run(() => FleetService.I.unloadArrived())),
            const SizedBox(height: 8),
          ],
          big('Unloaded: continue to donors', Icons.check_circle_outline, () async {
            await _run(() => FleetService.I.unloadDone());
            if (mounted) snack(context, 'Unloading saved. Choose your next donor.');
          }, bg: Brand.ok),
          const SizedBox(height: 6),
          Center(child: TextButton(onPressed: _busy ? null : () async {
            final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
              title: const Text('Cancel the unload?'),
              content: const Text('Use this only if you tapped it by mistake. The trip back is not saved.'),
              actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Keep it')),
                FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Cancel unload'))]));
            if (ok == true) await _run(() => FleetService.I.unloadCancel());
          }, child: const Text('Cancel unload (tapped by mistake)'))),
        ],
      ]),
    );
  }

  Future<void> _goNext(Map<String, dynamic> j) async {
    final cur = FleetService.I.current;
    if (cur != null && cur['id'] != j['id'] && cur['status'] != 'Pending') {
      final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
        title: Text('${tr('Go to')} ${j['donorName']}?'),
        content: Text('${cur['donorName']}: ${tr('this donor goes back to the list and you can come back later.')}'),
        actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Go here next'))]));
      if (ok != true) return;
    }
    await _run(() => FleetService.I.chooseNext(j['id']));
  }

  Future<void> _reopen(Map<String, dynamic> j) async {
    final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
      title: Text('${tr('Reopen')} ${j['donorName']}?'),
      content: const Text('The donor goes back to your list for today. Items already photographed are kept.'),
      actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Reopen'))]));
    if (ok == true) await _run(() => FleetService.I.reopen(j['id']));
  }

  Future<void> _call(Map<String, dynamic> j) async {
    unawaited(FleetService.I.logCall(j['id']));
    await launchUrl(Uri.parse('tel:${(j['donorPhone'] as String).replaceAll(' ', '')}'));
  }

  Future<void> _items(Map<String, dynamic> j) async {
    await Navigator.push(context, MaterialPageRoute(builder: (_) => FleetItemsPage(job: j)));
    await FleetService.I.refresh();
  }

  /// v0.14.4: the TomTom map inside the app (Google / Apple Maps one tap away there)
  Future<void> _navigate(Map<String, dynamic> j) => openNavigation(context, j);

  Future<void> _outcome(Map<String, dynamic> j) async {
    final r = await showModalBottomSheet<Object>(context: context, isScrollControlled: true, useSafeArea: true,
        builder: (_) => _OutcomeSheet(job: j, onItems: () => _items(j)));
    if ((r == true || r == 'full') && mounted) snack(context, 'Saved');
    // v0.14.4: van full - offer to go back to the office to unload (counted as its own trip)
    if (r == 'full' && mounted && FleetService.I.recording && FleetService.I.unload == null &&
        (FleetService.I.day?['jobs'] as List? ?? const []).any((x) => x is Map && x['status'] == 'Pending')) {
      final go = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
        icon: const Icon(Icons.warehouse_outlined, color: Brand.warn, size: 36),
        title: const Text('Van full: go to the office to unload?'),
        content: const Text('The drive back and the unloading are saved as their own trip. The office is told you are coming. After unloading, you continue to the remaining donors.'),
        actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Not now')),
          FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Go to unload'))]));
      if (go == true) await _run(() => FleetService.I.startUnload(reason: 'VehicleFull', afterJobId: '${j['id']}'));
    }
  }
}

bool _isOpen(String s) => s == 'Pending' || s == 'Arrived' || s == 'Loading';

class _OutcomeSheet extends StatefulWidget {
  final Map<String, dynamic> job;
  final Future<void> Function() onItems;
  const _OutcomeSheet({required this.job, required this.onItems});
  @override
  State<_OutcomeSheet> createState() => _OutcomeSheetState();
}

class _OutcomeSheetState extends State<_OutcomeSheet> {
  // v0.13.31: changing a closed donor starts from what was chosen before
  late String _status = !_isOpen('${widget.job['status']}') ? '${widget.job['status']}'
      : (widget.job['status'] == 'Loading' || (widget.job['itemsCollected'] ?? 0) > 0) ? 'Collected' : 'NotAvailable';
  bool? _full;
  DateTime? _newDate;
  String? _photo;
  String? _reason;
  VoiceResult? _voice;
  bool _busy = false;

  static const _options = [
    ('Collected', Icons.check_circle, Brand.ok),
    ('NotAvailable', Icons.person_off_outlined, Brand.warn),
    ('Rescheduled', Icons.event_repeat, Brand.warn),
    ('Cancelled', Icons.cancel_outlined, Brand.bad),
    ('Rejected', Icons.block, Brand.bad),
  ];
  static const _reasons = [('Damaged', 'Damaged'), ('TooOld', 'Too old'), ('NotFitToDistribute', 'Not fit to distribute'), ('Other', 'Other reason')];

  Future<void> _takePhoto() async {
    final x = await ImagePicker().pickImage(source: ImageSource.camera, maxWidth: 1800, maxHeight: 1800, imageQuality: 75);
    if (x != null) setState(() => _photo = x.path);
  }

  Future<void> _save() async {
    if (_status == 'Rescheduled' && _newDate == null) { snack(context, 'Choose the new date.', error: true); return; }
    if (_status == 'Rejected' && _reason == null) { snack(context, 'Tap why the items were rejected.', error: true); return; }
    setState(() => _busy = true);
    try {
      await FleetService.I.outcome(widget.job['id'], status: _status, note: null,
          rescheduleDate: _newDate == null ? null : _ymd(_newDate!), vehicleFull: _status == 'Collected' ? _full : null, photoPath: _photo,
          rejectReason: _status == 'Rejected' ? _reason : null, voiceId: _voice?.id);
      if (mounted) Navigator.pop(context, _status == 'Collected' && _full == true ? 'full' : true);
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final noItems = (widget.job['itemsCollected'] ?? 0) == 0;
    return Padding(
      padding: EdgeInsets.only(bottom: MediaQuery.of(context).viewInsets.bottom),
      child: ListView(shrinkWrap: true, padding: const EdgeInsets.fromLTRB(20, 16, 20, 24), children: [
        Text('${widget.job['donorName']}', style: const TextStyle(fontSize: 20, fontWeight: FontWeight.w800)),
        const SizedBox(height: 4),
        const Text('What happened here?', style: TextStyle(color: Brand.ink2)),
        const SizedBox(height: 12),
        ..._options.map((o) => Padding(
              padding: const EdgeInsets.only(bottom: 8),
              child: Panel(
                padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 12),
                onTap: () => setState(() => _status = o.$1),
                child: Row(children: [
                  Icon(o.$2, color: o.$3), const SizedBox(width: 12),
                  Expanded(child: Text(_statusLabel[o.$1]!.$1, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 15.5))),
                  Icon(_status == o.$1 ? Icons.radio_button_checked : Icons.radio_button_off, color: Brand.primary),
                ]),
              ),
            )),
        if (_status == 'Collected') ...[
          if (noItems) Padding(
            padding: const EdgeInsets.only(top: 4, bottom: 8),
            child: Row(children: [
              const Expanded(child: Text('No item photos yet for this donor.', style: TextStyle(color: Brand.warn, fontWeight: FontWeight.w600))),
              TextButton.icon(onPressed: () async { Navigator.pop(context); await widget.onItems(); }, icon: const Icon(Icons.photo_camera), label: const Text('Photos of items')),
            ]),
          ),
          const SizedBox(height: 4),
          const Text('Space left in the vehicle?', style: TextStyle(fontWeight: FontWeight.w700)),
          const SizedBox(height: 8),
          SegmentedButton<bool>(
            emptySelectionAllowed: true,
            segments: [
              ButtonSegment(value: false, icon: const Icon(Icons.check), label: Text('Still have space')),
              ButtonSegment(value: true, icon: const Icon(Icons.inventory), label: Text('Vehicle full')),
            ],
            selected: _full == null ? <bool>{} : {_full!},
            onSelectionChanged: (s) => setState(() => _full = s.isEmpty ? null : s.first),
          ),
        ],
        if (_status == 'Rejected') ...[
          const SizedBox(height: 4),
          const Text('Why rejected?', style: TextStyle(fontWeight: FontWeight.w700)),
          const SizedBox(height: 8),
          Wrap(spacing: 6, runSpacing: 6, children: [
            for (final r in _reasons) ChoiceChip(label: Text(r.$2), selected: _reason == r.$1, onSelected: (_) => setState(() => _reason = r.$1)),
          ]),
        ],
        if (_status == 'Rescheduled') ...[
          const SizedBox(height: 8),
          OutlinedButton.icon(
            onPressed: () async {
              final now = DateTime.now();
              final d = await showDatePicker(context: context, firstDate: now.add(const Duration(days: 1)), lastDate: now.add(const Duration(days: 120)),
                  initialDate: now.add(const Duration(days: 1)));
              if (d != null) setState(() => _newDate = d);
            },
            icon: const Icon(Icons.event),
            label: Text(_newDate == null ? 'Choose the new date' : DateFormat('EEE d MMM').format(_newDate!)),
          ),
        ],
        const SizedBox(height: 14),
        HoldToTalk(label: _voice == null ? 'Hold to add a voice note (optional)' : 'Hold to record again', jobId: widget.job['id'],
            onSaved: (v) => setState(() {
              _voice = v;
              // Tarahum AI understood what happened ("not home, come Friday"): fill it in for the driver to check
              final h = v.hint;
              const known = {'Collected', 'NotAvailable', 'Rescheduled', 'Cancelled', 'Rejected'};
              if (h != null && known.contains(h['outcome'])) {
                _status = h['outcome'] as String;
                final nd = DateTime.tryParse('${h['newDate'] ?? ''}');
                if (_status == 'Rescheduled' && nd != null && nd.isAfter(DateTime.now())) _newDate = nd;
                if (_status == 'Rejected' && h['rejectReason'] != null) _reason = h['rejectReason'] as String;
              }
            })),
        if (_voice != null) Padding(padding: const EdgeInsets.only(top: 6),
            child: Row(children: [
              const Icon(Icons.check_circle, color: Brand.ok, size: 18), const SizedBox(width: 6),
              Expanded(child: Text(_voice!.text ?? _voice!.message ?? tr('Voice note saved'), style: const TextStyle(color: Brand.ink2, fontStyle: FontStyle.italic))),
              if (_voice!.text != null) const TarahumAiChip(),
            ])),
        const SizedBox(height: 8),
        Row(children: [
          OutlinedButton.icon(onPressed: _takePhoto, icon: const Icon(Icons.photo_camera_outlined), label: Text(_photo == null ? 'Photo (optional)' : 'Retake photo')),
          if (_photo != null) ...[const SizedBox(width: 8), const Icon(Icons.check_circle, color: Brand.ok)],
        ]),
        const SizedBox(height: 16),
        FilledButton(
          style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
          onPressed: _busy ? null : _save,
          child: _busy ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2, color: Colors.white)) : const Text('Save', style: TextStyle(fontSize: 16)),
        ),
      ]),
    );
  }
}

// =====================================================================================================
// End-of-day summary
// =====================================================================================================
class FleetDaySummaryPage extends StatefulWidget {
  final Map<String, dynamic> day;
  const FleetDaySummaryPage({super.key, required this.day});
  @override
  State<FleetDaySummaryPage> createState() => _FleetDaySummaryPageState();
}

class _FleetDaySummaryPageState extends State<FleetDaySummaryPage> {

  @override
  Widget build(BuildContext context) {
    final day = widget.day;
    Widget row(String l, String v) => Padding(padding: const EdgeInsets.symmetric(vertical: 6),
        child: Row(children: [Expanded(child: Text(l, style: const TextStyle(color: Brand.ink2))), Text(v, style: const TextStyle(fontWeight: FontWeight.w700))]));
    return Scaffold(
      appBar: AppBar(title: const Text('Day finished')),
      body: ListView(padding: const EdgeInsets.all(20), children: [
        const Icon(Icons.check_circle, color: Brand.ok, size: 56),
        const SizedBox(height: 8),
        const Text('Working day saved. Thank you!', textAlign: TextAlign.center, style: TextStyle(fontSize: 18, fontWeight: FontWeight.w700)),
        const SizedBox(height: 16),
        Panel(child: Column(children: [
          row(tr('Time out → in'), '${_hm(day['startUtc'])} → ${_hm(day['endUtc'])}'),
          row(tr('Km out → in'), '${(day['startOdometerKm'] as num?)?.round()} → ${(day['endOdometerKm'] as num?)?.round()}'),
          row(tr('Km driven'), km1((day['odometerKm'] ?? day['gpsKm']) as num?)),
          row(tr('Driving'), _mins(day['drivingMinutes'] as num?)),
          row(tr('Waiting for donors'), _mins(day['waitingMinutes'] as num?)),
          row(tr('Loading'), _mins(day['loadingMinutes'] as num?)),
          row(tr('Donors collected'), '${day['collected']} / ${day['jobsTotal']}'),
          row(tr('Items collected'), '${day['itemsCollected'] ?? 0}${(day['itemsRejected'] ?? 0) > 0 ? ' · ${day['itemsRejected']} ${tr('rejected')}' : ''}'),
        ])),
        const SizedBox(height: 16),
        Panel(child: Row(children: [
          const Icon(Icons.picture_as_pdf_outlined, color: Brand.primary), const SizedBox(width: 10),
          const Expanded(child: Text('The day report (English and Arabic) was made automatically. Corrections today update it by themselves.',
              style: TextStyle(color: Brand.ink2))),
        ])),
        const SizedBox(height: 10),
        OutlinedButton.icon(
          style: OutlinedButton.styleFrom(minimumSize: const Size.fromHeight(50)),
          onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => FleetReportViewPage(dayId: day['id'] as String))),
          icon: const Icon(Icons.description_outlined), label: const Text('View the report'),
        ),
        const SizedBox(height: 20),
        FilledButton(onPressed: () => Navigator.pop(context), child: const Text('Done')),
      ]),
    );
  }
}

// =====================================================================================================
// Schedule for any day (past, today, upcoming) and working-day history
// =====================================================================================================
class FleetSchedulePage extends StatefulWidget {
  const FleetSchedulePage({super.key});
  @override
  State<FleetSchedulePage> createState() => _FleetSchedulePageState();
}

class _FleetSchedulePageState extends State<FleetSchedulePage> {
  DateTime _date = DateTime.now();
  List<Map<String, dynamic>>? _jobs;
  List<Map<String, dynamic>>? _days;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    setState(() { _jobs = null; _days = null; _error = null; });
    try {
      final d = _ymd(_date);
      final r = await Api.get('/api/fleet/schedule?date=$d');
      final days = await Api.get('/api/fleet/days?from=$d&to=$d');
      if (!mounted) return;
      setState(() {
        _jobs = (r['jobs'] as List).map((e) => Map<String, dynamic>.from(e)).toList();
        _days = (days as List).map((e) => Map<String, dynamic>.from(e)).toList();
      });
    } catch (e) {
      if (mounted) setState(() => _error = e.toString());
    }
  }

  void _shift(int n) { _date = _date.add(Duration(days: n)); _load(); }

  Future<void> _details(Map<String, dynamic> j, int n) async {
    Widget row(String k, String? v, {IconData? icon}) => (v ?? '').isEmpty ? const SizedBox.shrink() : Padding(
        padding: const EdgeInsets.symmetric(vertical: 6),
        child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          SizedBox(width: 92, child: Text(tr(k), style: const TextStyle(color: Brand.ink2))),
          Expanded(child: Text(v!, style: const TextStyle(fontWeight: FontWeight.w600))),
        ]));
    final phone = (j['donorPhone'] ?? '') as String;
    final canGo = j['lat'] != null || (j['mapLink'] ?? '') != '' || (j['address'] ?? '') != '';
    await showModalBottomSheet(context: context, isScrollControlled: true, showDragHandle: true, builder: (c) => SafeArea(child: Padding(
      padding: const EdgeInsets.fromLTRB(20, 0, 20, 20),
      child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          Expanded(child: Text('$n. ${j['donorName']}', style: const TextStyle(fontSize: 19, fontWeight: FontWeight.w800))),
          _chip(j['status']),
        ]),
        const SizedBox(height: 6),
        row('Date', DateFormat('EEEE d MMMM').format(DateTime.parse('${j['date']}'))),
        row('Address', j['address'] as String?),
        row('Phone', phone),
        row('Items', j['items'] as String?),
        row('Notes', j['notes'] as String?),
        if (j['arrivedUtc'] != null) row('Arrived', _hm(j['arrivedUtc'])),
        row('Outcome', j['outcomeNote'] as String?),
        const SizedBox(height: 12),
        Row(children: [
          if (phone.isNotEmpty) Expanded(child: OutlinedButton.icon(onPressed: () => launchUrl(Uri.parse('tel:${phone.replaceAll(' ', '')}')),
              icon: const Icon(Icons.call_outlined), label: const Text('Call'))),
          if (phone.isNotEmpty && canGo) const SizedBox(width: 10),
          if (canGo) Expanded(child: OutlinedButton.icon(onPressed: () {
            final Uri u = j['lat'] != null
                ? Uri.parse('https://www.google.com/maps/dir/?api=1&destination=${j['lat']},${j['lng']}&travelmode=driving')
                : (j['mapLink'] ?? '') != '' ? Uri.parse(j['mapLink']) : Uri.parse('https://www.google.com/maps/dir/?api=1&destination=${Uri.encodeComponent(j['address'])}&travelmode=driving');
            launchUrl(u, mode: LaunchMode.externalApplication);
          }, icon: const Icon(Icons.near_me_outlined), label: const Text('Navigate'))),
        ]),
        if (_ymd(_date).compareTo(_ymd(DateTime.now())) > 0) const Padding(padding: EdgeInsets.only(top: 10),
            child: Text('This donor is planned for a later day. It joins your list on that day.', style: TextStyle(color: Brand.ink2, fontSize: 12.5))),
      ]),
    )));
  }

  @override
  Widget build(BuildContext context) {
    final today = _ymd(DateTime.now()), sel = _ymd(_date);
    final when = sel == today ? 'Today' : sel.compareTo(today) < 0 ? 'Past day' : 'Upcoming';
    return Scaffold(
      appBar: AppBar(title: const Text('Schedule')),
      body: RefreshIndicator(
        onRefresh: _load,
        child: ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: [
          Panel(
            padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 6),
            child: Row(children: [
              IconButton(onPressed: () => _shift(-1), icon: const Icon(Icons.chevron_left)),
              Expanded(child: InkWell(
                onTap: () async {
                  final d = await showDatePicker(context: context, initialDate: _date,
                      firstDate: DateTime.now().subtract(const Duration(days: 365)), lastDate: DateTime.now().add(const Duration(days: 180)));
                  if (d != null) { _date = d; _load(); }
                },
                child: Column(children: [
                  Text(DateFormat('EEEE d MMMM').format(_date), style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                  Text(when, style: TextStyle(color: when == 'Today' ? Brand.ok : Brand.ink2, fontSize: 12.5)),
                ]),
              )),
              IconButton(onPressed: () => _shift(1), icon: const Icon(Icons.chevron_right)),
            ]),
          ),
          const SizedBox(height: 12),
          if (_error != null) Text(_error!, style: const TextStyle(color: Brand.bad)),
          if (_jobs == null && _error == null) const Padding(padding: EdgeInsets.all(30), child: Center(child: CircularProgressIndicator())),
          if (_days != null)
            ..._days!.map((d) => Padding(
                  padding: const EdgeInsets.only(bottom: 12),
                  child: Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Row(children: [
                      const Icon(Icons.local_shipping_outlined, color: Brand.primary), const SizedBox(width: 8),
                      Expanded(child: Text('${d['vehicle']?['plateNo'] ?? ''} · ${d['driverName']}', style: const TextStyle(fontWeight: FontWeight.w700))),
                      if (d['status'] == 'Active') const Text('Out now', style: TextStyle(color: Brand.ok, fontWeight: FontWeight.w700)),
                    ]),
                    const SizedBox(height: 6),
                    Text('${_hm(d['startUtc'])} → ${d['endUtc'] == null ? '…' : _hm(d['endUtc'])} · '
                        '${(d['startOdometerKm'] as num?)?.round()} → ${d['endOdometerKm'] == null ? '…' : (d['endOdometerKm'] as num).round()} km',
                        style: const TextStyle(color: Brand.ink2)),
                    if (d['status'] != 'Active')
                      Text('${tr('Driving')} ${_mins(d['drivingMinutes'] as num?)} · ${tr('Stopped')} ${_mins(d['stoppedMinutes'] as num?)} · ${d['collected']} ${tr('collected')}',
                          style: const TextStyle(color: Brand.ink2)),
                  ])),
                )),
          if (_jobs != null && _jobs!.isEmpty) const Panel(child: Text('No collections planned for you on this day.', style: TextStyle(color: Brand.ink2))),
          if (_jobs != null)
            ...statusSections(_jobs!, (j) {
              final e = MapEntry(_jobs!.indexOf(j), j);
              return Padding(
                padding: const EdgeInsets.only(bottom: 10),
                // v0.13.38: a planned donor opens (any day) - details, call and directions
                child: InkWell(
                 borderRadius: BorderRadius.circular(18),
                 onTap: () => _details(j, e.key + 1),
                 child: Panel(
                  padding: const EdgeInsets.all(14),
                  child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Row(children: [
                      Text('${e.key + 1}. ', style: const TextStyle(fontWeight: FontWeight.w700)),
                      Expanded(child: Text('${j['donorName']}', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 15.5))),
                      _chip(j['status']),
                    ]),
                    if ((j['address'] ?? '') != '') Text('${j['address']}', style: const TextStyle(color: Brand.ink2)),
                    if ((j['items'] ?? '') != '') Text('${j['items']}'),
                    if (j['arrivedUtc'] != null) Text('${tr('Arrived')} ${_hm(j['arrivedUtc'])} · ${_mins(j['minutesThere'] as num?)}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                    if ((j['outcomeNote'] ?? '') != '') Text('${j['outcomeNote']}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                  ]),
                 ),
                ),
              );
            }),
        ]),
      ),
    );
  }
}


// =====================================================================================================
// v0.12.3: the day report inside the app (one report, English and Arabic together)
// =====================================================================================================
class FleetReportViewPage extends StatefulWidget {
  final String dayId;
  const FleetReportViewPage({super.key, required this.dayId});
  @override
  State<FleetReportViewPage> createState() => _FleetReportViewPageState();
}

class _FleetReportViewPageState extends State<FleetReportViewPage> {
  final _c = WebViewController();
  bool _loading = true;
  String? _error;

  @override
  void initState() {
    super.initState();
    _c.setJavaScriptMode(JavaScriptMode.unrestricted);
    _load();
  }

  Future<void> _load() async {
    try {
      final html = utf8.decode(await Api.bytes('/api/fleet/days/${widget.dayId}/report'));
      await _c.loadHtmlString(html);
    } catch (e) {
      _error = e.toString();
    }
    if (mounted) setState(() => _loading = false);
  }

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: const Text('Day report')),
        body: _error != null
            ? Padding(padding: const EdgeInsets.all(20), child: Text(_error!, style: const TextStyle(color: Brand.bad)))
            : Stack(children: [WebViewWidget(controller: _c), if (_loading) const Center(child: CircularProgressIndicator())]),
      );
}

// =====================================================================================================
// v0.12.3: my working days, with same-day corrections (outcomes and items) that update the report
// =====================================================================================================
class FleetMyDaysPage extends StatefulWidget {
  const FleetMyDaysPage({super.key});
  @override
  State<FleetMyDaysPage> createState() => _FleetMyDaysPageState();
}

class _FleetMyDaysPageState extends State<FleetMyDaysPage> {
  List<Map<String, dynamic>>? _days;
  String? _error;

  @override
  void initState() { super.initState(); _load(); }

  Future<void> _load() async {
    try {
      final from = _ymd(DateTime.now().subtract(const Duration(days: 45)));
      final r = await Api.get('/api/fleet/days?from=$from&to=${_ymd(DateTime.now())}');
      if (mounted) setState(() => _days = (r as List).map((e) => Map<String, dynamic>.from(e)).toList());
    } catch (e) {
      if (mounted) setState(() => _error = e.toString());
    }
  }

  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: const BrandTitle('My days')),
        body: RefreshIndicator(
          onRefresh: _load,
          child: ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: [
            if (_error != null) Text(_error!, style: const TextStyle(color: Brand.bad)),
            if (_days == null && _error == null) const Padding(padding: EdgeInsets.all(30), child: Center(child: CircularProgressIndicator())),
            if (_days != null && _days!.isEmpty) const Panel(child: Text('No working days yet.', style: TextStyle(color: Brand.ink2))),
            ...?_days?.map((d) => Padding(
                  padding: const EdgeInsets.only(bottom: 10),
                  child: Panel(
                    padding: const EdgeInsets.all(14),
                    // v0.13.30: every day opens - the running one goes to today's donors, a finished one to its review
                    onTap: () async {
                      final live = d['status'] == 'Active' && FleetService.I.day?['id'] == d['id'];
                      await Navigator.push(context, MaterialPageRoute(builder: (_) => live ? const FleetDayPage() : FleetDayReviewPage(dayId: d['id'] as String)));
                      _load();
                    },
                    child: Row(children: [
                      const Icon(Icons.local_shipping_outlined, color: Brand.primary), const SizedBox(width: 12),
                      Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                        Text('${_dayLabel(d['startUtc'])} · ${d['vehicle']?['plateNo'] ?? ''}', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 15.5)),
                        Text('${_hm(d['startUtc'])} → ${d['endUtc'] == null ? '…' : _hm(d['endUtc'])} · ${d['collected']} / ${d['jobsTotal']} ${tr('collected')} · ${d['itemsCollected'] ?? 0} ${tr('items')}',
                            style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                      ])),
                      if (d['status'] == 'Active') const Text('Out now', style: TextStyle(color: Brand.ok, fontWeight: FontWeight.w700)),
                      const Icon(Icons.chevron_right),
                    ]),
                  ),
                )),
          ]),
        ),
      );
}

String _dayLabel(dynamic utc) {
  var t = '${utc ?? ''}';
  if (t.isNotEmpty && !RegExp(r'(Z|[+-]\d\d:?\d\d)$').hasMatch(t)) t = '${t}Z';
  final d = DateTime.tryParse(t)?.toLocal();
  return d == null ? '—' : DateFormat('EEE d MMM').format(d);
}

/// That day or the day before today (the crew may still correct it).
bool _recentDay(dynamic utc) {
  var t = '${utc ?? ''}';
  if (t.isNotEmpty && !RegExp(r'(Z|[+-]\d\d:?\d\d)$').hasMatch(t)) t = '${t}Z';
  final d = DateTime.tryParse(t)?.toLocal();
  if (d == null) return false;
  final now = DateTime.now();
  final y = DateTime(now.year, now.month, now.day).subtract(const Duration(days: 1));
  return !DateTime(d.year, d.month, d.day).isBefore(y);
}


class FleetDayReviewPage extends StatefulWidget {
  final String dayId;
  const FleetDayReviewPage({super.key, required this.dayId});
  @override
  State<FleetDayReviewPage> createState() => _FleetDayReviewPageState();
}

class _FleetDayReviewPageState extends State<FleetDayReviewPage> {
  Map<String, dynamic>? _d;
  String? _error;

  @override
  void initState() { super.initState(); _load(); }

  Future<void> _load() async {
    try {
      final r = Map<String, dynamic>.from(await Api.get('/api/fleet/days/${widget.dayId}') as Map);
      if (mounted) setState(() => _d = r);
    } catch (e) {
      if (mounted) setState(() => _error = e.toString());
    }
  }

  @override
  Widget build(BuildContext context) {
    final d = _d;
    final canFix = d != null && (d['status'] == 'Active' || _recentDay(d['startUtc'])) && FleetService.I.role != 'Helper';
    final jobs = d == null ? const <Map<String, dynamic>>[] : (d['jobs'] as List).map((e) => Map<String, dynamic>.from(e)).toList();
    return Scaffold(
      appBar: AppBar(title: Text(d == null ? tr('Working day') : '${_dayLabel(d['startUtc'])} · ${d['vehicle']?['plateNo'] ?? ''}')),
      body: d == null
          ? Center(child: _error != null ? Text(_error!, style: const TextStyle(color: Brand.bad)) : const CircularProgressIndicator())
          : RefreshIndicator(
              onRefresh: _load,
              child: ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: [
                FilledButton.icon(
                  style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
                  onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => FleetReportViewPage(dayId: widget.dayId))),
                  icon: const Icon(Icons.description_outlined), label: const Text('View the report'),
                ),
                const SizedBox(height: 12),
                FleetRouteMap(data: FleetRouteMap.fromDay(d), height: 200,
                    onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => FleetMapPage(data: FleetRouteMap.fromDay(d), title: tr('Route'))))),
                const SizedBox(height: 12),
                Row(children: [
                  for (final k in ['start', 'end'])
                    if (d[k == 'start' ? 'hasStartPhoto' : 'hasEndPhoto'] == true)
                      Expanded(child: Padding(
                        padding: const EdgeInsetsDirectional.only(end: 8),
                        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                          Text(k == 'start' ? tr('Odometer out') : tr('Odometer in'), style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 12.5)),
                          const SizedBox(height: 4),
                          _NetPhoto('/api/fleet/photo/$k/${widget.dayId}', height: 90),
                          Text('${((k == 'start' ? d['startOdometerKm'] : d['endOdometerKm']) as num?)?.round() ?? '—'} km'
                              '${(k == 'start' ? d['aiStartStatus'] : d['aiEndStatus']) == 'Match' ? '  ✦ ✓' : ''}',
                              style: const TextStyle(color: Brand.ink2, fontSize: 12)),
                        ]),
                      )),
                ]),
                const SizedBox(height: 10),
                Panel(child: Text(canFix
                    ? tr('You can still correct this day\'s donors and items (on that day and the next day). The report updates by itself.')
                    : tr('This day is closed. Ask the supervisor for any correction.'), style: const TextStyle(color: Brand.ink2))),
                const SizedBox(height: 10),
                ...jobs.asMap().entries.map((e) {
                  final j = e.value;
                  return Padding(
                    padding: const EdgeInsets.only(bottom: 10),
                    child: Panel(
                      padding: const EdgeInsets.all(14),
                      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                        Row(children: [
                          Expanded(child: Text('${e.key + 1}. ${j['donorName']}', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 15.5))),
                          _chip(j['status']),
                        ]),
                        Text('${tr('Items')}: ${j['itemsCollected'] ?? 0} · ${tr('rejected')}: ${j['itemsRejected'] ?? 0}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                        if ((j['outcomeNote'] ?? '') != '')
                          Padding(padding: const EdgeInsets.only(top: 4), child: Row(children: [
                            Expanded(child: Text('“${AppLang.isAr ? (j['outcomeNoteAr'] ?? j['outcomeNote']) : j['outcomeNote']}”',
                                style: const TextStyle(fontStyle: FontStyle.italic, fontSize: 13))),
                            if (j['voiceId'] != null) const TarahumAiChip(),
                          ])),
                        // item photos of this stop
                        Builder(builder: (_) {
                          final its = ((d['items'] as List?) ?? const []).where((i) => i['jobId'] == j['id']).map((e) => Map<String, dynamic>.from(e)).toList();
                          if (its.isEmpty) return const SizedBox.shrink();
                          return Padding(
                            padding: const EdgeInsets.only(top: 8),
                            child: SizedBox(height: 118, child: ListView(scrollDirection: Axis.horizontal, children: [
                              for (final i in its)
                                Container(
                                  width: 112, margin: const EdgeInsetsDirectional.only(end: 8),
                                  child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                                    i['hasPhoto'] == true ? _NetPhoto('/api/fleet/photo/item/${i['id']}?thumb=1${i['cropBox'] != null ? '&c=${i['cropBox']}' : ''}', height: 70)
                                        : Container(height: 70, decoration: BoxDecoration(color: Brand.line, borderRadius: BorderRadius.circular(10))),
                                    Text('${i['count']} × ${AppLang.isAr ? (i['categoryAr'] ?? i['category']) : i['category']}', maxLines: 1, overflow: TextOverflow.ellipsis,
                                        style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 12)),
                                    Text(i['condition'] == 'Rejected' ? tr('Rejected') : '${((i['valueLowAed'] as num?) ?? 0).toStringAsFixed(0)} AED',
                                        style: TextStyle(fontSize: 11.5, color: i['condition'] == 'Rejected' ? Brand.bad : Brand.ink2)),
                                  ]),
                                ),
                            ])),
                          );
                        }),
                        if (canFix) ...[
                          const SizedBox(height: 8),
                          Row(children: [
                            Expanded(child: OutlinedButton.icon(
                              onPressed: () async {
                                await Navigator.push(context, MaterialPageRoute(builder: (_) => FleetItemsPage(job: j)));
                                _load();
                              },
                              icon: const Icon(Icons.inventory_2_outlined, size: 18), label: const Text('Items'))),
                            const SizedBox(width: 8),
                            Expanded(child: OutlinedButton.icon(
                              onPressed: () async {
                                await showModalBottomSheet<bool>(context: context, isScrollControlled: true, useSafeArea: true,
                                    builder: (_) => _OutcomeSheet(job: j, onItems: () async {
                                      await Navigator.push(context, MaterialPageRoute(builder: (_) => FleetItemsPage(job: j)));
                                    }));
                                _load();
                              },
                              icon: const Icon(Icons.edit_outlined, size: 18), label: const Text('Outcome'))),
                          ]),
                        ],
                      ]),
                    ),
                  );
                }),
              ]),
            ),
    );
  }
}


/// A photo from the server (signed in), loaded once.
/// v0.17.34: kept on the phone, loaded a few at a time, tap to open full size (see net_photo.dart)
class _NetPhoto extends StatelessWidget {
  final String path;
  final double height;
  const _NetPhoto(this.path, {this.height = 80});
  @override
  Widget build(BuildContext context) => NetPhoto(path, height: height, width: double.infinity);
}


// v0.13.39 (agreed 22 Dec 2026): donors shown in sections by status (under way, waiting, collected, rejected,
// rescheduled / not available, cancelled), each with its count, instead of one mixed list
const _groups = [
  ('Under way', ['Arrived', 'Loading'], Color(0xFF4F46E5)),
  ('Waiting', ['Pending'], Color(0xFFF59E0B)),
  ('Collected', ['Collected'], Color(0xFF16A34A)),
  ('Rejected', ['Rejected'], Color(0xFFEA580C)),
  ('Rescheduled / not available', ['Rescheduled', 'NotAvailable'], Color(0xFF2563EB)),
  ('Cancelled', ['Cancelled'], Color(0xFF64748B)),
];

List<Widget> statusSections(List<Map<String, dynamic>> jobs, Widget Function(Map<String, dynamic> j) card) {
  final out = <Widget>[];
  for (final g in _groups) {
    final list = jobs.where((j) => g.$2.contains(j['status'])).toList();
    if (list.isEmpty) continue;
    out.add(Padding(
      padding: const EdgeInsets.fromLTRB(4, 10, 4, 8),
      child: Row(children: [
        Container(width: 10, height: 10, decoration: BoxDecoration(color: g.$3, shape: BoxShape.circle)),
        const SizedBox(width: 8),
        Text(tr(g.$1), style: TextStyle(fontWeight: FontWeight.w800, fontSize: 15, color: g.$3)),
        const SizedBox(width: 6),
        Container(padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 1),
            decoration: BoxDecoration(color: g.$3.withOpacity(.12), borderRadius: BorderRadius.circular(99)),
            child: Text('${list.length}', style: TextStyle(fontWeight: FontWeight.w800, color: g.$3))),
      ]),
    ));
    out.addAll(list.map(card));
  }
  // anything with a status not in the groups is still shown
  out.addAll(jobs.where((j) => !_groups.any((g) => g.$2.contains(j['status']))).map(card));
  return out;
}


// v0.13.41 (agreed 23 Dec 2026): at the end of the day the driver rates each helper: Good, OK or Poor
Future<void> rateHelpers(BuildContext context, String dayId, List<Map<String, dynamic>> helpers) async {
  final picks = <String, int>{};
  final note = <String, TextEditingController>{for (final h in helpers) '${h['id']}': TextEditingController()};
  await showModalBottomSheet(context: context, isScrollControlled: true, isDismissible: false, showDragHandle: true, builder: (c) => StatefulBuilder(
    builder: (c, set) => SafeArea(child: Padding(
      padding: EdgeInsets.fromLTRB(20, 0, 20, 20 + MediaQuery.of(c).viewInsets.bottom),
      child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
        const Text('How did your helpers work today?', style: TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
        const SizedBox(height: 4),
        const Text('Only the office sees this.', style: TextStyle(color: Brand.ink2)),
        const SizedBox(height: 12),
        for (final h in helpers) ...[
          Text('${h['name']}', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 15)),
          const SizedBox(height: 6),
          Row(children: [
            for (final o in const [(3, 'Good', Color(0xFF16A34A)), (2, 'OK', Color(0xFFD97706)), (1, 'Poor', Color(0xFFDC2626))]) Expanded(child: Padding(
              padding: const EdgeInsets.only(right: 6),
              child: ChoiceChip(
                label: SizedBox(width: double.infinity, child: Text(o.$2, textAlign: TextAlign.center)),
                selected: picks['${h['id']}'] == o.$1,
                selectedColor: o.$3.withOpacity(.18),
                onSelected: (_) => set(() => picks['${h['id']}'] = o.$1),
              ),
            )),
          ]),
          TextField(controller: note['${h['id']}'], decoration: InputDecoration(suffixIcon: MicButton(controller: note['${h['id']}']!), hintText: 'Note (optional)', isDense: true)),
          const SizedBox(height: 14),
        ],
        Row(children: [
          TextButton(onPressed: () => Navigator.pop(c), child: const Text('Skip')),
          const Spacer(),
          FilledButton(onPressed: picks.isEmpty ? null : () async {
            try {
              await Api.post('/api/fleet/day/$dayId/helper-ratings', picks.entries.map((e) => {'helperId': e.key, 'rating': e.value, 'note': note[e.key]!.text.trim().isEmpty ? null : note[e.key]!.text.trim()}).toList());
            } catch (_) {}
            if (c.mounted) Navigator.pop(c);
          }, child: const Text('Save')),
        ]),
      ]),
    )),
  ));
}

/// v0.13.41: the driver's own road fines (after the office confirmed them), with the screenshot
class MyFinesPage extends StatefulWidget {
  const MyFinesPage({super.key});
  @override
  State<MyFinesPage> createState() => _MyFinesPageState();
}

class _MyFinesPageState extends State<MyFinesPage> {
  List<Map<String, dynamic>>? _list;
  String? _error;
  @override
  void initState() { super.initState(); _load(); }
  Future<void> _load() async {
    try {
      final r = await Api.get('/api/fleet/fines');
      if (mounted) setState(() => _list = (r as List).map((e) => Map<String, dynamic>.from(e as Map)).toList());
    } catch (e) { if (mounted) setState(() => _error = e.toString()); }
  }
  @override
  Widget build(BuildContext context) {
    final l = _list;
    final total = l?.fold<num>(0, (a, f) => a + ((f['amountAed'] as num?) ?? 0)) ?? 0;
    final pts = l?.fold<num>(0, (a, f) => a + ((f['blackPoints'] as num?) ?? 0)) ?? 0;
    return Scaffold(
      appBar: AppBar(title: const Text('My road fines')),
      body: RefreshIndicator(onRefresh: _load, child: ListView(padding: const EdgeInsets.all(16), children: [
        if (_error != null) Text(_error!, style: const TextStyle(color: Brand.bad)),
        if (l == null && _error == null) const Padding(padding: EdgeInsets.all(30), child: Center(child: CircularProgressIndicator())),
        if (l != null && l.isEmpty) const Panel(child: Text('No road fines on your record.', style: TextStyle(color: Brand.ink2))),
        if (l != null && l.isNotEmpty) Panel(child: Row(children: [
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('${l.length}', style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800)), Text(tr('fines'), style: const TextStyle(color: Brand.ink2))])),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('AED ${NumberFormat('#,##0').format(total)}', style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800)), Text(tr('Amount'), style: const TextStyle(color: Brand.ink2))])),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('$pts', style: const TextStyle(fontSize: 22, fontWeight: FontWeight.w800)), Text(tr('Black points'), style: const TextStyle(color: Brand.ink2))])),
        ])),
        const SizedBox(height: 10),
        ...?l?.map((f) => Padding(padding: const EdgeInsets.only(bottom: 10), child: Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            Expanded(child: Text('${f['violation'] ?? tr('Road fine')}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15))),
            Text('AED ${NumberFormat('#,##0').format((f['amountAed'] as num?) ?? 0)}', style: const TextStyle(fontWeight: FontWeight.w800, color: Brand.bad)),
          ]),
          const SizedBox(height: 4),
          Text([
            if (f['occurred'] != null) DateFormat('d MMM yyyy, HH:mm').format(DateTime.parse('${f['occurred']}').toUtc().add(const Duration(hours: 4))),
            if ((f['van'] ?? '') != '') '${tr('Van')} ${f['van']}',
            if (((f['blackPoints'] as num?) ?? 0) > 0) '${f['blackPoints']} ${tr('Black points')}',
          ].join(' · '), style: const TextStyle(color: Brand.ink2)),
          if ((f['place'] ?? '') != '') Text('${f['place']}', style: const TextStyle(color: Brand.ink2)),
          if (f['hasPhoto'] == true) ...[const SizedBox(height: 8), _NetPhoto('/api/fleet/fines/${f['id']}/photo', height: 160)],
        ])))),
      ])),
    );
  }
}


/// v0.13.44: to do (not visited yet / at the donor), collected, or not collected (cancelled, rejected, not available, rescheduled)
String _bucket(Map<String, dynamic> j) => switch (j['status']) {
      'Pending' || 'Arrived' || 'Loading' => 'todo',
      'Collected' => 'done',
      _ => 'other',
    };


/// v0.17.41 (asked 29 Dec 2026): ONE list of what the driver still has to answer on the items, donor by donor.
/// Electrical items are tested at the office, not here. Nothing on this list stops the day ending.
class DayItemsCheckPage extends StatefulWidget {
  const DayItemsCheckPage({super.key});
  @override
  State<DayItemsCheckPage> createState() => _DayItemsCheckPageState();
}

class _DayItemsCheckPageState extends State<DayItemsCheckPage> {
  @override
  Widget build(BuildContext context) {
    final f = FleetService.I;
    final d = f.day ?? const <String, dynamic>{};
    final jobs = ((d['jobs'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final att = ((d['attention'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).firstWhere((a) => a['kind'] == 'items', orElse: () => <String, dynamic>{});
    final donors = ((att['donors'] as List?) ?? const []).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    return Scaffold(
      appBar: AppBar(title: Text(tr('Items to check'))),
      body: RefreshIndicator(
        onRefresh: () async { await f.refresh(); if (mounted) setState(() {}); },
        child: ListView(padding: const EdgeInsets.all(16), children: [
          Panel(padding: const EdgeInsets.all(14), child: Text(tr('Open each donor and answer: does it look right (confirm all), and is it the same item on two photos? Electrical items are tested at the office – you do not need to test them. You can end the day at any time; what is left goes to the supervisor.'),
              style: const TextStyle(fontSize: 14, height: 1.4))),
          const SizedBox(height: 12),
          if (donors.isEmpty) Padding(padding: const EdgeInsets.all(24), child: Center(child: Text(tr('All done – nothing left to check.'), style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700, color: Brand.ok)))),
          for (final dn in donors) Card(
            margin: const EdgeInsets.only(bottom: 10),
            child: ListTile(
              contentPadding: const EdgeInsets.symmetric(horizontal: 16, vertical: 6),
              title: Text('${dn['donor'] ?? ''}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
              subtitle: Text([
                if (((dn['toCheck'] as num?) ?? 0) > 0) '${dn['toCheck']} ${tr('to check')}',
                if (((dn['sameItem'] as num?) ?? 0) > 0) '${dn['sameItem']} ${tr('same item on two photos?')}',
              ].join(' · ')),
              trailing: const Icon(Icons.chevron_right),
              onTap: () async {
                final j = jobs.firstWhere((x) => x['id'] == dn['jobId'], orElse: () => <String, dynamic>{});
                if (j.isEmpty) return;
                await Navigator.push(context, MaterialPageRoute(builder: (_) => FleetItemsPage(job: j)));
                await f.refresh();
                if (mounted) setState(() {});
              },
            ),
          ),
        ]),
      ),
    );
  }
}
