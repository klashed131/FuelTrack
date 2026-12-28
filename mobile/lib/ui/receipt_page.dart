import 'dart:async';
import 'dart:io';
import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import 'package:flutter/services.dart';
import 'package:ft_vision/ft_vision.dart';
import 'package:intl/intl.dart';
import '../api.dart';
import '../app_state.dart';
import '../db.dart';
import '../trip_service.dart';
import 'camera_page.dart';
import 'odometer_capture.dart';
import 'onboarding_page.dart';
import 'theme.dart';
import 'mic_button.dart';

/// Reads litres, price, total, receipt number and station from the receipt text.
class ReceiptParse {
  String? station, receiptNo, grade, plate, customer, siteNo, authCode;
  double? litres, price, total, exVat, vat;
  DateTime? when;
  bool consistent = false;

  static double? _num(String? s) => s == null ? null : double.tryParse(s.replaceAll(',', '.'));
  static String? _g(RegExpMatch? m, [int g = 1]) => m?.group(g)?.trim();
  static RegExp _re(String p) => RegExp(p, caseSensitive: false);
  static const _emirates = ['DXB', 'AUH', 'SHJ', 'AJM', 'RAK', 'FUJ', 'UAQ'];

  /// Plate as "DXB P 44291" so P-DXB-44291 on the receipt matches the car however it was typed.
  static String plateKey(String? plate) {
    if (plate == null || plate.trim().isEmpty) return '';
    final u = plate.toUpperCase().replaceAll('DUBAI', 'DXB').replaceAll('ABU DHABI', 'AUH').replaceAll('SHARJAH', 'SHJ')
        .replaceAll('AJMAN', 'AJM').replaceAll('FUJAIRAH', 'FUJ').replaceAll('RAS AL KHAIMAH', 'RAK');
    final parts = RegExp(r'[A-Z]+|[0-9]+').allMatches(u).map((m) => m.group(0)!).toList();
    final em = parts.firstWhere((p) => _emirates.contains(p), orElse: () => '');
    final nums = parts.where((p) => RegExp(r'^\d').hasMatch(p)).toList()..sort((a, b) => b.length.compareTo(a.length));
    final code = parts.firstWhere((p) => !RegExp(r'^\d').hasMatch(p) && p != em && p.length <= 2, orElse: () => '');
    final num = nums.isEmpty ? '' : nums.first.replaceFirst(RegExp(r'^0+'), '');
    return '$em $code $num'.trim().replaceAll(RegExp(r'\s+'), ' ');
  }

  static String plateNumber(String? plate) {
    final k = plateKey(plate);
    return k.isEmpty ? '' : k.split(' ').last;
  }

  /// UAE fuel receipts (ENOC tax invoice first). OCR splits rows into label and value and mixes the order,
  /// so the money values are chosen by the receipt's own arithmetic: litres × unit price = total, amount + 5% VAT = total.
  static ReceiptParse parse(String text) {
    final r = ReceiptParse();
    final flat = text.toUpperCase().replaceAll(RegExp(r'\s+'), ' ');
    final nums = RegExp(r'(?<![\d.,])(\d{1,4}[.,]\d{2,3})(?!\d)').allMatches(flat).map((m) => _num(m.group(1))).whereType<double>().toList(growable: true);
    // v0.13.5: ENOC prints whole amounts without decimals ("TOTAL: AED 200"): those count too
    for (final m in RegExp(r'(?:AED|TOTAL\s*:?)\s*(\d{1,4})(?![\d.,])').allMatches(flat)) {
      final v = _num(m.group(1));
      if (v != null && v >= 5) nums.add(v);
    }
    final uniq = nums.toSet().toList();
    bool near(double a, double b, [double tol = 0.011]) => (a - b).abs() <= tol;

    double? price = _num(_g(_re(r'UNIT\s*PRICE[^0-9]{0,20}(\d{1,2}[.,]\d{2,3})').firstMatch(flat))) ??
        _num(_g(_re(r'(\d[.,]\d{2,3})\s*(?:AED)?\s*/\s*(?:L|LTR|LITRE)\b').firstMatch(flat))) ??
        _num(_g(_re(r'(?:PRICE|RATE)[^0-9]{0,16}(\d[.,]\d{2,3})').firstMatch(flat)));
    if (price != null && (price < 1 || price > 6)) price = null;

    final row = _re(r'(SPECIAL|SUPER|E[\s-]?PLUS|DIESEL|PETROL|GASOLINE)[^0-9]{0,12}(\d{1,3}[.,]\d{2,3})\s+(?:AED\s*)?(\d{1,4}[.,]\d{2})').firstMatch(flat);
    final rowLitres = _num(_g(row, 2)), rowAmount = _num(_g(row, 3));
    final labelled = _re(r'(?<!SUB\s?)TOTAL\s*(?:AMOUNT)?\s*:?[^0-9]{0,24}?(\d{1,4}(?:[.,]\d{2})?)(?![\d.,%])')
        .allMatches(flat).map((m) => _num(m.group(1))).whereType<double>().toList();
    double? vat = _num(_g(_re(r'\bVAT(?!\s*(?:RATE|REG|NO|%|\d))\s*(?:AMOUNT)?\s*:?\s*(?:AED)?\s*(\d{1,3}[.,]\d{2})(?!\s*%)').firstMatch(flat)));
    double? litres, total, exVat = rowAmount;

    // litres × price = total
    if (price != null) {
      final ls = {...uniq, if (rowLitres != null) rowLitres}.where((x) => x >= 1 && x <= 250);
      (double, double, int, double)? best;
      for (final l in ls) {
        for (final t in uniq.where((x) => x >= 3 && x <= 3000 && x > l)) {
          final err = (l * price - t).abs();
          if (err > (t * 0.003 > 0.06 ? t * 0.003 : 0.06)) continue;
          final rank = (labelled.contains(t) ? 0 : 2) + (l == rowLitres ? 0 : 1);
          if (best == null || rank < best.$3 || (rank == best.$3 && err < best.$4)) best = (l, t, rank, err);
        }
      }
      if (best != null) { litres = best.$1; total = best.$2; r.consistent = true; }
    }
    // amount + 5% VAT = total
    if (total == null || exVat == null || vat == null) {
      (double, double, double, int)? tri;
      for (final a in uniq.where((x) => x >= 2)) {
        for (final v in uniq.where((x) => x > 0 && x < 300)) {
          if ((a * 0.05 - v).abs() > 0.06) continue;
          final t = double.parse((a + v).toStringAsFixed(2));
          if (!uniq.any((x) => near(x, t))) continue;
          final rank = labelled.any((x) => near(x, t)) ? 0 : 1;
          if (tri == null || rank < tri.$4 || (rank == tri.$4 && t > tri.$3)) tri = (a, v, t, rank);
        }
      }
      if (tri != null && (total == null || near(tri.$3, total, 0.02))) {
        total ??= tri.$3; exVat ??= tri.$1; vat ??= tri.$2;
      }
    }
    // price not next to its label: price × litres = the total confirmed above
    if (price == null && total != null) {
      (double, double, int, double)? g;
      for (final pc in uniq.where((x) => x >= 1.5 && x <= 5)) {
        for (final l in {...uniq, if (rowLitres != null) rowLitres}.where((x) => x >= 1 && x <= 250 && x != pc)) {
          final err = (l * pc - total).abs();
          if (err > (total * 0.003 > 0.06 ? total * 0.003 : 0.06)) continue;
          final rank = l == rowLitres ? 0 : 1;
          if (g == null || rank < g.$3 || (rank == g.$3 && err < g.$4)) g = (pc, l, rank, err);
        }
      }
      if (g != null) { price = g.$1; litres = g.$2; r.consistent = exVat != null && vat != null; }
    }
    if (total == null && labelled.isNotEmpty) {
      final counts = <double, int>{};
      for (final x in labelled) { counts[x] = (counts[x] ?? 0) + 1; }
      total = (counts.entries.toList()..sort((a, b) => b.value != a.value ? b.value.compareTo(a.value) : b.key.compareTo(a.key))).first.key;
    }
    if (total == null) {
      final aed = _re(r'AED\s*(\d{1,4}(?:[.,]\d{2})?)(?![\d.,])').allMatches(flat).map((m) => _num(m.group(1))).whereType<double>().toList();
      if (aed.isNotEmpty) total = aed.reduce((a, b) => a > b ? a : b);
    }
    litres ??= rowLitres ??
        _num(_g(_re(r'(\d{1,3}[.,]\d{1,3})\s*(?:L\b|LTR|LTRS|LITRES?|LITERS?)').firstMatch(flat))) ??
        _num(_g(_re(r'(?:VOLUME|QTY|QUANTITY)[^0-9]{0,16}(\d{1,3}[.,]\d{1,3})').firstMatch(flat)));
    if (litres == null && total != null && price != null && price > 0) litres = double.parse((total / price).toStringAsFixed(2));
    if (price == null && litres != null && total != null && litres > 0) price = double.parse((total / litres).toStringAsFixed(2));
    r..litres = litres..price = price..total = total..exVat = exVat..vat = vat;

    // Date (dd/MM/yyyy) and time (4:10 PM)
    final dm = _re(r'DATE\s*:?\s*(\d{1,2})[/\-.](\d{1,2})[/\-.](\d{2,4})').firstMatch(flat) ??
        RegExp(r'\b(\d{1,2})[/\-.](\d{1,2})[/\-.](20\d{2}|\d{2})\b').firstMatch(flat);
    if (dm != null) {
      var y = int.parse(dm.group(3)!); if (y < 100) y += 2000;
      final d = int.parse(dm.group(1)!), mo = int.parse(dm.group(2)!);
      final tm = _re(r'TIME\s*:?\s*(\d{1,2})[:.](\d{2})\s*(AM|PM)?').firstMatch(flat) ??
          _re(r'\b(\d{1,2}):(\d{2})(?::\d{2})?\s*(AM|PM)?\b').firstMatch(flat);
      var h = 12, mi = 0;
      if (tm != null) {
        h = int.parse(tm.group(1)!); mi = int.parse(tm.group(2)!);
        if (tm.group(3) == 'PM' && h < 12) h += 12;
        if (tm.group(3) == 'AM' && h == 12) h = 0;
      }
      if (mo >= 1 && mo <= 12 && d >= 1 && d <= 31 && h < 24 && mi < 60) {
        final w = DateTime(y, mo, d, h, mi);
        if (w.isBefore(DateTime.now().add(const Duration(hours: 1))) && w.isAfter(DateTime.now().subtract(const Duration(days: 60)))) r.when = w;
      }
    }

    // Identifiers
    final vatReg = _g(_re(r'VAT\s*REG(?:ISTRATION)?\s*(?:NO)?\s*:?\s*(\d{15})').firstMatch(flat));
    final payment = _g(_re(r'PAYMENT\s*TRANS(?:ACTION)?\s*(?:NO)?\s*:?\s*(\d{6,})').firstMatch(flat));
    r.receiptNo = _g(_re(r'SALE\s*TRANS(?:ACTION)?\s*(?:NO)?\s*:?\s*(\d{10,})').firstMatch(flat)) ??
        _g(_re(r'(?:RECEIPT|INVOICE|BILL|TRANS(?:ACTION)?)\s*(?:NO|NUMBER|#)\s*[:.#]?\s*([A-Z-]*\d[A-Z0-9-]{3,})').firstMatch(flat));
    if (r.receiptNo == null) {
      for (final m in RegExp(r'\b\d{16,22}\b').allMatches(flat)) {
        if (m.group(0) != vatReg && m.group(0) != payment) { r.receiptNo = m.group(0); break; }
      }
    }
    var pm = _re(r'\b([A-Z]{1,2})\s*[-\s]\s*(DXB|AUH|SHJ|AJM|RAK|FUJ|UAQ)\s*[-\s]\s*(\d{1,5})\b').firstMatch(flat);
    if (pm != null) {
      r.plate = '${pm.group(2)} ${pm.group(1)} ${pm.group(3)}';
    } else {
      pm = _re(r'\b(DXB|AUH|SHJ|AJM|RAK|FUJ|UAQ)\s*[-\s]\s*([A-Z]{1,2})\s*[-\s]\s*(\d{1,5})\b').firstMatch(flat);
      if (pm != null) r.plate = '${pm.group(1)} ${pm.group(2)} ${pm.group(3)}';
    }
    final g = row?.group(1) ?? flat;
    if (_re(r'SUPER|\b98\b').hasMatch(g)) {
      r.grade = 'Super98';
    } else if (_re(r'SPECIAL|\b95\b').hasMatch(g)) {
      r.grade = 'Special95';
    } else if (_re(r'E[\s-]?PLUS|\b91\b').hasMatch(g)) {
      r.grade = 'EPlus91';
    } else if (g.contains('DIESEL')) {
      r.grade = 'Diesel';
    }
    final st = _re(r'\b(ENOC|EPPCO|ADNOC|EMARAT)\b').firstMatch(flat)?.group(1);
    r.siteNo = _g(_re(r'\bSITE\s*(?:NO)?\s*:?\s*(\d{2,6})').firstMatch(flat));
    if (st != null) r.station = r.siteNo == null ? st : '$st site ${r.siteNo}';
    r.authCode = _g(_re(r'AUTH(?:ORI[SZ]ATION)?\s*CODE\s*:?\s*([A-Z0-9]{4,10})').firstMatch(flat));
    final cm = _re(r'CUSTOMER\b(.{0,120}?)\bVEHICLE\b').firstMatch(flat);
    if (cm != null) {
      final words = cm.group(1)!.replaceAll(_re(r'\b(CUSTOMER|CODE|NAME|NO)\b|[:\d]'), ' ').replaceAll(RegExp(r'\s+'), ' ').trim();
      if (words.length >= 3) r.customer = words;
    }
    if (r.customer == null && flat.contains('TARAHUM')) r.customer = 'TARAHUM CHARITY FOUNDATION';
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
  bool _own = false;   // v0.12: paid from my own pocket
  DateTime _when = DateTime.now();
  bool _saving = false;
  Map<String, dynamic>? _vehicle;     // the car this bill is for (matched by the plate on the receipt)
  String? _plateWarning;

  @override
  void initState() {
    super.initState();
    final v = AppState.I.vehicles.firstOrNull;
    if (v != null) _grade = v['fuelGrade'] as String? ?? _grade;
    final p = AppState.I.price(_grade);
    if (p != null) _price.text = p.toStringAsFixed(2);
    WidgetsBinding.instance.addPostFrameCallback((_) => _scan());
  }

  bool _aiReading = false, _aiRead = false;

  /// v0.13.5: Tarahum AI reads the bill photo on the server (a few seconds) and corrects what the phone read.
  Future<void> _aiCheck(String path) async {
    setState(() { _aiReading = true; _aiRead = false; });
    try {
      final r = Map<String, dynamic>.from(await Api.multipart('/api/ai/read-receipt', {}, path, field: 'photo').timeout(const Duration(seconds: 40)) as Map);
      if (!mounted || r['ok'] != true) return;
      double? n(String k) => (r[k] as num?)?.toDouble();
      final l = n('litres'), pr = n('pricePerLitre'), t = n('totalAed');
      setState(() {
        if (l != null) _litres.text = l.toStringAsFixed(2);
        if (pr != null) _price.text = pr.toStringAsFixed(2);
        if (t != null) _total.text = t.toStringAsFixed(2);
        if ((r['receiptNo'] ?? '') != '') _no.text = r['receiptNo'] as String;
        if ((r['station'] ?? '') != '' && _station.text.trim().isEmpty) _station.text = r['station'] as String;
        final g = r['grade'] as String?;
        if (g != null) {
          final u = g.toUpperCase();
          _grade = u.contains('98') || u.contains('SUPER') ? 'Super98' : u.contains('91') || u.contains('PLUS') ? 'EPlus91'
              : u.contains('DIESEL') ? 'Diesel' : u.contains('95') || u.contains('SPECIAL') ? 'Special95' : _grade;
        }
        final w = DateTime.tryParse('${r['dateTime'] ?? ''}'.replaceAll(' ', 'T'));
        if (w != null && w.isBefore(DateTime.now().add(const Duration(hours: 1)))) _when = w;
        _aiRead = true;
      });
    } catch (_) {
      // no AI or no connection: the phone's own reading stays
    } finally {
      if (mounted) setState(() => _aiReading = false);
    }
  }

  Future<void> _scan() async {
    // Scan with the camera or choose a photo already on the phone
    final res = await scanPaper(context, 'Fuel receipt');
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
      // ENOC prints the plate of the car linked to the fuel card: pick that car, or warn if it isn't one of yours
      _plateWarning = null;
      unawaited(_aiCheck(path));
      final num = ReceiptParse.plateNumber(p.plate);
      if (num.isNotEmpty && AppState.I.vehicles.isNotEmpty) {
        final match = AppState.I.vehicles.where((v) => ReceiptParse.plateNumber('${v['plateNumber']}') == num).firstOrNull;
        if (match != null) {
          _vehicle = Map<String, dynamic>.from(match);
        } else {
          _plateWarning = 'This receipt is for vehicle ${p.plate}, which is not your registered car. It will be flagged for checking.';
        }
      }
    });
  }

  double? _d(TextEditingController c) => double.tryParse(c.text.replaceAll(',', '.'));

  // v0.14.0 (agreed 24 Dec 2026): an odometer photo at every fill - it is what makes the fuel statement correct
  OdometerCapture? _odoCap;
  Future<void> _takeOdometer() async {
    final v = _vehicle ?? AppState.I.vehicles.firstOrNull;
    if (v == null) return;
    final cap = await captureOdometer(context, title: 'Fuel bill: odometer', vehicle: Map<String, dynamic>.from(v));
    if (cap == null || !mounted) return;
    setState(() { _odoCap = cap; _odo.text = cap.confirmed.toStringAsFixed(0); });
  }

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
    if (_odoCap == null && (_d(_odo) ?? 0) <= 0) {
      snack(context, 'Take a photo of the odometer first. It is needed for your fuel statement.', error: true);
      return;
    }
    setState(() => _saving = true);
    final v = _vehicle ?? AppState.I.vehicles.firstOrNull;
    final card = _own ? null : AppState.I.cards.firstOrNull;
    final pos = await TripService.currentPosition();
    final p = _parsed;
    final edited = p == null || p.litres != litres || p.total != total || (p.price != null && p.price != price);
    final dbx = await LocalDb.db;
    if (_odoCap != null && v != null) {
      final c = _odoCap!;
      await dbx.insert('readings', {
        'id': uuid.v4(), 'vehicle_id': v['id'], 'kind': 'FuelFill', 'captured_utc': DateTime.now().toUtc().toIso8601String(),
        'lat': pos?.latitude, 'lng': pos?.longitude, 'ocr_value': c.ocrValue, 'ocr_conf': c.confidenceName, 'ocr_texts': c.textsJson,
        'expected': c.expected, 'confirmed': c.confirmed, 'photo_path': c.photoPath, 'synced': 0, 'photo_synced': 0,
      });
    }
    await dbx.insert('receipts', {
      'id': uuid.v4(), 'vehicle_id': v?['id'], 'card_id': card?['id'], 'receipt_no': _no.text.trim().isEmpty ? null : _no.text.trim(),
      'station': _station.text.trim().isEmpty ? null : _station.text.trim(), 'receipt_utc': _when.toUtc().toIso8601String(), 'grade': _grade,
      'litres': litres, 'price': price ?? (total / litres), 'total': total, 'full_tank': _full ? 1 : 0, 'personal': _own ? 1 : 0, 'odometer': _d(_odo),
      'lat': pos?.latitude, 'lng': pos?.longitude, 'ocr_text': _ocrText, 'edited': edited ? 1 : 0, 'photo_path': _photo,
      'synced': 0, 'photo_synced': 0,
    });
    if (mounted) {
      await AppState.I.refreshPending();
      if (!mounted) return;
      snack(context, _own ? 'Fuel bill saved as paid from your own pocket. It will be sent to the office.' : 'Fuel bill saved and taken off your card balance. It will be sent to the office.');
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
              if (_aiReading)
                const Padding(padding: EdgeInsets.only(top: 6), child: Row(children: [
                  SizedBox(width: 14, height: 14, child: CircularProgressIndicator(strokeWidth: 2)), SizedBox(width: 8),
                  Expanded(child: Text('Tarahum AI is reading the bill…', style: TextStyle(color: Brand.primary, fontSize: 13, fontWeight: FontWeight.w600))),
                ]))
              else if (_aiRead)
                const Padding(padding: EdgeInsets.only(top: 6), child: Row(children: [
                  TarahumAiChip(), SizedBox(width: 8),
                  Expanded(child: Text('Read by Tarahum AI. Check and correct if needed.', style: TextStyle(color: Brand.ink2, fontSize: 13))),
                ])),
              if (_parsed?.consistent == true) ...[
                const SizedBox(height: 6),
                const Row(children: [
                  Icon(Icons.verified_outlined, color: Brand.ok, size: 18), SizedBox(width: 6),
                  Expanded(child: Text('Litres × price = total on the receipt ✓', style: TextStyle(color: Brand.ok, fontSize: 13, fontWeight: FontWeight.w600))),
                ]),
              ],
              if (_parsed?.plate != null && _plateWarning == null) ...[
                const SizedBox(height: 4),
                Text('Vehicle on receipt: ${_parsed!.plate}', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
              ],
              if (_plateWarning != null) ...[
                const SizedBox(height: 8),
                Container(
                  padding: const EdgeInsets.all(10),
                  decoration: BoxDecoration(color: Brand.warn.withOpacity(.08), borderRadius: BorderRadius.circular(10)),
                  child: Row(children: [
                    const Icon(Icons.warning_amber_rounded, color: Brand.warn), const SizedBox(width: 8),
                    Expanded(child: Text(_plateWarning!, style: const TextStyle(color: Brand.warn, fontSize: 13))),
                  ]),
                ),
              ],
              const SizedBox(height: 16),
              Row(children: [
                Expanded(child: TextField(controller: _litres, keyboardType: const TextInputType.numberWithOptions(decimal: true), inputFormatters: numFmt, decoration: InputDecoration(labelText: tr('Litres')))),
                const SizedBox(width: 10),
                Expanded(child: TextField(controller: _price, keyboardType: const TextInputType.numberWithOptions(decimal: true), inputFormatters: numFmt, decoration: InputDecoration(labelText: tr('AED / litre')))),
              ]),
              const SizedBox(height: 10),
              TextField(controller: _total, keyboardType: const TextInputType.numberWithOptions(decimal: true), inputFormatters: numFmt,
                  style: const TextStyle(fontSize: 20, fontWeight: FontWeight.w700), decoration: InputDecoration(labelText: tr('Total (AED)'))),
              SwitchListTile(contentPadding: EdgeInsets.zero, value: _own, onChanged: (v) => setState(() => _own = v),
                  title: const Text('Paid from my own pocket'),
                  subtitle: const Text('Counts as your own fuel: it covers your personal km on your fuel statement.')),
              if (!_own) _balanceAfter(),
              const SizedBox(height: 10),
              DropdownButtonFormField<String>(value: _grade, decoration: InputDecoration(labelText: tr('Fuel')),
                  items: gradeNames.entries.map((e) => DropdownMenuItem(value: e.key, child: Text(e.value))).toList(),
                  onChanged: (g) => setState(() => _grade = g ?? _grade)),
              const SizedBox(height: 10),
              TextField(controller: _station, decoration: InputDecoration(suffixIcon: MicButton(controller: _station), labelText: tr('Station'))),
              const SizedBox(height: 10),
              TextField(controller: _no, decoration: InputDecoration(labelText: tr('Receipt number'))),
              const SizedBox(height: 10),
              // v0.14.0: odometer photo (required)
              Container(
                padding: const EdgeInsets.all(12),
                decoration: BoxDecoration(color: _odoCap == null ? const Color(0xFFFFFBEB) : const Color(0xFFECFDF5), borderRadius: BorderRadius.circular(12),
                    border: Border.all(color: _odoCap == null ? const Color(0xFFFDE68A) : const Color(0xFFA7F3D0))),
                child: Row(children: [
                  Icon(_odoCap == null ? Icons.speed : Icons.check_circle, color: _odoCap == null ? Brand.warn : Brand.ok),
                  const SizedBox(width: 10),
                  Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Text(_odoCap == null ? 'Odometer photo (required)' : 'Odometer: ${_odo.text} km', style: const TextStyle(fontWeight: FontWeight.w700)),
                    const Text('Needed for your fuel statement: km driven since your last reading.', style: TextStyle(color: Brand.ink2, fontSize: 12)),
                  ])),
                  TextButton(onPressed: _takeOdometer, child: Text(_odoCap == null ? 'Take photo' : 'Retake')),
                ]),
              ),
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
