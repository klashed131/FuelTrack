// v0.17.32 (agreed 28 Dec 2026): reminders asked of Tarahum AI ("remind me at 4 pm to call the donor") are sent on time.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class WorkReminders(IServiceScopeFactory scopes, ILogger<WorkReminders> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromSeconds(40), stop);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
                var due = await db.WorkNotes.Where(n => !n.Done && n.SentUtc == null && n.RemindUtc != null && n.RemindUtc <= DateTime.UtcNow).Take(50).ToListAsync(stop);
                foreach (var n in due)
                {
                    var link = n.OnKind == "donor" && n.OnId != null ? "#/fleet?t=donors" : n.OnKind == "vehicle" && n.OnId != null ? $"#/fleet?t=care&veh={n.OnId}" : "#/me";
                    audit.Notify(n.EmployeeId, null, "Reminder", n.Text + (n.OnName is null ? "" : $" ({n.OnName})"), link);
                    n.SentUtc = DateTime.UtcNow;
                }
                if (due.Count > 0) await db.SaveChangesAsync(stop);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Reminders"); }
            await Task.Delay(TimeSpan.FromSeconds(45), stop);
        }
    }
}
