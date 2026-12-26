// Daily fleet housekeeping (v0.12): renewal and service reminders 30 days ahead (point 24), deleting item photos after
// 3 years (decided 19 Dec 2026; vehicle documents are kept), and turning waiting voice notes into text once the AI is set up.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class FleetHousekeeping(IServiceScopeFactory scopes, ILogger<FleetHousekeeping> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), stop);
        var tick = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (tick % 24 == 0) await RunOnceAsync(stop);   // everything, every 6 hours
                else await VoiceOnlyAsync(stop);                // voice notes still without text, every 15 minutes
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Fleet housekeeping failed"); ProblemLog.Current?.Report("fleet-housekeeping", "Fleet", "Fleet housekeeping (auto-closing days, clean-up) failed", ProblemLog.Detail(ex), "#/problems"); }   // v0.17.14 (audit)
            tick++;
            await Task.Delay(TimeSpan.FromMinutes(15), stop);
        }
    }

    private async Task VoiceOnlyAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var fleet = scope.ServiceProvider.GetRequiredService<FleetCollectionService>();
        var waiting = await db.VoiceNotes.Where(v => !v.Done && v.CreatedUtc > DateTime.UtcNow.AddDays(-30)).OrderBy(v => v.CreatedUtc).Take(20).ToListAsync(ct);
        foreach (var v in waiting) { await fleet.ProcessVoiceAsync(v, ct); await db.SaveChangesAsync(ct); if (!v.Done) break; }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var vehicles = sp.GetRequiredService<FleetVehicleService>();
        var audit = sp.GetRequiredService<AuditService>();
        var fleet = sp.GetRequiredService<FleetCollectionService>();

        // 1. Reminders: once per item and due date, to admins and fleet supervisors
        var supervisors = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => e.Id).ToListAsync(ct);
        // v0.17.3: renewals and services are now on the supervisors' to-do list (SupervisorTodo), reminded until done
        _ = supervisors; _ = vehicles;
        await db.SaveChangesAsync(ct);

        // 2. Item and outcome photos older than 3 years
        var deleted = await fleet.DeleteOldPhotosAsync(ct);
        if (deleted > 0) log.LogInformation("Deleted {Count} fleet photos older than 3 years", deleted);

        // 3. Voice notes waiting for text (AI added later, or it failed)
        var waiting = await db.VoiceNotes.Where(v => !v.Done && v.CreatedUtc > DateTime.UtcNow.AddDays(-30)).OrderBy(v => v.CreatedUtc).Take(50).ToListAsync(ct);
        foreach (var v in waiting) await fleet.ProcessVoiceAsync(v, ct);
        await db.SaveChangesAsync(ct);
    }
}
