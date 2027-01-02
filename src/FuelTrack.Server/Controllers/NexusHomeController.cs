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
public class NexusHomeController(AppDbContext db, AuditService audit, Microsoft.AspNetCore.Identity.IPasswordHasher<Employee> hasher) : ControllerBase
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
        var logDev = (me.Role is UserRole.Developer || me.IsSuperUser) && log;
        var logAdmin = logDev || me.Role is UserRole.Admin;
        var logOffice = logAdmin || me.Role is UserRole.Manager or UserRole.Finance or UserRole.Procurement or UserRole.ProcurementManager;
        var appraise = log && (await db.Employees.AnyAsync(x => x.ManagerId == me.Id && x.IsActive, ct) || me.IsSuperUser || me.Role is UserRole.Admin or UserRole.Developer or UserRole.Finance or UserRole.Procurement or UserRole.ProcurementManager or UserRole.Manager);   // v0.20.0
        return Ok(new { name = me.FullName, admin = Boss(me) || rr.Full, appraise, apps, settings, health, rights = new { logistics = log, logDev, logAdmin = logAdmin && log, logOffice = logOffice && log, bms } });
    }

    // ------------------------------------------------------------------ v0.19.0 (asked by Faraz Moula, 1 Jan 2027): one staff list
    // Everyone signs in to Tarahum Nexus only. People who had only a BMS account get a Nexus account (their BMS user name as the
    // employee number, a first password they change at the first sign-in) linked to the same BMS account, so their history stays.
    public record BmsUser(int Id, string Username, string Name, string Role, bool Active, string? Nexus_id, List<string> Sections);
    record BmsUsers(List<BmsUser> Users);
    static readonly System.Text.Json.JsonSerializerOptions Jso = new() { PropertyNameCaseInsensitive = true };

    async Task<(List<BmsUser>? Users, string? Error)> BmsUsersAsync(CancellationToken ct)
    {
        var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Get, "/api/nexus/users", null, ct);
        if (code != 200) return (null, code == 0 ? "Tarahum BMS could not be reached: " + body : NexusGateway.BmsMessage(body));
        return (System.Text.Json.JsonSerializer.Deserialize<BmsUsers>(body, Jso)?.Users ?? new(), null);
    }

    [Authorize, HttpGet("bms-staff")]
    public async Task<IActionResult> BmsStaff(CancellationToken ct)
    {
        var me = await MeAsync(ct); if (me is null || !Boss(me)) return Forbid();
        var (users, err) = await BmsUsersAsync(ct); if (users is null) return StatusCode(502, new { message = err });
        // v0.20.2: every BMS account is linked to the person's real staff record by itself (one login per person)
        var auto = await AccountLinker.LinkAllAsync(db, hasher, users, ct);
        if (auto.Linked.Count > 0) { audit.Log(me.Id, "NexusAccountsLinked", nameof(Employee), null, string.Join("; ", auto.Linked.Select(x => $"{x.BmsUser}→{x.EmployeeNo}"))); await db.SaveChangesAsync(ct); (users, _) = await BmsUsersAsync(ct); users ??= new(); }
        var people = await db.Employees.AsNoTracking().Where(e => e.IsActive).Select(e => new { e.Id, e.FullName, e.EmployeeNo }).ToListAsync(ct);
        var rows = users.Where(u => u.Active && u.Username != "superuser").Select(u =>
        {
            var linked = u.Nexus_id is string n ? people.FirstOrDefault(p => p.Id.ToString("N") == n) : null;
            var same = people.Where(p => string.Equals(p.FullName.Trim(), u.Name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            return new
            {
                id = u.Id, username = u.Username, name = u.Name, role = u.Role, sections = u.Sections,
                status = linked is not null ? "linked" : same.Count == 1 ? "same" : "none",
                person = linked is not null ? new { name = linked.FullName, no = linked.EmployeeNo } : same.Count == 1 ? new { name = same[0].FullName, no = same[0].EmployeeNo } : null,
            };
        }).OrderBy(x => x.status == "linked").ThenBy(x => x.name).ToList();
        return Ok(new { rows, auto });
    }

    public record MakeIn(List<int> Ids);
    [Authorize, HttpPost("bms-staff/make")]
    public async Task<IActionResult> MakeBmsStaff(MakeIn r, CancellationToken ct)
    {
        var me = await MeAsync(ct); if (me is null || !Boss(me)) return Forbid();
        var (users, err) = await BmsUsersAsync(ct); if (users is null) return StatusCode(502, new { message = err });
        var m = await NexusAccess.LoadAsync(db, ct);
        var all = await db.Employees.ToListAsync(ct);
        var done = new List<object>();
        foreach (var u in users.Where(x => r.Ids.Contains(x.Id) && x.Active && x.Username != "superuser"))
        {
            if (u.Nexus_id is string n && all.Any(p => p.IsActive && p.Id.ToString("N") == n)) continue;   // already linked
            var same = all.Where(p => p.IsActive && string.Equals(p.FullName.Trim(), u.Name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            Employee e; string? pw = null;
            if (same.Count == 1)
            {
                e = same[0];
                // the same person already in Nexus: he keeps his Nexus rights and also opens BMS as before
                if (NexusAccess.Of(m, e).Bms == "none")
                {
                    if (!m.People.TryGetValue(e.Id.ToString(), out var p)) m.People[e.Id.ToString()] = p = new NexusAccess.Person();
                    p.Bms = u.Role; if (u.Sections.Count < 3) p.Sections = u.Sections;
                }
            }
            else
            {
                var baseNo = new string(u.Username.Trim().Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
                if (baseNo.Length == 0) baseNo = "bms" + u.Id;
                var no = baseNo; var i = 2;
                while (all.Any(p => string.Equals(p.EmployeeNo, no, StringComparison.OrdinalIgnoreCase))) no = baseNo + i++;
                e = new Employee { EmployeeNo = no, FullName = u.Name.Trim(), Role = UserRole.Employee, IsActive = true, MustChangePassword = true, Department = "In-Kind Donation" };
                pw = AdminController.FirstPassword(u.Name);
                e.PasswordHash = hasher.HashPassword(e, pw);
                db.Employees.Add(e); all.Add(e);
                await db.SaveChangesAsync(ct);
                // a BMS-only person opens BMS with the same role and sections as before, not Logistics
                m.People[e.Id.ToString()] = new NexusAccess.Person { Logistics = false, Bms = u.Role, Sections = u.Sections.Count == 3 ? null : u.Sections };
            }
            var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/users/link", new { user_id = u.Id, nexus_id = e.Id.ToString("N") }, ct);
            done.Add(new { name = e.FullName, no = e.EmployeeNo, firstPassword = pw, linked = code == 200, bms = code == 200 ? null : NexusGateway.BmsMessage(body) });
        }
        await NexusAccess.SaveAsync(db, m, ct);
        NexusGateway.Forget();
        audit.Log(me.Id, "NexusBmsStaffMade", nameof(Employee), null, $"{done.Count} BMS staff given Nexus accounts or linked");
        await db.SaveChangesAsync(ct);
        return Ok(new { done });
    }

    // v0.20.0 (asked by Faraz Moula, 1 Jan 2027): the top performers of the month in every section of both apps, with their
    // positions - shown to everyone as a pop-up on the Tarahum Nexus home (the last finished month; the running one if none yet).
    [Authorize, HttpGet("top-month")]
    public async Task<IActionResult> TopMonth([FromQuery] string? month, CancellationToken ct)
    {
        var now = WorkService.Today(); var cur = now.ToString("yyyy-MM");
        var months = await db.PerformanceMonths.AsNoTracking().Where(m => m.Score != null).Select(m => m.Month).Distinct().OrderByDescending(m => m).Take(24).ToListAsync(ct);
        var pick = month is { Length: 7 } && months.Contains(month) ? month : months.FirstOrDefault(m => string.CompareOrdinal(m, cur) < 0) ?? months.FirstOrDefault();
        if (pick is null) return Ok(new { month = (string?)null, sections = Array.Empty<object>() });
        var rows = await (from m in db.PerformanceMonths.AsNoTracking()
                          join e in db.Employees.AsNoTracking() on m.EmployeeId equals e.Id
                          where m.Month == pick && m.Score != null && e.IsActive
                          select new { e, m.Role, m.Score }).ToListAsync(ct);
        // v0.21.8 (asked 2 Jan 2027): the Developer / System Administrator logins are not listed, and the manager is FARAZ MOULA BUX only
        // (his Developer login "Faraz Moula" was saved as a manager too, so he showed twice)
        var hasMgr = rows.Any(r => string.Equals((r.e.FullName ?? "").Trim(), PerformanceController.ManagerName, StringComparison.OrdinalIgnoreCase));
        var rows2 = rows.Where(r => !PerformanceController.IsSystemLogin(r.e))
            .Where(r => !hasMgr || !(r.Role ?? "").StartsWith("Manager") || string.Equals((r.e.FullName ?? "").Trim(), PerformanceController.ManagerName, StringComparison.OrdinalIgnoreCase))
            .Select(r => new { r.e.Id, r.e.FullName, r.e.JobTitle, r.Role, r.Score }).ToList();
        static string Sec(string role)
        {
            var r = (role ?? "").Split('·')[0].Trim();
            return r switch { "Driver" => "Drivers", "Helper" => "Helpers", "Supervisor" => "Supervisors", "Manager" => "Managers", "Staff" => "Office staff", "" => "Other", _ => r };
        }
        var sections = rows2.GroupBy(r => Sec(r.Role)).Select(g => new
        {
            name = g.Key, people = g.Count(),
            top = g.OrderByDescending(x => x.Score).ThenBy(x => x.FullName).Take(3).Select((x, i) => new { pos = i + 1, name = x.FullName, x.JobTitle, x.Score, me = x.Id == User.UserId() }),
        }).OrderByDescending(g => g.people).ThenBy(g => g.name).ToList();
        return Ok(new { month = pick, running = pick == cur, months = months.Take(12), sections });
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

    /// <summary>v0.21.9 (agreed 2 Jan 2027): one status line for each Settings tile (numbers only, nothing private).</summary>
    [Authorize, HttpGet("settings-status")]
    public async Task<IActionResult> SettingsStatus(CancellationToken ct)
    {
        var st = new Dictionary<string, string>();
        async Task<string?> Set(string k) => (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == k, ct))?.Value;
        static string Ago(DateTime u) { var m = (DateTime.UtcNow - u).TotalMinutes; return m < 2 ? "just now" : m < 90 ? $"{(int)m} min ago" : m < 48 * 60 ? $"{(int)(m / 60)} h ago" : $"{(int)(m / 1440)} days ago"; }
        try
        {
            var open = await db.SystemProblems.AsNoTracking().CountAsync(x => x.ResolvedUtc == null, ct);
            st["problems"] = open == 0 ? "ok|No open problems" : $"warn|{open} open problem(s)";
            st["lg-employees"] = $"|{await db.Employees.AsNoTracking().CountAsync(e => e.IsActive, ct)} active staff";
            st["lg-cars"] = $"|{await db.Vehicles.AsNoTracking().CountAsync(ct)} cars · {await db.FleetVehicles.AsNoTracking().CountAsync(ct)} fleet vehicles";
            var ver = await db.AgreementVersions.AsNoTracking().OrderByDescending(v => v.VersionNo).Select(v => (int?)v.VersionNo).FirstOrDefaultAsync(ct);
            st["lg-agreements"] = ver is null ? "warn|No agreement yet" : $"|Version {ver} · {await db.AgreementSignatures.AsNoTracking().CountAsync(ct)} signatures";
            st["lg-cards"] = $"|{await db.FuelCards.AsNoTracking().CountAsync(c => c.IsActive, ct)} active fuel cards";
            var pm = await db.FuelPrices.AsNoTracking().OrderByDescending(x => x.Month).Select(x => (DateOnly?)x.Month).FirstOrDefaultAsync(ct);
            var thisMonth = new DateOnly(DateTime.UtcNow.AddHours(4).Year, DateTime.UtcNow.AddHours(4).Month, 1);
            st["lg-prices"] = pm is null ? "warn|No prices yet" : pm >= thisMonth ? $"ok|{pm:MMMM yyyy} · up to date" : $"warn|Last: {pm:MMMM yyyy}";
            st["lg-places"] = $"|{await db.Places.AsNoTracking().CountAsync(p => p.IsActive, ct)} places";
            st["jobroles"] = $"|{await db.JobRoles.AsNoTracking().CountAsync(r => r.IsActive, ct)} job roles";
            var fok = await Set(FalconSync.KeyLastOk);
            st["falcon"] = DateTime.TryParse(fok, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var fu)
                ? ((DateTime.UtcNow - fu).TotalHours < 3 ? $"ok|● Connected · synced {Ago(fu)}" : $"warn|Last sync {Ago(fu)}") : "|Not connected";
            var bk = await Set(BackupService.KeyLastUtc);
            st["backup"] = DateTime.TryParse(bk, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var bu)
                ? ((DateTime.UtcNow - bu).TotalHours < 30 ? $"ok|Last backup {Ago(bu)}" : $"warn|Last backup {Ago(bu)}") : "warn|No backup yet";
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        return Ok(st);
    }

    /// <summary>v0.21.9: Access rights → History - who changed whose rights, when, and what.</summary>
    [Authorize, HttpGet("access/history")]
    public async Task<IActionResult> AccessHistory(CancellationToken ct)
    {
        var me = await MeAsync(ct); if (me is null || !Boss(me)) return Forbid();
        var rows = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "AccessChange" || a.Action == "NexusAccess").OrderByDescending(a => a.Id).Take(400).ToListAsync(ct);
        var ids = rows.Select(a => a.ActorId).Concat(rows.Select(a => Guid.TryParse(a.EntityId, out var g) ? g : (Guid?)null)).Where(g => g != null).Select(g => g!.Value).Distinct().ToList();
        var names = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        string? N(Guid? g) => g is Guid x && names.TryGetValue(x, out var n) ? n : null;
        return Ok(new { rows = rows.Where(a => a.Action == "AccessChange" || !rows.Any(b => b.Action == "AccessChange" && Math.Abs((b.Utc - a.Utc).TotalSeconds) < 5)).Select(a => new
        {
            utc = DateTime.SpecifyKind(a.Utc, DateTimeKind.Utc), by = N(a.ActorId),
            person = a.Action == "AccessChange" ? (N(Guid.TryParse(a.EntityId, out var g) ? g : null) ?? (string.IsNullOrEmpty(a.EntityId) ? "Groups" : null)) : "—",
            what = a.Details,
        }) });
    }

    public record LgIn(string? Role, bool? Super, string? FleetRole, bool? Inspector, bool? CarForWork);
    public record ChangeIn(string? Id, string? What);
    public record AccessIn(List<NexusAccess.Group> Groups, Dictionary<string, NexusAccess.Person> People, Dictionary<string, LgIn>? Logistics, List<ChangeIn>? Changes = null);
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
        // v0.21.9 (asked 2 Jan 2027): what changed for each person is kept - Access rights → History
        foreach (var c in (r.Changes ?? new()).Take(300))
            if (!string.IsNullOrWhiteSpace(c.What)) audit.Log(me.Id, "AccessChange", "Employee", Guid.TryParse(c.Id, out var pid) ? pid : null, c.What.Trim()[..Math.Min(c.What.Trim().Length, 600)]);
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true, changed });
    }
}
