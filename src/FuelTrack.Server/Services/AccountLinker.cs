// v0.20.2 (asked by Faraz Moula, 1 Jan 2027): one sign-in per person for all apps. Each BMS account is linked by itself to the
// person's real staff record (the HR record with the TCF employee number) when the names match - also when the BMS name is a
// shorter form ("Abdul Jalil" = "ABDUL JALIL WALI MUHAMMAD"). The person gets the BMS role and sections of that BMS account
// (never more), and an extra Nexus account that was made earlier from the BMS user name is switched off, so nobody has two
// logins. Nothing is guessed: a BMS account that matches no one, or more than one person, is listed for the super user.
// (c) 2027 Faraz Moula. All rights reserved.
using FuelTrack.Core.Domain;
using FuelTrack.Server.Controllers;
using FuelTrack.Server.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public static class AccountLinker
{
    public record Change(string BmsUser, string BmsName, string Person, string EmployeeNo, string? Removed, string? FirstPassword, string Role);
    public record Outcome(List<Change> Linked, List<string> NoMatch, List<string> SeveralMatches);

    static readonly string[] Skip = { "al", "bin", "bint", "ibn", "abu", "el" };
    public static HashSet<string> Tokens(string? n) => (n ?? "").ToLowerInvariant()
        .Split(new[] { ' ', '.', '-', '_', ',' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(t => new string(t.Where(char.IsLetter).ToArray())).Where(t => t.Length > 1 && !Skip.Contains(t))
        .Select(t => t.Replace("mohammed", "muhammad").Replace("mohammad", "muhammad").Replace("mohamed", "muhammad").Replace("mohamad", "muhammad").Replace("majeed", "majid").Replace("abdulla", "abdullah"))
        .ToHashSet();
    static bool Real(Employee e) => e.IsActive && e.EmployeeNo.StartsWith("TCF", StringComparison.OrdinalIgnoreCase);

    public static async Task<Outcome> LinkAllAsync(AppDbContext db, IPasswordHasher<Employee> hasher, List<NexusHomeController.BmsUser> users, CancellationToken ct)
    {
        var emps = await db.Employees.ToListAsync(ct);
        var m = await NexusAccess.LoadAsync(db, ct);
        var outp = new Outcome(new(), new(), new());
        var rank = (string r) => Array.IndexOf(NexusAccess.BmsRoles, r);
        // the best BMS account for each real person (a person with two BMS accounts keeps the higher role)
        var plan = new Dictionary<Guid, (NexusHomeController.BmsUser U, Employee R)>();
        foreach (var u in users.Where(x => x.Active && x.Username != "superuser"))
        {
            var linked = u.Nexus_id is string n ? emps.FirstOrDefault(e => e.Id.ToString("N") == n) : null;
            if (linked is not null && (Real(linked) || NexusAccess.IsSystemAdmin(linked))) continue;   // already on the right person
            var ut = Tokens(u.Name);
            if (ut.Count == 0) { outp.NoMatch.Add($"{u.Name} ({u.Username})"); continue; }
            var cands = emps.Where(e => Real(e) && ut.IsSubsetOf(Tokens(e.FullName))).ToList();
            if (cands.Count == 0) { if (linked is null) outp.NoMatch.Add($"{u.Name} ({u.Username})"); continue; }
            if (cands.Count > 1)   // the exact same name wins, then the one whose name starts the same way
            {
                var exact = cands.Where(e => Tokens(e.FullName).SetEquals(ut)).ToList();
                var first = (u.Name ?? "").Trim().Split(' ').FirstOrDefault()?.ToLowerInvariant() ?? "";
                var starts = cands.Where(e => Tokens(e.FullName.Split(' ').FirstOrDefault()).SetEquals(Tokens(first))).ToList();
                if (exact.Count == 1) cands = exact; else if (starts.Count == 1) cands = starts;
            }
            if (cands.Count > 1) { outp.SeveralMatches.Add($"{u.Name} ({u.Username}): " + string.Join(", ", cands.Select(c => $"{c.FullName} {c.EmployeeNo}"))); continue; }
            var r = cands[0];
            if (!plan.TryGetValue(r.Id, out var cur) || rank(u.Role) > rank(cur.U.Role)) plan[r.Id] = (u, r);
        }
        foreach (var (u, r) in plan.Values)
        {
            var (code, _) = await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/users/link", new { user_id = u.Id, nexus_id = r.Id.ToString("N") }, ct);
            if (code != 200) continue;
            // the BMS role and sections of that BMS account - no more than it had
            if (!m.People.TryGetValue(r.Id.ToString(), out var p)) m.People[r.Id.ToString()] = p = new NexusAccess.Person();
            if (rank(NexusAccess.Of(m, r).Bms) < rank(u.Role)) p.Bms = u.Role;
            if (u.Sections.Count < 3) p.Sections = u.Sections;
            // the extra Nexus account made from the BMS user name is switched off (one login per person)
            string? removed = null;
            var old = u.Nexus_id is string n ? emps.FirstOrDefault(e => e.Id.ToString("N") == n) : null;
            if (old is not null && old.Id != r.Id && !Real(old) && !NexusAccess.IsSystemAdmin(old))
            {
                old.IsActive = false; removed = old.EmployeeNo;
                if (old.IsSuperUser && !r.IsSuperUser) { r.IsSuperUser = true; }   // the owner keeps his full access on his one account
                m.People.Remove(old.Id.ToString());
            }
            // a person who never set his own password gets the first password TCF@ + first name (changed at first sign-in)
            string? pw = null;
            if (r.MustChangePassword)
            {
                pw = AdminController.FirstPassword(r.FullName);
                r.PasswordHash = hasher.HashPassword(r, pw); r.FailedLogins = 0; r.LockedUntilUtc = null;
            }
            outp.Linked.Add(new(u.Username, u.Name, r.FullName, r.EmployeeNo, removed, pw, u.Role));
        }
        await db.SaveChangesAsync(ct);
        if (plan.Count > 0) { await NexusAccess.SaveAsync(db, m, ct); NexusGateway.Forget(); }
        return outp;
    }
}
