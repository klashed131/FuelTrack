using System.Security.Cryptography;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Rules;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>v0.17.28: the time after which a donor not reached is late (from Settings, kept fresh whenever the rules are read).</summary>
public static class FleetClock { public static TimeOnly LateAt = new(13, 30); }

public class SettingsService(AppDbContext db)
{
    private const string Key = "rules";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<RuleSettings> GetAsync()
    {
        var row = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == Key);
        var r = row is null ? new RuleSettings() : JsonSerializer.Deserialize<RuleSettings>(row.Value, Json) ?? new RuleSettings();
        if (TimeOnly.TryParse(r.FleetLateAt, out var la)) FleetClock.LateAt = la;
        return r;
    }

    public async Task SaveAsync(RuleSettings settings)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == Key);
        var json = JsonSerializer.Serialize(settings, Json);
        if (TimeOnly.TryParse(settings.FleetLateAt, out var la)) FleetClock.LateAt = la;
        if (row is null) db.AppSettings.Add(new AppSetting { Key = Key, Value = json });
        else row.Value = json;
        await db.SaveChangesAsync();
    }
}

public class AuditService(AppDbContext db)
{
    /// <summary>Adds an audit row; saved with the caller's next SaveChanges.</summary>
    public void Log(Guid? actorId, string action, string entityType, object? entityId = null, string? details = null) =>
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = actorId, Action = action, EntityType = entityType,
            EntityId = entityId?.ToString(), Details = details, Utc = DateTime.UtcNow
        });

    public void Notify(Guid? recipientId, UserRole? role, string title, string body, string? link = null) =>
        db.Notifications.Add(new Notification { RecipientId = recipientId, TargetRole = role, Title = title, Body = body, Link = link });
}

public class PriceService(AppDbContext db)
{
    public static DateOnly UaeMonth(DateTime utc)
    {
        var local = utc.AddHours(4);
        return new DateOnly(local.Year, local.Month, 1);
    }

    /// <summary>Price for that month; falls back to the latest earlier month if the new price is not in yet.</summary>
    public async Task<decimal?> GetAsync(DateTime utc, FuelGrade grade)
    {
        var month = UaeMonth(utc);
        return await db.FuelPrices.AsNoTracking()
            .Where(p => p.Grade == grade && p.Month <= month)
            .OrderByDescending(p => p.Month)
            .Select(p => (decimal?)p.PriceAed)
            .FirstOrDefaultAsync();
    }

    public async Task<decimal?> GetExactAsync(DateTime utc, FuelGrade grade)
    {
        var month = UaeMonth(utc);
        return await db.FuelPrices.AsNoTracking()
            .Where(p => p.Grade == grade && p.Month == month)
            .Select(p => (decimal?)p.PriceAed).FirstOrDefaultAsync();
    }

    public async Task SetAsync(DateOnly month, FuelGrade grade, decimal price, PriceSource source, string? url)
    {
        month = new DateOnly(month.Year, month.Month, 1);
        var row = await db.FuelPrices.FirstOrDefaultAsync(p => p.Month == month && p.Grade == grade);
        if (row is null)
            db.FuelPrices.Add(new FuelPrice { Month = month, Grade = grade, PriceAed = price, Source = source, SourceUrl = url });
        else
        {
            row.PriceAed = price; row.Source = source; row.SourceUrl = url; row.RecordedUtc = DateTime.UtcNow;
        }
    }
}

public class FileStorage(IConfiguration config)
{
    public static readonly string[] Kinds = { "odometer", "receipt", "odoref" };
    private string Root => config["Storage:Root"] ?? Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>Relative path for a photo, e.g. receipt/3f/3f2a….jpg — the same id always maps to the same file.</summary>
    public static string RelativePath(string kind, Guid id)
    {
        var n = id.ToString("N");
        return Path.Combine(kind, n[..2], n + ".jpg");
    }

    public string FullPath(string relative) => Path.Combine(Root, "photos", relative);

    /// <summary>A path under the storage root, e.g. Under("documents", "agreements").</summary>
    public string Under(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());

    public bool Exists(string kind, Guid id) => File.Exists(FullPath(RelativePath(kind, id)));

    // ----- top-up supporting documents: <root>/documents/topups/<request id>/<file> -----
    private string DocDir(Guid id) => Path.Combine(Root, "documents", "topups", id.ToString("N"));

    public List<object> ListDocs(Guid id) =>
        Directory.Exists(DocDir(id))
            ? Directory.GetFiles(DocDir(id)).OrderBy(File.GetCreationTimeUtc)
                .Select(f => (object)new { name = Path.GetFileName(f), sizeKb = new FileInfo(f).Length / 1024, utc = File.GetCreationTimeUtc(f) }).ToList()
            : new List<object>();

    public async Task SaveDocAsync(Guid id, string originalName, Stream content)
    {
        Directory.CreateDirectory(DocDir(id));
        var safe = string.Concat(Path.GetFileNameWithoutExtension(originalName).Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ')).Trim();
        if (safe.Length == 0) safe = "document";
        if (safe.Length > 60) safe = safe[..60];
        var name = $"{DateTime.UtcNow.AddHours(4):yyyyMMdd-HHmmss} {safe}{Path.GetExtension(originalName).ToLowerInvariant()}";
        await using var fs = File.Create(Path.Combine(DocDir(id), name));
        await content.CopyToAsync(fs);
    }

    /// <summary>v0.14.0: full paths of a request's documents (for Tarahum AI's review).</summary>
    public List<string> DocFiles(Guid id) => Directory.Exists(DocDir(id)) ? Directory.GetFiles(DocDir(id)).OrderBy(File.GetCreationTimeUtc).ToList() : new();

    /// <summary>Full path of a document, or null (also blocks any attempt to leave the folder).</summary>
    public string? DocPath(Guid id, string name)
    {
        if (name.Contains("..") || name.Contains('/') || name.Contains('\\')) return null;
        var p = Path.Combine(DocDir(id), name);
        return File.Exists(p) ? p : null;
    }

    /// <summary>Saves the photo and returns (relative path, SHA-256 hash).</summary>
    public async Task<(string path, string hash)> SaveAsync(string kind, Guid id, Stream content)
    {
        var rel = RelativePath(kind, id);
        var full = FullPath(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var ms = new MemoryStream();
        await content.CopyToAsync(ms);
        var bytes = ms.ToArray();
        await File.WriteAllBytesAsync(full, bytes);
        return (rel, Convert.ToHexString(SHA256.HashData(bytes)));
    }
}

/// <summary>Road distance between two points via an OSRM server (optional). Returns null when not configured.</summary>
public class RouteService(HttpClient http, IConfiguration config, ILogger<RouteService> log, IServiceScopeFactory scopes)
{
    // Free OpenStreetMap route service unless the admin set another one in appsettings.json (Routing:OsrmBaseUrl)
    private string BaseUrl => string.IsNullOrWhiteSpace(config["Routing:OsrmBaseUrl"]) ? "https://router.project-osrm.org" : config["Routing:OsrmBaseUrl"]!.TrimEnd('/');
    private static readonly SemaphoreSlim GateLock = new(1, 1);
    private static List<(double Lat, double Lng)>? _gates;
    private static DateTime _gatesUtc;
    private static readonly Dictionary<string, (double? Km, bool TollFree)> Cache = new();

    public async Task<double?> DrivingKmAsync(double lat1, double lng1, double lat2, double lng2, CancellationToken ct = default)
    {
        try
        {
            var url = FormattableString.Invariant($"{BaseUrl}/route/v1/driving/{lng1},{lat1};{lng2},{lat2}?overview=false");
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url, ct));
            var routes = doc.RootElement.GetProperty("routes");
            if (routes.GetArrayLength() == 0) return null;
            return Math.Round(routes[0].GetProperty("distance").GetDouble() / 1000.0, 2);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Route lookup failed");
            return null;
        }
    }

    /// <summary>
    /// v0.12: road km and drive minutes for a leg between two stops. Google Maps when an admin added a key
    /// (Settings → AI services), otherwise the free OpenStreetMap route service. (null, null) when neither answers.
    /// </summary>
    public async Task<(double? Km, double? Minutes, string Source)> LegAsync(double lat1, double lng1, double lat2, double lng2, string? googleKey, CancellationToken ct = default, string? tomTomKey = null)
    {
        // v0.13.53: TomTom (free key, live traffic) when there is no Google key
        if (string.IsNullOrWhiteSpace(googleKey) && !string.IsNullOrWhiteSpace(tomTomKey))
        {
            try
            {
                var url = FormattableString.Invariant($"https://api.tomtom.com/routing/1/calculateRoute/{lat1},{lng1}:{lat2},{lng2}/json?traffic=true&travelMode=car&routeType=fastest&key={Uri.EscapeDataString(tomTomKey.Trim())}");
                using var doc = JsonDocument.Parse(await http.GetStringAsync(url, ct));
                var sum = doc.RootElement.GetProperty("routes")[0].GetProperty("summary");
                return (Math.Round(sum.GetProperty("lengthInMeters").GetDouble() / 1000.0, 1), Math.Round(sum.GetProperty("travelTimeInSeconds").GetDouble() / 60.0, 0), "TomTom");
            }
            catch (Exception ex) { log.LogWarning(ex, "TomTom leg lookup failed"); }
        }
        if (!string.IsNullOrWhiteSpace(googleKey))
        {
            try
            {
                var url = FormattableString.Invariant($"https://maps.googleapis.com/maps/api/distancematrix/json?origins={lat1},{lng1}&destinations={lat2},{lng2}&departure_time=now&key={Uri.EscapeDataString(googleKey)}");
                using var doc = JsonDocument.Parse(await http.GetStringAsync(url, ct));
                var el = doc.RootElement.GetProperty("rows")[0].GetProperty("elements")[0];
                if (el.GetProperty("status").GetString() == "OK")
                {
                    var km = el.GetProperty("distance").GetProperty("value").GetDouble() / 1000.0;
                    var sec = (el.TryGetProperty("duration_in_traffic", out var dt) ? dt : el.GetProperty("duration")).GetProperty("value").GetDouble();
                    return (Math.Round(km, 1), Math.Round(sec / 60.0, 0), "Google Maps");
                }
            }
            catch (Exception ex) { log.LogWarning(ex, "Google leg lookup failed"); }
        }
        try
        {
            var url = FormattableString.Invariant($"{BaseUrl}/route/v1/driving/{lng1},{lat1};{lng2},{lat2}?overview=false");
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url, ct));
            var routes = doc.RootElement.GetProperty("routes");
            if (routes.GetArrayLength() == 0) return (null, null, "");
            var r = routes[0];
            return (Math.Round(r.GetProperty("distance").GetDouble() / 1000.0, 1), Math.Round(r.GetProperty("duration").GetDouble() / 60.0, 0), "OpenStreetMap");
        }
        catch (Exception ex) { log.LogWarning(ex, "Leg lookup failed"); return (null, null, ""); }
    }

    /// <summary>
    /// Shortest route that passes no Salik gate (staff pay Salik themselves). Falls back to the shortest route when
    /// no toll-free alternative is found. Returns (km, tollFree) or (null, false) when routing is unavailable.
    /// </summary>
    public async Task<(double? Km, bool TollFree)> TollFreeKmAsync(double lat1, double lng1, double lat2, double lng2, CancellationToken ct = default)
    {
        var key = FormattableString.Invariant($"{lat1:0.0000},{lng1:0.0000};{lat2:0.0000},{lng2:0.0000}");
        lock (Cache) if (Cache.TryGetValue(key, out var hit)) return hit;
        (double? Km, bool TollFree) result = (null, false);
        try
        {
            var gates = await SalikGatesAsync(ct);
            var url = FormattableString.Invariant($"{BaseUrl}/route/v1/driving/{lng1},{lat1};{lng2},{lat2}?overview=full&geometries=geojson&alternatives=3");
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url, ct));
            var routes = doc.RootElement.GetProperty("routes").EnumerateArray()
                .Select(r => (Km: r.GetProperty("distance").GetDouble() / 1000.0,
                              Pts: r.GetProperty("geometry").GetProperty("coordinates").EnumerateArray()
                                    .Select(c => (Lat: c[1].GetDouble(), Lng: c[0].GetDouble())).ToList()))
                .OrderBy(r => r.Km).ToList();
            if (routes.Count > 0)
            {
                var free = routes.FirstOrDefault(r => !PassesGate(r.Pts, gates));
                result = free.Pts is not null ? (Math.Round(free.Km, 2), true) : (Math.Round(routes[0].Km, 2), gates.Count == 0);
            }
        }
        catch (Exception ex) { log.LogWarning(ex, "Toll-free route lookup failed"); }
        if (result.Km is not null) lock (Cache) { if (Cache.Count > 5000) Cache.Clear(); Cache[key] = result; }
        return result;
    }

    private static bool PassesGate(List<(double Lat, double Lng)> pts, List<(double Lat, double Lng)> gates)
    {
        if (gates.Count == 0) return false;
        for (int i = 1; i < pts.Count; i++)
            foreach (var g in gates)
                if (FuelTrack.Core.Calc.GeoMath.DistanceToSegmentM(g.Lat, g.Lng, pts[i - 1].Lat, pts[i - 1].Lng, pts[i].Lat, pts[i].Lng) < 60) return true;
        return false;
    }

    /// <summary>Salik gate positions from OpenStreetMap (toll gantries in Dubai), refreshed every 30 days, kept in the database.</summary>
    private async Task<List<(double Lat, double Lng)>> SalikGatesAsync(CancellationToken ct)
    {
        if (_gates is not null && DateTime.UtcNow - _gatesUtc < TimeSpan.FromDays(30)) return _gates;
        await GateLock.WaitAsync(ct);
        try
        {
            if (_gates is not null && DateTime.UtcNow - _gatesUtc < TimeSpan.FromDays(30)) return _gates;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FuelTrack.Server.Data.AppDbContext>();
            const string key = "Routing.SalikGates";
            var saved = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
            List<(double, double)>? fresh = null;
            try
            {
                var q = "[out:json][timeout:25];(node[\"highway\"=\"toll_gantry\"](24.75,54.85,25.40,55.70);node[\"barrier\"=\"toll_booth\"](24.75,54.85,25.40,55.70););out;";
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://overpass-api.de/api/interpreter") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["data"] = q }) };
                req.Headers.UserAgent.ParseAdd("TarahumFuelTrack/1.0");
                using var res = await http.SendAsync(req, ct);
                if (res.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                    fresh = doc.RootElement.GetProperty("elements").EnumerateArray()
                        .Select(e => (e.GetProperty("lat").GetDouble(), e.GetProperty("lon").GetDouble())).ToList();
                }
            }
            catch (Exception ex) { log.LogWarning(ex, "Salik gate download failed"); }
            if (fresh is { Count: > 0 })
            {
                var json = JsonSerializer.Serialize(fresh.Select(g => new[] { g.Item1, g.Item2 }));
                if (saved is null) db.AppSettings.Add(new AppSetting { Key = key, Value = json }); else saved.Value = json;
                await db.SaveChangesAsync(ct);
                _gates = fresh;
            }
            else if (saved is not null)
            {
                _gates = JsonSerializer.Deserialize<double[][]>(saved.Value)!.Select(a => (a[0], a[1])).ToList();
            }
            else _gates = new();
            _gatesUtc = fresh is { Count: > 0 } || saved is not null ? DateTime.UtcNow : DateTime.UtcNow.AddDays(-29);   // retry tomorrow if nothing
            return _gates;
        }
        finally { GateLock.Release(); }
    }
}
