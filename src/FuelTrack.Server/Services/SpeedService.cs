// v0.15.7 (agreed with Faraz Moula, 25 Dec 2026): speed for driver appraisals - the top speed with where and when, time in
// speed bands, and minutes over each road's own speed limit (TomTom, asked once per place and kept). Over 120 km/h is told
// to the supervisor the same day. (c) 2026 Faraz Moula. All rights reserved.
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public record SpeedPoint(DateTime Utc, double Lat, double Lng, double? SpeedKmh, double? AccuracyM);

/// <summary>A day's speed facts. Bands = minutes at 0-60, 60-80, 80-100, 100-120, over 120 km/h.</summary>
public record DaySpeed(double? TopKmh, DateTime? TopUtc, double? TopLat, double? TopLng, double[] Bands, double OverLimitMin,
    double OverLimitKm, int LimitsKnown, int LimitsMissing, bool RoadLimits);

public class SpeedService(AppDbContext db, AiService ai, ILogger<SpeedService> log)
{
    public static readonly string[] BandNames = { "0-60", "60-80", "80-100", "100-120", "120+" };
    public const double FixedLimitKmh = 100;      // used only when no TomTom key is saved
    public const double Tolerance = 5;            // km/h over the limit before it counts (GPS is not exact)
    private static readonly ConcurrentDictionary<string, byte> Wanted = new();

    public static string Cell(double lat, double lng) => string.Create(CultureInfo.InvariantCulture,
        $"{Math.Round(lat / 0.002) * 0.002:0.000},{Math.Round(lng / 0.002) * 0.002:0.000}");

    /// <summary>A place the van went fast: its limit is looked up in the background (when the van's points arrive).</summary>
    public static void Want(double lat, double lng) => Wanted.TryAdd(Cell(lat, lng), 0);

    /// <summary>Usable points only: a believable speed, a fair GPS fix, in time order.</summary>
    private static List<SpeedPoint> Clean(IEnumerable<SpeedPoint> pts) => pts
        .Where(p => p.SpeedKmh is double s && s >= 0 && s < 200 && (p.AccuracyM is null || p.AccuracyM <= 35))
        .OrderBy(p => p.Utc).ToList();

    public async Task<DaySpeed> ForDayAsync(IReadOnlyList<SpeedPoint> raw, CancellationToken ct)
    {
        var pts = Clean(raw);
        var bands = new double[5];
        if (pts.Count < 2) return new DaySpeed(null, null, null, null, bands, 0, 0, 0, 0, false);
        var key = (await ai.GetSettingsAsync(ct)).TomTomApiKey;
        var road = !string.IsNullOrWhiteSpace(key);
        // limits of the places where the van went 60 km/h or more
        var cells = pts.Where(p => p.SpeedKmh >= 60).Select(p => Cell(p.Lat, p.Lng)).Distinct().ToList();
        var limits = road ? await db.RoadLimits.AsNoTracking().Where(r => cells.Contains(r.Cell)).ToDictionaryAsync(r => r.Cell, r => r.LimitKmh, ct)
            : new Dictionary<string, int?>();
        if (road) foreach (var c in cells.Where(c => !limits.ContainsKey(c))) Wanted.TryAdd(c, 0);   // asked in the background
        double? top = null; SpeedPoint? topP = null;
        double overMin = 0, overKm = 0; int known = 0, missing = 0;
        for (var i = 0; i < pts.Count; i++)
        {
            var p = pts[i]; var v = p.SpeedKmh!.Value;
            var dt = i + 1 < pts.Count ? Math.Min(60, (pts[i + 1].Utc - p.Utc).TotalSeconds) : 0;
            if (dt < 0) dt = 0;
            var b = v < 60 ? 0 : v < 80 ? 1 : v < 100 ? 2 : v < 120 ? 3 : 4;
            if (v >= 3) bands[b] += dt / 60;                         // standing still is not driving time
            // top speed: confirmed by a point next to it (a single jump of the GPS is not a speed)
            var near = (i > 0 && Math.Abs(pts[i - 1].SpeedKmh!.Value - v) <= 20 && (p.Utc - pts[i - 1].Utc).TotalSeconds <= 30)
                    || (i + 1 < pts.Count && Math.Abs(pts[i + 1].SpeedKmh!.Value - v) <= 20 && (pts[i + 1].Utc - p.Utc).TotalSeconds <= 30);
            if (near && (top is null || v > top)) { top = v; topP = p; }
            if (v >= 60)
            {
                double? lim = road ? (limits.TryGetValue(Cell(p.Lat, p.Lng), out var l) ? l : null) : FixedLimitKmh;
                if (road) { if (limits.ContainsKey(Cell(p.Lat, p.Lng))) known++; else missing++; }
                if (lim is double lm && v > lm + Tolerance) { overMin += dt / 60; overKm += v * dt / 3600; }
            }
        }
        return new DaySpeed(top is null ? null : Math.Round(top.Value), topP?.Utc, topP?.Lat, topP?.Lng,
            bands.Select(x => Math.Round(x, 1)).ToArray(), Math.Round(overMin, 1), Math.Round(overKm, 1), known, missing, road);
    }

    /// <summary>Asks TomTom the limits of places seen at speed (a few per second at most). Runs in the background.</summary>
    public async Task<int> FillLimitsAsync(CancellationToken ct, int max = 200)
    {
        if (Wanted.IsEmpty) return 0;
        var key = (await ai.GetSettingsAsync(ct)).TomTomApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(key)) { Wanted.Clear(); return 0; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var done = 0;
        foreach (var cell in Wanted.Keys.Take(max).ToList())
        {
            if (ct.IsCancellationRequested) break;
            Wanted.TryRemove(cell, out _);
            if (await db.RoadLimits.AnyAsync(r => r.Cell == cell, ct)) continue;
            int? lim = null;
            try
            {
                var url = $"https://api.tomtom.com/search/2/reverseGeocode/{cell}.json?returnSpeedLimit=true&radius=60&key={Uri.EscapeDataString(key)}";
                using var doc = JsonDocument.Parse(await http.GetStringAsync(url, ct));
                foreach (var a in doc.RootElement.GetProperty("addresses").EnumerateArray())
                    if (a.TryGetProperty("address", out var ad) && ad.TryGetProperty("speedLimit", out var sl))
                    {
                        var t = new string((sl.GetString() ?? "").TakeWhile(ch => char.IsDigit(ch) || ch == '.').ToArray());
                        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var kmh) && kmh is > 10 and < 200)
                        { lim = (int)Math.Round((sl.GetString() ?? "").Contains("MPH") ? kmh * 1.609 : kmh); break; }
                    }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogDebug(ex, "Speed limit lookup failed for {Cell}", cell);
                Wanted.TryAdd(cell, 0);            // asked again later
                break;                              // TomTom not answering: stop for now
            }
            db.RoadLimits.Add(new RoadLimit { Cell = cell, LimitKmh = lim, CheckedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync(ct);
            done++;
            await Task.Delay(250, ct);
        }
        return done;
    }

    public static bool Waiting => !Wanted.IsEmpty;

    /// <summary>Over 120 km/h for two readings in a row (half a minute or more apart at most): the supervisors are told,
    /// once a day per van.</summary>
    public static bool Over120(IReadOnlyList<SpeedPoint> batch)
    {
        var pts = Clean(batch);
        for (var i = 1; i < pts.Count; i++)
            if (pts[i].SpeedKmh > 120 && pts[i - 1].SpeedKmh > 120 && (pts[i].Utc - pts[i - 1].Utc).TotalSeconds <= 30) return true;
        return false;
    }
}

/// <summary>Background: fills the road limits that the appraisals asked for.</summary>
public class SpeedLimitFiller(IServiceScopeFactory scopes, ILogger<SpeedLimitFiller> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (SpeedService.Waiting)
                {
                    using var scope = scopes.CreateScope();
                    var n = await scope.ServiceProvider.GetRequiredService<SpeedService>().FillLimitsAsync(stop);
                    if (n > 0) log.LogInformation("Looked up {N} road speed limits", n);
                }
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Road speed limits"); }
            await Task.Delay(TimeSpan.FromSeconds(20), stop);
        }
    }
}
