// v0.17.88 (agreed with Faraz Moula, 31 Dec 2026): Tarahum Nexus - the sign-in cookie for the apps behind Nexus, the apps each
// person may open, and the access rights of Logistics and BMS (per person and per group, with a developer view of every option).
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Route("api/nexus-home")]
public class NexusHomeController(AppDbContext db, AuditService audit) : ControllerBase
{
    async Task<Employee?> MeAsync(CancellationToken ct) => User.Identity?.IsAuthenticated == true ? await db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == User.UserId(), ct) : null;
    bool Boss(Employee me) => me.IsSuperUser || me.Role is UserRole.Admin or UserRole.Developer;

    /// <summary>After signing in to Nexus: a cookie so /bms opens without a second sign-in (7 days, or 12 hours).</summary>
    [Authorize, HttpPost("session")]
    public async Task<IActionResult> Session([FromQuery] bool remember, CancellationToken ct)
    {
        var me = await MeAsync(ct); if (me is null) return Unauthorized();
        var secret = await NexusAccess.SecretAsync(db, NexusAccess.CookieKeySetting, ct);
        var until = DateTime.UtcNow.Add(remember ? TimeSpan.FromDays(7) : TimeSpan.FromHours(12));
        Response.Cookies.Append(NexusAccess.Cookie, NexusAccess.MakeCookie(secret, me.Id, until), new CookieOptions { HttpOnly = true, Secure = Request.IsHttps || Request.Headers["X-Forwarded-Proto"] == "https", SameSite = SameSiteMode.Lax, Path = "/", Expires = remember ? until : null });
        return Ok(new { ok = true });
    }

    [HttpDelete("session")]
    public IActionResult EndSession() { Response.Cookies.Delete(NexusAccess.Cookie, new CookieOptions { Path = "/" }); return Ok(new { ok = true }); }

    /// <summary>The apps I may open.</summary>
    [Authorize, HttpGet("apps")]
    public async Task<IActionResult> Apps(CancellationToken ct)
    {
        var me = await MeAsync(ct); if (me is null) return Unauthorized();
        var (log, bms) = NexusAccess.Of(await NexusAccess.LoadAsync(db, ct), me);
        var apps = new List<object>();
        if (log) apps.Add(new { key = "logistics", name = "Tarahum Logistics", nameAr = "تراحم اللوجستيات", url = "/logistics/", color = "#2563eb", note = "Fleet, donors, fuel, warehouse, performance" });
        if (bms != "none") apps.Add(new { key = "bms", name = "Tarahum BMS", nameAr = "نظام تراحم للمستفيدين", url = "/bms/", color = "#059669", note = $"Beneficiaries and distribution ({bms})" });
        apps.Add(new { key = "studio", name = "Tarahum Studio", nameAr = "تراحم ستوديو", url = (string?)null, color = "#7c3aed", note = "Coming soon" });
        return Ok(new { name = me.FullName, admin = Boss(me), apps });
    }

    // ------------------------------------------------------------------ access rights (super users and admins)
    [Authorize, HttpGet("access")]
    public async Task<IActionResult> Access(CancellationToken ct)
    {
        var me = await MeAsync(ct); if (me is null || !Boss(me)) return Forbid();
        var m = await NexusAccess.LoadAsync(db, ct);
        var people = await db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).ToListAsync(ct);
        return Ok(new
        {
            groups = m.Groups,
            people = people.Select(e =>
            {
                m.People.TryGetValue(e.Id.ToString(), out var p);
                var (log, bms) = NexusAccess.Of(m, e);
                return new { id = e.Id, name = e.FullName, no = e.EmployeeNo, role = e.Role.ToString(), fleetRole = e.FleetRole.ToString(), super = e.IsSuperUser || e.Role == UserRole.Developer,
                    groups = p?.Groups ?? new(), logistics = p?.Logistics, bms = p?.Bms, effLogistics = log, effBms = bms };
            }),
            bmsRoles = NexusAccess.BmsRoles,
        });
    }

    public record AccessIn(List<NexusAccess.Group> Groups, Dictionary<string, NexusAccess.Person> People);
    [Authorize, HttpPut("access")]
    public async Task<IActionResult> SaveAccess([FromBody] AccessIn r, CancellationToken ct)
    {
        var me = await MeAsync(ct); if (me is null || !Boss(me)) return Forbid();
        var m = new NexusAccess.Model
        {
            Groups = (r.Groups ?? new()).Where(g => !string.IsNullOrWhiteSpace(g.Name)).Select(g => new NexusAccess.Group { Id = string.IsNullOrWhiteSpace(g.Id) ? Guid.NewGuid().ToString("N")[..8] : g.Id, Name = g.Name.Trim(), Logistics = g.Logistics, Bms = NexusAccess.BmsRoles.Contains(g.Bms) ? g.Bms : "none" }).ToList(),
            People = (r.People ?? new()).Where(x => Guid.TryParse(x.Key, out _)).ToDictionary(x => x.Key, x => new NexusAccess.Person
                { Groups = x.Value.Groups ?? new(), Logistics = x.Value.Logistics, Bms = x.Value.Bms is string b && NexusAccess.BmsRoles.Contains(b) ? b : null }),
        };
        await NexusAccess.SaveAsync(db, m, ct);
        audit.Log(me.Id, "NexusAccess", "Nexus", null, $"Access rights saved: {m.Groups.Count} groups, {m.People.Count} people with own settings");
        return Ok(new { ok = true });
    }
}
