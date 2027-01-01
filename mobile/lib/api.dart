import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;
import 'package:http/io_client.dart';
import 'i18n.dart';

class ApiException implements Exception {
  final String message;
  final int? status;
  ApiException(this.message, [this.status]);
  @override
  String toString() => message;
}

/// Talks to the Tarahum Nexus server (tarahum-nexus.com). Tries each saved address (office Wi-Fi first, then internet)
/// and remembers the one that answers. Tokens are kept in the iPhone Keychain.
class Api {
  // v0.13.52: readable after the first unlock, so the app can send the route when iOS wakes it in the background
  // with the phone locked (working-hours recording). Older phones keep their sign-in: moved over once in load().
  static const _store = FlutterSecureStorage(iOptions: IOSOptions(accessibility: KeychainAccessibility.first_unlock));
  static const _oldStore = FlutterSecureStorage();
  static String? baseUrl;
  /// v0.15: when the server last answered, and when it last could not be reached (for the "server can't be reached" banner)
  static DateTime? lastOkUtc, lastNetFailUtc;
  static String? _access, _refresh;
  static List<String> addresses = [];

  /// One shared connection (kept alive between requests) with a short connect timeout,
  /// so an address that can't be reached (e.g. office Wi-Fi when you're outside) fails in seconds, not 45.
  static final http.Client _http = IOClient(HttpClient()
    ..userAgent = Platform.isAndroid ? 'Mozilla/5.0 (Linux; Android) Tarahum Nexus/0.21' : 'Mozilla/5.0 (iPhone; CPU iPhone OS like Mac OS X) Tarahum Nexus/0.21'
    ..connectionTimeout = const Duration(seconds: 8)
    ..idleTimeout = const Duration(seconds: 30));

  static Future<void> _moveOldKeys() async {
    if (!Platform.isIOS) return;
    for (final k in const ['access', 'refresh', 'baseUrl', 'addresses']) {
      try {
        if (await _store.read(key: k) != null) continue;
        final v = await _oldStore.read(key: k);
        if (v == null) continue;
        await _oldStore.delete(key: k);
        await _store.write(key: k, value: v);
      } catch (_) {}
    }
  }

  static Future<void> load() async {
    await _moveOldKeys();
    _access = await _store.read(key: 'access');
    _refresh = await _store.read(key: 'refresh');
    baseUrl = await _store.read(key: 'baseUrl');
    final a = await _store.read(key: 'addresses');
    addresses = a == null ? [] : List<String>.from(jsonDecode(a));
    // One address for everyone: move phones off old temporary links / office IPs / tarahumdrive.com to tarahum-nexus.com (v0.21.0)
    if (baseUrl != permanentUrl) {
      baseUrl = permanentUrl;
      await _store.write(key: 'baseUrl', value: permanentUrl);
    }
    await saveAddresses(addresses);
  }

  static bool _keep(String u) => u.isNotEmpty && !u.contains('trycloudflare.com');

  static bool get loggedIn => _access != null;
  /// (access, refresh) — handed to the portal opened inside the app.
  static (String?, String?) get tokens => (_access, _refresh);

  /// Permanent internet address of the office server (Cloudflare tunnel) - works from anywhere.
  static const permanentUrl = 'https://tarahum-nexus.com';
  /// v0.21.0: the old address still answers (same server) - kept as a second address so nothing breaks while Cloudflare moves over.
  static const backupUrl = 'https://tarahumdrive.com';

  static String normalize(String url) {
    var u = url.trim();
    if (u.isEmpty) return u;
    if (!u.startsWith('http://') && !u.startsWith('https://')) {
      // Office PC address (IP, .local or a plain name) -> http on port 5080; an internet name -> https
      final host = u.split('/').first.split(':').first;
      final local = RegExp(r'^\d+\.\d+\.\d+\.\d+$').hasMatch(host) || !host.contains('.') || host.endsWith('.local');
      u = local ? 'http://$u' : 'https://$u';
    }
    if (u.endsWith('/')) u = u.substring(0, u.length - 1);
    if (RegExp(r'^http://[^/:]+$').hasMatch(u)) u = '$u:5080';
    return u;
  }

  static Future<void> saveAddresses(List<String> list) async {
    addresses = {permanentUrl, backupUrl, ...list.map(normalize).where(_keep)}.toList();
    await _store.write(key: 'addresses', value: jsonEncode(addresses));
  }

  /// Why the last connection test failed (shown in Settings), e.g. "HTTP 403" or the network error.
  static String? lastError;

  /// Finds a server address that answers (office first, then internet).
  static Future<bool> findServer() async {
    final candidates = <String>{if (baseUrl != null) baseUrl!, ...addresses, permanentUrl, backupUrl}.toList();
    if (candidates.isEmpty) return false;
    // Try every address at the same time and use the first one that answers.
    final done = Completer<String?>();
    var left = candidates.length;
    for (final url in candidates) {
      final wait = Duration(seconds: url.startsWith('https://') ? 12 : 5);
      _http.get(Uri.parse('$url/api/health')).timeout(wait).then((r) {
        if (r.statusCode == 200) {
          if (!done.isCompleted) done.complete(url);
        } else if (url == permanentUrl) {
          lastError = 'HTTP ${r.statusCode}${r.body.contains('cloudflare') ? ' (blocked by Cloudflare)' : ''}';
        }
      }).catchError((e) {
        if (url == permanentUrl) lastError = e is TimeoutException ? 'no answer within 12 s' : e.toString();
      }).whenComplete(() {
        if (--left == 0 && !done.isCompleted) done.complete(null);
      });
    }
    final url = await done.future;
    if (url == null) return false;
    lastError = null;
    if (url != baseUrl) {
      baseUrl = url;
      await _store.write(key: 'baseUrl', value: url);
    }
    return true;
  }

  static Future<void> login(String server, String employeeNo, String password) async {
    final url = normalize(server);
    await saveAddresses([url, ...addresses]);
    baseUrl = url;
    await _store.write(key: 'baseUrl', value: url);
    http.Response r;
    try {
      r = await _http
          .post(Uri.parse('$url/api/auth/login'), headers: {'Content-Type': 'application/json'},
              body: jsonEncode({'employeeNo': employeeNo, 'password': password}))
          .timeout(const Duration(seconds: 15));
    } on TimeoutException {
      throw ApiException('No answer from $url. Check that the server is running, the PC firewall allows port 5080, '
          'your phone is on the office Wi-Fi, and Settings → Tarahum Nexus → Local Network is on.');
    } on Exception catch (e) {
      if (e is SocketException || e is http.ClientException) {
        throw ApiException('Could not connect to $url. Check the address, that the server is running, and that your phone is on the office Wi-Fi.');
      }
      rethrow;
    }
    if (r.statusCode != 200) throw ApiException(_message(r) ?? 'Login failed (${r.statusCode})', r.statusCode);
    await _saveTokens(jsonDecode(r.body));
  }

  static Future<void> logout() async {
    _access = _refresh = null;
    await _store.delete(key: 'access');
    await _store.delete(key: 'refresh');
  }

  static Future<void> _saveTokens(Map<String, dynamic> t) async {
    _access = t['accessToken'];
    _refresh = t['refreshToken'];
    await _store.write(key: 'access', value: _access);
    await _store.write(key: 'refresh', value: _refresh);
  }

  static Future<bool> _tryRefresh() async {
    if (_refresh == null || baseUrl == null) return false;
    try {
      final r = await _http.post(Uri.parse('$baseUrl/api/auth/refresh'),
          headers: {'Content-Type': 'application/json'}, body: jsonEncode({'refreshToken': _refresh}));
      if (r.statusCode != 200) return false;
      await _saveTokens(jsonDecode(r.body));
      return true;
    } catch (_) {
      return false;
    }
  }

  static Map<String, String> get _headers => {
        'Content-Type': 'application/json',
        'X-Lang': AppLang.code.value,
        if (_access != null) 'Authorization': 'Bearer $_access',
      };

  /// v0.14.4: the sign-in header, for map pictures loaded from the Tarahum server
  static Map<String, String> get authHeaders => {if (_access != null) 'Authorization': 'Bearer $_access'};
  static Future<dynamic> get(String path) => _send('GET', path);
  static Future<dynamic> post(String path, [Object? body]) => _send('POST', path, body);
  static Future<dynamic> put(String path, [Object? body]) => _send('PUT', path, body);
  static Future<dynamic> delete(String path) => _send('DELETE', path);

  static Future<dynamic> _send(String method, String path, [Object? body]) async {
    if (baseUrl == null && !await findServer()) throw ApiException('Server not reachable. Connect to office Wi-Fi or the internet.');
    Future<http.Response> go() {
      final uri = Uri.parse('$baseUrl$path');
      final b = body == null ? null : jsonEncode(body);
      final Future<http.Response> f = switch (method) {
        'POST' => _http.post(uri, headers: _headers, body: b),
        'PUT' => _http.put(uri, headers: _headers, body: b),
        'DELETE' => _http.delete(uri, headers: _headers),
        _ => _http.get(uri, headers: _headers),
      };
      return f.timeout(const Duration(seconds: 30));
    }

    http.Response r;
    try {
      r = await go();
    } on Exception catch (e) {
      if (e is! SocketException && e is! http.ClientException && e is! TimeoutException) rethrow;
      if (await findServer()) {
        try {
          r = await go();
        } on TimeoutException {
          throw ApiException('The server took too long to answer. Your data is saved and will be sent later.');
        }
      } else {
        lastNetFailUtc = DateTime.now().toUtc();
        throw ApiException('Server not reachable. Your data is saved on the phone and will be sent later.');
      }
    }
    lastOkUtc = DateTime.now().toUtc();
    if ((r.statusCode == 401 || r.statusCode == 403) && await _tryRefresh()) r = await go();
    if (r.statusCode == 401) throw ApiException('Please log in again.', 401);
    if (r.statusCode >= 400) throw ApiException(_message(r) ?? 'Server error (${r.statusCode})', r.statusCode);
    if (r.body.isEmpty) return null;
    return jsonDecode(r.body);
  }

  /// v0.17.17: POST that returns a file (e.g. Tarahum AI's spoken answer); empty when the server has none (204).
  static Future<List<int>> postBytes(String path, Object body) async {
    if (baseUrl == null && !await findServer()) throw ApiException('Server not reachable.');
    Future<http.Response> go() => _http.post(Uri.parse('$baseUrl$path'), headers: _headers, body: jsonEncode(body)).timeout(const Duration(seconds: 60));
    var r = await go();
    if ((r.statusCode == 401 || r.statusCode == 403) && await _tryRefresh()) r = await go();
    if (r.statusCode >= 400) throw ApiException(_message(r) ?? 'Server error (${r.statusCode})', r.statusCode);
    return r.bodyBytes;
  }

  /// Downloads a file (e.g. an invoice photo) with the sign-in token.
  static Future<List<int>> bytes(String path) async {
    if (baseUrl == null && !await findServer()) throw ApiException('Server not reachable.');
    Future<http.Response> go() => _http.get(Uri.parse('$baseUrl$path'), headers: _headers).timeout(const Duration(seconds: 60));
    var r = await go();
    if ((r.statusCode == 401 || r.statusCode == 403) && await _tryRefresh()) r = await go();
    if (r.statusCode >= 400) throw ApiException('Download failed (${r.statusCode})', r.statusCode);
    return r.bodyBytes;
  }

  /// Uploads a photo or document (multipart).
  static Future<void> upload(String path, String filePath, {String field = 'file'}) async {
    if (baseUrl == null && !await findServer()) throw ApiException('Server not reachable.');
    Future<http.StreamedResponse> go() async {
      final req = http.MultipartRequest('POST', Uri.parse('$baseUrl$path'));
      if (_access != null) req.headers['Authorization'] = 'Bearer $_access';
      req.files.add(await http.MultipartFile.fromPath(field, filePath));
      return _http.send(req).timeout(const Duration(seconds: 90));
    }

    var r = await go();
    if ((r.statusCode == 401 || r.statusCode == 403) && await _tryRefresh()) r = await go();
    if (r.statusCode >= 400) throw ApiException('Upload failed (${r.statusCode})', r.statusCode);
  }

  /// Form post with JSON in "data" and an optional photo (fleet day start/end, donor outcome). Returns the JSON answer.
  static Future<dynamic> form(String path, Map<String, dynamic> data, {String? photoPath, String field = 'photo'}) async {
    if (baseUrl == null && !await findServer()) throw ApiException('Server not reachable. Connect to office Wi-Fi or the internet.');
    Future<http.StreamedResponse> go() async {
      final req = http.MultipartRequest('POST', Uri.parse('$baseUrl$path'));
      req.headers.addAll(_headers..remove('Content-Type'));
      req.fields['data'] = jsonEncode(data);
      if (photoPath != null) req.files.add(await http.MultipartFile.fromPath(field, photoPath));
      return _http.send(req).timeout(const Duration(seconds: 90));
    }
    http.StreamedResponse r;
    try {
      r = await go();
    } on Exception catch (e) {
      if (e is! SocketException && e is! http.ClientException && e is! TimeoutException) rethrow;
      throw ApiException('Server not reachable. Check the internet and try again.');
    }
    if ((r.statusCode == 401 || r.statusCode == 403) && await _tryRefresh()) r = await go();
    final res = await http.Response.fromStream(r);
    if (res.statusCode >= 400) throw ApiException(_message(res) ?? 'Server error (${res.statusCode})', res.statusCode);
    return res.body.isEmpty ? null : jsonDecode(res.body);
  }

  /// Multipart post with plain fields and one file (item photos, voice notes). Returns the JSON answer.
  static Future<dynamic> multipart(String path, Map<String, String?> fields, String? filePath, {required String field, Map<String, List<int>>? bytes}) async {
    if (baseUrl == null && !await findServer()) throw ApiException('Server not reachable. Connect to office Wi-Fi or the internet.');
    Future<http.StreamedResponse> go() async {
      final req = http.MultipartRequest('POST', Uri.parse('$baseUrl$path'));
      req.headers.addAll(_headers..remove('Content-Type'));
      fields.forEach((k, v) { if (v != null) req.fields[k] = v; });
      if (filePath != null) req.files.add(await http.MultipartFile.fromPath(field, filePath));
      bytes?.forEach((k, v) => req.files.add(http.MultipartFile.fromBytes(k, v, filename: '$k.jpg')));   // v0.15: e.g. the small preview
      return _http.send(req).timeout(const Duration(seconds: 120));
    }
    http.StreamedResponse r;
    try {
      r = await go();
    } on Exception catch (e) {
      if (e is! SocketException && e is! http.ClientException && e is! TimeoutException) rethrow;
      throw ApiException('Server not reachable. Check the internet and try again.');
    }
    if ((r.statusCode == 401 || r.statusCode == 403) && await _tryRefresh()) r = await go();
    final res = await http.Response.fromStream(r);
    if (res.statusCode >= 400) throw ApiException(_message(res) ?? 'Server error (${res.statusCode})', res.statusCode);
    return res.body.isEmpty ? null : jsonDecode(res.body);
  }

  static String? _message(http.Response r) {
    try {
      final j = jsonDecode(r.body);
      if (j is Map && j['message'] != null) return j['message'];
      if (j is Map && j['title'] != null) return j['title'];
    } catch (_) {}
    return null;
  }
}
