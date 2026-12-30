// v0.17.3 (agreed with Faraz Moula, 26 Dec 2026): the supervisors' to-do list and "Nearby donors" for planning a day.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
public class TodoController(AppDbContext db, AuditService audit, SettingsService settings, IServiceScopeFactory scopes) : ControllerBase
{
    async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    bool IsOffice(Employee me) => me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;

    [HttpGet("api/todo")]
    public async Task<IActionResult> List([FromQuery] bool? refresh, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (refresh == true) await SupervisorTodo.RefreshAsync(scopes, ct);
        var today = SupervisorTodo.Today;
        var open = await db.SupervisorTasks.AsNoTracking().Where(t => !t.Done).ToListAsync(ct);
        var since = DateTime.UtcNow.AddDays(-14);
        var done = await db.SupervisorTasks.AsNoTracking().Where(t => t.Done && t.DoneUtc >= since).OrderByDescending(t => t.DoneUtc).Take(40).ToListAsync(ct);
        var who = await db.Employees.AsNoTracking().Where(e => done.Select(d => d.DoneById).Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        // v0.17.27: who each task is for (vehicle work: the primary inspector; the rest: the other supervisors)
        var rules = await settings.GetAsync();
        var supRows = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => new { e.Id, e.FullName }).ToListAsync(ct);
        var sups = supRows.Select(x => x.Id).ToList();
        var supName = supRows.ToDictionary(x => x.Id, x => x.FullName);
        List<Guid> For(SupervisorTask t) => SupervisorTodo.AssigneesOf(t.Kind, rules, sups);
        var isHead = rules.IsHeadNow(me.Id) || User.IsAdmin();
        object Row(SupervisorTask t)
        {
            var overdue = t.DueKm is double dk && t.NowKm is double nk ? nk >= dk : t.DueDate is DateOnly d && d < today;
            var daysLeft = t.DueDate is DateOnly d2 ? d2.DayNumber - today.DayNumber : (int?)null;
            return new
            {
                t.Id, t.Kind, t.Title, t.Body, t.Link, due = t.DueDate?.ToString("yyyy-MM-dd"), t.DueKm, t.NowKm, overdue, daysLeft,
                kmLeft = t.DueKm is double a && t.NowKm is double b ? Math.Round(a - b) : (double?)null,
                t.Done, doneUtc = t.DoneUtc, t.DoneNote, doneBy = t.DoneById is Guid g ? who.GetValueOrDefault(g) : null,
                canTick = !t.Done && (t.Kind is "Fines" or "Enoc" || User.IsAdmin()),
                mine = For(t).Contains(me.Id), forWho = For(t).Count == sups.Count && sups.Count > 1 ? "All supervisors" : string.Join(", ", For(t).Select(x => supName.GetValueOrDefault(x) ?? "")),
                care = SupervisorTodo.CareKinds.Contains(t.Kind),
            };
        }
        // overdue first, then the nearest
        var rows = open.OrderByDescending(t => t.DueKm is double dk && t.NowKm is double nk ? nk >= dk : t.DueDate < today)
            .ThenBy(t => t.DueDate ?? DateOnly.MaxValue).ThenBy(t => t.Title).Select(Row).ToList();
        // the head of supervisors (and the admin) see everyone's tasks side by side
        object? team = null;
        if (isHead)
        {
            var weekAgo = DateTime.UtcNow.AddDays(-7);
            var doneWeek = await db.SupervisorTasks.AsNoTracking().Where(t => t.Done && t.DoneUtc >= weekAgo).ToListAsync(ct);
            team = sups.Select(id => new
            {
                id, name = supName[id],
                role = id == rules.HeadNow ? (id == rules.HeadSupervisorId ? "Head of supervisors" : "Acting head of supervisors") : id == rules.HeadSupervisorId ? "Head of supervisors (on leave)" : id == rules.HeadSupervisorId ? "Head of supervisors" : id == rules.PrimaryInspectorId ? "Primary vehicle inspector" : id == rules.SecondInspectorId ? "Secondary inspector" : "Supervisor",
                open = open.Count(t => For(t).Contains(id)),
                overdue = open.Count(t => For(t).Contains(id) && (t.DueKm is double dk && t.NowKm is double nk ? nk >= dk : t.DueDate < today)),
                doneWeek = doneWeek.Count(t => t.DoneById == id || (t.DoneById == null && For(t).Contains(id) && !(t.DoneNote ?? "").StartsWith("Missed"))),
                missed = doneWeek.Count(t => (t.DoneNote ?? "").StartsWith("Missed") && For(t).Contains(id)),
            }).OrderByDescending(x => x.overdue).ThenBy(x => x.name).ToList();
        }
        return Ok(new { open = rows, done = done.Select(Row), count = open.Count, team, rolesSet = rules.PrimaryInspectorId != null || rules.HeadSupervisorId != null });
    }

    // ---- v0.17.27 (agreed 28 Dec 2026): primary vehicle inspector, secondary inspector, head of supervisors (Settings)
    [HttpGet("api/fleet/roles")]
    public async Task<IActionResult> Roles(CancellationToken ct)
    {
        var r = await settings.GetAsync();
        var people = await db.Employees.AsNoTracking().Where(e => e.IsActive && (e.FleetRole == FleetRole.Supervisor || e.IsVehicleInspector)).OrderBy(e => e.FullName)
            .Select(e => new { e.Id, e.FullName, fleetRole = e.FleetRole.ToString(), e.IsVehicleInspector }).ToListAsync(ct);
        return Ok(new { primaryInspectorId = r.PrimaryInspectorId, secondInspectorId = r.SecondInspectorId, headSupervisorId = r.HeadSupervisorId, lateAt = r.FleetLateAt,
            warehouseReceiverId = r.WarehouseReceiverId, warehouseBackupId = r.WarehouseBackupId, people });
    }

    public record RolesIn(Guid? PrimaryInspectorId, Guid? SecondInspectorId, Guid? HeadSupervisorId, string? LateAt = null, Guid? WarehouseReceiverId = null, Guid? WarehouseBackupId = null);
    [HttpPost("api/admin/fleet/roles")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> RolesSave(RolesIn x, CancellationToken ct)
    {
        if (x.PrimaryInspectorId is Guid p && p == x.SecondInspectorId) return BadRequest(new { message = "The primary and the secondary inspector must be two different people." });
        var r = await settings.GetAsync();
        await settings.SaveAsync(r with { PrimaryInspectorId = x.PrimaryInspectorId, SecondInspectorId = x.SecondInspectorId, HeadSupervisorId = x.HeadSupervisorId, WarehouseReceiverId = x.WarehouseReceiverId, WarehouseBackupId = x.WarehouseBackupId, FleetLateAt = TimeOnly.TryParse(x.LateAt, out var la) ? la.ToString("HH:mm") : r.FleetLateAt });
        PerfCache.Clear();   // v0.17.29: new roles show in the scores at once
        audit.Log(User.UserId(), "FleetRolesSaved", "Settings", null, $"inspector {x.PrimaryInspectorId}, second {x.SecondInspectorId}, head {x.HeadSupervisorId}");
        await db.SaveChangesAsync(ct);
        return await Roles(ct);
    }

    [HttpGet("api/todo/count")]
    public async Task<IActionResult> Count(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Ok(new { count = 0, overdue = 0 });
        var today = SupervisorTodo.Today;
        var open = await db.SupervisorTasks.AsNoTracking().Where(t => !t.Done).Select(t => new { t.Kind, t.DueDate, t.DueKm, t.NowKm }).ToListAsync(ct);
        // v0.17.27: the number shows the person's own tasks
        var rules = await settings.GetAsync();
        if (me.FleetRole == FleetRole.Supervisor && (rules.PrimaryInspectorId != null))
        {
            var sups = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => e.Id).ToListAsync(ct);
            open = open.Where(t => SupervisorTodo.AssigneesOf(t.Kind, rules, sups).Contains(me.Id)).ToList();
        }
        return Ok(new { count = open.Count, overdue = open.Count(t => t.DueKm is double dk && t.NowKm is double nk ? nk >= dk : t.DueDate < today) });
    }

    public record Tick(string? Note);

    /// <summary>Fines/Salik "checked, nothing new" and ENOC "no statement" can be ticked by a supervisor; anything else by the admin (with a note).</summary>
    [HttpPost("api/todo/{id:guid}/done")]
    public async Task<IActionResult> Done(Guid id, Tick r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var t = await db.SupervisorTasks.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (t.Done) return Ok(new { ok = true });
        if (!(t.Kind is "Fines" or "Enoc") && !User.IsAdmin()) return BadRequest(new { message = "This closes by itself when the document, bill or plan is uploaded." });
        var note = (r.Note ?? "").Trim();
        if (t.Kind != "Fines" && note.Length < 3) return BadRequest(new { message = "Write a short note why it is done." });
        t.Done = true; t.DoneUtc = DateTime.UtcNow; t.DoneById = me.Id; t.DoneNote = note.Length > 0 ? note : "Checked, nothing new"; t.UpdatedUtc = DateTime.UtcNow;
        audit.Log(me.Id, "TodoDone", nameof(SupervisorTask), t.Id, $"{t.Title}: {t.DoneNote}");
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    // ------------------------------------------------------------------ nearby donors for a day
    public record Nearby(Guid Id, string DonorName, string? Phone, string? Address, string? Items, string Date, string Status, string Why, double NearKm, string NearTo, double SavedKm, double? Lat = null, double? Lng = null);

    /// <summary>v0.17.16 (agreed 27 Dec 2026): drivers nearest first for one donor - from where the van is now (today, live), else from
    /// the nearest stop already on his list that day, else from Tarahum - with how many stops he still has.</summary>
    [HttpGet("api/fleet/jobs/{id:guid}/nearest-drivers")]
    public async Task<IActionResult> NearestDrivers(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var j = await db.FleetJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (j is null) return NotFound();
        var s = await settings.GetAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
        var drivers = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Driver).Select(e => new { e.Id, e.FullName }).ToListAsync(ct);
        var jobs = await db.FleetJobs.AsNoTracking().Where(x => x.Date == j.Date && x.DriverId != null && x.Id != id && x.Status != FleetJobStatus.Cancelled && x.ArchivedUtc == null)
            .Select(x => new { x.DriverId, x.Lat, x.Lng, x.DonorName, x.Status }).ToListAsync(ct);
        var live = j.Date == today ? await db.FleetDays.AsNoTracking().Where(d => d.Status == FleetDayStatus.Active && d.LastLat != null && d.LastLng != null)
            .Select(d => new { d.DriverId, d.LastLat, d.LastLng, d.LastSeenUtc }).ToListAsync(ct) : new();
        var list = drivers.Select(d =>
        {
            var mine = jobs.Where(x => x.DriverId == d.Id).ToList();
            var left = mine.Count(x => x.Status is FleetJobStatus.Pending or FleetJobStatus.Arrived or FleetJobStatus.Loading);
            double? km = null; string from = "";
            if (j.Lat is double la && j.Lng is double lo)
            {
                if (live.FirstOrDefault(x => x.DriverId == d.Id) is { } lv) { km = GeoMath.HaversineKm(lv.LastLat!.Value, lv.LastLng!.Value, la, lo) * 1.3; from = "where the van is now"; }
                else if (mine.Where(x => x.Lat != null && x.Lng != null).Select(x => (x, k: GeoMath.HaversineKm(x.Lat!.Value, x.Lng!.Value, la, lo) * 1.3)).OrderBy(x => x.k).FirstOrDefault() is { x: not null } ns)
                { km = ns.k; from = "from " + ns.x.DonorName + " on his list"; }
                else { km = GeoMath.HaversineKm(s.OfficeLat, s.OfficeLng, la, lo) * 1.3; from = "from Tarahum"; }
            }
            return new { driverId = d.Id, name = d.FullName, km = km is double v ? Math.Round(v, 1) : (double?)null, from, stopsLeft = left, stops = mine.Count };
        }).OrderBy(x => x.km ?? 9999).ThenBy(x => x.stopsLeft).ToList();
        return Ok(new { hasLocation = j.Lat != null, drivers = list });
    }

    /// <summary>Donors booked for later days, or missed ones (not available, or rescheduled without a new date), that are within
    /// 3 km of a donor already planned on this day: adding them to this day saves a separate trip.</summary>
    [HttpGet("api/fleet/plan/nearby")]
    public async Task<IActionResult> NearbyList([FromQuery] string date, [FromQuery] double? km, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (!DateOnly.TryParse(date, out var day)) return BadRequest(new { message = "Choose a date." });
        var within = Math.Clamp(km ?? 3, 0.5, 15);
        var planned = await db.FleetJobs.AsNoTracking().Where(j => j.Date == day && j.Lat != null && j.Lng != null && j.Status != FleetJobStatus.Cancelled && j.ArchivedUtc == null).ToListAsync(ct);
        if (planned.Count == 0)
        {
            // v0.17.29: say which nearby days do have donors planned, so the supervisor can switch with one tap
            var today0 = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
            var days = await db.FleetJobs.AsNoTracking().Where(j => j.Date >= today0 && j.Date <= today0.AddDays(14) && j.Lat != null && j.Status != FleetJobStatus.Cancelled && j.ArchivedUtc == null)
                .GroupBy(j => j.Date).Select(g => new { date = g.Key, count = g.Count() }).OrderBy(x => x.date).Take(5).ToListAsync(ct);
            return Ok(new { planned = 0, items = Array.Empty<Nearby>(), message = "No donor is planned on this day yet. Suggestions are donors close to the ones already planned, so choose a day that has donors.",
                days = days.Select(x => new { date = x.date.ToString("yyyy-MM-dd"), x.count }) });
        }
        var s = await settings.GetAsync();
        var plannedPhones = planned.Select(p => Digits(p.DonorPhone)).Where(p => p.Length > 0).ToHashSet();
        var later = await db.FleetJobs.AsNoTracking().Where(j => j.Lat != null && j.Lng != null && j.ArchivedUtc == null && j.DayId == null && j.Status == FleetJobStatus.Pending
            && j.Date > day && j.Date <= day.AddDays(21)).ToListAsync(ct);
        var from = day.AddDays(-30);
        var missed = await db.FleetJobs.AsNoTracking().Where(j => j.Lat != null && j.Lng != null && j.ArchivedUtc == null && j.Date >= from && j.Date < day
            && (j.Status == FleetJobStatus.NotAvailable || (j.Status == FleetJobStatus.Rescheduled && j.RescheduleDate == null))).ToListAsync(ct);
        // a missed donor that already has a newer visit is not suggested again
        var newer = await db.FleetJobs.AsNoTracking().Where(j => j.Date >= from && j.Status != FleetJobStatus.Cancelled).Select(j => new { j.Date, j.DonorName, j.DonorPhone }).ToListAsync(ct);
        missed = missed.Where(m => !newer.Any(n => n.Date > m.Date && (Digits(n.DonorPhone) is var p && p.Length > 0 && p == Digits(m.DonorPhone) || n.DonorName == m.DonorName))).ToList();
        var list = new List<Nearby>();
        foreach (var c in later.Select(j => (j, "Booked for a later day")).Concat(missed.Select(j => (j, j.Status == FleetJobStatus.NotAvailable ? "Was not available" : "Rescheduled, no new date"))))
        {
            var (j, why) = c;
            if (plannedPhones.Contains(Digits(j.DonorPhone)) && Digits(j.DonorPhone).Length > 0) continue;
            var near = planned.Select(p => (p, d: GeoMath.HaversineKm(p.Lat!.Value, p.Lng!.Value, j.Lat!.Value, j.Lng!.Value))).MinBy(x => x.d);
            if (near.d > within) continue;
            // a separate trip from Tarahum and back, against the small detour from the planned donor (roads ~1.3 x straight line)
            var alone = 2 * GeoMath.HaversineKm(s.OfficeLat, s.OfficeLng, j.Lat!.Value, j.Lng!.Value) * 1.3;
            var detour = 2 * near.d * 1.3;
            list.Add(new Nearby(j.Id, j.DonorName, j.DonorPhone, j.Address, j.Items, j.Date.ToString("yyyy-MM-dd"), j.Status.ToString(), why,
                Math.Round(near.d, 1), near.p.DonorName, Math.Round(Math.Max(0, alone - detour)), j.Lat, j.Lng));
        }
        return Ok(new { planned = planned.Count, items = list.OrderBy(x => x.NearKm).Take(40) });
    }

    public record AddNearby(Guid JobId, string Date);

    /// <summary>A later donor moves to this day; a missed one gets a new visit on this day (the old record stays as it was).</summary>
    [HttpPost("api/fleet/plan/nearby/add")]
    public async Task<IActionResult> NearbyAdd(AddNearby r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (!DateOnly.TryParse(r.Date, out var day)) return BadRequest(new { message = "Choose a date." });
        var j = await db.FleetJobs.FirstOrDefaultAsync(x => x.Id == r.JobId, ct);
        if (j is null) return NotFound();
        if (j.Status == FleetJobStatus.Pending && j.DayId == null && j.Date > day)
        {
            var was = j.Date;
            j.Date = day; j.DriverId = null; j.VehicleId = null; j.AssignedUtc = null; j.UpdatedUtc = DateTime.UtcNow;
            j.Notes = $"Moved from {was:dd MMM} (near another donor){(string.IsNullOrWhiteSpace(j.Notes) ? "" : " · " + j.Notes)}";
            audit.Log(me.Id, "NearbyDonorMoved", nameof(FleetJob), j.Id, $"{j.DonorName}: {was} -> {day}");
        }
        else if (j.Status is FleetJobStatus.NotAvailable or FleetJobStatus.Rescheduled && j.Date < day)
        {
            var copy = new FleetJob
            {
                Date = day, DonorName = j.DonorName, DonorPhone = j.DonorPhone, Address = j.Address, MapLink = j.MapLink, Lat = j.Lat, Lng = j.Lng,
                Items = j.Items, Notes = $"Visit again: {(j.Status == FleetJobStatus.NotAvailable ? "not available" : "rescheduled")} on {j.Date:dd MMM}", Status = FleetJobStatus.Pending,
                PinCorrected = j.PinCorrected, PinApprox = j.PinApprox,
            };
            db.FleetJobs.Add(copy);
            audit.Log(me.Id, "NearbyDonorAdded", nameof(FleetJob), copy.Id, $"{j.DonorName}: again on {day}");
        }
        else return BadRequest(new { message = "This donor can't be added to that day any more." });
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    static string Digits(string? s) => new string((s ?? "").Where(char.IsDigit).ToArray()) is var d && d.Length > 9 ? d[^9..] : d;
}
