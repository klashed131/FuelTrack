// v0.15.8 (agreed with Faraz Moula, 25 Dec 2026): how much loading work each donor visit really was, estimated by Tarahum
// AI from the item photos - weight, size, taking big items apart, and the place (basement, corridor, stairs, cluttered
// storage, open villa). The helpers' loading speed is measured against this expected time, so a hard visit done well
// scores as well as an easy one. Waiting for the donor (Arrived -> Loading) is never counted. (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;
using FuelTrack.Core.Calc;

namespace FuelTrack.Server.Services;

public static class LoadingEffort
{
    /// <summary>Expected minutes to load what was collected at one visit: items + taking apart + the place, times what the
    /// system has learned from real loading times for this kind of place and items (v0.17.85).</summary>
    public static double? Expected(FleetJob j, IEnumerable<FleetItem> items) =>
        Base(j, items) is double b ? Math.Round(b * Factor(Key(j, items)), 1) : null;

    /// <summary>Before learning: the AI's minutes per piece (a box or bag one person carries counts as a light piece), the
    /// AI's room difficulty, and the place from the map (floor, lift or stairs, walk from the van).</summary>
    public static double? Base(FleetJob j, IEnumerable<FleetItem> items)
    {
        var mine = items.Where(i => i.JobId == j.Id && i.Condition != ItemCondition.Rejected).ToList();
        if (mine.Count == 0 || mine.Any(i => i.LoadMin is null)) return null;
        double One(FleetItem i)
        {
            if (OnePerson(i)) return Math.Min(i.LoadMin!.Value, 0.5);
            return i.LoadMin!.Value + (i.Dismantle == "yes" ? i.DismantleMin ?? 0 : i.Dismantle == "maybe" ? (i.DismantleMin ?? 0) / 2 : 0);
        }
        var m = mine.Sum(i => i.Count * One(i));
        return Math.Round(m + PlaceMin(j), 1);
    }

    /// <summary>The minutes the place adds: from the map and phones when known (plus clutter, corridors or a basement seen in the
    /// photos), otherwise what Tarahum AI saw in the photos.</summary>
    public static double PlaceMin(FleetJob j)
    {
        if (j.PlaceExtraMin is not double p) return j.SiteExtraMin ?? 0;
        var room = j.SiteKind is "cluttered room" or "corridor" or "basement / storage" ? j.SiteExtraMin ?? 0 : 0;
        return Math.Min(240, p + room);
    }

    static readonly Regex Packed = new(@"\b(box|boxes|bag|bags|carton|cartons|sack|sacks|bundle|bundles|basket)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    /// <summary>A box or bag of clothes, toys, books or small things: one person carries it, nothing to take apart.</summary>
    public static bool OnePerson(FleetItem i) =>
        (StockCatalog.PackedClothing(i.Category, i.Description, null) || Packed.IsMatch($"{i.Category} {i.Description}"))
        && (i.WeightKg is null or <= 25) && i.SizeClass is not ("large" or "very large");

    /// <summary>Carrying trips the team makes between the items and the van (two helpers carry two light pieces at once).</summary>
    public static double Trips(IEnumerable<FleetItem> mine) => mine.Where(i => i.Condition != ItemCondition.Rejected)
        .Sum(i => i.Count * (OnePerson(i) || i.SizeClass == "small" ? 0.34 : (i.Carriers ?? 1) >= 2 || i.SizeClass is "large" or "very large" ? 1.0 : 0.5));

    /// <summary>Minutes the place adds to the whole visit (v0.17.85): every trip walks from the items to the parked van and back,
    /// waits for the lift and rides it, or carries up and down the stairs; a building adds a few minutes to get in.</summary>
    public static double PlaceExtra(string kind, int floor, bool lift, double walkM, double trips)
    {
        trips = Math.Max(1, trips);
        var walk = 2 * Math.Max(0, walkM - 15) / 55;            // carrying, about 55 m a minute
        var up = floor <= 0 ? 0 : lift ? 1.5 + floor * 0.08 : floor * 0.9;
        var access = kind == "building" ? 3 : 0;
        return Math.Round(Math.Min(200, trips * (walk + up) + access), 1);
    }

    /// <summary>What kind of visit this was, for learning: the place and the main kind of items.</summary>
    public static string Key(FleetJob j, IEnumerable<FleetItem> items)
    {
        var place = j.PlaceKind ?? (j.SiteKind switch { null => "unknown", "villa / open area" => "villa", "building" or "corridor" => "building", "stairs" => "building", _ => "other" });
        if (place == "building" && j.PlaceLift == false) place = "building-stairs";
        var mine = items.Where(i => i.JobId == j.Id && i.Condition != ItemCondition.Rejected).ToList();
        var furn = mine.Where(i => StockCatalog.Section(i.Category, i.Description) == "furniture" && !OnePerson(i)).Sum(i => i.Count * (i.LoadMin ?? 1));
        var rest = mine.Where(i => StockCatalog.Section(i.Category, i.Description) != "furniture" || OnePerson(i)).Sum(i => i.Count * (i.LoadMin ?? 0.3));
        return $"{place}|{(furn >= rest ? "furniture" : "light")}";
    }

    /// <summary>Learned from real loading times (all teams, last 120 days): actual ÷ expected for each kind of visit, pulled
    /// towards 1 while there are few visits. Set by the place survey every hour.</summary>
    public static Dictionary<string, (double Factor, int Visits)> Learned { get; set; } = new();
    public static double Factor(string key) => Learned.TryGetValue(key, out var f) ? f.Factor : 1;

    public static Dictionary<string, (double Factor, int Visits)> Learn(IEnumerable<(string Key, double Expected, double Actual)> visits) =>
        visits.Where(v => v.Expected > 0 && v.Actual > 0 && v.Actual / v.Expected is > 0.15 and < 6).GroupBy(v => v.Key)
            .ToDictionary(g => g.Key, g => (Math.Round(Math.Clamp((g.Sum(v => v.Actual) + 300) / (g.Sum(v => v.Expected) + 300), 0.6, 2.0), 3), g.Count()));

    /// <summary>Actual loading minutes: from "Loading" (or arrival when Loading was not tapped) to "Done".</summary>
    public static double? Actual(FleetJob j) =>
        j.DoneUtc is DateTime d && (j.LoadingUtc ?? j.ArrivedUtc) is DateTime s && d > s ? Math.Min(240, (d - s).TotalMinutes) : null;

    public static bool HardPlace(string? kind) => kind is not null && kind != "villa / open area" && kind != "villa";
}

/// <summary>Background: asks Tarahum AI about collected visits that have no estimate yet (newest first, a few at a time;
/// older visits are done too, one small AI call per visit).</summary>
public class LoadingEffortFiller(IServiceScopeFactory scopes, ILogger<LoadingEffortFiller> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromMinutes(3), stop);
        while (!stop.IsCancellationRequested)
        {
            var done = 0;
            try { done = await RoundAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Loading work estimates"); }
            if (done > 0) log.LogInformation("Estimated the loading work of {N} donor visits", done);
            await Task.Delay(done >= 5 ? TimeSpan.FromSeconds(40) : TimeSpan.FromMinutes(5), stop);
        }
    }

    private async Task<int> RoundAsync(CancellationToken ct)
    {
        if (AiService.CameraActiveUntil > DateTime.UtcNow) return 0;    // the live camera comes first
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ai = scope.ServiceProvider.GetRequiredService<AiService>();
        var files = scope.ServiceProvider.GetRequiredService<FileStorage>();
        if (!await ai.VisionReadyAsync(ct)) return 0;
        var jobs = await db.FleetJobs.Where(j => j.Status == FleetJobStatus.Collected && j.ExpectedLoadMin == null && j.EffortTries < 2
                && db.FleetItems.Any(i => i.JobId == j.Id && i.PhotoPath != null && i.AiJson != null))
            .OrderByDescending(j => j.DoneUtc).Take(5).ToListAsync(ct);
        var done = 0;
        foreach (var j in jobs)
        {
            var items = await db.FleetItems.Where(i => i.JobId == j.Id && i.Condition != ItemCondition.Rejected).OrderBy(i => i.Id).ToListAsync(ct);
            if (items.Count == 0) { j.EffortTries = 2; await db.SaveChangesAsync(ct); continue; }
            var photos = new List<byte[]>();
            foreach (var path in items.Where(i => i.PhotoPath != null).Select(i => i.PhotoPath!).Distinct().Take(4))
            {
                var full = files.FullPath(path);
                if (!File.Exists(full)) continue;
                var mid = full + ".m.jpg";                                 // 800 px is enough to see the items and the room
                var use = await Thumbnails.MakeAsync(full, mid, null, 800) ? mid : full;
                photos.Add(await File.ReadAllBytesAsync(use, ct));
            }
            if (photos.Count == 0) { j.EffortTries = 2; await db.SaveChangesAsync(ct); continue; }
            var names = items.Select(i => $"{i.Count} x {i.Category}{(string.IsNullOrWhiteSpace(i.Description) ? "" : " - " + i.Description)}{(string.IsNullOrWhiteSpace(i.Size) ? "" : " (" + i.Size + ")")}").ToList();
            var e = await ai.EstimateEffortAsync(photos, names, ct);
            if (e is null) break;                                          // Tarahum AI not reachable now: later, try not counted
            j.EffortTries++;
            foreach (var x in e.Items)
            {
                var it = items[x.N];
                it.WeightKg = x.WeightKg; it.SizeClass = x.SizeClass; it.Carriers = x.Carriers; it.Dismantle = x.Dismantle;
                it.DismantleMin = x.DismantleMin; it.LoadMin = x.LoadMin;
            }
            // an item the AI left out gets a modest default so the visit still counts
            foreach (var it in items.Where(i => i.LoadMin is null)) { it.LoadMin = 1; it.Dismantle ??= "no"; }
            j.SiteKind = e.SiteKind; j.SiteExtraMin = e.SiteExtraMin ?? 0; j.SiteNote = e.SiteNote?.Length > 300 ? e.SiteNote[..300] : e.SiteNote;
            j.ExpectedLoadMin = LoadingEffort.Expected(j, items);
            if (j.PlaceSource is not null) { j.PlaceSource = null; j.PlaceTries = 0; }   // v0.17.85: the place is worked out again with the item sizes
            await db.SaveChangesAsync(ct);
            done++;
            await Task.Delay(TimeSpan.FromSeconds(4), ct);
        }
        return done;
    }
}
