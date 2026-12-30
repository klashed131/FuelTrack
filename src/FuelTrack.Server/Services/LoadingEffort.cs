// v0.15.8 (agreed with Faraz Moula, 25 Dec 2026): how much loading work each donor visit really was, estimated by Tarahum
// AI from the item photos - weight, size, taking big items apart, and the place (basement, corridor, stairs, cluttered
// storage, open villa). The helpers' loading speed is measured against this expected time, so a hard visit done well
// scores as well as an easy one. Waiting for the donor (Arrived -> Loading) is never counted. (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public static class LoadingEffort
{
    /// <summary>Expected minutes to load what was collected at one visit: items + taking apart + the place.</summary>
    public static double? Expected(FleetJob j, IEnumerable<FleetItem> items)
    {
        var mine = items.Where(i => i.JobId == j.Id && i.Condition != ItemCondition.Rejected).ToList();
        if (mine.Count == 0 || mine.Any(i => i.LoadMin is null)) return null;
        var m = mine.Sum(i => i.Count * (i.LoadMin!.Value + (i.Dismantle == "yes" ? i.DismantleMin ?? 0 : i.Dismantle == "maybe" ? (i.DismantleMin ?? 0) / 2 : 0)));
        return Math.Round(m + (j.SiteExtraMin ?? 0), 1);
    }

    /// <summary>Actual loading minutes: from "Loading" (or arrival when Loading was not tapped) to "Done".</summary>
    public static double? Actual(FleetJob j) =>
        j.DoneUtc is DateTime d && (j.LoadingUtc ?? j.ArrivedUtc) is DateTime s && d > s ? Math.Min(240, (d - s).TotalMinutes) : null;

    public static bool HardPlace(string? kind) => kind is not null && kind != "villa / open area";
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
            await db.SaveChangesAsync(ct);
            done++;
            await Task.Delay(TimeSpan.FromSeconds(4), ct);
        }
        return done;
    }
}
