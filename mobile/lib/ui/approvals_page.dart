import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import 'package:intl/intl.dart';
import '../api.dart';
import 'theme.dart';

const _office = {'Manager', 'Finance', 'Admin', 'Procurement', 'ProcurementManager', 'Developer'};
bool isOfficeRole(String? role) => _office.contains(role);

const _statusLabel = {
  'PendingJustification': 'Explanation needed',
  'PendingApproval': 'With direct manager',
  'InfoRequested': 'Waiting for employee',
  'ManagerApproved': 'With procurement manager',
  'Approved': 'Ready to process',
  'ToppedUp': 'Processed',
  'Rejected': 'Rejected',
};

DateTime? _utc(dynamic s) => s == null ? null : DateTime.tryParse(s.toString().endsWith('Z') ? '$s' : '${s}Z')?.toLocal();
String _when(dynamic s) { final d = _utc(s); return d == null ? '' : DateFormat('d MMM, HH:mm').format(d); }

/// Top-up approvals for managers, procurement manager and procurement — same rules as the web dashboard.
class ApprovalsPage extends StatefulWidget {
  const ApprovalsPage({super.key});
  @override
  State<ApprovalsPage> createState() => _ApprovalsPageState();
}

class _ApprovalsPageState extends State<ApprovalsPage> {
  List<Map<String, dynamic>>? _all;
  String? _error;
  bool _onlyMine = true;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final r = await Api.get('/api/topups');
      setState(() { _all = (r as List).map((e) => Map<String, dynamic>.from(e)).toList(); _error = null; });
    } catch (e) {
      setState(() => _error = e.toString());
    }
  }

  @override
  Widget build(BuildContext context) {
    final list = _all == null ? null : _onlyMine ? _all!.where((t) => t['canAct'] == true).toList() : _all!;
    return Scaffold(
      appBar: AppBar(title: const Text('Approvals')),
      body: RefreshIndicator(
        onRefresh: _load,
        child: ListView(padding: const EdgeInsets.all(16), children: [
          SegmentedButton<bool>(
            segments: [
              ButtonSegment(value: true, label: Text('Needs my action${_all == null ? '' : ' (${_all!.where((t) => t['canAct'] == true).length})'}')),
              const ButtonSegment(value: false, label: Text('All requests')),
            ],
            selected: {_onlyMine}, onSelectionChanged: (s) => setState(() => _onlyMine = s.first),
          ),
          const SizedBox(height: 14),
          if (_error != null) Text(_error!, style: const TextStyle(color: Brand.bad)),
          if (list == null && _error == null) const Padding(padding: EdgeInsets.all(40), child: Center(child: CircularProgressIndicator())),
          if (list != null && list.isEmpty) const Panel(child: Text('Nothing waiting for you ✅', style: TextStyle(color: Brand.ink2))),
          for (final t in list ?? const <Map<String, dynamic>>[])
            Padding(
              padding: const EdgeInsets.only(bottom: 10),
              child: Panel(
                onTap: () async {
                  await Navigator.push(context, MaterialPageRoute(builder: (_) => ApprovalDetailPage(t: t)));
                  _load();
                },
                child: Row(children: [
                  Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Text('${t['employee']}', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                    Text('${aed(t['requestedAmountAed'])} AED · ${_when(t['createdUtc'])}', style: const TextStyle(color: Brand.ink2)),
                    const SizedBox(height: 6),
                    Wrap(spacing: 6, children: [
                      _chip(_statusLabel[t['status']] ?? '${t['status']}', Brand.primary),
                      t['requiresJustification'] == true ? _chip('Above limits', Brand.warn) : _chip('Within limits', Brand.ok),
                    ]),
                  ])),
                  const Icon(Icons.chevron_right),
                ]),
              ),
            ),
        ]),
      ),
    );
  }
}

Widget _chip(String text, Color c) => Container(
    padding: const EdgeInsets.symmetric(horizontal: 9, vertical: 3),
    decoration: BoxDecoration(color: c.withOpacity(.1), borderRadius: BorderRadius.circular(99)),
    child: Text(text, style: TextStyle(color: c, fontSize: 12, fontWeight: FontWeight.w600)));

class ApprovalDetailPage extends StatelessWidget {
  final Map<String, dynamic> t;
  const ApprovalDetailPage({super.key, required this.t});

  @override
  Widget build(BuildContext context) {
    final f = Map<String, dynamic>.from(t['figures'] ?? {});
    final reasons = (t['reasons'] as List? ?? const []).cast<Map>();
    final findings = (t['findings'] as List? ?? const []).cast<Map>();
    final stages = (t['stages'] as List? ?? const []).cast<Map>();
    final status = t['status'] as String?;
    final canAct = t['canAct'] == true;
    final diff = (f['differenceAed'] as num?) ?? 0;
    return Scaffold(
      appBar: AppBar(title: Text('${t['employee']}')),
      body: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 120), children: [
        Text('${aed(t['requestedAmountAed'])} AED', style: const TextStyle(fontSize: 30, fontWeight: FontWeight.w800)),
        Text('Card ••${t['cardLast4'] ?? ''} · requested ${_when(t['createdUtc'])}', style: const TextStyle(color: Brand.ink2)),
        const SizedBox(height: 14),
        // Timeline
        Panel(child: Column(children: [
          for (final s in stages)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 6),
              child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Icon(s['state'] == 'done' ? Icons.check_circle : s['state'] == 'current' ? Icons.radio_button_checked : Icons.radio_button_unchecked,
                    color: s['state'] == 'done' ? Brand.ok : s['state'] == 'current' ? Brand.warn : Brand.line),
                const SizedBox(width: 10),
                Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text('${s['label']}', style: const TextStyle(fontWeight: FontWeight.w600)),
                  Text([if (s['who'] != null) s['who'], if (s['utc'] != null) _when(s['utc']), if (s['state'] == 'current') 'waiting now'].join(' · '),
                      style: const TextStyle(color: Brand.ink2, fontSize: 13)),
                  if (s['note'] != null) Text('“${s['note']}”', style: const TextStyle(fontStyle: FontStyle.italic, fontSize: 13)),
                ])),
              ]),
            ),
        ])),
        const SizedBox(height: 14),
        // Figures
        GridView.count(crossAxisCount: 2, shrinkWrap: true, physics: const NeverScrollableScrollPhysics(), childAspectRatio: 2.2,
            mainAxisSpacing: 10, crossAxisSpacing: 10, children: [
          _fig('Fuel bills', '${aed(f['receiptsTotalAed'])} AED', '${(f['receiptsLitres'] as num? ?? 0).toStringAsFixed(1)} L'),
          _fig('Trips need', '${aed(f['expectedCostAed'])} AED', '${f['tripsCount']} trips · ${(f['tripsKm'] as num? ?? 0).toStringAsFixed(0)} km'),
          _fig('Difference', '${diff > 0 ? '+' : ''}${aed(diff)} AED', f['variancePct'] == null ? '' : '${(f['variancePct'] as num) > 0 ? '+' : ''}${(f['variancePct'] as num).toStringAsFixed(0)}%',
              color: reasons.any((r) => r['kind'] == 'overspend') ? Brand.bad : Brand.ok),
          _fig('Card balance', '${aed(f['estimatedCardBalanceAed'])} AED', 'last top-up ${aed(f['lastTopUpAed'])}'),
        ]),
        const SizedBox(height: 14),
        _title(reasons.isEmpty ? 'Automatic check' : 'Why this needs a check'),
        if (reasons.isEmpty)
          _box('✅ Fuel bills match the logged trips and there are no open findings.', const Color(0xFFECFDF5), const Color(0xFF065F46))
        else
          for (final r in reasons) Padding(padding: const EdgeInsets.only(bottom: 8),
              child: _box('⚠ ${r['text']}', r['kind'] == 'overspend' || r['kind'] == 'notrips' ? const Color(0xFFFEF2F2) : const Color(0xFFFFFBEB),
                  r['kind'] == 'overspend' || r['kind'] == 'notrips' ? const Color(0xFF7F1D1D) : const Color(0xFF78350F))),
        if (t['infoRequest'] != null) ...[
          _title('Question from ${t['infoRequest']['by'] ?? ''}'),
          _box('${t['infoRequest']['note'] ?? ''}', const Color(0xFFFFFBEB), const Color(0xFF78350F)),
        ],
        _title('Employee’s explanation'),
        Text(t['justification'] ?? (t['requiresJustification'] == true ? 'Not written yet.' : 'Not needed — within limits.'),
            style: const TextStyle(height: 1.45)),
        if (findings.isNotEmpty) ...[
          _title('Open findings'),
          for (final x in findings) Padding(padding: const EdgeInsets.only(bottom: 8),
              child: _box('${x['severity'] == 'Critical' ? '🔴' : '🟠'} ${x['message']}', const Color(0xFFF8FAFC), Brand.ink)),
        ],
        if ((t['documents'] as List? ?? const []).isNotEmpty) ...[
          _title('Documents'),
          Text('${(t['documents'] as List).length} document(s) attached — open the web portal to view them.', style: const TextStyle(color: Brand.ink2)),
        ],
        if (t['loaded'] != null) ...[
          const SizedBox(height: 12),
          _box('✅ Loaded ${aed(t['loaded']['amountAed'])} AED by ${t['loaded']['by'] ?? ''} · ${_when(t['loaded']['utc'])}', const Color(0xFFECFDF5), const Color(0xFF065F46)),
        ],
      ]),
      bottomNavigationBar: !canAct ? null : SafeArea(
        child: Padding(
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 12),
          child: Row(children: [
            Expanded(child: OutlinedButton(onPressed: () => _act(context, 'RequestInfo'), child: const Text('Ask'))),
            const SizedBox(width: 8),
            Expanded(child: OutlinedButton(onPressed: () => _act(context, 'Reject'),
                style: OutlinedButton.styleFrom(foregroundColor: Brand.bad), child: const Text('Reject'))),
            const SizedBox(width: 8),
            Expanded(flex: 2, child: FilledButton(
              onPressed: () => status == 'Approved' ? _process(context) : _act(context, 'Approve'),
              style: FilledButton.styleFrom(backgroundColor: Brand.ok, minimumSize: const Size.fromHeight(50)),
              child: Text(status == 'Approved' ? 'Mark processed' : 'Approve'),
            )),
          ]),
        ),
      ),
    );
  }

  Widget _title(String s) => Padding(padding: const EdgeInsets.fromLTRB(0, 16, 0, 8),
      child: Text(s.toUpperCase(), style: const TextStyle(fontSize: 12, letterSpacing: .6, fontWeight: FontWeight.w700, color: Brand.ink2)));

  Widget _box(String text, Color bg, Color fg) => Container(width: double.infinity, padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(color: bg, borderRadius: BorderRadius.circular(12)), child: Text(text, style: TextStyle(color: fg, height: 1.4)));

  Widget _fig(String label, String value, String sub, {Color? color}) => Panel(padding: const EdgeInsets.all(12), child: Column(
      crossAxisAlignment: CrossAxisAlignment.start, mainAxisAlignment: MainAxisAlignment.center, children: [
        Text(label, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
        Text(value, style: TextStyle(fontSize: 17, fontWeight: FontWeight.w700, color: color)),
        if (sub.isNotEmpty) Text(sub, style: const TextStyle(color: Brand.ink2, fontSize: 11)),
      ]));

  Future<void> _act(BuildContext context, String action) async {
    final note = TextEditingController();
    final amount = TextEditingController(text: (t['requestedAmountAed'] as num).toStringAsFixed(0));
    final title = {'Approve': 'Approve top-up', 'Reject': 'Reject top-up', 'RequestInfo': 'Ask the employee'}[action]!;
    final hint = {'Approve': 'Note (optional)', 'Reject': 'Reason (the employee will see this)', 'RequestInfo': 'What should they explain or upload?'}[action]!;
    final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
      title: Text(title),
      content: Column(mainAxisSize: MainAxisSize.min, children: [
        if (action == 'Approve') TextField(controller: amount, keyboardType: TextInputType.number, decoration: InputDecoration(labelText: tr('Amount (AED)'))),
        const SizedBox(height: 10),
        TextField(controller: note, maxLines: 3, decoration: InputDecoration(labelText: hint)),
      ]),
      actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.pop(ctx, true), child: Text(title.split(' ').first))],
    ));
    if (ok != true || !context.mounted) return;
    try {
      await Api.post('/api/topups/${t['id']}/decide',
          {'action': action, 'note': note.text.trim().isEmpty ? null : note.text.trim(), 'amount': double.tryParse(amount.text)});
      if (context.mounted) { snack(context, 'Saved'); Navigator.pop(context); }
    } catch (e) {
      if (context.mounted) snack(context, e.toString(), error: true);
    }
  }

  Future<void> _process(BuildContext context) async {
    final amount = TextEditingController(text: (t['requestedAmountAed'] as num).toStringAsFixed(0));
    final ref = TextEditingController();
    final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
      title: const Text('Mark as processed'),
      content: Column(mainAxisSize: MainAxisSize.min, children: [
        Text('Load the amount on ENOC card ••${t['cardLast4'] ?? ''}, then record it here.', style: const TextStyle(color: Brand.ink2)),
        const SizedBox(height: 10),
        TextField(controller: amount, keyboardType: TextInputType.number, decoration: InputDecoration(labelText: tr('Amount loaded (AED)'))),
        const SizedBox(height: 10),
        TextField(controller: ref, decoration: InputDecoration(labelText: tr('Reference (ENOC / PO no.)'))),
      ]),
      actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Processed'))],
    ));
    if (ok != true || !context.mounted) return;
    try {
      await Api.post('/api/topups/${t['id']}/loaded',
          {'amountAed': double.tryParse(amount.text), 'reference': ref.text.trim().isEmpty ? null : ref.text.trim(), 'note': null});
      if (context.mounted) { snack(context, 'Recorded — the employee has been notified'); Navigator.pop(context); }
    } catch (e) {
      if (context.mounted) snack(context, e.toString(), error: true);
    }
  }
}
