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
import 'theme.dart';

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
      appBar: AppBar(title: const Text('My trips')),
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
            if (shown.isEmpty) const Panel(child: Text('No trips for these dates.', style: TextStyle(color: Brand.ink2))),
            for (final t in shown) Padding(padding: const EdgeInsets.only(bottom: 8), child: _row(t)),
          ],
        ]),
      ),
    );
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
        Row(children: [
          Expanded(child: purpose.isEmpty
              ? const Text('No purpose yet · tap to add', style: TextStyle(color: Brand.warn, fontSize: 13))
              : Text(purpose, style: const TextStyle(fontSize: 13))),
          Container(padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
              decoration: BoxDecoration(color: color.withOpacity(.1), borderRadius: BorderRadius.circular(99)),
              child: Text(label, style: TextStyle(color: color, fontSize: 12, fontWeight: FontWeight.w600))),
        ]),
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
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    final p = '${widget.trip['purpose'] ?? ''}';
    if (purposes.contains(p)) {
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
      await Api.post('/api/trips/${widget.trip['id']}/details', {'purpose': purpose, 'notes': _notes.text.trim()});
      if (!mounted) return;
      snack(context, 'Saved');
      Navigator.pop(context);
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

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
          w.Text('${km1(t['finalDistanceKm'] as num?)} km · ${t['plate'] ?? ''}', style: const TextStyle(fontWeight: FontWeight.w600)),
        ])),
        const SizedBox(height: 10),
        OutlinedButton.icon(
          onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => ServerTripPage(tripId: '${t['id']}', title: tr('Trip')))),
          icon: const Icon(Icons.map_outlined), label: const Text('Show route, photos and details'),
        ),
        const SizedBox(height: 20),
        const Text('Purpose', style: TextStyle(fontWeight: FontWeight.w700)),
        const SizedBox(height: 8),
        Wrap(spacing: 8, runSpacing: 8, children: [
          for (final p in purposes) ChoiceChip(label: Text(p), selected: _purpose == p, onSelected: (sel) => setState(() => _purpose = sel ? p : null)),
        ]),
        if (_purpose == 'Other work') ...[
          const SizedBox(height: 10),
          TextField(controller: _other, maxLines: 2, maxLength: 150,
              decoration: InputDecoration(labelText: tr('What was the trip for?'), hintText: tr('e.g. Donation delivery to a family in Al Quoz'))),
        ],
        const SizedBox(height: 14),
        TextField(controller: _notes, maxLines: 4, maxLength: 1000,
            decoration: InputDecoration(labelText: tr('Other information (optional)'), hintText: tr('Anything your manager should know about this trip'))),
        const SizedBox(height: 10),
        FilledButton(
          onPressed: _busy ? null : _save, style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
          child: Text(_busy ? 'Saving…' : 'Save'),
        ),
      ]),
    );
  }
}
