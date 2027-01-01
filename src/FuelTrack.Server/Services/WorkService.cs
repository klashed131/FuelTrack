// v0.17.32 (agreed with Faraz Moula, 28 Dec 2026): job roles beyond the fleet and their KPIs.
//   Roles (Settings > Job roles) list their duties as KPIs:
//     count  - a number each working day against a daily target (beneficiaries served, eligibility checks, calls taken)
//     check  - done or not each working day (clothes received from the warehouse, area ready for the next day)
//     rating - the supervisor's 1-5 rating in the period
//     auto   - counted by the system (donors added to the schedule, items received at the warehouse)
//   What was done is in the work log: written by Tarahum AI when the person tells it, by the quick daily form, or counted.
//   Working days are Monday to Friday (as the to-do list); days on leave (someone acting for the person) are not counted.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Rules;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class WorkService(AppDbContext db)
{
    public record Kpi(string Key, string Label, string? LabelAr, string Kind, decimal Target, int Weight, string? Hint = null);
    public record RolePart(string Key, string Label, int Weight, int? Points, string Meaning);
    public record RoleScore(Guid RoleId, string Role, int SharePct, int Days, int? Score, List<RolePart> Parts, List<(string Label, string Value, string? Note, int? Points)> Indicators);
    public record DayKpi(string Key, string Label, string? LabelAr, string Kind, decimal Target, decimal? Value, string? Source, string? Hint, Guid RoleId, string Role);

    static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
    public static List<Kpi> KpisOf(JobRole r) { try { return JsonSerializer.Deserialize<List<Kpi>>(r.KpisJson, J) ?? new(); } catch { return new(); } }
    public static string Json(List<Kpi> k) => JsonSerializer.Serialize(k, J);
    public static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));

    /// <summary>The roles Tarahum starts with (only added once; the admin changes them in Settings).</summary>
    public async Task SeedAsync(CancellationToken ct = default)
    {
        const string key = "Work.Seed.v1";
        if (await db.AppSettings.AnyAsync(x => x.Key == key, ct)) return;
        if (!await db.JobRoles.AnyAsync(ct))
        {
            JobRole R(int o, string n, string ar, string d, params Kpi[] k) => new() { SortOrder = o, Name = n, NameAr = ar, Description = d, KpisJson = Json(k.ToList()) };
            var rate = new Kpi("rating", "Supervisor rating", "تقييم المشرف", "rating", 5, 25, "The supervisor's 1-5 rating each month");
            db.JobRoles.AddRange(
                R(1, "Clothes display", "قسم الملابس", "Receive clothes from the warehouse, check, sort and arrange them in the display area, serve beneficiaries who come by token (eligibility checked in BMS), register what they took in BMS, then refill and arrange the area for the next day.",
                    new Kpi("received", "Clothes received from the warehouse the same day", "استلام الملابس من المستودع في نفس اليوم", "check", 1, 20),
                    new Kpi("beneficiaries", "Beneficiaries served (registered in BMS)", "المستفيدون الذين تمت خدمتهم (مسجلون في BMS)", "count", 15, 30, "From the BMS register of the day"),
                    new Kpi("area_ready", "Area refilled and ready for the next day", "تعبئة القسم وتجهيزه لليوم التالي", "check", 1, 25), rate),
                R(2, "Furniture display", "قسم الأثاث", "Receive furniture from the warehouse, check and arrange it in the display area, serve eligible beneficiaries (checked in BMS), register what they took in BMS, then arrange the area for the next day.",
                    new Kpi("received", "Furniture received from the warehouse the same day", "استلام الأثاث من المستودع في نفس اليوم", "check", 1, 20),
                    new Kpi("beneficiaries", "Beneficiaries served (registered in BMS)", "المستفيدون الذين تمت خدمتهم (مسجلون في BMS)", "count", 10, 30, "From the BMS register of the day"),
                    new Kpi("area_ready", "Area arranged and ready for the next day", "ترتيب القسم وتجهيزه لليوم التالي", "check", 1, 25), rate),
                R(3, "Reception eligibility check", "التحقق من الأهلية في الاستقبال", "At reception, before the token is given: check each beneficiary's eligibility in BMS, then go back to the section's daily tasks.",
                    new Kpi("eligibility_checks", "Beneficiaries checked in BMS at reception", "المستفيدون الذين تم التحقق منهم في BMS", "count", 20, 70), rate with { Weight = 30 }),
                R(4, "Assisting staff", "موظف مساند", "Helps the section he is given each day (clothes, furniture or another). The section's own KPIs count on those days.",
                    new Kpi("helped", "Helped the section given today", "ساعد القسم المكلف به اليوم", "check", 1, 40), rate with { Weight = 60, Hint = "Rating from the section he helped" }),
                R(5, "Donor calls and scheduling", "اتصالات المتبرعين والجدولة", "Answers donor calls and messages, accepts or declines them, and schedules accepted donors for the team.",
                    new Kpi("calls", "Donor calls and messages attended (accepted + rejected)", "اتصالات ورسائل المتبرعين (مقبولة + مرفوضة)", "auto", 10, 50, "Accepted + rejected; donors he adds count as accepted"),
                    new Kpi("calls_accepted", "Accepted", "مقبولة", "count", 0, 0), new Kpi("calls_rejected", "Rejected", "مرفوضة", "count", 0, 0),
                    new Kpi("donors_added", "Donors added to the schedule", "المتبرعون المضافون إلى الجدول", "auto", 6, 30), rate with { Weight = 20 }));
        }
        db.AppSettings.Add(new AppSetting { Key = key, Value = DateTime.UtcNow.ToString("o") });
        await db.SaveChangesAsync(ct);
        await SeedWarehouseAsync(ct);
    }

    /// <summary>v0.17.85 (agreed 31 Dec 2026): the warehouse stock-in role. Whoever is made warehouse staff in Tarahum BMS (or is given
    /// this role here) is counted automatically: pieces checked and added in BMS Warehouse stock-in plus items received from the vans.</summary>
    public const string WarehouseRole = "Warehouse stock-in";
    public async Task<JobRole> SeedWarehouseAsync(CancellationToken ct = default)
    {
        var r = await db.JobRoles.FirstOrDefaultAsync(x => x.Name == WarehouseRole, ct);
        if (r is not null) return r;
        var rate = new Kpi("rating", "Supervisor rating", "تقييم المشرف", "rating", 5, 25, "The supervisor's 1-5 rating each month");
        r = new JobRole { SortOrder = 6, Name = WarehouseRole, NameAr = "إدخال المخزون في المستودع",
            Description = "Checks donated items in Tarahum BMS → Warehouse stock-in (already in stock or added), and receives the items the vans bring, the same day.",
            KpisJson = Json(new List<Kpi>
            {
                new("stock_pieces", "Pieces checked and added to the stock", "القطع التي تم فحصها وإضافتها إلى المخزون", "auto", 60, 35, "BMS Warehouse stock-in (checked + added) and items received from the vans"),
                new("stock_same_day", "Van items received the same day (%)", "استلام أغراض الشاحنات في نفس اليوم (%)", "auto", 100, 20, "Items from the vans received in stock on the day they were collected"),
                new("stock_days", "Stock-in work done", "تم العمل على إدخال المخزون", "check", 1, 20, "A day with stock-in work"),
                rate,
            }) };
        db.JobRoles.Add(r);
        await db.SaveChangesAsync(ct);
        return r;
    }

    static bool Active(JobAssignment a, DateOnly d) => (a.From is null || a.From <= d) && (a.To is null || a.To >= d);

    /// <summary>Automatic figures of one person per day.</summary>
    async Task<Dictionary<(DateOnly, string), decimal>> AutoAsync(Guid emp, DateOnly f, DateOnly t, CancellationToken ct)
    {
        var fu = f.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = t.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var outp = new Dictionary<(DateOnly, string), decimal>();
        foreach (var g in (await db.FleetJobs.AsNoTracking().Where(j => j.CreatedById == emp && j.CreatedUtc >= fu && j.CreatedUtc < tu).Select(j => j.CreatedUtc).ToListAsync(ct))
                 .GroupBy(u => DateOnly.FromDateTime(u.AddHours(4))))
            outp[(g.Key, "donors_added")] = g.Count();
        foreach (var g in (await db.FleetItems.AsNoTracking().Where(i => i.ReceivedById == emp && i.ReceivedUtc >= fu && i.ReceivedUtc < tu).Select(i => i.ReceivedUtc!.Value).ToListAsync(ct))
                 .GroupBy(u => DateOnly.FromDateTime(u.AddHours(4))))
            outp[(g.Key, "items_received")] = g.Count();
        // v0.17.85: warehouse stock-in - BMS checks and adds (sent by BMS) and van items received here
        var fd = f; var td = t;
        foreach (var x in await db.WarehouseTallies.AsNoTracking().Where(x => x.EmployeeId == emp && x.Date >= fd && x.Date <= td).ToListAsync(ct))
            outp[(x.Date, "stock_pieces")] = outp.GetValueOrDefault((x.Date, "stock_pieces")) + x.CheckedPieces + x.AddedPieces;
        var rec = await db.FleetItems.AsNoTracking().Where(i => i.ReceivedById == emp && i.ReceivedUtc >= fu && i.ReceivedUtc < tu && (i.AddedSource == null || i.AddedSource == "Collection"))
            .Select(i => new { i.ReceivedUtc, Count = i.ReceivedCount ?? i.Count, i.JobId }).ToListAsync(ct);
        var jobIds = rec.Select(x => x.JobId).Distinct().ToList();
        var jobDate = jobIds.Count == 0 ? new() : await db.FleetJobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, j => j.Date, ct);
        foreach (var g in rec.GroupBy(x => DateOnly.FromDateTime(x.ReceivedUtc!.Value.AddHours(4))))
        {
            outp[(g.Key, "stock_pieces")] = outp.GetValueOrDefault((g.Key, "stock_pieces")) + g.Sum(x => x.Count);
            var same = g.Count(x => jobDate.TryGetValue(x.JobId, out var jd) && jd >= g.Key);
            outp[(g.Key, "stock_same_day")] = Math.Round(100m * same / g.Count());
        }
        foreach (var k in outp.Keys.Where(k => k.Item2 == "stock_pieces").ToList()) if (outp[k] > 0) outp[(k.Item1, "stock_days")] = 1;
        // v0.20.0 (asked by Faraz Moula): beneficiaries served and eligibility checks come straight from Tarahum BMS (linked in Nexus)
        foreach (var x in await db.BmsDayActivities.AsNoTracking().Where(x => x.EmployeeId == emp && x.Date >= fd && x.Date <= td).ToListAsync(ct))
        {
            outp[(x.Date, "beneficiaries")] = outp.GetValueOrDefault((x.Date, "beneficiaries")) + x.Served;
            outp[(x.Date, "eligibility_checks")] = outp.GetValueOrDefault((x.Date, "eligibility_checks")) + x.Checks;
        }
        return outp;
    }

    /// <summary>The value of a KPI on a day: what was logged (latest), else what the system counted.</summary>
    static decimal? ValueOf(string key, DateOnly d, Dictionary<(DateOnly, string), WorkLog> logs, Dictionary<(DateOnly, string), decimal> auto)
    {
        if (key == "calls")
        {
            var acc = logs.TryGetValue((d, "calls_accepted"), out var a) ? a.Value : auto.GetValueOrDefault((d, "donors_added"));
            var rej = logs.TryGetValue((d, "calls_rejected"), out var r) ? r.Value : 0;
            return logs.TryGetValue((d, "calls"), out var c) ? c.Value : acc + rej;
        }
        if (key is "beneficiaries" or "eligibility_checks" && auto.TryGetValue((d, key), out var bms)) return bms;   // v0.20.0: BMS figures win
        if (logs.TryGetValue((d, key), out var l)) return l.Value;
        return auto.TryGetValue((d, key), out var v) ? v : null;
    }

    /// <summary>Scores of a person's job roles in a period (empty when the person has no job role).</summary>
    public async Task<List<RoleScore>> ScoreAsync(Guid emp, DateOnly f, DateOnly t, RuleSettings rules, CancellationToken ct = default)
    {
        var asg = await db.JobAssignments.AsNoTracking().Where(a => a.EmployeeId == emp && (a.From == null || a.From <= t) && (a.To == null || a.To >= f)).ToListAsync(ct);
        if (asg.Count == 0) return new();
        var roleIds = asg.Select(a => a.JobRoleId).Distinct().ToList();
        var roles = await db.JobRoles.AsNoTracking().Where(r => roleIds.Contains(r.Id) && r.IsActive).ToDictionaryAsync(r => r.Id, ct);
        var logs = (await db.WorkLogs.AsNoTracking().Where(l => l.EmployeeId == emp && l.Date >= f && l.Date <= t).OrderBy(l => l.UpdatedUtc).ToListAsync(ct))
            .GroupBy(l => (l.Date, l.Key)).ToDictionary(g => g.Key, g => g.Last());
        var ratings = await db.WorkLogs.AsNoTracking().Where(l => l.EmployeeId == emp && l.Key == "rating" && l.Date >= f && l.Date <= t).ToListAsync(ct);
        var auto = await AutoAsync(emp, f, t, ct);
        var last = t < Today() ? t : Today();
        var outp = new List<RoleScore>();
        foreach (var g in asg.Where(a => roles.ContainsKey(a.JobRoleId)).GroupBy(a => a.JobRoleId))
        {
            var role = roles[g.Key];
            var days = Enumerable.Range(0, Math.Max(0, last.DayNumber - f.DayNumber + 1)).Select(i => f.AddDays(i))
                .Where(d => SupervisorTodo.WorkDay(d) && g.Any(a => Active(a, d)) && rules.ActingFor(emp, d) is null).ToList();
            var share = Math.Clamp(g.Max(a => a.SharePct), 1, 100);
            var parts = new List<RolePart>();
            var ind = new List<(string, string, string?, int?)>();
            foreach (var k in KpisOf(role))
            {
                int? pts = null; string val;
                switch (k.Kind)
                {
                    case "rating":
                        var rs = ratings.Where(r => r.JobRoleId == null || r.JobRoleId == role.Id).Select(r => r.Value).ToList();
                        pts = rs.Count > 0 ? (int)Math.Round(rs.Average() / 5m * 100) : null;
                        val = rs.Count > 0 ? $"{rs.Average():0.#} / 5" : "not rated yet";
                        break;
                    case "check":
                        var done = days.Count(d => ValueOf(k.Key, d, logs, auto) is > 0);
                        pts = days.Count > 0 ? (int)Math.Round(done * 100.0 / days.Count) : null;
                        val = $"{done} of {days.Count} days";
                        break;
                    case "auto" when k.Key == "stock_same_day":   // v0.17.85: only days when van items were received
                        var sv = days.Select(d => ValueOf(k.Key, d, logs, auto)).OfType<decimal>().ToList();
                        pts = sv.Count > 0 ? (int)Math.Round(sv.Average(v => Math.Min(1m, v / 100m)) * 100) : null;
                        val = sv.Count > 0 ? $"{sv.Average():0}% on {sv.Count} day(s)" : "no van items received";
                        break;
                    default:   // count / auto
                        var vals = days.Select(d => ValueOf(k.Key, d, logs, auto) ?? 0).ToList();
                        var sum = vals.Sum();
                        if (k.Target > 0 && days.Count > 0) pts = (int)Math.Round(vals.Average(v => Math.Min(1m, v / k.Target)) * 100);
                        val = days.Count > 0 ? $"{sum:0.#} ({(sum / days.Count):0.#} a day{(k.Target > 0 ? $", target {k.Target:0.#}" : "")})" : "—";
                        break;
                }
                ind.Add((k.Label, val, k.Hint, pts));
                if (k.Weight > 0) parts.Add(new RolePart($"job:{k.Key}", k.Label, k.Weight, pts, k.Hint ?? role.Name));
            }
            var ws = parts.Where(p => p.Points != null).Sum(p => p.Weight);
            int? score = ws > 0 ? (int)Math.Round(parts.Where(p => p.Points != null).Sum(p => p.Points!.Value * p.Weight) / (double)ws) : null;
            outp.Add(new RoleScore(role.Id, role.Name, share, days.Count, score, parts, ind));
        }
        return outp;
    }

    /// <summary>The person's KPIs of one day (for the daily form and for Tarahum AI).</summary>
    public async Task<List<DayKpi>> DayAsync(Guid emp, DateOnly d, CancellationToken ct = default)
    {
        var asg = (await db.JobAssignments.AsNoTracking().Where(a => a.EmployeeId == emp).ToListAsync(ct)).Where(a => Active(a, d)).ToList();
        if (asg.Count == 0) return new();
        var ids = asg.Select(a => a.JobRoleId).Distinct().ToList();
        var roles = await db.JobRoles.AsNoTracking().Where(r => ids.Contains(r.Id) && r.IsActive).OrderBy(r => r.SortOrder).ToListAsync(ct);
        var logs = (await db.WorkLogs.AsNoTracking().Where(l => l.EmployeeId == emp && l.Date == d).OrderBy(l => l.UpdatedUtc).ToListAsync(ct))
            .GroupBy(l => (l.Date, l.Key)).ToDictionary(g => g.Key, g => g.Last());
        var auto = await AutoAsync(emp, d, d, ct);
        var outp = new List<DayKpi>();
        foreach (var r in roles)
            foreach (var k in KpisOf(r).Where(k => k.Kind != "rating"))
                if (!outp.Any(x => x.Key == k.Key))
                    outp.Add(new DayKpi(k.Key, k.Label, k.LabelAr, k.Kind, k.Target, ValueOf(k.Key, d, logs, auto),
                        logs.TryGetValue((d, k.Key), out var l) ? l.Source : auto.ContainsKey((d, k.Key)) || k.Key == "calls" ? "auto" : null, k.Hint, r.Id, r.Name));
        return outp;
    }

    /// <summary>Saves figures of one day (the latest value of a key on a day counts).</summary>
    public async Task<int> SaveAsync(Guid emp, DateOnly d, Dictionary<string, decimal> values, string? note, string source, Guid by, CancellationToken ct = default)
    {
        var kpis = await DayAsync(emp, d, ct);
        var n = 0;
        foreach (var (key, v) in values)
        {
            var k = kpis.FirstOrDefault(x => x.Key == key);
            if (k is null || k.Kind == "auto" && key != "calls") continue;
            var val = k.Kind == "check" ? (v > 0 ? 1 : 0) : Math.Clamp(v, 0, 100000);
            var row = await db.WorkLogs.FirstOrDefaultAsync(l => l.EmployeeId == emp && l.Date == d && l.Key == key, ct);
            if (row is null) db.WorkLogs.Add(row = new WorkLog { EmployeeId = emp, Date = d, Key = key, JobRoleId = k.RoleId });
            row.Value = val; row.Source = source; row.ById = by; row.UpdatedUtc = DateTime.UtcNow;
            if (!string.IsNullOrWhiteSpace(note)) row.Note = note.Trim();
            n++;
        }
        if (n > 0) { await db.SaveChangesAsync(ct); PerfCache.Clear(); }
        return n;
    }

    /// <summary>Short text for Tarahum AI: which figures this person can log today.</summary>
    public async Task<string?> AiFactsAsync(Guid emp, CancellationToken ct = default)
    {
        var day = await DayAsync(emp, Today(), ct);
        if (day.Count == 0) return null;
        return "MY DAILY WORK (job roles: " + string.Join(", ", day.Select(x => x.Role).Distinct()) + "). Keys to log with workLog: " +
               string.Join("; ", day.Where(x => x.Kind is "count" or "check" || x.Key == "calls").Select(x => $"{x.Key} = {x.Label} ({(x.Kind == "check" ? "1 done / 0 not" : "number")}, today: {(x.Value is decimal v ? v.ToString("0.#") : "not logged")})"));
    }
}
