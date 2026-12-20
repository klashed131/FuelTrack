import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';

class Brand {
  static const primary = Color(0xFF2563EB);
  static const accent = Color(0xFF38BDF8);
  static const navy = Color(0xFF0D1B42);
  static const navy2 = Color(0xFF13275F);
  static const tarahum = Color(0xFF313C6F);   // logo navy
  static const gold = Color(0xFF8B7052);      // logo gold
  static const gold2 = Color(0xFFC4A47A);
  static const soft = Color(0xFFEEF3FF);
  static const ok = Color(0xFF059669);
  static const warn = Color(0xFFB45309);
  static const bad = Color(0xFFDC2626);
  static const ink = Color(0xFF0F172A);
  static const ink2 = Color(0xFF475569);
  static const bg = Color(0xFFF3F5FA);
  static const line = Color(0xFFE6EAF3);

  static const heroGradient = LinearGradient(begin: Alignment.topLeft, end: Alignment.bottomRight,
      colors: [Color(0xFF1E3A8A), Color(0xFF13275F), Color(0xFF0D1B42)], stops: [0, .55, 1]);
  static const blueGradient = LinearGradient(begin: Alignment.topLeft, end: Alignment.bottomRight,
      colors: [Color(0xFF3B82F6), Color(0xFF2563EB), Color(0xFF1D4ED8)]);
}

ThemeData buildTheme() {
  final base = ThemeData(useMaterial3: true, colorSchemeSeed: Brand.primary, scaffoldBackgroundColor: Brand.bg);
  return base.copyWith(
    appBarTheme: const AppBarTheme(backgroundColor: Brand.bg, foregroundColor: Brand.ink, elevation: 0, centerTitle: false,
        scrolledUnderElevation: 0, surfaceTintColor: Colors.transparent,
        titleTextStyle: TextStyle(fontSize: 19, fontWeight: FontWeight.w700, color: Brand.ink)),
    cardTheme: CardThemeData(color: Colors.white, elevation: 0, margin: EdgeInsets.zero,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(18), side: const BorderSide(color: Brand.line))),
    inputDecorationTheme: InputDecorationTheme(filled: true, fillColor: Colors.white,
        contentPadding: const EdgeInsets.symmetric(horizontal: 16, vertical: 16),
        border: OutlineInputBorder(borderRadius: BorderRadius.circular(14), borderSide: const BorderSide(color: Brand.line)),
        enabledBorder: OutlineInputBorder(borderRadius: BorderRadius.circular(14), borderSide: const BorderSide(color: Brand.line)),
        focusedBorder: OutlineInputBorder(borderRadius: BorderRadius.circular(14), borderSide: const BorderSide(color: Brand.primary, width: 1.6))),
    filledButtonTheme: FilledButtonThemeData(style: FilledButton.styleFrom(
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(16)), textStyle: const TextStyle(fontWeight: FontWeight.w700))),
    snackBarTheme: SnackBarThemeData(backgroundColor: Brand.navy, behavior: SnackBarBehavior.floating,
        shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(14))),
    dividerTheme: const DividerThemeData(color: Brand.line),
  );
}

String aed(num? v) => v == null ? '—' : v.toStringAsFixed(2);
String km1(num? v) => v == null ? '—' : v.toStringAsFixed(1);

void snack(BuildContext context, String msg, {bool error = false}) {
  ScaffoldMessenger.of(context).showSnackBar(SnackBar(
      content: Text(tr(msg)), backgroundColor: error ? Brand.bad : null, behavior: SnackBarBehavior.floating));
}

/// Card with a light border used across the app.
class Panel extends StatelessWidget {
  final Widget child;
  final EdgeInsets padding;
  final VoidCallback? onTap;
  const Panel({super.key, required this.child, this.padding = const EdgeInsets.all(18), this.onTap});
  @override
  Widget build(BuildContext context) => Container(
        decoration: BoxDecoration(
          color: Colors.white,
          borderRadius: BorderRadius.circular(20),
          border: Border.all(color: Brand.line),
          boxShadow: const [BoxShadow(color: Color(0x140D1733), blurRadius: 24, offset: Offset(0, 8), spreadRadius: -8)],
        ),
        child: Material(
          type: MaterialType.transparency,
          borderRadius: BorderRadius.circular(20),
          clipBehavior: Clip.antiAlias,
          child: InkWell(onTap: onTap, child: Padding(padding: padding, child: child)),
        ),
      );
}

/// Dark blue card with the Tarahum emblem as a faint watermark (hero areas).
class HeroPanel extends StatelessWidget {
  final Widget child;
  final Gradient gradient;
  final EdgeInsets padding;
  const HeroPanel({super.key, required this.child, this.gradient = Brand.heroGradient, this.padding = const EdgeInsets.all(20)});
  @override
  Widget build(BuildContext context) => Container(
        decoration: BoxDecoration(
          gradient: gradient,
          borderRadius: BorderRadius.circular(24),
          boxShadow: const [BoxShadow(color: Color(0x400D1B42), blurRadius: 28, offset: Offset(0, 14), spreadRadius: -10)],
        ),
        clipBehavior: Clip.antiAlias,
        child: Stack(children: [
          Positioned(right: -36, bottom: -40, width: 170, height: 170,
              child: IgnorePointer(child: Opacity(opacity: .08, child: Image.asset('assets/brand/emblem_white.png')))),
          Padding(padding: padding, child: child),
        ]),
      );
}

/// Section title with a small gold-blue marker.
class SectionTitle extends StatelessWidget {
  final String text;
  const SectionTitle(this.text, {super.key});
  @override
  Widget build(BuildContext context) => Padding(
        padding: const EdgeInsets.only(bottom: 10, top: 4),
        child: Row(children: [
          Container(width: 4, height: 16, decoration: BoxDecoration(borderRadius: BorderRadius.circular(3),
              gradient: const LinearGradient(begin: Alignment.topCenter, end: Alignment.bottomCenter, colors: [Brand.primary, Brand.gold2]))),
          const SizedBox(width: 8),
          Text(text, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 16, letterSpacing: -.2)),
        ]),
      );
}

/// The Tarahum emblem as a very light watermark behind every screen.
class BrandWatermark extends StatelessWidget {
  final Widget child;
  const BrandWatermark({super.key, required this.child});
  @override
  Widget build(BuildContext context) {
    final w = MediaQuery.of(context).size.width;
    return Stack(fit: StackFit.expand, children: [
      child,
      Positioned(right: -w * .18, bottom: -w * .12, width: w * .8, height: w * .8,
          child: IgnorePointer(child: ExcludeSemantics(child: Opacity(opacity: .035, child: Image.asset('assets/brand/emblem.png'))))),
    ]);
  }
}


/// "English | العربية" switch. The choice is remembered and the whole app switches (Arabic = right-to-left).
class LangSwitch extends StatelessWidget {
  final bool dark;
  const LangSwitch({super.key, this.dark = false});
  @override
  Widget build(BuildContext context) {
    Localizations.maybeLocaleOf(context); // rebuild when the language changes
    Widget item(String code, String label) {
      final on = AppLang.code.value == code;
      return GestureDetector(
        onTap: () => AppLang.set(code),
        child: Container(
          padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 6),
          decoration: BoxDecoration(
            color: on ? (dark ? Colors.white : Brand.primary) : Colors.transparent,
            borderRadius: BorderRadius.circular(10),
          ),
          child: Text(label, style: TextStyle(fontSize: 13, fontWeight: FontWeight.w700,
              color: on ? (dark ? Brand.navy : Colors.white) : (dark ? Colors.white70 : Brand.ink2))),
        ),
      );
    }
    return Container(
      padding: const EdgeInsets.all(3),
      decoration: BoxDecoration(color: dark ? Colors.white12 : Brand.soft, borderRadius: BorderRadius.circular(12)),
      child: Row(mainAxisSize: MainAxisSize.min, children: [item('en', 'English'), item('ar', 'العربية')]),
    );
  }
}

// ---------------------------------------------------------------- v0.11 redesign helpers
/// Personal use colour (orange) next to Tarahum blue (Brand.primary): told apart by lightness too.
const personalColor = Color(0xFFD97706);

/// Tarahum (blue) vs personal (orange) as one bar.
class SplitBar extends StatelessWidget {
  final num? official, personal;
  final double height;
  const SplitBar({super.key, this.official, this.personal, this.height = 10});
  @override
  Widget build(BuildContext context) {
    final o = (official ?? 0).toDouble(), p = (personal ?? 0).toDouble();
    final t = o + p;
    return ClipRRect(
      borderRadius: BorderRadius.circular(99),
      child: SizedBox(
        height: height,
        child: t <= 0
            ? Container(color: Brand.line)
            : Row(children: [
                if (o > 0) Expanded(flex: (o / t * 1000).round().clamp(1, 1000), child: Container(color: Brand.primary)),
                if (p > 0) Expanded(flex: (p / t * 1000).round().clamp(1, 1000), child: Container(color: personalColor)),
              ]),
      ),
    );
  }
}

/// "1 h 05 m" / "12 m".
String hm(num? minutes) {
  if (minutes == null) return '—';
  final m = minutes.round();
  return m >= 60 ? '${m ~/ 60} ${tr('h')} ${(m % 60).toString().padLeft(2, '0')} ${tr('m')}' : '$m ${tr('m')}';
}

/// AppBar title with the Tarahum logo always in the top right corner, in English and Arabic.
class BrandTitle extends StatelessWidget {
  final String title;
  const BrandTitle(this.title, {super.key});
  @override
  Widget build(BuildContext context) {
    final rtl = Directionality.of(context) == TextDirection.rtl;
    return Directionality(
      textDirection: TextDirection.ltr,
      child: Row(children: [
        Expanded(child: Text(title, maxLines: 1, overflow: TextOverflow.ellipsis, textAlign: rtl ? TextAlign.right : TextAlign.left)),
        const SizedBox(width: 10),
        Image.asset('assets/brand/logo.png', height: 30),
      ]),
    );
  }
}


/// "✦ Tarahum AI" badge: shows clearly where Tarahum AI did the work (items read from photos, spoken notes written down).
class TarahumAiChip extends StatelessWidget {
  const TarahumAiChip({super.key});
  @override
  Widget build(BuildContext context) => Container(
        margin: const EdgeInsetsDirectional.only(start: 6),
        padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
        decoration: BoxDecoration(
          borderRadius: BorderRadius.circular(20),
          gradient: const LinearGradient(colors: [Color(0xFF6D28D9), Color(0xFF2563EB), Color(0xFF0891B2)]),
        ),
        child: const Text('✦ Tarahum AI', style: TextStyle(color: Colors.white, fontSize: 11, fontWeight: FontWeight.w800)),
      );
}
