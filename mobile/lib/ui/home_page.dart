import 'dart:async';
import 'package:flutter/material.dart' hide Text;
import 't.dart';
import 'package:intl/intl.dart' hide TextDirection;
import 'package:sqflite/sqflite.dart';
import '../app_state.dart';
import '../db.dart';
import '../sync.dart';
import '../trip_service.dart';
import 'camera_page.dart';
import 'consent_page.dart';
import 'approvals_page.dart';
import 'car_setup_page.dart';
import 'live_trip_page.dart';
import 'missed_trip_page.dart';
import 'notifications_page.dart';
import 'onboarding_page.dart';
import '../i18n.dart';
import 'reimbursement_page.dart';
import 'allowance_page.dart';
import 'my_trips_page.dart';
import '../api.dart';
import '../app_update.dart';
import 'portal_page.dart';
import 'trip_start_sheet.dart';
import 'fleet_pages.dart';
import 'team_page.dart';
import 'trip_detail_page.dart';
import 'trip_map.dart';
import 'odometer_capture.dart';
import 'receipt_page.dart';
import 'requests_page.dart';
import 'settings_page.dart';
import 'theme.dart';

class HomePage extends StatefulWidget {
  const HomePage({super.key});
  @override
  State<HomePage> createState() => _HomePageState();
}

class _HomePageState extends State<HomePage> with WidgetsBindingObserver {
  List<Map<String, Object?>> _recent = [];
  Timer? _timer, _inboxTimer;
  bool _syncing = false;
  Map<String, dynamic>? _fuel, _allow;

  Future<void> _loadExtras() async {
    try {
      final f = await Api.get('/api/fuel-account');
      final a = await Api.get('/api/allowance/mine').catchError((_) => null);
      if (!mounted) return;
      setState(() {
        _fuel = f is Map && f['hasCar'] == true ? Map<String, dynamic>.from(f['account'] as Map) : null;
        _allow = a is Map ? Map<String, dynamic>.from(a) : null;
      });
    } catch (_) {}
  }

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    TripService.I.addListener(_refresh);
    AppUpdate.I.check(force: true);
    AppState.I.addListener(_refresh);
    _loadRecent();
    _sync(quiet: true);
    _timer = Timer.periodic(const Duration(minutes: 15), (_) => _sync(quiet: true));
    // new requests / decisions show up within about 2 minutes while the app is open
    _inboxTimer = Timer.periodic(const Duration(minutes: 2), (_) => AppState.I.refreshInbox());
    // Drivers see the location notice once, right after signing in
    WidgetsBinding.instance.addPostFrameCallback((_) async {
      await Future.delayed(const Duration(milliseconds: 600));
      if (mounted && TripService.I.active == null) await Onboarding.ensure(context);
      if (mounted) _loadExtras();
    });
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    TripService.I.removeListener(_refresh);
    AppState.I.removeListener(_refresh);
    _timer?.cancel();
    _inboxTimer?.cancel();
    super.dispose();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (state == AppLifecycleState.resumed) { _sync(quiet: true); AppState.I.refreshInbox(); AppUpdate.I.check(); }
  }

  void _refresh() { if (mounted) setState(() {}); }

  Future<void> _loadRecent() async {
    final d = await LocalDb.db;
    _recent = await d.query('trips', where: "status != 'Active'", orderBy: 'start_utc DESC', limit: 10);
    _refresh();
  }

  Future<void> _sync({bool quiet = false}) async {
    if (_syncing) return;
    setState(() => _syncing = true);
    try {
      final msg = await SyncService.run(quiet: quiet);
      unawaited(Consent.sendPending());
      if (msg != null && mounted) snack(context, msg);
    } catch (e) {
      if (!quiet && mounted) snack(context, e.toString(), error: true);
    } finally {
      await AppState.I.refreshPending();
      await _loadRecent();
      unawaited(_loadExtras());
      if (mounted) setState(() => _syncing = false);
    }
  }

  Future<double?> _lastOdometer(String vehicleId) async {
    final d = await LocalDb.db;
    final local = Sqflite.firstIntValue(await d.rawQuery('SELECT CAST(MAX(confirmed) AS INTEGER) FROM readings WHERE vehicle_id = ?', [vehicleId]));
    final server = (AppState.I.vehicle(vehicleId)?['lastOdometerKm'] as num?)?.toDouble();
    final l = local?.toDouble();
    if (l == null) return server;
    if (server == null) return l;
    return l > server ? l : server;
  }

  Future<String> _saveReading(OdometerCapture c, String vehicleId, String kind, double? lat, double? lng) async {
    final id = uuid.v4();
    await (await LocalDb.db).insert('readings', {
      'id': id, 'vehicle_id': vehicleId, 'kind': kind, 'captured_utc': nowUtc(), 'lat': lat, 'lng': lng,
      'ocr_value': c.ocrValue, 'ocr_conf': c.confidenceName, 'ocr_texts': c.textsJson, 'expected': c.expected,
      'confirmed': c.confirmed, 'photo_path': c.photoPath, 'synced': 0, 'photo_synced': 0,
    });
    return id;
  }

  // ------------------------------------------------------------------ start / stop

  Future<void> _startTrip() async {
    // The staff agreement (with location consent) must be signed before any trip
    if (!await Onboarding.ensure(context, showTour: false, forTrip: true)) return;
    if (!mounted) return;
    if (AppState.I.vehicles.isEmpty) {
      final ok = await Navigator.push<bool>(context, MaterialPageRoute(builder: (_) => const CarSetupPage()));
      if (ok != true) return;
    }
    if (!mounted) return;
    final v = AppState.I.vehicles.length == 1 ? AppState.I.vehicles.first : await _pickVehicle();
    if (v == null || !mounted) return;
    final perm = await TripService.ensurePermission();
    if (perm != null) { if (mounted) snack(context, perm, error: true); return; }
    final posFuture = TripService.currentPosition();
    if (!mounted) return;
    // Official or personal, purpose and destination are asked now, at the start
    final intent = await askTripIntent(context, at: posFuture);
    if (intent == null || !mounted) return;
    final last = await _lastOdometer(v['id']);
    if (!mounted) return;
    final cap = await captureOdometer(context, title: 'Start: odometer', vehicle: v, lastKm: last);
    if (cap == null) return;
    final pos = await posFuture;
    if (pos == null) { if (mounted) snack(context, 'Could not get your location. Try again outside.', error: true); return; }
    final readingId = await _saveReading(cap, v['id'], 'TripStart', pos.latitude, pos.longitude);
    await TripService.I.start(vehicleId: v['id'], readingId: readingId, at: pos, intent: intent);
    if (mounted) snack(context, 'Trip started. Drive safely — you can lock your phone.');
  }

  Future<void> _stopTrip() async {
    final t = TripService.I.active!;
    final v = AppState.I.vehicle(t['vehicle_id'] as String?)!;
    final d = await LocalDb.db;
    final startRow = await d.query('readings', where: 'id = ?', whereArgs: [t['start_reading_id']]);
    final startOdo = startRow.isEmpty ? null : (startRow.first['confirmed'] as num?)?.toDouble();
    final posFuture = TripService.currentPosition();
    if (!mounted) return;
    final cap = await captureOdometer(context, title: 'End: odometer', vehicle: v, lastKm: startOdo, gpsKmSinceLast: TripService.I.kmSoFar);
    if (cap == null) return;
    final pos = await posFuture;
    final readingId = await _saveReading(cap, v['id'], 'TripEnd', pos?.latitude, pos?.longitude);
    final summary = await TripService.I.finish(readingId: readingId, startOdo: startOdo ?? cap.confirmed, endOdo: cap.confirmed, at: pos);
    if (!mounted) return;
    final end = await Navigator.push<TripEnd>(context, MaterialPageRoute(builder: (_) => SummaryPage(summary: summary,
        personal: (t['is_personal'] ?? 0) == 1, purpose: t['purpose'] as String?, fromHome: (t['from_home'] ?? 0) == 1, awayChoice: t['away_choice'] as String?)));
    await TripService.I.confirm(end ?? TripEnd(personal: (t['is_personal'] ?? 0) == 1, purpose: t['purpose'] as String?));
    await AppState.I.refreshPending();
    await _loadRecent();
    _sync(quiet: true);
  }

  Future<Map<String, dynamic>?> _pickVehicle() => showModalBottomSheet<Map<String, dynamic>>(
      context: context,
      builder: (ctx) => SafeArea(child: Column(mainAxisSize: MainAxisSize.min, children: [
            const ListTile(title: Text('Which car?', style: TextStyle(fontWeight: FontWeight.w700))),
            for (final v in AppState.I.vehicles)
              ListTile(leading: const Icon(Icons.directions_car), title: Text('${v['make']} ${v['model']}'), subtitle: Text('${v['plateNumber']}'),
                  onTap: () => Navigator.pop(ctx, v)),
          ])));

  // ------------------------------------------------------------------ UI

  @override
  Widget build(BuildContext context) {
    homeContext = context;
    final s = AppState.I, t = TripService.I;
    final card = s.cards.isEmpty ? null : s.cards.first;
    final status = s.cardStatus.isEmpty ? null : s.cardStatus.first;
    return Scaffold(
      // Logo always in the top right corner (English and Arabic); buttons on the left
      appBar: AppBar(
        toolbarHeight: 64,
        automaticallyImplyLeading: false,
        titleSpacing: 4,
        title: Directionality(
          textDirection: TextDirection.ltr,
          child: Row(children: [
            IconButton(key: AppTour.keys['settings'], icon: const Icon(Icons.settings_outlined),
                onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const SettingsPage()))),
            IconButton(icon: _syncing ? const SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2)) : const Icon(Icons.sync),
                onPressed: () => _sync()),
            KeyedSubtree(key: AppTour.keys['bell'], child: const NotificationBell()),
            const Spacer(),
            Padding(padding: const EdgeInsets.only(right: 10), child: Image.asset('assets/brand/logo.png', height: 36)),
          ]),
        ),
      ),
      body: RefreshIndicator(
        onRefresh: () => _sync(),
        child: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 32), children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(4, 4, 4, 16),
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('${_greeting()}, ${(s.me?['fullName'] as String? ?? '').split(' ').first}',
                  style: const TextStyle(fontSize: 26, fontWeight: FontWeight.w800, letterSpacing: -.6)),
              Text(DateFormat('EEEE, d MMMM').format(DateTime.now()), style: const TextStyle(color: Brand.ink2)),
            ]),
          ),
          const UpdateBanner(),
          const FleetHomeCard(),
          KeyedSubtree(key: AppTour.keys['start'], child: t.running ? _runningCard(t) : _startCard()),
          const SizedBox(height: 14),
          if (_fuel != null) ...[KeyedSubtree(key: AppTour.keys['fuel'], child: _fuelCard(_fuel!)), const SizedBox(height: 14)],
          if (status != null) ...[_usageCard(s, status), const SizedBox(height: 14)],
          Row(children: [
            Expanded(child: KeyedSubtree(key: AppTour.keys['card'], child: _tile(Icons.credit_card, 'Card & top-ups', card == null ? '—' : '${aed(s.balance(status) ?? (card['estimatedBalanceAed'] as num?))} AED',
                card == null ? 'No card assigned' : 'Request a top-up',
                () => Navigator.push(context, MaterialPageRoute(builder: (_) => const RequestsPage()))))),
            const SizedBox(width: 12),
            Expanded(child: KeyedSubtree(key: AppTour.keys['bill'], child: _tile(Icons.receipt_long, 'Fuel bill', 'Add bill', 'Photo of receipt', () async {
              await Navigator.push(context, MaterialPageRoute(builder: (_) => const ReceiptPage()));
              await AppState.I.refreshPending();
              _sync(quiet: true);
            }))),
          ]),
          const SizedBox(height: 12),
          Row(children: [
            Expanded(child: KeyedSubtree(key: AppTour.keys['claim'], child: _tile(Icons.request_quote_outlined, 'Fuel reimbursement', 'Claim',
                'Fuel you paid yourself', () async {
              final ok = await Navigator.push<bool>(context, MaterialPageRoute(builder: (_) => const ReimbursementPage()));
              if (ok == true) _sync(quiet: true);
            }))),
            const SizedBox(width: 12),
            Expanded(child: _tile(Icons.payments_outlined, 'Vehicle allowance',
                _allow == null ? '—' : '${aed(_allow!['amountAed'] as num?)} AED',
                _allow == null ? 'AED 10 per work trip' : '${_allow!['trips']} ${tr('eligible trips')}',
                () => Navigator.push(context, MaterialPageRoute(builder: (_) => const AllowancePage())))),
          ]),
          if (isOfficeRole(s.me?['role'] as String?)) ...[
            const SizedBox(height: 14),
            Panel(
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 14),
              onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const ApprovalsPage())),
              child: const Row(children: [
                Icon(Icons.fact_check_outlined, color: Brand.primary),
                SizedBox(width: 12),
                Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text('Approvals', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                  Text('Top-up requests waiting for you', style: TextStyle(color: Brand.ink2, fontSize: 13)),
                ])),
                Icon(Icons.chevron_right),
              ]),
            ),
            const SizedBox(height: 10),
            Panel(
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 14),
              onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const ManagementPage())),
              child: const Row(children: [
                Icon(Icons.admin_panel_settings_outlined, color: Brand.primary),
                SizedBox(width: 12),
                Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text('Management', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                  Text('Everything in the portal: employees, cars, cards, findings, reports, settings', style: TextStyle(color: Brand.ink2, fontSize: 13)),
                ])),
                Icon(Icons.chevron_right),
              ]),
            ),
            const SizedBox(height: 10),
            Panel(
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 14),
              onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const TeamPage())),
              child: const Row(children: [
                Icon(Icons.groups_outlined, color: Brand.primary),
                SizedBox(width: 12),
                Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text('My team', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                  Text('Card balances, fuel used, locations and trips', style: TextStyle(color: Brand.ink2, fontSize: 13)),
                ])),
                Icon(Icons.chevron_right),
              ]),
            ),
          ],
          const SizedBox(height: 14),
          _syncRow(s),
          if (s.notifications.isNotEmpty) ...[
            const SizedBox(height: 18),
            const SectionTitle('Updates'),
            for (final n in s.notifications.take(4))
              Padding(padding: const EdgeInsets.only(bottom: 8), child: Panel(padding: const EdgeInsets.all(14), child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text('${n['title']}', style: const TextStyle(fontWeight: FontWeight.w600)),
                const SizedBox(height: 2),
                Text('${n['body']}', style: const TextStyle(color: Brand.ink2)),
              ]))),
          ],
          const SizedBox(height: 18),
          Panel(
            onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const MyTripsPage())),
            child: Row(children: [
              Container(width: 44, height: 44, decoration: BoxDecoration(color: Brand.primary.withOpacity(.1), borderRadius: BorderRadius.circular(12)),
                  child: const Icon(Icons.route_outlined, color: Brand.primary)),
              const SizedBox(width: 12),
              const Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text('My trips', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                Text('All your trips · filter by date · add details', style: TextStyle(color: Brand.ink2, fontSize: 13)),
              ])),
              const Icon(Icons.chevron_right, color: Brand.ink2),
            ]),
          ),
          const SizedBox(height: 16),
          Row(children: [
            const Expanded(child: SectionTitle('Recent trips')),
            TextButton.icon(
              key: AppTour.keys['missed'],
              onPressed: TripService.I.active != null ? null : () async {
                final ok = await Navigator.push<bool>(context, MaterialPageRoute(builder: (_) => const MissedTripPage()));
                if (ok == true) _sync(quiet: true);
              },
              icon: const Icon(Icons.add_road, size: 18),
              label: const Text('Add missed trip'),
            ),
          ]),
          if (_recent.isEmpty) const Panel(child: Text('No trips yet. Tap “Start trip” before you drive for work.', style: TextStyle(color: Brand.ink2))),
          for (final r in _recent) _tripRow(r),
        ]),
      ),
    );
  }

  /// Estimated Tarahum fuel in the car and the work kilometres it still covers.
  Widget _fuelCard(Map<String, dynamic> a) {
    double n(String k) => (a[k] as num?)?.toDouble() ?? 0;
    final tank = n('tankLitres'), inCar = n('inCarLitres');
    final pct = tank <= 0 ? 0.0 : (inCar / tank).clamp(0.0, 1.0);
    final color = pct < .15 ? Brand.bad : pct < .35 ? Brand.warn : Brand.ok;
    return Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
      Row(children: [
        const Icon(Icons.local_gas_station_outlined, color: Brand.primary),
        const SizedBox(width: 8),
        const Expanded(child: Text('Tarahum fuel in your car', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16))),
        Container(padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2),
            decoration: BoxDecoration(color: const Color(0xFFEEF2F7), borderRadius: BorderRadius.circular(99)),
            child: const Text('estimate', style: TextStyle(fontSize: 11, color: Brand.ink2))),
      ]),
      const SizedBox(height: 12),
      Row(crossAxisAlignment: CrossAxisAlignment.end, children: [
        Text('${inCar.toStringAsFixed(0)} L', style: const TextStyle(fontSize: 28, fontWeight: FontWeight.w800)),
        const SizedBox(width: 10),
        Expanded(child: Padding(padding: const EdgeInsets.only(bottom: 5),
            child: Text('≈ ${n('workKmLeft').toStringAsFixed(0)} ${tr('km of work driving left')}', style: const TextStyle(color: Brand.ink2)))),
      ]),
      const SizedBox(height: 8),
      ClipRRect(borderRadius: BorderRadius.circular(99),
          child: LinearProgressIndicator(value: pct, minHeight: 10, color: color, backgroundColor: const Color(0xFFE2E8F0))),
      const SizedBox(height: 8),
      Text('${tr('A full')} ${tank.toStringAsFixed(0)} L ${tr('tank covers about')} ${n('fullTankRangeKm').toStringAsFixed(0)} km '
          '(${n('lPer100Km').toStringAsFixed(1)} L/100 km). ${tr('Your actual driving may differ.')}',
          style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
    ]));
  }

  String _greeting() {
    final h = DateTime.now().hour;
    return h < 12 ? 'Good morning' : h < 17 ? 'Good afternoon' : 'Good evening';
  }

  Widget _startCard() => HeroPanel(
        padding: const EdgeInsets.all(22),
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          const Text('GOING OUT FOR WORK?', style: TextStyle(color: Brand.gold2, fontWeight: FontWeight.w800, letterSpacing: 1.6, fontSize: 11.5)),
          const SizedBox(height: 6),
          const Text('Start a trip', style: TextStyle(color: Colors.white, fontSize: 24, fontWeight: FontWeight.w800, letterSpacing: -.4)),
          const SizedBox(height: 4),
          const Text('Scan the odometer to start. The app records the route by itself.', style: TextStyle(color: Color(0xFFB9C5EA))),
          const SizedBox(height: 18),
          FilledButton.icon(
            onPressed: _startTrip, icon: const Icon(Icons.play_arrow_rounded, size: 28),
            style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(60), backgroundColor: Colors.white, foregroundColor: Brand.navy),
            label: const Text('Start trip', style: TextStyle(fontSize: 18)),
          ),
        ]),
      );

  Widget _runningCard(TripService t) {
    final start = DateTime.tryParse(t.active!['start_utc'] as String? ?? '')?.toLocal();
    final mins = start == null ? 0 : DateTime.now().difference(start).inMinutes;
    return HeroPanel(
      child: Padding(
        padding: EdgeInsets.zero,
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          const Row(children: [
            Icon(Icons.circle, color: Color(0xFF34D399), size: 12), SizedBox(width: 8),
            Text('Trip running', style: TextStyle(color: Colors.white, fontWeight: FontWeight.w700, fontSize: 16)),
          ]),
          const SizedBox(height: 12),
          Row(children: [
            _big('${km1(t.liveKm)} km', 'GPS distance'),
            const SizedBox(width: 24),
            _big('${mins ~/ 60}h ${mins % 60}m', 'since ${start == null ? '' : DateFormat.Hm().format(start)}'),
            const SizedBox(width: 24),
            _big(t.speedNow == null ? '—' : t.speedNow!.toStringAsFixed(0), 'km/h now'),
            const SizedBox(width: 24),
            _big(t.topSpeed > 0 ? t.topSpeed.toStringAsFixed(0) : '—', 'top km/h'),
          ]),
          if ((t.active!['start_place'] as String?) != null) ...[
            const SizedBox(height: 10),
            Text('From ${t.active!['start_place']}${t.stops.isEmpty ? '' : ' → ${t.stops.map((s) => s['place'] ?? 'Stop').join(' → ')}'}',
                style: const TextStyle(color: Colors.white70)),
          ],
          const SizedBox(height: 14),
          OutlinedButton.icon(
            onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => LiveTripPage(onStop: _stopTrip))),
            icon: const Icon(Icons.map_outlined), label: const Text('Open live map'),
            style: OutlinedButton.styleFrom(foregroundColor: Colors.white, side: const BorderSide(color: Colors.white38), minimumSize: const Size.fromHeight(48)),
          ),
          const SizedBox(height: 10),
          FilledButton.icon(
            onPressed: _stopTrip, icon: const Icon(Icons.stop_rounded, size: 28),
            style: FilledButton.styleFrom(backgroundColor: Brand.bad, minimumSize: const Size.fromHeight(58)),
            label: const Text('Stop trip', style: TextStyle(fontSize: 18)),
          ),
          TextButton(
            onPressed: () async {
              final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
                title: const Text('Cancel this trip?'), content: const Text('Use this only if you started a trip by mistake. Nothing will be saved.'),
                actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Keep trip')),
                  TextButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Cancel trip', style: TextStyle(color: Brand.bad)))]));
              if (ok == true) await TripService.I.cancel();
            },
            child: const Text('Started by mistake?', style: TextStyle(color: Colors.white60)),
          ),
        ]),
      ),
    );
  }

  /// Card balance + fuel used by trips since the last top-up and this month.
  Widget _usageCard(AppState s, Map<String, dynamic> c) {
    final since = s.usage(c), month = s.usage(c, month: true);
    final last = ((c['lastTopUpAed'] as num?) ?? 0).toDouble();
    final pct = last > 0 ? (since['cost']! / last).clamp(0.0, 1.0) : 0.0;
    final low = c['lowBalance'] == true;
    return HeroPanel(
      gradient: low
          ? const LinearGradient(begin: Alignment.topLeft, end: Alignment.bottomRight, colors: [Color(0xFF3B0D0D), Color(0xFF991B1B)])
          : const LinearGradient(begin: Alignment.topLeft, end: Alignment.bottomRight, colors: [Color(0xFF0D1B42), Color(0xFF1E3A8A), Color(0xFF2B4DB3)]),
      padding: const EdgeInsets.all(18),
      child: Padding(
        padding: EdgeInsets.zero,
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            Text('${c['provider'] ?? 'ENOC'} ••${c['cardLast4']}', style: const TextStyle(color: Colors.white70, fontWeight: FontWeight.w600)),
            const Spacer(),
            if (low) Container(padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2), decoration: BoxDecoration(color: Colors.white24, borderRadius: BorderRadius.circular(99)),
                child: const Text('Low balance', style: TextStyle(color: Colors.white, fontSize: 12))),
          ]),
          const SizedBox(height: 6),
          Text('${aed(s.balance(c))} AED', style: const TextStyle(color: Colors.white, fontSize: 30, fontWeight: FontWeight.w800)),
          const Text('card balance (top-ups minus fuel bills)', style: TextStyle(color: Colors.white60, fontSize: 12)),
          const SizedBox(height: 12),
          ClipRRect(borderRadius: BorderRadius.circular(99), child: LinearProgressIndicator(value: pct, minHeight: 6,
              backgroundColor: Colors.white24, valueColor: const AlwaysStoppedAnimation(Brand.gold2))),
          const SizedBox(height: 12),
          Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Expanded(child: _usage('Used since top-up', since, last > 0 ? 'of ${aed(last)} AED loaded' : null)),
            const SizedBox(width: 12),
            Expanded(child: _usage('This month', month, null)),
          ]),
        ]),
      ),
    );
  }

  Widget _usage(String label, Map<String, double> u, String? extra) => Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text(label, style: const TextStyle(color: Colors.white60, fontSize: 12)),
        Text('${aed(u['cost'])} AED', style: const TextStyle(color: Colors.white, fontSize: 18, fontWeight: FontWeight.w700)),
        Text('${u['trips']!.toStringAsFixed(0)} trips · ${u['km']!.toStringAsFixed(0)} km · ${u['litres']!.toStringAsFixed(1)} L',
            style: const TextStyle(color: Colors.white70, fontSize: 12)),
        if (extra != null) Text(extra, style: const TextStyle(color: Colors.white54, fontSize: 11)),
      ]);

  Widget _big(String v, String l) => Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text(v, style: const TextStyle(color: Colors.white, fontSize: 22, fontWeight: FontWeight.w700)),
        Text(l, style: const TextStyle(color: Colors.white60, fontSize: 12)),
      ]);

  Widget _tile(IconData icon, String label, String value, String sub, VoidCallback onTap) => Panel(
        onTap: onTap, padding: const EdgeInsets.all(16),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Container(width: 40, height: 40, decoration: BoxDecoration(color: Brand.soft, borderRadius: BorderRadius.circular(12)),
              child: Icon(icon, color: Brand.primary, size: 22)),
          const SizedBox(height: 12),
          Text(label, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
          Text(value, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700)),
          Text(sub, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
        ]),
      );

  Widget _syncRow(AppState s) {
    final last = s.lastSync == null ? 'never' : DateFormat('d MMM, HH:mm').format(s.lastSync!);
    return Panel(
      padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
      onTap: () => _sync(),
      child: Row(children: [
        Icon(s.pending == 0 ? Icons.cloud_done_outlined : Icons.cloud_upload_outlined, color: s.pending == 0 ? Brand.ok : Brand.warn),
        const SizedBox(width: 12),
        Expanded(child: Text(s.pending == 0 ? 'All data sent · last sync $last' : '${s.pending} item(s) waiting to send · tap to send now',
            style: const TextStyle(color: Brand.ink2))),
      ]),
    );
  }

  Widget _tripRow(Map<String, Object?> r) {
    final start = DateTime.tryParse(r['start_utc'] as String? ?? '')?.toLocal();
    final km = (r['odo_km'] as num?)?.toDouble() ?? (r['gps_km'] as num?)?.toDouble();
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Panel(
        padding: const EdgeInsets.all(14),
        onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => TripDetailPage(trip: r))),
        child: Row(children: [
          Container(width: 42, height: 42, decoration: BoxDecoration(color: Brand.soft, borderRadius: BorderRadius.circular(12)),
              child: const Icon(Icons.route_outlined, color: Brand.primary)),
          const SizedBox(width: 12),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('${r['start_place'] ?? 'Start'} → ${r['end_place'] ?? 'End'}', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w600)),
            Text('${start == null ? '' : DateFormat('d MMM, HH:mm').format(start)} · ${km1(km)} km · ${aed(r['cost'] as num?)} AED', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
          ])),
          Icon((r['synced'] as int? ?? 0) == 1 ? Icons.cloud_done : Icons.cloud_queue, size: 18, color: (r['synced'] as int? ?? 0) == 1 ? Brand.ok : Brand.ink2),
        ]),
      ),
    );
  }
}

/// Shown after "Stop trip": the driver checks and confirms. Purpose is one optional tap.
class SummaryPage extends StatefulWidget {
  final Map<String, dynamic> summary;
  final bool personal;
  final String? purpose;
  final bool fromHome;
  final String? awayChoice;
  const SummaryPage({super.key, required this.summary, this.personal = false, this.purpose, this.fromHome = false, this.awayChoice});
  @override
  State<SummaryPage> createState() => _SummaryPageState();
}

class _SummaryPageState extends State<SummaryPage> {
  late bool _personal = widget.personal;
  late String? _purpose = _initialPurpose();
  late final _other = TextEditingController(text: (widget.purpose ?? '').startsWith('Other work: ') ? widget.purpose!.substring(12) : '');
  bool? _toHome;
  static const purposes = tripPurposes;

  String? _initialPurpose() {
    final p = widget.purpose;
    if (p == null || p == 'Personal') return null;
    if (p.startsWith('Other work')) return 'Other work';
    return purposes.contains(p) ? p : null;
  }

  /// "Other work" carries what the driver wrote, e.g. "Other work: donation delivery to Al Quoz".
  String? get _result => _personal ? 'Personal' : _purpose == 'Other work' && _other.text.trim().isNotEmpty ? 'Other work: ${_other.text.trim()}' : _purpose;
  bool get _notWork => widget.awayChoice == 'NotWork';
  bool get _back => widget.awayChoice == 'ToTarahum';
  bool get _ready => _personal || _notWork || _back || (_purpose != null && (!widget.fromHome || _toHome != null));

  @override
  Widget build(BuildContext context) {
    final s = widget.summary;
    final route = [s['startPlace'], ...(s['stops'] as List), s['endPlace']].join('  →  ');
    return PopScope(
      canPop: false,
      child: Scaffold(
        appBar: AppBar(title: const Text('Trip summary'), automaticallyImplyLeading: false),
        body: ListView(padding: const EdgeInsets.all(16), children: [
          ClipRRect(
            borderRadius: BorderRadius.circular(18),
            child: SizedBox(height: 260, child: TripMap(
              points: (s['points'] as List?)?.cast() ?? const [], showEnd: true,
              stops: ((s['stopPoints'] as List?) ?? const []).map((p) => MapStop((p['lat'] as num).toDouble(), (p['lng'] as num).toDouble(), p['place'] as String?)).toList(),
            )),
          ),
          const SizedBox(height: 12),
          Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            const Text('Route', style: TextStyle(color: Brand.ink2, fontSize: 12)),
            const SizedBox(height: 4),
            Text(route, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w600, height: 1.4)),
          ])),
          const SizedBox(height: 12),
          Row(children: [
            Expanded(child: _fig('${km1(s['km'])} km', 'Distance')),
            const SizedBox(width: 10),
            Expanded(child: _fig('${km1(s['litres'])} L', 'Fuel')),
            const SizedBox(width: 10),
            Expanded(child: _fig('${aed(s['cost'])}', 'AED')),
          ]),
          const SizedBox(height: 10),
          Row(children: [
            Expanded(child: _fig(s['maxSpeed'] == null ? '—' : '${(s['maxSpeed'] as num).toStringAsFixed(0)} km/h', 'Top speed')),
            const SizedBox(width: 10),
            Expanded(child: _fig(s['avgSpeed'] == null ? '—' : '${(s['avgSpeed'] as num).toStringAsFixed(0)} km/h', 'Average while moving')),
          ]),
          const SizedBox(height: 10),
          Text('Odometer ${km1(s['odoKm'])} km · GPS ${km1(s['gpsKm'])} km · ${km1(s['l100'])} L/100 km · ${aed(s['price'])} AED/L',
              style: const TextStyle(color: Brand.ink2, fontSize: 13)),
          if (s['mismatch'] == true) ...[
            const SizedBox(height: 12),
            Container(padding: const EdgeInsets.all(12), decoration: BoxDecoration(color: const Color(0xFFFFFBEB), borderRadius: BorderRadius.circular(12), border: Border.all(color: const Color(0xFFFDE68A))),
                child: const Text('The odometer and GPS distances are quite different. If you typed a reading, please make sure it matches the photo. Your manager may ask about it.',
                    style: TextStyle(color: Color(0xFF78350F)))),
          ],
          const SizedBox(height: 20),
          SegmentedButton<bool>(
            segments: const [
              ButtonSegment(value: false, icon: Icon(Icons.business_center_outlined), label: Text('Tarahum work')),
              ButtonSegment(value: true, icon: Icon(Icons.person_outline), label: Text('Personal')),
            ],
            selected: {_personal},
            onSelectionChanged: (v) => setState(() => _personal = v.first),
          ),
          if (!_personal && _notWork) ...[
            const SizedBox(height: 14),
            const Text('Not going to work: Tarahum covers the distance from where you started back to Tarahum. Anything beyond that is personal.',
                style: TextStyle(color: Brand.ink2)),
          ],
          if (!_personal && _back) ...[
            const SizedBox(height: 14),
            const Text('Back to Tarahum: the whole trip is covered by Tarahum.', style: TextStyle(color: Brand.ink2)),
          ],
          if (!_personal && !_notWork && !_back) ...[
            const SizedBox(height: 16),
            const Text('Purpose', style: TextStyle(fontWeight: FontWeight.w600)),
            const SizedBox(height: 8),
            Wrap(spacing: 8, runSpacing: 8, children: [
              for (final p in purposes) ChoiceChip(label: Text(p), selected: _purpose == p, onSelected: (sel) => setState(() => _purpose = sel ? p : null)),
            ]),
            if (_purpose == 'Other work') ...[
              const SizedBox(height: 10),
              TextField(controller: _other, maxLines: 2, maxLength: 150,
                  decoration: InputDecoration(labelText: tr('What was the trip for? (optional)'), hintText: tr('e.g. Donation delivery to a family in Al Quoz'))),
            ],
            if (widget.fromHome) ...[
            const SizedBox(height: 16),
            const Text('Where does the trip end?', style: TextStyle(fontWeight: FontWeight.w600)),
            const SizedBox(height: 8),
            Wrap(spacing: 8, runSpacing: 8, children: [
              ChoiceChip(avatar: const Icon(Icons.apartment, size: 18), label: const Text('Tarahum or a work place'),
                  selected: _toHome == false, onSelected: (_) => setState(() => _toHome = false)),
              ChoiceChip(avatar: const Icon(Icons.home_outlined, size: 18), label: const Text('Home'),
                  selected: _toHome == true, onSelected: (_) => setState(() => _toHome = true)),
            ]),
            if (_toHome == true) ...[
              const SizedBox(height: 6),
              const Text('The drive home counts as work up to the distance back to Tarahum; any extra is personal.',
                  style: TextStyle(color: Brand.ink2, fontSize: 12)),
            ],
            ],
          ],
          const SizedBox(height: 28),
          FilledButton(
              onPressed: _ready ? () => Navigator.pop(context, TripEnd(personal: _personal, purpose: (_notWork || _back) && !_personal ? widget.purpose : _result, toHome: !_personal && widget.fromHome && _toHome == true)) : null,
              style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(58)),
              child: const Text('Confirm trip', style: TextStyle(fontSize: 18))),
        ]),
      ),
    );
  }

  Widget _fig(String v, String l) => Panel(padding: const EdgeInsets.all(14), child: Column(children: [
        Text(v, style: const TextStyle(fontSize: 20, fontWeight: FontWeight.w700)),
        Text(l, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
      ]));
}
