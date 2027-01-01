// v0.20.0 (asked by Faraz Moula, 1 Jan 2027): the performance tracker reads both apps. Every 30 minutes the daily work of
// each BMS person (beneficiaries served per section, serving time, eligibility checks, registrations, cancellations - counts
// only) is read from Tarahum BMS and linked to the person in Tarahum Nexus; the old system's imported visits count by staff
// name. From this and the Logistics figures a performance record is kept for every person and every month since the first
// record; the running month is refreshed each day. Managers use these records for appraisals.
// (c) 2027 Faraz Moula. All rights reserved.
using System.Security.Claims;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Controllers;
using FuelTrack.Server.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class PerformanceRecords(IServiceScopeFactory scopes, ILogger<PerformanceRecords> log) : BackgroundService
{
    public static DateTime? LastSyncUtc { get; private set; }
    public static string? LastSyncError { get; private set; }
    public static int Building { get; private set; }
    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    const string FullKey = "Perf.BmsActivity.Full.v1";

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stop); } catch { return; }
        var lastBuild = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using (var scope = scopes.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    // v0.20.2: one login per person - BMS accounts are linked to the real staff record by themselves
                    try
                    {
                        var (uc, ub) = await NexusGateway.BmsCallAsync(db, HttpMethod.Get, "/api/nexus/users", null, stop);
                        if (uc == 200 && JsonSerializer.Deserialize<UsersFeed>(ub, J)?.Users is { } us)
                            await AccountLinker.LinkAllAsync(db, scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.IPasswordHasher<Employee>>(), us, stop);
                    }
                    catch (Exception ex) { log.LogDebug(ex, "Account linking"); }
                    var full = !await db.AppSettings.AnyAsync(x => x.Key == FullKey, stop);
                    if (await SyncBmsAsync(db, full ? null : WorkService.Today().AddDays(-10), stop) && full)
                    {
                        db.AppSettings.Add(new AppSetting { Key = FullKey, Value = DateTime.UtcNow.ToString("o") });
                        await db.SaveChangesAsync(stop);
                    }
                }
                if (DateTime.UtcNow - lastBuild > TimeSpan.FromHours(6)) { await BuildAsync(scopes, false, stop); lastBuild = DateTime.UtcNow; }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { log.LogWarning(ex, "Performance records"); LastSyncError = ex.Message; }
            try { await Task.Delay(TimeSpan.FromMinutes(30), stop); } catch { return; }
        }
    }

    record UsersFeed(List<NexusHomeController.BmsUser>? Users);
    record Row(int user_id, string? nexus_id, string? name, string day, int served = 0, int served_furniture = 0, int served_clothing = 0, int served_food = 0,
        int checks = 0, int registered = 0, int cancelled = 0, int seconds = 0, int timed = 0);
    record Legacy(string name, string day, int served);
    record Feed(string? first_day, List<Row>? rows, List<Legacy>? legacy);

    /// <summary>Reads the daily work from BMS (all of it when from is null) and replaces the copy of those days.</summary>
    public static async Task<bool> SyncBmsAsync(AppDbContext db, DateOnly? from, CancellationToken ct)
    {
        var f = from?.ToString("yyyy-MM-dd") ?? "2000-01-01"; var t = WorkService.Today().AddDays(1).ToString("yyyy-MM-dd");
        var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Get, $"/api/nexus/activity?from={f}&to={t}", null, ct);
        if (code != 200) { LastSyncError = NexusGateway.BmsMessage(body); return false; }
        var feed = JsonSerializer.Deserialize<Feed>(body, J) ?? new(null, null, null);
        var people = await db.Employees.AsNoTracking().Select(e => new { e.Id, e.FullName }).ToListAsync(ct);
        var ids = people.Select(p => p.Id).ToHashSet();
        var byName = people.GroupBy(p => Norm(p.FullName)).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().Id);
        Guid? Who(string? nexus, string? name) =>
            Guid.TryParseExact(nexus ?? "", "N", out var g) && ids.Contains(g) ? g : byName.TryGetValue(Norm(name), out var n) ? n : null;
        var fd = DateOnly.Parse(f); var td = DateOnly.Parse(t);
        await db.BmsDayActivities.Where(x => x.Date >= fd && x.Date <= td).ExecuteDeleteAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var r in feed.rows ?? new())
            if (DateOnly.TryParse(r.day, out var d))
                db.BmsDayActivities.Add(new BmsDayActivity
                {
                    BmsUserId = r.user_id, Name = (r.name ?? "").Trim(), EmployeeId = Who(r.nexus_id, r.name), Date = d, Served = r.served,
                    ServedFurniture = r.served_furniture, ServedClothing = r.served_clothing, ServedFood = r.served_food, Checks = r.checks,
                    Registered = r.registered, Cancelled = r.cancelled, Seconds = r.seconds, Timed = r.timed, UpdatedUtc = now,
                });
        foreach (var g in (feed.legacy ?? new()).GroupBy(l => (Norm(l.name), l.day)))
            if (DateOnly.TryParse(g.Key.day, out var d))
                db.BmsDayActivities.Add(new BmsDayActivity { Name = g.First().name.Trim(), EmployeeId = Who(null, g.First().name), Date = d, Legacy = true, Served = g.Sum(x => x.served), UpdatedUtc = now });
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        LastSyncUtc = DateTime.UtcNow; LastSyncError = null;
        return true;
    }
    static string Norm(string? s) => string.Join(' ', (s ?? "").Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>A person's BMS work in a period (for the records, the appraisal and Tarahum AI).</summary>
    public static async Task<Dictionary<string, object>> BmsFactsAsync(AppDbContext db, Guid emp, DateOnly f, DateOnly t, CancellationToken ct)
    {
        var rows = await db.BmsDayActivities.AsNoTracking().Where(x => x.EmployeeId == emp && x.Date >= f && x.Date <= t).ToListAsync(ct);
        if (rows.Count == 0) return new();
        var timed = rows.Sum(x => x.Timed);
        return new()
        {
            ["bmsDays"] = rows.Select(x => x.Date).Distinct().Count(),
            ["served"] = rows.Sum(x => x.Served), ["servedFurniture"] = rows.Sum(x => x.ServedFurniture), ["servedClothing"] = rows.Sum(x => x.ServedClothing),
            ["servedFood"] = rows.Sum(x => x.ServedFood), ["servedOldSystem"] = rows.Where(x => x.Legacy).Sum(x => x.Served),
            ["eligibilityChecks"] = rows.Sum(x => x.Checks), ["registered"] = rows.Sum(x => x.Registered), ["cancelled"] = rows.Sum(x => x.Cancelled),
            ["avgServeMinutes"] = timed > 0 ? Math.Round(rows.Sum(x => x.Seconds) / 60.0 / timed, 1) : (object)"–",
        };
    }

    static ClaimsPrincipal SystemUser(Employee admin) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, admin.Id.ToString()), new Claim(ClaimTypes.Role, nameof(UserRole.Developer)), new Claim(ClaimTypes.Name, admin.EmployeeNo),
    }, "system"));

    /// <summary>Makes the missing monthly records (every month since the first record) and refreshes the running month.</summary>
    public static async Task<int> BuildAsync(IServiceScopeFactory scopes, bool redoAll, CancellationToken ct, Guid? only = null)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var admin = await db.Employees.AsNoTracking().OrderByDescending(e => e.EmployeeNo == "admin").ThenByDescending(e => e.IsSuperUser).FirstOrDefaultAsync(ct);
        if (admin is null) return 0;
        var today = WorkService.Today(); var thisMonth = new DateOnly(today.Year, today.Month, 1);
        var starts = new List<DateOnly>();
        if (await db.BmsDayActivities.AnyAsync(ct)) starts.Add(await db.BmsDayActivities.OrderBy(x => x.Date).Select(x => x.Date).FirstAsync(ct));
        if (await db.Trips.AnyAsync(ct)) starts.Add(DateOnly.FromDateTime((await db.Trips.OrderBy(x => x.StartUtc).Select(x => x.StartUtc).FirstAsync(ct)).AddHours(4)));
        if (await db.FleetJobs.AnyAsync(ct)) starts.Add(await db.FleetJobs.OrderBy(x => x.Date).Select(x => x.Date).FirstAsync(ct));
        if (await db.WorkLogs.AnyAsync(ct)) starts.Add(await db.WorkLogs.OrderBy(x => x.Date).Select(x => x.Date).FirstAsync(ct));
        var first = starts.Count == 0 ? thisMonth : new DateOnly(starts.Min().Year, starts.Min().Month, 1);
        if (first < thisMonth.AddYears(-15)) first = thisMonth.AddYears(-15);
        var people = await db.Employees.AsNoTracking().Where(e => e.IsActive && (only == null || e.Id == only)).ToListAsync(ct);
        var have = (await db.PerformanceMonths.AsNoTracking().Where(x => only == null || x.EmployeeId == only).Select(x => new { x.EmployeeId, x.Month, x.Final }).ToListAsync(ct))
            .ToDictionary(x => (x.EmployeeId, x.Month), x => x.Final);
        var perf = ActivatorUtilities.CreateInstance<PerformanceController>(sp);
        perf.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = SystemUser(admin), RequestServices = sp } };
        var made = 0;
        foreach (var e in people)
            for (var m = first; m <= thisMonth; m = m.AddMonths(1))
            {
                ct.ThrowIfCancellationRequested();
                var key = m.ToString("yyyy-MM");
                var running = m == thisMonth;
                if (!redoAll && !running && have.TryGetValue((e.Id, key), out var fin) && fin) continue;
                var mt = running ? today : m.AddMonths(1).AddDays(-1);
                Building++;
                try
                {
                    var facts = await BmsFactsAsync(db, e.Id, m, mt, ct);
                    PerformanceController.MyPerf? p = null;
                    try { p = await perf.ForAsync(e, m.ToString("yyyy-MM-dd"), mt.ToString("yyyy-MM-dd"), ct); } catch { }
                    if (p is null && facts.Count == 0) continue;
                    if (p?.Score is null && facts.Count == 0 && !running) continue;   // nothing happened this month
                    var row = await db.PerformanceMonths.FirstOrDefaultAsync(x => x.EmployeeId == e.Id && x.Month == key, ct);
                    if (row is null) db.PerformanceMonths.Add(row = new PerformanceMonth { EmployeeId = e.Id, Month = key });
                    row.Score = p?.Score; row.Role = (p?.Role ?? "").Length > 60 ? p!.Role[..60] : p?.Role ?? "";
                    row.PartsJson = JsonSerializer.Serialize((p?.Parts ?? new()).Select(x => new { x.Label, x.Points, x.Weight }), J);
                    row.FactsJson = JsonSerializer.Serialize(facts, J);
                    row.Final = !running; row.ComputedUtc = DateTime.UtcNow;
                    await db.SaveChangesAsync(ct);
                    made++;
                }
                finally { Building--; }
            }
        return made;
    }
}
