import 'dart:convert';
import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import 'package:flutter/services.dart';
import 'theme.dart';

/// One model in the built-in list, with typical figures to pre-fill the form.
class CarModel {
  final String model;
  final double? l100, tank;
  CarModel(this.model, this.l100, this.tank);
}

/// Makes and models common in the UAE (bundled in the app, works offline).
class CarCatalog {
  static Map<String, List<CarModel>>? _data;

  static Future<Map<String, List<CarModel>>> load() async {
    if (_data != null) return _data!;
    final raw = jsonDecode(await rootBundle.loadString('assets/car_catalog.json')) as Map<String, dynamic>;
    _data = raw.map((make, list) => MapEntry(make, (list as List).map((m) {
          final j = m as Map<String, dynamic>;
          return CarModel(j['model'] as String, (j['l100'] as num?)?.toDouble(), (j['tank'] as num?)?.toDouble());
        }).toList()));
    return _data!;
  }

  static List<String> years() {
    final last = DateTime.now().year + 1;
    return [for (var y = last; y >= 1995; y--) '$y'];
  }
}

/// Full-screen list with a search box. Returns the chosen text, or what the user typed
/// if it isn't in the list ("Use …"), or null if closed.
Future<String?> pickWithSearch(BuildContext context,
    {required String title, required List<String> items, String hint = 'Search', String? current, bool allowCustom = true,
    TextInputType keyboard = TextInputType.text, String Function(String)? subtitle}) {
  return showModalBottomSheet<String>(
    context: context,
    isScrollControlled: true,
    useSafeArea: true,
    showDragHandle: true,
    builder: (_) => _SearchList(title: title, items: items, hint: hint, current: current, allowCustom: allowCustom, keyboard: keyboard, subtitle: subtitle),
  );
}

class _SearchList extends StatefulWidget {
  final String title, hint;
  final List<String> items;
  final String? current;
  final bool allowCustom;
  final TextInputType keyboard;
  final String Function(String)? subtitle;
  const _SearchList({required this.title, required this.items, required this.hint, this.current, required this.allowCustom, required this.keyboard, this.subtitle});
  @override
  State<_SearchList> createState() => _SearchListState();
}

class _SearchListState extends State<_SearchList> {
  final _q = TextEditingController();

  String _norm(String s) => s.toLowerCase().replaceAll(RegExp(r'[^a-z0-9]'), '');

  @override
  Widget build(BuildContext context) {
    final q = _norm(_q.text);
    final shown = q.isEmpty
        ? widget.items
        : (widget.items.where((i) => _norm(i).startsWith(q)).toList()
          ..addAll(widget.items.where((i) => !_norm(i).startsWith(q) && _norm(i).contains(q))));
    final typed = _q.text.trim();
    final exact = widget.items.any((i) => _norm(i) == q);
    return Padding(
      padding: EdgeInsets.only(bottom: MediaQuery.of(context).viewInsets.bottom),
      child: SizedBox(
        height: MediaQuery.of(context).size.height * 0.85,
        child: Column(children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 0, 16, 8),
            child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              Text(widget.title, style: const TextStyle(fontSize: 18, fontWeight: FontWeight.w700)),
              const SizedBox(height: 10),
              TextField(
                controller: _q,
                autofocus: true,
                keyboardType: widget.keyboard,
                inputFormatters: widget.keyboard == TextInputType.number ? [FilteringTextInputFormatter.digitsOnly] : null,
                decoration: InputDecoration(hintText: widget.hint, prefixIcon: const Icon(Icons.search),
                    suffixIcon: _q.text.isEmpty ? null : IconButton(icon: const Icon(Icons.close), onPressed: () => setState(_q.clear))),
                onChanged: (_) => setState(() {}),
                onSubmitted: (_) {
                  if (shown.isNotEmpty) Navigator.pop(context, shown.first);
                  else if (widget.allowCustom && typed.isNotEmpty) Navigator.pop(context, typed);
                },
              ),
            ]),
          ),
          Expanded(
            child: ListView(children: [
              if (widget.allowCustom && typed.isNotEmpty && !exact)
                ListTile(
                  leading: const Icon(Icons.add_circle_outline, color: Brand.primary),
                  title: Text('Use “$typed”'),
                  subtitle: const Text('Not in the list'),
                  onTap: () => Navigator.pop(context, typed),
                ),
              for (final i in shown)
                ListTile(
                  title: Text(i, style: TextStyle(fontWeight: i == widget.current ? FontWeight.w700 : FontWeight.normal)),
                  subtitle: widget.subtitle == null ? null : Text(widget.subtitle!(i), style: const TextStyle(fontSize: 12)),
                  trailing: i == widget.current ? const Icon(Icons.check, color: Brand.primary) : null,
                  onTap: () => Navigator.pop(context, i),
                ),
              if (shown.isEmpty && !widget.allowCustom)
                const Padding(padding: EdgeInsets.all(24), child: Center(child: Text('Nothing found', style: TextStyle(color: Brand.ink2)))),
            ]),
          ),
        ]),
      ),
    );
  }
}

/// A form field that looks like a text box and opens a picker when tapped.
class PickerField extends StatelessWidget {
  final String label;
  final String? value;
  final String? hint;
  final VoidCallback? onTap;
  const PickerField({super.key, required this.label, this.value, this.hint, this.onTap});
  @override
  Widget build(BuildContext context) => InkWell(
        onTap: onTap,
        borderRadius: BorderRadius.circular(12),
        child: InputDecorator(
          isEmpty: value == null || value!.isEmpty,
          decoration: InputDecoration(labelText: label, hintText: hint, enabled: onTap != null, suffixIcon: const Icon(Icons.arrow_drop_down)),
          child: Text(value ?? '', maxLines: 1, overflow: TextOverflow.ellipsis),
        ),
      );
}
