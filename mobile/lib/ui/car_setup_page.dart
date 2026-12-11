import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import '../api.dart';
import '../app_state.dart';
import '../trip_service.dart';
import 'camera_page.dart';
import 'theme.dart';

/// First-time setup of the employee's car, including marking where the odometer is on the dashboard.
class CarSetupPage extends StatefulWidget {
  final Map<String, dynamic>? existing;
  const CarSetupPage({super.key, this.existing});
  @override
  State<CarSetupPage> createState() => _CarSetupPageState();
}

class _CarSetupPageState extends State<CarSetupPage> {
  late final _plate = TextEditingController(text: widget.existing?['plateNumber'] ?? '');
  late final _make = TextEditingController(text: widget.existing?['make'] ?? '');
  late final _model = TextEditingController(text: widget.existing?['model'] ?? '');
  late final _year = TextEditingController(text: widget.existing?['year']?.toString() ?? '');
  late final _tank = TextEditingController(text: (widget.existing?['tankCapacityLitres'] ?? 60).toString());
  late final _l100 = TextEditingController(text: (widget.existing?['ratedLPer100Km'] ?? 8).toString());
  late String _grade = widget.existing?['fuelGrade'] ?? 'Special95';
  String _display = 'DigitalSegment';
  int _digits = 6;
  bool _busy = false;

  Future<void> _save() async {
    if (_plate.text.trim().isEmpty || _make.text.trim().isEmpty || _model.text.trim().isEmpty) {
      snack(context, 'Enter the plate number, make and model.', error: true);
      return;
    }
    // Step 2: mark the odometer on a reference photo
    final ref = await Navigator.push<(String, Rect)>(context, MaterialPageRoute(builder: (_) => const CameraPage(
        mode: CameraMode.setupBox, title: 'Mark your odometer')));
    if (ref == null) return;
    final (photo, box) = ref;
    setState(() => _busy = true);
    try {
      final id = widget.existing?['id'] as String? ?? uuid.v4();
      final body = {
        'plateNumber': _plate.text.trim(), 'make': _make.text.trim(), 'model': _model.text.trim(),
        'year': int.tryParse(_year.text), 'fuelGrade': _grade,
        'tankCapacityLitres': double.tryParse(_tank.text) ?? 60, 'ratedLPer100Km': double.tryParse(_l100.text) ?? 8, 'cityFactor': null,
      };
      if (widget.existing == null) {
        await Api.post('/api/vehicles?id=$id', body);
      } else {
        await Api.put('/api/vehicles/$id', body);
      }
      await Api.put('/api/vehicles/$id/odometer-profile',
          {'displayType': _display, 'digitCount': _digits, 'x': box.left, 'y': box.top, 'w': box.width, 'h': box.height});
      await Api.upload('/api/files/odoref/$id', photo);
      await AppState.I.pull();
      if (mounted) {
        snack(context, 'Car saved. You can start trips now.');
        Navigator.pop(context, true);
      }
    } catch (e) {
      if (mounted) snack(context, 'Could not save (you need a connection for setup): $e', error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: Text(widget.existing == null ? 'Set up your car' : 'Edit car')),
      body: ListView(padding: const EdgeInsets.all(16), children: [
        const Text('Do this once. It helps the app read your odometer and calculate fuel correctly.', style: TextStyle(color: Brand.ink2)),
        const SizedBox(height: 16),
        TextField(controller: _plate, textCapitalization: TextCapitalization.characters, decoration: const InputDecoration(labelText: 'Plate number', hintText: 'DXB A 12345')),
        const SizedBox(height: 10),
        Row(children: [
          Expanded(child: TextField(controller: _make, decoration: const InputDecoration(labelText: 'Make', hintText: 'Toyota'))),
          const SizedBox(width: 10),
          Expanded(child: TextField(controller: _model, decoration: const InputDecoration(labelText: 'Model', hintText: 'Corolla'))),
        ]),
        const SizedBox(height: 10),
        Row(children: [
          Expanded(child: TextField(controller: _year, keyboardType: TextInputType.number, inputFormatters: [FilteringTextInputFormatter.digitsOnly], decoration: const InputDecoration(labelText: 'Year'))),
          const SizedBox(width: 10),
          Expanded(child: DropdownButtonFormField<String>(value: _grade, decoration: const InputDecoration(labelText: 'Fuel'),
              items: gradeNames.entries.map((e) => DropdownMenuItem(value: e.key, child: Text(e.value))).toList(),
              onChanged: (g) => setState(() => _grade = g ?? _grade))),
        ]),
        const SizedBox(height: 10),
        Row(children: [
          Expanded(child: TextField(controller: _tank, keyboardType: const TextInputType.numberWithOptions(decimal: true), decoration: const InputDecoration(labelText: 'Tank size (L)'))),
          const SizedBox(width: 10),
          Expanded(child: TextField(controller: _l100, keyboardType: const TextInputType.numberWithOptions(decimal: true), decoration: const InputDecoration(labelText: 'L per 100 km', helperText: 'From the car manual/website'))),
        ]),
        const SizedBox(height: 18),
        const Text('Your odometer', style: TextStyle(fontWeight: FontWeight.w700)),
        const SizedBox(height: 8),
        SegmentedButton<String>(
          segments: const [
            ButtonSegment(value: 'DigitalSegment', label: Text('Digital')),
            ButtonSegment(value: 'DigitalTft', label: Text('Screen')),
            ButtonSegment(value: 'Mechanical', label: Text('Rolling')),
          ],
          selected: {_display}, onSelectionChanged: (s) => setState(() => _display = s.first),
        ),
        const SizedBox(height: 10),
        Row(children: [
          const Text('Number of digits'),
          const Spacer(),
          IconButton(onPressed: _digits > 4 ? () => setState(() => _digits--) : null, icon: const Icon(Icons.remove_circle_outline)),
          Text('$_digits', style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700)),
          IconButton(onPressed: _digits < 7 ? () => setState(() => _digits++) : null, icon: const Icon(Icons.add_circle_outline)),
        ]),
        const SizedBox(height: 18),
        FilledButton.icon(onPressed: _busy ? null : _save, icon: const Icon(Icons.photo_camera), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
            label: Text(_busy ? 'Saving…' : 'Next: mark the odometer on a photo', style: const TextStyle(fontSize: 16))),
        const SizedBox(height: 8),
        const Text('Turn the car on so the odometer is lit, then move the box over the odometer numbers (not the trip meter).',
            style: TextStyle(color: Brand.ink2, fontSize: 13)),
      ]),
    );
  }
}
