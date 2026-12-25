import 'dart:convert';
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
import 'package:path_provider/path_provider.dart';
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
    _loadPending();
  }

  Future<void> _load() async {
    try { _items = await FleetService.I.items(_jobId); } catch (e) { if (mounted) snack(context, e.toString(), error: true); }
    if (mounted) setState(() => _loading = false);
    _watchWaiting();
  }

  /// Photos waiting to be read by Tarahum AI (taken quickly one after another; read in the background, 3 at a time).
  final List<_Pending> _pending = [];
  int _running = 0;
  Timer? _retry;

  // v0.13.29: photos not sent yet (no connection) are kept on the phone for this donor and sent again automatically,
  // also after the page or the app was closed
  Future<File> _store() async => File('${(await getApplicationDocumentsDirectory()).path}/pending_items_$_jobId.json');
  Future<void> _savePending() async {
    try {
      final f = await _store();
      final keep = _pending.map((p) => {'path': p.path, 'photoId': p.photoId, 'focus': p.focus, 'live': p.live, 'capUtc': p.capUtc, 'capLat': p.capLat, 'capLng': p.capLng}).toList();
      if (keep.isEmpty) { if (await f.exists()) await f.delete(); } else { await f.writeAsString(jsonEncode(keep)); }
    } catch (_) {}
  }
  Future<void> _loadPending() async {
    try {
      final f = await _store();
      if (!await f.exists()) return;
      for (final m in (jsonDecode(await f.readAsString()) as List).cast<Map>()) {
        final path = '${m['path']}';
        if (!File(path).existsSync() || _pending.any((p) => p.photoId == m['photoId'])) continue;
        _pending.add(_Pending(path, '${m['photoId']}', focus: m['focus'] as String?, live: m['live'] as String?,
            capUtc: m['capUtc'] as String?, capLat: (m['capLat'] as num?)?.toDouble(), capLng: (m['capLng'] as num?)?.toDouble()));
      }
      if (mounted) setState(() {});
      _pump();
    } catch (_) {}
  }
  /// A photo is copied into the app's own folder, so it is still there if the upload has to wait.
  Future<String> _keep(String path, String photoId) async {
    try {
      final dir = Directory('${(await getApplicationDocumentsDirectory()).path}/pending_items');
      await dir.create(recursive: true);
      return (await File(path).copy('${dir.path}/$photoId.jpg')).path;
    } catch (_) { return path; }
  }
  Future<void> _forget(_Pending p) async {
    try { if (p.path.contains('/pending_items/')) await File(p.path).delete(); } catch (_) {}
  }
  void _retryLater() {
    _retry?.cancel();
    _retry = Timer(const Duration(seconds: 20), () {
      if (!mounted) return;
      var any = false;
      for (final p in _pending) { if (p.state == 'failed') { p.state = 'waiting'; any = true; } }
      if (any) _pump();
    });
  }
  Future<void> _add2(String path, String? focus, [String? live]) async {
    final id = const Uuid().v4();
    final kept = await _keep(path, id);
    if (!mounted) return;
    final here = FleetService.I.last;
    setState(() => _pending.add(_Pending(kept, id, focus: focus, live: (live ?? '').isEmpty ? null : live,
        capUtc: DateTime.now().toUtc().toIso8601String(), capLat: here?.latitude, capLng: here?.longitude)));
    unawaited(_savePending());
    _pump();
  }

  Timer? _waitingCheck;
  /// v0.13.31: photos Tarahum AI reads in the background (no connection before) show their names here by themselves
  void _watchWaiting() {
    _waitingCheck?.cancel();
    if (!_items.any((i) => i['waiting'] == true)) return;
    _waitingCheck = Timer(const Duration(seconds: 30), () async { if (mounted) { await _load(); _watchWaiting(); } });
  }

  @override
  void dispose() { _retry?.cancel(); _waitingCheck?.cancel(); super.dispose(); }

  /// The camera opens again right after each photo, so the driver takes all photos quickly; close the camera when done.
  Future<void> _photo() async {
    // v0.13.14: iPhone: native live camera (items named on the phone at once, Tarahum AI adds brand / condition / value)
    if (Platform.isIOS && Api.baseUrl != null) {
      try {
        await FtVision.scanItems(baseUrl: Api.baseUrl!, token: Api.tokens.$1 ?? '', lang: AppLang.code.value, onShot: (path, title, live) {
          if (!mounted) return;
          unawaited(_add2(path, title, live));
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
        unawaited(_add2(path, null));
      })));
      return;
    } catch (_) {/* no camera: the system camera below */}
    while (mounted) {
      final x = await ImagePicker().pickImage(source: ImageSource.camera, maxWidth: 1600, maxHeight: 1600, imageQuality: 72);
      if (x == null) break;
      await _add2(x.path, null);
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
        r = await FleetService.I.itemPhoto(_jobId, p.path, p.photoId, focus: p.focus, live: p.live, capUtc: p.capUtc, capLat: p.capLat, capLng: p.capLng);
      } on ApiException catch (e) {
        if (e.status != 409) rethrow;
        // v0.15: taken at another donor (or far from this one): not saved here - the team is told why
        if (mounted) setState(() => _pending.remove(p));
        unawaited(_savePending()); unawaited(_forget(p));
        if (mounted) {
          await showDialog<void>(context: context, builder: (ctx) => AlertDialog(
            icon: const Icon(Icons.location_off_outlined, color: Brand.bad, size: 36),
            title: const Text('Photo not saved for this donor'),
            content: Text(e.message),
            actions: [FilledButton(onPressed: () => Navigator.pop(ctx), child: const Text('OK'))]));
        }
        return;
      } catch (_) {
        await Future.delayed(const Duration(seconds: 2));
        r = await FleetService.I.itemPhoto(_jobId, p.path, p.photoId, focus: p.focus, live: p.live, capUtc: p.capUtc, capLat: p.capLat, capLng: p.capLng);   // same photo id: stored once
      }
      _aiReady = r.$1;
      if (!mounted) return;
      setState(() {
        final ids = _items.map((e) => e['id']).toSet();
        _items.addAll(r.$2.where((e) => !ids.contains(e['id'])));
        _pending.remove(p);
      });
      unawaited(_savePending());
      unawaited(_forget(p));
      _watchWaiting();
      if (r.$3 != null) snack(context, tr(r.$3!), error: r.$2.isEmpty);
    } catch (e) {
      if (e is ApiException && e.status == 409) {   // v0.15: refused on the retry too: not kept
        if (mounted) setState(() => _pending.remove(p));
        unawaited(_savePending()); unawaited(_forget(p));
        if (mounted) snack(context, e.message, error: true);
        return;
      }
      // v0.13.29: no connection - the photo stays on the phone and is sent again by itself
      if (mounted) setState(() { p.state = 'failed'; p.error = e.toString(); });
      _retryLater();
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
    try {
      final r = await FleetService.I.updateItem(item['id'], change);
      // v0.13.37: found by id (the list may have been reloaded meanwhile; the old index then pointed nowhere)
      final i = _items.indexWhere((x) => x['id'] == item['id']);
      if (mounted && i >= 0) setState(() => _items[i] = r);
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    }
  }

  /// v0.13.37: + and - change the number at once on screen; the new number is sent once the taps stop (it used to wait for
  /// the server after every tap, so quick taps were lost and the number seemed not to change).
  final Map<String, Timer> _countSend = {};
  void _bump(Map<String, dynamic> item, int delta) {
    final id = '${item['id']}';
    final before = _sentCount[id] ?? ((item['count'] as num?)?.toInt() ?? 0);
    _sentCount[id] = before;
    final now = (((item['count'] as num?)?.toInt() ?? 0) + delta).clamp(1, 100000);
    setState(() => item['count'] = now);
    _countSend[id]?.cancel();
    _countSend[id] = Timer(const Duration(milliseconds: 700), () async {
      _countSend.remove(id);
      try {
        final r = await FleetService.I.updateItem(id, {'count': now});
        _sentCount.remove(id);
        final i = _items.indexWhere((x) => x['id'] == id);
        if (mounted && i >= 0 && !_countSend.containsKey(id)) setState(() => _items[i] = r);
      } catch (e) {
        final i = _items.indexWhere((x) => x['id'] == id);
        if (mounted && i >= 0) setState(() => _items[i]['count'] = _sentCount.remove(id) ?? before);
        if (mounted) snack(context, e.toString(), error: true);
      }
    });
  }
  final Map<String, int> _sentCount = {};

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

  Future<void> _dup(Map<String, dynamic> i, bool same) async {
    try {
      final list = await FleetService.I.answerDuplicate(i['id'] as String, same);
      if (mounted) setState(() { _items..clear()..addAll(list); });
    } catch (e) {
      if (mounted) snack(context, e.toString(), error: true);
    }
  }

  /// v0.13.49: the same item seems to be on two photos: the team says which it is.
  Widget _dupBox(Map<String, dynamic> i) {
    final other = _items.firstWhere((o) => o['id'] == i['dupOfId'], orElse: () => <String, dynamic>{});
    final name = AppLang.isAr ? (other['categoryAr'] ?? other['category']) : other['category'];
    return Container(
      margin: const EdgeInsets.only(top: 8),
      padding: const EdgeInsets.all(10),
      decoration: BoxDecoration(color: const Color(0xFFFFFBEB), borderRadius: BorderRadius.circular(10), border: Border.all(color: const Color(0xFFFDE68A))),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          if (other.isNotEmpty) Padding(padding: const EdgeInsetsDirectional.only(end: 8), child: SizedBox(width: 40, height: 40, child: FittedBox(child: _thumb(other)))),
          Expanded(child: Text('${tr('Looks like the same item as on another photo')}${name == null ? '' : ': $name'}. ${tr('Is it the same item?')}',
              style: const TextStyle(color: Color(0xFF92400E), fontWeight: FontWeight.w600, fontSize: 13))),
        ]),
        const SizedBox(height: 8),
        Wrap(spacing: 8, runSpacing: 6, children: [
          FilledButton.tonal(onPressed: () => _dup(i, true), child: Text(tr('Same item – remove this'))),
          OutlinedButton(onPressed: () => _dup(i, false), child: Text(tr('Different – keep both'))),
        ]),
      ]),
    );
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
              // v0.13.31: shown also while more photos are being read (it was hidden then, so it was rarely seen)
              if (_items.isNotEmpty && toConfirm > 0) ...[
                FilledButton.tonalIcon(onPressed: _confirmAll, icon: const Icon(Icons.done_all),
                    label: Text('${tr('Checked the list - confirm all')} ($toConfirm)')),
                const SizedBox(height: 12),
              ],
              if (_items.isEmpty && _pending.isEmpty)
                const Panel(child: Text('Take photos of all the items, one after another: the camera opens again after each photo. Tarahum AI reads them in the background. Then check the list and confirm.',
                    style: TextStyle(color: Brand.ink2))),
              ..._items.map(_card),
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
    // v0.15.2: an item on a shared photo shows its own part of the photo (cut out on the server)
    final crop = i['cropBox'] as String?;
    final key = crop != null ? '${i['id']}|$crop' : (i['photoId'] as String? ?? i['id'] as String);
    final f = _thumbs.putIfAbsent(key, () => Api.bytes('/api/fleet/photo/item/${i['id']}?thumb=1${crop != null ? '&c=$crop' : ''}'));
    return ClipRRect(borderRadius: BorderRadius.circular(10), child: SizedBox(width: 64, height: 64, child: FutureBuilder<List<int>>(
      future: f,
      builder: (_, snap) => snap.hasData ? Image.memory(Uint8List.fromList(snap.data!), fit: BoxFit.cover)
          : Container(color: Brand.line),
    )));
  }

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
    // v0.13.50: Tarahum AI never rejects by itself; a low condition is shown with a red border for the team to decide
    final low = i['suggestReject'] == true && !rejected;
    return Padding(
      padding: const EdgeInsets.only(bottom: 12),
      child: Container(
        decoration: low ? BoxDecoration(borderRadius: BorderRadius.circular(21), border: Border.all(color: Brand.bad, width: 2)) : null,
        child: Panel(
        padding: const EdgeInsets.all(12),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            _thumb(i),
            const SizedBox(width: 12),
            Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              InkWell(
                // v0.13.10: only an item Tarahum AI could not identify is named and priced by the team
                // v0.13.29 (agreed 21 Dec 2026): names come only from Tarahum AI; a photo it could not read yet is read again automatically
                onTap: null,
                child: Row(children: [
                  Flexible(child: Text(i['category'] == 'Item'
                          ? (i['aiGaveUp'] == true ? tr('Could not be recognised') : '✦ ${tr('Waiting for Tarahum AI')}${(i['aiTries'] ?? 0) > 0 ? ' (${i['aiTries']}/3)' : ''}')
                          : '$count × ${title ?? ''}',
                      style: TextStyle(fontWeight: FontWeight.w800, fontSize: 16, color: i['category'] == 'Item' ? (i['aiGaveUp'] == true ? Brand.bad : Brand.primary) : Brand.ink))),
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
          if (i['dupOfId'] != null) _dupBox(i),
          if (i['suggestReject'] == true && !rejected)
            Padding(padding: const EdgeInsets.only(top: 6), child: Text(tr('Condition looks low on the photo. Not rejected: check it and reject only if it is not fit.'),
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
            IconButton.filledTonal(onPressed: count > 1 ? () => _bump(i, -1) : null, icon: const Icon(Icons.remove, size: 18)),
            Padding(padding: const EdgeInsets.symmetric(horizontal: 8), child: Text('$count', style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w800))),
            IconButton.filledTonal(onPressed: () => _bump(i, 1), icon: const Icon(Icons.add, size: 18)),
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
  final String? live;    // v0.13.31: the live camera's reading of it (same name and value are kept)
  final String? capUtc; final double? capLat, capLng;   // v0.15: when and where it was taken
  _Pending(this.path, this.photoId, {this.focus, this.live, this.capUtc, this.capLat, this.capLng});
}
