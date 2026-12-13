import 'dart:io';
import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import 'package:flutter/services.dart';
import 'package:ft_vision/ft_vision.dart';
import 'package:intl/intl.dart';
import '../app_state.dart';
import '../db.dart';
import '../trip_service.dart';
import 'camera_page.dart';
import 'theme.dart';

/// Reads litres, price, total, receipt number and station from the receipt text.
class ReceiptParse {
  String? station, receiptNo, grade;
  double? litres, price, total;
  DateTime? when;

  static double? _num(String s) => double.tryParse(s.replaceAll(',', '.'));

  static ReceiptParse parse(String text) {
    final r = ReceiptParse();
    final lines = text.split('\n').map((l) => l.trim()).where((l) => l.isNotEmpty).toList();
    final up = text.toUpperCase();
    r.station = lines.firstWhere((l) => RegExp(r'ENOC|EPPCO|ADNOC|EMARAT', caseSensitive: false).hasMatch(l), orElse: () => '');
    if (r.station!.isEmpty) r.station = null;
    if (RegExp(r'SUPER|98').hasMatch(up)) {
      r.grade = 'Super98';
    } else if (RegExp(r'SPECIAL|\b95\b').hasMatch(up)) {
      r.grade = 'Special95';
    } else if (RegExp(r'E[\s-]?PLUS|\b91\b').hasMatch(up)) {
      r.grade = 'EPlus91';
    } else if (up.contains('DIESEL')) {
      r.grade = 'Diesel';
    }
    final lit = RegExp(r'(\d{1,3}[.,]\d{1,3})\s*(L\b|LTR|LITRE|LITER|LTRS)', caseSensitive: false).firstMatch(text) ??
        RegExp(r'(VOLUME|QTY|QUANTITY|LITRES?)[^\d]{0,12}(\d{1,3}[.,]\d{1,3})', caseSensitive: false).firstMatch(text);
    if (lit != null) r.litres = _num(lit.groupCount >= 2 && RegExp(r'^\d').hasMatch(lit.group(2) ?? '') ? lit.group(2)! : lit.group(1)!);
    final pr = RegExp(r'(\d[.,]\d{2})\s*(AED)?\s*/\s*(L|LTR)', caseSensitive: false).firstMatch(text) ??
        RegExp(r'(PRICE|RATE|UNIT)[^\d]{0,14}(\d[.,]\d{2})', caseSensitive: false).firstMatch(text);
    if (pr != null) r.price = _num(pr.groupCount >= 2 && RegExp(r'^\d').hasMatch(pr.group(2) ?? '') ? pr.group(2)! : pr.group(1)!);
    final tot = RegExp(r'(TOTAL|AMOUNT|NET|SALE|PAID|CARD)[^\d]{0,16}(\d{1,4}[.,]\d{2})', caseSensitive: false).allMatches(text).toList();
    if (tot.isNotEmpty) r.total = _num(tot.last.group(2)!);
    if (r.total == null) {
      final aedNum = RegExp(r'AED\s*(\d{1,4}[.,]\d{2})|(\d{1,4}[.,]\d{2})\s*AED', caseSensitive: false).allMatches(text).toList();
      if (aedNum.isNotEmpty) r.total = _num(aedNum.last.group(1) ?? aedNum.last.group(2)!);
    }
    if (r.total == null) {
      // last resort: the largest money amount on the receipt
      final all = RegExp(r'\b(\d{1,4}[.,]\d{2})\b').allMatches(text).map((m) => _num(m.group(1)!) ?? 0).where((v) => v >= 5 && v <= 2000).toList()..sort();
      if (all.isNotEmpty) r.total = all.last;
    }
    // Date and time printed on the receipt (dd/mm/yyyy, dd-mm-yy ...)
    final dm = RegExp(r'\b(\d{1,2})[/\-.](\d{1,2})[/\-.](\d{2,4})\b').firstMatch(text);
    if (dm != null) {
      var y = int.parse(dm.group(3)!); if (y < 100) y += 2000;
      final d = int.parse(dm.group(1)!), mo = int.parse(dm.group(2)!);
      final tm = RegExp(r'\b([01]?\d|2[0-3]):([0-5]\d)\b').firstMatch(text);
      if (mo >= 1 && mo <= 12 && d >= 1 && d <= 31) {
        final w = DateTime(y, mo, d, tm == null ? 12 : int.parse(tm.group(1)!), tm == null ? 0 : int.parse(tm.group(2)!));
        if (w.isBefore(DateTime.now().add(const Duration(hours: 1))) && w.isAfter(DateTime.now().subtract(const Duration(days: 60)))) r.when = w;
      }
    }
    final no = RegExp(r'(RECEIPT|INVOICE|TRANS(ACTION)?|BILL|REF)\s*(NO|NUMBER|#)?\s*[:.#]?\s*([A-Z0-9-]{4,})', caseSensitive: false).firstMatch(text);
    if (no != null) r.receiptNo = no.group(4);
    // Fill a missing value from the other two
    if (r.total == null && r.litres != null && r.price != null) r.total = double.parse((r.litres! * r.price!).toStringAsFixed(2));
    if (r.litres == null && r.total != null && r.price != null && r.price! > 0) r.litres = double.parse((r.total! / r.price!).toStringAsFixed(2));
    return r;
  }
}

class ReceiptPage extends StatefulWidget {
  const ReceiptPage({super.key});
  @override
  State<ReceiptPage> createState() => _ReceiptPageState();
}

class _ReceiptPageState extends State<ReceiptPage> {
  String? _photo, _ocrText;
  ReceiptParse? _parsed;
  final _station = TextEditingController(), _no = TextEditingController(), _litres = TextEditingController(),
      _price = TextEditingController(), _total = TextEditingController(), _odo = TextEditingController();
  String _grade = 'Special95';
  bool _full = true;
  DateTime _when = DateTime.now();
  bool _saving = false;

  @override
  void initState() {
    super.initState();
    final v = AppState.I.vehicles.firstOrNull;
    if (v != null) _grade = v['fuelGrade'] as String? ?? _grade;
    final p = AppState.I.price(_grade);
    if (p != null) _price.text = p.toStringAsFixed(2);
    WidgetsBinding.instance.addPostFrameCallback((_) => _scan());
  }

  Future<void> _scan() async {
    (String, String)? res;
    // Apple's document scanner: finds the receipt edges, flattens it and focuses properly
    final doc = await FtVision.scanDocument().catchError((_) => null);
    if (doc != null) {
      final texts = await FtVision.recognize(doc);
      res = (doc, texts.where((t) => t.rank == 0).map((t) => t.text).join('\n'));
    } else if (mounted && !(await FtVision.scannerSupported())) {
      res = await Navigator.push<(String, String)>(context, MaterialPageRoute(builder: (_) => const CameraPage(mode: CameraMode.receipt, title: 'Fuel receipt')));
    }
    if (!mounted) return;
    if (res == null) { if (_photo == null) Navigator.pop(context); return; }
    final (path, text) = res;
    final p = ReceiptParse.parse(text);
    setState(() {
      _photo = path; _ocrText = text; _parsed = p;
      if (p.station != null) _station.text = p.station!;
      if (p.receiptNo != null) _no.text = p.receiptNo!;
      if (p.grade != null) _grade = p.grade!;
      if (p.litres != null) _litres.text = p.litres!.toStringAsFixed(2);
      if (p.price != null) _price.text = p.price!.toStringAsFixed(2);
      if (p.total != null) _total.text = p.total!.toStringAsFixed(2);
      if (p.when != null) _when = p.when!;
    });
  }

  double? _d(TextEditingController c) => double.tryParse(c.text.replaceAll(',', '.'));

  /// "Left on your card after this bill" — updates as the total is typed.
  Widget _balanceAfter() {
    final status = AppState.I.cardStatus.isEmpty ? null : AppState.I.cardStatus.first;
    final now = AppState.I.balance(status);
    if (now == null) return const SizedBox.shrink();
    return ValueListenableBuilder<TextEditingValue>(
      valueListenable: _total,
      builder: (_, v, __) {
        final after = now - (double.tryParse(v.text.replaceAll(',', '.')) ?? 0);
        return Padding(
          padding: const EdgeInsets.only(top: 8),
          child: Container(
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(color: after < 0 ? const Color(0xFFFEF2F2) : Brand.soft, borderRadius: BorderRadius.circular(12)),
            child: Row(children: [
              Icon(Icons.credit_card, color: after < 0 ? Brand.bad : Brand.primary, size: 20),
              const SizedBox(width: 10),
              Expanded(child: Text('Left on your card after this bill', style: const TextStyle(color: Brand.ink2))),
              Text('${aed(after)} AED', style: TextStyle(fontWeight: FontWeight.w800, color: after < 0 ? Brand.bad : Brand.ink)),
            ]),
          ),
        );
      },
    );
  }

  Future<void> _save() async {
    final litres = _d(_litres), price = _d(_price), total = _d(_total);
    if (litres == null || total == null || litres <= 0 || total <= 0) {
      snack(context, 'Enter at least the litres and the total amount.', error: true);
      return;
    }
    setState(() => _saving = true);
    final v = AppState.I.vehicles.firstOrNull;
    final card = AppState.I.cards.firstOrNull;
    final pos = await TripService.currentPosition();
    final p = _parsed;
    final edited = p == null || p.litres != litres || p.total != total || (p.price != null && p.price != price);
    await (await LocalDb.db).insert('receipts', {
      'id': uuid.v4(), 'vehicle_id': v?['id'], 'card_id': card?['id'], 'receipt_no': _no.text.trim().isEmpty ? null : _no.text.trim(),
      'station': _station.text.trim().isEmpty ? null : _station.text.trim(), 'receipt_utc': _when.toUtc().toIso8601String(), 'grade': _grade,
      'litres': litres, 'price': price ?? (total / litres), 'total': total, 'full_tank': _full ? 1 : 0, 'odometer': _d(_odo),
      'lat': pos?.latitude, 'lng': pos?.longitude, 'ocr_text': _ocrText, 'edited': edited ? 1 : 0, 'photo_path': _photo,
      'synced': 0, 'photo_synced': 0,
    });
    if (mounted) {
      await AppState.I.refreshUnsent();
      AppState.I.notifyListeners();
      if (!mounted) return;
      snack(context, 'Fuel bill saved and taken off your card balance. It will be sent to the office.');
      Navigator.pop(context, true);
    }
  }

  @override
  Widget build(BuildContext context) {
    final numFmt = [FilteringTextInputFormatter.allow(RegExp(r'[0-9.,]'))];
    return Scaffold(
      appBar: AppBar(title: const Text('Fuel bill')),
      body: _photo == null
          ? const Center(child: CircularProgressIndicator())
          : ListView(padding: const EdgeInsets.all(16), children: [
              GestureDetector(onTap: _scan, child: ClipRRect(borderRadius: BorderRadius.circular(14), child: Image.file(File(_photo!), height: 180, fit: BoxFit.cover))),
              const SizedBox(height: 6),
              const Text('Check the details read from the receipt. Tap the photo to retake it.', style: TextStyle(color: Brand.ink2, fontSize: 13)),
              const SizedBox(height: 16),
              Row(children: [
                Expanded(child: TextField(controller: _litres, keyboardType: const TextInputType.numberWithOptions(decimal: true), inputFormatters: numFmt, decoration: InputDecoration(labelText: tr('Litres')))),
                const SizedBox(width: 10),
                Expanded(child: TextField(controller: _price, keyboardType: const TextInputType.numberWithOptions(decimal: true), inputFormatters: numFmt, decoration: InputDecoration(labelText: tr('AED / litre')))),
              ]),
              const SizedBox(height: 10),
              TextField(controller: _total, keyboardType: const TextInputType.numberWithOptions(decimal: true), inputFormatters: numFmt,
                  style: const TextStyle(fontSize: 20, fontWeight: FontWeight.w700), decoration: InputDecoration(labelText: tr('Total (AED)'))),
              _balanceAfter(),
              const SizedBox(height: 10),
              DropdownButtonFormField<String>(value: _grade, decoration: InputDecoration(labelText: tr('Fuel')),
                  items: gradeNames.entries.map((e) => DropdownMenuItem(value: e.key, child: Text(e.value))).toList(),
                  onChanged: (g) => setState(() => _grade = g ?? _grade)),
              const SizedBox(height: 10),
              TextField(controller: _station, decoration: InputDecoration(labelText: tr('Station'))),
              const SizedBox(height: 10),
              TextField(controller: _no, decoration: InputDecoration(labelText: tr('Receipt number'))),
              const SizedBox(height: 10),
              TextField(controller: _odo, keyboardType: TextInputType.number, inputFormatters: [FilteringTextInputFormatter.digitsOnly],
                  decoration: InputDecoration(labelText: tr('Odometer now (optional, helps learn your car’s real consumption)'))),
              const SizedBox(height: 6),
              SwitchListTile(contentPadding: EdgeInsets.zero, value: _full, onChanged: (v) => setState(() => _full = v), title: const Text('Filled to a full tank')),
              ListTile(contentPadding: EdgeInsets.zero, leading: const Icon(Icons.schedule), title: Text(DateFormat('d MMM yyyy, HH:mm').format(_when)),
                  subtitle: const Text('Date & time on the receipt'), trailing: const Icon(Icons.edit_outlined),
                  onTap: () async {
                    final d = await showDatePicker(context: context, initialDate: _when, firstDate: DateTime.now().subtract(const Duration(days: 60)), lastDate: DateTime.now());
                    if (d == null || !context.mounted) return;
                    final t = await showTimePicker(context: context, initialTime: TimeOfDay.fromDateTime(_when));
                    setState(() => _when = DateTime(d.year, d.month, d.day, t?.hour ?? _when.hour, t?.minute ?? _when.minute));
                  }),
              const SizedBox(height: 16),
              FilledButton(onPressed: _saving ? null : _save, style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
                  child: const Text('Save fuel bill', style: TextStyle(fontSize: 17))),
            ]),
    );
  }
}
