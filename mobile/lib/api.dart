import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:http/http.dart' as http;

class ApiException implements Exception {
  final String message;
  final int? status;
  ApiException(this.message, [this.status]);
  @override
  String toString() => message;
}

/// Talks to the FuelTrack server. Tries each saved address (office Wi-Fi first, then internet)
/// and remembers the one that answers. Tokens are kept in the iPhone Keychain.
class Api {
  static const _store = FlutterSecureStorage();
  static String? baseUrl;
  static String? _access, _refresh;
  static List<String> addresses = [];

  static Future<void> load() async {
    _access = await _store.read(key: 'access');
    _refresh = await _store.read(key: 'refresh');
    baseUrl = await _store.read(key: 'baseUrl');
    final a = await _store.read(key: 'addresses');
    addresses = a == null ? [] : List<String>.from(jsonDecode(a));
  }

  static bool get loggedIn => _access != null;

  static String normalize(String url) {
    var u = url.trim();
    if (u.isEmpty) return u;
    if (!u.startsWith('http://') && !u.startsWith('https://')) u = 'http://$u';
    if (u.endsWith('/')) u = u.substring(0, u.length - 1);
    if (RegExp(r'^http://[^/:]+$').hasMatch(u)) u = '$u:5080';
    return u;
  }

  static Future<void> saveAddresses(List<String> list) async {
    addresses = list.map(normalize).where((e) => e.isNotEmpty).toSet().toList();
    await _store.write(key: 'addresses', value: jsonEncode(addresses));
  }

  /// Finds a server address that answers (office first, then internet).
  static Future<bool> findServer() async {
    final candidates = <String>{if (baseUrl != null) baseUrl!, ...addresses}.toList();
    for (final url in candidates) {
      try {
        final r = await http.get(Uri.parse('$url/api/health')).timeout(const Duration(seconds: 4));
        if (r.statusCode == 200) {
          baseUrl = url;
          await _store.write(key: 'baseUrl', value: url);
          return true;
        }
      } catch (_) {}
    }
    return false;
  }

  static Future<void> login(String server, String employeeNo, String password) async {
    final url = normalize(server);
    await saveAddresses([url, ...addresses]);
    baseUrl = url;
    await _store.write(key: 'baseUrl', value: url);
    http.Response r;
    try {
      r = await http
          .post(Uri.parse('$url/api/auth/login'), headers: {'Content-Type': 'application/json'},
              body: jsonEncode({'employeeNo': employeeNo, 'password': password}))
          .timeout(const Duration(seconds: 15));
    } on TimeoutException {
      throw ApiException('No answer from $url. Check that the server is running, the PC firewall allows port 5080, '
          'your phone is on the office Wi-Fi, and Settings → FuelTrack → Local Network is on.');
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
      final r = await http.post(Uri.parse('$baseUrl/api/auth/refresh'),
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
        if (_access != null) 'Authorization': 'Bearer $_access',
      };

  static Future<dynamic> get(String path) => _send('GET', path);
  static Future<dynamic> post(String path, [Object? body]) => _send('POST', path, body);
  static Future<dynamic> put(String path, [Object? body]) => _send('PUT', path, body);

  static Future<dynamic> _send(String method, String path, [Object? body]) async {
    if (baseUrl == null && !await findServer()) throw ApiException('Server not reachable. Connect to office Wi-Fi or the internet.');
    Future<http.Response> go() {
      final uri = Uri.parse('$baseUrl$path');
      final b = body == null ? null : jsonEncode(body);
      final Future<http.Response> f = switch (method) {
        'POST' => http.post(uri, headers: _headers, body: b),
        'PUT' => http.put(uri, headers: _headers, body: b),
        _ => http.get(uri, headers: _headers),
      };
      return f.timeout(const Duration(seconds: 45));
    }

    http.Response r;
    try {
      r = await go();
    } on TimeoutException {
      throw ApiException('The server took too long to answer. Your data is saved and will be sent later.');
    } on Exception catch (e) {
      if (e is! SocketException && e is! http.ClientException) rethrow;
      if (await findServer()) {
        r = await go();
      } else {
        throw ApiException('Server not reachable. Your data is saved on the phone and will be sent later.');
      }
    }
    if (r.statusCode == 401 && await _tryRefresh()) r = await go();
    if (r.statusCode == 401) throw ApiException('Please log in again.', 401);
    if (r.statusCode >= 400) throw ApiException(_message(r) ?? 'Server error (${r.statusCode})', r.statusCode);
    if (r.body.isEmpty) return null;
    return jsonDecode(r.body);
  }

  /// Uploads a photo or document (multipart).
  static Future<void> upload(String path, String filePath, {String field = 'file'}) async {
    if (baseUrl == null && !await findServer()) throw ApiException('Server not reachable.');
    Future<http.StreamedResponse> go() async {
      final req = http.MultipartRequest('POST', Uri.parse('$baseUrl$path'));
      if (_access != null) req.headers['Authorization'] = 'Bearer $_access';
      req.files.add(await http.MultipartFile.fromPath(field, filePath));
      return req.send().timeout(const Duration(seconds: 90));
    }

    var r = await go();
    if (r.statusCode == 401 && await _tryRefresh()) r = await go();
    if (r.statusCode >= 400) throw ApiException('Upload failed (${r.statusCode})', r.statusCode);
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
