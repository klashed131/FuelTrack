// v0.16 (agreed with Faraz Moula, 25 Dec 2026): "My performance" for every role (driver, helper, supervisor, staff with a
// car), the supervisors' own score, a monthly leaderboard, the About Tarahum page, and what Tarahum AI's chat knows about
// the person asking. Staff see their own; supervisors their team; admins everyone. (c) 2026 Faraz Moula. All rights reserved.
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
[Route("api")]
public class PerformanceController(AppDbContext db, IServiceProvider sp) : ControllerBase
{
    // ------------------------------------------------------------------ one shape for every role
    public record Part(string Key, string Label, int Weight, int? Points, string Meaning);
    public record Indicator(string Label, string Value, string? Team, string Tone, string? Note);
    public record MyPerf(Guid Id, string Name, string Role, string From, string To, int? Score, string Rating, int? Rank, int? Of,
        List<Part> Parts, List<Indicator> Indicators, List<string> Summary, List<string> Tips, List<object> Trend, List<Kpi>? Kpis = null);
    /// <summary>v0.17.86 (agreed 31 Dec 2026): a KPI - what was reached against the target.</summary>
    public record Kpi(string Key, string Label, string Actual, string Target, int? Points, string Tone, string? Note);

    private FleetInsightsController Insights() => ActivatorUtilities.CreateInstance<FleetInsightsController>(sp);
    private static string RatingOf(int? s) => s is null ? "No score yet" : s >= 85 ? "Excellent" : s >= 75 ? "Good" : s >= 60 ? "Fair – can improve" : "Needs improvement";
    private static string Tone(int? p) => p is null ? "info" : p >= 85 ? "good" : p >= 60 ? "ok" : "bad";
    private async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    // v0.17.29 (asked 28 Dec 2026): supervisors see drivers, helpers and themselves; only the head of supervisors (and admins, managers) see the other supervisors
    private async Task<bool> SeesSupervisorsAsync(Employee me) =>
        User.IsAdmin() || User.Role() == UserRole.Manager || (me.FleetRole == FleetRole.Supervisor && (await new SettingsService(db).GetAsync()).IsHeadNow(me.Id));
    private bool IsOffice(Employee me) => me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;

    /// <summary>My own performance (any staff member).</summary>
    [HttpGet("me/performance")]
    public async Task<IActionResult> Mine([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        return Ok(Hide(await ForAsync(me, from, to, ct), me.FleetRole == FleetRole.Supervisor && !await SeesSupervisorsAsync(me)));
    }

    /// <summary>Someone else's (supervisors: drivers and helpers; admins and managers: everyone).</summary>
    [HttpGet("performance/person/{id:guid}")]
    public async Task<IActionResult> Person(Guid id, [FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var who = await db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct);
        if (who is null) return NotFound();
        var seesSups = await SeesSupervisorsAsync(me);
        var sectionStaff = me.FleetRole == FleetRole.Supervisor && who.FleetRole == FleetRole.None && await db.JobAssignments.AnyAsync(a => a.EmployeeId == who.Id, ct);   // v0.17.32
        if (!CanSee(me, who) && !sectionStaff && !(seesSups && who.FleetRole == FleetRole.Supervisor)) return Forbid();
        return Ok(Hide(await ForAsync(who, from, to, ct), who.FleetRole == FleetRole.Supervisor && !seesSups));
    }

    /// <summary>v0.17.32: staff in job roles outside the fleet (display, reception, assisting) with their scores - for supervisors and admins.</summary>
    [HttpGet("performance/section-staff")]
    public async Task<IActionResult> SectionStaff([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!(me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager)) return Forbid();
        var ids = await db.JobAssignments.AsNoTracking().Select(a => a.EmployeeId).Distinct().ToListAsync(ct);
        // v0.17.86: warehouse staff show here even when they are also van helpers (whoever is chosen in BMS)
        var whRole = await db.JobRoles.AsNoTracking().Where(r => r.Name == WorkService.WarehouseRole).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        var wh = whRole is null ? new List<Guid>() : await db.JobAssignments.AsNoTracking().Where(a => a.JobRoleId == whRole).Select(a => a.EmployeeId).Distinct().ToListAsync(ct);
        var people = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id) && e.IsActive && (e.FleetRole == FleetRole.None || wh.Contains(e.Id))).OrderBy(e => e.FullName).ToListAsync(ct);
        var rows = new List<object>();
        foreach (var e in people)
        {
            var p = await ForAsync(e, from, to, ct);
            rows.Add(new { e.Id, name = e.FullName, role = p.Role, score = p.Score, rating = p.Rating });
        }
        var (f, t) = FleetInsightsController.Period(from, to);
        return Ok(new { from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), staff = rows });
    }

    /// <summary>A supervisor who is not the head is not told where he stands among the other supervisors.</summary>
    private static MyPerf Hide(MyPerf p, bool noRank) => noRank ? p with { Rank = null, Of = null } : p;

    private bool CanSee(Employee me, Employee who) =>
        who.Id == me.Id || User.IsAdmin() || User.Role() == UserRole.Manager
        || (me.FleetRole == FleetRole.Supervisor && who.FleetRole is FleetRole.Driver or FleetRole.Helper);

    /// <summary>My own score as I may see it (no rank among supervisors unless I am the head).</summary>
    internal async Task<MyPerf> MineAsync(Employee me, string? from, string? to, CancellationToken ct) =>
        Hide(await ForAsync(me, from, to, ct), me.FleetRole == FleetRole.Supervisor && !await SeesSupervisorsAsync(me));

    internal async Task<MyPerf> ForAsync(Employee e, string? from, string? to, CancellationToken ct)
    {
        var r = await ForCoreAsync(e, from, to, ct);
        // v0.17.86: every page has a KPI card - each part of the score against the "Good" mark (85)
        return r.Kpis is not null ? r : r with { Kpis = r.Parts.Where(x => x.Points != null).Select(x => new Kpi(x.Key, x.Label, $"{x.Points} / 100", "85", x.Points, Tone(x.Points), x.Meaning)).ToList() };
    }

    private async Task<MyPerf> ForCoreAsync(Employee e, string? from, string? to, CancellationToken ct)
    {
        if (await IsManagerAsync(e, ct)) { var (mf, mt) = FleetInsightsController.Period(from, to); return await ManagerAsync(e, mf, mt, ct); }
        var (f, t) = FleetInsightsController.Period(from, to);
        var fs = f.ToString("yyyy-MM-dd"); var ts = t.ToString("yyyy-MM-dd");
        switch (e.FleetRole)
        {
            case FleetRole.Driver: return await WithRolesAsync(await DriverAsync(e, f, t, ct), e, f, t, true, ct);
            case FleetRole.Helper: return await WithRolesAsync(await HelperAsync(e, f, t, ct), e, f, t, true, ct);
            case FleetRole.Supervisor:
            {
                var all = await SupervisorsAsync(f, t, ct);
                var p = all.FirstOrDefault(x => x.Id == e.Id) ?? all.FirstOrDefault();
                var rank = Rank(all.Select(x => (x.Id, x.Score)), e.Id);
                var trend = new List<object>();
                for (var k = 5; k >= 0; k--)
                {
                    var m0 = new DateOnly(t.Year, t.Month, 1).AddMonths(-k); var m1 = m0.AddMonths(1).AddDays(-1);
                    trend.Add(new { month = m0.ToString("yyyy-MM"), score = (await SupervisorsAsync(m0, m1, ct)).FirstOrDefault(x => x.Id == e.Id)?.Score });
                }
                return new MyPerf(e.Id, e.FullName, "Supervisor", fs, ts, p?.Score, RatingOf(p?.Score), rank.pos, rank.of,
                    p?.Parts ?? new(), p?.Indicators ?? new(), p?.Summary ?? new(), Tips(p?.Parts ?? new()), trend);
            }
            default: return await WithRolesAsync(await StaffAsync(e, f, t, ct), e, f, t, false, ct);
        }
    }

    /// <summary>v0.17.32: adds the person's job roles to a driver's, helper's or staff member's score (staff: roles only).</summary>
    private async Task<MyPerf> WithRolesAsync(MyPerf p, Employee e, DateOnly f, DateOnly t, bool baseCounts, CancellationToken ct)
    {
        var rules = await new SettingsService(db).GetAsync();
        var rs = await new WorkService(db).ScoreAsync(e.Id, f, t, rules, ct);
        if (rs.Count == 0) return p;
        // v0.17.85 (agreed 31 Dec 2026): warehouse staff who also go out on the vans - each part counts by the days spent on it
        var wi = rs.FindIndex(r => r.Role == WorkService.WarehouseRole);
        var whMain = false;
        if (wi >= 0 && baseCounts)
        {
            var fu = f.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = t.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
            var van = (await db.FleetDays.AsNoTracking().Where(d => (d.DriverId == e.Id || d.Helper1Id == e.Id || d.Helper2Id == e.Id) && d.StartUtc >= fu && d.StartUtc < tu)
                .Select(d => d.StartUtc).ToListAsync(ct)).Select(u => DateOnly.FromDateTime(u.AddHours(4))).Distinct().Count();
            var stock = (await db.WarehouseTallies.AsNoTracking().Where(x => x.EmployeeId == e.Id && x.Date >= f && x.Date <= t && x.CheckedPieces + x.AddedPieces > 0).Select(x => x.Date).ToListAsync(ct))
                .Concat((await db.FleetItems.AsNoTracking().Where(i => i.ReceivedById == e.Id && i.ReceivedUtc >= fu && i.ReceivedUtc < tu).Select(i => i.ReceivedUtc!.Value).ToListAsync(ct)).Select(u => DateOnly.FromDateTime(u.AddHours(4))))
                .Distinct().Count();
            var share = van + stock == 0 ? 100 : (int)Math.Round(100.0 * stock / (van + stock));
            rs[wi] = rs[wi] with { SharePct = Math.Clamp(share, 1, 100) };
            whMain = share >= 50;
        }
        var b = Blend(p.Score, p.Parts, p.Indicators, p.Summary, rs, baseCounts);
        var trend = new List<object>();
        for (var k = 5; k >= 0; k--)
        {
            var m0 = new DateOnly(t.Year, t.Month, 1).AddMonths(-k); var m1 = m0.AddMonths(1).AddDays(-1);
            var r2 = await new WorkService(db).ScoreAsync(e.Id, m0, m1, rules, ct);
            trend.Add(new { month = m0.ToString("yyyy-MM"), score = r2.Count == 0 ? null : Blend(null, new(), new(), new(), r2, false).Score });
        }
        return p with { Role = whMain ? $"{WorkService.WarehouseRole} · {p.Role}" : baseCounts ? p.Role : string.Join(" · ", rs.Select(r => r.Role)), Score = b.Score, Rating = RatingOf(b.Score), Rank = baseCounts ? p.Rank : null, Of = baseCounts ? p.Of : null,
            Parts = b.Parts, Indicators = b.Ind, Summary = b.Sum, Tips = Tips(b.Parts), Trend = baseCounts ? p.Trend : trend };
    }

    private static (int? pos, int? of) Rank(IEnumerable<(Guid id, int? score)> all, Guid me)
    {
        var scored = all.Where(x => x.score != null).OrderByDescending(x => x.score).ToList();
        var i = scored.FindIndex(x => x.id == me);
        return i < 0 ? (null, scored.Count > 0 ? scored.Count : null) : (i + 1, scored.Count);
    }

    /// <summary>Tips from the weakest parts of the score (the chat gives more on request).</summary>
    private static List<string> Tips(List<Part> parts)
    {
        var tips = new List<string>();
        foreach (var p in parts.Where(p => p.Points is not null && p.Points < 80).OrderBy(p => p.Points).Take(3))
            tips.Add(p.Key switch
            {
                "onTime" => "Leave the office earlier and use Best order, so all donors are reached on time.",
                "collected" => "Call the donor before leaving and on the way, so fewer visits end with 'not home'.",
                "driving" => "Keep within the road speed limit, brake and start gently, and switch off the engine while loading.",
                "fuel" => "Fewer stops with the engine running and smooth driving save fuel; check the tyre pressure weekly.",
                "fines" => "A fine costs points for the whole period: follow speed limits and parking rules.",
                "loading" => "Agree the loading order with your partner before starting; take big items apart early so the van is filled in one go.",
                "effort" => "Offer to take on the big items and help the other team when your van is done.",
                "workload" => "Take the visits you are given and help with the loading; buildings, stairs and big items count as more work.",
                "attendance" => "Every day on the van counts: tell the supervisor early when you can't come.",
                "rating" => "Ask your driver and supervisor what you could do better; their ratings are a quarter of the score.",
                "team" => "Help the drivers plan: donors with a map pin and a phone call the day before are reached and collected more often.",
                "planning" => "Give drivers their donors the day before and press Best order for each van.",
                "response" => "Open alerts (late donor, van unloading, over 120 km/h) as soon as they come and act on them.",
                "followup" => "Test electrical items within 2 days, receive items at the warehouse the same day and rate the helpers each month.",
                "data" => "Add a map pin and the items for every donor, and merge duplicate donors.",
                "vcare" or "vtodo" => "Clear the vehicle to-do by its due date: renewals, oil and service, checklist repairs, the ENOC statement and the weekly fines check.",
                "vinsp" => "Inspect every vehicle once a week (photos of each side and the cabin) and finish the inspection with the second signature.",
                "vpapers" => "Upload the mulkiya and insurance of every vehicle - Tarahum AI fills the details - and add what is still missing.",
                "supteam" => "Go through the team overview every Thursday and agree with each supervisor what must be done by Monday.",
                "care" => "Check the vehicle before and after use, load and drive carefully, and report any damage straight away.",
                "job:beneficiaries" => "Register every beneficiary you serve in Tarahum BMS - each one is counted here automatically.",
                "job:received" => "Receive the items from the warehouse team on the same day and say so to Tarahum AI or tick it in the daily form.",
                "job:area_ready" => "Before leaving, refill and arrange the area for the next day and tick 'Area ready' (a photo helps).",
                "job:eligibility_checks" => "Check each beneficiary in Tarahum BMS at reception - every check is counted here automatically.",
                "job:calls" => "Log every donor call or message you attend - accepted and rejected - e.g. tell Tarahum AI 'today 12 calls, 9 accepted, 3 rejected'.",
                "job:donors_added" => "Add each accepted donor to the schedule straight after the call, with the map pin and the items.",
                "job:rating" => "Ask your supervisor what you could do better; the monthly rating is part of your score.",
                "job:helped" => "Tick each day you helped the section you were given, and ask that section for feedback.",
                _ => $"Work on '{p.Label}'.",
            });
        if (tips.Count == 0 && parts.Any(p => p.Points is not null)) tips.Add("Keep it up: every part of your score is good.");
        return tips;
    }

    // ------------------------------------------------------------------ drivers and helpers (from the appraisal figures)
    private async Task<MyPerf> DriverAsync(Employee e, DateOnly f, DateOnly t, CancellationToken ct)
    {
        var ins = Insights();
        var all = await ins.AllAsync(f, t, ct);
        var p = all.FirstOrDefault(x => x.Id == e.Id);
        var w = all.Where(x => x.Km > 5).ToList();
        double Avg(Func<FleetInsightsController.Perf, double> g) => w.Count > 0 ? w.Average(g) : 0;
        var trend = new List<object>();
        for (var k = 5; k >= 0; k--)
        {
            var m0 = new DateOnly(t.Year, t.Month, 1).AddMonths(-k); var m1 = m0.AddMonths(1).AddDays(-1);
            trend.Add(new { month = m0.ToString("yyyy-MM"), score = (await ins.AllAsync(m0, m1, ct)).FirstOrDefault(x => x.Id == e.Id)?.Score });
        }
        if (p is null) return Empty(e, "Driver", f, t, trend);
        var parts = new List<Part>
        {
            new("onTime", "Reaching donors on time", 18, p.Parts.GetValueOrDefault("onTime"), "Reached by the time the donor could really be reached (office's order, drive, work and waiting at the donors before)"),
            new("collected", "Collecting from donors", 18, p.Parts.GetValueOrDefault("collected"), "Donors collected out of those with a result"),
            new("driving", "Safe driving", 18, p.Parts.GetValueOrDefault("driving"), "Falcon tracker for vans with one (speeding, harsh driving, idling); the phone only without a tracker"),
            new("workload", "Work done at the donors", 13, p.Parts.GetValueOrDefault("workload"), "Items, taking apart, floors, lifts, stairs and walking - compared with the other drivers, per day and over the whole period"),
            new("fuel", "Fuel use", 9, p.Parts.GetValueOrDefault("fuel"), "Km per litre against the fleet"),
            new("rating", "Manager's rating", 10, p.Parts.GetValueOrDefault("rating"), "The manager's star rating this month"),
            new("fines", "No road fines", 4, p.Parts.GetValueOrDefault("fines"), "Fines and black points"),
            new("care", "Vehicle care", 10, p.Parts.GetValueOrDefault("care"), "No damage found to be his fault at inspections"),
        };
        string Every(double per100) => per100 > 0 ? $"1 every {100 / per100:0} km" : "None";
        var ind = new List<Indicator>
        {
            new("On time", p.Timed > 0 ? $"{p.OnTime} of {p.Timed}" : "—", p.OnTimePct is null ? null : $"{p.OnTimePct}%", Tone(p.Parts.GetValueOrDefault("onTime")), p.NotCounted > 0 ? $"{p.NotCounted} donor(s) not ready, moved or cancelled - not counted" : "Against the time each donor could be reached"),
            new("Work done per day", p.EffortPerDay > 0 ? $"{p.EffortPerDay:0} min" : "being estimated", w.Count > 0 && all.Any(x => x.EffortPerDay > 0) ? $"team: {all.Where(x => x.EffortPerDay > 0).Average(x => x.EffortPerDay):0} min" : null, Tone(p.Parts.GetValueOrDefault("workload")), p.HardVisits > 0 ? $"{p.HardVisits} visit(s) in buildings, upstairs or hard places" : null),
            new("Collected", $"{p.Collected} of {p.Assigned}", null, Tone(p.Parts.GetValueOrDefault("collected")), p.NotCollected > 0 ? $"{p.NotCollected} not collected, {p.Open} not finished" : null),
            new("Km driven", $"{p.Km:0} km", null, "info", p.TopKmh is double tk ? $"top speed {tk:0} km/h" : null),
            new("Speeding", p.OverLimitMin == 0 ? "Never" : p.OverLimitMin < 1 ? "Under 1 min" : $"{p.OverLimitMin:0} min", null, p.OverLimitMin * 100 / Math.Max(1, p.Km) > Math.Max(0.5, Avg(x => x.OverLimitMin * 100 / Math.Max(1, x.Km)) * 1.5) ? "bad" : "good", "Above the road speed limit (phone - only days without a Falcon tracker)"),
            new("Harsh braking", Every(p.BrakesPer100), $"team: {Every(Avg(x => x.BrakesPer100))}", p.BrakesPer100 > Math.Max(0.5, Avg(x => x.BrakesPer100) * 1.5) ? "bad" : "good", null),
            new("Sudden starts", Every(p.AccelsPer100), $"team: {Every(Avg(x => x.AccelsPer100))}", p.AccelsPer100 > Math.Max(0.5, Avg(x => x.AccelsPer100) * 1.5) ? "bad" : "good", null),
            new("Engine running while parked", $"{p.IdlePct:0}%", $"team: {Avg(x => x.IdlePct):0}%", p.IdlePct > Math.Max(15, Avg(x => x.IdlePct) * 1.3) ? "bad" : "good", null),
            new("GPS tracker: speeding alerts", p.TrackerKm is null ? "no tracker data" : p.TrackerSpeeding == 0 ? "None" : $"{p.TrackerSpeeding}", p.TrackerKm is double tkm ? $"{tkm:0} km on the tracker" : null, p.TrackerKm is null ? "info" : p.TrackerSpeeding * 100 / Math.Max(1, p.TrackerKm.Value) > 1 ? "bad" : "good", "From the van's Falcon tracker"),
            new("GPS tracker: violations", p.Violations == 0 ? (p.TrackerKm is null ? "no tracker data" : "None") : $"{p.Violations} ({p.ViolationPoints} points)", null, p.Violations == 0 ? "good" : p.ViolationPoints * 100 / Math.Max(1, p.TrackerKm ?? p.Km) > 5 ? "bad" : "info", "Idling, speeding and harsh driving recorded by the tracker while he drove"),
            new("GPS tracker: top speed", p.TrackerTopKmh is double tt ? $"{tt:0} km/h" : "—", p.TrackerIdlePct is double ip ? $"engine idling {ip:0}%" : null, p.TrackerTopKmh is > 120 ? "bad" : p.TrackerTopKmh is null ? "info" : "good", null),
            new("Fuel use", p.KmPerL is double kl ? $"{kl} km/L" : "—", null, Tone(p.Parts.GetValueOrDefault("fuel")), null),
            new("Road fines", p.Fines == 0 ? "None" : $"{p.Fines} (AED {p.FinesAed:N0})", null, p.Fines == 0 ? "good" : "bad", null),
        };
        var nd = FleetInsightsController.Donors(p);
        if (nd < FleetInsightsController.MinDonors) ind.Insert(0, new("No score yet", $"{nd} donor(s)", $"{FleetInsightsController.MinDonors} needed", "info", "Too few donors to judge - a score comes after 5 donors, so a few easy visits can't beat a full month's work"));
        else if (p.FewVisits) ind.Insert(0, new("Too few visits to judge", $"{nd} donors", $"under {FleetInsightsController.FewVisits}", "info", "The score is pulled towards the fleet average until there are more visits"));
        var rank = Rank(all.Select(x => (x.Id, x.Score)), e.Id);
        return new MyPerf(e.Id, e.FullName, "Driver", f.ToString("yyyy-MM-dd"), t.ToString("yyyy-MM-dd"), p.Score, RatingOf(p.Score), rank.pos, rank.of,
            parts, ind, FleetInsightsController.Summary(p, all, trend.Select(x => (int?)((dynamic)x).score).ToList()), Tips(parts), trend);
    }

    private async Task<MyPerf> HelperAsync(Employee e, DateOnly f, DateOnly t, CancellationToken ct)
    {
        var ins = Insights();
        var all = await ins.HelpersAsync(f, t, ct);
        var p = all.FirstOrDefault(x => x.Id == e.Id);
        var trend = new List<object>();
        for (var k = 5; k >= 0; k--)
        {
            var m0 = new DateOnly(t.Year, t.Month, 1).AddMonths(-k); var m1 = m0.AddMonths(1).AddDays(-1);
            trend.Add(new { month = m0.ToString("yyyy-MM"), score = (await ins.HelpersAsync(m0, m1, ct)).FirstOrDefault(x => x.Id == e.Id)?.Score });
        }
        if (p is null) return Empty(e, "Helper", f, t, trend);
        var effAvg = all.Where(x => x.EffortPerDay > 0).Select(x => x.EffortPerDay).DefaultIfEmpty().Average();
        var parts = new List<Part>
        {
            new("loading", "Loading speed for the work", 30, p.Parts.GetValueOrDefault("loading"), "Actual loading time against the time Tarahum AI expects"),
            new("effort", "Loading work done", 20, p.Parts.GetValueOrDefault("effort"), "Weight, big items, taking apart, hard places - compared with the other helpers, per day and over the whole period"),
            new("attendance", "Attendance", 15, p.Parts.GetValueOrDefault("attendance"), "Days on a van out of fleet working days"),
            new("rating", "Ratings", 25, p.Parts.GetValueOrDefault("rating"), "Driver's and supervisor's ratings"),
            new("care", "Vehicle care", 10, p.Parts.GetValueOrDefault("care"), "No damage found to be his fault at inspections"),
        };
        var ind = new List<Indicator>
        {
            new("Days worked", $"{p.Days} of {p.WorkingDays}", null, Tone(p.Parts.GetValueOrDefault("attendance")), null),
            new("Loading time", p.SpeedPct is null ? "being estimated" : $"{p.ActualMin:0} min", p.SpeedPct is null ? null : $"expected {p.ExpectedMin:0} min", Tone(p.Parts.GetValueOrDefault("loading")), "Waiting for the donor is not counted"),
            new("Loading work per day", $"{p.EffortPerDay:0} min", effAvg > 0 ? $"team: {effAvg:0} min" : null, Tone(p.Parts.GetValueOrDefault("effort")), null),
            new("Weight loaded", $"{p.Kg:N0} kg", null, "info", $"{p.Items} items"),
            new("Heavy or two-person items", $"{p.HeavyPieces}", null, "info", null),
            new("Items taken apart", $"{p.TakenApart}", null, "info", null),
            new("Visits in hard places", $"{p.HardPlaces}", null, "info", "Buildings (floor, lift or stairs), townhouses upstairs, long walks from the van, basements, cluttered storage"),
            new("Driver's rating", p.DriverRating is double d ? (d >= 85 ? "Good" : d >= 55 ? "OK" : "Poor") : "no rating yet", null, Tone(p.DriverRating is double d2 ? (int)d2 : null), null),
            new("Supervisor's rating", p.SupervisorRating is double s ? (s >= 85 ? "Good" : s >= 55 ? "OK" : "Poor") : "no rating yet", null, Tone(p.SupervisorRating is double s2 ? (int)s2 : null), null),
        };
        if (p.Collected < FleetInsightsController.MinDonors && p.Days > 0) ind.Insert(0, new("No score yet", $"{p.Collected} donor(s) collected", $"{FleetInsightsController.MinDonors} needed", "info", "Too few donors to judge - a score comes after 5 donors"));
        else if (p.VisitsMeasured < 5 && p.Days > 0) ind.Insert(0, new("Too few visits to judge", $"{p.VisitsMeasured} measured", "under 5", "info", "Loading speed is pulled towards the team average until there are more visits"));
        var summary = new List<string> { $"Worked {p.Days} of {p.WorkingDays} fleet working days; the team collected from {p.Collected} donors ({p.Items} items, about {p.Kg:N0} kg)." };
        if (p.SpeedPct is double sp) summary.Add(sp >= 95 ? "Loading is on time for the work or faster." : $"Loading took {p.ActualMin:0} min for work expected to take {p.ExpectedMin:0} min.");
        var rank = Rank(all.Select(x => (x.Id, x.Score)), e.Id);
        return new MyPerf(e.Id, e.FullName, "Helper", f.ToString("yyyy-MM-dd"), t.ToString("yyyy-MM-dd"), p.Score, RatingOf(p.Score), rank.pos, rank.of,
            parts, ind, summary, Tips(parts), trend);
    }

    private static MyPerf Empty(Employee e, string role, DateOnly f, DateOnly t, List<object> trend) =>
        new(e.Id, e.FullName, role, f.ToString("yyyy-MM-dd"), t.ToString("yyyy-MM-dd"), null, RatingOf(null), null, null, new(), new(),
            new() { "No working days in this period." }, new(), trend);

    // ------------------------------------------------------------------ staff with a car (no score: indicators and tips)
    private async Task<MyPerf> StaffAsync(Employee e, DateOnly f, DateOnly t, CancellationToken ct)
    {
        var fu = f.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = t.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var trips = await db.Trips.AsNoTracking().Where(x => x.EmployeeId == e.Id && x.StartUtc >= fu && x.StartUtc < tu && x.Status != TripStatus.Cancelled).ToListAsync(ct);
        var readings = await db.OdometerReadings.AsNoTracking().Where(x => x.EmployeeId == e.Id && x.CapturedUtc >= fu && x.CapturedUtc < tu).ToListAsync(ct);
        var bills = await db.FuelReceipts.AsNoTracking().Where(x => x.EmployeeId == e.Id && x.ReceiptUtc >= fu && x.ReceiptUtc < tu).ToListAsync(ct);
        var work = trips.Where(x => !x.IsPersonal).Sum(x => x.OfficialKm ?? x.FinalDistanceKm ?? 0);
        var pers = trips.Sum(x => x.PersonalKm ?? 0) + trips.Where(x => x.IsPersonal).Sum(x => x.FinalDistanceKm ?? 0);
        var badPhotos = readings.Count(r => r.AiStatus is "NoOdometer" or "Unreadable" || r.WasEdited);
        var rejected = bills.Count(b => b.Status == ReceiptStatus.Rejected);
        var noGps = trips.Count(x => !x.IsManual && (x.GpsDistanceKm is null || x.GpsDistanceKm < 0.1) && (x.FinalDistanceKm ?? 0) > 1);
        var ind = new List<Indicator>
        {
            new("Trips", $"{trips.Count}", null, "info", null),
            new("Work km", $"{work:0} km", null, "info", null),
            new("Personal km", $"{pers:0} km", null, "info", null),
            new("Odometer photos that needed fixing", $"{badPhotos} of {readings.Count}", null, badPhotos == 0 ? "good" : badPhotos <= 2 ? "ok" : "bad", "Unclear photo or the reading was typed by hand"),
            new("Fuel bills refused", $"{rejected} of {bills.Count}", null, rejected == 0 ? "good" : "bad", null),
            new("Trips without a GPS route", $"{noGps}", null, noGps == 0 ? "good" : "ok", "Location not set to Always, or the phone in Low Power Mode"),
        };
        // v0.16.5: damage to a Tarahum car found to be this person's fault
        var care = await VehicleCareController.CareAsync(db, f, t, ct);
        if (care.TryGetValue(e.Id, out var cr)) ind.Add(new("Vehicle damage (confirmed)", $"{cr.Cases}", null, "bad", string.Join("; ", cr.Lines)));
        var tips = new List<string>();
        if (badPhotos > 0) tips.Add("Take the odometer photo straight on, close, with the numbers sharp and no glare.");
        if (noGps > 0) tips.Add("Set location to 'Always' for Tarahum Logistics and turn off Low Power Mode while driving.");
        if (rejected > 0) tips.Add("Photograph the whole fuel bill: date, litres, amount and station must be readable.");
        if (tips.Count == 0) tips.Add("All good: trips, photos and bills are in order.");
        return new MyPerf(e.Id, e.FullName, "Staff", f.ToString("yyyy-MM-dd"), t.ToString("yyyy-MM-dd"), null, "Trips and fuel", null, null, new(), ind,
            new() { $"{trips.Count} trips, {work:0} km for work and {pers:0} km personal." }, tips, new());
    }

    // ------------------------------------------------------------------ supervisors (agreed 25 Dec 2026)
    public record SupPerf(Guid Id, string Name, int? Score, List<Part> Parts, List<Indicator> Indicators, List<string> Summary);

    /// <summary>Weights: A = team 30, planning 25, response 20, follow-up 15, data 10; B = team 40, planning 25, response 15,
    /// follow-up 10, data 10 (chosen in Settings).</summary>
    internal Task<List<SupPerf>> SupervisorsAsync(DateOnly f, DateOnly t, CancellationToken ct, bool force = false) =>
        PerfCache.GetAsync("supervisors", f, t, () => SupervisorsCoreAsync(f, t, CancellationToken.None), force);   // v0.17.29

    private async Task<List<SupPerf>> SupervisorsCoreAsync(DateOnly f, DateOnly t, CancellationToken ct)
    {
        var set = await db.AppSettings.AsNoTracking().Where(x => x.Key == "Perf.SupervisorWeights").Select(x => x.Value).FirstOrDefaultAsync(ct);
        var wB = set == "B";
        int wTeam = wB ? 40 : 30, wPlan = 25, wResp = wB ? 15 : 20, wFollow = wB ? 10 : 15, wData = 10;
        var sups = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => new { e.Id, e.FullName }).ToListAsync(ct);
        if (sups.Count == 0) return new();
        var fu = f.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = t.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        // team results: the fleet's on time and collected
        var drivers = await Insights().AllAsync(f, t, ct);
        var withDays = drivers.Where(d => d.Days > 0).ToList();
        double? onTime = withDays.Sum(d => d.Timed) > 0 ? 100.0 * withDays.Sum(d => d.OnTime) / withDays.Sum(d => d.Timed) : null;
        double? collected = withDays.Sum(d => d.WithOutcome) > 0 ? 100.0 * withDays.Sum(d => d.Collected) / withDays.Sum(d => d.WithOutcome) : null;
        double? team = onTime is null && collected is null ? null : ((onTime ?? collected)!.Value + (collected ?? onTime)!.Value) / 2;
        // planning: donors given to a driver before 07:00 on their day; Best order used on days with 3+ donors
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.Date >= f && j.Date <= t && j.ArchivedUtc == null).ToListAsync(ct);
        var given = jobs.Where(j => j.DriverId != null).ToList();
        bool Ahead(FleetJob j) => (j.AssignedUtc ?? j.CreatedUtc) <= j.Date.ToDateTime(new TimeOnly(7, 0)).AddHours(-4);
        double? aheadPct = given.Count > 0 ? 100.0 * given.Count(Ahead) / given.Count : null;
        var busyDays = jobs.Where(j => j.DriverId != null).GroupBy(j => (j.Date, j.DriverId)).Where(g => g.Count() >= 3).Select(g => g.Key.Date).Distinct().ToList();
        var bestLogs = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "FleetBestOrder" && a.Utc >= fu.AddDays(-1) && a.Utc < tu).Select(a => new { a.ActorId, a.Details }).ToListAsync(ct);
        double BestPct(Guid? actor) => busyDays.Count == 0 ? 100 : 100.0 * busyDays.Count(d => bestLogs.Any(b => (actor == null || b.ActorId == actor) && (b.Details ?? "").StartsWith(d.ToString("yyyy-MM-dd")))) / busyDays.Count;
        // response: minutes from an alert to opening it (each supervisor's own alerts)
        var alerts = await db.Notifications.AsNoTracking().Where(n => n.RecipientId != null && n.CreatedUtc >= fu && n.CreatedUtc < tu
            && (n.Title.Contains("late") || n.Title.Contains("Late") || n.Title.Contains("unload") || n.Title.Contains("120") || n.Title.Contains("not collected"))).ToListAsync(ct);
        // follow-up: electrical items tested within 2 days; items received at the warehouse within 1 day; monthly helper ratings
        var jobIds = jobs.Where(j => j.Status == FleetJobStatus.Collected).Select(j => j.Id).ToList();
        var items = await db.FleetItems.AsNoTracking().Where(i => jobIds.Contains(i.JobId) && i.Condition != ItemCondition.Rejected).ToListAsync(ct);
        var done = jobs.Where(j => j.DoneUtc != null).ToDictionary(j => j.Id, j => j.DoneUtc!.Value);
        var elec = items.Where(i => i.IsElectrical && done.ContainsKey(i.JobId)).ToList();
        double? testedPct = elec.Count > 0 ? 100.0 * elec.Count(i => i.WorkingStatus is "Works" or "NotWorking" && (i.TestedUtc ?? i.UpdatedUtc) <= done[i.JobId].AddDays(2)) / elec.Count : null;
        var recv = items.Where(i => done.ContainsKey(i.JobId)).ToList();
        double? receivedPct = recv.Count > 0 ? 100.0 * recv.Count(i => i.ReceivedUtc != null && i.ReceivedUtc <= done[i.JobId].AddDays(1)) / recv.Count : null;
        var months = Enumerable.Range(0, 1 + (t.Year - f.Year) * 12 + t.Month - f.Month).Select(k => new DateOnly(f.Year, f.Month, 1).AddMonths(k).ToString("yyyy-MM")).ToList();
        var helpers = await db.Employees.AsNoTracking().CountAsync(e => e.IsActive && e.FleetRole == FleetRole.Helper, ct);
        var rated = await db.FleetHelperRatings.AsNoTracking().Where(r => r.Source == "Supervisor" && r.Month != null && months.Contains(r.Month)).Select(r => new { r.RaterId, r.HelperId, r.Month }).ToListAsync(ct);
        // data quality: map pins, items written, no duplicates
        double? pinPct = jobs.Count > 0 ? 100.0 * jobs.Count(j => j.Lat != null && j.Lng != null) / jobs.Count : null;
        double? itemsPct = jobs.Count > 0 ? 100.0 * jobs.Count(j => !string.IsNullOrWhiteSpace(j.Items)) / jobs.Count : null;
        double? dupPct = jobs.Count > 0 ? 100.0 * jobs.Count(j => j.DuplicateOfId == null) / jobs.Count : null;
        double? data = pinPct is null ? null : (pinPct!.Value * .5 + (itemsPct ?? 100) * .3 + (dupPct ?? 100) * .2);

        // v0.17.27 (agreed 28 Dec 2026): the primary inspector is scored about 80% on vehicle care; the head of supervisors partly on his team
        var rules = await new SettingsService(db).GetAsync();
        double? careTasks = null, careInsp = null, carePapers = null; int careTaskN = 0;
        if (rules.PrimaryInspectorId is Guid)
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
            var ck = SupervisorTodo.CareKinds.ToList();
            var tasks = await db.SupervisorTasks.AsNoTracking().Where(x => ck.Contains(x.Kind) && x.DueDate >= f && x.DueDate <= t && x.DueDate <= today).ToListAsync(ct);
            careTaskN = tasks.Count;
            if (tasks.Count > 0) careTasks = 100.0 * tasks.Count(x => x.Done && !(x.DoneNote ?? "").StartsWith("Missed") && x.DoneUtc <= x.DueDate!.Value.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4)) / tasks.Count;
            var vIds = await db.FleetVehicles.AsNoTracking().Where(v => v.IsActive).Select(v => v.Id)
                .Concat(db.Vehicles.AsNoTracking().Where(v => v.IsActive && (v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool")).Select(v => v.Id)).ToListAsync(ct);
            var end = t < today ? t : today;
            var weeks = Math.Max(1, (int)Math.Ceiling((end.DayNumber - f.DayNumber + 1) / 7.0));
            if (vIds.Count > 0)
            {
                var ins = await db.VehicleInspections.AsNoTracking().Where(x => x.Status == "Done" && x.Date >= f && x.Date <= t && vIds.Contains(x.VehicleId)).Select(x => new { x.VehicleId, x.Date }).ToListAsync(ct);
                var slots = ins.Select(x => (x.VehicleId, (x.Date.DayNumber - f.DayNumber) / 7)).Distinct().Count();
                careInsp = Math.Min(100, 100.0 * slots / (vIds.Count * weeks));
                var complete = 0;
                foreach (var vid in vIds) { var (md, mdoc) = await VehiclePapers.MissingAsync(db, vid, ct); if (md.Count == 0 && mdoc.Count == 0) complete++; }
                carePapers = 100.0 * complete / vIds.Count;
            }
        }
        var cl = new[] { careTasks, careInsp, carePapers }.Where(x => x != null).Select(x => x!.Value).ToList();
        double? care = cl.Count > 0 ? cl.Average() : null;

        var list = sups.Select(s =>
        {
            var mine = alerts.Where(n => n.RecipientId == s.Id).ToList();
            var mins = mine.Select(n => n.ReadUtc is DateTime r ? Math.Max(0, (r - n.CreatedUtc).TotalMinutes) : (n.IsRead ? 60 : 240)).OrderBy(x => x).ToList();
            double? median = mins.Count > 0 ? mins[mins.Count / 2] : null;
            double? resp = median is double md ? Math.Clamp(md <= 15 ? 100 : md <= 60 ? 100 - (md - 15) * 0.9 : 60 - Math.Min(40, (md - 60) / 4.5), 20, 100) : null;
            double? plan = aheadPct is null ? null : aheadPct.Value * .6 + BestPct(sups.Count == 1 ? null : s.Id) * .4;
            var ratedHere = rated.Where(r => r.RaterId == s.Id || sups.Count == 1).Select(r => (r.HelperId, r.Month)).Distinct().Count();
            double? ratingsPct = helpers > 0 ? Math.Min(100, 100.0 * ratedHere / (helpers * months.Count)) : null;
            var fl = new[] { testedPct, receivedPct, ratingsPct }.Where(x => x != null).Select(x => x!.Value).ToList();
            double? follow = fl.Count > 0 ? fl.Average() : null;
            var parts = new List<Part>
            {
                new("team", "Team results", wTeam, Round(team), "Fleet on time and collected"),
                new("planning", "Planning", wPlan, Round(plan), "Donors given to drivers before the day starts; Best order used"),
                new("response", "Response to alerts", wResp, Round(resp), "How fast alerts (late donor, unloading, over 120) are opened"),
                new("followup", "Follow-up", wFollow, Round(follow), "Electrical items tested, items received at the warehouse, helpers rated monthly"),
                new("data", "Data quality", wData, Round(data), "Map pins, items written, no duplicate donors"),
            };
            if (rules.PrimaryInspectorId == s.Id)
                // v0.17.28 (asked 28 Dec 2026): only his own job counts - no donor planning, warehouse or helper ratings
                parts = new List<Part>
                {
                    new("vtodo", "Vehicle tasks on time", 40, Round(careTasks), "Papers, renewals, oil and service, checklist repairs, ENOC statement and fines check done by the due date"),
                    new("vinsp", "Weekly inspections", 30, Round(careInsp), "Every vehicle inspected every week"),
                    new("vpapers", "Papers complete", 20, Round(carePapers), "Mulkiya, insurance and the 7 required details for every vehicle"),
                    new("response", "Response to alerts", 10, Round(resp), "How fast his alerts are opened"),
                };
            var ws = parts.Where(p => p.Points != null).Sum(p => p.Weight);
            int? score = ws > 0 ? (int)Math.Round(parts.Where(p => p.Points != null).Sum(p => p.Points!.Value * p.Weight) / (double)ws) : null;
            var ind = new List<Indicator>
            {
                new("Fleet on time", onTime is null ? "—" : $"{onTime:0}%", null, Tone(Round(onTime)), $"Donors reached by {FleetClock.LateAt:HH\\:mm}"),
                new("Fleet collected", collected is null ? "—" : $"{collected:0}%", null, Tone(Round(collected)), null),
                new("Donors given the day before", aheadPct is null ? "—" : $"{aheadPct:0}%", null, Tone(Round(aheadPct)), "Driver set before 07:00 on the day"),
                new("Best order used", busyDays.Count == 0 ? "—" : $"{BestPct(sups.Count == 1 ? null : s.Id):0}%", null, Tone(Round(BestPct(sups.Count == 1 ? null : s.Id))), "Vans with 3 or more donors"),
                new("Time to open an alert", median is null ? "no alerts" : median < 1 ? "under 1 min" : $"{median:0} min", null, Tone(Round(resp)), $"{mine.Count} alerts"),
                new("Electrical items tested in 2 days", testedPct is null ? "—" : $"{testedPct:0}%", null, Tone(Round(testedPct)), null),
                new("Items received in 1 day", receivedPct is null ? "—" : $"{receivedPct:0}%", null, Tone(Round(receivedPct)), null),
                new("Helpers rated", ratingsPct is null ? "—" : $"{ratingsPct:0}%", null, Tone(Round(ratingsPct)), "Monthly supervisor rating for each helper"),
                new("Donors with a map pin", pinPct is null ? "—" : $"{pinPct:0}%", null, Tone(Round(pinPct)), null),
            };
            var summary = new List<string> { $"The fleet reached {onTime ?? 0:0}% of donors on time and collected from {collected ?? 0:0}%." };
            if (aheadPct is double ap) summary.Add(ap >= 85 ? "Drivers get their donors in good time." : $"Only {ap:0}% of donors were given to a driver before the day started.");
            if (median is double m2) summary.Add(m2 <= 15 ? "Alerts are opened quickly." : $"Alerts are opened after about {m2:0} minutes on average.");
            if (rules.PrimaryInspectorId == s.Id)
            {
                ind.RemoveAll(x => x.Label is "Fleet on time" or "Fleet collected" or "Donors given the day before" or "Best order used" or "Electrical items tested in 2 days" or "Items received in 1 day" or "Helpers rated" or "Donors with a map pin");
                summary.RemoveAll(x => x.Contains("given to a driver") || x.Contains("Drivers get their donors") || x.StartsWith("The fleet reached"));
                ind.Insert(0, new("Vehicle to-do done on time", careTasks is null ? "—" : $"{careTasks:0}%", null, Tone(Round(careTasks)), $"{careTaskN} tasks due in the period"));
                ind.Insert(1, new("Weekly inspections done", careInsp is null ? "—" : $"{careInsp:0}%", null, Tone(Round(careInsp)), "Each vehicle, each week"));
                ind.Insert(2, new("Vehicles with complete papers", carePapers is null ? "—" : $"{carePapers:0}%", null, Tone(Round(carePapers)), "Mulkiya, insurance and the 7 details"));
                summary.Insert(0, care is double cv ? (cv >= 85 ? "Vehicle care is well looked after." : $"Vehicle care is at {cv:0}% - finish the overdue vehicle tasks and inspections first.") : "No vehicle care data yet.");
            }
            return new SupPerf(s.Id, s.FullName, score, parts, ind, summary);
        }).ToList();
        // v0.17.32 (agreed 28 Dec 2026): the head's part goes to whoever led the team on each day - the head, or the person acting
        // for him while he is on leave (in proportion to the days). A person on leave for the whole period is not scored.
        var lastDay = t < Today() ? t : Today();
        var dayList = Enumerable.Range(0, Math.Max(0, lastDay.DayNumber - f.DayNumber + 1)).Select(i => f.AddDays(i)).Where(SupervisorTodo.WorkDay).ToList();
        bool OnLeave(Guid id, DateOnly d) => rules.Acting.Any(a => a.ForId == id && a.From <= d && a.To >= d);
        Guid? HeadOn(DateOnly d) => rules.HeadSupervisorId is Guid hh ? (rules.ActingFor(hh, d) ?? hh) : null;
        for (var li = 0; li < list.Count; li++)
            if (dayList.Count > 0 && dayList.All(d => OnLeave(list[li].Id, d)))
                list[li] = list[li] with { Score = null, Summary = new() { "On leave for the whole period - not scored." } };
        foreach (var hid in dayList.Select(HeadOn).OfType<Guid>().Distinct().ToList())
        {
            if (list.FirstOrDefault(x => x.Id == hid) is not { } h || h.Score is null) continue;
            var share = dayList.Count == 0 ? 1.0 : dayList.Count(d => HeadOn(d) == hid) / (double)dayList.Count;
            var acting = hid != rules.HeadSupervisorId;
            var others = list.Where(x => x.Id != hid && x.Id != rules.HeadSupervisorId && x.Score != null).Select(x => x.Score!.Value).ToList();
            if (others.Count > 0)
            {
                var teamAvg = (int)Math.Round(others.Average());
                var hw = (int)Math.Max(1, Math.Round(30 * share));
                var parts = h.Parts.Select(p => p with { Weight = (int)Math.Round(p.Weight * (100 - hw) / 100.0) }).ToList();
                parts.Insert(0, new Part("supteam", acting ? "Team results while acting head" : "His supervisors' results", hw, teamAvg,
                    acting ? $"Acting head of supervisors on {Math.Round(share * 100)}% of the working days: the average score of the team he led" : "The average score of the supervisors and the inspector he leads"));
                var ws = parts.Where(p => p.Points != null).Sum(p => p.Weight);
                int? score = ws > 0 ? (int)Math.Round(parts.Where(p => p.Points != null).Sum(p => p.Points!.Value * p.Weight) / (double)ws) : null;
                var ind = h.Indicators.ToList(); ind.Insert(0, new("Team of supervisors", $"{teamAvg} / 100", null, Tone(teamAvg), $"{others.Count} people"));
                var sum = h.Summary.ToList(); sum.Insert(0, acting ? $"Acting head of supervisors: the team's average score is {teamAvg}." : $"As head of supervisors, his team's average score is {teamAvg}.");
                list[list.IndexOf(h)] = h with { Score = score, Parts = parts, Indicators = ind, Summary = sum };
            }
        }
        var work = new WorkService(db);   // v0.17.32: job roles (e.g. the head's donor calls)
        for (var li = 0; li < list.Count; li++)
        {
            if (list[li].Score is null && list[li].Summary.FirstOrDefault()?.StartsWith("On leave") == true) continue;
            var rs = await work.ScoreAsync(list[li].Id, f, t, rules, ct);
            if (rs.Count == 0) continue;
            var b = Blend(list[li].Score, list[li].Parts, list[li].Indicators, list[li].Summary, rs, true);
            list[li] = list[li] with { Score = b.Score, Parts = b.Parts, Indicators = b.Ind, Summary = b.Sum };
        }
        // v0.17.86 (agreed 31 Dec 2026): the manager's star rating is 10% of a supervisor's score (the other parts make room)
        var starRated = await RatingsAsync(list.Select(x => x.Id).ToList(), f, t, ct);
        for (var li = 0; li < list.Count; li++)
        {
            var x = list[li];
            if (x.Score is null || !starRated.TryGetValue(x.Id, out var rp)) continue;
            var parts = x.Parts.Select(p => p with { Weight = Math.Max(1, (int)Math.Round(p.Weight * 0.9)) }).ToList();
            parts.Add(new Part("mrating", "Manager's rating", 10, rp, "The manager's star rating this month"));
            var ws = parts.Where(p => p.Points != null).Sum(p => p.Weight);
            list[li] = x with { Parts = parts, Score = ws > 0 ? (int)Math.Round(parts.Where(p => p.Points != null).Sum(p => p.Points!.Value * p.Weight) / (double)ws) : x.Score };
        }
        return list;
    }

    /// <summary>v0.17.86: the star rating (fleet work, 1-5 → 20-100) of each person in the period.</summary>
    internal async Task<Dictionary<Guid, int>> RatingsAsync(List<Guid> ids, DateOnly f, DateOnly t, CancellationToken ct) =>
        await FleetInsightsController.RatingsAsync(db, ids, f, t, ct);
    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));

    /// <summary>v0.17.32 (agreed 28 Dec 2026): a person's job roles (display, reception, assisting, donor calls) are added to the score:
    /// each role weighs its share (e.g. 25%), the rest stays for the fleet job; staff without a fleet job are scored on their roles only.</summary>
    private (int? Score, List<Part> Parts, List<Indicator> Ind, List<string> Sum) Blend(int? baseScore, List<Part> baseParts, List<Indicator> baseInd, List<string> baseSum,
        List<WorkService.RoleScore> roles, bool baseCounts)
    {
        if (roles.Count == 0) return (baseScore, baseParts, baseInd, baseSum);
        var roleShare = Math.Min(100, roles.Sum(r => r.SharePct));
        var baseW = baseCounts && baseScore != null ? Math.Max(0, 100 - roleShare) : 0;
        var parts = new List<Part>();
        if (baseW > 0) parts.AddRange(baseParts.Select(p => p with { Weight = Math.Max(1, (int)Math.Round(p.Weight * baseW / 100.0)) }));
        var tot = roles.Sum(r => r.SharePct);
        foreach (var r in roles)
        {
            var rw = (100 - baseW) * r.SharePct / (double)Math.Max(1, tot);
            var iw = r.Parts.Sum(p => p.Weight);
            parts.AddRange(r.Parts.Select(p => new Part(p.Key, roles.Count > 1 || baseW > 0 ? $"{r.Role}: {p.Label}" : p.Label, Math.Max(1, (int)Math.Round(rw * p.Weight / Math.Max(1, iw))), p.Points, p.Meaning)));
        }
        var ws = parts.Where(p => p.Points != null).Sum(p => p.Weight);
        int? score = ws > 0 ? (int)Math.Round(parts.Where(p => p.Points != null).Sum(p => p.Points!.Value * p.Weight) / (double)ws) : null;
        var ind = roles.SelectMany(r => r.Indicators.Select(i => new Indicator(i.Label, i.Value, null, Tone(i.Points), i.Note ?? $"{r.Role} · {r.Days} working days"))).ToList();
        if (baseW > 0) ind.AddRange(baseInd);
        var sum = roles.Select(r => r.Score is int sc ? $"{r.Role}: {sc} / 100 over {r.Days} working days." : $"{r.Role}: nothing logged yet - tell Tarahum AI what you did today, or fill the daily form.").ToList();
        if (baseW > 0) sum.AddRange(baseSum);
        return (score, parts, ind, sum);
    }

    private static int? Round(double? v) => v is null ? null : (int)Math.Round(Math.Clamp(v.Value, 0, 100));

    [HttpGet("fleet/supervisors-performance")]
    public async Task<IActionResult> Supervisors([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var (f, t) = FleetInsightsController.Period(from, to);
        var all = await SupervisorsAsync(f, t, ct);
        if (!await SeesSupervisorsAsync(me)) all = all.Where(x => x.Id == me.Id).ToList();
        return Ok(new { from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), supervisors = all.OrderByDescending(x => x.Score ?? -1).Select(x => new { x.Id, x.Name, x.Score }) });
    }

    // ------------------------------------------------------------------ v0.17.86 manager score and department KPIs
    // Agreed 31 Dec 2026: the manager (Faraz Moula: Support Services, In-Kind Donation, warehouse) is scored on his team's average
    // score (50%) and the department KPIs (50%). Targets are the department's own last 3 months, for the same number of days.
    public const string ManagersKey = "Perf.Managers";
    private async Task<bool> IsManagerAsync(Employee e, CancellationToken ct)
    {
        var v = (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == ManagersKey, ct))?.Value;
        if (!string.IsNullOrWhiteSpace(v)) return v.Split(',', ';').Any(x => Guid.TryParse(x.Trim(), out var g) && g == e.Id);
        // asked 31 Dec 2026: the only manager is Faraz Moula. v0.21.7 (asked 2 Jan 2027): his staff record FARAZ MOULA BUX only -
        // not also his Developer login "Faraz Moula" (both have "Faraz" in the name, so he was listed twice)
        var name = (e.FullName ?? "").Trim();
        if (string.Equals(name, ManagerName, StringComparison.OrdinalIgnoreCase)) return true;
        if (!name.Contains("Faraz", StringComparison.OrdinalIgnoreCase) || IsSystemLogin(e)) return false;
        return !await db.Employees.AsNoTracking().AnyAsync(x => x.IsActive && x.FullName == ManagerName, ct);
    }
    public const string ManagerName = "FARAZ MOULA BUX";
    /// <summary>v0.21.7 (asked 2 Jan 2027): the Developer and System Administrator logins are left out of every performance list.</summary>
    public static bool IsSystemLogin(Employee e) => !string.Equals((e.FullName ?? "").Trim(), ManagerName, StringComparison.OrdinalIgnoreCase)
        && (e.Role == UserRole.Developer || string.Equals((e.FullName ?? "").Trim(), "System Administrator", StringComparison.OrdinalIgnoreCase)
            || new[] { "admin", "dev", "developer" }.Contains((e.EmployeeNo ?? "").Trim().ToLowerInvariant()));
    private async Task<HashSet<Guid>> SystemLoginsAsync(CancellationToken ct) =>
        (await db.Employees.AsNoTracking().ToListAsync(ct)).Where(IsSystemLogin).Select(e => e.Id).ToHashSet();

    private async Task<MyPerf> ManagerAsync(Employee e, DateOnly f, DateOnly t, CancellationToken ct)
    {
        var (kpis, team) = await DepartmentAsync(f, t, ct);
        var parts = new List<Part> { new("team", "Team's average score", 50, team.Avg is double a ? (int)Math.Round(a) : null, $"Drivers, helpers, supervisors, warehouse and section staff ({team.Scored} people with a score)") };
        var withPts = kpis.Where(k => k.Points != null).ToList();
        foreach (var k in withPts) parts.Add(new($"kpi:{k.Key}", k.Label, Math.Max(1, (int)Math.Round(50.0 / withPts.Count)), k.Points, $"Target {k.Target}, reached {k.Actual}"));
        var ws = parts.Where(x => x.Points != null).Sum(x => x.Weight);
        int? score = ws > 0 ? (int)Math.Round(parts.Where(x => x.Points != null).Sum(x => x.Points!.Value * x.Weight) / (double)ws) : null;
        var ind = team.Groups.Select(g => new Indicator(g.Name, g.Avg is double ga ? $"{ga:0} / 100" : "—", $"{g.Count} people", Tone(g.Avg is double gb ? (int)gb : null), "Average score")).ToList();
        var sum = new List<string> { $"Team average {(team.Avg is double ta ? ta.ToString("0") : "—")} / 100 over {team.Scored} people; {withPts.Count(k => k.Points >= 85)} of {withPts.Count} department KPIs on target." };
        var weak = withPts.OrderBy(k => k.Points).Take(2).Where(k => k.Points < 85).ToList();
        if (weak.Count > 0) sum.Add("Below target: " + string.Join(", ", weak.Select(k => $"{k.Label} ({k.Actual} of {k.Target})")) + ".");
        var tips = weak.Select(k => $"Work on '{k.Label}': {k.Note ?? "see the department KPIs"}").ToList();
        if (tips.Count == 0) tips.Add("Keep it up: the team and the department KPIs are on target.");
        var trend = new List<object>();
        for (var k = 5; k >= 1; k--)
        {
            var m0 = new DateOnly(t.Year, t.Month, 1).AddMonths(-k); var m1 = m0.AddMonths(1).AddDays(-1);
            trend.Add(new { month = m0.ToString("yyyy-MM"), score = (int?)null });
        }
        trend.Add(new { month = new DateOnly(t.Year, t.Month, 1).ToString("yyyy-MM"), score });
        return new MyPerf(e.Id, e.FullName, "Manager", f.ToString("yyyy-MM-dd"), t.ToString("yyyy-MM-dd"), score, RatingOf(score), null, null, parts, ind, sum, tips, trend, kpis);
    }

    public record TeamGroup(string Name, int Count, double? Avg);
    public record Team(double? Avg, int Scored, List<TeamGroup> Groups);

    private async Task<(List<Kpi> Kpis, Team Team)> DepartmentAsync(DateOnly f, DateOnly t, CancellationToken ct)
    {
        var ins = Insights();
        var drivers = await ins.AllAsync(f, t, ct); var helpers = await ins.HelpersAsync(f, t, ct); var sups = await SupervisorsAsync(f, t, ct);
        // warehouse and section staff: their job-role scores
        var rules = await new SettingsService(db).GetAsync();
        var roleIds = await db.JobAssignments.AsNoTracking().Where(a => (a.From == null || a.From <= t) && (a.To == null || a.To >= f)).Select(a => a.EmployeeId).Distinct().ToListAsync(ct);
        var staffScores = new List<int>();
        foreach (var id in roleIds)
        {
            var rs = await new WorkService(db).ScoreAsync(id, f, t, rules, ct);
            var sc = rs.Where(r => r.Score != null).ToList();
            if (sc.Count > 0) staffScores.Add((int)Math.Round(sc.Sum(r => r.Score!.Value * r.SharePct) / (double)Math.Max(1, sc.Sum(r => r.SharePct))));
        }
        double? Avg(IEnumerable<int?> x) { var l = x.OfType<int>().ToList(); return l.Count > 0 ? l.Average() : null; }
        var groups = new List<TeamGroup>
        {
            new("Drivers", drivers.Count(x => x.Score != null), Avg(drivers.Select(x => x.Score))),
            new("Helpers", helpers.Count(x => x.Score != null), Avg(helpers.Select(x => x.Score))),
            new("Supervisors", sups.Count(x => x.Score != null), Avg(sups.Select(x => x.Score))),
            new("Warehouse and section staff", staffScores.Count, staffScores.Count > 0 ? staffScores.Average() : null),
        };
        var all = drivers.Select(x => x.Score).Concat(helpers.Select(x => x.Score)).Concat(sups.Select(x => x.Score)).Concat(staffScores.Select(x => (int?)x)).OfType<int>().ToList();
        var team = new Team(all.Count > 0 ? all.Average() : null, all.Count, groups);

        // KPIs: this period against the last 3 months (same number of days)
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
        var end = t < today ? t : today;
        var days = Math.Max(1, end.DayNumber - f.DayNumber + 1);
        var cur = await StatsAsync(f, end, ct);
        var pf = f.AddDays(-90); var prev = await StatsAsync(pf, f.AddDays(-1), ct);
        double Target(string k) => prev.TryGetValue(k, out var v) ? v / 90.0 * days : 0;
        var tTot = drivers.Sum(x => x.Timed); double? onTime = tTot > 0 ? 100.0 * drivers.Sum(x => x.OnTime) / tTot : null;
        var list = new List<Kpi>();
        void Count(string key, string label, string unit, string? note, bool lowerBetter = false)
        {
            var a = cur.GetValueOrDefault(key); var tg = Target(key);
            int? pts = tg <= 0 ? null : lowerBetter ? (a <= 0 ? null : (int)Math.Round(Math.Min(100, tg / a * 100))) : (int)Math.Round(Math.Min(100, a / tg * 100));
            list.Add(new Kpi(key, label, $"{a:N0}{unit}", tg > 0 ? $"{tg:N0}{unit}" : "no history yet", pts, Tone(pts), note));
        }
        void Pct(string key, string label, double? a, double target, string? note)
        {
            int? pts = a is double v ? (int)Math.Round(Math.Min(100, v / target * 100)) : null;
            list.Add(new Kpi(key, label, a is double v2 ? $"{v2:0}%" : "—", $"{target:0}%", pts, Tone(pts), note));
        }
        Count("donors", "Donors collected", "", "Plan more donors a day and call them the day before");
        Pct("collectRate", "Donors collected out of those visited", cur.TryGetValue("outcome", out var oc) && oc > 0 ? 100 * cur.GetValueOrDefault("donors") / oc : null, 85, "Call donors the day before so fewer visits end with nothing");
        Pct("onTime", "Donors reached on time", onTime, 85, "Give the vans their donors the day before and use Best order");
        Count("items", "Items collected", "", "More donors and full vans");
        Count("value", "Value of donations collected", " AED", "Accept good items; reject below 65%");
        Pct("sameDay", "Van items received in stock the same day", cur.TryGetValue("received", out var rc) && rc > 0 ? 100 * cur.GetValueOrDefault("receivedSameDay") / rc : null, 90, "Receive the vans' items at the warehouse the day they come in");
        Count("stockIn", "Pieces checked and added in Warehouse stock-in", "", "Warehouse staff check every piece in BMS");
        Count("beneficiaries", "Beneficiaries served (section staff)", "", "Staff log the beneficiaries they served each day");
        Count("fuelPerKm", "Fleet fuel cost per km", " AED", "Less idling and smooth driving", lowerBetter: true);
        return (list, team);
    }

    private async Task<Dictionary<string, double>> StatsAsync(DateOnly f, DateOnly t, CancellationToken ct)
    {
        var fu = f.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = t.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.Date >= f && j.Date <= t && j.Status != FleetJobStatus.StockIn).Select(j => new { j.Id, j.Status, j.Date }).ToListAsync(ct);
        var col = jobs.Where(j => j.Status == FleetJobStatus.Collected).Select(j => j.Id).ToList();
        var items = new List<(int Count, decimal? Low, ItemCondition Cond)>();
        foreach (var part in col.Chunk(1500)) { var pl = part.ToList(); items.AddRange((await db.FleetItems.AsNoTracking().Where(i => pl.Contains(i.JobId) && i.Condition != ItemCondition.Rejected && i.SplitFromId == null).Select(i => new { i.Count, i.UnitValueLowAed, i.Condition }).ToListAsync(ct)).Select(i => (i.Count, i.UnitValueLowAed, i.Condition))); }
        var rec = await db.FleetItems.AsNoTracking().Where(i => i.ReceivedUtc >= fu && i.ReceivedUtc < tu && (i.AddedSource == null || i.AddedSource == "Collection")).Select(i => new { i.ReceivedUtc, i.JobId }).ToListAsync(ct);
        var recJobs = rec.Select(r => r.JobId).Distinct().ToList();
        var jd = new Dictionary<Guid, DateOnly>();
        foreach (var part in recJobs.Chunk(1500)) { var pl = part.ToList(); foreach (var x in await db.FleetJobs.AsNoTracking().Where(j => pl.Contains(j.Id)).Select(j => new { j.Id, j.Date }).ToListAsync(ct)) jd[x.Id] = x.Date; }
        var tallies = await db.WarehouseTallies.AsNoTracking().Where(x => x.Date >= f && x.Date <= t).ToListAsync(ct);
        var ben = await db.WorkLogs.AsNoTracking().Where(l => l.Key == "beneficiaries" && l.Date >= f && l.Date <= t).Select(l => l.Value).ToListAsync(ct);
        var fdays = await db.FleetDays.AsNoTracking().Where(d => d.StartUtc >= fu && d.StartUtc < tu).ToListAsync(ct);
        var km = fdays.Sum(d => FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc, d.TrackerKm).Km);
        var fuel = (double)fdays.Sum(d => d.FuelCostAed ?? 0);
        var outv = new Dictionary<string, double>
        {
            ["donors"] = col.Count,
            ["outcome"] = jobs.Count(j => j.Status is FleetJobStatus.Collected or FleetJobStatus.Rejected or FleetJobStatus.NotAvailable),
            ["items"] = items.Sum(i => i.Count),
            ["value"] = (double)items.Sum(i => FleetCalc.ReportValue(i.Cond, i.Count, i.Low)),
            ["received"] = rec.Count,
            ["receivedSameDay"] = rec.Count(r => jd.TryGetValue(r.JobId, out var d) && DateOnly.FromDateTime(r.ReceivedUtc!.Value.AddHours(4)) <= d),
            ["stockIn"] = tallies.Sum(x => x.CheckedPieces + x.AddedPieces),
            ["beneficiaries"] = (double)ben.Sum(),
        };
        if (km > 20 && fuel > 0) outv["fuelPerKm"] = Math.Round(fuel / km, 2);
        return outv;
    }

    /// <summary>v0.17.86: the department KPI dashboard (managers and admins).</summary>
    [HttpGet("performance/department")]
    public async Task<IActionResult> Department([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!(User.IsAdmin() || User.Role() == UserRole.Manager || User.Role() == UserRole.ProcurementManager || User.SeesEveryone() || await IsManagerAsync(me, ct))) return Forbid();
        var (f, t) = FleetInsightsController.Period(from, to);
        var (kpis, team) = await PerfCache.GetAsync("department", f, t, () => DepartmentAsync(f, t, CancellationToken.None));
        return Ok(new { from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), kpis, team });
    }

    // ------------------------------------------------------------------ monthly leaderboard (everyone sees it)
    [HttpGet("performance/leaderboard")]
    public async Task<IActionResult> Leaderboard([FromQuery] string? month, [FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        var m = DateOnly.TryParse((month ?? "") + "-01", out var md) ? md : new DateOnly(DateTime.UtcNow.AddHours(4).Year, DateTime.UtcNow.AddHours(4).Month, 1);
        var f = new DateOnly(m.Year, m.Month, 1); var t = f.AddMonths(1).AddDays(-1);
        if (DateOnly.TryParse(from, out var ff) && DateOnly.TryParse(to, out var tt)) { f = ff; t = tt; }   // v0.17.86: any period (Drivers page)
        var ins = Insights();
        var d = (await ins.AllAsync(f, t, ct)).Where(x => x.Score != null).OrderByDescending(x => x.Score).Select(x => new { x.Id, x.Name, x.Score, x.Days }).ToList();
        var h = (await ins.HelpersAsync(f, t, ct)).Where(x => x.Score != null).OrderByDescending(x => x.Score).Select(x => new { x.Id, x.Name, x.Score, x.Days }).ToList();
        var meE = await MeAsync(ct);
        var sAll = await SeesSupervisorsAsync(meE) ? await SupervisorsAsync(f, t, ct) : new List<SupPerf>();
        var s = sAll.Where(x => x.Score != null).OrderByDescending(x => x.Score).Select(x => new { x.Id, x.Name, x.Score, Days = 0 }).ToList();
        // v0.17.86 (asked 31 Dec 2026): top performers of every section - also warehouse and section staff, and the manager
        var st = await PerfCache.GetAsync("topstaff", f, t, () => StaffTopAsync(f, t, CancellationToken.None));
        var mg = new List<(Guid Id, string Name, int? Score)>();
        var seesMgr = User.IsAdmin() || User.Role() == UserRole.Manager || User.SeesEveryone();   // the manager's score is not shown to all staff
        if (seesMgr) foreach (var e in await db.Employees.AsNoTracking().Where(e => e.IsActive).ToListAsync(ct))
            if (await IsManagerAsync(e, ct)) { var (kp, tm) = await PerfCache.GetAsync("department", f, t, () => DepartmentAsync(f, t, CancellationToken.None)); mg.Add((e.Id, e.FullName, ManagerScore(kp, tm))); }
        var sys = await SystemLoginsAsync(ct);
        d = d.Where(x => !sys.Contains(x.Id)).ToList(); h = h.Where(x => !sys.Contains(x.Id)).ToList(); s = s.Where(x => !sys.Contains(x.Id)).ToList();
        st = st.Where(x => !sys.Contains(x.Id)).ToList(); mg = mg.Where(x => !sys.Contains(x.Id)).ToList();
        var me = User.UserId();
        int? Pos<T>(List<T> l, Func<T, Guid> id) { var i = l.FindIndex(x => id(x) == me); return i < 0 ? null : i + 1; }
        return Ok(new
        {
            month = f.ToString("yyyy-MM"),
            drivers = d.Take(5), driversCount = d.Count, myDriverRank = Pos(d, x => x.Id),
            helpers = h.Take(5), helpersCount = h.Count, myHelperRank = Pos(h, x => x.Id),
            supervisors = s.Take(5), supervisorsCount = s.Count, mySupervisorRank = Pos(s, x => x.Id),
            staff = st.Take(5).Select(x => new { x.Id, x.Name, x.Score, x.Role }), staffCount = st.Count, myStaffRank = Pos(st, x => x.Id),
            managers = mg.Where(x => x.Score != null).Select(x => new { x.Id, x.Name, x.Score }),
        });
    }

    public record StaffTop(Guid Id, string Name, int Score, string Role);
    /// <summary>Warehouse and section staff with a job-role score, best first.</summary>
    private async Task<List<StaffTop>> StaffTopAsync(DateOnly f, DateOnly t, CancellationToken ct)
    {
        var rules = await new SettingsService(db).GetAsync();
        var ids = await db.JobAssignments.AsNoTracking().Where(a => (a.From == null || a.From <= t) && (a.To == null || a.To >= f)).Select(a => a.EmployeeId).Distinct().ToListAsync(ct);
        var names = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id) && e.IsActive).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var outp = new List<StaffTop>();
        foreach (var id in names.Keys)
        {
            var rs = (await new WorkService(db).ScoreAsync(id, f, t, rules, ct)).Where(r => r.Score != null).ToList();
            if (rs.Count == 0) continue;
            outp.Add(new StaffTop(id, names[id], (int)Math.Round(rs.Sum(r => r.Score!.Value * r.SharePct) / (double)Math.Max(1, rs.Sum(r => r.SharePct))), string.Join(" · ", rs.Select(r => r.Role))));
        }
        return outp.OrderByDescending(x => x.Score).ToList();
    }

    private static int? ManagerScore(List<Kpi> kpis, Team team)
    {
        var withPts = kpis.Where(k => k.Points != null).ToList();
        double w = 0, sum = 0;
        if (team.Avg is double a) { w += 50; sum += a * 50; }
        foreach (var k in withPts) { var kw = 50.0 / withPts.Count; w += kw; sum += k.Points!.Value * kw; }
        return w > 0 ? (int)Math.Round(sum / w) : null;
    }

    /// <summary>v0.17.86: the manager's score in the performance list (Drivers page → Manager).</summary>
    [HttpGet("performance/managers")]
    public async Task<IActionResult> Managers([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!(User.IsAdmin() || User.Role() == UserRole.Manager || User.Role() == UserRole.ProcurementManager || User.SeesEveryone() || await IsManagerAsync(me, ct))) return Forbid();
        var (f, t) = FleetInsightsController.Period(from, to);
        var rows = new List<object>();
        foreach (var e in await db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).ToListAsync(ct))
            if (await IsManagerAsync(e, ct)) { var (kp, tm) = await PerfCache.GetAsync("department", f, t, () => DepartmentAsync(f, t, CancellationToken.None)); rows.Add(new { e.Id, name = e.FullName, score = ManagerScore(kp, tm), role = "Manager" }); }
        return Ok(new { from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), managers = rows });
    }

    // ------------------------------------------------------------------ About Tarahum (written by the admin; Tarahum AI answers from it)
    public const string AboutEnKey = "About.Tarahum.En", AboutArKey = "About.Tarahum.Ar", WeightsKey = "Perf.SupervisorWeights";

    [HttpGet("about")]
    public async Task<IActionResult> About(CancellationToken ct)
    {
        var kv = await db.AppSettings.AsNoTracking().Where(x => x.Key == AboutEnKey || x.Key == AboutArKey || x.Key == WeightsKey).ToDictionaryAsync(x => x.Key, x => x.Value, ct);
        return Ok(new { en = kv.GetValueOrDefault(AboutEnKey) ?? "", ar = kv.GetValueOrDefault(AboutArKey) ?? "", supervisorWeights = kv.GetValueOrDefault(WeightsKey) ?? "A" });
    }

    public record AboutUpdate(string? En, string? Ar, string? SupervisorWeights);

    [HttpPut("admin/about")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> SaveAbout(AboutUpdate r, CancellationToken ct)
    {
        async Task Set(string key, string? value)
        {
            if (value is null) return;
            var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
            var v = value.Trim(); if (v.Length > 20000) v = v[..20000];
            if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = v }); else row.Value = v;
        }
        await Set(AboutEnKey, r.En); await Set(AboutArKey, r.Ar);
        if (r.SupervisorWeights is "A" or "B") await Set(WeightsKey, r.SupervisorWeights);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}
