import 'dart:typed_data';
import 'package:flutter/material.dart' hide Text;
import 'package:intl/intl.dart';
import 'package:latlong2/latlong.dart';
import 't.dart';
import '../api.dart';
import '../app_state.dart';
import '../i18n.dart';
import '../geo.dart';
import 'approvals_page.dart';
import 'my_trips_page.dart';
import 'theme.dart';
import 'trip_map.dart';
import 'mic_button.dart';

DateTime? _utc(dynamic v) {
  if (v == null) return null;
  final s = '$v';
  return DateTime.tryParse(s.endsWith('Z') || s.contains('+') ? s : '${s}Z')?.toLocal();
}

String _ago(DateTime t) {
  final d = DateTime.now().difference(t);
  if (d.inMinutes < 1) return 'just now';
  if (d.inMinutes < 60) return '${d.inMinutes} min ago';
  if (d.inHours < 24) return '${d.inHours} h ago';
  return DateFormat('d MMM, HH:mm').format(t);
}

/// Managers: their staff's card balance, fuel usage, where they are while driving, and trip history.
class TeamPage extends StatefulWidget {
  const TeamPage({super.key});
  @override
  State<TeamPage> createState() => _TeamPageState();
}

class _TeamPageState extends State<TeamPage> {
  List<Map<String, dynamic>>? _all;
  String? _error;
  bool _onlyMine = true;
  final _q = TextEditingController();

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final l = await Api.get('/api/reports/team') as List;
      final list = l.map((e) => Map<String, dynamic>.from(e as Map)).toList();
      setState(() { _all = list; _error = null; if (!list.any((p) => p['direct'] == true)) _onlyMine = false; });
    } catch (e) {
      setState(() => _error = '$e');
    }
  }

  @override
  Widget build(BuildContext context) {
    final all = _all;
    final hasOthers = all != null && all.any((p) => p['direct'] != true);
    final hasMine = all != null && all.any((p) => p['direct'] == true);
    final q = _q.text.trim().toLowerCase();
    final shown = all?.where((p) => (!_onlyMine || p['direct'] == true) &&
        (q.isEmpty || '${p['fullName']} ${p['employeeNo']}'.toLowerCase().contains(q))).toList();
    final driving = shown?.where((p) => p['live'] != null).length ?? 0;
    return Scaffold(
      appBar: AppBar(title: const Text('My team'), actions: [
        IconButton(icon: const Icon(Icons.fact_check_outlined), tooltip: 'Approvals',
            onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const ApprovalsPage()))),
      ]),
      body: RefreshIndicator(
        onRefresh: _load,
        child: all == null
            ? ListView(children: [
                const SizedBox(height: 120),
                Center(child: _error == null ? const CircularProgressIndicator() : Padding(padding: const EdgeInsets.all(24), child: Text(_error!, textAlign: TextAlign.center))),
              ])
            : ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: [
                if (hasMine && hasOthers) ...[
                  SegmentedButton<bool>(
                    segments: const [
                      ButtonSegment(value: true, label: Text('My team')),
                      ButtonSegment(value: false, label: Text('Everyone')),
                    ],
                    selected: {_onlyMine},
                    onSelectionChanged: (v) => setState(() => _onlyMine = v.first),
                  ),
                  const SizedBox(height: 10),
                ],
                TextField(controller: _q, onChanged: (_) => setState(() {}),
                    decoration: InputDecoration(hintText: tr('Search name or employee ID'), prefixIcon: const Icon(Icons.search))),
                const SizedBox(height: 10),
                Text(driving > 0 ? '${shown!.length} people · $driving driving now' : '${shown!.length} people',
                    style: const TextStyle(color: Brand.ink2)),
                const SizedBox(height: 8),
                if (shown.isEmpty) const Panel(child: Text('Nobody to show.', style: TextStyle(color: Brand.ink2))),
                for (final p in shown) Padding(padding: const EdgeInsets.only(bottom: 8), child: _row(p)),
              ]),
      ),
    );
  }

  Widget _row(Map<String, dynamic> p) {
    final cards = (p['cards'] as List?) ?? const [];
    final card = cards.isEmpty ? null : Map<String, dynamic>.from(cards.first as Map);
    final live = p['live'] as Map?;
    final last = p['lastTrip'] as Map?;
    final lastAt = _utc(last?['endUtc'] ?? last?['startUtc']);
    final initials = '${p['fullName']}'.split(' ').where((w) => w.isNotEmpty).take(2).map((w) => w[0]).join().toUpperCase();
    return Panel(
      padding: const EdgeInsets.all(14),
      onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => TeamMemberPage(member: p))),
      child: Row(children: [
        CircleAvatar(radius: 22, backgroundColor: live != null ? const Color(0xFFDCFCE7) : Brand.soft,
            child: Text(initials, style: TextStyle(color: live != null ? Brand.ok : Brand.primary, fontWeight: FontWeight.w800))),
        const SizedBox(width: 12),
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('${p['fullName']}', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w700)),
          Text('${p['employeeNo']}${p['jobTitle'] == null ? '' : ' · ${p['jobTitle']}'}', maxLines: 1, overflow: TextOverflow.ellipsis,
              style: const TextStyle(color: Brand.ink2, fontSize: 12)),
          const SizedBox(height: 4),
          if (live != null)
            Text('Driving now · ${(live['speedKmh'] as num?)?.round() ?? 0} km/h', style: const TextStyle(color: Brand.ok, fontSize: 12, fontWeight: FontWeight.w700))
          else if (lastAt != null)
            Text('Last trip ${_ago(lastAt)}${last?['endPlace'] == null ? '' : ' · ${last!['endPlace']}'}', maxLines: 1, overflow: TextOverflow.ellipsis,
                style: const TextStyle(color: Brand.ink2, fontSize: 12))
          else
            const Text('No trips yet', style: TextStyle(color: Brand.ink2, fontSize: 12)),
        ])),
        const SizedBox(width: 8),
        Column(crossAxisAlignment: CrossAxisAlignment.end, children: [
          if (card != null) ...[
            Text('${aed(card['balanceAed'] as num?)}', style: TextStyle(fontWeight: FontWeight.w800, color: card['lowBalance'] == true ? Brand.bad : Brand.ink)),
            const Text('AED left', style: TextStyle(color: Brand.ink2, fontSize: 11)),
          ] else
            const Text('No card', style: TextStyle(color: Brand.ink2, fontSize: 12)),
          if ((p['openFindings'] as num? ?? 0) > 0)
            Padding(padding: const EdgeInsets.only(top: 4), child: Text('${p['openFindings']} to check', style: const TextStyle(color: Brand.warn, fontSize: 11, fontWeight: FontWeight.w700))),
        ]),
      ]),
    );
  }
}

/// One staff member: card balance & usage, live position or last known place, and their trips with routes.
class TeamMemberPage extends StatefulWidget {
  final Map<String, dynamic> member;
  const TeamMemberPage({super.key, required this.member});
  @override
  State<TeamMemberPage> createState() => _TeamMemberPageState();
}

class _TeamMemberPageState extends State<TeamMemberPage> {
  List<Map<String, dynamic>>? _trips;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    final from = DateTime.now().toUtc().subtract(const Duration(days: 60)).toIso8601String();
    try {
      final r = await Api.get('/api/trips?employeeId=${widget.member['id']}&from=$from&pageSize=60') as Map;
      setState(() => _trips = (r['items'] as List).map((e) => Map<String, dynamic>.from(e as Map)).toList());
    } catch (_) {
      setState(() => _trips = []);
    }
  }

  @override
  Widget build(BuildContext context) {
    final p = widget.member;
    final cards = (p['cards'] as List?) ?? const [];
    final live = p['live'] as Map?;
    final last = p['lastTrip'] as Map?;
    final pos = live != null
        ? LatLng((live['lat'] as num).toDouble(), (live['lng'] as num).toDouble())
        : (last?['lat'] != null ? LatLng((last!['lat'] as num).toDouble(), (last['lng'] as num).toDouble()) : null);
    return Scaffold(
      appBar: AppBar(title: Text('${p['fullName']}', maxLines: 1, overflow: TextOverflow.ellipsis)),
      body: RefreshIndicator(
        onRefresh: _load,
        child: ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: [
          if (pos != null) ...[
            ClipRRect(
              borderRadius: BorderRadius.circular(20),
              child: SizedBox(height: 220, child: TripMap(points: const [], current: pos)),
            ),
            const SizedBox(height: 6),
            Text(
              live != null
                  ? 'Driving now · updated ${_ago(_utc(live['utc']) ?? DateTime.now())}'
                  : 'Last known place: ${last?['endPlace'] ?? last?['startPlace'] ?? '—'} · ${_ago(_utc(last?['endUtc'] ?? last?['startUtc']) ?? DateTime.now())}',
              style: TextStyle(color: live != null ? Brand.ok : Brand.ink2, fontWeight: live != null ? FontWeight.w700 : FontWeight.w400),
            ),
            const Text('Location is only recorded during work trips.', style: TextStyle(color: Brand.ink2, fontSize: 12)),
            const SizedBox(height: 14),
          ],
          for (final c in cards) ...[_cardPanel(Map<String, dynamic>.from(c as Map)), const SizedBox(height: 12)],
          if (cards.isEmpty) const Panel(child: Text('No fuel card assigned.', style: TextStyle(color: Brand.ink2))),
          const SizedBox(height: 6),
          Row(children: [
            Expanded(child: _fig('${p['monthTrips']}', 'trips this month')),
            const SizedBox(width: 10),
            Expanded(child: _fig('${km1(p['monthKm'] as num?)}', 'km this month')),
            const SizedBox(width: 10),
            Expanded(child: _fig(aed(p['monthCostAed'] as num?), 'AED used')),
          ]),
          const SizedBox(height: 18),
          const SectionTitle('Trips (last 60 days)'),
          if (_trips == null) const Center(child: Padding(padding: EdgeInsets.all(20), child: CircularProgressIndicator())),
          if (_trips != null && _trips!.isEmpty) const Panel(child: Text('No trips in the last 60 days.', style: TextStyle(color: Brand.ink2))),
          for (final t in _trips ?? const <Map<String, dynamic>>[]) Padding(padding: const EdgeInsets.only(bottom: 8), child: _tripRow(t)),
        ]),
      ),
    );
  }

  Widget _cardPanel(Map<String, dynamic> c) => HeroPanel(
        padding: const EdgeInsets.all(18),
        gradient: c['lowBalance'] == true
            ? const LinearGradient(colors: [Color(0xFF3B0D0D), Color(0xFF991B1B)])
            : Brand.heroGradient,
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('${c['provider'] ?? 'ENOC'} ••${c['cardLast4']}', style: const TextStyle(color: Colors.white70, fontWeight: FontWeight.w600)),
          const SizedBox(height: 4),
          Text('${aed(c['balanceAed'] as num?)} AED', style: const TextStyle(color: Colors.white, fontSize: 28, fontWeight: FontWeight.w800)),
          const Text('available on the card', style: TextStyle(color: Colors.white60, fontSize: 12)),
          const SizedBox(height: 12),
          Row(children: [
            Expanded(child: _mini('Last top-up', '${aed(c['lastTopUpAed'] as num?)} AED')),
            Expanded(child: _mini('Used by trips since', '${aed(c['tripCostSinceTopUpAed'] as num?)} AED')),
            Expanded(child: _mini('Fuel bills since', '${aed(c['billsSinceTopUpAed'] as num?)} AED')),
          ]),
        ]),
      );

  Widget _mini(String l, String v) => Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text(l, style: const TextStyle(color: Colors.white60, fontSize: 11)),
        Text(v, style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w700)),
      ]);

  Widget _fig(String v, String l) => Panel(padding: const EdgeInsets.all(12), child: Column(children: [
        Text(v, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
        Text(l, textAlign: TextAlign.center, style: const TextStyle(color: Brand.ink2, fontSize: 11)),
      ]));

  Widget _tripRow(Map<String, dynamic> t) {
    final start = _utc(t['startUtc']);
    final flags = (t['openFlags'] as num?) ?? 0;
    return Panel(
      padding: const EdgeInsets.all(14),
      onTap: () => Navigator.push(context, MaterialPageRoute(builder: (_) => ServerTripPage(tripId: '${t['id']}', title: '${widget.member['fullName']}'))),
      child: Row(children: [
        Container(width: 42, height: 42, decoration: BoxDecoration(color: Brand.soft, borderRadius: BorderRadius.circular(12)),
            child: const Icon(Icons.route_outlined, color: Brand.primary)),
        const SizedBox(width: 12),
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('${t['startPlace'] ?? 'Start'} → ${t['endPlace'] ?? 'End'}', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontWeight: FontWeight.w600)),
          Text('${start == null ? '' : DateFormat('d MMM, HH:mm').format(start)} · ${km1(t['finalDistanceKm'] as num?)} km · ${aed(t['estimatedCostAed'] as num?)} AED',
              style: const TextStyle(color: Brand.ink2, fontSize: 12)),
        ])),
        if (flags > 0) Container(
          padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
          decoration: BoxDecoration(color: const Color(0xFFFFFBEB), borderRadius: BorderRadius.circular(99)),
          child: Text('$flags', style: const TextStyle(color: Brand.warn, fontWeight: FontWeight.w800)),
        ),
        const Icon(Icons.chevron_right),
      ]),
    );
  }
}

/// A trip from the office server: route on the map, figures and findings.
class ServerTripPage extends StatefulWidget {
  final String tripId, title;
  const ServerTripPage({super.key, required this.tripId, required this.title});
  @override
  State<ServerTripPage> createState() => _ServerTripPageState();
}

class _ServerTripPageState extends State<ServerTripPage> {
  Map<String, dynamic>? _d;
  String? _error;

  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  void _load() {
    Api.get('/api/trips/${widget.tripId}').then((v) {
      if (mounted) setState(() => _d = Map<String, dynamic>.from(v as Map));
    }).catchError((e) {
      if (mounted) setState(() => _error = '$e');
    });
  }

  /// Missed trip added later by the driver: approve (counts as work) or reject (with a reason).
  Future<void> _decide(bool accept) async {
    final note = TextEditingController();
    final ok = await showDialog<bool>(context: context, builder: (c) => AlertDialog(
      title: Text(accept ? 'Approve as work trip' : 'Reject this trip'),
      content: TextField(controller: note, decoration: InputDecoration(suffixIcon: MicButton(controller: note), labelText: tr(accept ? 'Note (optional)' : 'Reason for rejecting'))),
      actions: [
        TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(accept ? 'Approve' : 'Reject')),
      ],
    ));
    if (ok != true) return;
    setState(() => _busy = true);
    try {
      await Api.post('/api/trips/${widget.tripId}/review', {'accept': accept, 'note': note.text.trim().isEmpty ? null : note.text.trim()});
      if (mounted) snack(context, accept ? 'Approved' : 'Rejected');
      _load();
    } on ApiException catch (e) {
      if (mounted) snack(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final d = _d;
    if (d == null) {
      return Scaffold(appBar: AppBar(title: Text(widget.title)),
          body: Center(child: _error == null ? const CircularProgressIndicator() : Text(_error!)));
    }
    final t = Map<String, dynamic>.from(d['trip'] as Map);
    final track = ((d['track'] ?? d['points'] ?? const []) as List).map((e) {
      final m = e as Map;
      return TrackPoint(_utc(m['t']) ?? DateTime.now(), (m['lat'] as num).toDouble(), (m['lng'] as num).toDouble(), (m['acc'] as num?)?.toDouble());
    }).toList();
    final stops = ((t['stops'] ?? d['stops'] ?? const []) as List).map((e) {
      final m = e as Map;
      return MapStop((m['lat'] as num).toDouble(), (m['lng'] as num).toDouble(), (m['placeName'] ?? m['place']) as String?);
    }).toList();
    final flags = ((d['flags'] ?? const []) as List).map((e) => Map<String, dynamic>.from(e as Map)).toList();
    final start = _utc(t['startUtc']), end = _utc(t['endUtc']);
    return Scaffold(
      appBar: AppBar(title: Text(widget.title, maxLines: 1, overflow: TextOverflow.ellipsis)),
      body: ListView(padding: const EdgeInsets.all(16), children: [
        ClipRRect(
          borderRadius: BorderRadius.circular(20),
          child: SizedBox(height: 320, child: track.isEmpty && stops.isEmpty
              ? Container(color: Brand.soft, child: const Center(child: Text('No route recorded for this trip.')))
              : TripMap(points: track, stops: stops, showEnd: true)),
        ),
        const SizedBox(height: 12),
        Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('${t['startPlace'] ?? 'Start'}  →  ${t['endPlace'] ?? 'End'}', style: const TextStyle(fontWeight: FontWeight.w700, height: 1.4)),
          const SizedBox(height: 6),
          Text('${start == null ? '' : DateFormat('d MMM, HH:mm').format(start)} – ${end == null ? '' : DateFormat.Hm().format(end)}'
              '${t['purpose'] == null ? '' : ' · ${t['purpose']}'}', style: const TextStyle(color: Brand.ink2)),
        ])),
        // v0.17.6: why a finished trip has no km yet (what the server received), so it is never a mystery
        if (d['noKm'] != null) ...[
          const SizedBox(height: 10),
          Container(
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(color: Brand.warn.withOpacity(.08), borderRadius: BorderRadius.circular(14), border: Border.all(color: Brand.warn.withOpacity(.35))),
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              const Text('Why there are no km yet', style: TextStyle(fontWeight: FontWeight.w800, color: Brand.warn)),
              const SizedBox(height: 4),
              Text('${d['noKm']}', style: const TextStyle(fontSize: 13, height: 1.4)),
            ]),
          ),
        ],
        const SizedBox(height: 10),
        Row(children: [
          Expanded(child: _fig('${km1(t['finalDistanceKm'] as num?)} km', 'Distance')),
          const SizedBox(width: 10),
          Expanded(child: _fig('${km1(t['estimatedLitres'] as num?)} L', 'Fuel')),
          const SizedBox(width: 10),
          Expanded(child: _fig(aed(t['estimatedCostAed'] as num?), 'AED')),
        ]),
        const SizedBox(height: 10),
        Row(children: [
          Expanded(child: _fig(t['maxSpeedKmh'] == null ? '—' : '${(t['maxSpeedKmh'] as num).round()} km/h', 'Top speed')),
          const SizedBox(width: 10),
          Expanded(child: _fig(t['avgSpeedKmh'] == null ? '—' : '${(t['avgSpeedKmh'] as num).round()} km/h', 'Average while moving')),
        ]),
        const SizedBox(height: 12),
        SplitCard(trip: t),
        if (((d['readings'] ?? const []) as List).any((r) => (r as Map)['photo'] != null)) ...[
          const SizedBox(height: 16),
          const SectionTitle('Odometer photos'),
          Row(children: [
            for (final r in _odoPhotos(d))
              Expanded(child: Padding(padding: const EdgeInsets.symmetric(horizontal: 4), child: _OdoPhoto(
                  url: '${r['photo']}',
                  label: '${'${r['kind']}' == 'TripStart' ? tr('Start') : '${r['kind']}' == 'TripEnd' ? tr('End') : tr('Reading')} · ${r['confirmedValueKm'] == null ? '—' : NumberFormat('#,##0').format(r['confirmedValueKm'])} km'))),
          ]),
        ],
        const SizedBox(height: 16),
        const SectionTitle('How it was calculated'),
        _calc(t),
        if (t['isManual'] == true) ...[
          const SizedBox(height: 12),
          Container(
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(color: Brand.warn.withOpacity(.08), borderRadius: BorderRadius.circular(12)),
            child: Text(t['status'] == 'PendingApproval'
                ? 'Added later by the driver, without GPS. It counts as work only after approval.'
                : t['status'] == 'Cancelled' ? 'Added later by the driver — rejected.' : 'Added later by the driver — approved.',
                style: const TextStyle(color: Brand.warn)),
          ),
          if (t['status'] == 'PendingApproval' && t['employeeId'] != AppState.I.me?['id']) ...[
            const SizedBox(height: 10),
            Row(children: [
              Expanded(child: OutlinedButton(onPressed: _busy ? null : () => _decide(false), child: const Text('Reject'))),
              const SizedBox(width: 10),
              Expanded(child: FilledButton(onPressed: _busy ? null : () => _decide(true), child: const Text('Approve'))),
            ]),
          ],
        ],
        if (flags.isNotEmpty) ...[
          const SizedBox(height: 16),
          const SectionTitle('Findings'),
          for (final f in flags)
            Padding(padding: const EdgeInsets.only(bottom: 8), child: Panel(padding: const EdgeInsets.all(12), child: Text('${f['message']}'))),
        ],
      ]),
    );
  }

  /// Every number behind the trip's fuel and cost, so anyone can check it.
  Widget _calc(Map<String, dynamic> t) {
    num? n(String k) => t[k] as num?;
    final v = (t['vehicle'] as Map?) ?? const {};
    final src = t['distanceSource'] as String?;
    final rated = v['ratedLPer100Km'] as num?, city = v['cityFactor'] as num?, learned = v['learnedLPer100Km'] as num?;
    final used = n('lPer100KmUsed'), price = n('fuelPriceAed');
    String f1(num? x) => x == null ? '—' : x.toStringAsFixed(1);
    String f2(num? x) => x == null ? '—' : x.toStringAsFixed(2);
    final odoKm = n('odometerDistanceKm'), gpsKm = n('gpsDistanceKm');
    final rows = <(String, String)>[
      ('Odometer', n('startOdometerKm') == null ? '—' : '${NumberFormat('#,##0').format(n('startOdometerKm'))} → ${n('endOdometerKm') == null ? '—' : NumberFormat('#,##0').format(n('endOdometerKm'))} = ${f1(odoKm)} km'),
      ('GPS route', gpsKm == null ? 'not recorded' : '${f1(gpsKm)} km'),
      ('Distance used', '${f1(n('finalDistanceKm'))} km (${src == 'Odometer' ? tr('from odometer') : src == 'Gps' ? tr('from GPS') : src == 'Route' ? tr('from the road route (estimated)') : tr('not counted')})'),
      ('Car', '${v['make'] ?? ''} ${v['model'] ?? ''} · ${v['fuelGrade'] ?? ''}'.trim()),
      ('Consumption', learned != null
          ? '${f1(used)} L/100 km (${tr('learned from this car\'s fuel bills')})'
          : '${f1(rated)} × ${f2(city)} ${tr('city driving')} = ${f1(used)} L/100 km'),
      ('Fuel', '${f1(n('finalDistanceKm'))} km × ${f1(used)} ÷ 100 = ${f2(n('estimatedLitres'))} L'),
      ('Price', price == null ? '—' : '${f2(price)} AED/L'),
      ('Cost', '${f2(n('estimatedLitres'))} L × ${f2(price)} = ${f2(n('estimatedCostAed'))} AED'),
    ];
    return Panel(
      padding: const EdgeInsets.all(14),
      child: Column(children: [
        for (final (label, value) in rows)
          Padding(
            padding: const EdgeInsets.symmetric(vertical: 4),
            child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
              SizedBox(width: 110, child: Text(label, style: const TextStyle(color: Brand.ink2, fontSize: 13))),
              Expanded(child: Text(value, style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 13))),
            ]),
          ),
        if (learned == null) ...[
          const Divider(height: 18),
          const Text('The car\'s figure becomes exact once the driver submits two full-tank fuel bills: the system then measures real consumption from the bills and uses it instead of the estimate.',
              style: TextStyle(color: Brand.ink2, fontSize: 12)),
        ],
      ]),
    );
  }

  Widget _fig(String v, String l) => Panel(padding: const EdgeInsets.all(12), child: Column(children: [
        Text(v, style: const TextStyle(fontSize: 17, fontWeight: FontWeight.w800)),
        Text(l, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
      ]));
}

/// Start photo first, then end photo.
List<Map> _odoPhotos(Map d) {
  final l = ((d['readings'] ?? const []) as List).cast<Map>().where((r) => r['photo'] != null).toList();
  l.sort((a, b) => '${b['kind']}'.compareTo('${a['kind']}'));   // TripStart before TripEnd
  return l.take(2).toList();
}

/// An odometer photo from the server (signed-in request), tap to enlarge.
class _OdoPhoto extends StatelessWidget {
  final String url, label;
  const _OdoPhoto({required this.url, required this.label});

  @override
  Widget build(BuildContext context) {
    return FutureBuilder<List<int>>(
      future: Api.bytes(url),
      builder: (context, snap) {
        final img = snap.hasData ? Image.memory(Uint8List.fromList(snap.data!), fit: BoxFit.cover) : null;
        return Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          GestureDetector(
            onTap: img == null ? null : () => showDialog(context: context, builder: (_) => Dialog(
                insetPadding: const EdgeInsets.all(12),
                child: InteractiveViewer(child: Image.memory(Uint8List.fromList(snap.data!))))),
            child: ClipRRect(
              borderRadius: BorderRadius.circular(14),
              child: AspectRatio(
                aspectRatio: 3 / 4,
                child: img ?? Container(color: Brand.soft, child: Center(child: snap.hasError
                    ? const Icon(Icons.image_not_supported_outlined, color: Brand.ink2)
                    : const CircularProgressIndicator(strokeWidth: 2))),
              ),
            ),
          ),
          const SizedBox(height: 4),
          Text(label, style: const TextStyle(fontSize: 12, fontWeight: FontWeight.w600)),
        ]);
      },
    );
  }
}
