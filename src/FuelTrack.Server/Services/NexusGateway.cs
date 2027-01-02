// v0.17.88 (agreed with Faraz Moula, 31 Dec 2026): Tarahum Nexus - one address (tarahum-nexus.ae) with the Nexus home,
// Tarahum Logistics under /logistics and Tarahum BMS under /bms, one sign-in, and the access rights of both apps set in Nexus.
// The Logistics server is the front door: it serves the home, the Logistics pages, and passes /bms to the BMS server on this
// computer (http://127.0.0.1:8765), signing who the person is so BMS opens without a second sign-in.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public static class NexusAccess
{
    public const string Key = "Nexus.Access", CookieKeySetting = "Nexus.CookieKey", SsoKeySetting = "Nexus.SsoKey", BmsUrlSetting = "Nexus.BmsUrl";
    public static readonly string[] BmsRoles = { "none", "staff", "admin", "super" };

    public static readonly string[] Sections = { "furniture", "clothing", "food" };
    /// <summary>v0.17.92: extra rights inside Tarahum Logistics, given per group or person in Nexus → Access rights.</summary>
    public static readonly (string Key, string Name, string NameAr)[] Perms =
    {
        ("vehicle3d", "Make and remake vehicle 3D models (Tripo3D)", "إنشاء وإعادة إنشاء نماذج المركبات ثلاثية الأبعاد (Tripo3D)"),
        ("settings", "Open Tarahum Nexus Settings (settings of all the software, health checks, backups)", "فتح إعدادات تراحم نكسس (إعدادات جميع البرامج، فحوصات السلامة، النسخ الاحتياطية)"),
    };
    /// <summary>A group. Built-in groups (drivers, helpers, supervisors, managers) take their people from the employee records.</summary>
    public class Group
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        public string Name { get; set; } = "";
        public string? Builtin { get; set; }            // drivers | helpers | supervisors | managers | null (people chosen)
        public bool Logistics { get; set; } = true;
        public string Bms { get; set; } = "none";
        public List<string>? Sections { get; set; }      // BMS sections; null = all
        public bool Warehouse { get; set; }              // BMS Warehouse stock-in staff
        public List<string> Perms { get; set; } = new();  // Logistics extra rights (v0.17.92)
    }
    public class Person
    {
        public List<string> Groups { get; set; } = new();
        public bool? Logistics { get; set; }
        public string? Bms { get; set; }
        public List<string>? Sections { get; set; }
        public bool? Warehouse { get; set; }
        public bool? Full { get; set; }                  // full access to everything (Nexus); default only the System Administrator
        public Dictionary<string, bool> Perms { get; set; } = new();   // his own yes/no for an extra right (else from groups)
    }
    public class Model { public List<Group> Groups { get; set; } = new(); public Dictionary<string, Person> People { get; set; } = new(); }
    public record Rights(bool Logistics, string Bms, List<string> Sections, bool Warehouse, bool Full, List<string>? Perms = null);

    public static readonly (string Key, string Name)[] Builtins = { ("drivers", "Drivers"), ("helpers", "Helpers"), ("supervisors", "Supervisors"), ("managers", "Managers") };
    public static bool InBuiltin(string b, Employee e) => b switch
    {
        "drivers" => e.FleetRole == FleetRole.Driver, "helpers" => e.FleetRole == FleetRole.Helper, "supervisors" => e.FleetRole == FleetRole.Supervisor,
        "managers" => e.Role is UserRole.Manager or UserRole.ProcurementManager, _ => false,
    };
    public static void EnsureBuiltins(Model m)
    {
        foreach (var (k, n) in Builtins.Reverse())
            if (!m.Groups.Any(g => g.Builtin == k)) m.Groups.Insert(0, new Group { Id = "b-" + k, Name = n, Builtin = k, Logistics = true, Bms = "none" });
    }
    public static bool IsSystemAdmin(Employee e) => string.Equals(e.EmployeeNo, "admin", StringComparison.OrdinalIgnoreCase);

    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    public static async Task<Model> LoadAsync(AppDbContext db, CancellationToken ct)
    {
        var v = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == Key, ct))?.Value;
        Model m; try { m = string.IsNullOrEmpty(v) ? new() : JsonSerializer.Deserialize<Model>(v, J) ?? new(); } catch { m = new(); }
        EnsureBuiltins(m); return m;
    }
    public static async Task SaveAsync(AppDbContext db, Model m, CancellationToken ct)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == Key, ct);
        var json = JsonSerializer.Serialize(m, J);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = Key, Value = json }); else row.Value = json;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>What a person may open (v0.17.91): full access (the System Administrator, or anyone given it) opens everything;
    /// otherwise the person's own settings win, else the best of his groups (built-in groups by his job, and chosen groups),
    /// else Logistics yes and BMS none.</summary>
    public static Rights Of(Model m, Employee e)
    {
        if (!e.IsActive) return new(false, "none", new(), false, false);
        m.People.TryGetValue(e.Id.ToString(), out var p);
        var full = p?.Full ?? IsSystemAdmin(e);
        if (full) return new(true, "super", Sections.ToList(), true, true, Perms.Select(x => x.Key).ToList());
        var groups = m.Groups.Where(g => g.Builtin is string b ? InBuiltin(b, e) : p?.Groups.Contains(g.Id) == true).ToList();
        var log = p?.Logistics ?? (groups.Count > 0 ? groups.Any(g => g.Logistics) : true);
        var bms = p?.Bms is string pb && BmsRoles.Contains(pb) ? pb : groups.Select(g => g.Bms).OrderByDescending(r => Array.IndexOf(BmsRoles, r)).FirstOrDefault() ?? "none";
        var secs = p?.Sections ?? (groups.Any(g => g.Bms != "none" && g.Sections is null) || !groups.Any(g => g.Sections is not null) ? Sections.ToList() : groups.Where(g => g.Sections is not null).SelectMany(g => g.Sections!).Distinct().ToList());
        var wh = p?.Warehouse ?? groups.Any(g => g.Warehouse);
        var perms = Perms.Select(x => x.Key).Where(k => p?.Perms.TryGetValue(k, out var own) == true ? own : groups.Any(g => g.Perms.Contains(k))).ToList();
        return new(log, bms, secs.Where(x => Sections.Contains(x)).ToList(), wh, false, perms);
    }

    /// <summary>May this person use an extra Logistics right (v0.17.92)?</summary>
    public static async Task<bool> CanAsync(AppDbContext db, Employee e, string perm, CancellationToken ct) =>
        Of(await LoadAsync(db, ct), e).Perms?.Contains(perm) == true;

    public static async Task<string> SecretAsync(AppDbContext db, string key, CancellationToken ct)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (row is not null && row.Value.Length >= 32) return row.Value;
        var v = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = v }); else row.Value = v;
        await db.SaveChangesAsync(ct);
        return v;
    }
    public static string Hmac(string secret, string text) => Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    // the Nexus sign-in cookie: employee id and expiry, signed
    public const string Cookie = "tarahum_nexus";
    public static string MakeCookie(string secret, Guid emp, DateTime untilUtc)
    {
        var body = $"{emp:N}.{new DateTimeOffset(untilUtc).ToUnixTimeSeconds()}";
        return body + "." + Hmac(secret, body);
    }
    public static Guid? ReadCookie(string secret, string? value)
    {
        var p = (value ?? "").Split('.'); if (p.Length != 3) return null;
        var body = p[0] + "." + p[1];
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hmac(secret, body)), Encoding.ASCII.GetBytes(p[2]))) return null;
        if (!long.TryParse(p[1], out var exp) || DateTimeOffset.FromUnixTimeSeconds(exp) < DateTimeOffset.UtcNow) return null;
        return Guid.TryParseExact(p[0], "N", out var g) ? g : null;
    }
}

public static class NexusGateway
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.None }) { Timeout = TimeSpan.FromMinutes(5) };
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase) { "Host", "Connection", "Transfer-Encoding", "Keep-Alive", "Upgrade", "Accept-Encoding", "Content-Length", "Content-Type",
        "X-Nexus-User", "X-Nexus-Name", "X-Nexus-Role", "X-Nexus-Ts", "X-Nexus-Sig", "X-Nexus-Extra" };

    /// <summary>v0.21.1: this PC or the office network (not the website).</summary>
    static bool LocalHost(string h)
    {
        if (h is "localhost" or "127.0.0.1" or "::1" or "[::1]") return true;
        if (!System.Net.IPAddress.TryParse(h, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31);
    }

    public static bool IsNexusHost(HttpContext ctx) => (ctx.Request.Host.Host ?? "").Contains("tarahum-nexus", StringComparison.OrdinalIgnoreCase);

    public static void Use(WebApplication app, Func<string> webVersion)
    {
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "/";
            var get = HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method);
            var host = ctx.Request.Host.Host ?? "";
            // v0.21.1 (asked 2 Jan 2027): a page opened on this PC or the office network over plain http (http://localhost:5080,
            // http://192.168.x.x:5080) goes to the website https://tarahum-nexus.com. Only pages - never /api, files or the phone apps.
            // If the internet is down, add ?local=1 to stay on the local address (remembered until the browser closes).
            if (get && !ctx.Request.IsHttps && LocalHost(host)
                && ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase)
                && !ctx.Request.Headers.ContainsKey("CF-Ray") && !ctx.Request.Headers.ContainsKey("CF-Connecting-IP")
                && !path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith("/app", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("/files", StringComparison.OrdinalIgnoreCase))
            {
                if (ctx.Request.Query["local"] == "1") ctx.Response.Cookies.Append("ft_local", "1", new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax });
                else if (ctx.Request.Cookies["ft_local"] != "1")
                {
                    var to = path is "/" or "/index.html" || path.StartsWith("/nexus", StringComparison.OrdinalIgnoreCase) ? "/" : path;
                    ctx.Response.Redirect("https://tarahum-nexus.com" + to + ctx.Request.QueryString); return;
                }
            }
            // v0.17.96: Nexus and BMS pages opened on tarahumdrive.com move to tarahum-nexus.com (Logistics itself stays on tarahumdrive.com)
            if (get && host.EndsWith("tarahumdrive.com", StringComparison.OrdinalIgnoreCase)
                && (ctx.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase))
                && (path.Equals("/nexus", StringComparison.OrdinalIgnoreCase) || path.Equals("/nexus/", StringComparison.OrdinalIgnoreCase)
                    || path.Equals("/bms", StringComparison.OrdinalIgnoreCase) || path.Equals("/bms/", StringComparison.OrdinalIgnoreCase)
                    || path.Equals("/bms/mobile", StringComparison.OrdinalIgnoreCase) || path.Equals("/bms/index.html", StringComparison.OrdinalIgnoreCase)))
            {
                var to = path.StartsWith("/nexus", StringComparison.OrdinalIgnoreCase) ? "/" : path;
                ctx.Response.Redirect("https://tarahum-nexus.com" + to + ctx.Request.QueryString); return;
            }
            // the Nexus home: the root of tarahum-nexus.ae, and /nexus on any address
            if (get && ((path == "/" && IsNexusHost(ctx)) || path.Equals("/nexus", StringComparison.OrdinalIgnoreCase) || path.Equals("/nexus/", StringComparison.OrdinalIgnoreCase)))
            { await HtmlAsync(ctx, Path.Combine(app.Environment.WebRootPath, "nexus.html"), webVersion()); return; }
            // Tarahum Logistics under /logistics (its files are the same as at the root)
            if (path.Equals("/logistics", StringComparison.OrdinalIgnoreCase)) { ctx.Response.Redirect("/logistics/" + ctx.Request.QueryString); return; }
            if (path.StartsWith("/logistics/", StringComparison.OrdinalIgnoreCase))
            {
                var rest = path["/logistics".Length..];
                if (get && (rest == "/" || rest.Equals("/index.html", StringComparison.OrdinalIgnoreCase))) { await HtmlAsync(ctx, Path.Combine(app.Environment.WebRootPath, "index.html"), webVersion()); return; }
                ctx.Request.Path = rest;
            }
            // Tarahum BMS under /bms
            if (path.Equals("/bms", StringComparison.OrdinalIgnoreCase)) { ctx.Response.Redirect("/bms/" + ctx.Request.QueryString); return; }
            if (path.StartsWith("/bms/", StringComparison.OrdinalIgnoreCase)) { await BmsAsync(ctx, path["/bms".Length..]); return; }
            await next();
        });
    }

    static async Task HtmlAsync(HttpContext ctx, string file, string ver)
    {
        var html = Regex.Replace(await File.ReadAllTextAsync(file), @"\?v=[\w.\-]+", "?v=" + ver);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        await ctx.Response.WriteAsync(html);
    }

    sealed record Keys(string Cookie, string Sso, string BmsUrl, NexusAccess.Model Access, DateTime At);
    static Keys? keys;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (Employee? E, DateTime At)> emps = new();
    static async Task<Keys> KeysAsync(AppDbContext db, CancellationToken ct)
    {
        var k = keys;
        if (k is not null && DateTime.UtcNow - k.At < TimeSpan.FromSeconds(15)) return k;
        var url = ((await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == NexusAccess.BmsUrlSetting, ct))?.Value ?? "http://127.0.0.1:8765").TrimEnd('/');
        k = new Keys(await NexusAccess.SecretAsync(db, NexusAccess.CookieKeySetting, ct), await NexusAccess.SecretAsync(db, NexusAccess.SsoKeySetting, ct), url, await NexusAccess.LoadAsync(db, ct), DateTime.UtcNow);
        keys = k; return k;
    }
    static async Task<Employee?> EmpAsync(AppDbContext db, Guid id, CancellationToken ct)
    {
        if (emps.TryGetValue(id, out var x) && DateTime.UtcNow - x.At < TimeSpan.FromSeconds(15)) return x.E;
        var e = await db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
        emps[id] = (e, DateTime.UtcNow); return e;
    }

    /// <summary>v0.18.0 (Tarahum Nexus Settings): Logistics talks to BMS itself - the hourly health check and the shared keys.
    /// Signed with the Nexus key like the Nexus sign-in, as "Tarahum Nexus" with super-user rights; BMS accepts it only on its
    /// /api/nexus/health and /api/nexus/sync addresses.</summary>
    public static async Task<(int Code, string Body)> BmsCallAsync(AppDbContext db, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        try
        {
            var k = await KeysAsync(db, ct);
            var req = new HttpRequestMessage(method, k.BmsUrl + path);
            if (body is not null) req.Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            var name = Convert.ToBase64String(Encoding.UTF8.GetBytes("Tarahum Nexus"));
            req.Headers.TryAddWithoutValidation("X-Nexus-User", "nexus-settings");
            req.Headers.TryAddWithoutValidation("X-Nexus-Name", name);
            req.Headers.TryAddWithoutValidation("X-Nexus-Role", "super");
            req.Headers.TryAddWithoutValidation("X-Nexus-Ts", ts);
            req.Headers.TryAddWithoutValidation("X-Nexus-Sig", NexusAccess.Hmac(k.Sso, $"nexus-settings|{name}|super|{ts}"));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct); cts.CancelAfter(TimeSpan.FromSeconds(20));
            using var resp = await Http.SendAsync(req, cts.Token);
            return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(cts.Token));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { return (0, ex.GetBaseException().Message); }
    }
    /// <summary>The message of a BMS answer (its "error" field), for showing to the person.</summary>
    public static string BmsMessage(string body)
    {
        try { using var d = System.Text.Json.JsonDocument.Parse(body); if (d.RootElement.TryGetProperty("error", out var e)) return e.GetString() ?? body; } catch { }
        return body.Length > 200 ? body[..200] : body;
    }
    /// <summary>After Access rights are saved, the gateway reads them again at once.</summary>
    public static void Forget() { keys = null; emps.Clear(); }

    static async Task BmsAsync(HttpContext ctx, string rest)
    {
        // v0.18.5: every BMS request is timed - all of it, and BMS's own part - for Settings > Health > Speed check
        var all = System.Diagnostics.Stopwatch.StartNew();
        var bmsMs = new long[1];
        try { await BmsInnerAsync(ctx, rest, bmsMs); }
        finally
        {
            if (rest.StartsWith("/api/") && HttpMethods.IsGet(ctx.Request.Method))
            {
                var key = Regex.Replace(rest, "[0-9a-fA-F-]{32,36}|(?<=/)\\d+(?=/|$)", "{id}");
                SpeedStats.Add("BMS " + key + " (all)", all.ElapsedMilliseconds);
                SpeedStats.Add("BMS " + key + " (BMS itself)", bmsMs[0]);
                if (all.ElapsedMilliseconds > (ProblemFixer.HeavyScreen(key) ? 20000 : 5000) && !key.Contains("/photo") && !key.Contains("/report") && !key.Contains("backup") && !key.Contains("download"))
                    ProblemLog.Current?.Report("slow:bms" + key, "Speed", $"Slow BMS screen: {key}",
                        $"Took {all.ElapsedMilliseconds / 1000.0:0.0} s in all; BMS itself {bmsMs[0] / 1000.0:0.0} s, the rest is the way between the browser, Tarahum Nexus and BMS.", severity: "Info");
            }
        }
    }

    static async Task BmsInnerAsync(HttpContext ctx, string rest, long[] bmsMs)
    {
        var db = ctx.RequestServices.GetRequiredService<AppDbContext>();
        var ct = ctx.RequestAborted;
        // v0.17.99: the keys, the access rights and the person are kept for 15 seconds, so each BMS request no longer waits for 5 database look-ups
        var k = await KeysAsync(db, ct);
        var emp = NexusAccess.ReadCookie(k.Cookie, ctx.Request.Cookies[NexusAccess.Cookie]) is Guid id ? await EmpAsync(db, id, ct) : null;
        var rights = emp is null ? null : NexusAccess.Of(k.Access, emp);
        var isPage = HttpMethods.IsGet(ctx.Request.Method) && (rest == "/" || rest == "/mobile");
        if (emp is null || rights is null || rights.Bms == "none")
        {
            if (isPage) { ctx.Response.Redirect(emp is null ? "/nexus?next=/bms/" : "/nexus?denied=bms"); return; }
            ctx.Response.StatusCode = 401; await ctx.Response.WriteAsJsonAsync(new { error = emp is null ? "Sign in to Tarahum Nexus first." : "You do not have access to Tarahum BMS. Ask the administrator (Nexus → Access rights)." }, ct); return;
        }
        var baseUrl = k.BmsUrl;
        var req = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), baseUrl + rest + ctx.Request.QueryString);
        if (ctx.Request.ContentLength > 0 || ctx.Request.Headers.TransferEncoding.Count > 0)
        {
            req.Content = new StreamContent(ctx.Request.Body);
            if (ctx.Request.ContentType is string cty) req.Content.Headers.TryAddWithoutValidation("Content-Type", cty);
            if (ctx.Request.ContentLength is long cl) req.Content.Headers.ContentLength = cl;
        }
        foreach (var h in ctx.Request.Headers)
            if (!Skip.Contains(h.Key) && !h.Key.StartsWith(":")) req.Headers.TryAddWithoutValidation(h.Key, h.Value.ToArray());
        req.Headers.TryAddWithoutValidation("X-Forwarded-For", ctx.Connection.RemoteIpAddress?.ToString());
        req.Headers.TryAddWithoutValidation("X-Forwarded-Prefix", "/bms");
        // who the person is, signed with the key BMS fetched from Logistics (the BMS link)
        var sso = k.Sso;
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var name = Convert.ToBase64String(Encoding.UTF8.GetBytes(emp.FullName ?? ""));
        req.Headers.TryAddWithoutValidation("X-Nexus-User", emp.Id.ToString("N"));
        req.Headers.TryAddWithoutValidation("X-Nexus-Name", name);
        var extra = $"{string.Join(",", rights.Sections)};{(rights.Warehouse ? 1 : 0)}";   // BMS sections and Warehouse stock-in (v0.17.91)
        req.Headers.TryAddWithoutValidation("X-Nexus-Role", rights.Bms);
        req.Headers.TryAddWithoutValidation("X-Nexus-Extra", extra);
        req.Headers.TryAddWithoutValidation("X-Nexus-Ts", ts);
        req.Headers.TryAddWithoutValidation("X-Nexus-Sig", NexusAccess.Hmac(sso, $"{emp.Id:N}|{name}|{rights.Bms}|{ts}|{extra}"));
        HttpResponseMessage resp;
        var up = System.Diagnostics.Stopwatch.StartNew();
        try { resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); bmsMs[0] = up.ElapsedMilliseconds; }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            ctx.Response.StatusCode = 502; ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync("<h2 style=\"font-family:sans-serif\">Tarahum BMS is not answering</h2><p style=\"font-family:sans-serif\">It may be restarting after an upgrade. Wait a minute and try again. <a href=\"/nexus\">Back to Tarahum Nexus</a></p>", ct);
            return;
        }
        using (resp)
        {
            ctx.Response.StatusCode = (int)resp.StatusCode;
            ctx.Response.Headers.CacheControl = "no-store";   // Cloudflare must never keep BMS pages
            var type = resp.Content.Headers.ContentType?.MediaType ?? "";
            var rewrite = type is "text/html" or "application/javascript" or "text/javascript" or "text/css" or "application/json";
            foreach (var h in resp.Headers.Concat(resp.Content.Headers))
            {
                if (h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) || (rewrite && h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))) continue;
                // v0.18.0: BMS may be shown inside Tarahum Nexus Settings (same address only - never by another site)
                if (h.Key.Equals("X-Frame-Options", StringComparison.OrdinalIgnoreCase)) { ctx.Response.Headers[h.Key] = "SAMEORIGIN"; continue; }
                if (h.Key.Equals("Location", StringComparison.OrdinalIgnoreCase)) { ctx.Response.Headers[h.Key] = h.Value.Select(v => v.StartsWith("/") && !v.StartsWith("/bms") ? "/bms" + v : v).ToArray(); continue; }
                ctx.Response.Headers[h.Key] = h.Value.ToArray();
            }
            // v0.18.5: BMS's own files (scripts, styles, fonts, pictures) are kept by the browser for a day - pages open faster over the
            // internet. Pages and answers are never kept ("private": Cloudflare never keeps any of it).
            ctx.Response.Headers.CacheControl = HttpMethods.IsGet(ctx.Request.Method) && rest.StartsWith("/assets/") && resp.IsSuccessStatusCode ? "private, max-age=86400" : "no-store";
            if (!rewrite)
            {
                // live answers (Tarahum AI reading photos) are passed on as they come
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                var buf = new byte[16384]; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0) { await ctx.Response.Body.WriteAsync(buf.AsMemory(0, n), ct); if (type == "text/event-stream" || type.Contains("ndjson")) await ctx.Response.Body.FlushAsync(ct); }
                return;
            }
            var text = await resp.Content.ReadAsStringAsync(ct);
            bmsMs[0] = up.ElapsedMilliseconds;
            text = Prefix(text);
            if (type == "text/html")
            {
                var inject = "<style>html.nx-wait body{visibility:hidden}html.nx-wait{background:radial-gradient(circle at 50% 45%,#1b2757,#0b1230 70%)}html.nx-wait::before{content:\"\";position:fixed;left:50%;top:45%;width:84px;height:84px;margin:-42px;background:url(/img/nexus-mark.svg?v=3) center/contain no-repeat;animation:nxw 1.6s ease-in-out infinite;z-index:2147483647}html.nx-wait::after{content:\"Opening Tarahum BMS\";position:fixed;left:0;right:0;top:calc(45% + 62px);text-align:center;font:600 14px 'Plus Jakarta Sans',Inter,system-ui,sans-serif;color:#c9d0ea;letter-spacing:.02em;z-index:2147483647}@keyframes nxw{0%,100%{transform:scale(.92);filter:drop-shadow(0 0 0 rgba(201,180,143,0))}50%{transform:scale(1.04);filter:drop-shadow(0 0 22px rgba(201,180,143,.75))}}</style><script>document.documentElement.classList.add('nx-wait');setTimeout(function(){document.documentElement.classList.remove('nx-wait')},26000);window.TARAHUM_NEXUS={prefix:'/bms',home:'/nexus'};</script><script src=\"/nexus-bar.js?v=18-4\"></script><script src=\"/tarahum-ai.js?v=20-1\" defer></script>";
                var i = text.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
                text = i >= 0 ? text.Insert(i + 6, inject) : inject + text;
            }
            var bytes = Encoding.UTF8.GetBytes(text);
            ctx.Response.ContentLength = bytes.Length;
            await ctx.Response.Body.WriteAsync(bytes, ct);
        }
    }

    /// <summary>BMS's own addresses (/api/..., /assets/..., /mobile) are moved under /bms.</summary>
    public static string Prefix(string s) =>
        Regex.Replace(s, @"(?<=[""'`(=])/(api/|assets/|mobile\b|health\b)", "/bms/$1");
}
