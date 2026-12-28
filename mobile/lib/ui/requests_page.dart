import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import 'package:intl/intl.dart';
import '../api.dart';
import 'theme.dart';
import 'fuel_statement.dart';
import 'onboarding_page.dart' show scanPaper;
import 'mic_button.dart';

const _statusText = {
  'PendingJustification': ('Explanation needed', Brand.warn),
  'PendingApproval': ('With your manager', Brand.warn),
  'InfoRequested': ('Question for you', Brand.warn),
  'ManagerApproved': ('With procurement manager', Brand.warn),
  'Approved': ('Approved · being processed', Brand.primary),
  'ToppedUp': ('Card loaded', Brand.ok),
  'Rejected': ('Rejected', Brand.bad),
};

/// Card balance + top-up requests (needs a connection).
class RequestsPage extends StatefulWidget {
  const RequestsPage({super.key});
  @override
  State<RequestsPage> createState() => _RequestsPageState();
}

class _RequestsPageState extends State<RequestsPage> {
  List<dynamic>? _cards, _requests;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final c = (await Api.get('/api/topups/cards') as List)
          .map((x) {
            final m = Map<String, dynamic>.from(x as Map);
            return m['card'] is Map ? (Map<String, dynamic>.from(m['card'] as Map)..['openRequest'] = m['openRequest']) : m;
          }).toList();
      final r = await Api.get('/api/topups');
      setState(() { _cards = c; _requests = (r as List).where((x) => x['isMine'] == true).toList(); _error = null; });
    } catch (e) {
      setState(() => _error = e.toString());
    }
  }

  /// v0.14.0: the request shows the fuel statement first; what is owed for personal km is taken off the top-up or covered
  /// by own fuel; fuel the km can't explain needs an explanation, with evidence that Tarahum AI reads for the approvers.
  Future<void> _request(Map card) async {
    Map<String, dynamic> p;
    try {
      p = Map<String, dynamic>.from(await Api.post('/api/topups/preview', {'fuelCardId': card['id']}));
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
      return;
    }
    if (!mounted) return;
    final st = p['statement'] is Map ? Map<String, dynamic>.from(p['statement'] as Map) : null;
    final r = st == null ? <String, dynamic>{} : Map<String, dynamic>.from(st['result'] as Map);
    final needs = p['needsExplanation'] == true;
    final owed = (r['owedAed'] as num?)?.toDouble() ?? 0;
    final amount = TextEditingController(text: (card['standardTopUpAed'] as num).toStringAsFixed(0));
    final text = TextEditingController();
    var settle = 'ReduceTopUp';
    final docs = <String>[];
    final ok = await showModalBottomSheet<bool>(context: context, isScrollControlled: true, useSafeArea: true, builder: (ctx) => StatefulBuilder(builder: (ctx, set) {
      final asked = double.tryParse(amount.text) ?? 0;
      final load = settle == 'ReduceTopUp' ? (asked - owed).clamp(0, double.infinity) : asked;
      return Padding(
        padding: EdgeInsets.fromLTRB(16, 16, 16, MediaQuery.of(ctx).viewInsets.bottom + 16),
        child: ListView(shrinkWrap: true, children: [
          const Text('Request a top-up', style: TextStyle(fontSize: 20, fontWeight: FontWeight.w800)),
          const SizedBox(height: 4),
          const Text('Your fuel statement first:', style: TextStyle(color: Brand.ink2)),
          const SizedBox(height: 10),
          if (st != null) ...StatementSteps.build(st, compact: true),
          if (owed > 0.5) ...[
            const SizedBox(height: 4),
            const Text('How do you pay back the personal fuel?', style: TextStyle(fontWeight: FontWeight.w800)),
            RadioListTile<String>(contentPadding: EdgeInsets.zero, value: 'ReduceTopUp', groupValue: settle, onChanged: (v) => set(() => settle = v!),
                title: Text('${tr('Take it off this top-up')} (− ${aed(owed)} AED)')),
            RadioListTile<String>(contentPadding: EdgeInsets.zero, value: 'OwnFuel', groupValue: settle, onChanged: (v) => set(() => settle = v!),
                title: const Text('I will fill with my own fuel'), subtitle: const Text('Upload that bill as paid from your own pocket.')),
          ],
          const SizedBox(height: 8),
          TextField(controller: amount, keyboardType: TextInputType.number, onChanged: (_) => set(() {}), decoration: InputDecoration(labelText: tr('Amount (AED)'))),
          if (owed > 0.5 && settle == 'ReduceTopUp')
            Padding(padding: const EdgeInsets.only(top: 6), child: Text('${tr('To be loaded on your card')}: ${aed(load)} AED', style: const TextStyle(fontWeight: FontWeight.w700, color: Brand.primary))),
          const SizedBox(height: 10),
          if (needs)
            Container(padding: const EdgeInsets.all(12), decoration: BoxDecoration(color: const Color(0xFFFEF2F2), borderRadius: BorderRadius.circular(12)),
                child: const Text('Some fuel can\'t be explained by your km. Please explain what happened and attach evidence if you have it (receipts, messages, invoices). Tarahum AI checks it for your manager.',
                    style: TextStyle(color: Color(0xFF7F1D1D)))),
          const SizedBox(height: 10),
          TextField(controller: text, maxLines: 3, decoration: InputDecoration(suffixIcon: MicButton(controller: text), labelText: needs ? tr('Your explanation (required)') : tr('Note (optional)'))),
          const SizedBox(height: 8),
          Wrap(spacing: 8, runSpacing: 8, crossAxisAlignment: WrapCrossAlignment.center, children: [
            OutlinedButton.icon(
              onPressed: () async {
                final r = await scanPaper(ctx, 'Evidence');
                if (r != null) set(() => docs.add(r.$1));
              },
              icon: const Icon(Icons.attach_file), label: const Text('Attach evidence')),
            if (docs.isNotEmpty) Text('${docs.length} ${tr('attached')}', style: const TextStyle(color: Brand.ok, fontWeight: FontWeight.w700)),
          ]),
          const SizedBox(height: 16),
          FilledButton(onPressed: () => Navigator.pop(ctx, true), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)), child: const Text('Submit request')),
        ]),
      );
    }));
    if (ok != true) return;
    if (needs && text.text.trim().length < 10) { if (mounted) snack(context, 'Please write a short explanation.', error: true); return; }
    try {
      final res = await Api.post('/api/topups', {'fuelCardId': card['id'], 'amount': double.tryParse(amount.text) ?? card['standardTopUpAed'],
        'justification': text.text.trim().isEmpty ? null : text.text.trim(), 'settleMethod': owed > 0.5 ? settle : null});
      for (final d in docs) {
        try { await Api.multipart('/api/topups/${res['id']}/documents', {}, d, field: 'file'); } catch (_) {}
      }
      if (mounted) snack(context, 'Request sent to your manager.');
      _load();
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    }
  }

  Future<void> _reply(Map r) async {
    final text = TextEditingController();
    final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
      title: const Text('Reply'),
      content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
        if (r['infoRequest']?['note'] != null) Text('${r['infoRequest']['by']}: ${r['infoRequest']['note']}', style: const TextStyle(color: Brand.ink2)),
        const SizedBox(height: 10),
        TextField(controller: text, maxLines: 4, decoration: InputDecoration(suffixIcon: MicButton(controller: text), labelText: tr('Your explanation'))),
        const SizedBox(height: 6),
        TextButton.icon(onPressed: () async {
          final d = await scanPaper(ctx, 'Evidence');
          if (d == null) return;
          try { await Api.multipart('/api/topups/${r['id']}/documents', {}, d.$1, field: 'file'); if (ctx.mounted) snack(ctx, 'Evidence attached.'); } catch (e) { if (ctx.mounted) snack(ctx, e.toString(), error: true); }
        }, icon: const Icon(Icons.attach_file), label: const Text('Attach evidence')),
      ]),
      actions: [TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')), FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Send'))],
    ));
    if (ok != true) return;
    try {
      await Api.post('/api/topups/${r['id']}/justify', {'justification': text.text.trim()});
      if (mounted) snack(context, 'Reply sent.');
      _load();
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: const BrandTitle('Fuel card & top-ups')),
      body: RefreshIndicator(
        onRefresh: _load,
        child: _error != null
            ? ListView(padding: const EdgeInsets.all(24), children: [Text(_error!, style: const TextStyle(color: Brand.bad))])
            : _cards == null
                ? const Center(child: CircularProgressIndicator())
                : ListView(padding: const EdgeInsets.all(16), children: [
                    if (_cards!.isEmpty) const Panel(child: Text('No fuel card is assigned to you yet.', style: TextStyle(color: Brand.ink2))),
                    for (final c in _cards!) ...[
                      Card(color: Brand.navy, child: Padding(padding: const EdgeInsets.all(20), child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                        Text('${c['provider']} ••${c['cardLast4']}', style: const TextStyle(color: Colors.white70)),
                        const SizedBox(height: 6),
                        Text('${aed(c['balanceAed'])} AED', style: const TextStyle(color: Colors.white, fontSize: 30, fontWeight: FontWeight.w800)),
                        const Text('estimated balance', style: TextStyle(color: Colors.white60, fontSize: 12)),
                        const SizedBox(height: 14),
                        if (c['openRequest'] == null)
                          FilledButton(onPressed: () => _request(c), style: FilledButton.styleFrom(backgroundColor: Colors.white, foregroundColor: Brand.navy), child: const Text('Request a top-up'))
                        else
                          const Text('You have an open request (see below).', style: TextStyle(color: Colors.white70)),
                      ]))),
                      const SizedBox(height: 16),
                    ],
                    const Text('My requests', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
                    const SizedBox(height: 8),
                    if (_requests!.isEmpty) const Text('No requests yet.', style: TextStyle(color: Brand.ink2)),
                    for (final r in _requests!) _requestRow(r),
                  ]),
      ),
    );
  }

  Widget _requestRow(Map r) {
    final (label, color) = _statusText[r['status']] ?? (r['status'] as String, Brand.ink2);
    final needsReply = r['status'] == 'InfoRequested' || r['status'] == 'PendingJustification';
    final when = DateTime.tryParse('${r['createdUtc']}Z')?.toLocal();
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Panel(
        padding: const EdgeInsets.all(14),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            Text('${aed(r['requestedAmountAed'])} AED', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
            const Spacer(),
            Container(padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 3), decoration: BoxDecoration(color: color.withOpacity(.1), borderRadius: BorderRadius.circular(99)),
                child: Text(label, style: TextStyle(color: color, fontWeight: FontWeight.w600, fontSize: 12))),
          ]),
          if (when != null) Text(DateFormat('d MMM yyyy, HH:mm').format(when), style: const TextStyle(color: Brand.ink2, fontSize: 12)),
          const SizedBox(height: 8),
          Row(children: [
            for (final s in (r['stages'] as List? ?? const []))
              Expanded(child: Column(children: [
                Icon(s['state'] == 'done' ? Icons.check_circle : s['state'] == 'current' ? Icons.radio_button_checked : Icons.radio_button_unchecked,
                    size: 20, color: s['state'] == 'done' ? Brand.ok : s['state'] == 'current' ? Brand.warn : Brand.line),
                Text('${s['label']}', textAlign: TextAlign.center, style: const TextStyle(fontSize: 10, color: Brand.ink2)),
              ])),
          ]),
          if (needsReply) ...[
            const SizedBox(height: 10),
            FilledButton(onPressed: () => _reply(r), child: const Text('Reply')),
          ],
        ]),
      ),
    );
  }
}
