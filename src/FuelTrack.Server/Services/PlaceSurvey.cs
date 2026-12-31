// v0.17.85 (agreed with Faraz Moula, 31 Dec 2026): what kind of place each donor visit really was - villa, townhouse, a building
// (which floor, lift or stairs), a warehouse - seen from the map (OpenStreetMap buildings) at the spot where the team's phone
// spent the loading time, the donor's address and notes, and how far the team walked from the van parked by the Falcon tracker.
// The minutes this adds go into the expected loading time, so a 25-floor office building is not scored like a villa door.
// Also learns, every hour, how long each kind of visit really takes (actual ÷ expected). (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public static class PlaceText
{
    static readonly RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>The floor written in the address or notes: "12th floor", "floor 25", "flat 2503" (25), "office 1804" (18), "ground floor" (0).</summary>
    public static int? Floor(string? text)
    {
        var s = text ?? "";
        if (Regex.IsMatch(s, @"\b(ground|g)\s*floor\b|\bg\s*f\b|الطابق الأرضي|ارضي", I)) return 0;
        if (Regex.IsMatch(s, @"\b(mezzanine)\b", I)) return 1;
        var m = Regex.Match(s, @"\b(\d{1,3})\s*(st|nd|rd|th)?\s*(floor|flr|fl)\b", I);
        if (m.Success) return Clamp(int.Parse(m.Groups[1].Value));
        m = Regex.Match(s, @"\b(floor|flr|fl|level|lvl)\s*(no\.?|#|:)?\s*(\d{1,3})\b", I);
        if (m.Success) return Clamp(int.Parse(m.Groups[3].Value));
        m = Regex.Match(s, @"(الطابق|طابق|دور)\s*(\d{1,3})", I);
        if (m.Success) return Clamp(int.Parse(m.Groups[2].Value));
        if (Regex.IsMatch(s, @"\b(first|1st)\s+floor\b|\bupstairs\b", I)) return 1;
        m = Regex.Match(s, @"\b(flat|apt|apartment|unit|office|room|shop)\s*(no\.?|#|:)?\s*([A-Z]-?)?(\d{3,4})\b", I);
        if (m.Success) { var n = int.Parse(m.Groups[4].Value); return Clamp(n / 100); }
        return null;
        static int? Clamp(int f) => f is >= 0 and <= 120 ? f : null;
    }

    /// <summary>What the address says the place is (null when it says nothing).</summary>
    public static string? Kind(string? text)
    {
        var s = text ?? "";
        if (Regex.IsMatch(s, @"\b(town\s*house|townhouse)\b|تاون", I)) return "townhouse";
        if (Regex.IsMatch(s, @"\b(villa|vila)\b|فيلا|فيله", I)) return "villa";
        if (Regex.IsMatch(s, @"\b(warehouse|store\s*room|labour camp|labor camp)\b|مستودع", I)) return "warehouse";
        if (Regex.IsMatch(s, @"\b(tower|towers|building|bldg|bld|apartment|apartments|flat|apt|residence|residences|heights|office|offices|hotel|plaza|centre|center|floor|mall)\b|برج|بناية|بنايه|عمارة|شقة|مكتب", I)) return "building";
        return null;
    }

    /// <summary>One OpenStreetMap building near the spot: its kind and number of floors.</summary>
    public static (string Kind, int? Levels) FromOsm(string? building, string? levels, string? name, double areaM2)
    {
        int? lv = int.TryParse(Regex.Match(levels ?? "", @"\d+").Value, out var l) && l is > 0 and < 200 ? l : null;
        var b = (building ?? "yes").ToLowerInvariant(); var n = name ?? "";
        string k = b switch
        {
            "house" or "detached" or "villa" or "bungalow" or "farm" => "villa",
            "terrace" or "semidetached_house" or "townhouse" or "row_house" => "townhouse",
            "apartments" or "office" or "commercial" or "hotel" or "tower" or "dormitory" or "hospital" or "school" or "university" or "public" or "civic" => "building",
            "warehouse" or "industrial" or "storage_tank" or "hangar" or "manufacture" => "warehouse",
            "retail" or "supermarket" or "mall" or "kiosk" => "building",
            _ => "",
        };
        if (k == "")
        {
            if (Kind(n) is string byName) k = byName;
            else if (lv is >= 3) k = "building";
            else if (b == "residential") k = areaM2 >= 700 ? "building" : "villa";
            else k = areaM2 >= 900 ? "building" : areaM2 > 0 && areaM2 < 600 ? (lv is <= 2 or null ? "villa" : "building") : "building";
        }
        return (k, lv);
    }

    public static double AreaM2(IReadOnlyList<(double Lat, double Lng)> ring)
    {
        if (ring.Count < 3) return 0;
        var lat0 = ring.Average(p => p.Lat) * Math.PI / 180;
        double a = 0;
        for (var i = 0; i < ring.Count; i++)
        {
            var p = ring[i]; var q = ring[(i + 1) % ring.Count];
            double X(double lng) => lng * 111320 * Math.Cos(lat0); double Y(double lat) => lat * 110540;
            a += X(p.Lng) * Y(q.Lat) - X(q.Lng) * Y(p.Lat);
        }
        return Math.Abs(a) / 2;
    }

    public static bool Inside(IReadOnlyList<(double Lat, double Lng)> ring, double lat, double lng)
    {
        var inside = false;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            if ((ring[i].Lat > lat) != (ring[j].Lat > lat) && lng < (ring[j].Lng - ring[i].Lng) * (lat - ring[i].Lat) / (ring[j].Lat - ring[i].Lat) + ring[i].Lng) inside = !inside;
        return inside;
    }
}

public class PlaceSurvey(IServiceScopeFactory scopes, ILogger<PlaceSurvey> log) : BackgroundService
{
    static readonly DateOnly From = new(2026, 12, 1);     // December onwards is scored with the new rules (agreed 31 Dec 2026)
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    static readonly string[] Overpass = { "https://overpass-api.de/api/interpreter", "https://overpass.kumi.systems/api/interpreter" };
    DateTime learnedUtc = DateTime.MinValue;
    int mirror;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try { Http.DefaultRequestHeaders.UserAgent.ParseAdd("TarahumLogistics/0.17 (Tarahum Charity Foundation, Dubai)"); } catch { }
        await Task.Delay(TimeSpan.FromSeconds(90), stop);
        while (!stop.IsCancellationRequested)
        {
            var done = 0;
            try
            {
                if (DateTime.UtcNow - learnedUtc > TimeSpan.FromHours(1)) { await LearnAsync(stop); learnedUtc = DateTime.UtcNow; }
                done = await RoundAsync(stop);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Place survey"); }
            if (done > 0) { log.LogInformation("Place survey: {N} donor visits", done); PerfCache.Clear(); }
            await Task.Delay(done > 0 ? TimeSpan.FromSeconds(20) : TimeSpan.FromMinutes(5), stop);
        }
    }

    /// <summary>Learns how long each kind of visit really takes, from every team's measured visits of the last 120 days.</summary>
    public async Task LearnAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var since = DateTime.UtcNow.AddDays(-120);
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.Status == FleetJobStatus.Collected && j.DoneUtc >= since).ToListAsync(ct);
        var ids = jobs.Select(j => j.Id).ToList();
        var items = new List<FleetItem>();
        foreach (var part in ids.Chunk(1500)) { var p = part.ToList(); items.AddRange(await db.FleetItems.AsNoTracking().Where(i => p.Contains(i.JobId)).ToListAsync(ct)); }
        var byJob = items.GroupBy(i => i.JobId).ToDictionary(g => g.Key, g => g.ToList());
        var visits = new List<(string, double, double)>();
        foreach (var j in jobs)
        {
            if (!byJob.TryGetValue(j.Id, out var its)) continue;
            if (LoadingEffort.Base(j, its) is double e && LoadingEffort.Actual(j) is double a) visits.Add((LoadingEffort.Key(j, its), e, a));
        }
        LoadingEffort.Learned = LoadingEffort.Learn(visits);
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == "Perf.Learned", ct);
        var json = JsonSerializer.Serialize(LoadingEffort.Learned.ToDictionary(k => k.Key, k => new { factor = k.Value.Factor, visits = k.Value.Visits }));
        if (row is null) db.AppSettings.Add(new AppSetting { Key = "Perf.Learned", Value = json }); else row.Value = json;
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
    }

    async Task<int> RoundAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var jobs = await db.FleetJobs.Where(j => j.Status == FleetJobStatus.Collected && j.DayId != null && j.Date >= From && j.PlaceSource == null && j.PlaceTries < 3)
            .OrderByDescending(j => j.DoneUtc).Take(8).ToListAsync(ct);
        var done = 0;
        foreach (var j in jobs)
        {
            j.PlaceTries++;
            try { await SurveyAsync(db, j, ct); done++; }
            catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogDebug(ex, "Place of {J}", j.Id); }
            await db.SaveChangesAsync(ct);
            await Task.Delay(TimeSpan.FromSeconds(4), ct);   // the free map service: gently
        }
        return done;
    }

    public async Task SurveyAsync(AppDbContext db, FleetJob j, CancellationToken ct)
    {
        var text = string.Join(" | ", new[] { j.Address, j.Notes, j.OutcomeNote, j.SiteNote, j.Items }.Where(x => !string.IsNullOrWhiteSpace(x)));
        // where the van stood: the Falcon tracker's stop at this donor, else where "Arrived" was tapped, else the donor's pin
        var stop = await db.FalconStops.AsNoTracking().Where(s => s.JobId == j.Id && s.Lat != null).OrderBy(s => s.ArrivalUtc).FirstOrDefaultAsync(ct);
        (double Lat, double Lng)? park = stop is not null ? (stop.Lat!.Value, stop.Lng!.Value) : j.ArrivedLat is double al && j.ArrivedLng is double ag ? (al, ag) : j.Lat is double jl && j.Lng is double jg ? (jl, jg) : null;
        // where the team's phone spent the loading time
        (double Lat, double Lng)? spot = null; double walk = 0; var src = new List<string>();
        if (stop is not null) src.Add("tracker");
        if (park is not null && (j.LoadingUtc ?? j.ArrivedUtc) is DateTime s0 && j.DoneUtc is DateTime e0 && e0 > s0)
        {
            var pts = await db.FleetPoints.AsNoTracking().Where(p => p.DayId == j.DayId && p.Utc >= s0 && p.Utc <= e0 && (p.AccuracyM == null || p.AccuracyM <= 35))
                .Select(p => new { p.Lat, p.Lng }).ToListAsync(ct);
            var away = pts.Where(p => GeoMath.HaversineKm(park.Value.Lat, park.Value.Lng, p.Lat, p.Lng) * 1000 > 25).ToList();
            if (away.Count >= 2)
            {
                var la = away.Select(p => p.Lat).OrderBy(x => x).ElementAt(away.Count / 2); var lo = away.Select(p => p.Lng).OrderBy(x => x).ElementAt(away.Count / 2);
                spot = (la, lo); walk = Math.Min(400, GeoMath.HaversineKm(park.Value.Lat, park.Value.Lng, la, lo) * 1000); src.Add("phone");
            }
        }
        var at = spot ?? park;
        string? kind = null; int? levels = null; string? bname = null;
        if (at is not null)
        {
            var b = await OsmAsync(at.Value.Lat, at.Value.Lng, ct);
            if (b is not null)
            {
                (kind, levels) = PlaceText.FromOsm(b.Value.Building, b.Value.Levels, b.Value.Name, b.Value.Area);
                bname = b.Value.Name; src.Add("map");
                // the phone stayed by the van (driver waited, helpers carried): the walk is to the building's door
                if (spot is null && park is not null && b.Value.DistM > 15) walk = Math.Min(400, Math.Max(walk, b.Value.DistM - Math.Sqrt(Math.Max(0, b.Value.Area)) / 2));
            }
        }
        var tk = PlaceText.Kind(text); var floor = PlaceText.Floor(text);
        if (tk is not null) { src.Add("address"); if (kind is null || (tk == "building" && floor is > 1) || (tk is "villa" or "townhouse" && kind != "building")) kind = tk; }
        kind ??= j.SiteKind switch { "villa / open area" => "villa", "building" or "corridor" => "building", "stairs" => "building", null => null, _ => "other" };
        if (j.SiteKind is not null && src.Count == 0) src.Add("photos");
        kind ??= "villa";
        bool estimated = false;
        if (floor is null)
        {
            if (kind == "building") { floor = levels is int lv ? Math.Max(1, Math.Min(20, lv / 2)) : 4; estimated = true; }
            else if (j.SiteKind == "stairs") { floor = 1; estimated = true; }
            else floor = 0;
        }
        if (levels is int l2 && floor > l2) floor = l2;
        var lift = kind == "building" && (levels is null or >= 4 || floor >= 4) && j.SiteKind != "stairs";
        var items = await db.FleetItems.AsNoTracking().Where(i => i.JobId == j.Id).ToListAsync(ct);
        j.PlaceKind = kind; j.PlaceFloor = floor; j.PlaceLevels = levels; j.PlaceLift = kind == "building" || floor > 0 ? lift : null;
        j.PlaceWalkM = Math.Round(walk); j.PlaceExtraMin = LoadingEffort.PlaceExtra(kind, floor.Value, lift, walk, LoadingEffort.Trips(items));
        j.PlaceSource = src.Count > 0 ? string.Join("+", src.Distinct()) : "none";
        var note = $"{(kind == "building" ? $"Building{(levels is int l3 ? $" ({l3} floors)" : "")}, floor {floor}{(estimated ? " (estimated)" : "")}, {(lift ? "lift" : "stairs")}" : kind == "villa" ? (floor > 0 ? $"Villa, upstairs" : "Villa") : kind == "townhouse" ? "Townhouse" : kind == "warehouse" ? "Warehouse / store" : "Other place")}{(walk >= 30 ? $", {walk:0} m walk from the van" : "")}{(bname is null ? "" : $" – {bname}")}";
        j.PlaceNote = note.Length > 300 ? note[..300] : note;
        j.ExpectedLoadMin = LoadingEffort.Expected(j, items);
    }

    /// <summary>The OpenStreetMap building the spot is in (or the nearest within 45 m).</summary>
    async Task<(string? Building, string? Levels, string? Name, double Area, double DistM)?> OsmAsync(double lat, double lng, CancellationToken ct)
    {
        var la = lat.ToString(CultureInfo.InvariantCulture); var lo = lng.ToString(CultureInfo.InvariantCulture);
        var q = $"[out:json][timeout:20];(way(around:45,{la},{lo})[building];relation(around:45,{la},{lo})[building];);out tags geom 12;";
        JsonDocument? doc = null;
        for (var k = 0; k < Overpass.Length && doc is null; k++)
        {
            var url = Overpass[(mirror + k) % Overpass.Length];
            try
            {
                using var r = await Http.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string> { ["data"] = q }), ct);
                if (!r.IsSuccessStatusCode) { mirror++; continue; }
                doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            }
            catch (Exception) when (!ct.IsCancellationRequested) { mirror++; }
        }
        if (doc is null) throw new InvalidOperationException("The map service did not answer");
        (string?, string?, string?, double, double)? best = null; var bestRank = double.MaxValue;
        foreach (var el in doc.RootElement.GetProperty("elements").EnumerateArray())
        {
            if (!el.TryGetProperty("geometry", out var g) || g.ValueKind != JsonValueKind.Array) continue;
            var ring = g.EnumerateArray().Where(p => p.TryGetProperty("lat", out _)).Select(p => (p.GetProperty("lat").GetDouble(), p.GetProperty("lon").GetDouble())).ToList();
            if (ring.Count < 3) continue;
            string? T(string key) => el.TryGetProperty("tags", out var t) && t.TryGetProperty(key, out var v) ? v.GetString() : null;
            var inside = PlaceText.Inside(ring, lat, lng);
            var c = (ring.Average(p => p.Item1), ring.Average(p => p.Item2));
            var dist = GeoMath.HaversineKm(lat, lng, c.Item1, c.Item2) * 1000;
            var rank = inside ? -1 : dist;
            if (rank < bestRank) { bestRank = rank; best = (T("building"), T("building:levels") ?? T("levels"), T("name") ?? T("name:en"), PlaceText.AreaM2(ring), inside ? 0 : dist); }
        }
        return best;
    }
}
