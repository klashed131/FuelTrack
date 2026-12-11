import 'package:flutter/foundation.dart';
import 'api.dart';
import 'db.dart';

const developer = 'Faraz Moula';
String get copyright => '© ${DateTime.now().year} Faraz Moula. All rights reserved.';

/// What the server told us last time (cached on the phone so the app works offline).
class AppState extends ChangeNotifier {
  static final AppState I = AppState._();
  AppState._();

  Map<String, dynamic>? me;
  List<Map<String, dynamic>> vehicles = [];
  List<Map<String, dynamic>> cards = [];
  List<Map<String, dynamic>> prices = [];
  List<Map<String, dynamic>> notifications = [];
  Map<String, dynamic> config = {'idleAlertMinutes': 5, 'odometerGpsTolerancePct': 15, 'serverAddresses': []};
  String organization = 'Tarahum Charity Foundation';
  int pending = 0;
  String? lastSyncMessage;
  DateTime? lastSync;

  Future<void> loadCache() async {
    final pull = await LocalDb.get('pull');
    if (pull is Map) _apply(Map<String, dynamic>.from(pull));
    final org = await LocalDb.get('organization');
    if (org is String) organization = org;
    final ls = await LocalDb.get('lastSync');
    if (ls is String) lastSync = DateTime.tryParse(ls);
    pending = await LocalDb.pendingCount();
    notifyListeners();
  }

  void _apply(Map<String, dynamic> p) {
    me = p['me'] == null ? null : Map<String, dynamic>.from(p['me']);
    vehicles = _list(p['vehicles']);
    cards = _list(p['cards']);
    prices = _list(p['prices']);
    notifications = _list(p['notifications']);
    if (p['config'] is Map) config = Map<String, dynamic>.from(p['config']);
  }

  static List<Map<String, dynamic>> _list(dynamic v) =>
      v is List ? v.map((e) => Map<String, dynamic>.from(e as Map)).toList() : <Map<String, dynamic>>[];

  /// Downloads my cars, cards, prices, settings and notifications.
  Future<void> pull() async {
    final p = Map<String, dynamic>.from(await Api.get('/api/sync/pull'));
    await LocalDb.put('pull', p);
    _apply(p);
    final addrs = (config['serverAddresses'] as List?)?.cast<String>() ?? const <String>[];
    if (addrs.isNotEmpty) await Api.saveAddresses([...Api.addresses, ...addrs]);
    try {
      final b = await Api.get('/api/branding');
      if (b is Map && b['organizationName'] is String) {
        organization = b['organizationName'];
        await LocalDb.put('organization', organization);
      }
    } catch (_) {}
    notifyListeners();
  }

  Future<void> refreshPending() async {
    pending = await LocalDb.pendingCount();
    notifyListeners();
  }

  void setSynced(String? message) {
    lastSync = DateTime.now();
    lastSyncMessage = message;
    LocalDb.put('lastSync', lastSync!.toIso8601String());
    notifyListeners();
  }

  Map<String, dynamic>? vehicle(String? id) =>
      vehicles.where((v) => v['id'] == id).firstOrNull ?? vehicles.firstOrNull;

  /// Litres per 100 km for a car: learned real figure if known, otherwise rated × 1.15 (city driving).
  double lPer100(Map<String, dynamic> v) =>
      (v['learnedLPer100Km'] as num?)?.toDouble() ?? ((v['ratedLPer100Km'] as num?)?.toDouble() ?? 8) * 1.15;

  double? price(String grade) =>
      (prices.where((p) => p['grade'] == grade).firstOrNull?['priceAed'] as num?)?.toDouble();

  int get idleMinutes => (config['idleAlertMinutes'] as num?)?.toInt() ?? 5;
  bool get isDriver => me?['isDriver'] == true;
}

const gradeNames = {'EPlus91': 'E-Plus 91', 'Special95': 'Special 95', 'Super98': 'Super 98', 'Diesel': 'Diesel'};
