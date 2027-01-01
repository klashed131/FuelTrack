import 'dart:async';
// Tarahum Nexus — fleet, fuel, trips, performance and Tarahum AI for Tarahum Charity Foundation.
// © Faraz Moula. All rights reserved.
import 'package:flutter/material.dart';
import 'package:flutter_localizations/flutter_localizations.dart';
import 'api.dart';
import 'app_state.dart';
import 'db.dart';
import 'i18n.dart';
import 'trip_service.dart';
import 'fleet_service.dart';
import 'ui/home_page.dart';
import 'ui/main_shell.dart';
import 'ui/login_page.dart';
import 'ui/theme.dart';
import 'ui/pilot_banner.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await Notify.init();
  await Api.load();
  await AppLang.load();
  await AppState.I.loadCache();
  if (Api.loggedIn) await TripService.I.restore();
  if (Api.loggedIn) unawaited(FleetService.I.restore());
  // "Remember me" was off: sign in again each time the app is opened (never while a trip is running)
  // v0.13.31: nor while a fleet day is running on this phone
  if (Api.loggedIn && await LocalDb.get('remember') == false && TripService.I.active == null && await LocalDb.get('fleet_day') == null
      && await LocalDb.get('fleet_duty') == null) {   // v0.13.52: nor on a working-hours day (iOS may start the app in the background)
    await Api.logout();
    await FleetService.I.reset();
  }
  runApp(const FuelTrackApp());
}

class FuelTrackApp extends StatelessWidget {
  const FuelTrackApp({super.key});
  @override
  Widget build(BuildContext context) => ValueListenableBuilder<String>(
        valueListenable: AppLang.code,
        builder: (context, lang, _) => MaterialApp(
          title: 'Tarahum Nexus',
          debugShowCheckedModeBanner: false,
          theme: buildTheme(),
          locale: Locale(lang),
          supportedLocales: const [Locale('en'), Locale('ar')],
          localizationsDelegates: GlobalMaterialLocalizations.delegates,
          // v0.17.34 (asked 28 Dec 2026): a very large phone text size no longer breaks the layouts (kept between 0.9x and 1.12x)
          builder: (context, child) => MediaQuery(
            data: MediaQuery.of(context).copyWith(textScaler: MediaQuery.of(context).textScaler.clamp(minScaleFactor: 0.9, maxScaleFactor: 1.12)),
            child: PilotBanner(child: BrandWatermark(child: child ?? const SizedBox()))),
          home: Api.loggedIn ? const MainShell() : const LoginPage(),
        ),
      );
}
