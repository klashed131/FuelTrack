// v0.17.1 (25 Dec 2026): safety net - a finished trip that still has no distance but now has GPS points or odometer readings
// (they arrived late, or the calculation failed once) is calculated again by itself every few minutes.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class TripRecalculator(IServiceScopeFactory scopes, ILogger<TripRecalculator> log) : BackgroundService
{
    // a trip is tried again only when something new arrived for it (more GPS points), not every round
    readonly Dictionary<Guid, int> tried = new();
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), stop);
        while (!stop.IsCancellationRequested)
        {
            try { await RoundAsync(stop); }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Trip recalculation"); }
            await Task.Delay(TimeSpan.FromMinutes(5), stop);
        }
    }

    async Task RoundAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tp = scope.ServiceProvider.GetRequiredService<TripProcessor>();
        var pl = scope.ServiceProvider.GetRequiredService<ProblemLog>();
        var since = DateTime.UtcNow.AddDays(-45);
        var ids = await db.Trips.AsNoTracking()
            .Where(t => t.StartUtc >= since && t.FinalDistanceKm == null && (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded)
                && t.ReviewStatus != ReviewStatus.Reviewed && !t.IsManual
                && (db.GpsPoints.Count(p => p.TripId == t.Id) >= 2 || (t.StartOdometerReadingId != null && t.EndOdometerReadingId != null)))
            .OrderByDescending(t => t.StartUtc).Select(t => new { t.Id, N = db.GpsPoints.Count(p => p.TripId == t.Id) }).Take(200).ToListAsync(ct);
        foreach (var (id, n) in ids.Where(x => !tried.TryGetValue(x.Id, out var was) || was != x.N).Take(40).Select(x => (x.Id, x.N)))
        {
            tried[id] = n;
            try
            {
                var t = await db.Trips.FirstAsync(x => x.Id == id, ct);
                await tp.ProcessAsync(t, ct);
                await db.SaveChangesAsync(ct);
                if (t.FinalDistanceKm is double km) log.LogInformation("Trip {Id} calculated late: {Km} km", id, km);
                if (tp.Warnings.Count > 0) await pl.ReportAsync($"trip-soft:{id}", "Trips", "Part of a trip could not be worked out (km saved)", string.Join("\n", tp.Warnings), $"#/trip/{id}", "Warning");
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // v0.17.8: shown on the Problems page (it used to go only to the server log)
                log.LogWarning(ex, "Trip {Id} recalculation", id); db.ChangeTracker.Clear();
                try { await pl.ReportAsync($"trip-calc:{id}", "Trips", "A trip could not be calculated", ProblemLog.Detail(ex), $"#/trip/{id}", "Error"); } catch { }
            }
        }
    }
}
