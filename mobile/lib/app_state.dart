import 'package:flutter/foundation.dart';
import 'api.dart';
import 'db.dart';
import 'trip_service.dart' show Notify;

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
  /// Full notification list (mine + my role, e.g. procurement), newest first.
  List<Map<String, dynamic>> inbox = [];
  int get unread => inbox.where((n) => n['isRead'] != true).length;
  List<Map<String, dynamic>> cardStatus = [];   // balance & usage per card (from the server)
  Map<String, double> unsent = {'trips': 0, 'km': 0, 'litres': 0, 'cost': 0};  // trips on the phone not yet sent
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
    final cs = await LocalDb.get('cardStatus');
    if (cs is List) cardStatus = _list(cs);
    await refreshUnsent();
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

  /// Fetches notifications; new ones also pop up as phone notifications (not on the very first check).
  Future<void> refreshInbox({bool alert = true}) async {
    try {
      final l = await Api.get('/api/notifications');
      inbox = _list(l);
      final saved = await LocalDb.get('seenNotes');
      final seen = <String>{...((saved is List) ? saved.cast<String>() : const <String>[])};
      final fresh = inbox.where((n) => n['isRead'] != true && !seen.contains(n['id'])).toList();
      if (alert && saved is List) {
        // v0.13.35: each notice alerts once on the phone (shared with the fleet check, so never twice)
        for (final n in fresh.take(3)) { await Notify.once(n); }
      }
      seen.addAll(inbox.map((n) => '${n['id']}'));
      await LocalDb.put('seenNotes', seen.toList().reversed.take(400).toList());
      notifyListeners();
    } catch (_) {/* offline: keep the last list */}
  }

  Future<void> markRead(Map<String, dynamic> n) async {
    if (n['isRead'] == true) return;
    n['isRead'] = true;
    notifyListeners();
    try { await Api.post('/api/notifications/${n['id']}/read'); } catch (_) {}
  }

  /// Downloads my cars, cards, prices, settings and notifications.
  Future<void> pull() async {
    // ask for everything at once instead of one after the other
    final cardsF = Api.get('/api/topups/cards').then<dynamic>((v) => v, onError: (_) => null);
    final brandF = Api.get('/api/branding').then<dynamic>((v) => v, onError: (_) => null);
    final p = Map<String, dynamic>.from(await Api.get('/api/sync/pull'));
    await LocalDb.put('pull', p);
    _apply(p);
    final addrs = (config['serverAddresses'] as List?)?.cast<String>() ?? const <String>[];
    if (addrs.isNotEmpty) await Api.saveAddresses([...Api.addresses, ...addrs]);
    try {
      final cs = await cardsF;
      if (cs is List) {
        // newer servers return {card, openRequest}; older ones return the card fields directly
        cardStatus = cs.map((x) {
          final m = Map<String, dynamic>.from(x as Map);
          return m['card'] is Map ? (Map<String, dynamic>.from(m['card'] as Map)..['openRequest'] = m['openRequest']) : m;
        }).toList();
        await LocalDb.put('cardStatus', cardStatus);
      }
    } catch (_) {}
    await refreshUnsent();
    try {
      final b = await brandF;
      if (b is Map && b['organizationName'] is String) {
        organization = b['organizationName'];
        await LocalDb.put('organization', organization);
      }
    } catch (_) {}
    await refreshInbox();
    notifyListeners();
  }

  Future<void> refreshPending() async {
    pending = await LocalDb.pendingCount();
    await refreshUnsent();
    notifyListeners();
  }

  /// Trips confirmed on this phone but not yet sent — added to the usage figures so they update immediately.
  Future<void> refreshUnsent() async {
    final d = await LocalDb.db;
    final r = await d.rawQuery("SELECT COUNT(*) n, SUM(CASE WHEN COALESCE(odo_km,0) > 0 THEN odo_km ELSE COALESCE(gps_km,0) END) km, SUM(COALESCE(litres,0)) l, SUM(COALESCE(cost,0)) c "
        "FROM trips WHERE synced = 0 AND status = 'Completed'");
    final row = r.first;
    unsent = {
      'trips': ((row['n'] as num?) ?? 0).toDouble(), 'km': ((row['km'] as num?) ?? 0).toDouble(),
      'litres': ((row['l'] as num?) ?? 0).toDouble(), 'cost': ((row['c'] as num?) ?? 0).toDouble(),
    };
    final b = await d.rawQuery('SELECT SUM(COALESCE(total,0)) t FROM receipts WHERE synced = 0 AND COALESCE(personal,0) = 0');
    unsentBillsAed = ((b.first['t'] as num?) ?? 0).toDouble();
  }

  /// Fuel bills saved on this phone but not sent yet (already taken off the balance shown).
  double unsentBillsAed = 0;

  /// Money left on the card: office figure (top-ups minus bills) minus bills not sent yet.
  double? balance(Map<String, dynamic>? c) {
    final b = (c?['balanceAed'] as num?)?.toDouble();
    return b == null ? null : b - unsentBillsAed;
  }

  /// Usage since the last top-up and this month (server figures + trips still on the phone).
  Map<String, double> usage(Map<String, dynamic> c, {bool month = false}) {
    double n(String k) => ((c[k] as num?) ?? 0).toDouble();
    return month
        ? {'trips': n('monthTrips') + unsent['trips']!, 'km': n('monthKm') + unsent['km']!, 'litres': n('monthLitres') + unsent['litres']!, 'cost': n('monthCostAed') + unsent['cost']!}
        : {'trips': n('tripsSinceTopUp') + unsent['trips']!, 'km': n('kmSinceTopUp') + unsent['km']!, 'litres': n('litresSinceTopUp') + unsent['litres']!, 'cost': n('tripCostSinceTopUpAed') + unsent['cost']!};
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
