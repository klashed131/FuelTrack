import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import 'package:intl/intl.dart';
import '../api.dart';
import 'theme.dart';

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

  Future<void> _request(Map card) async {
    Map<String, dynamic> p;
    try {
      p = Map<String, dynamic>.from(await Api.post('/api/topups/preview', {'fuelCardId': card['id']}));
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
      return;
    }
    if (!mounted) return;
    final j = p['justification'], x = p['input'];
    final needs = j['requiresJustification'] == true;
    final reasons = (j['reasons'] as List).cast<String>();
    final amount = TextEditingController(text: (card['standardTopUpAed'] as num).toStringAsFixed(0));
    final text = TextEditingController();
    final ok = await showModalBottomSheet<bool>(context: context, isScrollControlled: true, builder: (ctx) => Padding(
      padding: EdgeInsets.fromLTRB(20, 20, 20, MediaQuery.of(ctx).viewInsets.bottom + 20),
      child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        const Text('Request a top-up', style: TextStyle(fontSize: 20, fontWeight: FontWeight.w700)),
        const SizedBox(height: 8),
        Text('Since your last top-up: fuel bills ${aed(x['receiptsSinceAed'])} AED · your trips need ${aed(x['expectedCostAed'])} AED '
            '(${x['tripsSinceCount']} trips, ${(x['tripsSinceKm'] as num).toStringAsFixed(0)} km).', style: const TextStyle(color: Brand.ink2)),
        const SizedBox(height: 12),
        if (needs)
          Container(padding: const EdgeInsets.all(12), decoration: BoxDecoration(color: const Color(0xFFFFFBEB), borderRadius: BorderRadius.circular(12)),
              child: Text('Please explain:\n• ${reasons.join('\n• ')}', style: const TextStyle(color: Color(0xFF78350F))))
        else
          Container(padding: const EdgeInsets.all(12), decoration: BoxDecoration(color: const Color(0xFFECFDF5), borderRadius: BorderRadius.circular(12)),
              child: const Text('✅ Everything is within limits.', style: TextStyle(color: Color(0xFF065F46)))),
        const SizedBox(height: 12),
        TextField(controller: amount, keyboardType: TextInputType.number, decoration: InputDecoration(labelText: tr('Amount (AED)'))),
        const SizedBox(height: 10),
        TextField(controller: text, maxLines: 3, decoration: InputDecoration(labelText: needs ? 'Your explanation (required)' : 'Note (optional)')),
        const SizedBox(height: 16),
        FilledButton(onPressed: () => Navigator.pop(ctx, true), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)), child: const Text('Submit request')),
      ]),
    ));
    if (ok != true) return;
    if (needs && text.text.trim().length < 10) { if (mounted) snack(context, 'Please write a short explanation.', error: true); return; }
    try {
      await Api.post('/api/topups', {'fuelCardId': card['id'], 'amount': double.tryParse(amount.text) ?? card['standardTopUpAed'], 'justification': text.text.trim().isEmpty ? null : text.text.trim()});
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
        TextField(controller: text, maxLines: 4, decoration: InputDecoration(labelText: tr('Your explanation'))),
        const SizedBox(height: 6),
        const Text('To upload documents, use the web portal (Settings → Open web portal).', style: TextStyle(fontSize: 12, color: Brand.ink2)),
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
