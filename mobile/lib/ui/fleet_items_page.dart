import 'package:flutter/services.dart';
import 'package:ft_vision/ft_vision.dart';
// Items at a stop (v0.12, points 10 to 16): the team photographs the items, the AI groups and counts them and suggests
// the condition, and the driver confirms with taps (count + / -, New, Excellent, Good or Rejected, and a reason for a
// rejection, spoken). Without the AI service the team picks the kind of item with one tap. No typing.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'dart:io';
import 'package:flutter/material.dart' hide Text;
import 'package:image_picker/image_picker.dart';
import 'package:uuid/uuid.dart';
import '../api.dart';
import '../fleet_service.dart';
import '../i18n.dart';
import 'hold_to_talk.dart';
import 't.dart';
import 'theme.dart';
import 'live_item_camera.dart';

const _conditions = [('New', Brand.ok), ('Excellent', Brand.primary), ('Good', Brand.gold)];
/// Why an item was rejected (agreed 20 Dec 2026).
const _reasons = [('Damaged', 'Damaged'), ('NotWorking', 'Not working'), ('TooOld', 'Too old'), ('NotFitToDistribute', 'Not suitable'), ('Other', 'Other reason')];
/// The kinds of item the driver taps (same list as the server, which adds the Arabic name).
const _kinds = <(String, String)>[
  ('Sofa', 'كنبة'), ('Chair', 'كرسي'), ('Table', 'طاولة'), ('Bed', 'سرير'), ('Mattress', 'مرتبة'), ('Cupboard', 'خزانة'),
  ('Wardrobe', 'دولاب'), ('TV', 'تلفزيون'), ('Fridge', 'ثلاجة'), ('Washing machine', 'غسالة'), ('Cooker', 'طباخ'),
  ('Microwave', 'ميكروويف'), ('Air conditioner', 'مكيف'), ('Fan', 'مروحة'), ('Carpet', 'سجادة'), ('Curtains', 'ستائر'),
  ('Clothes', 'ملابس'), ('Shoes', 'أحذية'), ('Bags', 'حقائب'), ('Toys', 'ألعاب'), ('Books', 'كتب'), ('Kitchen items', 'أدوات مطبخ'),
  ('Plates', 'صحون'), ('Cups', 'أكواب'), ('Electronics', 'أجهزة إلكترونية'), ('Bicycle', 'دراجة'), ('Boxes', 'صناديق'), ('Other', 'أخرى'),
];

class FleetItemsPage extends StatefulWidget {
  final Map<String, dynamic> job;
  const FleetItemsPage({super.key, required this.job});
  @override
  State<FleetItemsPage> createState() => _FleetItemsPageState();
}

class _FleetItemsPageState extends State<FleetItemsPage> {
  List<Map<String, dynamic>> _items = [];
  bool _loading = true;
  bool _aiReady = true;

  String get _jobId => widget.job['id'] as String;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try { _items = await FleetService.I.items(_jobId); } catch (e) { if (mounted) snack(context, e.toString(), error: true); }
    if (mounted) setState(() => _loading = false);
  }

  /// Photos waiting to be read by Tarahum AI (taken quickly one after another; read in the background, 3 at a time).
  final List<_Pending> _pending = [];
  int _running = 0;

  /// The camera opens again right after each photo, so the driver takes all photos quickly; close the camera when done.
  Future<void> _photo() async {
    // v0.13.14: iPhone: native live camera (items named on the phone at once, Tarahum AI adds brand / condition / value)
    if (Platform.isIOS && Api.baseUrl != null) {
      try {
        await FtVision.scanItems(baseUrl: Api.baseUrl!, token: Api.tokens.$1 ?? '', lang: AppLang.code.value, onShot: (path, title) {
          if (!mounted) return;
          setState(() => _pending.add(_Pending(path, const Uuid().v4(), focus: title)));
          _pump();
        });
        return;
      } catch (e) {
        if (mounted) snack(context, e is PlatformException ? (e.message ?? '$e') : '$e', error: true);
      }
    }
    // v0.13.13: live camera with Tarahum AI (stays open; tap an item to capture just that item)
    try {
      await Navigator.push(context, MaterialPageRoute(builder: (_) => LiveItemCamera(onShot: (path) {
        if (!mounted) return;
        setState(() => _pending.add(_Pending(path, const Uuid().v4())));
        _pump();
      })));
      return;
    } catch (_) {/* no camera: the system camera below */}
    while (mounted) {
      final x = await ImagePicker().pickImage(source: ImageSource.camera, maxWidth: 1600, maxHeight: 1600, imageQuality: 72);
      if (x == null) break;
      setState(() => _pending.add(_Pending(x.path, const Uuid().v4())));
      _pump();
    }
  }

  void _pump() {
    while (_running < 3) {
      _Pending? next;
      for (final p in _pending) { if (p.state == 'waiting') { next = p; break; } }
      if (next == null) { if (mounted) setState(() {}); return; }
      next.state = 'reading';
      _running++;
      unawaited(_read(next).whenComplete(() { _running--; if (mounted) setState(() {}); _pump(); }));
    }
    if (mounted) setState(() {});
  }

  Future<void> _read(_Pending p) async {
    try {
      (bool, List<Map<String, dynamic>>, String?) r;
      try {
        r = await FleetService.I.itemPhoto(_jobId, p.path, p.photoId, focus: p.focus);
      } catch (_) {
        await Future.delayed(const Duration(seconds: 2));
        r = await FleetService.I.itemPhoto(_jobId, p.path, p.photoId, focus: p.focus);   // same photo id: stored once
      }
      _aiReady = r.$1;
      if (!mounted) return;
      setState(() {
        final ids = _items.map((e) => e['id']).toSet();
        _items.addAll(r.$2.where((e) => !ids.contains(e['id'])));
        _pending.remove(p);
      });
      if (r.$3 != null) snack(context, r.$3!, error: true);
    } catch (e) {
      if (mounted) setState(() { p.state = 'failed'; p.error = e.toString(); });
    }
  }

  /// Everything not rejected and not yet checked: marked as checked in one tap (after the driver has looked at the list).
  Future<void> _confirmAll() async {
    for (final i in _items.where((i) => i['confirmed'] != true).toList()) {
      await _change(i, {'confirmed': true});
    }
    if (mounted) snack(context, tr('All items confirmed.'));
  }

  Widget _pendingRow() => SizedBox(
        height: 96,
        child: ListView(scrollDirection: Axis.horizontal, children: [
          for (final p in _pending)
            Padding(
              padding: const EdgeInsetsDirectional.only(end: 8),
              child: Stack(children: [
                ClipRRect(borderRadius: BorderRadius.circular(12), child: Image.file(File(p.path), width: 86, height: 86, fit: BoxFit.cover)),
                Positioned.fill(child: Container(
                  decoration: BoxDecoration(color: Colors.black.withOpacity(.45), borderRadius: BorderRadius.circular(12)),
                  child: Center(child: p.state == 'failed'
                      ? IconButton(onPressed: () { setState(() => p.state = 'waiting'); _pump(); }, icon: const Icon(Icons.refresh, color: Colors.white))
                      : Column(mainAxisSize: MainAxisSize.min, children: [
                          const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2, color: Colors.white)),
                          const SizedBox(height: 4),
                          Text(p.state == 'waiting' ? tr('Waiting') : '✦ ${tr('Reading')}', style: const TextStyle(color: Colors.white, fontSize: 11, fontWeight: FontWeight.w700)),
                        ])),
                )),
              ]),
            ),
        ]),
      );

  Future<void> _change(Map<String, dynamic> item, Map<String, dynamic> change) async {
    final i = _items.indexOf(item);
    try {
      final r = await FleetService.I.updateItem(item['id'], change);
      if (mounted) setState(() => _items[i] = r);
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    }
  }

  Future<void> _add(String kind) async {
    try {
      final r = await FleetService.I.addItem(_jobId, {'category': kind, 'count': 1, 'condition': 'Good'});
      if (mounted) setState(() => _items.add(r));
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    }
  }

  Future<void> _delete(Map<String, dynamic> item) async {
    final ok = await showDialog<bool>(context: context, builder: (c) => AlertDialog(
      title: const Text('Remove this group?'),
      actions: [TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Keep')),
        FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Remove'))],
    ));
    if (ok != true) return;
    try {
      await FleetService.I.deleteItem(item['id']);
      if (mounted) setState(() => _items.remove(item));
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    }
  }

  Future<String?> _chooseKind() => showModalBottomSheet<String>(context: context, useSafeArea: true, isScrollControlled: true,
      builder: (c) => SingleChildScrollView(padding: const EdgeInsets.all(16), child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        const Text('What kind of item?', style: TextStyle(fontWeight: FontWeight.w800, fontSize: 17)),
        const SizedBox(height: 12),
        Wrap(spacing: 8, runSpacing: 8, children: [
          for (final k in _kinds) ActionChip(label: Text(AppLang.isAr ? k.$2 : k.$1), onPressed: () => Navigator.pop(c, k.$1)),
        ]),
      ])));

  Future<void> _pickKind() async {
    final k = await _chooseKind();
    if (k != null) await _add(k);
  }

  @override
  Widget build(BuildContext context) {
    final collected = _items.where((i) => i['condition'] != 'Rejected').fold<int>(0, (s, i) => s + ((i['count'] as num?)?.toInt() ?? 0));
    final rejected = _items.where((i) => i['condition'] == 'Rejected').fold<int>(0, (s, i) => s + ((i['count'] as num?)?.toInt() ?? 0));
    final toConfirm = _items.where((i) => i['confirmed'] != true).length;
    return Scaffold(
      appBar: AppBar(title: Text('${widget.job['donorName']}')),
      body: _loading
          ? const Center(child: CircularProgressIndicator())
          : ListView(padding: const EdgeInsets.fromLTRB(16, 8, 16, 120), children: [
              Panel(child: Row(children: [
                _num('$collected', 'items collected', Brand.ok),
                _num('$rejected', 'rejected', Brand.bad),
                _num('$toConfirm', 'to check', Brand.warn),
              ])),
              const SizedBox(height: 12),
              if (_pending.isNotEmpty) ...[
                Row(children: [
                  const TarahumAiChip(),
                  const SizedBox(width: 8),
                  Expanded(child: Text('${tr('Reading photos')}: ${_pending.length}. ${tr('You can keep taking photos.')}',
                      style: const TextStyle(color: Brand.ink2, fontSize: 13))),
                ]),
                const SizedBox(height: 8),
                _pendingRow(),
                const SizedBox(height: 12),
              ],
              if (_items.isNotEmpty && toConfirm > 0 && _pending.isEmpty) ...[
                FilledButton.tonalIcon(onPressed: _confirmAll, icon: const Icon(Icons.done_all),
                    label: Text('${tr('Checked the list - confirm all')} ($toConfirm)')),
                const SizedBox(height: 12),
              ],
              if (_items.isEmpty && _pending.isEmpty)
                const Panel(child: Text('Take photos of all the items, one after another: the camera opens again after each photo. Tarahum AI reads them in the background. Then check the list and confirm.',
                    style: TextStyle(color: Brand.ink2))),
              ..._items.map(_card),
              const SizedBox(height: 8),
              OutlinedButton.icon(onPressed: _pickKind, icon: const Icon(Icons.add), label: const Text('Add a group by hand')),
            ]),
      bottomNavigationBar: SafeArea(child: Padding(
        padding: const EdgeInsets.fromLTRB(16, 8, 16, 12),
        child: Row(children: [
          Expanded(child: FilledButton.icon(
            style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(56)),
            onPressed: _photo,
            icon: const Icon(Icons.photo_camera),
            label: Text(_items.isEmpty && _pending.isEmpty ? 'Take photos of the items' : 'More photos'),
          )),
          const SizedBox(width: 10),
          OutlinedButton(style: OutlinedButton.styleFrom(minimumSize: const Size(96, 56)), onPressed: () => Navigator.pop(context, true), child: const Text('Done')),
        ]),
      )),
    );
  }

  Widget _num(String v, String l, Color c) => Expanded(child: Column(children: [
        Text(v, style: TextStyle(fontSize: 22, fontWeight: FontWeight.w800, color: c)),
        Text(l, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
      ]));

  /// Item photos, loaded once with the sign-in (shown small in the list).
  final Map<String, Future<List<int>>> _thumbs = {};
  Widget _thumb(Map<String, dynamic> i) {
    if (i['hasPhoto'] != true) {
      return Container(width: 64, height: 64, decoration: BoxDecoration(color: Brand.line, borderRadius: BorderRadius.circular(10)),
          child: const Icon(Icons.inventory_2_outlined, color: Brand.ink2));
    }
    final f = _thumbs.putIfAbsent(i['photoId'] as String? ?? i['id'] as String, () => Api.bytes('/api/fleet/photo/item/${i['id']}'));
    return ClipRRect(borderRadius: BorderRadius.circular(10), child: SizedBox(width: 64, height: 64, child: FutureBuilder<List<int>>(
      future: f,
      builder: (_, snap) => snap.hasData ? Image.memory(Uint8List.fromList(snap.data!), fit: BoxFit.cover)
          : Container(color: Brand.line),
    )));
  }

  /// v0.13.10: for an item Tarahum AI could not identify, the team adds a description and an estimated value (0 if unknown).
  Future<void> _details(Map<String, dynamic> i) async {
    final d = TextEditingController(text: '${i['description'] ?? ''}');
    final v = TextEditingController(text: (i['unitValueLowAed'] as num?)?.toStringAsFixed(0) ?? '');
    final ok = await showDialog<bool>(context: context, builder: (ctx) => AlertDialog(
      title: Text(tr('Item details')),
      content: Column(mainAxisSize: MainAxisSize.min, children: [
        TextField(controller: d, maxLines: 2, decoration: InputDecoration(labelText: tr('Description (what it is, brand, size)'))),
        const SizedBox(height: 10),
        TextField(controller: v, keyboardType: const TextInputType.numberWithOptions(decimal: true),
            decoration: InputDecoration(labelText: tr('Estimated value of one (AED)'), helperText: tr('Put 0 if you don\'t know the price'))),
      ]),
      actions: [
        TextButton(onPressed: () => Navigator.pop(ctx, false), child: Text(tr('Cancel'))),
        FilledButton(onPressed: () => Navigator.pop(ctx, true), child: Text(tr('Save'))),
      ],
    ));
    if (ok != true) return;
    final val = double.tryParse(v.text.trim().replaceAll(',', '')) ?? 0;
    await _change(i, {'description': d.text.trim(), 'unitValueLowAed': val, 'unitValueHighAed': val, 'confirmed': true});
  }

  /// One row of the list (v0.13.1): photo, name, details, condition %, price, Accepted / Rejected, reason, and "Does it work?".
  Widget _card(Map<String, dynamic> i) {
    final cond = i['condition'] as String? ?? 'Good';
    final rejected = cond == 'Rejected';
    final title = AppLang.isAr ? (i['categoryAr'] ?? i['category']) : i['category'];
    final desc = AppLang.isAr ? (i['descriptionAr'] ?? i['description']) : i['description'];
    final count = (i['count'] as num?)?.toInt() ?? 0;
    final electrical = i['isElectrical'] == true;
    final working = i['workingStatus'] as String?;
    final value = (i['valueLowAed'] as num?)?.toDouble() ?? 0;
    final score = i['aiScore'] as num?;
    return Padding(
      padding: const EdgeInsets.only(bottom: 12),
      child: Panel(
        padding: const EdgeInsets.all(12),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            _thumb(i),
            const SizedBox(width: 12),
            Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              InkWell(
                // v0.13.10: only an item Tarahum AI could not identify is named and priced by the team
                onTap: i['byAi'] == true && i['category'] != 'Item' ? null : () async { final k = await _chooseKind(); if (k != null) await _change(i, {'category': k}); },
                child: Row(children: [
                  Flexible(child: Text(i['category'] == 'Item' ? tr('Tap to choose the kind of item') : '$count × ${title ?? ''}',
                      style: TextStyle(fontWeight: FontWeight.w800, fontSize: 16, color: i['category'] == 'Item' ? Brand.primary : Brand.ink))),
                  if (!(i['byAi'] == true && i['category'] != 'Item')) ...[const SizedBox(width: 4), const Icon(Icons.edit_outlined, size: 15, color: Brand.ink2)],
                ]),
              ),
              if ((desc ?? '') != '') Text('$desc', style: const TextStyle(color: Brand.ink2, fontSize: 13)),
              if ((i['size'] ?? '') != '') Text('${i['size']}', style: const TextStyle(color: Brand.ink2, fontSize: 12.5)),
              const SizedBox(height: 4),
              Wrap(spacing: 6, runSpacing: 4, crossAxisAlignment: WrapCrossAlignment.center, children: [
                if (score != null) Text('${tr('Condition')} ${score.round()}%', style: const TextStyle(fontWeight: FontWeight.w700, fontSize: 12.5)),
                Text(rejected ? tr('No value') : value > 0 ? '${value.toStringAsFixed(0)} AED' : (electrical && working != 'Works' ? tr('0 AED until tested') : '—'),
                    style: TextStyle(fontWeight: FontWeight.w700, fontSize: 12.5, color: rejected ? Brand.bad : Brand.ok)),
                if (i['byAi'] == true) const TarahumAiChip(),
              ]),
            ])),
            IconButton(onPressed: () => _delete(i), icon: const Icon(Icons.delete_outline, color: Brand.ink2)),
          ]),
          if (!(i['byAi'] == true && i['category'] != 'Item') && !rejected)
            Padding(
              padding: const EdgeInsets.only(top: 6),
              child: OutlinedButton.icon(
                onPressed: () => _details(i),
                icon: const Icon(Icons.edit_note, size: 18),
                label: Text(tr('Add description and estimated value')),
              ),
            ),
          if (i['suggestReject'] == true && !rejected)
            Padding(padding: const EdgeInsets.only(top: 6), child: Text('The photo suggests these may not be fit to collect. Check them.',
                style: const TextStyle(color: Brand.bad, fontWeight: FontWeight.w600, fontSize: 13))),
          const SizedBox(height: 10),
          Row(children: [
            Expanded(child: DropdownButtonFormField<bool>(
              value: !rejected,
              decoration: InputDecoration(labelText: tr('Decision'), isDense: true, border: const OutlineInputBorder()),
              items: [
                DropdownMenuItem(value: true, child: Text(tr('Accepted'), style: const TextStyle(color: Brand.ok, fontWeight: FontWeight.w700))),
                DropdownMenuItem(value: false, child: Text(tr('Rejected'), style: const TextStyle(color: Brand.bad, fontWeight: FontWeight.w700))),
              ],
              onChanged: (v) => v == null ? null : _change(i, {'accepted': v, 'confirmed': true}),
            )),
            const SizedBox(width: 10),
            IconButton.filledTonal(onPressed: count > 1 ? () => _change(i, {'count': count - 1}) : null, icon: const Icon(Icons.remove, size: 18)),
            Padding(padding: const EdgeInsets.symmetric(horizontal: 8), child: Text('$count', style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800))),
            IconButton.filledTonal(onPressed: () => _change(i, {'count': count + 1}), icon: const Icon(Icons.add, size: 18)),
          ]),
          const SizedBox(height: 10),
          if (rejected)
            DropdownButtonFormField<String>(
              value: _reasons.any((r) => r.$1 == i['rejectReason']) ? i['rejectReason'] as String : null,
              decoration: InputDecoration(labelText: tr('Why rejected?'), isDense: true, border: const OutlineInputBorder()),
              items: [for (final r in _reasons) DropdownMenuItem(value: r.$1, child: Text(r.$2))],
              onChanged: (v) => v == null ? null : _change(i, {'condition': 'Rejected', 'rejectReason': v, 'confirmed': true}),
            )
          else ...[
            Wrap(spacing: 6, runSpacing: 6, children: [
              for (final c in _conditions)
                ChoiceChip(
                  label: Text(c.$1), selected: cond == c.$1,
                  selectedColor: c.$2.withOpacity(.18), labelStyle: TextStyle(color: cond == c.$1 ? c.$2 : Brand.ink, fontWeight: FontWeight.w600),
                  onSelected: (_) => _change(i, {'condition': c.$1, 'confirmed': true}),
                ),
            ]),
            if (electrical) ...[
              const SizedBox(height: 10),
              Text(tr('Does it work?'), style: const TextStyle(fontWeight: FontWeight.w700)),
              const SizedBox(height: 6),
              SegmentedButton<String>(
                segments: [
                  ButtonSegment(value: 'Works', label: Text(tr('Works')), icon: const Icon(Icons.power, size: 16)),
                  ButtonSegment(value: 'NotWorking', label: Text(tr('Doesn\'t work')), icon: const Icon(Icons.power_off, size: 16)),
                  ButtonSegment(value: 'NotTested', label: Text(tr('Couldn\'t test')), icon: const Icon(Icons.help_outline, size: 16)),
                ],
                selected: {working ?? 'NotTested'},
                showSelectedIcon: false,
                onSelectionChanged: (v) => _change(i, {'workingStatus': v.first, 'confirmed': true}),
              ),
            ],
          ],
          if (rejected) ...[
            const SizedBox(height: 8),
            if ((AppLang.isAr ? (i['rejectNoteAr'] ?? i['rejectNote']) : i['rejectNote']) != null)
              Padding(padding: const EdgeInsets.only(bottom: 6), child: Text('“${AppLang.isAr ? (i['rejectNoteAr'] ?? i['rejectNote']) : i['rejectNote']}”',
                  style: const TextStyle(color: Brand.ink2, fontStyle: FontStyle.italic))),
            HoldToTalk(label: 'Hold to say why', jobId: _jobId, itemId: i['id'], compact: true,
                onSaved: (v) => _change(i, {'voiceId': v.id, 'condition': 'Rejected', 'confirmed': true})),
          ],
          if (i['confirmed'] != true && !rejected) ...[
            const SizedBox(height: 4),
            TextButton.icon(onPressed: () => _change(i, {'confirmed': true}), icon: const Icon(Icons.check), label: const Text('Looks right')),
          ],
        ]),
      ),
    );
  }
}

class _Pending {
  final String path;
  final String photoId;
  String state = 'waiting';   // waiting | reading | failed
  String? error;
  final String? focus;   // v0.13.15: the item tapped in the live camera
  _Pending(this.path, this.photoId, {this.focus});
}
