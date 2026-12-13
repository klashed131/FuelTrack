using System.Security.Cryptography;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Rules;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class SettingsService(AppDbContext db)
{
    private const string Key = "rules";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<RuleSettings> GetAsync()
    {
        var row = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == Key);
        return row is null ? new RuleSettings() : JsonSerializer.Deserialize<RuleSettings>(row.Value, Json) ?? new RuleSettings();
    }

    public async Task SaveAsync(RuleSettings settings)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == Key);
        var json = JsonSerializer.Serialize(settings, Json);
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
public class RouteService(HttpClient http, IConfiguration config, ILogger<RouteService> log)
{
    public async Task<double?> DrivingKmAsync(double lat1, double lng1, double lat2, double lng2, CancellationToken ct = default)
    {
        var baseUrl = config["Routing:OsrmBaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl)) return null;
        try
        {
            var url = FormattableString.Invariant($"{baseUrl.TrimEnd('/')}/route/v1/driving/{lng1},{lat1};{lng2},{lat2}?overview=false");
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
}
