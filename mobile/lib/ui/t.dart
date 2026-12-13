// Drop-in replacement for Flutter's Text that shows the text in the chosen language (see i18n.dart).
import 'package:flutter/widgets.dart' as w;
import '../i18n.dart';

class Text extends w.StatelessWidget {
  final String data;
  final w.TextStyle? style;
  final w.TextAlign? textAlign;
  final int? maxLines;
  final w.TextOverflow? overflow;
  final bool? softWrap;
  const Text(this.data, {super.key, this.style, this.textAlign, this.maxLines, this.overflow, this.softWrap});

  @override
  w.Widget build(w.BuildContext context) {
    w.Localizations.maybeLocaleOf(context); // rebuild when the language changes
    return w.Text(tr(data), style: style, textAlign: textAlign, maxLines: maxLines, overflow: overflow, softWrap: softWrap);
  }
}
