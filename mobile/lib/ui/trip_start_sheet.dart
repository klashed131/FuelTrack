// Asked once when a trip starts: Tarahum work or personal, the purpose, where to, and whether it starts from home.
// (c) 2026 Faraz Moula. All rights reserved.
import 'package:flutter/material.dart' hide Text;
import '../db.dart';
import '../i18n.dart';
import '../trip_service.dart';
import 't.dart';
import 'theme.dart';

const tripPurposes = ['Client meeting', 'Delivery / pickup', 'Site visit', 'Bank / government', 'Other work'];

Future<TripIntent?> askTripIntent(BuildContext context) async {
  final recent = ((await LocalDb.get('recent_destinations')) as List?)?.cast<String>() ?? <String>[];
  if (!context.mounted) return null;
  final r = await showModalBottomSheet<TripIntent>(
    context: context,
    isScrollControlled: true,
    useSafeArea: true,
    showDragHandle: true,
    builder: (_) => _TripStartSheet(recent: recent),
  );
  if (r != null && !r.personal && (r.destination ?? '').trim().isNotEmpty) {
    final d = r.destination!.trim();
    final list = [d, ...recent.where((x) => x.toLowerCase() != d.toLowerCase())].take(6).toList();
    await LocalDb.put('recent_destinations', list);
  }
  return r;
}

class _TripStartSheet extends StatefulWidget {
  final List<String> recent;
  const _TripStartSheet({required this.recent});
  @override
  State<_TripStartSheet> createState() => _TripStartSheetState();
}

class _TripStartSheetState extends State<_TripStartSheet> {
  bool? _personal;
  String? _purpose;
  bool _fromHome = false;
  final _other = TextEditingController();
  final _where = TextEditingController();

  String? get _purposeText => _purpose == 'Other work' && _other.text.trim().isNotEmpty ? 'Other work: ${_other.text.trim()}' : _purpose;
  bool get _ready => _personal == true || (_personal == false && _purpose != null && (_purpose != 'Other work' || _other.text.trim().isNotEmpty));

  Widget _kind(bool personal, IconData icon, String title, String sub) {
    final sel = _personal == personal;
    final c = personal ? Brand.warn : Brand.primary;
    return Expanded(
      child: InkWell(
        borderRadius: BorderRadius.circular(18),
        onTap: () => setState(() => _personal = personal),
        child: AnimatedContainer(
          duration: const Duration(milliseconds: 150),
          padding: const EdgeInsets.symmetric(vertical: 18, horizontal: 12),
          decoration: BoxDecoration(
            color: sel ? c.withOpacity(.10) : Colors.white,
            borderRadius: BorderRadius.circular(18),
            border: Border.all(color: sel ? c : Brand.line, width: sel ? 2 : 1),
          ),
          child: Column(children: [
            Icon(icon, size: 32, color: sel ? c : Brand.ink2),
            const SizedBox(height: 8),
            Text(title, textAlign: TextAlign.center, style: TextStyle(fontWeight: FontWeight.w800, fontSize: 16, color: sel ? c : Brand.ink)),
            const SizedBox(height: 2),
            Text(sub, textAlign: TextAlign.center, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
          ]),
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: EdgeInsets.only(bottom: MediaQuery.of(context).viewInsets.bottom),
      child: SingleChildScrollView(
        padding: const EdgeInsets.fromLTRB(18, 0, 18, 18),
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          const Text('New trip', style: TextStyle(fontSize: 22, fontWeight: FontWeight.w800)),
          const SizedBox(height: 4),
          const Text('Is this trip for Tarahum work?', style: TextStyle(color: Brand.ink2)),
          const SizedBox(height: 14),
          Row(children: [
            _kind(false, Icons.business_center_outlined, 'Tarahum work', 'Fuel is covered by Tarahum'),
            const SizedBox(width: 12),
            _kind(true, Icons.person_outline, 'Personal', 'Not charged to Tarahum'),
          ]),
          if (_personal == false) ...[
            const SizedBox(height: 18),
            const Text('Purpose', style: TextStyle(fontWeight: FontWeight.w700)),
            const SizedBox(height: 8),
            Wrap(spacing: 8, runSpacing: 8, children: [
              for (final p in tripPurposes) ChoiceChip(label: Text(p), selected: _purpose == p, onSelected: (sel) => setState(() => _purpose = sel ? p : null)),
            ]),
            if (_purpose == 'Other work') ...[
              const SizedBox(height: 10),
              TextField(controller: _other, autofocus: true, maxLength: 150, onChanged: (_) => setState(() {}),
                  decoration: InputDecoration(labelText: tr('What is the trip for?'), hintText: tr('e.g. Donation delivery to a family in Al Quoz'))),
            ],
            const SizedBox(height: 14),
            TextField(controller: _where, maxLength: 120, textCapitalization: TextCapitalization.sentences,
                decoration: InputDecoration(labelText: tr('Where are you going? (optional)'), hintText: tr('e.g. Dubai Radio, Umm Hurair'),
                    prefixIcon: const Icon(Icons.place_outlined))),
            if (widget.recent.isNotEmpty)
              Wrap(spacing: 8, runSpacing: 6, children: [
                for (final r in widget.recent)
                  ActionChip(avatar: const Icon(Icons.history, size: 16), label: Text(r, maxLines: 1, overflow: TextOverflow.ellipsis),
                      onPressed: () => setState(() => _where.text = r)),
              ]),
            const SizedBox(height: 8),
            SwitchListTile(
              contentPadding: EdgeInsets.zero,
              value: _fromHome,
              onChanged: (v) => setState(() => _fromHome = v),
              title: const Text('Starting from home'),
              subtitle: const Text('Going straight to the work place without passing Tarahum first'),
            ),
          ],
          const SizedBox(height: 16),
          FilledButton.icon(
            onPressed: _ready
                ? () => Navigator.pop(context, TripIntent(
                      personal: _personal!, purpose: _personal! ? 'Personal' : _purposeText,
                      destination: _personal! || _where.text.trim().isEmpty ? null : _where.text.trim(), fromHome: !_personal! && _fromHome))
                : null,
            icon: const Icon(Icons.speed),
            label: const Text('Continue: scan odometer', style: TextStyle(fontSize: 17)),
            style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
          ),
        ]),
      ),
    );
  }
}
