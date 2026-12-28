// "My trips": every trip of the signed-in employee from the office, filtered by date and searchable.
// Tapping a trip shows it; the driver can add the purpose and other information.
import 'package:flutter/material.dart' hide Text;
import 'package:flutter/widgets.dart' as w;
import 'package:intl/intl.dart' hide TextDirection;
import 't.dart';
import '../api.dart';
import '../app_state.dart';
import '../i18n.dart';
import 'team_page.dart';
import 'fuel_statement.dart';
import 'theme.dart';
import 'mic_button.dart';

class MyTripsPage extends StatefulWidget {
  const MyTripsPage({super.key});
  @override
  State<MyTripsPage> createState() => _MyTripsPageState();
}

enum _Range { week, month, lastMonth, custom }

class _MyTripsPageState extends State<MyTripsPage> {
  _Range _range = _Range.month;
  DateTimeRange? _custom;
  final _search = TextEditingController();
  List<Map<String, dynamic>>? _trips;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  DateTimeRange get _dates {
    final now = DateTime.now();
    final today = DateTime(now.year, now.month, now.day);
    return switch (_range) {
      _Range.week => DateTimeRange(start: today.subtract(Duration(days: today.weekday % 7)), end: today.add(const Duration(days: 1))),
      _Range.month => DateTimeRange(start: DateTime(now.year, now.month), end: today.add(const Duration(days: 1))),
      _Range.lastMonth => DateTimeRange(start: DateTime(now.year, now.month - 1), end: DateTime(now.year, now.month)),
      _Range.custom => _custom ?? DateTimeRange(start: DateTime(now.year, now.month), end: today.add(const Duration(days: 1))),
    };
  }

  Future<void> _load() async {
    setState(() { _trips = null; _error = null; });
    final d = _dates;
    final me = AppState.I.me?['id'];
    try {
      final r = await Api.get('/api/trips?employeeId=$me&from=${d.start.toUtc().toIso8601String()}&to=${d.end.toUtc().toIso8601String()}&pageSize=200');
      final items = ((r as Map)['items'] as List).map((e) => Map<String, dynamic>.from(e as Map)).toList();
      if (mounted) setState(() => _trips = items);
    } catch (e) {
      if (mounted) setState(() => _error = e.toString());
    }
  }

  Future<void> _pickCustom() async {
    final now = DateTime.now();
    final r = await showDateRangePicker(
      context: context, firstDate: DateTime(now.year - 2), lastDate: now,
      initialDateRange: _custom ?? DateTimeRange(start: now.subtract(const Duration(days: 14)), end: now),
    );
    if (r == null) return;
    setState(() { _custom = DateTimeRange(start: r.start, end: r.end.add(const Duration(days: 1))); _range = _Range.custom; });
    _load();
  }

  List<Map<String, dynamic>> get _shown {
    final q = _search.text.trim().toLowerCase();
    final all = _trips ?? const [];
    if (q.isEmpty) return all;
    return all.where((t) => [t['purpose'], t['notes'], t['startPlace'], t['endPlace'], t['plate'], t['clientOrProject']]
        .any((v) => (v ?? '').toString().toLowerCase().contains(q))).toList();
  }

  @override
  Widget build(BuildContext context) {
    final shown = _shown;
    final km = shown.fold<double>(0, (a, t) => a + ((t['finalDistanceKm'] as num?)?.toDouble() ?? 0));
    final fmt = DateFormat('d MMM');
    final d = _dates;
    return Scaffold(
      appBar: AppBar(title: const BrandTitle('My trips')),
      body: RefreshIndicator(
        onRefresh: _load,
        child: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 32), children: [
          SingleChildScrollView(
            scrollDirection: Axis.horizontal,
            child: Row(children: [
              for (final (r, label) in [(_Range.week, 'This week'), (_Range.month, 'This month'), (_Range.lastMonth, 'Last month')])
                Padding(padding: const EdgeInsetsDirectional.only(end: 8), child: ChoiceChip(
                  label: Text(label), selected: _range == r,
                  onSelected: (_) { setState(() => _range = r); _load(); },
                )),
              ChoiceChip(
                avatar: const Icon(Icons.date_range, size: 18),
                label: _range == _Range.custom
                    ? w.Text('${fmt.format(d.start)} – ${fmt.format(d.end.subtract(const Duration(days: 1)))}')
                    : const Text('Choose dates'),
                selected: _range == _Range.custom,
                onSelected: (_) => _pickCustom(),
              ),
            ]),
          ),
          const SizedBox(height: 10),
          TextField(
            controller: _search,
            onChanged: (_) => setState(() {}),
            decoration: InputDecoration(prefixIcon: const Icon(Icons.search), hintText: tr('Search purpose, place or note'),
                suffixIcon: _search.text.isEmpty ? null : IconButton(icon: const Icon(Icons.close), onPressed: () { _search.clear(); setState(() {}); })),
          ),
          const SizedBox(height: 12),
          if (_error != null) Panel(child: Text(_error!, style: const TextStyle(color: Brand.bad))),
          if (_trips == null && _error == null) const Padding(padding: EdgeInsets.all(40), child: Center(child: CircularProgressIndicator())),
          if (_trips != null) ...[
            Row(children: [
              Expanded(child: _stat('${shown.length}', 'Trips')),
              const SizedBox(width: 10),
              Expanded(child: _stat(km1(km), 'km')),
              const SizedBox(width: 10),
              Expanded(child: _stat('${shown.where((t) => (t['purpose'] ?? '').toString().isEmpty).length}', 'No purpose')),
            ]),
            const SizedBox(height: 12),
            MonthUsageCard(month: DateFormat('yyyy-MM').format(_dates.start), employeeId: '${AppState.I.me?['id'] ?? ''}'),
            const SizedBox(height: 12),
            if (shown.isEmpty) const Panel(child: Text('No trips for these dates.', style: TextStyle(color: Brand.ink2))),
            ..._grouped(shown),
          ],
        ]),
      ),
    );
  }

  /// Trips under a header per day (newest first); "Stayed at … · 1 h 45 m" between a trip and the one before it.
  List<Widget> _grouped(List<Map<String, dynamic>> trips) {
    final out = <Widget>[];
    String? day;
    for (final t in trips) {
      final start = DateTime.tryParse('${t['startUtc']}${'${t['startUtc']}'.endsWith('Z') ? '' : 'Z'}')?.toLocal();
      final d = start == null ? '' : DateFormat('EEEE d MMM').format(start);
      if (d != day) {
        day = d;
        final today = DateFormat('EEEE d MMM').format(DateTime.now());
        out.add(Padding(padding: const EdgeInsets.fromLTRB(4, 10, 4, 6),
            child: w.Text((d == today ? tr('Today') : d).toUpperCase(), style: const TextStyle(color: Brand.ink2, fontSize: 12, fontWeight: FontWeight.w700, letterSpacing: .6))));
      }
      out.add(Padding(padding: const EdgeInsets.only(bottom: 8), child: _row(t)));
      final stay = t['stayBeforeMinutes'] as num?;
      if (stay != null && stay >= 5) {
        out.add(Padding(
          padding: const EdgeInsets.fromLTRB(12, 0, 12, 8),
          child: Row(children: [
            const Icon(Icons.schedule, size: 16, color: Brand.ink2),
            const SizedBox(width: 6),
            Expanded(child: w.Text('${tr('Stayed at')} ${t['stayPlace'] ?? tr('this place')} · ${hm(stay)}', style: const TextStyle(color: Brand.ink2, fontSize: 12.5))),
          ]),
        ));
      }
    }
    return out;
  }

  Widget _stat(String v, String l) => Panel(padding: const EdgeInsets.symmetric(vertical: 12, horizontal: 8), child: Column(children: [
        w.Text(v, style: const TextStyle(fontSize: 20, fontWeight: FontWeight.w800)),
        Text(l, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
      ]));

  Widget _row(Map<String, dynamic> t) {
    final start = DateTime.tryParse('${t['startUtc']}${'${t['startUtc']}'.endsWith('Z') ? '' : 'Z'}')?.toLocal();
    final purpose = (t['purpose'] ?? '').toString();
    final route = [t['startPlace'], t['endPlace']].where((x) => (x ?? '').toString().isNotEmpty).join('  →  ');
    final (label, color) = switch ('${t['status']}') {
      'PendingApproval' => ('Waiting for approval', Brand.warn),
      'Cancelled' => ('Cancelled', Brand.bad),
      _ => ((t['openFlags'] as num? ?? 0) > 0 ? ('Needs a look', Brand.warn) : ('OK', Brand.ok)),
    };
    return Panel(
      padding: const EdgeInsets.all(14),
      onTap: () async {
        await Navigator.push(context, MaterialPageRoute(builder: (_) => MyTripDetail(trip: t)));
        _load();
      },
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          Expanded(child: w.Text(start == null ? '' : DateFormat('EEE d MMM, HH:mm').format(start), style: const TextStyle(fontWeight: FontWeight.w700))),
          w.Text('${km1(t['finalDistanceKm'] as num?)} km', style: const TextStyle(fontWeight: FontWeight.w700)),
        ]),
        if (route.isNotEmpty) Padding(padding: const EdgeInsets.only(top: 4), child: w.Text(route, style: const TextStyle(color: Brand.ink2))),
        const SizedBox(height: 8),
        SplitBar(
          official: (t['officialKm'] as num?) ?? (t['isPersonal'] == true ? 0 : t['finalDistanceKm'] as num?),
          personal: (t['personalKm'] as num?) ?? (t['isPersonal'] == true ? t['finalDistanceKm'] as num? : 0),
          height: 6),
        const SizedBox(height: 8),
        Row(children: [
          Expanded(child: purpose.isEmpty
              ? const Text('No purpose yet · tap to add', style: TextStyle(color: Brand.warn, fontSize: 13))
              : Text(purpose, style: const TextStyle(fontSize: 13))),
          Container(padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
              decoration: BoxDecoration(color: color.withOpacity(.1), borderRadius: BorderRadius.circular(99)),
              child: Text(label, style: TextStyle(color: color, fontSize: 12, fontWeight: FontWeight.w600))),
        ]),
        if (t['isPersonal'] == true || ((t['personalKm'] as num?) ?? 0) > 0.05)
          Padding(padding: const EdgeInsets.only(top: 6), child: w.Text(
              t['isPersonal'] == true
                  ? tr('Personal trip')
                  : '${tr('Tarahum work')} ${km1(t['officialKm'] as num?)} km · ${tr('Personal')} ${km1(t['personalKm'] as num?)} km',
              style: const TextStyle(color: personalColor, fontSize: 13, fontWeight: FontWeight.w600))),
        if ((t['notes'] ?? '').toString().isNotEmpty)
          Padding(padding: const EdgeInsets.only(top: 6), child: w.Text('${t['notes']}', style: const TextStyle(color: Brand.ink2, fontSize: 13, fontStyle: FontStyle.italic))),
      ]),
    );
  }
}

/// One trip: purpose (with "Other" free text) and other information the driver can add, plus the full trip view.
class MyTripDetail extends StatefulWidget {
  final Map<String, dynamic> trip;
  const MyTripDetail({super.key, required this.trip});
  @override
  State<MyTripDetail> createState() => _MyTripDetailState();
}

class _MyTripDetailState extends State<MyTripDetail> {
  static const purposes = ['Client meeting', 'Delivery / pickup', 'Site visit', 'Bank / government', 'Other work'];
  String? _purpose;
  final _other = TextEditingController();
  late final _notes = TextEditingController(text: '${widget.trip['notes'] ?? ''}');
  late bool _personal = widget.trip['isPersonal'] == true;
  late bool _fromHome = widget.trip['startedFromHome'] == true;
  late bool _toHome = widget.trip['endedAtHome'] == true;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    final p = '${widget.trip['purpose'] ?? ''}';
    if (p == 'Personal') {
      _purpose = null;
    } else if (purposes.contains(p)) {
      _purpose = p;
    } else if (p.isNotEmpty) {
      _purpose = 'Other work';
      _other.text = p.startsWith('Other work:') ? p.substring(11).trim() : p;
    }
  }

  Future<void> _save() async {
    final purpose = _purpose == 'Other work' && _other.text.trim().isNotEmpty ? 'Other work: ${_other.text.trim()}' : _purpose;
    setState(() => _busy = true);
    try {
      await Api.post('/api/trips/${widget.trip['id']}/details', {
        'purpose': _personal ? 'Personal' : purpose, 'notes': _notes.text.trim(),
        'isPersonal': _personal, 'startedFromHome': !_personal && _fromHome, 'endedAtHome': !_personal && _toHome,
      });
      if (!mounted) return;
      snack(context, 'Saved');
      Navigator.pop(context);
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  /// v0.17.11: what the driving score is made of, in plain words.
  void _whyScore(BuildContext context, Map t) {
    int n(String k) => (t[k] as num?)?.round() ?? 0;
    final lines = <String>[
      if (n('over120Count') > 0) '${tr('Over 120 km/h')}: ${n('over120Count')}× (${hm(t['over120Minutes'] as num?)})',
      if (n('harshBrakeCount') > 0) '${tr('Harsh braking')}: ${n('harshBrakeCount')}×',
      if (n('harshAccelCount') > 0) '${tr('Harsh acceleration')}: ${n('harshAccelCount')}×',
      if (n('longIdleCount') > 0) '${tr('Idling over 5 minutes')}: ${n('longIdleCount')}×',
      if (n('nightMinutes') > 0) '${tr('Driving after 10 pm')}: ${hm(t['nightMinutes'] as num?)}',
    ];
    showDialog(context: context, builder: (c) => AlertDialog(
      title: Text('${tr('Driving score')}: ${(t['drivingScore'] as num).round()}/100'),
      content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
        const Text('Starts at 100. Points come off for speeding over 120 km/h, harsh braking or acceleration, long idling and night driving. 85+ is good, 65–84 fair, under 65 needs attention.',
            style: TextStyle(color: Brand.ink2, fontSize: 13)),
        const SizedBox(height: 10),
        if (lines.isEmpty) const Text('Nothing special on this trip.')
        else ...lines.map((l) => Padding(padding: const EdgeInsets.only(bottom: 4), child: w.Text('• $l'))),
      ]),
      actions: [TextButton(onPressed: () => Navigator.pop(c), child: const Text('OK'))],
    ));
  }

  Widget _mini(String v, String l, {Color? color}) => Expanded(child: Panel(
        padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 10),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          w.Text(v, maxLines: 1, overflow: TextOverflow.ellipsis, style: TextStyle(fontWeight: FontWeight.w800, fontSize: 15, color: color ?? Brand.ink)),
          Text(l, style: const TextStyle(color: Brand.ink2, fontSize: 11)),
        ])));

  @override
  Widget build(BuildContext context) {
    final t = widget.trip;
    final start = DateTime.tryParse('${t['startUtc']}${'${t['startUtc']}'.endsWith('Z') ? '' : 'Z'}')?.toLocal();
    return Scaffold(
      appBar: AppBar(title: const Text('Trip details')),
      body: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 32), children: [
        Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          w.Text(start == null ? '' : DateFormat('EEEE d MMMM yyyy, HH:mm').format(start), style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
          const SizedBox(height: 4),
          w.Text([t['startPlace'], t['endPlace']].where((x) => (x ?? '').toString().isNotEmpty).join('  →  '), style: const TextStyle(color: Brand.ink2)),
          const SizedBox(height: 8),
          w.Text('${km1(t['finalDistanceKm'] as num?)} km · ${t['plate'] ?? ''}${t['distanceSource'] == 'Route' ? ' · ${tr('road route, estimated')}' : ''}', style: const TextStyle(fontWeight: FontWeight.w600)),
        ])),
        const SizedBox(height: 10),
        OutlinedButton.icon(
          onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => ServerTripPage(tripId: '${t['id']}', title: tr('Trip')))),
          icon: const Icon(Icons.map_outlined), label: const Text('Show route, photos and details'),
        ),
        const SizedBox(height: 10),
        SplitCard(trip: t),
        if (t['stayBeforeMinutes'] != null) ...[
          const SizedBox(height: 10),
          Panel(padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10), child: Row(children: [
            const Icon(Icons.schedule, size: 18, color: Brand.ink2), const SizedBox(width: 8),
            Expanded(child: w.Text('${tr('Before this trip: stayed at')} ${t['stayPlace'] ?? tr('this place')} ${tr('for')} ${hm(t['stayBeforeMinutes'] as num?)}',
                style: const TextStyle(color: Brand.ink2))),
          ])),
        ],
        if (t['drivingScore'] != null) ...[
          const SizedBox(height: 10),
          Row(children: [
            _mini(hm(t['drivingMinutes'] as num?), 'driving'),
            const SizedBox(width: 8),
            _mini(t['avgSpeedKmh'] == null ? '—' : '${(t['avgSpeedKmh'] as num).round()}', 'avg km/h'),
            const SizedBox(width: 8),
            _mini(hm(t['idleMinutes'] as num?), 'idle'),
            const SizedBox(width: 8),
            // v0.17.11: the driving score out of 100 with its word under it (no cut-off text); tap it to see why
            Expanded(child: GestureDetector(
              onTap: () => _whyScore(context, t),
              child: Panel(
                padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 10),
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  w.Text('${(t['drivingScore'] as num).round()}/100', maxLines: 1, style: TextStyle(fontWeight: FontWeight.w800, fontSize: 15,
                      color: ((t['drivingScore'] as num) >= 85) ? Brand.ok : ((t['drivingScore'] as num) >= 65) ? Brand.warn : Brand.bad)),
                  Text(((t['drivingScore'] as num) >= 85) ? 'Good driving' : ((t['drivingScore'] as num) >= 65) ? 'Fair driving' : 'Needs attention',
                      maxLines: 2, style: const TextStyle(color: Brand.ink2, fontSize: 11)),
                ]),
              ),
            )),
          ]),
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
        if (!_personal) ...[
          const SizedBox(height: 8),
          SwitchListTile(contentPadding: EdgeInsets.zero, value: _fromHome, onChanged: (v) => setState(() => _fromHome = v),
              title: const Text('Started from home')),
          SwitchListTile(contentPadding: EdgeInsets.zero, value: _toHome, onChanged: (v) => setState(() => _toHome = v),
              title: const Text('Ended at home')),
        ],
        const SizedBox(height: 12),
        if (!_personal) const Text('Purpose', style: TextStyle(fontWeight: FontWeight.w700)),
        if (!_personal) const SizedBox(height: 8),
        if (!_personal) Wrap(spacing: 8, runSpacing: 8, children: [
          for (final p in purposes) ChoiceChip(label: Text(p), selected: _purpose == p, onSelected: (sel) => setState(() => _purpose = sel ? p : null)),
        ]),
        if (!_personal && _purpose == 'Other work') ...[
          const SizedBox(height: 10),
          TextField(controller: _other, maxLines: 2, maxLength: 150,
              decoration: InputDecoration(suffixIcon: MicButton(controller: _other), labelText: tr('What was the trip for?'), hintText: tr('e.g. Donation delivery to a family in Al Quoz'))),
        ],
        const SizedBox(height: 14),
        TextField(controller: _notes, maxLines: 4, maxLength: 1000,
            decoration: InputDecoration(suffixIcon: MicButton(controller: _notes), labelText: tr('Other information (optional)'), hintText: tr('Anything your manager should know about this trip'))),
        const SizedBox(height: 10),
        FilledButton(
          onPressed: _busy ? null : _save, style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
          child: Text(_busy ? 'Saving…' : 'Save'),
        ),
      ]),
    );
  }
}

/// Official vs personal for one trip: km, litres and AED, with the reason when part of it is personal.
class SplitCard extends StatelessWidget {
  final Map<String, dynamic> trip;
  const SplitCard({super.key, required this.trip});

  @override
  Widget build(BuildContext context) {
    final t = trip;
    final personalTrip = t['isPersonal'] == true;
    num? n(String k) => t[k] as num?;
    final km = n('finalDistanceKm');
    final offKm = n('officialKm') ?? (personalTrip ? 0 : km);
    final perKm = n('personalKm') ?? (personalTrip ? km : 0);
    final offL = n('officialLitres') ?? (personalTrip ? 0 : n('estimatedLitres'));
    final perL = n('personalLitres') ?? (personalTrip ? n('estimatedLitres') : 0);
    final offA = n('officialCostAed') ?? (personalTrip ? 0 : n('estimatedCostAed'));
    final perA = n('personalCostAed') ?? (personalTrip ? n('estimatedCostAed') : 0);
    Widget col(String title, Color c, num? k, num? l, num? a) => Expanded(
          child: Container(
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(color: c.withOpacity(.07), borderRadius: BorderRadius.circular(14), border: Border.all(color: c.withOpacity(.3))),
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              w.Text(tr(title), style: TextStyle(color: c, fontWeight: FontWeight.w800)),
              const SizedBox(height: 6),
              w.Text('${km1(k)} km', style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
              w.Text('${km1(l)} L · ${aed(a)} ${tr('AED')}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
            ]),
          ),
        );
    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      SplitBar(official: offKm, personal: perKm, height: 12),
      const SizedBox(height: 10),
      Row(children: [
        col('Tarahum work', Brand.primary, offKm, offL, offA),
        const SizedBox(width: 10),
        col('Personal', personalColor, perKm, perL, perA),
      ]),
      if ((t['splitNote'] ?? '').toString().isNotEmpty) ...[
        const SizedBox(height: 6),
        w.Text(tr('${t['splitNote']}'), style: const TextStyle(color: Brand.ink2, fontSize: 12)),
      ],
    ]);
  }
}

/// This month: Tarahum work vs personal (km, litres, AED), from the server's monthly figures.
class MonthUsageCard extends StatefulWidget {
  final String month;
  final String? employeeId;
  const MonthUsageCard({super.key, required this.month, this.employeeId});
  @override
  State<MonthUsageCard> createState() => _MonthUsageCardState();
}

class _MonthUsageCardState extends State<MonthUsageCard> {
  late Future<dynamic> _f = _fetch();
  Map<String, dynamic>? _st;   // v0.17.4: the one fuel card (odometer based) for this month
  Future<dynamic> _fetch() async {
    final me = AppState.I.me?['id'];
    final id = widget.employeeId == null || widget.employeeId!.isEmpty ? null : widget.employeeId;
    try {
      final st = await Api.get(id == null || id == me ? '/api/fuel/statement?month=${widget.month}' : '/api/fuel/statement/$id?month=${widget.month}');
      _st = st is Map && st['vehicleId'] != null ? Map<String, dynamic>.from(st) : null;
    } catch (_) { _st = null; }
    if (_st != null) return const {'rows': []};
    final q = id == null ? '' : '&employeeId=$id';
    return Api.get('/api/usage/monthly?month=${widget.month}$q');
  }

  @override
  void didUpdateWidget(MonthUsageCard old) {
    super.didUpdateWidget(old);
    if (old.month != widget.month || old.employeeId != widget.employeeId) _f = _fetch();
  }

  @override
  Widget build(BuildContext context) {
    final month = widget.month;
    return FutureBuilder<dynamic>(
      future: _f,
      builder: (context, snap) {
        if (snap.hasData && _st != null) return FuelStatementCard(s: _st!);
        final rows = snap.hasData ? ((snap.data as Map)['rows'] as List? ?? const []) : const [];
        if (rows.isEmpty) return const SizedBox.shrink();
        final r = Map<String, dynamic>.from(rows.first as Map);
        num? n(String k) => r[k] as num?;
        Widget col(String title, Color c, num? k, num? l, num? a, [String? sub]) => Expanded(
              child: Container(
                padding: const EdgeInsets.all(12),
                decoration: BoxDecoration(color: c.withOpacity(.07), borderRadius: BorderRadius.circular(14), border: Border.all(color: c.withOpacity(.3))),
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  w.Text(tr(title), style: TextStyle(color: c, fontWeight: FontWeight.w800)),
                  const SizedBox(height: 4),
                  w.Text('${km1(k)} km', style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800)),
                  w.Text('${km1(l)} L · ${aed(a)} ${tr('AED')}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                  if (sub != null) w.Text(sub, style: const TextStyle(color: Brand.ink2, fontSize: 11)),
                ]),
              ),
            );
        final unlogged = n('unloggedKm') ?? 0;
        final src = '${r['figureSource'] ?? ''}';
        return Panel(
          padding: const EdgeInsets.all(14),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            w.Text(DateFormat('MMMM yyyy').format(DateTime.parse('$month-01')), style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
            const SizedBox(height: 10),
            SplitBar(official: n('officialKm'), personal: n('personalKm'), height: 12),
            const SizedBox(height: 10),
            Row(children: [
              col('Tarahum work', Brand.primary, n('officialKm'), n('officialLitres'), n('officialAed')),
              const SizedBox(width: 10),
              col('Personal', personalColor, n('personalKm'), n('personalLitres'), n('personalAed'),
                  unlogged > 0 ? '${tr('incl.')} ${km1(unlogged)} km ${tr('without a trip')}' : null),
            ]),
            // v0.14.0: own fuel is now part of the fuel statement (My fuel); the old credit box is not shown
            const SizedBox(height: 8),
            w.Text(
              '${tr('Fuel bills')}: ${km1(n('billsLitres'))} L · ${aed(n('billsAed'))} ${tr('AED')}   ·   '
              '${km1(n('lPer100Km'))} L/100 km ${src == 'measured' ? tr('(measured from your bills)') : tr('(provisional until enough bills)')}',
              style: const TextStyle(color: Brand.ink2, fontSize: 12)),
          ]),
        );
      },
    );
  }
}


/// v0.13.6 (agreed 20 Dec 2026): fuel paid from the employee's own pocket against their personal use, kept apart from
/// Tarahum's fuel. Left-over fuel is their credit and covers their next personal driving.
class _OwnFuelBox extends StatelessWidget {
  final Map<String, dynamic> o;
  const _OwnFuelBox(this.o);

  @override
  Widget build(BuildContext context) {
    num v(String k) => (o[k] as num?) ?? 0;
    final bal = v('balanceAed');
    final ok = bal >= 0;
    final c = ok ? const Color(0xFF059669) : const Color(0xFFD97706);
    Widget line(String label, String value) => Padding(
          padding: const EdgeInsets.only(top: 3),
          child: Row(children: [
            Expanded(child: w.Text(tr(label), style: const TextStyle(color: Brand.ink2, fontSize: 13))),
            w.Text(value, style: const TextStyle(fontSize: 13, fontWeight: FontWeight.w600)),
          ]),
        );
    return Container(
      width: double.infinity,
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(color: c.withOpacity(.07), borderRadius: BorderRadius.circular(14), border: Border.all(color: c.withOpacity(.3))),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        w.Text(tr('Your own fuel'), style: TextStyle(color: c, fontWeight: FontWeight.w800)),
        if (v('carriedAed') != 0)
          line(v('carriedAed') > 0 ? 'Credit from earlier months' : 'Not covered from earlier months',
              '${km1(v('carriedLitres').abs())} L · ${aed(v('carriedAed').abs())} ${tr('AED')}'),
        line('Paid by you this month', '${km1(v('paidLitres'))} L · ${aed(v('paidAed'))} ${tr('AED')}'),
        line('Your personal use this month', '${km1(v('usedLitres'))} L · ${aed(v('usedAed'))} ${tr('AED')}'),
        const Divider(height: 14),
        Row(children: [
          Icon(ok ? Icons.check_circle : Icons.error_outline, color: c, size: 18),
          const SizedBox(width: 6),
          Expanded(
              child: w.Text(ok ? tr('Personal use covered by your own fuel') : '${tr('Still to cover')}: ${aed(-bal)} ${tr('AED')}',
                  style: TextStyle(color: c, fontWeight: FontWeight.w700))),
        ]),
        if (ok && bal > 0)
          Padding(
            padding: const EdgeInsets.only(top: 4),
            child: w.Text('${tr('Your fuel credit')}: ${km1(v('balanceLitres'))} L · ${aed(bal)} ${tr('AED')}. ${tr('It covers your next personal driving.')}',
                style: const TextStyle(color: Brand.ink2, fontSize: 12)),
          ),
      ]),
    );
  }
}
