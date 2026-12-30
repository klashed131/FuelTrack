// v0.17.34 (asked 28 Dec 2026, "pictures are not loading quickly"): item photos are kept on the phone (memory + disk), at most
// 6 are fetched at a time (the first ones on screen come first), a failed one is tried again, and a tap opens the photo full size.
// (c) 2026 Faraz Moula. All rights reserved.
import 'dart:async';
import 'dart:collection';
import 'dart:io';
import 'dart:typed_data';
import 'package:flutter/material.dart';
import 'package:path_provider/path_provider.dart';
import '../api.dart';
import 'theme.dart';

class PhotoCache {
  static final _mem = LinkedHashMap<String, Uint8List>();
  static final _wait = <String, Future<Uint8List>>{};
  static int _running = 0;
  static final _queue = Queue<Completer<void>>();
  static Directory? _dir;

  static Future<Directory> _folder() async => _dir ??= await Directory('${(await getTemporaryDirectory()).path}/tl-photos').create(recursive: true);
  static String _name(String path) => path.replaceAll(RegExp(r'[^A-Za-z0-9]'), '_');

  static Future<void> _slot() async {
    if (_running < 6) { _running++; return; }
    final c = Completer<void>(); _queue.add(c); await c.future; _running++;
  }
  static void _done() { _running--; if (_queue.isNotEmpty) _queue.removeFirst().complete(); }

  static Uint8List? now(String path) => _mem[path];

  static Future<Uint8List> get(String path) {
    final hit = _mem[path];
    if (hit != null) return Future.value(hit);
    return _wait.putIfAbsent(path, () async {
      try {
        final f = File('${(await _folder()).path}/${_name(path)}');
        if (await f.exists()) return _keep(path, await f.readAsBytes());
        await _slot();
        try {
          List<int> b;
          try { b = await Api.bytes(path); } catch (_) { await Future.delayed(const Duration(milliseconds: 800)); b = await Api.bytes(path); }
          final u = Uint8List.fromList(b);
          unawaited(f.writeAsBytes(u).catchError((_) => f));
          return _keep(path, u);
        } finally { _done(); }
      } finally { _wait.remove(path); }
    });
  }

  static Uint8List _keep(String path, Uint8List b) {
    _mem[path] = b;
    while (_mem.length > 300) { _mem.remove(_mem.keys.first); }
    return b;
  }
}

/// A server photo (shown small); a tap opens [full] (or the same photo) full size, with pinch to zoom.
class NetPhoto extends StatefulWidget {
  final String path;
  final String? full;
  final double? width, height;
  final double radius;
  final String? caption;
  const NetPhoto(this.path, {super.key, this.full, this.width, this.height, this.radius = 10, this.caption});
  @override
  State<NetPhoto> createState() => _NetPhotoState();
}

class _NetPhotoState extends State<NetPhoto> {
  late Future<Uint8List> _f = PhotoCache.get(widget.path);
  @override
  void didUpdateWidget(NetPhoto old) { super.didUpdateWidget(old); if (old.path != widget.path) _f = PhotoCache.get(widget.path); }
  @override
  Widget build(BuildContext context) {
    final ready = PhotoCache.now(widget.path);
    Widget img(Uint8List b) => Image.memory(b, fit: BoxFit.cover, gaplessPlayback: true, cacheWidth: 400);
    return GestureDetector(
      onTap: () => openPhoto(context, widget.full ?? widget.path.replaceAll('thumb=1', 'thumb=0'), caption: widget.caption, small: widget.path),
      child: ClipRRect(borderRadius: BorderRadius.circular(widget.radius), child: SizedBox(width: widget.width, height: widget.height,
        child: ready != null ? img(ready) : FutureBuilder<Uint8List>(future: _f, builder: (_, s) {
          if (s.hasData) return img(s.data!);
          if (s.hasError) return InkWell(onTap: () => setState(() => _f = PhotoCache.get(widget.path)), child: Container(color: Brand.line, child: const Icon(Icons.refresh, color: Brand.ink2)));
          return Container(color: Brand.line, child: const Center(child: SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2))));
        }))),
    );
  }
}

/// The photo full size: the small one shows at once, the big one replaces it when it arrives.
void openPhoto(BuildContext context, String path, {String? caption, String? small}) {
  Navigator.of(context).push(MaterialPageRoute(fullscreenDialog: true, builder: (_) => Scaffold(
    backgroundColor: Colors.black,
    appBar: AppBar(backgroundColor: Colors.black, foregroundColor: Colors.white, title: caption == null ? null : Text(caption, style: const TextStyle(fontSize: 15))),
    body: Center(child: InteractiveViewer(maxScale: 6, child: FutureBuilder<Uint8List>(
      future: PhotoCache.get(path),
      builder: (_, s) {
        if (s.hasData) return Image.memory(s.data!, fit: BoxFit.contain);
        final lo = small == null ? null : PhotoCache.now(small);
        return Stack(alignment: Alignment.center, children: [
          if (lo != null) Image.memory(lo, fit: BoxFit.contain),
          if (s.hasError) const Text('Could not open the photo', style: TextStyle(color: Colors.white)) else const CircularProgressIndicator(color: Colors.white),
        ]);
      },
    ))),
  )));
}
