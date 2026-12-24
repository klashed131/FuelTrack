import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import '../api.dart';
import '../app_state.dart';
import '../trip_service.dart';
import 'dart:io';
import 'dart:typed_data';
import 'car_picker.dart';
import 'onboarding_page.dart';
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
  late String _engine = (widget.existing?['engineLitres'] as num?)?.toStringAsFixed(1) ?? '';
  late String _cyl = (widget.existing?['cylinders'] as num?)?.toString() ?? '';
  // v0.15 (agreed 24 Dec 2026): whose car it is
  late String _own = const {'TarahumAssigned', 'TarahumPool'}.contains(widget.existing?['ownership']) ? '${widget.existing!['ownership']}' : 'Personal';
  static const _engines = ['1.0', '1.2', '1.3', '1.4', '1.5', '1.6', '1.8', '2.0', '2.2', '2.4', '2.5', '2.7', '2.8', '3.0', '3.3', '3.5', '3.6', '3.8',
    '4.0', '4.5', '4.6', '4.8', '5.0', '5.3', '5.6', '5.7', '6.2'];
  String _display = 'DigitalSegment';
  int _digits = 6;
  bool _busy = false;
  Map<String, List<CarModel>> _catalog = {};

  // Registration card (Mulkiya): what is on the server, and a new photo to upload on save
  Uint8List? _card;
  bool _cardChecked = false;
  String? _newCard, _newCardText;

  @override
  void initState() {
    super.initState();
    CarCatalog.load().then((c) { if (mounted) setState(() => _catalog = c); });
    final id = widget.existing?['id'];
    if (id != null) {
      Api.bytes('/api/vehicles/$id/registration-card')
          .then((b) { if (mounted) setState(() { _card = Uint8List.fromList(b); _cardChecked = true; }); })
          .catchError((_) { if (mounted) setState(() => _cardChecked = true); });
    } else {
      _cardChecked = true;
    }
  }

  Future<void> _scanCard() async {
    final r = await scanPaper(context, 'Registration card (Mulkiya)');
    if (r != null && mounted) setState(() { _newCard = r.$1; _newCardText = r.$2; });
  }

  Widget _cardSection() {
    final has = _newCard != null || _card != null;
    return Panel(
      onTap: _scanCard,
      padding: const EdgeInsets.all(14),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          Icon(has ? Icons.check_circle : Icons.document_scanner_outlined, color: has ? Brand.ok : Brand.warn),
          const SizedBox(width: 10),
          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            const Text('Registration card (Mulkiya)', style: TextStyle(fontWeight: FontWeight.w700)),
            Text(!_cardChecked ? 'Checking…' : _newCard != null ? 'New photo, uploaded when you save' : _card != null ? 'Uploaded' : 'Not uploaded: needed before recording trips',
                style: TextStyle(color: has || !_cardChecked ? Brand.ink2 : Brand.bad, fontSize: 13)),
          ])),
          Text(has ? 'Replace' : 'Upload', style: const TextStyle(color: Brand.primary, fontWeight: FontWeight.w600)),
        ]),
        if (_newCard != null || _card != null) ...[
          const SizedBox(height: 10),
          ClipRRect(borderRadius: BorderRadius.circular(10), child: _newCard != null
              ? Image.file(File(_newCard!), height: 150, width: double.infinity, fit: BoxFit.cover)
              : Image.memory(_card!, height: 150, width: double.infinity, fit: BoxFit.cover)),
        ],
      ]),
    );
  }

  Future<void> _pickMake() async {
    final makes = _catalog.keys.toList();
    final v = await pickWithSearch(context, title: 'Car make', items: makes, hint: 'Search make, e.g. Toyota', current: _make.text,
        subtitle: (m) => '${_catalog[m]?.length ?? 0} models');
    if (v == null || v == _make.text) return;
    setState(() { _make.text = v; _model.clear(); });
    _pickModel();
  }

  Future<void> _pickModel() async {
    if (_make.text.isEmpty) return _pickMake();
    final models = _catalog[_make.text] ?? const <CarModel>[];
    final v = await pickWithSearch(context, title: '${_make.text} model', items: models.map((m) => m.model).toList(),
        hint: 'Search model', current: _model.text,
        subtitle: (name) {
          final m = models.firstWhere((x) => x.model == name);
          return m.l100 == null ? 'Electric / no data' : 'about ${m.l100} L/100 km · ${m.tank?.toStringAsFixed(0) ?? '—'} L tank';
        });
    if (v == null) return;
    setState(() => _model.text = v);
    final m = models.where((x) => x.model == v).firstOrNull;
    if (m?.l100 != null) {
      setState(() {
        _l100.text = m!.l100!.toString();
        if (m.tank != null) _tank.text = m.tank!.toStringAsFixed(0);
      });
      if (mounted) snack(context, 'Typical fuel use and tank size filled in. Change them if your car is different.');
    }
    if (_year.text.isEmpty) _pickYear();
  }

  Future<void> _pickYear() async {
    final v = await pickWithSearch(context, title: 'Model year', items: CarCatalog.years(), hint: 'Search year, e.g. 2021',
        current: _year.text, allowCustom: false, keyboard: TextInputType.number);
    if (v != null) setState(() => _year.text = v);
  }

  Future<void> _pickEngine() async {
    final v = await pickWithSearch(context, title: 'Engine size (litres)', items: _engines, hint: 'e.g. 3.8', current: _engine,
        allowCustom: true, keyboard: const TextInputType.numberWithOptions(decimal: true));
    if (v != null && double.tryParse(v) != null) setState(() => _engine = double.parse(v).toStringAsFixed(1));
  }

  Future<void> _pickCylinders() async {
    final v = await pickWithSearch(context, title: 'Cylinders', items: const ['3', '4', '5', '6', '8', '10', '12'], hint: 'e.g. 6',
        current: _cyl, allowCustom: false, keyboard: TextInputType.number);
    if (v != null) setState(() => _cyl = v);
  }

  Future<void> _save() async {
    if (_plate.text.trim().isEmpty || _make.text.trim().isEmpty || _model.text.trim().isEmpty) {
      snack(context, 'Enter the plate number, make and model.', error: true);
      return;
    }
    if (_engine.isEmpty || _cyl.isEmpty) {
      snack(context, 'Choose the engine size and the number of cylinders.', error: true);
      return;
    }
    setState(() => _busy = true);
    try {
      final id = widget.existing?['id'] as String? ?? uuid.v4();
      final body = {
        'plateNumber': _plate.text.trim(), 'make': _make.text.trim(), 'model': _model.text.trim(),
        'year': int.tryParse(_year.text), 'fuelGrade': _grade,
        'tankCapacityLitres': double.tryParse(_tank.text) ?? 60, 'ratedLPer100Km': double.tryParse(_l100.text) ?? 8, 'cityFactor': null,
        'engineLitres': double.tryParse(_engine), 'cylinders': int.tryParse(_cyl),
        'ownership': _own,
      };
      if (widget.existing == null) {
        await Api.post('/api/vehicles?id=$id', body);
      } else {
        await Api.put('/api/vehicles/$id', body);
      }
      if (_newCard != null) {
        await Api.post('/api/vehicles/$id/registration-card', {'photo': await photoDataUrl(_newCard!), 'ocrText': _newCardText});
      }
      await Api.put('/api/vehicles/$id/odometer-profile',
          {'displayType': _display, 'digitCount': _digits, 'x': 0.08, 'y': 0.4, 'w': 0.84, 'h': 0.2});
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
        // v0.15: car type
        const Text('Whose car is it?', style: TextStyle(fontWeight: FontWeight.w700)),
        const SizedBox(height: 6),
        SegmentedButton<String>(
          segments: const [
            ButtonSegment(value: 'Personal', label: Text('My own car'), icon: Icon(Icons.person_outline)),
            ButtonSegment(value: 'TarahumAssigned', label: Text('Tarahum, mine'), icon: Icon(Icons.badge_outlined)),
            ButtonSegment(value: 'TarahumPool', label: Text('Tarahum, shared'), icon: Icon(Icons.groups_outlined)),
          ],
          selected: {_own},
          onSelectionChanged: (v) => setState(() => _own = v.first),
        ),
        Padding(padding: const EdgeInsets.only(top: 6, bottom: 12), child: Text(
          _own == 'Personal' ? tr('Your own car: you get the allowance for recorded Tarahum trips.')
              : _own == 'TarahumAssigned' ? tr('A Tarahum car given to you (others may also use it). No allowance. Home to office counts as personal.')
              : tr('A Tarahum car anyone can take. Tap Take car with an odometer photo each time. No allowance.'),
          style: const TextStyle(color: Brand.ink2, fontSize: 12.5))),
        TextField(controller: _plate, textCapitalization: TextCapitalization.characters, decoration: InputDecoration(labelText: tr('Plate number'), hintText: tr('DXB A 12345'))),
        const SizedBox(height: 10),
        Row(children: [
          Expanded(child: PickerField(label: 'Make', hint: 'Choose', value: _make.text, onTap: _pickMake)),
          const SizedBox(width: 10),
          Expanded(child: PickerField(label: 'Model', hint: _make.text.isEmpty ? 'Choose make first' : 'Choose', value: _model.text, onTap: _pickModel)),
        ]),
        const SizedBox(height: 10),
        Row(children: [
          Expanded(child: PickerField(label: 'Model year', hint: 'Choose', value: _year.text, onTap: _pickYear)),
          const SizedBox(width: 10),
          Expanded(child: DropdownButtonFormField<String>(value: _grade, decoration: InputDecoration(labelText: tr('Fuel')),
              items: gradeNames.entries.map((e) => DropdownMenuItem(value: e.key, child: Text(e.value))).toList(),
              onChanged: (g) => setState(() => _grade = g ?? _grade))),
        ]),
        const SizedBox(height: 10),
        Row(children: [
          Expanded(child: PickerField(label: 'Engine size (L)', hint: 'Choose', value: _engine, onTap: _pickEngine)),
          const SizedBox(width: 10),
          Expanded(child: PickerField(label: 'Cylinders', hint: 'Choose', value: _cyl, onTap: _pickCylinders)),
        ]),
        const SizedBox(height: 4),
        const Text('Not sure? Choose the closest. It only gives a starting figure — Tarahum Logistics then measures your car\'s real fuel use from your fuel bills.',
            style: TextStyle(color: Brand.ink2, fontSize: 12)),
        const SizedBox(height: 10),
        TextField(controller: _tank, keyboardType: const TextInputType.numberWithOptions(decimal: true), decoration: InputDecoration(labelText: tr('Tank size (L)'))),
        if (widget.existing?['figureLPer100Km'] != null) Padding(
          padding: const EdgeInsets.only(top: 10),
          child: Container(
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(color: Brand.soft, borderRadius: BorderRadius.circular(12)),
            child: Text('${tr('Fuel figure for your trips')}: ${(widget.existing!['figureLPer100Km'] as num).toStringAsFixed(1)} L/100 km = '
                '${tr('maker\'s figure')} ${(widget.existing!['ratedLPer100Km'] as num).toStringAsFixed(1)} × ${((widget.existing!['uaeFactor'] as num?) ?? 1.2).toStringAsFixed(2)} '
                '${tr('for UAE driving')} ${widget.existing!['figureSource'] == null ? '' : '(${tr(widget.existing!['figureSource'] as String)})'}. ${tr('Only the office can change it, with its source.')}',
                style: const TextStyle(color: Brand.ink2, fontSize: 13)),
          ),
        ),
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
        const SizedBox(height: 14),
        _cardSection(),
        const SizedBox(height: 18),
        FilledButton.icon(onPressed: _busy ? null : _save, icon: const Icon(Icons.check), style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
            label: Text(_busy ? 'Saving…' : 'Save car', style: const TextStyle(fontSize: 16))),
        const SizedBox(height: 8),
        const Text('Count the digits on your odometer (for example 084354 has 6). This helps the scanner ignore the trip meter.',
            style: TextStyle(color: Brand.ink2, fontSize: 13)),
      ]),
    );
  }
}
