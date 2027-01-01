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
    bool Boss(Employee me) => NexusAccess.IsSystemAdmin(me) || me.Role is UserRole.Admin || me.IsSuperUser;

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
        var rr = NexusAccess.Of(await NexusAccess.LoadAsync(db, ct), me); var log = rr.Logistics; var bms = rr.Bms;
        var apps = new List<object>();
        if (log) apps.Add(new { key = "logistics", name = "Tarahum Logistics", nameAr = "تراحم اللوجستيات", url = "/logistics/", color = "#2563eb", note = "Fleet, donors, fuel, warehouse, performance" });
        if (bms != "none") apps.Add(new { key = "bms", name = "Tarahum BMS", nameAr = "نظام تراحم للمستفيدين", url = "/bms/", color = "#059669", note = $"Beneficiaries and distribution ({bms})" });
        apps.Add(new { key = "studio", name = "Tarahum Studio", nameAr = "تراحم ستوديو", url = (string?)null, color = "#7c3aed", note = "Coming soon" });
        // v0.18.0: Tarahum Nexus Settings (the "settings" right; the System Administrator has it) and its red alert
        var settings = rr.Perms?.Contains("settings") == true;
        object? health = null;
        if (settings)
        {
            var open = await db.SystemProblems.AsNoTracking().Where(p => p.ResolvedUtc == null).Select(p => p.Severity).ToListAsync(ct);
            health = new { open = open.Count, errors = open.Count(x => x == "Error") };
        }
        var logDev = me.Role is UserRole.Developer || me.IsSuperUser;
        var logAdmin = logDev || me.Role is UserRole.Admin;
        return Ok(new { name = me.FullName, admin = Boss(me) || rr.Full, apps, settings, health, rights = new { logistics = log, logDev, logAdmin, bms } });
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
            builtins = NexusAccess.Builtins.Select(b => new { key = b.Key, name = b.Name }),
            people = people.Select(e =>
            {
                m.People.TryGetValue(e.Id.ToString(), out var p);
                var r = NexusAccess.Of(m, e);
                return new
                {
                    id = e.Id, name = e.FullName, no = e.EmployeeNo, systemAdmin = NexusAccess.IsSystemAdmin(e), me = e.Id == me.Id,
                    auto = m.Groups.Where(g => g.Builtin is string b && NexusAccess.InBuiltin(b, e)).Select(g => g.Id),
                    own = p ?? new NexusAccess.Person(),
                    // Tarahum Logistics' own rights (kept in the employee record)
                    lg = new { role = e.Role.ToString(), super = e.IsSuperUser, fleetRole = e.FleetRole.ToString(), inspector = e.IsVehicleInspector, carForWork = e.IsDriver },
                    eff = r,
                };
            }),
            bmsRoles = NexusAccess.BmsRoles, sections = NexusAccess.Sections, perms = NexusAccess.Perms.Select(x => new { key = x.Key, name = x.Name, nameAr = x.NameAr }),
            logisticsRoles = Enum.GetNames<UserRole>(), fleetRoles = Enum.GetNames<FleetRole>(),
        });
    }

    public record LgIn(string? Role, bool? Super, string? FleetRole, bool? Inspector, bool? CarForWork);
    public record AccessIn(List<NexusAccess.Group> Groups, Dictionary<string, NexusAccess.Person> People, Dictionary<string, LgIn>? Logistics);
    [Authorize, HttpPut("access")]
    public async Task<IActionResult> SaveAccess([FromBody] AccessIn r, CancellationToken ct)
    {
        var me = await MeAsync(ct); if (me is null || !Boss(me)) return Forbid();
        string Bms(string? b) => b is not null && NexusAccess.BmsRoles.Contains(b) ? b : "none";
        List<string>? Secs(List<string>? x) => x?.Where(s => NexusAccess.Sections.Contains(s)).Distinct().ToList();
        var m = new NexusAccess.Model
        {
            Groups = (r.Groups ?? new()).Where(g => !string.IsNullOrWhiteSpace(g.Name)).Select(g => new NexusAccess.Group
            { Id = string.IsNullOrWhiteSpace(g.Id) ? Guid.NewGuid().ToString("N")[..8] : g.Id, Name = g.Name.Trim(), Builtin = NexusAccess.Builtins.Any(b => b.Key == g.Builtin) ? g.Builtin : null,
              Logistics = g.Logistics, Bms = Bms(g.Bms), Sections = Secs(g.Sections), Warehouse = g.Warehouse, Perms = (g.Perms ?? new()).Where(k => NexusAccess.Perms.Any(x => x.Key == k)).Distinct().ToList() }).ToList(),
            People = (r.People ?? new()).Where(x => Guid.TryParse(x.Key, out _)).ToDictionary(x => x.Key, x => new NexusAccess.Person
            { Groups = x.Value.Groups ?? new(), Logistics = x.Value.Logistics, Bms = x.Value.Bms is string b && NexusAccess.BmsRoles.Contains(b) ? b : null,
              Sections = Secs(x.Value.Sections), Warehouse = x.Value.Warehouse, Full = x.Value.Full,
              Perms = (x.Value.Perms ?? new()).Where(k => NexusAccess.Perms.Any(z => z.Key == k.Key)).ToDictionary(k => k.Key, k => k.Value) }),
        };
        // the person saving can never take full access away from himself
        if (m.People.TryGetValue(me.Id.ToString(), out var mine) && mine.Full == false && NexusAccess.Of(await NexusAccess.LoadAsync(db, ct), me).Full) mine.Full = null;
        NexusAccess.EnsureBuiltins(m);
        await NexusAccess.SaveAsync(db, m, ct);
        // Tarahum Logistics' own rights in the employee records
        var changed = 0;
        foreach (var (id, x) in r.Logistics ?? new())
        {
            if (!Guid.TryParse(id, out var g) || g == me.Id) continue;               // not his own role (cannot lock himself out)
            var e = await db.Employees.FirstOrDefaultAsync(z => z.Id == g, ct); if (e is null) continue;
            if (x.Role is string rl && Enum.TryParse<UserRole>(rl, out var ur) && e.Role != ur) { e.Role = ur; changed++; }
            if (x.Super is bool su && e.IsSuperUser != su) { e.IsSuperUser = su; changed++; }
            if (x.FleetRole is string fr && Enum.TryParse<FleetRole>(fr, out var f) && e.FleetRole != f) { e.FleetRole = f; changed++; }
            if (x.Inspector is bool ins && e.IsVehicleInspector != ins) { e.IsVehicleInspector = ins; changed++; }
            if (x.CarForWork is bool cw && e.IsDriver != cw) { e.IsDriver = cw; changed++; }
        }
        await db.SaveChangesAsync(ct); NexusGateway.Forget();
        PerfCache.Drop();
        audit.Log(me.Id, "NexusAccess", "Nexus", null, $"Access rights saved: {m.Groups.Count} groups, {m.People.Count} people with own settings, {changed} Logistics changes");
        return Ok(new { ok = true, changed });
    }
}
