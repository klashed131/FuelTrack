import 'package:flutter/material.dart' hide Text;
import 'package:intl/intl.dart';
import 't.dart';
import '../app_state.dart';
import 'approvals_page.dart';
import 'portal_page.dart';
import 'requests_page.dart';
import 'team_page.dart';
import 'theme.dart';

/// All notifications: top-up requests and decisions, cards loaded, synced data, findings.
class NotificationsPage extends StatefulWidget {
  const NotificationsPage({super.key});
  @override
  State<NotificationsPage> createState() => _NotificationsPageState();
}

class _NotificationsPageState extends State<NotificationsPage> {
  bool _loading = true;

  @override
  void initState() {
    super.initState();
    AppState.I.addListener(_refresh);
    AppState.I.refreshInbox(alert: false).whenComplete(() { if (mounted) setState(() => _loading = false); });
  }

  @override
  void dispose() {
    AppState.I.removeListener(_refresh);
    super.dispose();
  }

  void _refresh() { if (mounted) setState(() {}); }

  IconData _icon(String title) {
    final t = title.toLowerCase();
    if (t.contains('reject')) return Icons.cancel_outlined;
    if (t.contains('approv') || t.contains('loaded')) return Icons.check_circle_outline;
    if (t.contains('information') || t.contains('explanation') || t.contains('replied')) return Icons.help_outline;
    if (t.contains('top-up') || t.contains('تعبئة')) return Icons.local_gas_station_outlined;
    if (t.contains('synced') || t.contains('received')) return Icons.cloud_done_outlined;
    return Icons.notifications_none;
  }

  void _open(Map<String, dynamic> n) {
    AppState.I.markRead(n);
    final link = '${n['link'] ?? ''}';
    final office = isOfficeRole(AppState.I.me?['role'] as String?);
    Widget? page;
    if (link.startsWith('/topups')) {
      page = office ? const ApprovalsPage() : const RequestsPage();
    } else if (link.startsWith('/trips/') && link.length > 8) {
      page = ServerTripPage(tripId: link.substring(7), title: '${n['title']}');
    } else if ((link.startsWith('/findings') || link.startsWith('/driver')) && office) {
      page = const TeamPage();
    } else if (_portalRoute(link) case final String r) {
      // v0.17.14 (audit): to-do, vehicle-care and fleet notifications used to open nothing in the app
      page = PortalPage(route: r, title: '${n['title']}');
    }
    if (page != null) Navigator.push(context, MaterialPageRoute(builder: (_) => page!));
  }

  /// The portal page a notification link points to (same mapping as the portal's bell).
  static String? _portalRoute(String link) {
    if (link == '#/todo' || link == 'todo') return 'fleet?t=todo';
    if (link.startsWith('care:inspection:')) return 'care?ins=${link.substring(16)}';
    if (link.startsWith('care:check:')) return 'care?check=${link.substring(11)}';
    if (link.startsWith('care:')) return 'care';
    if (link.startsWith('fleet:day:')) return 'fleet?t=drivers&day=${link.substring(10)}';
    if (link.startsWith('fleet:')) return 'fleet';
    if (link.startsWith('#/')) return link.substring(2);
    return null;
  }

  @override
  Widget build(BuildContext context) {
    final items = AppState.I.inbox;
    return Scaffold(
      appBar: AppBar(title: const Text('Notifications'), actions: [
        if (AppState.I.unread > 0)
          TextButton(
            onPressed: () { for (final n in [...items]) { AppState.I.markRead(n); } },
            child: const Text('Mark all read'),
          ),
      ]),
      body: RefreshIndicator(
        onRefresh: () => AppState.I.refreshInbox(alert: false),
        child: _loading && items.isEmpty
            ? const Center(child: CircularProgressIndicator())
            : items.isEmpty
                ? ListView(children: const [SizedBox(height: 120), Center(child: Text('No notifications yet.', style: TextStyle(color: Brand.ink2)))])
                : ListView.separated(
                    padding: const EdgeInsets.all(16),
                    itemCount: items.length,
                    separatorBuilder: (_, __) => const SizedBox(height: 8),
                    itemBuilder: (_, i) {
                      final n = items[i];
                      final unread = n['isRead'] != true;
                      final when = DateTime.tryParse('${n['createdUtc']}Z'.replaceAll('ZZ', 'Z'))?.toLocal();
                      return Panel(
                        padding: const EdgeInsets.all(14),
                        onTap: () => _open(n),
                        child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
                          Container(
                            width: 40, height: 40,
                            decoration: BoxDecoration(color: unread ? Brand.soft : const Color(0xFFF1F3F8), borderRadius: BorderRadius.circular(12)),
                            child: Icon(_icon('${n['title']}'), color: unread ? Brand.primary : Brand.ink2),
                          ),
                          const SizedBox(width: 12),
                          Expanded(child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                            Row(children: [
                              Expanded(child: Text('${n['title']}', style: TextStyle(fontWeight: unread ? FontWeight.w800 : FontWeight.w600))),
                              if (unread) Container(width: 9, height: 9, decoration: const BoxDecoration(color: Brand.primary, shape: BoxShape.circle)),
                            ]),
                            const SizedBox(height: 3),
                            Text('${n['body']}', style: const TextStyle(color: Brand.ink2, height: 1.35)),
                            if (when != null) ...[
                              const SizedBox(height: 4),
                              Text(DateFormat('d MMM, HH:mm').format(when), style: const TextStyle(color: Brand.ink2, fontSize: 12)),
                            ],
                          ])),
                        ]),
                      );
                    },
                  ),
      ),
    );
  }
}

/// Bell with the number of unread notifications (home screen toolbar).
class NotificationBell extends StatelessWidget {
  const NotificationBell({super.key});
  @override
  Widget build(BuildContext context) {
    final n = AppState.I.unread;
    return IconButton(
      onPressed: () => Navigator.push(context, MaterialPageRoute(builder: (_) => const NotificationsPage())),
      icon: Badge(
        isLabelVisible: n > 0,
        label: Text(n > 9 ? '9+' : '$n'),
        child: const Icon(Icons.notifications_none_rounded),
      ),
    );
  }
}
