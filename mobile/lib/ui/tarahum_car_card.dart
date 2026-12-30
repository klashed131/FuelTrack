// v0.15 (agreed with Faraz Moula, 24 Dec 2026): Tarahum cars on the home screen - take and return with an odometer photo.
// The taker's photo is enough (it ends the last person's period; the main user is told). Home <-> office counts as personal.
// (c) 2026 Faraz Moula. All rights reserved.
import 'package:flutter/material.dart' hide Text;
import 'package:intl/intl.dart';
import '../api.dart';
import '../fleet_service.dart';
import '../i18n.dart';
import 'odometer_capture.dart';
import 't.dart';
import 'theme.dart';

class TarahumCarCard extends StatefulWidget {
  final VoidCallback? onChanged;
  const TarahumCarCard({super.key, this.onChanged});
  @override
  State<TarahumCarCard> createState() => _TarahumCarCardState();
}

class _TarahumCarCardState extends State<TarahumCarCard> {
  List<Map<String, dynamic>> _cars = [];
  bool _busy = false, _showAll = false;

  @override
  void initState() { super.initState(); _load(); }

  Future<void> _load() async {
    try {
      final r = await Api.get('/api/tarahum-cars');
      if (mounted && r is List) setState(() => _cars = r.map((e) => Map<String, dynamic>.from(e as Map)).toList());
    } catch (_) {}
  }

  Future<void> _act(Map<String, dynamic> c, bool take) async {
    final cap = await captureOdometer(context, title: take ? 'Take car: odometer' : 'Return car: odometer', vehicle: c,
        lastKm: (c['lastKm'] as num?)?.toDouble());
    if (cap == null || !mounted) return;
    setState(() => _busy = true);
    try {
      final here = FleetService.I.last;
      final r = await Api.multipart('/api/tarahum-cars/${c['id']}/${take ? 'take' : 'return'}', {
        'km': cap.confirmed.toString(), if (here != null) 'lat': '${here.latitude}', if (here != null) 'lng': '${here.longitude}',
      }, cap.photoPath, field: 'photo');
      if (mounted) snack(context, tr('${(r as Map?)?['message'] ?? 'Saved'}'));
      await _load();
      await FleetService.I.refresh();   // work-hours location while the car is held
      widget.onChanged?.call();
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    if (_cars.isEmpty) return const SizedBox.shrink();
    final mine = _cars.where((c) => c['mine'] == true).toList();
    final others = _cars.where((c) => c['mine'] != true).toList();
    final f = NumberFormat('#,##0');
    String since(Map c) {
      final t = DateTime.tryParse('${c['takenUtc'] ?? ''}');
      return t == null ? '' : DateFormat('d MMM, HH:mm').format(t.toLocal());
    }
    Widget row(Map<String, dynamic> c) {
      final held = c['holder'] != null;
      return Padding(
        padding: const EdgeInsets.only(top: 10),
        child: Row(children: [
          const Icon(Icons.directions_car_filled_outlined, color: Brand.primary), const SizedBox(width: 10),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('${c['plate']} · ${c['make']} ${c['model']}', style: const TextStyle(fontWeight: FontWeight.w700)),
            Text(held ? '${tr('With')} ${c['holder']} · ${tr('since')} ${since(c)}' : c['ownership'] == 'TarahumAssigned' ? '${tr('Main user')}: ${c['mainUser'] ?? '—'}' : tr('Nobody has it'),
                style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
          ])),
          OutlinedButton(onPressed: _busy ? null : () => _act(c, true), child: const Text('Take car')),
        ]),
      );
    }
    return Padding(
      padding: const EdgeInsets.only(bottom: 14),
      child: Panel(
        padding: const EdgeInsets.all(16),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            const Icon(Icons.key_outlined, color: Brand.primary), const SizedBox(width: 8),
            const Expanded(child: Text('Tarahum cars', style: TextStyle(fontWeight: FontWeight.w800, fontSize: 16))),
            if (_busy) const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2)),
          ]),
          for (final c in mine) ...[
            const SizedBox(height: 10),
            Container(
              padding: const EdgeInsets.all(12),
              decoration: BoxDecoration(color: Brand.soft, borderRadius: BorderRadius.circular(12)),
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text('${tr('You have')} ${c['plate']} · ${c['make']} ${c['model']}', style: const TextStyle(fontWeight: FontWeight.w800)),
                Text('${tr('Since')} ${since(c)} · ${tr('from')} ${f.format(c['takenKm'] ?? 0)} km', style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
                const SizedBox(height: 4),
                const Text('Record your Tarahum trips. Other km (also home to office) are personal.', style: TextStyle(color: Brand.ink2, fontSize: 12.5)),
                const SizedBox(height: 10),
                SizedBox(width: double.infinity, child: FilledButton.icon(onPressed: _busy ? null : () => _act(c, false),
                    icon: const Icon(Icons.assignment_return_outlined), label: const Text('Return car'))),
              ]),
            ),
          ],
          if (mine.isEmpty || _showAll) ...others.map(row)
          else if (others.isNotEmpty) TextButton(onPressed: () => setState(() => _showAll = true), child: Text('${tr('Other Tarahum cars')} (${others.length})')),
          Padding(padding: const EdgeInsets.only(top: 8), child: Text(
              tr('Take car with an odometer photo when you start using a Tarahum car. The last person\'s km end at your photo.'),
              style: const TextStyle(color: Brand.ink2, fontSize: 12))),
        ]),
      ),
    );
  }
}
