import '../fleet_service.dart';
import '../trip_service.dart';
import 'package:flutter/material.dart' hide Text;
import 't.dart';
import '../i18n.dart';
import '../api.dart';
import '../app_state.dart';
import '../db.dart';
import 'home_page.dart';
import 'main_shell.dart';
import 'theme.dart';

class LoginPage extends StatefulWidget {
  const LoginPage({super.key});
  @override
  State<LoginPage> createState() => _LoginPageState();
}

class _LoginPageState extends State<LoginPage> {
  final _server = TextEditingController(text: Api.permanentUrl);  // one address for everyone
  final _user = TextEditingController();
  final _pass = TextEditingController();
  bool _busy = false;
  bool _showServer = false;  // hidden: everyone uses tarahum-nexus.com
  bool _remember = true;
  String? _error;

  Future<void> _login() async {
    if (_server.text.trim().isEmpty || _user.text.trim().isEmpty || _pass.text.isEmpty) {
      setState(() => _error = 'Enter your username and password.');
      return;
    }
    setState(() { _busy = true; _error = null; });
    try {
      await Api.login(_server.text, _user.text.trim(), _pass.text);
      await LocalDb.put('remember', _remember);
      await AppState.I.pull();
      if (AppState.I.me?['mustChangePassword'] == true && mounted) await _changePassword();
      // v0.13.31: a trip or fleet day still running on this phone carries on after signing in again
      if (TripService.I.active == null) await TripService.I.restore();
      if (FleetService.I.day == null) await FleetService.I.restore();
      if (!mounted) return;
      Navigator.pushReplacement(context, MaterialPageRoute(builder: (_) => const MainShell()));
    } catch (e) {
      setState(() => _error = e.toString().contains('Failed host lookup') || e.toString().contains('Connection')
          ? 'Could not reach the server. Check the address and that your phone is on the office Wi-Fi.'
          : e.toString());
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _changePassword() async {
    final cur = TextEditingController(text: _pass.text), nw = TextEditingController();
    await showDialog(context: context, barrierDismissible: false, builder: (ctx) => AlertDialog(
      title: const Text('Choose your own password'),
      content: Column(mainAxisSize: MainAxisSize.min, children: [
        const Text('For security, set a new password (at least 8 characters).'),
        const SizedBox(height: 12),
        TextField(controller: nw, obscureText: true, decoration: InputDecoration(labelText: tr('New password'))),
      ]),
      actions: [FilledButton(onPressed: () async {
        try {
          await Api.post('/api/auth/change-password', {'currentPassword': cur.text, 'newPassword': nw.text});
          if (ctx.mounted) Navigator.pop(ctx);
        } catch (e) {
          if (ctx.mounted) snack(ctx, e.toString(), error: true);
        }
      }, child: const Text('Save'))],
    ));
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      body: ListView(padding: EdgeInsets.zero, children: [
        // Brand header: Tarahum logo on dark blue with the emblem as a watermark
        Container(
          padding: EdgeInsets.fromLTRB(24, MediaQuery.of(context).padding.top + 28, 24, 30),
          decoration: const BoxDecoration(gradient: Brand.heroGradient, borderRadius: BorderRadius.vertical(bottom: Radius.circular(32))),
          clipBehavior: Clip.antiAlias,
          child: Stack(clipBehavior: Clip.none, children: [
            Positioned(left: -70, bottom: -90, width: 240, height: 240,
                child: Opacity(opacity: .08, child: Image.asset('assets/brand/emblem_white.png'))),
            Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              // Logo always top right, in English and Arabic
              Directionality(textDirection: TextDirection.ltr, child: Row(children: [
                const LangSwitch(dark: true),
                const Spacer(),
                Image.asset('assets/brand/logo_white.png', height: 54),
              ])),
              const SizedBox(height: 34),
              const Text('TARAHUM NEXUS', style: TextStyle(color: Brand.gold2, fontWeight: FontWeight.w800, letterSpacing: 2.4, fontSize: 12)),
              const SizedBox(height: 6),
              const Text('Fleet & Fuel Management', style: TextStyle(color: Colors.white, fontSize: 28, fontWeight: FontWeight.w800, height: 1.15, letterSpacing: -.4)),
              const SizedBox(height: 6),
              const Text('Tarahum Charity Foundation', style: TextStyle(color: Color(0xFFB9C5EA), fontSize: 15)),
            ]),
          ]),
        ),
        Padding(padding: const EdgeInsets.fromLTRB(22, 26, 22, 24), child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          const Text('Sign in', style: TextStyle(fontSize: 24, fontWeight: FontWeight.w800, letterSpacing: -.4)),
          const SizedBox(height: 16),
          if (_showServer) ...[
            TextField(controller: _server, keyboardType: TextInputType.url, autocorrect: false,
                decoration: InputDecoration(labelText: tr('Server address'), hintText: tr('tarahum-nexus.com'), prefixIcon: Icon(Icons.dns_outlined))),
            const SizedBox(height: 12),
          ],
          TextField(controller: _user, autocorrect: false, textCapitalization: TextCapitalization.characters, decoration: InputDecoration(labelText: tr('Username'), hintText: tr('Your employee ID, e.g. TCF007'), prefixIcon: Icon(Icons.person_outline))),
          const SizedBox(height: 12),
          TextField(controller: _pass, obscureText: true, onSubmitted: (_) => _login(),
              decoration: InputDecoration(labelText: tr('Password'), prefixIcon: Icon(Icons.lock_outline))),
          CheckboxListTile(
            contentPadding: EdgeInsets.zero, controlAffinity: ListTileControlAffinity.leading, dense: true,
            value: _remember, onChanged: (v) => setState(() => _remember = v ?? true),
            title: const Text('Remember me'), subtitle: const Text('Stay signed in on this phone'),
          ),
          if (_error != null) Padding(padding: const EdgeInsets.only(top: 12), child: Text(_error!, style: const TextStyle(color: Brand.bad))),
          const SizedBox(height: 20),
          FilledButton(onPressed: _busy ? null : _login, style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
              child: _busy ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5, color: Colors.white)) : const Text('Sign in', style: TextStyle(fontSize: 17))),
          const SizedBox(height: 8),
          if (!_showServer)
            Center(child: TextButton(onPressed: () => setState(() => _showServer = true),
                child: const Text('Server settings', style: TextStyle(color: Brand.ink2, fontSize: 13)))),
          const SizedBox(height: 28),
          Text('$copyright\nDeveloped by $developer', textAlign: TextAlign.center, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
        ])),
      ]),
    );
  }
}
