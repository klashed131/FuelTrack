// Asked once when a trip starts: Tarahum work or personal, the purpose, where to, and whether it starts from home.
// v0.10.2: away from Tarahum (and not from home) the driver is asked "Going back to Tarahum?" and, if not,
// "Going to another work place?". No to both: Tarahum covers the Salik-free distance back to Tarahum, the rest is personal.
// (c) 2026 Faraz Moula. All rights reserved.
import 'package:flutter/material.dart' hide Text;
import 'package:geolocator/geolocator.dart';
import '../api.dart';
import '../db.dart';
import '../i18n.dart';
import '../trip_service.dart';
import 't.dart';
import 'theme.dart';
import 'mic_button.dart';

const tripPurposes = ['Client meeting', 'Delivery / pickup', 'Site visit', 'Bank / government', 'Other work'];

/// Distance from the phone to Tarahum (straight line and Salik-free road km). Works offline with the saved office location.
class _Away {
  final double? straightKm, roadKm;
  /// v0.11: the phone is within 200 m of the saved home.
  final bool atHome;
  const _Away(this.straightKm, this.roadKm, [this.atHome = false]);
  bool get away => (straightKm ?? 0) > 0.5;
}

Future<bool> _nearHome(Position pos) async {
  final h = await LocalDb.get('home_location');
  if (h is! Map || h['lat'] == null) return false;
  return Geolocator.distanceBetween(pos.latitude, pos.longitude, (h['lat'] as num).toDouble(), (h['lng'] as num).toDouble()) <= 200;
}

Future<_Away> _awayFromTarahum(Future<Position?>? at) async {
  final pos = at == null ? null : await at.timeout(const Duration(seconds: 8), onTimeout: () => null);
  if (pos == null) return const _Away(null, null);
  final home = await _nearHome(pos);
  try {
    final r = await Api.get('/api/route/office?lat=${pos.latitude}&lng=${pos.longitude}').timeout(const Duration(seconds: 14));
    await LocalDb.put('office_location', {'lat': r['officeLat'], 'lng': r['officeLng']});
    return _Away((r['straightKm'] as num?)?.toDouble(), (r['roadKm'] as num?)?.toDouble(), home);
  } catch (_) {
    final o = await LocalDb.get('office_location');
    if (o is Map && o['lat'] != null) {
      final m = Geolocator.distanceBetween(pos.latitude, pos.longitude, (o['lat'] as num).toDouble(), (o['lng'] as num).toDouble());
      return _Away(m / 1000, null, home);
    }
    return const _Away(null, null);
  }
}

Future<TripIntent?> askTripIntent(BuildContext context, {Future<Position?>? at}) async {
  final recent = ((await LocalDb.get('recent_destinations')) as List?)?.cast<String>() ?? <String>[];
  if (!context.mounted) return null;
  final away = _awayFromTarahum(at);
  final r = await showModalBottomSheet<TripIntent>(
    context: context,
    isScrollControlled: true,
    useSafeArea: true,
    showDragHandle: true,
    builder: (_) => _TripStartSheet(recent: recent, away: away),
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
  final Future<_Away> away;
  const _TripStartSheet({required this.recent, required this.away});
  @override
  State<_TripStartSheet> createState() => _TripStartSheetState();
}

class _TripStartSheetState extends State<_TripStartSheet> {
  bool? _personal;
  String? _purpose;
  bool _fromHome = false;
  final _other = TextEditingController();
  final _where = TextEditingController();
  _Away? _away;
  bool? _toTarahum, _toWorkPlace;

  @override
  void initState() {
    super.initState();
    widget.away.then((a) { if (mounted) setState(() { _away = a; if (a.atHome) _fromHome = true; }); });
  }

  /// Away from Tarahum and not starting from home: the two questions replace the work / personal choice.
  bool get _awayMode => _away?.away == true && !_fromHome;
  String? get _awayChoice => !_awayMode ? null
      : _toTarahum == true ? 'ToTarahum' : _toWorkPlace == true ? 'WorkPlace' : _toWorkPlace == false ? 'NotWork' : null;

  String? get _purposeText => _purpose == 'Other work' && _other.text.trim().isNotEmpty ? 'Other work: ${_other.text.trim()}' : _purpose;
  bool get _ready {
    if (_awayMode) return _toTarahum == true || _toWorkPlace == false || (_toWorkPlace == true && _purpose != null);
    return _personal == true || (_personal == false && _purpose != null);   // the "Other" description is optional
  }

  TripIntent _result() {
    if (_awayMode) {
      final c = _awayChoice!;
      return TripIntent(
        personal: false,
        purpose: c == 'ToTarahum' ? 'Back to Tarahum' : c == 'NotWork' ? 'Not work (way back to Tarahum covered)' : _purposeText,
        destination: c == 'WorkPlace' && _where.text.trim().isNotEmpty ? _where.text.trim() : null,
        awayChoice: c,
      );
    }
    return TripIntent(personal: _personal!, purpose: _personal! ? 'Personal' : _purposeText,
        destination: _personal! || _where.text.trim().isEmpty ? null : _where.text.trim(), fromHome: !_personal! && _fromHome);
  }

  Widget _yesNo(String q, bool? value, ValueChanged<bool> onChanged) => Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        Text(q, style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 16)),
        const SizedBox(height: 8),
        Row(children: [
          for (final v in [true, false]) ...[
            Expanded(child: InkWell(
              borderRadius: BorderRadius.circular(14),
              onTap: () => onChanged(v),
              child: AnimatedContainer(
                duration: const Duration(milliseconds: 150),
                padding: const EdgeInsets.symmetric(vertical: 14),
                decoration: BoxDecoration(
                  color: value == v ? Brand.primary.withOpacity(.10) : Colors.white,
                  borderRadius: BorderRadius.circular(14),
                  border: Border.all(color: value == v ? Brand.primary : Brand.line, width: value == v ? 2 : 1),
                ),
                child: Text(v ? 'Yes' : 'No', textAlign: TextAlign.center,
                    style: TextStyle(fontWeight: FontWeight.w800, fontSize: 16, color: value == v ? Brand.primary : Brand.ink)),
              ),
            )),
            if (v) const SizedBox(width: 12),
          ],
        ]),
      ]);

  Widget _purposeAndWhere() => Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        const SizedBox(height: 18),
        const Text('Purpose', style: TextStyle(fontWeight: FontWeight.w700)),
        const SizedBox(height: 8),
        Wrap(spacing: 8, runSpacing: 8, children: [
          for (final p in tripPurposes) ChoiceChip(label: Text(p), selected: _purpose == p, onSelected: (sel) => setState(() => _purpose = sel ? p : null)),
        ]),
        if (_purpose == 'Other work') ...[
          const SizedBox(height: 10),
          TextField(controller: _other, maxLength: 150,
              decoration: InputDecoration(suffixIcon: MicButton(controller: _other), labelText: tr('What is the trip for? (optional)'), hintText: tr('e.g. Donation delivery to a family in Al Quoz'))),
        ],
        const SizedBox(height: 14),
        TextField(controller: _where, maxLength: 120, textCapitalization: TextCapitalization.sentences,
            decoration: InputDecoration(suffixIcon: MicButton(controller: _where), labelText: tr('Where are you going? (optional)'), hintText: tr('e.g. Dubai Radio, Umm Hurair'),
                prefixIcon: const Icon(Icons.place_outlined))),
        if (widget.recent.isNotEmpty)
          Wrap(spacing: 8, runSpacing: 6, children: [
            for (final r in widget.recent)
              ActionChip(avatar: const Icon(Icons.history, size: 16), label: Text(r, maxLines: 1, overflow: TextOverflow.ellipsis),
                  onPressed: () => setState(() => _where.text = r)),
          ]),
      ]);

  Widget _fromHomeSwitch() => SwitchListTile(
        contentPadding: EdgeInsets.zero,
        value: _fromHome,
        onChanged: (v) => setState(() => _fromHome = v),
        title: const Text('Starting from home'),
        subtitle: const Text('Going straight to the work place without passing Tarahum first'),
      );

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
          if (_away == null)
            const Padding(padding: EdgeInsets.only(top: 6), child: LinearProgressIndicator(minHeight: 2)),
          if (_away?.away == true) ...[
            const SizedBox(height: 6),
            Text('${tr('You are about')} ${_away!.straightKm!.toStringAsFixed(1)} ${tr('km from Tarahum.')}', style: const TextStyle(color: Brand.ink2)),
            _fromHomeSwitch(),
          ],
          if (_awayMode) ...[
            const SizedBox(height: 8),
            _yesNo('Are you going back to Tarahum?', _toTarahum, (v) => setState(() { _toTarahum = v; if (v) _toWorkPlace = null; })),
            if (_toTarahum == false) ...[
              const SizedBox(height: 16),
              _yesNo('Are you going to another place for Tarahum work?', _toWorkPlace, (v) => setState(() => _toWorkPlace = v)),
            ],
            if (_toTarahum == true) ...[
              const SizedBox(height: 12),
              const Text('The whole trip is covered by Tarahum.', style: TextStyle(color: Brand.ok, fontWeight: FontWeight.w600)),
            ],
            if (_toWorkPlace == true) _purposeAndWhere(),
            if (_toWorkPlace == false) ...[
              const SizedBox(height: 12),
              Container(
                padding: const EdgeInsets.all(12),
                decoration: BoxDecoration(color: const Color(0xFFFFFBEB), borderRadius: BorderRadius.circular(12), border: Border.all(color: const Color(0xFFFDE68A))),
                child: Text(_away?.roadKm != null
                    ? '${tr('Tarahum covers the distance from here back to Tarahum')} (${_away!.roadKm!.toStringAsFixed(1)} ${tr('km, Salik-free route')}). ${tr('Anything you drive beyond that is personal.')}'
                    : '${tr('Tarahum covers the distance from here back to Tarahum (Salik-free route).')} ${tr('Anything you drive beyond that is personal.')}',
                    style: const TextStyle(color: Color(0xFF78350F))),
              ),
            ],
          ] else ...[
            const SizedBox(height: 4),
            const Text('Is this trip for Tarahum work?', style: TextStyle(color: Brand.ink2)),
            const SizedBox(height: 14),
            Row(children: [
              _kind(false, Icons.business_center_outlined, 'Tarahum work', 'Fuel is covered by Tarahum'),
              const SizedBox(width: 12),
              _kind(true, Icons.person_outline, 'Personal', 'Not charged to Tarahum'),
            ]),
            if (_personal == false) _purposeAndWhere(),
            if (_personal == false && _away != null && _away!.straightKm == null) _fromHomeSwitch(),
          ],
          const SizedBox(height: 16),
          FilledButton.icon(
            onPressed: _ready ? () => Navigator.pop(context, _result()) : null,
            icon: const Icon(Icons.speed),
            label: const Text('Continue: scan odometer', style: TextStyle(fontSize: 17)),
            style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
          ),
        ]),
      ),
    );
  }
}
