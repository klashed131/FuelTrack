import 'package:flutter/material.dart' hide Text;
import 'package:flutter/services.dart';
import 'package:intl/intl.dart';
import 't.dart';
import '../api.dart';
import '../app_state.dart';
import '../i18n.dart';
import 'theme.dart';
import 'mic_button.dart';

/// A work trip the employee forgot to record. Sent to the direct manager, counts as work only after approval.
class MissedTripPage extends StatefulWidget {
  /// v0.15: opened from a drive the phone noticed - the day and times are filled in
  final DateTime? from, to;
  const MissedTripPage({super.key, this.from, this.to});
  @override
  State<MissedTripPage> createState() => _MissedTripPageState();
}

class _MissedTripPageState extends State<MissedTripPage> {
  final _from = TextEditingController(), _to = TextEditingController(), _purpose = TextEditingController(),
      _km = TextEditingController(), _reason = TextEditingController();
  Map<String, dynamic>? _car;
  DateTime _day = DateTime.now();
  TimeOfDay _start = const TimeOfDay(hour: 9, minute: 0), _end = const TimeOfDay(hour: 10, minute: 0);
  bool _saving = false;

  @override
  void initState() {
    super.initState();
    final cars = AppState.I.vehicles;
    if (cars.isNotEmpty) _car = Map<String, dynamic>.from(cars.first);
    final f = widget.from?.toLocal(), t = widget.to?.toLocal();
    if (f != null) { _day = DateTime(f.year, f.month, f.day); _start = TimeOfDay(hour: f.hour, minute: f.minute); }
    if (t != null) _end = TimeOfDay(hour: t.hour, minute: t.minute);
  }

  DateTime _at(TimeOfDay t) => DateTime(_day.year, _day.month, _day.day, t.hour, t.minute);

  Future<void> _save() async {
    final km = double.tryParse(_km.text.replaceAll(',', '.'));
    String? problem;
    if (_car == null) {
      problem = 'Add your car first.';
    } else if (_to.text.trim().isEmpty || _purpose.text.trim().isEmpty) {
      problem = 'Enter where you went and the purpose of the trip.';
    } else if (km == null || km <= 0) {
      problem = 'Enter the distance in km.';
    } else if (_reason.text.trim().isEmpty) {
      problem = "Say briefly why the trip wasn't recorded.";
    }
    if (problem != null) {
      snack(context, problem, error: true);
      return;
    }
    setState(() => _saving = true);
    try {
      await Api.post('/api/trips/manual', {
        'vehicleId': _car!['id'],
        'startUtc': _at(_start).toUtc().toIso8601String(),
        'endUtc': _at(_end).toUtc().toIso8601String(),
        'startPlace': _from.text.trim().isEmpty ? null : _from.text.trim(),
        'endPlace': _to.text.trim(),
        'purpose': _purpose.text.trim(),
        'km': km,
        'reason': _reason.text.trim(),
      });
      if (!mounted) return;
      snack(context, 'Sent to your manager. It counts as a work trip once approved.');
      Navigator.pop(context, true);
    } on ApiException catch (e) {
      if (mounted) snack(context, e.message, error: true);
    } catch (_) {
      if (mounted) snack(context, 'No connection. Try again when you are online.', error: true);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final cars = AppState.I.vehicles;
    final now = DateTime.now();
    final tfmt = (TimeOfDay t) => DateFormat.jm(AppLang.code.value).format(_at(t));
    Widget tile(IconData icon, String label, String value, VoidCallback onTap) => ListTile(
          contentPadding: EdgeInsets.zero, leading: Icon(icon, color: Brand.primary),
          title: Text(label, style: const TextStyle(color: Brand.ink2, fontSize: 13)),
          subtitle: Text(value, style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w600, color: Brand.ink)),
          trailing: const Icon(Icons.edit_outlined, size: 18), onTap: onTap);
    return Scaffold(
      appBar: AppBar(title: const Text('Add a missed trip')),
      body: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 32), children: [
        Container(
          padding: const EdgeInsets.all(12),
          decoration: BoxDecoration(color: Brand.soft, borderRadius: BorderRadius.circular(12)),
          child: const Text('Forgot to press Start? Add the trip here within 7 days. Your manager checks it, and it counts as work once approved.',
              style: TextStyle(color: Brand.ink2, fontSize: 13.5)),
        ),
        const SizedBox(height: 8),
        if (cars.length > 1)
          DropdownButtonFormField<String>(
            value: _car?['id'] as String?,
            decoration: InputDecoration(labelText: tr('Car')),
            items: [for (final c in cars) DropdownMenuItem(value: c['id'] as String, child: Text('${c['plateNumber']} · ${c['make']} ${c['model']}'))],
            onChanged: (id) => setState(() => _car = Map<String, dynamic>.from(cars.firstWhere((c) => c['id'] == id))),
          ),
        tile(Icons.event, tr('Date'), DateFormat.yMMMEd(AppLang.code.value).format(_day), () async {
          final d = await showDatePicker(context: context, initialDate: _day, firstDate: now.subtract(const Duration(days: 7)), lastDate: now);
          if (d != null) setState(() => _day = d);
        }),
        Row(children: [
          Expanded(child: tile(Icons.schedule, tr('Start'), tfmt(_start), () async {
            final t = await showTimePicker(context: context, initialTime: _start);
            if (t != null) setState(() => _start = t);
          })),
          Expanded(child: tile(Icons.flag_outlined, tr('End'), tfmt(_end), () async {
            final t = await showTimePicker(context: context, initialTime: _end);
            if (t != null) setState(() => _end = t);
          })),
        ]),
        const SizedBox(height: 6),
        TextField(controller: _from, decoration: InputDecoration(suffixIcon: MicButton(controller: _from), labelText: tr('From (optional)'), hintText: tr('e.g. Office'))),
        const SizedBox(height: 12),
        TextField(controller: _to, decoration: InputDecoration(suffixIcon: MicButton(controller: _to), labelText: tr('To (where you went)'))),
        const SizedBox(height: 12),
        TextField(controller: _purpose, decoration: InputDecoration(suffixIcon: MicButton(controller: _purpose), labelText: tr('Purpose'), hintText: tr('e.g. Family visit, donation delivery'))),
        const SizedBox(height: 12),
        TextField(
          controller: _km,
          keyboardType: const TextInputType.numberWithOptions(decimal: true),
          inputFormatters: [FilteringTextInputFormatter.allow(RegExp(r'[0-9.,]'))],
          decoration: InputDecoration(labelText: tr('Distance (km, there and back)')),
        ),
        const SizedBox(height: 12),
        TextField(controller: _reason, decoration: InputDecoration(suffixIcon: MicButton(controller: _reason), labelText: tr('Why wasn\'t it recorded?'), hintText: tr('e.g. Forgot to press Start'))),
        const SizedBox(height: 20),
        FilledButton.icon(
          onPressed: _saving ? null : _save,
          icon: const Icon(Icons.send_rounded),
          label: Text(_saving ? 'Sending…' : 'Send for approval'),
          style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
        ),
      ]),
    );
  }
}
