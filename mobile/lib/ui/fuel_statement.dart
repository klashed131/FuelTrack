// v0.14.0 (agreed with Faraz Moula, 24 Dec 2026): the staff fuel statement and Help (FAQs + Ask Tarahum AI).
//   Odometer km − recorded work km = personal km. Personal km × the car's consumption − own fuel − paid back = what you owe.
// (c) 2026 Faraz Moula. All rights reserved.
import 'package:flutter/material.dart' hide Text;
import 'package:intl/intl.dart';
import 't.dart';
import '../api.dart';
import '../i18n.dart';
import 'theme.dart';
import 'my_performance_page.dart';
import 'my_trips_page.dart';
import 'allowance_page.dart';
import 'requests_page.dart';
import 'notifications_page.dart';
import 'settings_page.dart';

double _n(Map? m, String k) => (m?[k] as num?)?.toDouble() ?? 0;
String _l(double v) => v.toStringAsFixed(v >= 100 ? 0 : 1);
String _km(double v) => NumberFormat('#,##0').format(v);

/// Status of a statement: (title, colour, icon).
(String, Color, IconData) statementStatus(Map r) => switch ('${r['status']}') {
      'Owes' => ('You owe Tarahum', Brand.warn, Icons.payments_outlined),
      'Review' => ('Needs an explanation', Brand.bad, Icons.help_outline),
      'NotStarted' => ('Starts with your next odometer photo', Brand.ink2, Icons.schedule),
      _ => ('All settled', Brand.ok, Icons.check_circle_outline),
    };

/// Work vs personal km in one bar, with the numbers under it.
class KmBar extends StatelessWidget {
  final double work, personal;
  const KmBar({super.key, required this.work, required this.personal});
  @override
  Widget build(BuildContext context) {
    final t = work + personal;
    return Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      ClipRRect(
        borderRadius: BorderRadius.circular(99),
        child: SizedBox(height: 12, child: Row(children: [
          if (t <= 0) const Expanded(child: ColoredBox(color: Color(0xFFE2E8F0))),
          if (work > 0) Expanded(flex: (work * 10).round().clamp(1, 1 << 30), child: const ColoredBox(color: Brand.primary)),
          if (personal > 0) Expanded(flex: (personal * 10).round().clamp(1, 1 << 30), child: const ColoredBox(color: Color(0xFFD97706))),
        ])),
      ),
      const SizedBox(height: 8),
      Row(children: [
        _dot(Brand.primary), const SizedBox(width: 6),
        Text('${tr('Work')} ${_km(work)} km', style: const TextStyle(fontWeight: FontWeight.w700)),
        const Spacer(),
        _dot(const Color(0xFFD97706)), const SizedBox(width: 6),
        Text('${tr('Personal')} ${_km(personal)} km', style: const TextStyle(fontWeight: FontWeight.w700)),
      ]),
    ]);
  }

  static Widget _dot(Color c) => Container(width: 10, height: 10, decoration: BoxDecoration(color: c, shape: BoxShape.circle));
}

/// v0.17.4 (agreed 26 Dec 2026): ONE fuel card (home and My trips), the same as the portal: how far you drove (odometer),
/// who pays for which km, the fuel for your personal km, and one plain sentence anyone can read out.
class FuelStatementCard extends StatelessWidget {
  final Map<String, dynamic> s;
  final VoidCallback? onChanged;
  const FuelStatementCard({super.key, required this.s, this.onChanged});

  static String monthName(Map s) {
    final m = s['month'] as String?;
    if (m == null) return tr('So far');
    return DateFormat('MMMM', AppLang.isAr ? 'ar' : 'en').format(DateTime.parse('$m-01'));
  }

  @override
  Widget build(BuildContext context) {
    final r = Map<String, dynamic>.from(s['result'] as Map);
    final started = r['started'] == true;
    final owes = _n(r, 'owedLitres') > 0.5, review = r['needsReview'] == true;
    final brought = _n(s, 'broughtLitres');
    final (title, color, icon) = review ? ('Needs an explanation', Brand.bad, Icons.help_outline)
        : owes ? ('You owe Tarahum', Brand.warn, Icons.payments_outlined)
        : (started || brought != 0) ? ('All settled', Brand.ok, Icons.check_circle_outline)
        : ('Not started', Brand.ink2, Icons.schedule);
    Widget head(String t) => Padding(padding: const EdgeInsets.only(top: 14, bottom: 6),
        child: Text(t, style: const TextStyle(color: Brand.ink2, fontSize: 12.5, fontWeight: FontWeight.w700)));
    Widget line(String a, String b, {bool bold = false, Color? c}) => Padding(
      padding: const EdgeInsets.symmetric(vertical: 2),
      child: Row(children: [
        Expanded(child: Text(a, style: TextStyle(color: c ?? (bold ? null : Brand.ink2), fontWeight: bold ? FontWeight.w800 : FontWeight.w400, fontSize: 13.5))),
        Text(b, style: TextStyle(fontWeight: bold ? FontWeight.w800 : FontWeight.w600, color: c, fontSize: 13.5)),
      ]),
    );
    Widget box(String label, double km, String who, Color c) => Expanded(child: Container(
      padding: const EdgeInsets.all(10),
      decoration: BoxDecoration(color: c.withOpacity(.08), borderRadius: BorderRadius.circular(12)),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text(label, style: TextStyle(color: c, fontWeight: FontWeight.w700, fontSize: 12.5)),
        Text('${_km(km)} km', style: TextStyle(color: c, fontWeight: FontWeight.w800, fontSize: 18)),
        Text(who, style: TextStyle(color: c, fontSize: 11.5)),
      ]),
    ));
    final sentence = '${(AppLang.isAr ? s['sentenceAr'] : s['sentenceEn']) ?? s['sentenceEn'] ?? ''}';
    return Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
      Row(children: [
        const Icon(Icons.local_gas_station_outlined, color: Brand.primary),
        const SizedBox(width: 8),
        Expanded(child: Text('${tr('My fuel')} · ${monthName(s)}', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16))),
        IconButton(visualDensity: VisualDensity.compact, tooltip: tr('Help'), icon: const Icon(Icons.help_outline, color: Brand.ink2),
            onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const HelpPage()))),
      ]),
      const SizedBox(height: 8),
      Container(
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(color: color.withOpacity(.10), borderRadius: BorderRadius.circular(14)),
        child: Row(children: [
          Icon(icon, color: color, size: 26), const SizedBox(width: 10),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(title, style: TextStyle(color: color, fontWeight: FontWeight.w700, fontSize: 13)),
            Text(review ? '${_l(_n(r, 'unexplainedLitres'))} L ${tr('bought that the km cannot explain')}'
                : owes ? '${_l(_n(r, 'owedLitres'))} L · ${aed(r['owedAed'])} AED'
                : _n(r, 'creditLitres') > 0.5 ? '+${_l(_n(r, 'creditLitres'))} L ${tr('of your own fuel')}' : (started ? '✓' : tr('Take an odometer photo to start')),
                style: TextStyle(color: color, fontWeight: FontWeight.w800, fontSize: 19)),
          ])),
        ]),
      ),
      if (started) ...[
        head('1 · ${tr('How far you drove (odometer)')}'),
        line('${_km(_n(s, 'startOdometerKm'))} → ${_km(_n(s, 'latestOdometerKm'))}', '${_km(_n(r, 'drivenKm'))} km', bold: true),
        const SizedBox(height: 6),
        KmBar(work: _n(r, 'workKm'), personal: _n(r, 'personalKm')),
        head('2 · ${tr('Who pays for which km')}'),
        Row(children: [
          box(tr('Tarahum work'), _n(r, 'workKm'), tr('Tarahum pays'), Brand.primary),
          const SizedBox(width: 8),
          box(tr('Personal'), _n(r, 'personalKm'), tr('You pay'), const Color(0xFFD97706)),
        ]),
        if (((s['workPending'] as num?) ?? 0) > 0)
          Padding(padding: const EdgeInsets.only(top: 4), child: Text('⏳ ${s['workPending']} ${tr('work trip(s) still being calculated')}', style: const TextStyle(color: Brand.ink2, fontSize: 12))),
      ],
      head('${started ? '3 · ' : ''}${tr('Fuel for your personal km')}'),
      if (started) line('${_km(_n(r, 'personalKm'))} km × ${_l(_n(r, 'lPer100Km'))} L/100 km', '${_l(_n(r, 'personalLitres'))} L'),
      line(tr('Brought from last month'), '${brought < 0 ? '− ' : ''}${_l(brought.abs())} L'),
      line('− ${tr('Your own fuel bills')}', '${_l(_n(r, 'ownLitres'))} L'),
      line('− ${tr('Already paid back')}', '${_l(_n(r, 'settledLitres'))} L'),
      const Divider(height: 14),
      line(owes ? tr('You owe') : tr('Balance'), owes ? '${_l(_n(r, 'owedLitres'))} L · ${aed(r['owedAed'])} AED' : (_n(r, 'creditLitres') > 0.5 ? '+${_l(_n(r, 'creditLitres'))} L' : '0 L'),
          bold: true, c: owes ? Brand.warn : Brand.ok),
      if (started)
        Text('${r['rateSource']}' == 'provisional' ? tr('The fuel rate is temporary (maker\'s figure) until there are 2 full-tank bills.') : tr('The fuel rate is measured from your full-tank bills.'),
            style: const TextStyle(color: Brand.ink2, fontSize: 11.5)),
      if (sentence.isNotEmpty)
        Container(
          margin: const EdgeInsets.only(top: 12),
          padding: const EdgeInsets.all(12),
          decoration: BoxDecoration(color: Brand.soft, borderRadius: BorderRadius.circular(12)),
          child: Text('💬 $sentence', style: const TextStyle(fontSize: 13.5, height: 1.45)),
        ),
      const SizedBox(height: 8),
      Text('🧾 ${tr('Bought on the Tarahum card this month')}: ${_l(_n(r, 'cardLitres'))} L · ${aed(s['cardAed'])} AED',
          style: const TextStyle(color: Brand.ink2, fontSize: 12)),
    ]));
  }
}

/// The statement step by step, in plain words.
class FuelStatementPage extends StatefulWidget {
  final Map<String, dynamic>? initial;
  const FuelStatementPage({super.key, this.initial});
  @override
  State<FuelStatementPage> createState() => _FuelStatementPageState();
}

class _FuelStatementPageState extends State<FuelStatementPage> {
  Map<String, dynamic>? _s;
  @override
  void initState() {
    super.initState();
    _s = widget.initial;
    _load();
  }

  Future<void> _load() async {
    try {
      final s = await Api.get('/api/fuel/statement');
      if (mounted && s is Map) setState(() => _s = Map<String, dynamic>.from(s));
    } catch (_) {}
  }

  @override
  Widget build(BuildContext context) {
    final s = _s;
    return Scaffold(
      appBar: AppBar(title: const BrandTitle('My fuel'), actions: [
        IconButton(icon: const Icon(Icons.help_outline), tooltip: tr('Help'),
            onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const HelpPage()))),
      ]),
      body: s == null
          ? const Center(child: CircularProgressIndicator())
          : RefreshIndicator(onRefresh: _load, child: ListView(padding: const EdgeInsets.all(16), children: [FuelStatementCard(s: s)])),   // v0.17.4: one card
    );
  }
}

/// The steps of a statement (used on the statement page and in the top-up request).
class StatementSteps {
  static List<Widget> build(Map s, {bool compact = false}) {
    final r = Map<String, dynamic>.from(s['result'] as Map);
    final (title, color, icon) = statementStatus(r);
    if (r['started'] != true) {
      return [Panel(child: Row(children: [
        Icon(icon, color: color), const SizedBox(width: 10),
        const Expanded(child: Text('Your statement starts with your next odometer photo: start a trip or scan a fuel bill.', style: TextStyle(color: Brand.ink2))),
      ]))];
    }
    final rate = _n(r, 'lPer100Km');
    final provisional = '${r['rateSource']}' == 'provisional';
    Widget step(int n, String head, List<Widget> body) => Padding(
      padding: const EdgeInsets.only(bottom: 10),
      child: Panel(child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
        CircleAvatar(radius: 13, backgroundColor: Brand.soft, child: Text('$n', style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 13, color: Brand.primary))),
        const SizedBox(width: 10),
        Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text(head, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15)), const SizedBox(height: 6), ...body,
        ])),
      ])),
    );
    Widget line(String a, String b, {bool bold = false, Color? c}) => Padding(
      padding: const EdgeInsets.symmetric(vertical: 2),
      child: Row(children: [
        Expanded(child: Text(a, style: TextStyle(color: c ?? Brand.ink2, fontWeight: bold ? FontWeight.w800 : FontWeight.w400))),
        Text(b, style: TextStyle(fontWeight: bold ? FontWeight.w800 : FontWeight.w600, color: c)),
      ]),
    );
    return [
      Container(
        padding: const EdgeInsets.all(14),
        decoration: BoxDecoration(color: color.withOpacity(.08), borderRadius: BorderRadius.circular(16), border: Border.all(color: color.withOpacity(.3))),
        child: Row(children: [
          Icon(icon, color: color, size: 28), const SizedBox(width: 10),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text(title, style: TextStyle(color: color, fontWeight: FontWeight.w800, fontSize: 18)),
            if ('${r['status']}' == 'Owes')
              Text('${_l(_n(r, 'owedLitres'))} L · ${aed(r['owedAed'])} AED', style: TextStyle(color: color, fontWeight: FontWeight.w700)),
          ])),
        ]),
      ),
      const SizedBox(height: 12),
      step(1, tr('You drove'), [
        line(tr('Odometer'), '${_km(_n(s, 'startOdometerKm'))} → ${_km(_n(s, 'latestOdometerKm'))}'),
        line(tr('Total'), '${_km(_n(r, 'drivenKm'))} km', bold: true),
        const SizedBox(height: 6),
        KmBar(work: _n(r, 'workKm'), personal: _n(r, 'personalKm')),
        const SizedBox(height: 6),
        Text('Work = trips you recorded as work. Everything else on the odometer is personal.', style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
      ]),
      step(2, tr('Fuel for your personal km'), [
        line('${_km(_n(r, 'personalKm'))} km × ${_l(rate)} L/100 km', '${_l(_n(r, 'personalLitres'))} L', bold: true),
        if (provisional) Text('Your car figure is provisional until there are enough bills with odometer readings.', style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
      ]),
      step(3, tr('What you already covered'), [
        line(tr('Your own fuel bills'), '− ${_l(_n(r, 'ownLitres'))} L'),
        line(tr('Paid back (taken off top-ups)'), '− ${_l(_n(r, 'settledLitres'))} L'),
      ]),
      step(4, tr('Result'), [
        if ('${r['status']}' == 'Owes' || _n(r, 'owedLitres') > 0.5) ...[
          line(tr('You owe Tarahum'), '${_l(_n(r, 'owedLitres'))} L', bold: true, c: Brand.warn),
          line('× ${aed(r['pricePerLitre'])} AED/L', '${aed(r['owedAed'])} AED', bold: true, c: Brand.warn),
          const SizedBox(height: 4),
          Text('It is taken off your next top-up, or fill with your own fuel and upload the bill as paid from your own pocket.', style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
        ] else ...[
          line(tr('All settled'), '✓', bold: true, c: Brand.ok),
          if (_n(r, 'creditLitres') > 0.5) line(tr('Your own fuel not used yet'), '${_l(_n(r, 'creditLitres'))} L'),
        ],
      ]),
      if (r['needsReview'] == true)
        step(5, tr('Check: fuel bought vs km'), [
          line(tr('Fuel the km cannot explain'), '${_l(_n(r, 'unexplainedLitres'))} L', bold: true, c: Brand.bad),
          Text('More fuel was bought than your km and one full tank can explain. Your next top-up needs an explanation; you can attach evidence.',
              style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
        ]),
    ];
  }
}

// ====================================================================== Help
class HelpPage extends StatefulWidget {
  const HelpPage({super.key});
  @override
  State<HelpPage> createState() => _HelpPageState();
}

class _HelpPageState extends State<HelpPage> {
  List<dynamic>? _faq;
  String? _error;
  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final f = await Api.get('/api/help/faq?lang=${AppLang.isAr ? 'ar' : 'en'}');
      if (mounted) setState(() { _faq = f as List; _error = null; });
    } catch (e) {
      if (mounted) setState(() => _error = e.toString());
    }
  }

  @override
  Widget build(BuildContext context) {
    final topics = <String, List<Map>>{};
    for (final f in _faq ?? const []) {
      topics.putIfAbsent('${f['topic']}', () => []).add(Map.from(f as Map));
    }
    const quick = ['Explain my fuel statement', 'How do I pay back?', 'I forgot to record a work trip', 'Why does my top-up need an explanation?'];
    return Scaffold(
      appBar: AppBar(title: const BrandTitle('Help')),
      body: ListView(padding: const EdgeInsets.all(16), children: [
        Panel(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          const Row(children: [
            TarahumAiChip(), SizedBox(width: 8),
            Expanded(child: Text('Ask Tarahum AI', style: TextStyle(fontWeight: FontWeight.w800, fontSize: 16))),
          ]),
          const SizedBox(height: 6),
          const Text('Ask anything about trips, fuel bills, top-ups or your statement. It answers with your own figures.', style: TextStyle(color: Brand.ink2)),
          const SizedBox(height: 10),
          Wrap(spacing: 8, runSpacing: 8, children: [
            for (final q in quick)
              ActionChip(label: Text(q), onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => AskAiPage(first: tr(q))))),
          ]),
          const SizedBox(height: 10),
          FilledButton.icon(
            onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const AskAiPage())),
            icon: const Icon(Icons.chat_bubble_outline), label: const Text('Type my own question'),
            style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(48)),
          ),
        ])),
        const SizedBox(height: 16),
        const Text('Frequently asked questions', style: TextStyle(fontWeight: FontWeight.w800, fontSize: 16)),
        const SizedBox(height: 8),
        if (_error != null) Text(_error!, style: const TextStyle(color: Brand.bad)),
        if (_faq == null && _error == null) const Center(child: Padding(padding: EdgeInsets.all(20), child: CircularProgressIndicator())),
        for (final t in topics.entries) ...[
          Padding(padding: const EdgeInsets.fromLTRB(4, 10, 4, 4),
              child: Text(t.key.toUpperCase(), style: const TextStyle(color: Brand.ink2, fontWeight: FontWeight.w700, fontSize: 12, letterSpacing: .5))),
          Panel(padding: EdgeInsets.zero, child: Column(children: [
            for (final f in t.value)
              ExpansionTile(
                shape: const Border(), collapsedShape: const Border(),
                title: Text('${f['question']}', style: const TextStyle(fontWeight: FontWeight.w700)),
                childrenPadding: const EdgeInsets.fromLTRB(16, 0, 16, 14),
                expandedCrossAxisAlignment: CrossAxisAlignment.start,
                children: [Text('${f['answer']}', style: const TextStyle(height: 1.4))],
              ),
          ])),
        ],
        const SizedBox(height: 20),
      ]),
    );
  }
}

/// A short chat with Tarahum AI about the app and the staff member's own figures.
class AskAiPage extends StatefulWidget {
  final String? first;
  const AskAiPage({super.key, this.first});
  @override
  State<AskAiPage> createState() => _AskAiPageState();
}

class _AskAiPageState extends State<AskAiPage> {
  // v0.16: Tarahum AI chat for everyone (like a normal AI; knows the app, Tarahum and the person's own figures)
  final _msgs = <(bool me, String text, List<String> screens)>[];
  List<String> _follow = [];
  final _box = TextEditingController();
  final _scroll = ScrollController();
  bool _busy = false;

  List<String> _starters = const [];

  @override
  void initState() {
    super.initState();
    if (widget.first != null) WidgetsBinding.instance.addPostFrameCallback((_) => _ask(widget.first!));
    // v0.16.2: first questions made for this person (role, weakest part of the score)
    Api.get('/api/assistant/starters?lang=${AppLang.isAr ? 'ar' : 'en'}').then((r) {
      if (mounted) setState(() => _starters = ((r as List?) ?? const []).map((e) => '$e').toList());
    }).catchError((_) {});
  }

  static const _screens = <String, (String, IconData)>{
    'my-performance': ('My performance', Icons.emoji_events_outlined), 'leaderboard': ('Top of the month', Icons.leaderboard_outlined),
    'trips': ('My trips', Icons.route_outlined), 'allowance': ('Vehicle allowance', Icons.payments_outlined), 'topups': ('Top-up requests', Icons.local_gas_station_outlined),
    'statement': ('My fuel statement', Icons.account_balance_wallet_outlined), 'help': ('Help', Icons.help_outline),
    'notifications': ('Notifications', Icons.notifications_outlined), 'settings': ('Settings', Icons.settings_outlined),
  };
  Widget? _page(String k) => switch (k) {
        'my-performance' => const MyPerformancePage(), 'leaderboard' => const MyPerformancePage(top: true), 'trips' => const MyTripsPage(),
        'allowance' => const AllowancePage(), 'topups' => const RequestsPage(), 'statement' => const FuelStatementPage(), 'help' => const HelpPage(),
        'notifications' => const NotificationsPage(), 'settings' => const SettingsPage(), _ => null,
      };

  Future<void> _ask(String q) async {
    q = q.trim();
    if (q.isEmpty || _busy) return;
    final history = [for (final m in _msgs) {'role': m.$1 ? 'me' : 'ai', 'text': m.$2}];
    setState(() { _msgs.add((true, q, const <String>[])); _busy = true; _follow = []; _box.clear(); });
    _down();
    try {
      final r = await Api.post('/api/assistant/chat', {'question': q, 'history': history, 'lang': AppLang.isAr ? 'ar' : 'en'});
      if (!mounted) return;
      setState(() {
        _msgs.add((false, '${r['answer']}'.replaceAll('**', ''), ((r['screens'] as List?) ?? const []).map((e) => '$e').where(_screens.containsKey).toList()));
        _follow = ((r['followUps'] as List?) ?? const []).map((e) => '$e').toList();
      });
    } catch (e) {
      if (mounted) setState(() => _msgs.add((false, '${tr('Tarahum AI could not answer right now.')} $e', const <String>[])));
    } finally {
      if (mounted) setState(() => _busy = false);
      _down();
    }
  }

  void _down() => WidgetsBinding.instance.addPostFrameCallback((_) {
        if (_scroll.hasClients) _scroll.animateTo(_scroll.position.maxScrollExtent + 200, duration: const Duration(milliseconds: 250), curve: Curves.easeOut);
      });

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: const BrandTitle('Tarahum AI'), actions: [
        IconButton(tooltip: tr('New chat'), icon: const Icon(Icons.refresh), onPressed: () => setState(() { _msgs.clear(); _follow = []; })),
      ]),
      body: Column(children: [
        Expanded(child: ListView(controller: _scroll, padding: const EdgeInsets.all(16), children: [
          if (_msgs.isEmpty) ...[
            const Panel(child: Text('Ask anything – about your work, your performance, the app or Tarahum. Tarahum AI explains and shows you the right screen; your manager decides on requests.',
                style: TextStyle(color: Brand.ink2))),
            const SizedBox(height: 10),
            Wrap(spacing: 8, runSpacing: 8, children: [
              for (final q in _starters) ActionChip(label: Text(q), onPressed: () => _ask(q)),
            ]),
          ],
          for (final m in _msgs)
            Align(
              alignment: m.$1 ? AlignmentDirectional.centerEnd : AlignmentDirectional.centerStart,
              child: Container(
                margin: const EdgeInsets.only(bottom: 10),
                padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 10),
                constraints: BoxConstraints(maxWidth: MediaQuery.of(context).size.width * .82),
                decoration: BoxDecoration(
                  color: m.$1 ? Brand.primary : Colors.white,
                  borderRadius: BorderRadius.circular(16),
                  border: m.$1 ? null : Border.all(color: Brand.line),
                ),
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, mainAxisSize: MainAxisSize.min, children: [
                  SelectableText(m.$2, style: TextStyle(color: m.$1 ? Colors.white : Brand.ink, height: 1.4)),
                  if (m.$3.isNotEmpty) Padding(
                    padding: const EdgeInsets.only(top: 8),
                    child: Wrap(spacing: 6, runSpacing: 6, children: [
                      for (final k in m.$3)
                        ActionChip(
                          avatar: Icon(_screens[k]!.$2, size: 16, color: Brand.ok),
                          label: Text('${tr(_screens[k]!.$1)} →'),
                          onPressed: () { final p = _page(k); if (p != null) Navigator.push(context, MaterialPageRoute(builder: (_) => p)); },
                        ),
                    ]),
                  ),
                ]),
              ),
            ),
          if (_busy) const Row(children: [
            SizedBox(width: 16, height: 16, child: CircularProgressIndicator(strokeWidth: 2)), SizedBox(width: 8),
            Text('Tarahum AI is thinking…', style: TextStyle(color: Brand.ink2)),
          ]),
          if (_follow.isNotEmpty) Wrap(spacing: 8, runSpacing: 8, children: [for (final f in _follow) ActionChip(label: Text(f), onPressed: () => _ask(f))]),
        ])),
        SafeArea(top: false, child: Padding(
          padding: const EdgeInsets.fromLTRB(12, 6, 12, 10),
          child: Row(children: [
            Expanded(child: TextField(controller: _box, minLines: 1, maxLines: 4, textInputAction: TextInputAction.send, onSubmitted: _ask,
                decoration: InputDecoration(hintText: tr('Type your question')))),
            const SizedBox(width: 8),
            IconButton.filled(onPressed: _busy ? null : () => _ask(_box.text), icon: const Icon(Icons.send)),
          ]),
        )),
      ]),
    );
  }
}
