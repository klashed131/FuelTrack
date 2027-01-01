// v0.15 (agreed with Faraz Moula, 24 Dec 2026): one place where failures are written down so they are seen the same day.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class ProblemLog
{
    private readonly IServiceScopeFactory scopes;
    private readonly ILogger<ProblemLog> log;
    /// <summary>For services made before the problem log (AI, background work): ProblemLog.Current?.Report...</summary>
    public static ProblemLog? Current { get; private set; }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> Open = new();

    public ProblemLog(IServiceScopeFactory scopes, ILogger<ProblemLog> log) { this.scopes = scopes; this.log = log; Current = this; }

    /// <summary>Fire-and-forget form (at most once a minute per key).</summary>
    public void Report(string key, string area, string title, string? detail = null, string? link = null, string severity = "Warning")
    {
        if (Open.TryGetValue(key, out var last) && DateTime.UtcNow - last < TimeSpan.FromMinutes(1)) return;
        Open[key] = DateTime.UtcNow;
        _ = ReportAsync(key, area, title, detail, link, severity);
    }

    /// <summary>Fire-and-forget: only touches the database if this key was reported since the server started.</summary>
    public void Resolve(string key)
    {
        if (!Open.TryRemove(key, out _)) return;
        _ = ResolveAsync(key);
    }

    /// <summary>Records a problem (or counts it again if the same key is still open). Never throws.</summary>
    public async Task ReportAsync(string key, string area, string title, string? detail = null, string? link = null, string severity = "Warning")
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            var p = await db.SystemProblems.FirstOrDefaultAsync(x => x.Key == key && x.ResolvedUtc == null);
            if (p is null)
                db.SystemProblems.Add(new SystemProblem { Key = Cut(key, 200), Area = area, Title = Cut(title, 300), Detail = Cut(detail, 4000), Link = link,
                    Severity = severity, FirstUtc = now, LastUtc = now });
            else { p.Count++; p.LastUtc = now; p.Detail = Cut(detail, 4000) ?? p.Detail; p.Title = Cut(title, 300); p.UpdatedUtc = now; }
            await db.SaveChangesAsync();
        }
        catch (Exception ex) { log.LogWarning(ex, "Could not record problem {Key}", key); }
    }

    /// <summary>The problem fixed itself (e.g. the trip was calculated on a retry).</summary>
    public async Task ResolveAsync(string key)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var p in await db.SystemProblems.Where(x => x.Key == key && x.ResolvedUtc == null).ToListAsync())
            { p.ResolvedUtc = DateTime.UtcNow; p.AutoResolved = true; p.UpdatedUtc = DateTime.UtcNow; }
            await db.SaveChangesAsync();
        }
        catch (Exception ex) { log.LogWarning(ex, "Could not resolve problem {Key}", key); }
    }

    public static string Detail(Exception ex) => $"{ex.GetBaseException().GetType().Name}: {ex.GetBaseException().Message}";

    private static string? Cut(string? s, int n) => s is null ? null : s.Length <= n ? s : s[..n];
}

/// <summary>Hourly health check: disk space, database size (SQL Express stops at 10 GB), last backup, off-site copy.</summary>
public class HealthMonitor(IServiceScopeFactory scopes, ProblemLog problems, IConfiguration config, ILogger<HealthMonitor> log) : BackgroundService
{
    /// <summary>v0.18.0: for "Check now" in Tarahum Nexus Settings.</summary>
    public static HealthMonitor? Current { get; private set; }
    public Task CheckNowAsync(CancellationToken ct) => CheckAsync(ct);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        Current = this;
        await Task.Delay(TimeSpan.FromMinutes(3), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await CheckAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Health check failed"); }
            await Task.Delay(TimeSpan.FromHours(1), stop);
        }
    }

    private async Task CheckAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // 0) v0.18.0 (Tarahum Nexus Settings, asked by Faraz Moula): Tarahum BMS is checked here too, every hour
        try { await CheckBmsAsync(db, ct); } catch (Exception ex) { log.LogDebug(ex, "BMS check"); }
        // 1) disk space where photos are kept
        var root = config["Storage:Root"] ?? @"C:\FuelTrackData";
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root)) ?? "C:\\");
            var freeGb = drive.AvailableFreeSpace / 1024.0 / 1024 / 1024;
            if (freeGb < 10) await problems.ReportAsync("disk-low", "Server", $"Only {freeGb:0.0} GB free on drive {drive.Name}",
                "Photos and backups need space. Free some space or move old backups.", "#/settings", freeGb < 3 ? "Error" : "Warning");
            else await problems.ResolveAsync("disk-low");
        }
        catch (Exception ex) { log.LogDebug(ex, "Disk check"); }
        // 2) database size (SQL Server Express limit is 10 GB per database)
        try
        {
            await db.Database.OpenConnectionAsync(ct);
            using var cmd = db.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = "SELECT SUM(CAST(size AS bigint)) * 8 / 1024 FROM sys.database_files WHERE type_desc = 'ROWS'";
            var mb = Convert.ToDouble(await cmd.ExecuteScalarAsync(ct) ?? 0);
            if (mb > 8000) await problems.ReportAsync("db-size", "Server", $"Database is {mb / 1024:0.0} GB (limit 10 GB)",
                "SQL Server Express stops at 10 GB. Plan a clean-up or a bigger SQL edition.", "#/settings", mb > 9300 ? "Error" : "Warning");
            else await problems.ResolveAsync("db-size");
        }
        catch (Exception ex) { log.LogDebug(ex, "DB size check"); }
        finally { await db.Database.CloseConnectionAsync(); }
        // 3) backup older than 36 hours / no off-site folder
        var lastOk = await db.AppSettings.AsNoTracking().Where(s => s.Key == BackupService.KeyLastOk).Select(s => s.Value).FirstOrDefaultAsync(ct);
        var okUtc = DateTime.TryParse(lastOk, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : (DateTime?)null;
        if (okUtc is null || DateTime.UtcNow - okUtc > TimeSpan.FromHours(36))
            await problems.ReportAsync("backup-old", "Backup", okUtc is null ? "No backup has been made yet" : $"Last good backup was {okUtc.Value.AddHours(4):dd MMM HH:mm}",
                "Open Settings and press Back up now, or check the last backup message.", "#/settings", "Error");
        else await problems.ResolveAsync("backup-old");
        var copy = await db.AppSettings.AsNoTracking().Where(s => s.Key == BackupService.KeyCopyFolder).Select(s => s.Value).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(copy))
            await problems.ReportAsync("backup-offsite", "Backup", "No off-site copy folder is set",
                "Set a OneDrive or Google Drive folder in Settings > Daily backup, so a copy is kept off this PC.", "#/settings");
        else if (!Directory.Exists(copy.Trim()))
            await problems.ReportAsync("backup-offsite", "Backup", "The off-site copy folder can't be found", $"{copy} does not exist on the server PC. Is OneDrive / Google Drive signed in?", "#/settings", "Error");
        else await problems.ResolveAsync("backup-offsite");
        // 4) v0.15: pool cars driven while nobody had taken them
        try
        {
            var custody = scope.ServiceProvider.GetRequiredService<CarCustodyService>();
            foreach (var car in await db.Vehicles.AsNoTracking().Where(v => v.IsActive && v.Ownership == "TarahumPool").ToListAsync(ct))
            {
                var start = await scope.ServiceProvider.GetRequiredService<FuelStatementService>().RulesStartAsync(ct);
                var (_, gaps) = await custody.PeriodsAsync(car, start, ct);
                var km = gaps.Sum(g => g.km);
                if (km > 5) await problems.ReportAsync($"car-unassigned:{car.Id}", "Cars", $"{car.PlateNumber}: {km:0} km driven while nobody had taken the car",
                    "Ask who used it, and remind staff to tap Take car with an odometer photo.", $"#/cars?id={car.Id}");
                else await problems.ResolveAsync($"car-unassigned:{car.Id}");
            }
        }
        catch (Exception ex) { log.LogDebug(ex, "Pool car check"); }
        // 5) trips that still could not be calculated after retries (v0.15.4: reviewed trips don't count; the list names the
        // trips and the reason; once marked resolved by hand it stays resolved until a NEW trip fails)
        var stuckTrips = await db.Trips.AsNoTracking().Where(x => (x.Status == TripStatus.Completed || x.Status == TripStatus.AutoEnded)
            && x.ReviewStatus != ReviewStatus.Reviewed
            && x.StartUtc > DateTime.UtcNow.AddDays(-60) && x.EndUtc < DateTime.UtcNow.AddHours(-1)
            && x.StartOdometerReadingId != null && x.EndOdometerReadingId != null && (x.StartOdometerKm == null || x.EndOdometerKm == null))
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.StartUtc }).ToListAsync(ct);
        var openStuck = await db.SystemProblems.Where(x => x.Key.StartsWith("trips-stuck") && x.ResolvedUtc == null).Select(x => x.Key).ToListAsync(ct);
        if (stuckTrips.Count > 0)
        {
            var key = "trips-stuck:" + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
                System.Text.Encoding.UTF8.GetBytes(string.Join(",", stuckTrips.Select(x => x.Id))))).Substring(0, 12);
            foreach (var k in openStuck.Where(k => k != key)) await problems.ResolveAsync(k);
            var byHand = await db.SystemProblems.AnyAsync(x => x.Key == key && x.ResolvedUtc != null && !x.AutoResolved, ct);
            if (!byHand)
            {
                var ids = stuckTrips.Select(x => x.Id.ToString()).ToList();
                var reasons = await db.SystemProblems.AsNoTracking().Where(x => x.Key.StartsWith("trip-calc:")).OrderByDescending(x => x.LastUtc)
                    .Select(x => new { x.Key, x.Detail }).ToListAsync(ct);
                var lines = stuckTrips.Select(x => $"{x.StartUtc.AddHours(4):dd MMM HH:mm}: " +
                    (reasons.FirstOrDefault(r => r.Key == "trip-calc:" + x.Id)?.Detail ?? "no reason recorded yet")).ToList();
                await problems.ReportAsync(key, "Trips", $"{stuckTrips.Count} trip{(stuckTrips.Count == 1 ? "" : "s")} could not be calculated",
                    "Retried every 10 minutes. Mark resolved to hide it until another trip fails.\n" + string.Join("\n", lines),
                    $"#/trips?id={stuckTrips[0].Id}", "Error");
            }
        }
        else foreach (var k in openStuck) await problems.ResolveAsync(k);
    }

    private async Task CheckBmsAsync(AppDbContext db, CancellationToken ct)
    {
        const string link = "/nexus#settings/health";
        var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Get, "/api/nexus/health", null, ct);
        if (code != 200)
        {
            await problems.ReportAsync("bms-down", "Tarahum BMS", code == 0 ? "Tarahum BMS is not answering" : $"Tarahum BMS refused the health check ({code})",
                code == 0 ? $"{body}. Is BMS running on the BMS computer? Start it with BMS_Server_Control or restart the computer." : NexusGateway.BmsMessage(body), link, "Error");
            return;
        }
        await problems.ResolveAsync("bms-down");
        using var d = System.Text.Json.JsonDocument.Parse(body);
        var r = d.RootElement; var h = r.GetProperty("health");
        if (h.GetProperty("database").GetString() != "connected")
            await problems.ReportAsync("bms-db", "Tarahum BMS", "Tarahum BMS cannot open its database", "Restart BMS. If it stays, run a BMS upgrade file (it checks and repairs).", link, "Error");
        else await problems.ResolveAsync("bms-db");
        var freeGb = h.GetProperty("free_bytes").GetDouble() / 1024 / 1024 / 1024;
        if (h.GetProperty("low_disk").GetBoolean())
            await problems.ReportAsync("bms-disk", "Tarahum BMS", $"Only {freeGb:0.0} GB free on the BMS computer", "Photos, signatures and backups need space.", link, "Error");
        else await problems.ResolveAsync("bms-disk");
        DateTime? last = null;
        foreach (var b in h.GetProperty("backups").EnumerateArray())
            if (DateTime.TryParse(b.GetProperty("at").GetString(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) && (last is null || t > last)) last = t.ToUniversalTime();
        if (last is null || DateTime.UtcNow - last > TimeSpan.FromHours(36))
            await problems.ReportAsync("bms-backup-old", "Tarahum BMS", last is null ? "Tarahum BMS has no backup yet" : $"Last Tarahum BMS backup was {last.Value.AddHours(4):dd MMM HH:mm}",
                "Open Nexus Settings → Health & backups → BMS Maintenance and run a backup.", link, "Error");
        else await problems.ResolveAsync("bms-backup-old");
        var integ = r.GetProperty("integrity");
        var changed = integ.GetProperty("changed").GetInt32();
        if (changed > 0)
        {
            var names = integ.TryGetProperty("files", out var fl) && fl.ValueKind == System.Text.Json.JsonValueKind.Array
                ? string.Join("\n", fl.EnumerateArray().Select(x => x.GetString())) : "";
            await problems.ReportAsync("bms-files", "Tarahum BMS", $"{changed} Tarahum BMS program file{(changed == 1 ? " is" : "s are")} different from the installed version",
                "Run the latest BMS upgrade file again - it puts the right files back." + (names.Length > 0 ? "\n" + names : ""), link);
        }
        else await problems.ResolveAsync("bms-files");
        var ai = r.GetProperty("ai");
        if (ai.GetProperty("enabled").GetBoolean() && !ai.GetProperty("has_key").GetBoolean() && !ai.GetProperty("has_gemini").GetBoolean())
            await problems.ReportAsync("bms-ai-key", "Tarahum BMS", "Tarahum BMS has no Tarahum AI key", "Open Nexus Settings → Tarahum AI and press Make a new key (it is put into BMS by itself).", link);
        else await problems.ResolveAsync("bms-ai-key");
    }
}
