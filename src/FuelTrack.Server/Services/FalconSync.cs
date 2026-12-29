// v0.17.49 (agreed with Faraz Moula, 29 Dec 2026): Falcon GPS tracker link.
// Every 2 minutes the server pulls Falcon's "Travel Summary" custom API (POST JSON: start_date_time, end_date_time, imei_nos)
// for every vehicle with a tracker IMEI: (1) today's figures per vehicle (FalconDay), (2) each van's working day from its start
// to its end (FleetDay.Tracker*): the tracker km is the day's official km, the odometer photos are checked against it,
// the vehicle's last odometer is kept up to date, and speeding / idling go into driver performance.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using System.Text;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class FalconSync(IServiceScopeFactory scopes, IHttpClientFactory http, ILogger<FalconSync> log) : BackgroundService
{
    public const string KeyTravelUrl = "Falcon.TravelUrl", KeySpeedUrl = "Falcon.SpeedUrl", KeyLastOk = "Falcon.LastOkUtc", KeyLastError = "Falcon.LastError",
        KeyPerImei = "Falcon.PerImei", KeyBackfill = "Falcon.BackfillDone";
    static readonly TimeSpan Every = TimeSpan.FromMinutes(2);
    static DateTime Dubai(DateTime utc) => utc.AddHours(4);
    static string F(DateTime dubai) => dubai.ToString("dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromSeconds(50), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await RunOnceAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Falcon"); await SetAsync(KeyLastError, $"{DateTime.UtcNow:O} {ex.Message}", stop); }
            await Task.Delay(Every, stop);
        }
    }

    async Task SetAsync(string key, string value, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = value }); else row.Value = value;
        await db.SaveChangesAsync(ct);
    }

    public record Summary(string Imei, string? Plate, double RunningKm, double? StartOdo, double? EndOdo, DateTime? FirstOnUtc, DateTime? LastOffUtc,
        double RunMin, double IdleMin, double StopMin, double? MaxKmh, double? AvgKmh, int Speeding, int IdleCount, string? StartPlace, string? EndPlace);

    /// <summary>One call to the Travel Summary API. Returns one row per IMEI that answered.</summary>
    public async Task<List<Summary>> PullAsync(string url, IEnumerable<string> imeis, DateTime fromDubai, DateTime toDubai, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, string> { ["start_date_time"] = F(fromDubai), ["end_date_time"] = F(toDubai), ["imei_nos"] = string.Join(",", imeis) });
        var client = http.CreateClient("falcon");
        client.Timeout = TimeSpan.FromSeconds(60);
        using var res = await client.PostAsync(url, new StringContent(body, Encoding.UTF8, "application/json"), ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"Falcon answered {(int)res.StatusCode}: {text[..Math.Min(200, text.Length)]}");
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String && !string.Equals(st.GetString(), "success", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Falcon: " + (root.TryGetProperty("message", out var m) ? m.ToString() : st.GetString()));
        var list = new List<Summary>();
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return list;
        foreach (var r in data.EnumerateArray())
        {
            string? S(string k) => r.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind is JsonValueKind.Number ? v.GetRawText() : null) : null;
            double? N(string k) { var s = S(k); return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null; }
            double Min(string k) { var s = S(k); if (string.IsNullOrWhiteSpace(s)) return 0; var p = s.Split(':'); return p.Length == 3 && int.TryParse(p[0], out var h) && int.TryParse(p[1], out var mi) && int.TryParse(p[2], out var se) ? h * 60 + mi + se / 60.0 : 0; }
            DateTime? T(string k) => DateTime.TryParseExact(S(k), "dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? DateTime.SpecifyKind(t.AddHours(-4), DateTimeKind.Utc) : null;
            var imei = S("imei_no") ?? S("imei") ?? "";
            if (imei.Length == 0) continue;
            list.Add(new Summary(imei, S("vehicle_information") ?? S("vehicle_info"), N("running_km") ?? N("total_running_km") ?? 0, N("start_odometer"), N("end_odometer"),
                T("first_ignition_on"), T("last_ignition_off"), Min("running_duration"), Min("idle_duration"), Min("stop_duration"), N("max_speed"), N("avg_spped") ?? N("avg_speed"),
                (int)(N("speeding") ?? 0), (int)(N("Idle_no") ?? N("idle_no") ?? 0), S("start_location"), S("end_location")));
        }
        return list;
    }

    /// <summary>All the given IMEIs over one period: one call with them comma-separated; if Falcon answers for fewer, one call each from then on.</summary>
    async Task<List<Summary>> PullManyAsync(AppDbContext db, string url, List<string> imeis, DateTime from, DateTime to, CancellationToken ct)
    {
        if (imeis.Count == 0) return new();
        var perImei = await db.AppSettings.AsNoTracking().AnyAsync(x => x.Key == KeyPerImei && x.Value == "1", ct);
        if (!perImei)
        {
            var all = await PullAsync(url, imeis, from, to, ct);
            if (imeis.Count == 1 || all.Select(x => x.Imei).Distinct().Count() >= imeis.Count) return all;
            db.AppSettings.Add(new AppSetting { Key = KeyPerImei, Value = "1" }); await db.SaveChangesAsync(ct);
        }
        var list = new List<Summary>();
        foreach (var i in imeis) { list.AddRange(await PullAsync(url, new[] { i }, from, to, ct)); await Task.Delay(300, ct); }
        return list;
    }

    public static Task SeedAsync(AppDbContext db, CancellationToken ct) => SeedImeisAsync(db, ct);

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        var url = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == KeyTravelUrl, ct))?.Value?.Trim();
        if (string.IsNullOrEmpty(url)) return;
        await SeedImeisAsync(db, ct);
        var fleet = await db.FleetVehicles.Where(v => v.TrackerImei != null && v.TrackerImei != "").ToListAsync(ct);
        var cars = await db.Vehicles.Where(v => v.TrackerImei != null && v.TrackerImei != "").ToListAsync(ct);
        var byImei = new Dictionary<string, (Guid Id, string Plate)>();
        foreach (var v in fleet) byImei[Clean(v.TrackerImei)] = (v.Id, v.PlateNo);
        foreach (var c in cars) byImei.TryAdd(Clean(c.TrackerImei), (c.Id, c.PlateNumber));
        if (byImei.Count == 0) return;
        var nowD = Dubai(DateTime.UtcNow); var today = DateOnly.FromDateTime(nowD);

        // 1) today so far, every vehicle
        await SaveDaysAsync(db, await PullManyAsync(db, url, byImei.Keys.ToList(), today.ToDateTime(TimeOnly.MinValue), nowD, ct), today, byImei, ct);
        // 2) yesterday once more after midnight (complete day), and one older missing day per run (up to 60 days back)
        var yesterday = today.AddDays(-1);
        var yDone = await db.FalconDays.AsNoTracking().Where(d => d.Date == yesterday).MaxAsync(d => (DateTime?)d.UpdatedUtc, ct);
        if (yDone is null || Dubai(yDone.Value) < today.ToDateTime(new TimeOnly(0, 5)))
            await SaveDaysAsync(db, await PullManyAsync(db, url, byImei.Keys.ToList(), yesterday.ToDateTime(TimeOnly.MinValue), yesterday.ToDateTime(new TimeOnly(23, 59, 59)), ct), yesterday, byImei, ct);
        var have = (await db.FalconDays.AsNoTracking().Where(d => d.Date >= today.AddDays(-60)).Select(d => d.Date).Distinct().ToListAsync(ct)).ToHashSet();
        for (var k = 2; k <= 60; k++)
        {
            var d = today.AddDays(-k);
            if (have.Contains(d)) continue;
            var rows = await PullManyAsync(db, url, byImei.Keys.ToList(), d.ToDateTime(TimeOnly.MinValue), d.ToDateTime(new TimeOnly(23, 59, 59)), ct);
            if (rows.Count == 0) rows.Add(new Summary(byImei.Keys.First(), null, 0, null, null, null, null, 0, 0, 0, null, null, 0, 0, null, null));   // mark the day as asked
            await SaveDaysAsync(db, rows, d, byImei, ct);
            break;
        }

        // 3) each van's working day, exactly from its start to its end
        var fleetIds = fleet.ToDictionary(v => v.Id);
        var since = DateTime.UtcNow.AddDays(-3);
        var fleetIdList = fleetIds.Keys.ToList();
        var days = await db.FleetDays.Where(d => fleetIdList.Contains(d.VehicleId) && d.StartUtc >= since
            && (d.Status == FleetDayStatus.Active || d.TrackerUtc == null || (d.EndUtc != null && d.TrackerUtc < d.EndUtc.Value.AddMinutes(15)))).ToListAsync(ct);
        foreach (var d in days)
        {
            var v = fleetIds[d.VehicleId];
            var endUtc = d.EndUtc ?? DateTime.UtcNow;
            var row = (await PullAsync(url, new[] { Clean(v.TrackerImei) }, Dubai(d.StartUtc), Dubai(endUtc), ct)).FirstOrDefault();
            if (row is null) continue;
            d.TrackerKm = Math.Round(row.RunningKm, 1); d.TrackerStartOdo = row.StartOdo; d.TrackerEndOdo = row.EndOdo; d.TrackerMaxKmh = row.MaxKmh;
            d.TrackerSpeeding = row.Speeding; d.TrackerIdleMin = Math.Round(row.IdleMin, 1); d.TrackerRunMin = Math.Round(row.RunMin, 1); d.TrackerUtc = DateTime.UtcNow;
            // the tracker's own odometer is not the dashboard's: learn the difference from the driver's confirmed start photo
            if (d.StartOdometerKm > 0 && row.StartOdo is double so && so > 0 && d.AiStartStatus is not ("Differs" or "Suspicious")) v.TrackerOffsetKm = Math.Round(d.StartOdometerKm - so, 1);
            if (row.EndOdo is double eo && v.TrackerOffsetKm is double off && eo + off > (v.LastOdometerKm ?? 0)) v.LastOdometerKm = Math.Round(eo + off);
            // odometer photos against the tracker (only once the day has ended)
            if (d.EndOdometerKm is double e && d.Status == FleetDayStatus.Completed)
            {
                var photoKm = e - d.StartOdometerKm;
                var gap = Math.Abs(photoKm - row.RunningKm);
                var note = gap > Math.Max(5, row.RunningKm * 0.10) ? $"Odometer photos: {photoKm:0} km, GPS tracker: {row.RunningKm:0} km (difference {gap:0} km)" : null;
                if (note is not null && d.TrackerNote is null)
                {
                    var drv = await db.Employees.AsNoTracking().Where(x => x.Id == d.DriverId).Select(x => x.FullName).FirstOrDefaultAsync(ct);
                    foreach (var sid in await db.Employees.AsNoTracking().Where(x => x.IsActive && x.FleetRole == FleetRole.Supervisor).Select(x => x.Id).ToListAsync(ct))
                        audit.Notify(sid, null, $"Van {v.PlateNo}: odometer differs from the tracker", $"{drv}, {Dubai(d.StartUtc):dd MMM}: {note}. The tracker km is used; check the odometer photos.", "#/fleet?t=today");
                }
                d.TrackerNote = note;
            }
        }
        await db.SaveChangesAsync(ct);
        var row0 = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == KeyLastOk, ct);
        if (row0 is null) db.AppSettings.Add(new AppSetting { Key = KeyLastOk, Value = DateTime.UtcNow.ToString("O") }); else row0.Value = DateTime.UtcNow.ToString("O");
        var err = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == KeyLastError, ct);
        if (err is not null) db.AppSettings.Remove(err);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>v0.17.50: Tarahum's Falcon device list (29 Dec 2026). A vehicle with no IMEI yet gets its tracker by plate (same plate
    /// code + number); a vehicle whose plate does not match yet (e.g. S-68005 before it is corrected to K-68005) is left for the office.</summary>
    static readonly (string Plate, string Imei)[] FalconList =
    {
        ("DD-43819", "869066062196754"), ("G-19236", "869066062217808"), ("H-77653", "869066062209060"), ("H-85144", "869066062129755"),
        ("H-85150", "869066062184073"), ("K-68005", "869066062209177"), ("K-68082", "869066062217832"), ("N-37148", "869066062147831"),
        ("P-44291", "869066062122495"), ("P-70738", "869066062217600"), ("P-72390", "869066062205183"), ("S-49832", "869066062209052"),
        ("X-20788", "869066062217824"),
    };

    static async Task SeedImeisAsync(AppDbContext db, CancellationToken ct)
    {
        var fleet = await db.FleetVehicles.ToListAsync(ct);
        var cars = await db.Vehicles.Where(v => v.IsActive).ToListAsync(ct);
        var used = fleet.Select(v => v.TrackerImei).Concat(cars.Select(c => c.TrackerImei)).Where(x => !string.IsNullOrEmpty(x)).ToHashSet();
        var changed = false;
        foreach (var (plate, imei) in FalconList)
        {
            if (used.Contains(imei)) continue;
            // exact plate (code + number) only - a fleet van first, then a car
            var f = fleet.FirstOrDefault(v => string.IsNullOrEmpty(v.TrackerImei) && Plates.Same(v.PlateNo, plate));
            if (f is not null) { f.TrackerImei = imei; used.Add(imei); changed = true; continue; }
            var c = cars.FirstOrDefault(v => string.IsNullOrEmpty(v.TrackerImei) && Plates.Same(v.PlateNumber, plate));
            if (c is not null) { c.TrackerImei = imei; used.Add(imei); changed = true; }
        }
        if (changed) await db.SaveChangesAsync(ct);
    }

    static string Clean(string? imei) => new string((imei ?? "").Where(char.IsDigit).ToArray());

    async Task SaveDaysAsync(AppDbContext db, List<Summary> rows, DateOnly date, Dictionary<string, (Guid Id, string Plate)> byImei, CancellationToken ct)
    {
        var existing = await db.FalconDays.Where(x => x.Date == date).ToListAsync(ct);
        foreach (var r in rows)
        {
            var imei = Clean(r.Imei);
            var x = existing.FirstOrDefault(e => e.Imei == imei);
            if (x is null) { x = new FalconDay { Imei = imei, Date = date }; db.FalconDays.Add(x); existing.Add(x); }
            x.VehicleId = byImei.TryGetValue(imei, out var v) ? v.Id : null; x.Plate = r.Plate ?? (byImei.TryGetValue(imei, out var v2) ? v2.Plate : null);
            x.RunningKm = Math.Round(r.RunningKm, 1); x.StartOdo = r.StartOdo; x.EndOdo = r.EndOdo; x.FirstOnUtc = r.FirstOnUtc; x.LastOffUtc = r.LastOffUtc;
            x.RunMin = Math.Round(r.RunMin, 1); x.IdleMin = Math.Round(r.IdleMin, 1); x.StopMin = Math.Round(r.StopMin, 1); x.MaxKmh = r.MaxKmh; x.AvgKmh = r.AvgKmh;
            x.Speeding = r.Speeding; x.IdleCount = r.IdleCount; x.StartPlace = r.StartPlace; x.EndPlace = r.EndPlace; x.UpdatedUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        // Tarahum cars: learn the dashboard difference from the first odometer photo of a day taken before the engine started
        foreach (var r in rows.Where(r => r.StartOdo is > 0 && r.FirstOnUtc is not null))
            if (byImei.TryGetValue(Clean(r.Imei), out var cv) && await db.Vehicles.FirstOrDefaultAsync(c => c.Id == cv.Id, ct) is { } car0)
            {
                var dayStart = date.ToDateTime(TimeOnly.MinValue).AddHours(-4);
                var first = await db.OdometerReadings.AsNoTracking().Where(o => o.VehicleId == car0.Id && o.CapturedUtc >= dayStart && o.CapturedUtc <= r.FirstOnUtc!.Value.AddMinutes(5) && o.ConfirmedValueKm > 0)
                    .OrderBy(o => o.CapturedUtc).FirstOrDefaultAsync(ct);
                if (first is not null) car0.TrackerOffsetKm = Math.Round(first.ConfirmedValueKm - r.StartOdo!.Value, 1);
            }
        // ... and keep their last odometer up to date once that difference is known
        foreach (var r in rows.Where(r => r.EndOdo is not null))
            if (byImei.TryGetValue(Clean(r.Imei), out var v) && await db.Vehicles.FirstOrDefaultAsync(c => c.Id == v.Id, ct) is { } car && car.TrackerOffsetKm is double off && r.EndOdo!.Value + off > (car.LastOdometerKm ?? 0))
                car.LastOdometerKm = Math.Round(r.EndOdo.Value + off);
        await db.SaveChangesAsync(ct);
    }
}
