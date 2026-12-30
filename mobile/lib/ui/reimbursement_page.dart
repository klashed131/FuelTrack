// Fuel paid with the employee's own money: photo of the tax invoice, details read from it,
// reason, terms and signature. Goes through the same approval chain as a top-up.
import 'dart:io';
import 'package:flutter/material.dart' hide Text;
import 'package:intl/intl.dart';
import 't.dart';
import '../api.dart';
import '../app_state.dart';
import '../i18n.dart';
import '../trip_service.dart';
import 'onboarding_page.dart';
import 'receipt_page.dart';
import 'theme.dart';
import 'mic_button.dart';

class ReimbursementPage extends StatefulWidget {
  const ReimbursementPage({super.key});
  @override
  State<ReimbursementPage> createState() => _ReimbursementPageState();
}

class _ReimbursementPageState extends State<ReimbursementPage> {
  static const maxDays = 30;
  String? _photo, _ocr;
  final _station = TextEditingController(), _no = TextEditingController(), _litres = TextEditingController(),
      _price = TextEditingController(), _total = TextEditingController(), _plate = TextEditingController(), _reason = TextEditingController();
  String _grade = 'Special95';
  DateTime _when = DateTime.now();
  bool _terms = false, _busy = false;
  final _pad = GlobalKey<SignaturePadState>();
  final _clientId = uuid.v4();

  Map<String, dynamic>? get _car => AppState.I.vehicles.firstOrNull;

  @override
  void initState() {
    super.initState();
    _grade = _car?['fuelGrade'] as String? ?? _grade;
    WidgetsBinding.instance.addPostFrameCallback((_) => _scan());
  }

  Future<void> _scan() async {
    final r = await scanPaper(context, 'Fuel tax invoice');
    if (!mounted) return;
    if (r == null) { if (_photo == null) Navigator.pop(context); return; }
    final p = ReceiptParse.parse(r.$2);
    setState(() {
      _photo = r.$1; _ocr = r.$2;
      if (p.station != null) _station.text = p.station!;
      if (p.receiptNo != null) _no.text = p.receiptNo!;
      if (p.grade != null) _grade = p.grade!;
      if (p.litres != null) _litres.text = p.litres!.toStringAsFixed(2);
      if (p.price != null) _price.text = p.price!.toStringAsFixed(2);
      if (p.total != null) _total.text = p.total!.toStringAsFixed(2);
      if (p.plate != null) _plate.text = p.plate!;
      if (p.when != null) _when = p.when!;
    });
  }

  double? _d(TextEditingController c) => double.tryParse(c.text.replaceAll(',', '.'));

  String? get _plateProblem {
    final car = _car;
    if (car == null) return 'Register your car first.';
    if (_plate.text.trim().isEmpty) return 'The plate number must be on the invoice.';
    if (ReceiptParse.plateNumber(_plate.text) != ReceiptParse.plateNumber('${car['plateNumber']}')) {
      return '${tr('The plate on the invoice does not match your registered car')} (${car['plateNumber']}).';
    }
    return null;
  }

  Future<void> _submit() async {
    final total = _d(_total);
    final days = DateTime.now().difference(_when).inDays;
    String? err;
    if (_photo == null) {
      err = 'Take a photo of the fuel tax invoice.';
    } else if (total == null || total <= 0) {
      err = 'Enter the total amount.';
    } else if (days > maxDays) {
      err = 'Invoices older than 30 days cannot be claimed.';
    } else if (_plateProblem != null) {
      err = _plateProblem;
    } else if (_reason.text.trim().length < 5) {
      err = 'Explain why the fuel card was not used.';
    } else if (!_terms) {
      err = 'Accept the terms to continue.';
    }
    if (err != null) { snack(context, err, error: true); return; }
    final sig = await _pad.currentState?.toPng();
    if (sig == null) { if (mounted) snack(context, 'Please sign inside the box.', error: true); return; }
    setState(() => _busy = true);
    try {
      await Api.post('/api/reimbursements', {
        'clientId': _clientId, 'receiptUtc': _when.toUtc().toIso8601String(),
        'station': _station.text.trim().isEmpty ? null : _station.text.trim(),
        'receiptNumber': _no.text.trim().isEmpty ? null : _no.text.trim(),
        'litres': _d(_litres), 'pricePerLitre': _d(_price), 'totalAed': total, 'fuelGrade': _grade,
        'plate': _plate.text.trim(), 'ocrText': _ocr, 'reason': _reason.text.trim(), 'acceptTerms': true,
        'photo': await photoDataUrl(_photo!), 'signature': sig,
      });
      if (!mounted) return;
      snack(context, 'Claim sent for approval. You will be notified of each step.');
      Navigator.pop(context, true);
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Widget _field(TextEditingController c, String label, {bool number = false}) => Padding(
        padding: const EdgeInsets.only(bottom: 10),
        child: TextField(controller: c, keyboardType: number ? const TextInputType.numberWithOptions(decimal: true) : null,
            onChanged: (_) => setState(() {}), decoration: InputDecoration(labelText: tr(label))),
      );

  @override
  Widget build(BuildContext context) {
    final days = DateTime.now().difference(_when).inDays;
    final plateProblem = _plate.text.isEmpty && _photo == null ? null : _plateProblem;
    return Scaffold(
      appBar: AppBar(title: const Text('Fuel reimbursement')),
      body: ListView(padding: const EdgeInsets.fromLTRB(16, 4, 16, 40), children: [
        Container(
          padding: const EdgeInsets.all(12),
          decoration: BoxDecoration(color: const Color(0xFFFFFBEB), borderRadius: BorderRadius.circular(12)),
          child: const Text('Only for fuel for your registered car that you paid with your own money because the card could not be used. Claim within 30 days with the original tax invoice from ENOC or another licensed UAE fuel station.',
              style: TextStyle(color: Color(0xFF78350F), height: 1.4)),
        ),
        const SizedBox(height: 12),
        Panel(
          onTap: _scan,
          padding: const EdgeInsets.all(12),
          child: _photo == null
              ? const Row(children: [Icon(Icons.document_scanner_outlined, color: Brand.primary), SizedBox(width: 10), Text('Scan the tax invoice')])
              : Row(children: [
                  ClipRRect(borderRadius: BorderRadius.circular(8), child: Image.file(File(_photo!), width: 64, height: 84, fit: BoxFit.cover)),
                  const SizedBox(width: 12),
                  const Expanded(child: Text('Invoice photo added. Check the details below.', style: TextStyle(color: Brand.ink2))),
                  const Text('Retake', style: TextStyle(color: Brand.primary)),
                ]),
        ),
        const SizedBox(height: 14),
        ListTile(
          contentPadding: EdgeInsets.zero, leading: const Icon(Icons.event),
          title: Text(DateFormat('d MMM yyyy, HH:mm').format(_when)),
          subtitle: Text(days > maxDays ? 'More than 30 days ago: cannot be claimed' : '$days ${tr('days ago')}',
              style: TextStyle(color: days > maxDays ? Brand.bad : Brand.ink2)),
          onTap: () async {
            final d = await showDatePicker(context: context, initialDate: _when, firstDate: DateTime.now().subtract(const Duration(days: 60)), lastDate: DateTime.now());
            if (d != null) setState(() => _when = DateTime(d.year, d.month, d.day, _when.hour, _when.minute));
          },
        ),
        _field(_plate, 'Plate number on the invoice'),
        if (plateProblem != null)
          Padding(padding: const EdgeInsets.only(bottom: 10), child: Text(plateProblem, style: const TextStyle(color: Brand.bad))),
        _field(_station, 'Station'),
        _field(_no, 'Invoice / transaction number'),
        Row(children: [
          Expanded(child: _field(_litres, 'Litres', number: true)),
          const SizedBox(width: 10),
          Expanded(child: _field(_price, 'Price per litre', number: true)),
        ]),
        _field(_total, 'Total incl. VAT (AED)', number: true),
        TextField(controller: _reason, maxLines: 3,
            decoration: InputDecoration(suffixIcon: MicButton(controller: _reason), labelText: tr('Why was the fuel card not used?'))),
        const SizedBox(height: 10),
        CheckboxListTile(
          value: _terms, contentPadding: EdgeInsets.zero, controlAffinity: ListTileControlAffinity.leading,
          onChanged: (v) => setState(() => _terms = v == true),
          title: const Text('I confirm this fuel was for my registered car for Tarahum work, the invoice is original and not claimed before, and I accept clauses 4.9 to 4.14 of the agreement. Repeated claims are recorded and may be refused.',
              style: TextStyle(fontSize: 13.5, height: 1.35)),
        ),
        Row(children: [
          const Expanded(child: Text('Your signature', style: TextStyle(fontWeight: FontWeight.w700))),
          TextButton(onPressed: () => _pad.currentState?.clear(), child: const Text('Clear')),
        ]),
        SignaturePad(key: _pad, height: 150),
        const SizedBox(height: 18),
        FilledButton(
          onPressed: _busy ? null : _submit, style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
          child: Text(_busy ? 'Sending…' : 'Submit for approval'),
        ),
      ]),
    );
  }
}
