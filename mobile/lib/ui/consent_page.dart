import 'dart:io';
import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../api.dart';
import '../app_state.dart';
import '../db.dart';
import 'theme.dart';

/// One-time notice about location tracking. Must be accepted before the first trip.
/// The acceptance is recorded on the server (date and notice version) for HR / audit.
class Consent {
  static const version = '2026-12';

  static Future<bool> given() async {
    if (AppState.I.me?['locationConsentUtc'] != null) return true;
    return await LocalDb.get('consent') == version;
  }

  /// Shows the notice if needed. Returns true when the employee has accepted.
  static Future<bool> ensure(BuildContext context) async {
    if (await given()) return true;
    if (!context.mounted) return false;
    final ok = await Navigator.push<bool>(context, MaterialPageRoute(fullscreenDialog: true, builder: (_) => const ConsentPage()));
    return ok == true;
  }

  /// Sends a locally stored acceptance that couldn't reach the server earlier.
  static Future<void> sendPending() async {
    if (AppState.I.me?['locationConsentUtc'] != null) return;
    if (await LocalDb.get('consent') != version) return;
    try {
      final r = await Api.post('/api/auth/consent');
      if (r is Map && AppState.I.me != null) AppState.I.me!['locationConsentUtc'] = r['locationConsentUtc'];
    } catch (_) {}
  }
}

class ConsentPage extends StatefulWidget {
  const ConsentPage({super.key});
  @override
  State<ConsentPage> createState() => _ConsentPageState();
}

class _ConsentPageState extends State<ConsentPage> {
  bool _ticked = false, _saving = false;

  Future<void> _accept() async {
    setState(() => _saving = true);
    await LocalDb.put('consent', Consent.version);
    await Consent.sendPending(); // if offline it is sent with the next sync
    if (mounted) Navigator.pop(context, true);
  }

  @override
  Widget build(BuildContext context) {
    Widget point(IconData icon, String text) => Padding(
          padding: const EdgeInsets.symmetric(vertical: 7),
          child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Icon(icon, color: Brand.primary, size: 22),
            const SizedBox(width: 12),
            Expanded(child: Text(text, style: const TextStyle(fontSize: 15, height: 1.35))),
          ]),
        );
    final name = AppState.I.me?['fullName'] ?? '';
    return Scaffold(
      appBar: AppBar(title: const Text('Location tracking notice'), automaticallyImplyLeading: false),
      body: ListView(padding: const EdgeInsets.fromLTRB(20, 8, 20, 24), children: [
        Text('Tarahum Charity Foundation', style: const TextStyle(color: Brand.ink2, fontWeight: FontWeight.w600)),
        const SizedBox(height: 4),
        const Text('Before your first trip, please read how FuelTrack uses your location.',
            style: TextStyle(fontSize: 18, fontWeight: FontWeight.w700, height: 1.3)),
        const SizedBox(height: 12),
        point(Icons.route, 'Your location is recorded only while a work trip is running — from when you press Start until you press Stop.'),
        point(Icons.location_off_outlined, 'Nothing is recorded when no trip is running, even if the app is open.'),
        point(Icons.speed, 'For each trip we keep the route, distance, speed, stops and the odometer photos.'),
        point(Icons.receipt_long, 'Fuel receipt photos and amounts are kept to check fuel card use.'),
        point(Icons.group_outlined, 'Your direct manager, procurement and the system admin can see your trips and bills. Nobody else.'),
        point(Icons.lock_outline, 'The data is kept on Tarahum\'s own server and used only to manage the fuel cards and work travel.'),
        point(Icons.help_outline, 'Questions about this notice: contact HR or the procurement department.'),
        const SizedBox(height: 14),
        Panel(
          child: CheckboxListTile(
            value: _ticked,
            onChanged: (v) => setState(() => _ticked = v ?? false),
            controlAffinity: ListTileControlAffinity.leading,
            contentPadding: EdgeInsets.zero,
            title: Text('I, $name, have read this notice and agree that my location is recorded during work trips.'),
          ),
        ),
        const SizedBox(height: 16),
        FilledButton(
          onPressed: _ticked && !_saving ? _accept : null,
          style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
          child: Text(_saving ? 'Saving…' : 'Accept and continue'),
        ),
        const SizedBox(height: 8),
        TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Not now (trips can\'t be recorded)')),
        if (Platform.isAndroid) ...[
          const SizedBox(height: 8),
          const Text('On Android, a "FuelTrack is recording your trip" notification stays visible while a trip is running.',
              style: TextStyle(color: Brand.ink2, fontSize: 13)),
        ],
      ]),
    );
  }
}
