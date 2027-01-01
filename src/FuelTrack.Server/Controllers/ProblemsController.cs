// v0.15 (agreed with Faraz Moula, 24 Dec 2026): the Problems page - what failed, so it is fixed the same day.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Route("api/problems")]
[Authorize]
public class ProblemsController(AppDbContext db, ProblemLog problems) : ControllerBase
{
    public record ClientProblem(string Key, string Title, string? Detail);

    [HttpGet]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> List([FromQuery] bool all = false, CancellationToken ct = default)
    {
        var q = db.SystemProblems.AsNoTracking();
        if (!all) q = q.Where(p => p.ResolvedUtc == null);
        else q = q.Where(p => p.ResolvedUtc == null || p.ResolvedUtc > DateTime.UtcNow.AddDays(-30));
        var rows = await q.OrderBy(p => p.ResolvedUtc != null).ThenByDescending(p => p.Severity == "Error").ThenByDescending(p => p.LastUtc).Take(500).ToListAsync(ct);
        return Ok(rows.Select(p => new { p.Id, p.Key, p.Area, p.Severity, p.Title, p.Detail, p.Link, p.FirstUtc, p.LastUtc, p.Count, p.ResolvedUtc, p.AutoResolved }));
    }

    /// <summary>For the banner in the portal and the app (admins only; others get zero).</summary>
    /// <summary>v0.17.29: the slowest screens since the service started.</summary>
    [HttpGet("speed")]
    [Authorize(Policy = Policies.AdminOnly)]
    public IActionResult Speed() => Ok(SpeedStats.Top());

    /// <summary>v0.18.0: Tarahum Nexus Settings - run the hourly check (both apps) now.</summary>
    [HttpPost("check-now")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> CheckNow(CancellationToken ct)
    {
        if (HealthMonitor.Current is null) return StatusCode(503, new { message = "The health check is starting - try again in a minute." });
        await HealthMonitor.Current.CheckNowAsync(ct);
        return Ok(new { ok = true });
    }

    [HttpGet("summary")]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        if (User.Role() is not (FuelTrack.Core.Domain.UserRole.Admin or FuelTrack.Core.Domain.UserRole.Developer)) return Ok(new { open = 0, errors = 0 });
        var open = await db.SystemProblems.AsNoTracking().Where(p => p.ResolvedUtc == null).GroupBy(p => p.Severity).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        return Ok(new { open = open.Sum(x => x.N), errors = open.Where(x => x.Key == "Error").Sum(x => x.N) });
    }

    [HttpPost("{id:guid}/resolve")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Resolve(Guid id, CancellationToken ct)
    {
        var p = await db.SystemProblems.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        p.ResolvedUtc = DateTime.UtcNow; p.ResolvedById = User.UserId(); p.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    [HttpPost("resolve-all")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> ResolveAll(CancellationToken ct)
    {
        var me = User.UserId();
        foreach (var p in await db.SystemProblems.Where(x => x.ResolvedUtc == null).ToListAsync(ct)) { p.ResolvedUtc = DateTime.UtcNow; p.ResolvedById = me; }
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    /// <summary>The phone app reports its own problems (e.g. photos that fail to upload again and again).</summary>
    [HttpPost("client")]
    public async Task<IActionResult> Client([FromBody] ClientProblem r)
    {
        var me = await db.Employees.AsNoTracking().Where(e => e.Id == User.UserId()).Select(e => e.FullName).FirstOrDefaultAsync();
        var key = $"app:{User.UserId():N}:{(r.Key ?? "x")[..Math.Min(60, (r.Key ?? "x").Length)]}";
        await problems.ReportAsync(key, "App", $"{me}: {r.Title}", r.Detail, "#/employees");
        return Ok(new { ok = true });
    }
}
