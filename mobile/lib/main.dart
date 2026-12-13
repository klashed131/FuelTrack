// FuelTrack — fuel card & trip tracking for Tarahum Charity Foundation.
// © Faraz Moula. All rights reserved.
import 'package:flutter/material.dart';
import 'api.dart';
import 'app_state.dart';
import 'trip_service.dart';
import 'ui/home_page.dart';
import 'ui/login_page.dart';
import 'ui/theme.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await Notify.init();
  await Api.load();
  await AppState.I.loadCache();
  if (Api.loggedIn) await TripService.I.restore();
  runApp(const FuelTrackApp());
}

class FuelTrackApp extends StatelessWidget {
  const FuelTrackApp({super.key});
  @override
  Widget build(BuildContext context) => MaterialApp(
        title: 'FuelTrack',
        debugShowCheckedModeBanner: false,
        theme: buildTheme(),
        builder: (context, child) => BrandWatermark(child: child ?? const SizedBox()),
        home: Api.loggedIn ? const HomePage() : const LoginPage(),
      );
}
