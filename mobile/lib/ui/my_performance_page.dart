// v0.16 (agreed with Faraz Moula, 25 Dec 2026): My performance (every role) and the monthly Top of the month.
// (c) 2026 Faraz Moula. All rights reserved.
import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../api.dart';
import '../i18n.dart';
import 'theme.dart';
import 'fuel_statement.dart' show AskAiPage;

Color _tone(String? t) => switch (t) { 'good' => Brand.ok, 'ok' => Brand.warn, 'bad' => Brand.bad, _ => Brand.primary };
String _toneOf(num? p) => p == null ? 'info' : p >= 85 ? 'good' : p >= 60 ? 'ok' : 'bad';

class MyPerformancePage extends StatefulWidget {
  final bool top;
  const MyPerformancePage({super.key, this.top = false});
  @override
  State<MyPerformancePage> createState() => _MyPerformancePageState();
}

class _MyPerformancePageState extends State<MyPerformancePage> {
  late bool _top = widget.top;
  Map<String, dynamic>? _me, _board;
  String? _error;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    setState(() => _error = null);
    try {
      if (_top) {
        _board = Map<String, dynamic>.from(await Api.get('/api/performance/leaderboard') as Map);
      } else {
        _me = Map<String, dynamic>.from(await Api.get('/api/me/performance') as Map);
      }
      if (mounted) setState(() {});
    } catch (e) {
      if (mounted) setState(() => _error = '$e');
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: const BrandTitle('My performance')),
      body: RefreshIndicator(
        onRefresh: _load,
        child: ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 32), children: [
          SegmentedButton<bool>(
            segments: [ButtonSegment(value: false, label: Text(tr('Me'))), ButtonSegment(value: true, label: Text(tr('Top of the month')))],
            selected: {_top},
            onSelectionChanged: (s) { setState(() => _top = s.first); _load(); },
          ),
          const SizedBox(height: 14),
          if (_error != null) Panel(child: Text(_error!, style: const TextStyle(color: Brand.bad)))
          else if (_top ? _board == null : _me == null) const Padding(padding: EdgeInsets.all(40), child: Center(child: CircularProgressIndicator()))
          else if (_top) ..._boardView(_board!)
          else ..._meView(_me!),
        ]),
      ),
    );
  }

  List<Widget> _meView(Map<String, dynamic> p) {
    final score = p['score'] as num?;
    final parts = (p['parts'] as List? ?? const []).cast<Map>();
    final ind = (p['indicators'] as List? ?? const []).cast<Map>();
    final tips = (p['tips'] as List? ?? const []).map((e) => '$e').toList();
    final sum = (p['summary'] as List? ?? const []).map((e) => '$e').toList();
    final trend = (p['trend'] as List? ?? const []).cast<Map>();
    return [
      Panel(child: Row(children: [
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('${p['role']}', style: const TextStyle(color: Brand.ink2)),
          if (p['rank'] != null) Text('${tr('Rank')} ${p['rank']} ${tr('of')} ${p['of']}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 18)),
          Text('${p['from']} – ${p['to']}', style: const TextStyle(color: Brand.ink2, fontSize: 12)),
        ])),
        if (p['role'] != 'Staff')
          Container(
            width: 86, height: 86,
            decoration: BoxDecoration(shape: BoxShape.circle, border: Border.all(color: _tone(_toneOf(score)), width: 4)),
            alignment: Alignment.center,
            child: Column(mainAxisSize: MainAxisSize.min, children: [
              Text(score == null ? '—' : '$score', style: TextStyle(fontSize: 26, fontWeight: FontWeight.w900, color: _tone(_toneOf(score)))),
              Padding(padding: const EdgeInsets.symmetric(horizontal: 6), child: Text('${p['rating']}', textAlign: TextAlign.center, style: const TextStyle(fontSize: 9.5, color: Brand.ink2), maxLines: 2)),
            ]),
          ),
      ])),
      if (tips.isNotEmpty) ...[
        const SizedBox(height: 12),
        Container(
          padding: const EdgeInsets.all(16),
          decoration: BoxDecoration(color: const Color(0xFFFFFBEB), borderRadius: BorderRadius.circular(18), border: Border.all(color: const Color(0xFFFDE68A))),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            const Text('💡 How to do better', style: TextStyle(fontWeight: FontWeight.w800)),
            const SizedBox(height: 6),
            for (final t in tips) Padding(padding: const EdgeInsets.only(bottom: 4), child: Text('• $t')),
            const SizedBox(height: 6),
            const AiPlanCard(),   // v0.17.16: the plan is made by itself
            const SizedBox(height: 6),
            OutlinedButton.icon(
              icon: const Icon(Icons.auto_awesome, size: 18),
              label: Text(tr('Ask Tarahum AI more')),
              onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => AskAiPage(page: 'performance', first: tr('How can I improve my score? Give me a plan for this month.')))),
            ),
          ]),
        ),
      ],
      if (parts.isNotEmpty) ...[
        const SizedBox(height: 12),
        Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          const Text('How the score is made', style: TextStyle(fontWeight: FontWeight.w800)),
          const SizedBox(height: 8),
          for (final x in parts) _bar('${x['label']}', '${x['weight']}% · ${tr('${x['meaning']}')}', x['points'] as num?),
        ])),
      ],
      if (ind.isNotEmpty) ...[
        const SizedBox(height: 12),
        Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          const Text('Key figures', style: TextStyle(fontWeight: FontWeight.w800)),
          const SizedBox(height: 6),
          for (final x in ind)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 7),
              child: Row(children: [
                Container(width: 10, height: 10, decoration: BoxDecoration(color: _tone(x['tone'] as String?), shape: BoxShape.circle)),
                const SizedBox(width: 10),
                Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text('${x['label']}', style: const TextStyle(fontWeight: FontWeight.w600)),
                  if (x['note'] != null) Text('${x['note']}', style: const TextStyle(color: Brand.ink2, fontSize: 12)),
                ])),
                Column(crossAxisAlignment: CrossAxisAlignment.end, children: [
                  Text('${x['value']}', style: const TextStyle(fontWeight: FontWeight.w800)),
                  if (x['team'] != null) Text('${x['team']}', style: const TextStyle(color: Brand.ink2, fontSize: 12)),
                ]),
              ]),
            ),
        ])),
      ],
      if (sum.isNotEmpty) ...[
        const SizedBox(height: 12),
        Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          const Text('Summary', style: TextStyle(fontWeight: FontWeight.w800)),
          const SizedBox(height: 6),
          for (final s in sum) Padding(padding: const EdgeInsets.only(bottom: 4), child: Text('• $s')),
        ])),
      ],
      if (trend.any((t) => t['score'] != null)) ...[
        const SizedBox(height: 12),
        Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          const Text('Score, last 6 months', style: TextStyle(fontWeight: FontWeight.w800)),
          const SizedBox(height: 8),
          for (final t in trend) _bar('${t['month']}', null, t['score'] as num?),
        ])),
      ],
    ];
  }

  Widget _bar(String label, String? note, num? v) => Padding(
        padding: const EdgeInsets.symmetric(vertical: 6),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            Expanded(child: Text(label, style: const TextStyle(fontWeight: FontWeight.w600))),
            Text(v == null ? tr('no data') : '$v / 100', style: TextStyle(fontWeight: FontWeight.w800, color: _tone(_toneOf(v)))),
          ]),
          if (note != null) Text(note, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
          const SizedBox(height: 4),
          ClipRRect(
            borderRadius: BorderRadius.circular(6),
            child: LinearProgressIndicator(value: ((v ?? 0) / 100).clamp(0, 1).toDouble(), minHeight: 9, backgroundColor: Brand.line, color: _tone(_toneOf(v))),
          ),
        ]),
      );

  List<Widget> _boardView(Map<String, dynamic> r) {
    Widget list(String title, List rows, num? count, num? mine) => Padding(
          padding: const EdgeInsets.only(bottom: 12),
          child: Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(title, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
            const SizedBox(height: 6),
            if (rows.isEmpty) const Text('No scores yet this month.', style: TextStyle(color: Brand.ink2)),
            for (var i = 0; i < rows.length; i++)
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 6),
                child: Row(children: [
                  SizedBox(width: 32, child: Text(i < 3 ? ['🥇', '🥈', '🥉'][i] : '${i + 1}.', style: const TextStyle(fontSize: 18))),
                  Expanded(child: Text('${rows[i]['name']}', style: const TextStyle(fontWeight: FontWeight.w700))),
                  Text('${rows[i]['score']}', style: TextStyle(fontWeight: FontWeight.w900, fontSize: 18, color: _tone(_toneOf(rows[i]['score'] as num?)))),
                ]),
              ),
            if (mine != null) Padding(padding: const EdgeInsets.only(top: 6), child: Text('${tr('You are')} $mine ${tr('of')} $count', style: const TextStyle(color: Brand.ink2))),
          ])),
        );
    return [
      list(tr('Top drivers'), r['drivers'] as List? ?? const [], r['driversCount'] as num?, r['myDriverRank'] as num?),
      list(tr('Top helpers'), r['helpers'] as List? ?? const [], r['helpersCount'] as num?, r['myHelperRank'] as num?),
      if (((r['supervisorsCount'] as num?) ?? 0) > 0) list(tr('Top supervisors'), r['supervisors'] as List? ?? const [], r['supervisorsCount'] as num?, r['mySupervisorRank'] as num?),
    ];
  }
}


/// v0.17.16 (agreed 27 Dec 2026): Tarahum AI's plan for this month, made by itself when the page opens (kept for the day).
class AiPlanCard extends StatefulWidget {
  const AiPlanCard({super.key});
  @override
  State<AiPlanCard> createState() => _AiPlanCardState();
}

class _AiPlanCardState extends State<AiPlanCard> {
  static String? _kept, _keptDay;
  String? _plan;
  bool _failed = false;

  @override
  void initState() {
    super.initState();
    final day = DateTime.now().toIso8601String().substring(0, 10) + (AppLang.isAr ? 'ar' : 'en');
    if (_keptDay == day && _kept != null) { _plan = _kept; return; }
    Api.post('/api/assistant/chat', {'question': tr('How can I improve my score? Give me a plan for this month.'), 'history': [], 'lang': AppLang.isAr ? 'ar' : 'en', 'page': 'performance'})
        .then((r) { _kept = '${r['answer']}'.replaceAll('**', ''); _keptDay = day; if (mounted) setState(() => _plan = _kept); })
        .catchError((_) { if (mounted) setState(() => _failed = true); });
  }

  @override
  Widget build(BuildContext context) {
    if (_failed) return const SizedBox.shrink();
    return AnimatedSwitcher(duration: const Duration(milliseconds: 350), child: Container(
      key: ValueKey(_plan == null),
      width: double.infinity,
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(gradient: const LinearGradient(colors: [Color(0xFFEEF2FF), Color(0xFFECFEFF)]), borderRadius: BorderRadius.circular(14), border: Border.all(color: const Color(0xFFC7D2FE))),
      child: _plan == null
          ? Row(children: [const SizedBox(width: 16, height: 16, child: CircularProgressIndicator(strokeWidth: 2)), const SizedBox(width: 10), Expanded(child: Text(tr('Tarahum AI is making your plan for this month…'), style: const TextStyle(color: Brand.ink2)))])
          : Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('✦ ${tr('Your plan from Tarahum AI')}', style: const TextStyle(fontWeight: FontWeight.w800, color: Color(0xFF3730A3))),
              const SizedBox(height: 4),
              SelectableText(_plan!, style: const TextStyle(height: 1.4)),
            ]),
    ));
  }
}
