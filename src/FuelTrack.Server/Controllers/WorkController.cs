// v0.17.32 (agreed with Faraz Moula, 28 Dec 2026): job roles and their KPIs, who is in which role, who acts for whom while on
// leave, the daily work form, help assignments for the day and the supervisor's monthly rating.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Domain;
using FuelTrack.Core.Rules;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/work")]
public class WorkController(AppDbContext db, SettingsService settings, AuditService audit) : ControllerBase
{
    private async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    private bool Office(Employee me) => me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;
    private static DateOnly? D(string? s) => DateOnly.TryParse(s, out var d) ? d : null;

    /// <summary>Roles, who is in them and who acts for whom (Settings > Job roles).</summary>
    [HttpGet("roles")]
    public async Task<IActionResult> Roles(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!Office(me)) return Forbid();
        await new WorkService(db).SeedAsync(ct);
        var roles = await db.JobRoles.AsNoTracking().OrderBy(r => r.SortOrder).ThenBy(r => r.Name).ToListAsync(ct);
        var asg = await db.JobAssignments.AsNoTracking().OrderBy(a => a.From).ToListAsync(ct);
        var names = await db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName)
            .Select(e => new { e.Id, e.FullName, fleetRole = e.FleetRole.ToString() }).ToListAsync(ct);
        var nm = names.ToDictionary(x => x.Id, x => x.FullName);
        var rules = await settings.GetAsync();
        var today = WorkService.Today();
        return Ok(new
        {
            canEdit = User.IsAdmin(),
            roles = roles.Select(r => new { r.Id, r.Name, r.NameAr, r.Description, r.IsActive, r.SortOrder, kpis = WorkService.KpisOf(r) }),
            assignments = asg.Where(a => a.To == null || a.To >= today.AddDays(-7)).Select(a => new { a.Id, a.EmployeeId, name = nm.GetValueOrDefault(a.EmployeeId), a.JobRoleId, a.SharePct,
                from = a.From?.ToString("yyyy-MM-dd"), to = a.To?.ToString("yyyy-MM-dd"), a.Note, oneDay = a.From != null && a.From == a.To }),
            acting = rules.Acting.Select((a, i) => new { index = i, a.EmployeeId, name = nm.GetValueOrDefault(a.EmployeeId), a.ForId, forName = nm.GetValueOrDefault(a.ForId),
                from = a.From.ToString("yyyy-MM-dd"), to = a.To.ToString("yyyy-MM-dd"), a.Note, now = a.From <= today && a.To >= today }),
            people = names,
        });
    }

    public record RoleIn(Guid? Id, string Name, string? NameAr, string? Description, List<WorkService.Kpi> Kpis, bool IsActive = true, int SortOrder = 0);

    [HttpPost("roles")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> SaveRole(RoleIn r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return BadRequest(new { message = "Give the role a name." });
        var kpis = (r.Kpis ?? new()).Where(k => !string.IsNullOrWhiteSpace(k.Label)).Select(k => k with
        {
            Key = string.IsNullOrWhiteSpace(k.Key) ? new string(k.Label.ToLowerInvariant().Where(char.IsLetterOrDigit).Take(24).ToArray()) : k.Key.Trim(),
            Kind = k.Kind is "count" or "check" or "rating" or "auto" ? k.Kind : "count",
            Weight = Math.Clamp(k.Weight, 0, 100), Target = Math.Max(0, k.Target),
        }).ToList();
        if (kpis.GroupBy(k => k.Key).Any(g => g.Count() > 1)) return BadRequest(new { message = "Two KPIs have the same key." });
        var role = r.Id is Guid id ? await db.JobRoles.FirstOrDefaultAsync(x => x.Id == id, ct) : null;
        if (role is null) db.JobRoles.Add(role = new JobRole());
        role.Name = r.Name.Trim(); role.NameAr = r.NameAr?.Trim(); role.Description = r.Description?.Trim(); role.KpisJson = WorkService.Json(kpis);
        role.IsActive = r.IsActive; role.SortOrder = r.SortOrder; role.UpdatedUtc = DateTime.UtcNow;
        audit.Log(User.UserId(), "JobRoleSaved", nameof(JobRole), role.Id, role.Name);
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return await Roles(ct);
    }

    public record AssignIn(Guid EmployeeId, Guid JobRoleId, int SharePct, string? From, string? To, string? Note);

    /// <summary>Puts a person in a role (admin). A one-day help assignment can also be given by supervisors (see help).</summary>
    [HttpPost("assign")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Assign(AssignIn r, CancellationToken ct)
    {
        if (!await db.JobRoles.AnyAsync(x => x.Id == r.JobRoleId, ct) || !await db.Employees.AnyAsync(e => e.Id == r.EmployeeId, ct)) return NotFound();
        db.JobAssignments.Add(new JobAssignment { EmployeeId = r.EmployeeId, JobRoleId = r.JobRoleId, SharePct = Math.Clamp(r.SharePct, 1, 100), From = D(r.From), To = D(r.To), Note = r.Note?.Trim(), ById = User.UserId() });
        audit.Log(User.UserId(), "JobAssigned", nameof(JobAssignment), r.EmployeeId, $"role {r.JobRoleId} {r.SharePct}%");
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return await Roles(ct);
    }

    [HttpDelete("assign/{id:guid}")]
    public async Task<IActionResult> Unassign(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var a = await db.JobAssignments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        if (!(User.IsAdmin() || Office(me) && a.From != null && a.From == a.To)) return Forbid();   // supervisors may remove one-day help only
        db.JobAssignments.Remove(a);
        audit.Log(User.UserId(), "JobUnassigned", nameof(JobAssignment), a.EmployeeId, $"role {a.JobRoleId}");
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return await Roles(ct);
    }

    public record HelpIn(Guid EmployeeId, Guid JobRoleId, string? Date, int? SharePct, string? Note);

    /// <summary>Today's help: an assisting staff member helps a section; that section's KPIs count for him on that day.</summary>
    [HttpPost("help")]
    public async Task<IActionResult> Help(HelpIn r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!Office(me)) return Forbid();
        var d = D(r.Date) ?? WorkService.Today();
        if (!await db.JobRoles.AnyAsync(x => x.Id == r.JobRoleId, ct)) return NotFound();
        if (await db.JobAssignments.AnyAsync(a => a.EmployeeId == r.EmployeeId && a.JobRoleId == r.JobRoleId && a.From == d && a.To == d, ct))
            return BadRequest(new { message = "Already given to this section on that day." });
        db.JobAssignments.Add(new JobAssignment { EmployeeId = r.EmployeeId, JobRoleId = r.JobRoleId, SharePct = Math.Clamp(r.SharePct ?? 50, 1, 100), From = d, To = d, Note = r.Note, ById = me.Id });
        var role = await db.JobRoles.AsNoTracking().FirstAsync(x => x.Id == r.JobRoleId, ct);
        audit.Notify(r.EmployeeId, null, $"Today you help: {role.Name}", $"{me.FullName} asked you to help {role.Name} on {d:ddd d MMM}. Its tasks count in your performance for that day.", "#/me");
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return await Roles(ct);
    }

    public record ActingIn(Guid EmployeeId, Guid ForId, string From, string To, string? Note);

    /// <summary>Someone acts for a person on leave (e.g. Farid for Majid).</summary>
    [HttpPost("acting")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Acting(ActingIn r, CancellationToken ct)
    {
        if (D(r.From) is not DateOnly f || D(r.To) is not DateOnly t || t < f) return BadRequest(new { message = "Give the first and the last day." });
        if (r.EmployeeId == r.ForId) return BadRequest(new { message = "Choose two different people." });
        var rules = await settings.GetAsync();
        await settings.SaveAsync(rules with { Acting = rules.Acting.Append(new ActingRow(r.EmployeeId, r.ForId, f, t, r.Note?.Trim())).ToList() });
        var forName = (await db.Employees.AsNoTracking().FirstAsync(e => e.Id == r.ForId, ct)).FullName;
        audit.Notify(r.EmployeeId, null, $"You act for {forName}", $"From {f:d MMM} to {t:d MMM} you act for {forName}: his tasks, reminders and KPIs come to you for those days.", "#/my-performance");
        audit.Log(User.UserId(), "ActingSaved", "Settings", r.EmployeeId, $"for {r.ForId} {f}..{t}");
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return await Roles(ct);
    }

    [HttpDelete("acting/{index:int}")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> ActingRemove(int index, CancellationToken ct)
    {
        var rules = await settings.GetAsync();
        if (index < 0 || index >= rules.Acting.Count) return NotFound();
        await settings.SaveAsync(rules with { Acting = rules.Acting.Where((_, i) => i != index).ToList() });
        audit.Log(User.UserId(), "ActingRemoved", "Settings", null, index.ToString());
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return await Roles(ct);
    }

    /// <summary>My work of a day: the KPIs of my roles with what is logged or counted.</summary>
    [HttpGet("day")]
    public async Task<IActionResult> Day([FromQuery] string? date, CancellationToken ct)
    {
        var d = D(date) ?? WorkService.Today();
        var kpis = await new WorkService(db).DayAsync(User.UserId(), d, ct);
        var note = await db.WorkLogs.AsNoTracking().Where(l => l.EmployeeId == User.UserId() && l.Date == d && l.Note != null).OrderByDescending(l => l.UpdatedUtc).Select(l => l.Note).FirstOrDefaultAsync(ct);
        return Ok(new { date = d.ToString("yyyy-MM-dd"), kpis, note, roles = kpis.Select(k => k.Role).Distinct() });
    }

    public record DayIn(string? Date, Dictionary<string, decimal> Values, string? Note);

    [HttpPut("day")]
    public async Task<IActionResult> SaveDay(DayIn r, CancellationToken ct)
    {
        var d = D(r.Date) ?? WorkService.Today();
        if (d > WorkService.Today() || d < WorkService.Today().AddDays(-7)) return BadRequest(new { message = "Only the last 7 days can be filled." });
        var n = await new WorkService(db).SaveAsync(User.UserId(), d, r.Values ?? new(), r.Note, "form", User.UserId(), ct);
        return Ok(new { saved = n });
    }

    public record RateIn(Guid EmployeeId, Guid? JobRoleId, int Stars, string? Note);

    /// <summary>The supervisor's 1-5 rating of a person in a job role (one per person and role each month; the latest counts).</summary>
    [HttpPost("rate")]
    public async Task<IActionResult> Rate(RateIn r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!Office(me) || r.EmployeeId == me.Id) return Forbid();
        var today = WorkService.Today();
        var m0 = new DateOnly(today.Year, today.Month, 1);
        var row = await db.WorkLogs.FirstOrDefaultAsync(l => l.EmployeeId == r.EmployeeId && l.Key == "rating" && l.JobRoleId == r.JobRoleId && l.Date >= m0, ct);
        if (row is null) db.WorkLogs.Add(row = new WorkLog { EmployeeId = r.EmployeeId, Key = "rating", JobRoleId = r.JobRoleId, Date = today });
        row.Value = Math.Clamp(r.Stars, 1, 5); row.Note = r.Note?.Trim(); row.Source = "rating"; row.ById = me.Id; row.UpdatedUtc = DateTime.UtcNow;
        // v0.17.86: a helper's fleet-work rating is also his supervisor's monthly rating in the helper score (5 stars: 4-5 good, 3 OK, 1-2 poor)
        var who = await db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == r.EmployeeId, ct);
        if (r.JobRoleId is null && who?.FleetRole == FleetRole.Helper)
        {
            var month = today.ToString("yyyy-MM");
            var hr = await db.FleetHelperRatings.FirstOrDefaultAsync(x => x.HelperId == r.EmployeeId && x.Source == "Supervisor" && x.Month == month && x.DayId == null, ct);
            if (hr is null) db.FleetHelperRatings.Add(hr = new FleetHelperRating { HelperId = r.EmployeeId, Source = "Supervisor", Month = month });
            hr.RaterId = me.Id; hr.Rating = r.Stars >= 4 ? 3 : r.Stars == 3 ? 2 : 1; hr.UpdatedUtc = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
        PerfCache.Drop();   // v0.17.86: the new score shows straight away
        return Ok(new { saved = true });
    }

    /// <summary>v0.17.86: this month's ratings of a person (to show the stars).</summary>
    [HttpGet("rating/{id:guid}")]
    public async Task<IActionResult> Rating(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!Office(me)) return Forbid();
        var today = WorkService.Today(); var m0 = new DateOnly(today.Year, today.Month, 1);
        var rows = await db.WorkLogs.AsNoTracking().Where(l => l.EmployeeId == id && l.Key == "rating" && l.Date >= m0).OrderBy(l => l.UpdatedUtc).ToListAsync(ct);
        return Ok(new { ratings = rows.GroupBy(l => l.JobRoleId).Select(g => new { jobRoleId = g.Key, stars = (int)g.Last().Value, note = g.Last().Note }) });
    }

    /// <summary>My reminders and notes (made with Tarahum AI).</summary>
    [HttpGet("notes")]
    public async Task<IActionResult> Notes(CancellationToken ct) =>
        Ok(await db.WorkNotes.AsNoTracking().Where(n => n.EmployeeId == User.UserId() && !n.Done).OrderBy(n => n.RemindUtc ?? n.CreatedUtc).Take(100)
            .Select(n => new { n.Id, n.Text, n.RemindUtc, n.SentUtc, n.OnKind, n.OnId, n.OnName, n.CreatedUtc }).ToListAsync(ct));

    [HttpPost("notes/{id:guid}/done")]
    public async Task<IActionResult> NoteDone(Guid id, CancellationToken ct)
    {
        var n = await db.WorkNotes.FirstOrDefaultAsync(x => x.Id == id && x.EmployeeId == User.UserId(), ct);
        if (n is null) return NotFound();
        n.Done = true; n.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { done = true });
    }
}
