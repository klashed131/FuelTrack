import 'package:flutter/material.dart';
import '../api.dart';
import '../app_state.dart';
import 'home_page.dart';
import 'theme.dart';

class LoginPage extends StatefulWidget {
  const LoginPage({super.key});
  @override
  State<LoginPage> createState() => _LoginPageState();
}

class _LoginPageState extends State<LoginPage> {
  final _server = TextEditingController(text: Api.baseUrl ?? '');
  final _user = TextEditingController();
  final _pass = TextEditingController();
  bool _busy = false;
  String? _error;

  Future<void> _login() async {
    if (_server.text.trim().isEmpty || _user.text.trim().isEmpty || _pass.text.isEmpty) {
      setState(() => _error = 'Fill in the server address, employee number and password.');
      return;
    }
    setState(() { _busy = true; _error = null; });
    try {
      await Api.login(_server.text, _user.text.trim(), _pass.text);
      await AppState.I.pull();
      if (AppState.I.me?['mustChangePassword'] == true && mounted) await _changePassword();
      if (!mounted) return;
      Navigator.pushReplacement(context, MaterialPageRoute(builder: (_) => const HomePage()));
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
        TextField(controller: nw, obscureText: true, decoration: const InputDecoration(labelText: 'New password')),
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
      body: SafeArea(
        child: ListView(padding: const EdgeInsets.fromLTRB(24, 40, 24, 24), children: [
          Center(child: Container(width: 72, height: 72, decoration: BoxDecoration(color: Brand.primary, borderRadius: BorderRadius.circular(20)),
              child: const Icon(Icons.local_gas_station_rounded, color: Colors.white, size: 40))),
          const SizedBox(height: 16),
          Text(AppState.I.organization, textAlign: TextAlign.center, style: const TextStyle(color: Brand.ink2, fontWeight: FontWeight.w600)),
          const Text('FuelTrack', textAlign: TextAlign.center, style: TextStyle(fontSize: 30, fontWeight: FontWeight.w800)),
          const SizedBox(height: 32),
          TextField(controller: _server, keyboardType: TextInputType.url, autocorrect: false,
              decoration: const InputDecoration(labelText: 'Server address', hintText: '192.168.1.20:5080', prefixIcon: Icon(Icons.dns_outlined))),
          const SizedBox(height: 12),
          TextField(controller: _user, autocorrect: false, decoration: const InputDecoration(labelText: 'Employee number', prefixIcon: Icon(Icons.badge_outlined))),
          const SizedBox(height: 12),
          TextField(controller: _pass, obscureText: true, onSubmitted: (_) => _login(),
              decoration: const InputDecoration(labelText: 'Password', prefixIcon: Icon(Icons.lock_outline))),
          if (_error != null) Padding(padding: const EdgeInsets.only(top: 12), child: Text(_error!, style: const TextStyle(color: Brand.bad))),
          const SizedBox(height: 20),
          FilledButton(onPressed: _busy ? null : _login, style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
              child: _busy ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.5, color: Colors.white)) : const Text('Sign in', style: TextStyle(fontSize: 17))),
          const SizedBox(height: 40),
          Text('$copyright\nDeveloped by $developer', textAlign: TextAlign.center, style: const TextStyle(color: Brand.ink2, fontSize: 12)),
        ]),
      ),
    );
  }
}
