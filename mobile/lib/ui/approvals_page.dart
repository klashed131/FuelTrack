import 'dart:typed_data';
import 'package:flutter/material.dart' hide Text;
import 't.dart';
import 'package:flutter/widgets.dart' as w;
import '../i18n.dart';
import 'package:intl/intl.dart';
import '../api.dart';
import '../app_state.dart';
import 'theme.dart';
import 'mic_button.dart';

const _office = {'Manager', 'Finance', 'Admin', 'Procurement', 'ProcurementManager', 'Developer'};
/// Office staff, or a super user (full access everywhere, whatever their job role).
bool isOfficeRole(String? role) => _office.contains(role) || AppState.I.me?['isSuperUser'] == true;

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
                      if (t['kind'] == 'Reimbursement') _chip('Fuel reimbursement', Brand.warn),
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
    final claim = t['kind'] == 'Reimbursement' && t['claim'] is Map ? Map<String, dynamic>.from(t['claim']) : null;
    return Scaffold(
      appBar: AppBar(title: Text('${t['employee']}')),
      body: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 120), children: [
        Text('${aed(t['requestedAmountAed'])} AED', style: const TextStyle(fontSize: 30, fontWeight: FontWeight.w800)),
        Text('${claim != null ? tr('Fuel reimbursement') : 'Card ••${t['cardLast4'] ?? ''}'} · requested ${_when(t['createdUtc'])}', style: const TextStyle(color: Brand.ink2)),
        const SizedBox(height: 14),
        if (claim != null) ...[_claim(context, claim), const SizedBox(height: 14)],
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
        // v0.14.0: Tarahum AI's recommendation (the approver decides)
        if (t['ai'] is Map) ...[
          _title('Tarahum AI review'),
          _box('${{'Approve': 'Recommends approve', 'Reject': 'Recommends reject', 'AskMore': 'Recommends asking for more'}[t['ai']['recommendation']] ?? t['ai']['recommendation']}'
              ' (${t['ai']['confidence'] ?? ''})\n• ${((t['ai']['reasons'] as List?) ?? const []).join('\n• ')}'
              '${t['ai']['askFor'] != null ? '\n${t['ai']['askFor']}' : ''}',
              t['ai']['recommendation'] == 'Approve' ? const Color(0xFFECFDF5) : t['ai']['recommendation'] == 'Reject' ? const Color(0xFFFEF2F2) : const Color(0xFFFFFBEB),
              t['ai']['recommendation'] == 'Approve' ? const Color(0xFF065F46) : t['ai']['recommendation'] == 'Reject' ? const Color(0xFF7F1D1D) : const Color(0xFF78350F)),
        ],
        if (t['owed'] is Map && t['owed']['method'] == 'ReduceTopUp')
          Padding(padding: const EdgeInsets.only(top: 8), child: _box('${tr('To be loaded on the card')}: ${aed(t['loadAed'])} AED', Brand.soft, Brand.primary)),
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
          for (final d in (t['documents'] as List).cast<Map>())
            ListTile(
              contentPadding: EdgeInsets.zero, leading: const Icon(Icons.attach_file),
              title: w.Text('${d['name']}'), trailing: const Icon(Icons.open_in_new, size: 18),
              onTap: () => _openDoc(context, '${d['name']}'),
            ),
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
              onPressed: () => status == 'Approved' ? (claim != null ? _processClaim(context) : _process(context)) : _act(context, 'Approve'),
              style: FilledButton.styleFrom(backgroundColor: Brand.ok, minimumSize: const Size.fromHeight(50)),
              child: Text(status == 'Approved' ? 'Mark processed' : 'Approve'),
            )),
          ]),
        ),
      ),
    );
  }

  Widget _claim(BuildContext context, Map<String, dynamic> c) {
    final hist = (c['history'] as List? ?? const []).cast<Map>();
    final days = c['daysAfterPurchase'] as num?;
    Widget row(String l, Object? v, {Color? color}) => Padding(padding: const EdgeInsets.symmetric(vertical: 3), child: Row(children: [
          SizedBox(width: 130, child: Text(l, style: const TextStyle(color: Brand.ink2, fontSize: 13))),
          Expanded(child: w.Text('${v ?? '—'}', style: TextStyle(fontWeight: FontWeight.w600, color: color))),
        ]));
    return Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
      Row(children: [
        _chip(tr('Fuel reimbursement'), Brand.warn),
        const Spacer(),
        TextButton.icon(onPressed: () => _openDoc(context, 'Fuel invoice.jpg'), icon: const Icon(Icons.receipt_long, size: 18), label: const Text('Invoice')),
      ]),
      row('Invoice date', _when(c['receiptUtc'])),
      row('Claimed after', days == null ? null : '${days.toInt()} ${tr('days')}', color: days != null && days > 30 ? Brand.bad : null),
      row('Station', c['station']),
      row('Invoice no.', c['receiptNumber']),
      row('Litres', (c['litres'] as num?)?.toStringAsFixed(2)),
      row('Plate on invoice', c['plate'], color: c['plateMatches'] == false ? Brand.bad : Brand.ok),
      row('Registered car', c['registeredPlate']),
      const SizedBox(height: 8),
      Text('Reason given', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
      w.Text('${c['reason'] ?? ''}', style: const TextStyle(height: 1.4)),
      const SizedBox(height: 10),
      _box('${tr('Claims in the last 12 months')}: ${c['historyCount'] ?? 0} · ${aed(c['historyAed'] as num?)} AED',
          ((c['historyCount'] as num?) ?? 0) >= 3 ? const Color(0xFFFEF2F2) : const Color(0xFFF8FAFC),
          ((c['historyCount'] as num?) ?? 0) >= 3 ? const Color(0xFF7F1D1D) : Brand.ink),
      for (final h in hist.take(5))
        Padding(padding: const EdgeInsets.only(top: 6), child: w.Text('• ${_when(h['createdUtc'])} · ${aed(h['amountAed'] as num?)} AED · ${tr('${h['status']}')}'
            '${h['reason'] == null ? '' : ' — ${h['reason']}'}', style: const TextStyle(fontSize: 13, color: Brand.ink2))),
      if (c['processed'] != null) ...[
        const SizedBox(height: 10),
        _box('✅ ${tr('Processed for payment')} · ${c['processed']['by'] ?? ''} · ${_when(c['processed']['utc'])}', const Color(0xFFECFDF5), const Color(0xFF065F46)),
      ],
    ]));
  }

  Future<void> _openDoc(BuildContext context, String name) async {
    try {
      final b = await Api.bytes('/api/topups/${t['id']}/documents/${Uri.encodeComponent(name)}');
      if (!context.mounted) return;
      await Navigator.push(context, MaterialPageRoute(builder: (_) => Scaffold(
        appBar: AppBar(title: w.Text(name)),
        backgroundColor: Colors.black,
        body: InteractiveViewer(maxScale: 6, child: Center(child: Image.memory(Uint8List.fromList(b)))),
      )));
    } catch (e) {
      if (context.mounted) snack(context, e.toString(), error: true);
    }
  }

  Future<void> _processClaim(BuildContext context) async {
    final note = TextEditingController();
    final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
      title: const Text('Mark processed for payment'),
      content: Column(mainAxisSize: MainAxisSize.min, children: [
        const Text('The approved amount will be paid with the employee’s next salary.', style: TextStyle(color: Brand.ink2)),
        const SizedBox(height: 10),
        TextField(controller: note, decoration: InputDecoration(suffixIcon: MicButton(controller: note), labelText: tr('Note (optional)'))),
      ]),
      actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Processed'))],
    ));
    if (ok != true || !context.mounted) return;
    try {
      await Api.post('/api/reimbursements/${t['id']}/processed', {'note': note.text.trim().isEmpty ? null : note.text.trim()});
      if (context.mounted) { snack(context, 'Recorded — the employee has been notified'); Navigator.pop(context); }
    } catch (e) {
      if (context.mounted) snack(context, e.toString(), error: true);
    }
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
    // v0.17.16 (agreed 27 Dec 2026): the amount to LOAD by the rules (requested − Tarahum fuel used for personal km); only an admin or super user can approve more
    final owed = t['owed'] is Map && t['owed']['method'] == 'ReduceTopUp' ? ((t['owed']['aed'] as num?) ?? 0) : 0;
    final rule = ((t['loadAed'] as num?) ?? ((t['requestedAmountAed'] as num) - owed)).round();
    final amount = TextEditingController(text: '$rule');
    final title = {'Approve': 'Approve top-up', 'Reject': 'Reject top-up', 'RequestInfo': 'Ask the employee'}[action]!;
    final hint = {'Approve': 'Note (optional)', 'Reject': 'Reason (the employee will see this)', 'RequestInfo': 'What should they explain or upload?'}[action]!;
    final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
      title: Text(title),
      content: Column(mainAxisSize: MainAxisSize.min, children: [
        if (action == 'Approve') ...[
          Container(
            width: double.infinity, padding: const EdgeInsets.all(10), margin: const EdgeInsets.only(bottom: 10),
            decoration: BoxDecoration(color: const Color(0xFFEEF2FF), borderRadius: BorderRadius.circular(12)),
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              w.Text('✦ ${tr('Amount to load by the rules')}: $rule AED', style: const TextStyle(fontWeight: FontWeight.w800)),
              if (owed > 0) w.Text('${tr('Requested')} ${(t['requestedAmountAed'] as num).toStringAsFixed(0)} − ${owed.toStringAsFixed(2)} ${tr('Tarahum fuel used for personal km')}', style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
              const SizedBox(height: 4),
              Text('You can approve less, not more. Only an admin or super user can approve more than the rules allow (with a reason in the note).', style: const TextStyle(color: Brand.ink2, fontSize: 12)),
            ]),
          ),
          TextField(controller: amount, keyboardType: TextInputType.number, decoration: InputDecoration(labelText: tr('Amount to load (AED)'))),
        ],
        const SizedBox(height: 10),
        TextField(controller: note, maxLines: 3, decoration: InputDecoration(suffixIcon: MicButton(controller: note), labelText: hint)),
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
    final amount = TextEditingController(text: ((t['loadAed'] as num?) ?? (t['requestedAmountAed'] as num)).toStringAsFixed(0));   // v0.17.16: the approved amount to load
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
