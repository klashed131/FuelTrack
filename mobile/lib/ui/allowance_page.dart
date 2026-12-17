// Vehicle-use allowance: every trip this month with "eligible / not eligible" and the reason.
import 'package:flutter/material.dart' hide Text;
import 'package:flutter/widgets.dart' as w;
import 'package:intl/intl.dart' hide TextDirection;
import 't.dart';
import '../api.dart';
import 'theme.dart';

class AllowancePage extends StatefulWidget {
  const AllowancePage({super.key});
  @override
  State<AllowancePage> createState() => _AllowancePageState();
}

class _AllowancePageState extends State<AllowancePage> {
  Map<String, dynamic>? _d;
  String? _error;
  DateTime _month = DateTime(DateTime.now().year, DateTime.now().month);

  @override
  void initState() { super.initState(); _load(); }

  Future<void> _load() async {
    setState(() { _d = null; _error = null; });
    try {
      final r = await Api.get('/api/allowance/trips?month=${DateFormat('yyyy-MM').format(_month)}');
      if (mounted) setState(() => _d = Map<String, dynamic>.from(r));
    } catch (e) {
      if (mounted) setState(() => _error = e.toString());
    }
  }

  Widget _row(Map t) {
    final st = '${t['state']}';
    final (label, color) = switch (st) {
      'eligible' => ('Eligible', Brand.ok),
      'paid' => ('Approved', Brand.primary),
      'waiting' => ('Waiting', Brand.warn),
      _ => ('Not eligible', Brand.bad),
    };
    final when = DateTime.tryParse('${t['startUtc']}${'${t['startUtc']}'.endsWith('Z') ? '' : 'Z'}')?.toLocal();
    return Panel(
      padding: const EdgeInsets.all(12),
      child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          w.Text('${when == null ? '' : DateFormat('d MMM, HH:mm').format(when)} · ${t['km']} km', style: const TextStyle(fontWeight: FontWeight.w700)),
          if ((t['purpose'] ?? '').toString().isNotEmpty) w.Text('${t['purpose']}', style: const TextStyle(color: Brand.ink2)),
          const SizedBox(height: 4),
          Text('${t['reason']}', style: TextStyle(color: st == 'not_eligible' ? Brand.bad : Brand.ink2, fontSize: 13)),
        ])),
        Column(crossAxisAlignment: CrossAxisAlignment.end, children: [
          Container(padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
              decoration: BoxDecoration(color: color.withOpacity(.1), borderRadius: BorderRadius.circular(99)),
              child: Text(label, style: TextStyle(color: color, fontSize: 12, fontWeight: FontWeight.w600))),
          const SizedBox(height: 6),
          w.Text((t['amountAed'] as num? ?? 0) > 0 ? '${aed(t['amountAed'] as num)} AED' : '—', style: const TextStyle(fontWeight: FontWeight.w700)),
        ]),
      ]),
    );
  }

  @override
  Widget build(BuildContext context) {
    final d = _d;
    final trips = (d?['trips'] as List? ?? const []).cast<Map>();
    final older = (d?['olderUnpaid'] as List? ?? const []).cast<Map>();
    return Scaffold(
      appBar: AppBar(title: const BrandTitle('Vehicle allowance')),
      body: RefreshIndicator(
        onRefresh: _load,
        child: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 32), children: [
          Row(children: [
            IconButton(icon: const Icon(Icons.chevron_left), onPressed: () { _month = DateTime(_month.year, _month.month - 1); _load(); }),
            Expanded(child: Center(child: w.Text(DateFormat('MMMM yyyy').format(_month),
                style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)))),
            IconButton(icon: const Icon(Icons.chevron_right), onPressed: _month.isBefore(DateTime(DateTime.now().year, DateTime.now().month))
                ? () { _month = DateTime(_month.year, _month.month + 1); _load(); } : null),
          ]),
          const Text('AED 10 for each work trip of at least 10 km (max 4 a day), approved monthly by your manager and paid with salary.',
              style: TextStyle(color: Brand.ink2, fontSize: 13)),
          const SizedBox(height: 12),
          if (_error != null) Text(_error!, style: const TextStyle(color: Brand.bad)),
          if (d == null && _error == null) const Padding(padding: EdgeInsets.all(40), child: Center(child: CircularProgressIndicator())),
          if (d != null) ...[
            Wrap(spacing: 8, runSpacing: 8, children: [
              _pill('${d['eligible']}', 'Eligible', Brand.ok), _pill('${d['waiting']}', 'Waiting', Brand.warn),
              _pill('${d['notEligible']}', 'Not eligible', Brand.bad), _pill('${d['paid']}', 'Approved', Brand.primary),
            ]),
            const SizedBox(height: 12),
            if (trips.isEmpty) const Panel(child: Text('No trips this month.', style: TextStyle(color: Brand.ink2))),
            for (final t in trips) Padding(padding: const EdgeInsets.only(bottom: 8), child: _row(t)),
            if (older.isNotEmpty) ...[
              const SizedBox(height: 8),
              const SectionTitle('Earlier eligible trips not yet approved'),
              for (final t in older) Padding(padding: const EdgeInsets.only(bottom: 8), child: _row(t)),
            ],
          ],
        ]),
      ),
    );
  }

  Widget _pill(String n, String label, Color c) => Container(
        padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
        decoration: BoxDecoration(color: c.withOpacity(.08), borderRadius: BorderRadius.circular(12)),
        child: Row(mainAxisSize: MainAxisSize.min, children: [
          w.Text(n, style: TextStyle(fontWeight: FontWeight.w800, color: c, fontSize: 16)),
          const SizedBox(width: 6),
          Text(label, style: TextStyle(color: c)),
        ]),
      );
}
