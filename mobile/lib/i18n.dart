// FuelTrack - Arabic / English. The app is written in English; when Arabic is chosen every text on screen
// is shown in Arabic (and the layout switches to right-to-left). The choice is remembered on the phone.
// (c) 2026 Faraz Moula. All rights reserved.
import 'package:flutter/foundation.dart';
import 'package:intl/date_symbol_data_local.dart';
import 'package:intl/intl.dart';
import 'db.dart';
import 'i18n_ar.dart';

class AppLang {
  static final ValueNotifier<String> code = ValueNotifier('en');
  static bool get isAr => code.value == 'ar';

  static Future<void> load() async {
    await initializeDateFormatting('en');
    await initializeDateFormatting('ar');
    final v = await LocalDb.get('lang');
    _apply(v == 'ar' ? 'ar' : 'en');
  }

  static Future<void> set(String c) async {
    await LocalDb.put('lang', c);
    _memo.clear();
    _apply(c);
  }

  static void _apply(String c) {
    Intl.defaultLocale = c == 'ar' ? 'ar' : 'en';
    code.value = c;
  }
}

final Map<String, String> _memo = {};
final List<String> _keys = (arDict.keys.where((k) => k.length > 1 && RegExp('[A-Za-z]').hasMatch(k)).toList()
  ..sort((a, b) => b.length.compareTo(a.length)));
final Map<String, RegExp> _keyRe = {};

/// English text -> Arabic when Arabic is selected (exact phrase, then known phrases inside longer text).
String tr(String s) {
  if (!AppLang.isAr || s.isEmpty) return s;
  final hit = _memo[s];
  if (hit != null) return hit;
  final core = s.trim();
  String out;
  if (core.isEmpty || !RegExp('[A-Za-z]').hasMatch(core)) {
    out = s;
  } else if (arDict.containsKey(core)) {
    out = s.replaceFirst(core, arDict[core]!);
  } else {
    String? viaPattern;
    for (final p in arPatterns) {
      final m = p.re.firstMatch(core);
      if (m != null) { viaPattern = p.to(m); break; }
    }
    if (viaPattern != null) {
      out = s.replaceFirst(core, viaPattern);
    } else {
      var t = core;
      for (final k in _keys) {
        if (!t.contains(k)) continue;
        final re = _keyRe[k] ??= RegExp('(^|[^A-Za-z])${RegExp.escape(k)}(?=\$|[^A-Za-z])');
        t = t.replaceAllMapped(re, (m) => '${m[1]}${arDict[k]}');
        if (!RegExp('[A-Za-z]{3}').hasMatch(t)) break;
      }
      out = s.replaceFirst(core, t);
    }
  }
  if (_memo.length < 4000) _memo[s] = out;
  return out;
}
