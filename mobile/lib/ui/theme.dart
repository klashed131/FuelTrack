import 'package:flutter/material.dart';

class Brand {
  static const primary = Color(0xFF2563EB);
  static const accent = Color(0xFF38BDF8);
  static const navy = Color(0xFF0B1733);
  static const ok = Color(0xFF059669);
  static const warn = Color(0xFFB45309);
  static const bad = Color(0xFFDC2626);
  static const ink = Color(0xFF0F172A);
  static const ink2 = Color(0xFF475569);
  static const bg = Color(0xFFF3F6FB);
  static const line = Color(0xFFE2E8F0);
}

ThemeData buildTheme() {
  final base = ThemeData(useMaterial3: true, colorSchemeSeed: Brand.primary, scaffoldBackgroundColor: Brand.bg);
  return base.copyWith(
    appBarTheme: const AppBarTheme(backgroundColor: Brand.bg, foregroundColor: Brand.ink, elevation: 0, centerTitle: false,
        titleTextStyle: TextStyle(fontSize: 19, fontWeight: FontWeight.w700, color: Brand.ink)),
    cardTheme: CardTheme(color: Colors.white, elevation: 0, margin: EdgeInsets.zero,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(18), side: const BorderSide(color: Brand.line))),
    inputDecorationTheme: InputDecorationTheme(filled: true, fillColor: Colors.white,
        border: OutlineInputBorder(borderRadius: BorderRadius.circular(12), borderSide: const BorderSide(color: Brand.line)),
        enabledBorder: OutlineInputBorder(borderRadius: BorderRadius.circular(12), borderSide: const BorderSide(color: Brand.line))),
    filledButtonTheme: FilledButtonThemeData(style: FilledButton.styleFrom(
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(14)), textStyle: const TextStyle(fontWeight: FontWeight.w600))),
  );
}

String aed(num? v) => v == null ? '—' : v.toStringAsFixed(2);
String km1(num? v) => v == null ? '—' : v.toStringAsFixed(1);

void snack(BuildContext context, String msg, {bool error = false}) {
  ScaffoldMessenger.of(context).showSnackBar(SnackBar(
      content: Text(msg), backgroundColor: error ? Brand.bad : null, behavior: SnackBarBehavior.floating));
}

/// Card with a light border used across the app.
class Panel extends StatelessWidget {
  final Widget child;
  final EdgeInsets padding;
  final VoidCallback? onTap;
  const Panel({super.key, required this.child, this.padding = const EdgeInsets.all(18), this.onTap});
  @override
  Widget build(BuildContext context) => Card(
      clipBehavior: Clip.antiAlias,
      child: InkWell(onTap: onTap, child: Padding(padding: padding, child: child)));
}
