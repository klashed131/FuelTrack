// Saved places (v0.11): name a place you keep going to (asked once), and an optional private home location.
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

/// Shown on Home when the person started or ended 3+ trips at the same unnamed spot: "Name this place?".
class PlaceSuggestCard extends StatefulWidget {
  const PlaceSuggestCard({super.key});
  @override
  State<PlaceSuggestCard> createState() => _PlaceSuggestCardState();
}

class _PlaceSuggestCardState extends State<PlaceSuggestCard> {
  static bool _askedThisSession = false;
  Map<String, dynamic>? _s;
  final _name = TextEditingController();
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    if (!_askedThisSession) _load();
  }

  Future<void> _load() async {
    try {
      final r = await Api.get('/api/places/suggest');
      if (r is List && r.isNotEmpty && mounted) setState(() => _s = Map<String, dynamic>.from(r.first as Map));
    } catch (_) {}
  }

  Future<void> _save() async {
    if (_name.text.trim().isEmpty) return;
    setState(() => _busy = true);
    try {
      await Api.post('/api/places', {'name': _name.text.trim(), 'lat': _s!['lat'], 'lng': _s!['lng']});
      _askedThisSession = true;
      if (mounted) { snack(context, 'Saved'); setState(() => _s = null); }
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _skip() async {
    _askedThisSession = true;
    final key = _s?['key'];
    setState(() => _s = null);
    try { await Api.post('/api/places/suggest/skip', {'key': key}); } catch (_) {}
  }

  @override
  Widget build(BuildContext context) {
    final s = _s;
    if (s == null) return const SizedBox.shrink();
    return Padding(
      padding: const EdgeInsets.only(bottom: 14),
      child: Panel(
        padding: const EdgeInsets.all(16),
        child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          Row(children: [
            const Icon(Icons.place_outlined, color: Brand.primary),
            const SizedBox(width: 8),
            Expanded(child: Text('${tr('You often stop at the same place')} (${s['visits']}×)', style: const TextStyle(fontWeight: FontWeight.w700))),
          ]),
          const SizedBox(height: 4),
          const Text('Give it a name once and it shows on your trips and reports.', style: TextStyle(color: Brand.ink2, fontSize: 13)),
          const SizedBox(height: 10),
          TextField(controller: _name, maxLength: 60, textCapitalization: TextCapitalization.words,
              decoration: InputDecoration(suffixIcon: MicButton(controller: _name), labelText: tr('Place name'), hintText: tr('e.g. Dubai Radio'))),
          Row(children: [
            TextButton(onPressed: _busy ? null : _skip, child: const Text('Not now')),
            const Spacer(),
            FilledButton(onPressed: _busy ? null : _save, child: const Text('Save')),
          ]),
        ]),
      ),
    );
  }
}

/// Settings: optional home location (private; only used to recognise trips from / to home).
class HomeLocationTile extends StatefulWidget {
  const HomeLocationTile({super.key});
  @override
  State<HomeLocationTile> createState() => _HomeLocationTileState();
}

class _HomeLocationTileState extends State<HomeLocationTile> {
  bool? _saved;
  bool _busy = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final r = await Api.get('/api/me/home');
      final saved = r['saved'] == true;
      await LocalDb.put('home_location', saved ? {'lat': r['lat'], 'lng': r['lng']} : null);
      if (mounted) setState(() => _saved = saved);
    } catch (_) {
      final h = await LocalDb.get('home_location');
      if (mounted) setState(() => _saved = h is Map);
    }
  }

  Future<void> _setHere() async {
    final ok = await showDialog<bool>(context: context, builder: (c) => AlertDialog(
      title: const Text('Save this place as your home?'),
      content: const Text('Do this only when you are at home. It is private: it only tells Tarahum Logistics when a trip starts or ends at home, so you are not asked every time.'),
      actions: [TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('I am at home: save'))],
    ));
    if (ok != true) return;
    setState(() => _busy = true);
    try {
      final perm = await TripService.ensurePermission();
      if (perm != null) throw perm;
      final p = await Geolocator.getCurrentPosition(locationSettings: const LocationSettings(accuracy: LocationAccuracy.high))
          .timeout(const Duration(seconds: 20));
      await Api.put('/api/me/home', {'lat': p.latitude, 'lng': p.longitude});
      await LocalDb.put('home_location', {'lat': p.latitude, 'lng': p.longitude});
      if (mounted) { setState(() => _saved = true); snack(context, 'Home saved'); }
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _remove() async {
    setState(() => _busy = true);
    try {
      await Api.delete('/api/me/home');
      await LocalDb.put('home_location', null);
      if (mounted) setState(() => _saved = false);
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Panel(
      padding: const EdgeInsets.all(16),
      child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
        const Row(children: [
          Icon(Icons.home_outlined, color: Brand.primary), SizedBox(width: 8),
          Expanded(child: Text('Home location (optional)', style: TextStyle(fontWeight: FontWeight.w700, fontSize: 16))),
        ]),
        const SizedBox(height: 4),
        Text(_saved == true
            ? 'Saved. Trips that start or end at home are recognised automatically.'
            : 'Save it once so trips from or to home are recognised automatically. Private: only used for that.',
            style: const TextStyle(color: Brand.ink2, fontSize: 13)),
        const SizedBox(height: 10),
        Wrap(spacing: 8, children: [
          OutlinedButton.icon(onPressed: _busy || _saved == null ? null : _setHere, icon: const Icon(Icons.my_location),
              label: Text(_saved == true ? 'Update: I am at home now' : 'I am at home now: save')),
          if (_saved == true) TextButton(onPressed: _busy ? null : _remove, child: const Text('Remove')),
        ]),
      ]),
    );
  }
}
