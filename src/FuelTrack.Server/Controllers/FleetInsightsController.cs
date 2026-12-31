// v0.13.40 (agreed 23 Dec 2026): the office's Donors dashboard (requests by status, search, sort, pages, a donor's history)
// and the Drivers performance page (work, fuel, driving behaviour, score, history) for appraisals.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Collections.Concurrent;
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
[Route("api/fleet")]
public class FleetInsightsController(AppDbContext db, SpeedService speed) : ControllerBase
{
    private async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    private bool IsOffice(Employee me) => me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;
    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
    private static TimeOnly LateAt => FleetClock.LateAt;   // v0.17.28: from Settings (13:30)

    // ================================================================== requests (Donors tab)
    // new = not started; prog = at the donor / loading; done = collected; cr = cancelled, rejected, not available.
    // A rescheduled visit is not listed itself: its copy is a normal request on the new date, tagged "Rescheduled from …".
    private static readonly Dictionary<string, FleetJobStatus[]> Groups = new()
    {
        ["new"] = new[] { FleetJobStatus.Pending },
        ["prog"] = new[] { FleetJobStatus.Arrived, FleetJobStatus.Loading },
        ["done"] = new[] { FleetJobStatus.Collected },
        ["cr"] = new[] { FleetJobStatus.Cancelled, FleetJobStatus.Rejected, FleetJobStatus.NotAvailable },
    };

    private static string Digits(string? s) => new((s ?? "").Where(char.IsDigit).ToArray());

    [HttpGet("requests")]
    public async Task<IActionResult> Requests([FromQuery] string? group, [FromQuery] string? q, [FromQuery] string? from, [FromQuery] string? to,
        [FromQuery] string? sort, [FromQuery] int page = 1, [FromQuery] int size = 10, [FromQuery] Guid? driverId = null, CancellationToken ct = default)
    {
        var me = await MeAsync(ct);
        var office = IsOffice(me);
        size = Math.Clamp(size, 5, 100); page = Math.Max(1, page);
        var f = DateOnly.TryParse(from, out var fd) ? fd : Today().AddDays(-30);
        var t = DateOnly.TryParse(to, out var td) ? td : (DateOnly?)null;

        var all = db.FleetJobs.AsNoTracking().Where(j => j.Status != FleetJobStatus.Rescheduled);
        if (!office) all = all.Where(j => j.DriverId == me.Id);
        else if (driverId is Guid dv) all = all.Where(j => j.DriverId == dv);
        var search = (q ?? "").Trim();
        IQueryable<FleetJob> scoped;
        if (search.Length > 0)
        {
            // a search looks through every date and status (to find a donor and make a new request for them)
            var digits = Digits(search);
            var low = search.ToLower();
            scoped = digits.Length >= 4
                ? all.Where(j => j.DonorPhone != null && j.DonorPhone.Replace(" ", "").Replace("-", "").Replace("+", "").Contains(digits.TrimStart('0')))
                : all.Where(j => j.DonorName.ToLower().Contains(low) || (j.Address != null && j.Address.ToLower().Contains(low)));
        }
        else
        {
            scoped = all.Where(j => j.Date >= f);
            if (t is DateOnly tt) scoped = scoped.Where(j => j.Date <= tt);
        }

        var counts = new Dictionary<string, int>();
        foreach (var (k, st) in Groups) counts[k] = await scoped.CountAsync(j => st.Contains(j.Status), ct);
        // v0.13.42: archived duplicates (kept 30 days, then deleted)
        var archived = db.FleetJobs.IgnoreQueryFilters().AsNoTracking().Where(j => j.ArchivedUtc != null);
        if (!office) archived = archived.Where(j => j.DriverId == me.Id);
        counts["arch"] = await archived.CountAsync(ct);
        var g = group is not null && (Groups.ContainsKey(group) || group == "arch") ? group : counts["new"] > 0 ? "new" : "prog";
        var list = search.Length > 0 ? scoped : g == "arch" ? archived : scoped.Where(j => Groups[g].Contains(j.Status));
        if (search.Length > 0)
        {
            // v0.13.43: a search finds DONORS: one row per donor (same name and phone), his latest request, and how many he has
            var found = await list.ToListAsync(ct);
            var donors = found.GroupBy(j => FleetDuplicates.Name(j.DonorName) + "|" + FleetDuplicates.Phone(j.DonorPhone))
                .Select(gr => (latest: gr.OrderByDescending(j => j.Date).ThenByDescending(j => j.CreatedUtc).First(), n: gr.Count())).ToList();
            donors = sort == "asc" ? donors.OrderBy(d => d.latest.Date).ToList() : donors.OrderByDescending(d => d.latest.Date).ToList();
            var pageRows = donors.Skip((page - 1) * size).Take(size).ToList();
            var dtos = await RowsAsync(pageRows.Select(d => d.latest).ToList(), ct);
            var counted = dtos.Select((o, i) => (object)new { row = o, requestCount = pageRows[i].n }).ToList();
            return Ok(new { group = g, counts, total = donors.Count, page, size, donors = true, items = counted });
        }
        var total = await list.CountAsync(ct);
        list = sort == "asc" ? list.OrderBy(j => j.Date).ThenBy(j => j.Sequence).ThenBy(j => j.CreatedUtc)
                             : list.OrderByDescending(j => j.Date).ThenBy(j => j.Sequence).ThenByDescending(j => j.CreatedUtc);
        var rows = await list.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return Ok(new { group = g, counts, total, page, size, items = await RowsAsync(rows, ct) });
    }

    /// <summary>Everything the list and the details panel show for each request.</summary>
    private async Task<List<object>> RowsAsync(List<FleetJob> rows, CancellationToken ct)
    {
        var ids = rows.Select(j => j.Id).ToList();
        var items = await db.FleetItems.AsNoTracking().Where(i => ids.Contains(i.JobId)).ToListAsync(ct);
        var people = rows.Where(j => j.DriverId != null).Select(j => j.DriverId!.Value).Distinct().ToList();
        var names = await db.Employees.AsNoTracking().Where(e => people.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var vans = rows.Where(j => j.VehicleId != null).Select(j => j.VehicleId!.Value).Distinct().ToList();
        var plates = await db.FleetVehicles.AsNoTracking().Where(v => vans.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.PlateNo, ct);
        // "Rescheduled from 21 Dec – reason": the earlier visit of the same donor that moved to this date
        var copies = rows.Where(j => (j.Notes ?? "").StartsWith("Rescheduled from", StringComparison.OrdinalIgnoreCase)).ToList();
        var origins = new Dictionary<Guid, FleetJob>();
        if (copies.Count > 0)
        {
            var dates = copies.Select(c => (DateOnly?)c.Date).Distinct().ToList();
            var moved = await db.FleetJobs.AsNoTracking().Where(j => j.Status == FleetJobStatus.Rescheduled && dates.Contains(j.RescheduleDate)).ToListAsync(ct);
            foreach (var c in copies)
            {
                var o = moved.Where(m => m.RescheduleDate == c.Date && (Digits(m.DonorPhone) == Digits(c.DonorPhone) && Digits(c.DonorPhone).Length > 0 || m.DonorName == c.DonorName))
                    .OrderByDescending(m => m.Date).FirstOrDefault();
                if (o is not null) origins[c.Id] = o;
            }
        }
        return rows.Select(j =>
        {
            var mine = items.Where(i => i.JobId == j.Id).ToList();
            var good = mine.Where(i => i.Condition != ItemCondition.Rejected).ToList();
            origins.TryGetValue(j.Id, out var o);
            var late = j.Status == FleetJobStatus.Pending && (j.Date < Today() || j.Date == Today() && TimeOnly.FromDateTime(DateTime.UtcNow.AddHours(4)) >= LateAt);
            return (object)new
            {
                j.Id, date = j.Date.ToString("yyyy-MM-dd"), status = j.Status.ToString(), j.DonorName, j.DonorPhone, j.Address, j.MapLink, j.Lat, j.Lng,
                j.Items, j.Notes, j.Sequence, j.DriverId, driverName = j.DriverId is Guid d ? names.GetValueOrDefault(d) : null,
                vehiclePlate = j.VehicleId is Guid v ? plates.GetValueOrDefault(v) : null, j.DayId,
                j.ArrivedUtc, j.DoneUtc, j.OutcomeNote, j.OutcomeNoteAr, rejectReason = j.Status == FleetJobStatus.Rejected ? j.RejectReason.ToString() : null,
                hasPhoto = j.OutcomePhotoPath != null, j.CreatedUtc, late,
                minutesThere = j.ArrivedUtc != null && j.DoneUtc != null ? Math.Round((j.DoneUtc.Value - j.ArrivedUtc.Value).TotalMinutes) : (double?)null,
                itemsCollected = good.Sum(i => i.Count), itemsRejected = mine.Where(i => i.Condition == ItemCondition.Rejected).Sum(i => i.Count),
                valueAed = good.Sum(i => (i.UnitValueLowAed ?? 0) * i.Count), photos = mine.Count(i => i.PhotoPath != null),
                rescheduledFrom = o?.Date.ToString("yyyy-MM-dd"), rescheduleReason = o?.OutcomeNote,
                archived = j.ArchivedUtc, j.ArchivedReason, j.DuplicateOfId,
                deleteOn = j.ArchivedUtc?.AddDays(FleetDuplicates.DeleteAfterDays).ToString("yyyy-MM-dd"), completeness = FleetDuplicates.Completeness(j),
            };
        }).ToList();
    }

    /// <summary>A donor's earlier requests (same phone, or same name when there is no phone).</summary>
    [HttpGet("requests/{id:guid}/history")]
    public async Task<IActionResult> History(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var j = await db.FleetJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (j is null) return NotFound();
        var phone = FleetDuplicates.Phone(j.DonorPhone);
        var name = FleetDuplicates.Name(j.DonorName);
        // same phone (any name) or same name: "same donor" only when BOTH match; the rest is shown apart
        var near = phone.Length >= 7
            ? await db.FleetJobs.AsNoTracking().Where(x => x.Id != id && x.DonorPhone != null && x.DonorPhone.Replace(" ", "").Replace("-", "").Replace("+", "").EndsWith(phone)).ToListAsync(ct)
            : await db.FleetJobs.AsNoTracking().Where(x => x.Id != id && x.DonorName == j.DonorName).ToListAsync(ct);
        var same = near.Where(x => FleetDuplicates.Name(x.DonorName) == name).OrderByDescending(x => x.Date).Take(30).ToList();
        var other = near.Where(x => FleetDuplicates.Name(x.DonorName) != name).OrderByDescending(x => x.Date).Take(10).ToList();
        // the most complete details of this donor (for "New request for this donor")
        var best = same.Append(j).OrderByDescending(FleetDuplicates.Completeness).ThenByDescending(x => x.Date).First();
        return Ok(new { items = await RowsAsync(same, ct), otherNames = await RowsAsync(other, ct),
            best = new { best.DonorName, best.DonorPhone, best.Address, best.MapLink, best.Lat, best.Lng, fromDate = best.Date.ToString("yyyy-MM-dd") } });
    }

    // ================================================================== v0.13.42 duplicates
    [HttpGet("requests/duplicates")]
    public async Task<IActionResult> Duplicates(CancellationToken ct)
    {
        if (!IsOffice(await MeAsync(ct))) return Forbid();
        await FleetDuplicates.ArchiveExactAsync(db, ct);
        var pairs = await FleetDuplicates.PossibleAsync(db, ct);
        var ids = pairs.SelectMany(p => new[] { p.A, p.B }).Distinct().ToList();
        var rows = (await RowsAsync(await db.FleetJobs.AsNoTracking().Where(j => ids.Contains(j.Id)).ToListAsync(ct), ct)).ToDictionary(r => (Guid)((dynamic)r).Id);
        return Ok(pairs.Select(p => new { a = rows.GetValueOrDefault(p.A), b = rows.GetValueOrDefault(p.B), why = p.Why }).Where(x => x.a != null && x.b != null));
    }

    public record KeepOne(Guid KeepId, Guid DropId);

    [HttpPost("requests/duplicates/keep")]
    public async Task<IActionResult> Keep([FromBody] KeepOne r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var keep = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == r.KeepId, ct);
        var drop = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == r.DropId, ct);
        if (keep is null || drop is null) return NotFound();
        if (drop.Status != FleetJobStatus.Pending || drop.ArrivedUtc != null) return BadRequest(new { message = "This request was already visited: its history is kept." });
        if (keep.Lat == null && drop.Lat != null) { keep.Lat = drop.Lat; keep.Lng = drop.Lng; }
        if (string.IsNullOrWhiteSpace(keep.MapLink)) keep.MapLink = drop.MapLink;
        if (string.IsNullOrWhiteSpace(keep.Address)) keep.Address = drop.Address;
        if (string.IsNullOrWhiteSpace(keep.Items)) keep.Items = drop.Items;
        drop.ArchivedUtc = DateTime.UtcNow; drop.DuplicateOfId = keep.Id; drop.DayId = null;
        drop.ArchivedReason = $"Duplicate: {me.FullName} kept \"{keep.DonorName}\" ({keep.DonorPhone}) of {keep.Date:d MMM}.";
        await db.SaveChangesAsync(ct);
        return Ok();
    }

    public record Ignore(Guid A, Guid B);

    [HttpPost("requests/duplicates/ignore")]
    public async Task<IActionResult> NotDuplicates([FromBody] Ignore r, CancellationToken ct)
    {
        if (!IsOffice(await MeAsync(ct))) return Forbid();
        await FleetDuplicates.IgnoreAsync(db, r.A, r.B, ct);
        return Ok();
    }

    [HttpPost("requests/{id:guid}/restore")]
    public async Task<IActionResult> Restore(Guid id, CancellationToken ct)
    {
        if (!IsOffice(await MeAsync(ct))) return Forbid();
        var j = await db.FleetJobs.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (j is null) return NotFound();
        j.ArchivedUtc = null; j.ArchivedReason = null; j.DuplicateOfId = null; j.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok();
    }

    // ================================================================== drivers' performance (Drivers tab)
    public const double VanSpeedLimitKmh = 100;
    private record DayFacts(Guid DayId, DateOnly Date, double Km, double? Litres, decimal? FuelAed, double DrivingMin, double IdleMin,
        double OverSpeedMin, int HarshBrakes, int HarshAccels, double NightMin, DaySpeed? Speed = null, bool Tracked = false);
    /// <summary>Finished days do not change: their driving facts are worked out once per server run.</summary>
    private static readonly ConcurrentDictionary<Guid, DayFacts> DayCache = new();

    private async Task<DayFacts> FactsAsync(FleetDay d, CancellationToken ct)
    {
        if (d.Status != FleetDayStatus.Active && DayCache.TryGetValue(d.Id, out var c)) return c;
        // v0.17.85 (agreed 31 Dec 2026): a van followed by its Falcon tracker - the driving is judged by the tracker only, not the phone
        if (d.TrackerKm is > 0)
        {
            var tf = new DayFacts(d.Id, DateOnly.FromDateTime(d.StartUtc.AddHours(4)),
                FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc, d.TrackerKm).Km, d.Litres, d.FuelCostAed,
                d.TrackerRunMin ?? d.DrivingMinutes, d.TrackerIdleMin ?? 0, 0, 0, 0, 0, null, true);
            if (d.Status != FleetDayStatus.Active) DayCache[d.Id] = tf;
            return tf;
        }
        var pts = await db.FleetPoints.AsNoTracking().Where(p => p.DayId == d.Id).OrderBy(p => p.Utc)
            .Select(p => new { p.Utc, p.SpeedKmh, p.AccuracyM, p.Lat, p.Lng }).ToListAsync(ct);
        var seq = pts.Select(p => (p.Utc, p.SpeedKmh, p.AccuracyM)).ToList();
        var km = FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc, d.TrackerKm).Km;
        // v0.15.7: speed - top speed, bands, and minutes over each road's own limit (TomTom); fixed 100 km/h without a key
        var spd = await speed.ForDayAsync(pts.Select(p => new SpeedPoint(p.Utc, p.Lat, p.Lng, p.SpeedKmh, p.AccuracyM)).ToList(), ct);
        DayFacts f;
        if (seq.Count >= 2)
        {
            var dv = DrivingBehaviour.Analyse(seq);
            f = new(d.Id, DateOnly.FromDateTime(d.StartUtc.AddHours(4)), km, d.Litres, d.FuelCostAed, dv.DrivingMinutes, dv.IdleMinutes,
                spd.OverLimitMin, dv.HarshBrakes, dv.HarshAccels, dv.NightMinutes, spd);
        }
        else f = new(d.Id, DateOnly.FromDateTime(d.StartUtc.AddHours(4)), km, d.Litres, d.FuelCostAed, d.DrivingMinutes, 0, 0, 0, 0, 0, spd);
        // a day whose road limits are still being looked up is worked out again next time
        if (spd.LimitsMissing > 0) return f;
        if (d.Status != FleetDayStatus.Active) DayCache[d.Id] = f;
        return f;
    }

    /// <summary>v0.17.17: speeding and driving per driver for Tarahum AI's speeding report (same figures as the drivers' scores).</summary>
    public record SpeedRow(Guid DriverId, int Days, double Km, double? TopKmh, double OverLimitMin, double Over120Min, int HarshBrakes, int HarshAccels, double NightMin);
    [NonAction]
    public async Task<List<SpeedRow>> SpeedingAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var fu = from.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = to.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var days = await db.FleetDays.AsNoTracking().Where(d => d.StartUtc >= fu && d.StartUtc < tu).ToListAsync(ct);
        var facts = new List<(Guid Drv, DayFacts F)>();
        foreach (var d in days) facts.Add((d.DriverId, await FactsAsync(d, ct)));
        return facts.GroupBy(x => x.Drv).Select(g => new SpeedRow(g.Key, g.Count(), Math.Round(g.Sum(x => x.F.Km)),
            g.Max(x => x.F.Speed?.TopKmh), Math.Round(g.Sum(x => x.F.OverSpeedMin), 1),
            Math.Round(g.Sum(x => x.F.Speed?.Bands is { Length: > 0 } b ? b[^1] : 0), 1),
            g.Sum(x => x.F.HarshBrakes), g.Sum(x => x.F.HarshAccels), Math.Round(g.Sum(x => x.F.NightMin)))).ToList();
    }

    public record Perf(Guid Id, string Name, int Days, int Visited, int Collected, int OnTime, int WithOutcome, int Late, double? AvgMinutes,
        int Items, decimal ValueAed, double Km, double Litres, decimal FuelAed, double? KmPerL, double OverSpeedPer100, double HarshPer100,
        double BrakesPer100, double AccelsPer100, double IdlePct, double NightPct, double? CollectedPct, double? OnTimePct, int? Score,
        Dictionary<string, int?> Parts, int Fines, decimal FinesAed, int BlackPoints,
        // v0.15.7: speed and a clear donor count
        double? TopKmh = null, DateTime? TopUtc = null, double? TopLat = null, double? TopLng = null, double[]? Bands = null,
        double OverLimitMin = 0, bool RoadLimits = false, bool LimitsPending = false, int Assigned = 0, int NotCollected = 0, int Open = 0, int Timed = 0,
        double? TrackerKm = null, int TrackerSpeeding = 0, double? TrackerTopKmh = null, double? TrackerIdlePct = null, int Violations = 0, int ViolationPoints = 0,
        double EffortPerDay = 0, int HardVisits = 0, bool FewVisits = false, int NotCounted = 0, bool EffortKnown = false, int? RawScore = null);

    private async Task<Dictionary<Guid, (List<FleetDay> days, List<DayFacts> facts, List<FleetJob> jobs, List<FleetItem> items, List<FleetFine> fines)>> LoadAsync(
        List<Guid> drivers, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var fu = from.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = to.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var days = await db.FleetDays.AsNoTracking().Where(d => drivers.Contains(d.DriverId) && d.StartUtc >= fu && d.StartUtc < tu).ToListAsync(ct);
        var dayIds = days.Select(d => d.Id).ToList();
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.DayId != null && dayIds.Contains(j.DayId.Value)).ToListAsync(ct);
        var jobIds = jobs.Select(j => j.Id).ToList();
        var items = await db.FleetItems.AsNoTracking().Where(i => jobIds.Contains(i.JobId)).ToListAsync(ct);
        var fines = await db.FleetFines.AsNoTracking().Where(f => f.Status == "Confirmed" && f.DriverId != null && drivers.Contains(f.DriverId.Value)
            && (f.OccurredUtc ?? f.CreatedUtc) >= fu && (f.OccurredUtc ?? f.CreatedUtc) < tu).ToListAsync(ct);
        var facts = new Dictionary<Guid, DayFacts>();
        foreach (var d in days) facts[d.Id] = await FactsAsync(d, ct);
        return drivers.ToDictionary(id => id, id =>
        {
            var dd = days.Where(d => d.DriverId == id).ToList();
            var ids = dd.Select(d => d.Id).ToHashSet();
            var jj = jobs.Where(j => ids.Contains(j.DayId!.Value)).ToList();
            var ji = jj.Select(j => j.Id).ToHashSet();
            return (dd, dd.Select(d => facts[d.Id]).ToList(), jj, items.Where(i => ji.Contains(i.JobId)).ToList(), fines.Where(f => f.DriverId == id).ToList());
        });
    }

    private static Perf Compute(Guid id, string name, List<FleetDay> days, List<DayFacts> facts, List<FleetJob> jobs, List<FleetItem> items, List<FleetFine> fines, double? fleetKmPerL, double? care = null, int vioCount = 0, int vioPoints = 0)
    {
        var visited = jobs.Where(j => j.ArrivedUtc != null || j.Status is FleetJobStatus.Collected or FleetJobStatus.Rejected or FleetJobStatus.NotAvailable).ToList();
        var outcome = jobs.Where(j => j.Status is FleetJobStatus.Collected or FleetJobStatus.Rejected or FleetJobStatus.NotAvailable or FleetJobStatus.Rescheduled).ToList();
        var collected = jobs.Count(j => j.Status == FleetJobStatus.Collected);
        // v0.17.52: the van's GPS tracker arrival at the donor when there is one (the real time), otherwise the driver's tap
        // v0.17.85 (agreed 31 Dec 2026): on time = reached by the time the donor could really be reached - the office's order, the
        // drive, the work at the donors before (and their waiting), a donor added later by the office from then on - never before
        // the fleet's late time. A donor not ready, moved or cancelled without a visit is not counted.
        var due = DueTimes(days, jobs, items);
        bool OnTime(FleetJob j) => (j.TrackerArrivedUtc ?? j.ArrivedUtc) is DateTime a && due.TryGetValue(j.Id, out var dd) && a <= dd;
        var timed = jobs.Where(j => j.ArrivedUtc != null || j.TrackerArrivedUtc != null
            || (j.Status == FleetJobStatus.Pending && due.TryGetValue(j.Id, out var dd2) && DateTime.UtcNow > dd2)).ToList();
        var notCounted = jobs.Count(j => j.ArrivedUtc == null && j.TrackerArrivedUtc == null && j.Status is FleetJobStatus.NotAvailable or FleetJobStatus.Rescheduled or FleetJobStatus.Cancelled);
        var onTime = timed.Count(OnTime);
        var mins = jobs.Where(j => j.ArrivedUtc != null && j.DoneUtc != null).Select(j => (j.DoneUtc!.Value - j.ArrivedUtc!.Value).TotalMinutes).Where(m => m is > 0 and < 600).ToList();
        var good = items.Where(i => i.Condition != ItemCondition.Rejected).ToList();
        var km = facts.Sum(f => f.Km); var litres = facts.Sum(f => f.Litres ?? 0); var fuel = facts.Sum(f => f.FuelAed ?? 0);
        var kmL = litres > 1 ? km / litres : (double?)null;
        // v0.17.85: phone driving behaviour only from days without a working tracker
        var pf = facts.Where(f => !f.Tracked).ToList(); var pKm = pf.Sum(f => f.Km);
        var per100 = pKm > 5 ? 100 / pKm : 0;
        var drive = pf.Sum(f => f.DrivingMin); var idle = pf.Sum(f => f.IdleMin);
        var os = pf.Sum(f => f.OverSpeedMin) * per100; var hb = pf.Sum(f => f.HarshBrakes) * per100; var ha = pf.Sum(f => f.HarshAccels) * per100;
        var topDay = facts.Where(x => x.Speed?.TopKmh != null).MaxBy(x => x.Speed!.TopKmh);
        var idlePct = drive + idle > 0 ? 100 * idle / (drive + idle) : 0; var nightPct = drive > 0 ? 100 * facts.Sum(f => f.NightMin) / drive : 0;
        double? colPct = outcome.Count > 0 ? 100.0 * collected / outcome.Count : null;
        double? onPct = timed.Count > 0 ? 100.0 * onTime / timed.Count : null;
        // score (agreed 23 Dec 2026): on time 30%, collected 25%, driving behaviour 25%, fuel use 15%, road fines 5%
        // (a part with no data is left out and the rest re-weighted). Fines: 100 with none, minus 20 a fine and 5 a black point.
        double? driving = pKm > 5 ? Math.Clamp(100 - (os * 2 + (hb + ha) * 10 + idlePct * 0.5), 0, 100) : null;
        // v0.17.49 (agreed 29 Dec 2026): the van's GPS tracker (Falcon) - speeding alerts per 100 km and engine idling - is half of the driving part
        var tDays = days.Where(d => d.TrackerKm is > 0).ToList();
        var tKm = tDays.Sum(d => d.TrackerKm ?? 0); var tSpeed = tDays.Sum(d => d.TrackerSpeeding ?? 0);
        var tIdle = tDays.Sum(d => d.TrackerIdleMin ?? 0); var tRun = tDays.Sum(d => d.TrackerRunMin ?? 0);
        double? trackerDriving = tKm > 5 ? Math.Clamp(100 - tSpeed * 100 / tKm * 5 - (tRun + tIdle > 0 ? 100 * tIdle / (tRun + tIdle) : 0) * 0.5
            - vioPoints * 100.0 / Math.Max(tKm, km) * 0.5, 0, 100) : null;   // v0.17.52: Falcon violation points per 100 km
        if (trackerDriving is double td) driving = driving is double dv ? (dv * pKm + td * tKm) / Math.Max(1, pKm + tKm) : td;   // v0.17.85: by km driven
        double? fuelPart = kmL is double k && fleetKmPerL is double fl && fl > 0 ? Math.Clamp((k / fl - 0.6) / 0.4 * 100, 0, 100) : null;
        double? finesPart = days.Count > 0 ? Math.Clamp(100 - fines.Count * 20 - fines.Sum(f => f.BlackPoints) * 5, 0, 100) : null;
        double? carePart = days.Count > 0 ? care ?? 100 : null;
        // v0.17.85: the work done at the donors (items, taking apart, the place) - compared with the fleet afterwards (Fair)
        var colJobs = jobs.Where(j => j.Status == FleetJobStatus.Collected).ToList();
        var effortDay = days.Count > 0 ? colJobs.Sum(j => LoadingEffort.Expected(j, items) ?? 0) / days.Count : 0;
        var hardVisits = colJobs.Count(j => LoadingEffort.HardPlace(j.PlaceKind ?? j.SiteKind));
        var effortKnown = days.Count > 0 && (colJobs.Count == 0 || colJobs.Any(j => LoadingEffort.Expected(j, items) != null) || !items.Any(i => colJobs.Any(j => j.Id == i.JobId) && i.Condition != ItemCondition.Rejected));
        var parts = new (double? v, double w, string k)[] { (onPct, W["onTime"], "onTime"), (colPct, W["collected"], "collected"), (driving, W["driving"], "driving"), (null, W["workload"], "workload"),
            (fuelPart, W["fuel"], "fuel"), (finesPart, W["fines"], "fines"), (carePart, W["care"], "care") };
        var wsum = parts.Where(p => p.v != null).Sum(p => p.w);
        int? score = wsum > 0 ? (int)Math.Round(parts.Where(p => p.v != null).Sum(p => p.v!.Value * p.w) / wsum) : null;
        return new Perf(id, name, days.Count, visited.Count, collected, onTime, outcome.Count, timed.Count - onTime, mins.Count > 0 ? Math.Round(mins.Average()) : null,
            good.Sum(i => i.Count), good.Sum(i => (i.UnitValueLowAed ?? 0) * i.Count), Math.Round(km), Math.Round(litres, 1), fuel, kmL is null ? null : Math.Round(kmL.Value, 1),
            Math.Round(os, 1), Math.Round(hb + ha, 2), Math.Round(hb, 2), Math.Round(ha, 2), Math.Round(idlePct, 1), Math.Round(nightPct, 1),
            colPct is null ? null : Math.Round(colPct.Value), onPct is null ? null : Math.Round(onPct.Value), score,
            parts.ToDictionary(p => p.k, p => p.v is null ? (int?)null : (int)Math.Round(p.v.Value)), fines.Count, fines.Sum(f => f.AmountAed ?? 0), fines.Sum(f => f.BlackPoints))
        {
            TopKmh = topDay?.Speed?.TopKmh, TopUtc = topDay?.Speed?.TopUtc, TopLat = topDay?.Speed?.TopLat, TopLng = topDay?.Speed?.TopLng,
            Bands = Enumerable.Range(0, 5).Select(b => Math.Round(facts.Sum(x => x.Speed?.Bands[b] ?? 0), 1)).ToArray(),
            OverLimitMin = Math.Round(facts.Sum(x => x.Speed?.OverLimitMin ?? 0), 1), RoadLimits = facts.Any(x => x.Speed?.RoadLimits == true),
            TrackerKm = tKm > 0 ? Math.Round(tKm) : null, TrackerSpeeding = tSpeed, TrackerTopKmh = tDays.Max(d => d.TrackerMaxKmh),
            TrackerIdlePct = tRun + tIdle > 0 ? Math.Round(100 * tIdle / (tRun + tIdle)) : null, Violations = vioCount, ViolationPoints = vioPoints,
            LimitsPending = facts.Any(x => (x.Speed?.LimitsMissing ?? 0) > 0),
            Assigned = jobs.Count, NotCollected = outcome.Count - collected, Open = jobs.Count - outcome.Count, Timed = timed.Count,
            EffortPerDay = Math.Round(effortDay), HardVisits = hardVisits, NotCounted = notCounted, EffortKnown = effortKnown,
        };
    }

    /// <summary>v0.17.85 (agreed 31 Dec 2026): on time 20, collected 20, safe driving 20, work done 15, fuel 10, fines 5, vehicle care 10.</summary>
    public static readonly Dictionary<string, double> W = new() { ["onTime"] = .18, ["collected"] = .18, ["driving"] = .18, ["workload"] = .13, ["fuel"] = .09, ["fines"] = .04, ["care"] = .10, ["rating"] = .10 };   // v0.17.86: manager's rating 10%

    /// <summary>v0.17.86: the star rating (fleet work, 1-5 → 20-100) of each person in the period (average when rated more than once).</summary>
    internal static async Task<Dictionary<Guid, int>> RatingsAsync(AppDbContext db, List<Guid> ids, DateOnly f, DateOnly t, CancellationToken ct)
    {
        var m0 = new DateOnly(f.Year, f.Month, 1);
        var rows = await db.WorkLogs.AsNoTracking().Where(l => l.Key == "rating" && l.JobRoleId == null && ids.Contains(l.EmployeeId) && l.Date >= m0 && l.Date <= t).ToListAsync(ct);
        return rows.GroupBy(l => l.EmployeeId).ToDictionary(g => g.Key, g => (int)Math.Round(g.Average(l => (double)l.Value) * 20));
    }
    /// <summary>Under this many donors the score is pulled towards the fleet average and marked "too few visits to judge".</summary>
    public const int FewVisits = 10;
    /// <summary>v0.17.86 (31 Dec 2026): under this many donors there is no score and no rank - one good visit is not a month's work.</summary>
    public const int MinDonors = 5;
    /// <summary>How strongly a small number of visits is pulled towards the average (as if this many average visits were added).</summary>
    public const double Shrink = 5;
    public static double? Shrunk(double? v, int n, double? avg) => v is double x && avg is double a ? (x * n + a * Shrink) / (n + Shrink) : v;

    /// <summary>The fleet comparison (v0.17.85): work done against the fleet's average day, small numbers pulled towards the
    /// fleet's average, and the score worked out again.</summary>
    internal static List<Perf> Fair(List<Perf> all)
    {
        var effAvg = all.Where(x => x.EffortPerDay > 0).Select(x => x.EffortPerDay).DefaultIfEmpty().Average();
        var totAvg = all.Where(x => x.EffortPerDay > 0).Select(x => x.EffortPerDay * x.Days).DefaultIfEmpty().Average();
        var tTot = all.Sum(x => x.Timed); double? onAvg = tTot > 0 ? 100.0 * all.Sum(x => x.OnTime) / tTot : null;
        var oTot = all.Sum(x => x.WithOutcome); double? colAvg = oTot > 0 ? 100.0 * all.Sum(x => x.Collected) / oTot : null;
        all = all.Select(p =>
        {
            if (p.Days == 0) return p;
            var parts = new Dictionary<string, double?>(p.Parts.ToDictionary(k => k.Key, k => (double?)k.Value));
            parts["onTime"] = Shrunk(p.OnTimePct, p.Timed, onAvg);
            parts["collected"] = Shrunk(p.CollectedPct, p.WithOutcome, colAvg);
            // v0.17.86: little work done is low work done (not "no data")
            // v0.17.86 (asked 31 Dec 2026): compared with the other drivers - half how much work a day, half how much work in the period
            parts["workload"] = effAvg > 0 && totAvg > 0 && p.EffortKnown
                ? (Math.Clamp(p.EffortPerDay / effAvg * 75, 0, 100) + Math.Clamp(p.EffortPerDay * p.Days / totAvg * 75, 0, 100)) / 2 : null;
            var ws = parts.Where(x => x.Value != null && W.ContainsKey(x.Key)).Sum(x => W[x.Key]);
            int? score = ws > 0 ? (int)Math.Round(parts.Where(x => x.Value != null && W.ContainsKey(x.Key)).Sum(x => x.Value!.Value * W[x.Key]) / ws) : null;
            return p with { Score = score, RawScore = score, Parts = parts.ToDictionary(x => x.Key, x => x.Value is null ? (int?)null : (int)Math.Round(x.Value.Value)), FewVisits = Donors(p) < FewVisits };
        }).ToList();
        // v0.17.86 (asked 31 Dec 2026): no score under 5 donors; 5-9 donors pulled towards the score of the drivers with a full month's work
        var full = all.Where(x => x.Score != null && Donors(x) >= FewVisits).Select(x => (double)x.Score!.Value).ToList();
        double? avgScore = full.Count > 0 ? full.Average() : null;
        return all.Select(p => Donors(p) < MinDonors ? p with { Score = null }
            : Donors(p) < FewVisits && p.Score is int sc && avgScore is double av ? p with { Score = (int)Math.Round((sc * Donors(p) + av * Shrink) / (Donors(p) + Shrink)) } : p).ToList();
    }
    public static int Donors(Perf p) => Math.Max(p.Timed, p.WithOutcome);

    /// <summary>v0.17.85: by when each donor of a day could really be reached (UTC).</summary>
    internal static Dictionary<Guid, DateTime> DueTimes(List<FleetDay> days, List<FleetJob> jobs, List<FleetItem> items)
    {
        var due = new Dictionary<Guid, DateTime>();
        foreach (var d in days)
        {
            var t = d.StartUtc; (double Lat, double Lng)? at = null;
            foreach (var j in jobs.Where(j => j.DayId == d.Id).OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc))
            {
                var start = j.AssignedUtc is DateTime au && au > t ? au : t;      // given to the van later by the office
                var drive = j.LegPlannedMinutes is double lp && lp > 0 ? lp
                    : at is not null && j.Lat is double la && j.Lng is double lo ? GeoMath.HaversineKm(at.Value.Lat, at.Value.Lng, la, lo) * 1.35 / 32 * 60 + 3 : 20;
                var reach = start.AddMinutes(Math.Min(drive, 120));
                var late = j.Date.ToDateTime(LateAt).AddHours(-4);
                due[j.Id] = reach.AddMinutes(30) > late ? reach.AddMinutes(30) : late;
                var visited = j.ArrivedUtc != null || j.TrackerArrivedUtc != null;
                if (visited)
                {
                    var work = j.ExpectedLoadMin ?? LoadingEffort.Expected(j, items) ?? 25;
                    var wait = j.ArrivedUtc is DateTime ar && j.LoadingUtc is DateTime lu && lu > ar ? Math.Min(120, (lu - ar).TotalMinutes) : 0;
                    t = reach.AddMinutes(Math.Min(240, work) + wait);
                }
                else t = reach;
                if (j.Lat is double la2 && j.Lng is double lo2) at = (la2, lo2);
            }
        }
        return due;
    }

    internal static (DateOnly from, DateOnly to) Period(string? from, string? to)
    {
        var t = DateOnly.TryParse(to, out var td) ? td : Today();
        var f = DateOnly.TryParse(from, out var fd) ? fd : new DateOnly(t.Year, t.Month, 1);
        return (f, t);
    }

    internal Task<List<Perf>> AllAsync(DateOnly f, DateOnly t, CancellationToken ct, bool force = false) =>
        PerfCache.GetAsync("drivers", f, t, () => AllCoreAsync(f, t, CancellationToken.None), force);   // v0.17.29: kept for a short while

    private async Task<List<Perf>> AllCoreAsync(DateOnly f, DateOnly t, CancellationToken ct)
    {
        var drivers = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Driver).Select(e => new { e.Id, e.FullName }).ToListAsync(ct);
        var data = await LoadAsync(drivers.Select(d => d.Id).ToList(), f, t, ct);
        var fkm = data.Values.SelectMany(v => v.facts).Sum(x => x.Km); var fl = data.Values.SelectMany(v => v.facts).Sum(x => x.Litres ?? 0);
        double? fleetKmL = fl > 1 ? fkm / fl : null;
        var care = await VehicleCareController.CareAsync(db, f, t, ct);
        // v0.17.52: tracker driving violations (Falcon Eco Driving) on the person who drove
        var fu = f.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = t.ToDateTime(TimeOnly.MinValue).AddDays(1).AddHours(-4);
        var vio = (await db.FalconViolations.AsNoTracking().Where(v => v.DriverId != null && v.Utc >= fu && v.Utc < tu).Select(v => new { v.DriverId, v.Points, v.Kind }).ToListAsync(ct))
            .GroupBy(v => v.DriverId!.Value).ToDictionary(g => g.Key, g => (Count: g.Count(), Points: g.Sum(x => x.Points)));
        var rated = await RatingsAsync(db, drivers.Select(d => d.Id).ToList(), f, t, ct);
        return Fair(drivers.Select(d => { var x = data[d.Id]; var vv = vio.GetValueOrDefault(d.Id); return Compute(d.Id, d.FullName, x.days, x.facts, x.jobs, x.items, x.fines, fleetKmL, care.TryGetValue(d.Id, out var c) ? c.Points : null, vv.Count, vv.Points); }).Select(p => rated.TryGetValue(p.Id, out var rr) && p.Days > 0 ? p with { Parts = new Dictionary<string, int?>(p.Parts) { ["rating"] = rr } } : p).ToList());
    }

    internal static object FleetAverage(List<Perf> all)
    {
        var w = all.Where(p => p.Km > 5).ToList();
        double Avg(Func<Perf, double> f) => w.Count > 0 ? Math.Round(w.Average(f), 2) : 0;
        var km = all.Sum(p => p.Km); var l = all.Sum(p => p.Litres);
        return new { overSpeedPer100 = Avg(p => p.OverSpeedPer100), brakesPer100 = Avg(p => p.BrakesPer100), accelsPer100 = Avg(p => p.AccelsPer100),
            idlePct = Avg(p => p.IdlePct), nightPct = Avg(p => p.NightPct),
            topKmh = w.Where(p => p.TopKmh != null).Select(p => p.TopKmh!.Value).DefaultIfEmpty().Average() is var tk && tk > 0 ? Math.Round(tk) : (double?)null,
            overLimitPer100 = Avg(p => p.Km > 5 ? p.OverLimitMin * 100 / p.Km : 0),
            harshPer100 = Avg(p => p.HarshPer100), kmPerL = l > 1 ? Math.Round(km / l, 1) : (double?)null,
            onTimePct = all.Where(p => p.OnTimePct != null).Select(p => p.OnTimePct!.Value).DefaultIfEmpty().Average(),
            collectedPct = all.Where(p => p.CollectedPct != null).Select(p => p.CollectedPct!.Value).DefaultIfEmpty().Average() };
    }

    [HttpGet("performance")]
    public async Task<IActionResult> Performance([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        if (!IsOffice(await MeAsync(ct))) return Forbid();
        var (f, t) = Period(from, to);
        var all = await AllAsync(f, t, ct);
        return Ok(new { from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), drivers = all.OrderByDescending(p => p.Score ?? -1).ThenBy(p => p.Name), fleet = FleetAverage(all) });
    }

    [HttpGet("performance/{id:guid}")]
    public async Task<IActionResult> Driver(Guid id, [FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        if (!IsOffice(await MeAsync(ct))) return Forbid();
        return await DriverReportAsync(id, from, to, ct);
    }

    /// <summary>v0.16: also used for "My performance" (the driver himself) and Tarahum AI.</summary>
    internal async Task<IActionResult> DriverReportAsync(Guid id, string? from, string? to, CancellationToken ct)
    {
        var (f, t) = Period(from, to);
        var all = await AllAsync(f, t, ct);
        var me = all.FirstOrDefault(p => p.Id == id);
        if (me is null) return NotFound();
        var emp = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == id, ct);
        // score over the last 6 months
        var trend = new List<object>();
        for (var k = 5; k >= 0; k--)
        {
            var m0 = new DateOnly(t.Year, t.Month, 1).AddMonths(-k); var m1 = m0.AddMonths(1).AddDays(-1);
            var allM = await AllAsync(m0, m1, ct);
            var p = allM.FirstOrDefault(x => x.Id == id);
            trend.Add(new { month = m0.ToString("yyyy-MM"), score = p?.Score, days = p?.Days ?? 0 });
        }
        var data = await LoadAsync(new() { id }, f, t, ct);
        var (days, facts, jobs, items, fines) = data[id];
        var vans = days.Select(d => d.VehicleId).Distinct().ToList();
        var plates = await db.FleetVehicles.AsNoTracking().Where(v => vans.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.PlateNo, ct);
        var history = days.OrderByDescending(d => d.StartUtc).Select(d =>
        {
            var fx = facts.First(x => x.DayId == d.Id); var jj = jobs.Where(j => j.DayId == d.Id).ToList();
            return new
            {
                d.Id, date = fx.Date.ToString("yyyy-MM-dd"), van = plates.GetValueOrDefault(d.VehicleId), km = Math.Round(fx.Km), litres = fx.Litres, fuelAed = fx.FuelAed,
                donors = jj.Count, collected = jj.Count(j => j.Status == FleetJobStatus.Collected),
                late = jj.Count(j => j.ArrivedUtc is DateTime a ? TimeOnly.FromDateTime(a.AddHours(4)) > LateAt : j.Status == FleetJobStatus.Pending),
                overSpeedMin = Math.Round(fx.OverSpeedMin, 1), harsh = fx.HarshBrakes + fx.HarshAccels, status = d.Status.ToString(),
                topKmh = fx.Speed?.TopKmh, topUtc = fx.Speed?.TopUtc,
            };
        });
        var fleet = FleetAverage(all);
        return Ok(new { from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), driver = me, since = (string?)null,
            usualVan = days.GroupBy(d => d.VehicleId).OrderByDescending(g => g.Count()).Select(g => plates.GetValueOrDefault(g.Key)).FirstOrDefault(),
            fleet, trend, history, summary = Summary(me, all, trend.Cast<dynamic>().Select(x => (int?)x.score).ToList()),
            fines = fines.OrderByDescending(f => f.OccurredUtc).Select(f => new { f.Id, f.FineNo, occurred = f.OccurredUtc, f.Place, f.Violation, f.AmountAed, f.BlackPoints, f.Source, hasPhoto = f.PhotoPath != null }) });
    }

    // ================================================================== helpers (labourers)
    // v0.15.8 score (agreed 25 Dec 2026): loading speed against Tarahum AI's expected time 35%, effort (weight, big items,
    // taking apart, hard places) 20%, attendance 20%, ratings 25% (driver's end-of-day and supervisor's monthly; either
    // alone when the other is missing). Waiting for the donor is never counted.
    public record HelperPerf(Guid Id, string Name, int Days, int WorkingDays, double? AttendancePct, double? MinPerItem, double? CollectedPct,
        int Donors, int Collected, int Items, double? DriverRating, double? SupervisorRating, int? Score, Dictionary<string, int?> Parts,
        double? SpeedPct = null, double ExpectedMin = 0, double ActualMin = 0, int VisitsMeasured = 0, int VisitsWaiting = 0, double EffortPerDay = 0,
        double Kg = 0, int HeavyPieces = 0, int TakenApart = 0, int HardPlaces = 0, double WaitMin = 0, Dictionary<string, int>? Places = null);

    private static double RateScore(int r) => r switch { 3 => 100, 2 => 65, _ => 25 };

    /// <summary>A helper can be put on two vans the same day by mistake: he is counted once, on the van that did the work.</summary>
    private static List<FleetDay> OnePerDate(IEnumerable<FleetDay> days, List<FleetJob> jobs) => days
        .GroupBy(d => DateOnly.FromDateTime(d.StartUtc.AddHours(4)))
        .Select(g => g.OrderByDescending(d => jobs.Count(j => j.DayId == d.Id && j.Status == FleetJobStatus.Collected))
            .ThenByDescending(d => jobs.Count(j => j.DayId == d.Id)).ThenBy(d => d.StartUtc).First()).ToList();

    internal Task<List<HelperPerf>> HelpersAsync(DateOnly from, DateOnly to, CancellationToken ct, bool force = false) =>
        PerfCache.GetAsync("helpers", from, to, () => HelpersCoreAsync(from, to, CancellationToken.None), force);

    private async Task<List<HelperPerf>> HelpersCoreAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var helpers = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Helper).Select(e => new { e.Id, e.FullName }).ToListAsync(ct);
        var fu = from.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = to.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var days = await db.FleetDays.AsNoTracking().Where(d => d.StartUtc >= fu && d.StartUtc < tu).ToListAsync(ct);
        var workDates = days.Select(d => DateOnly.FromDateTime(d.StartUtc.AddHours(4))).Distinct().Count();
        var dayIds = days.Select(d => d.Id).ToList();
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.DayId != null && dayIds.Contains(j.DayId.Value)).ToListAsync(ct);
        var jobIds = jobs.Select(j => j.Id).ToList();
        var items = await db.FleetItems.AsNoTracking().Where(i => jobIds.Contains(i.JobId) && i.Condition != ItemCondition.Rejected).ToListAsync(ct);
        var hIds = helpers.Select(h => h.Id).ToList();
        // v0.17.85: warehouse staff are not judged on van attendance (their warehouse days count in their own score)
        var whRole = await db.JobRoles.AsNoTracking().Where(r => r.Name == WorkService.WarehouseRole).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        var whStaff = whRole is null ? new HashSet<Guid>() : (await db.JobAssignments.AsNoTracking().Where(a => a.JobRoleId == whRole && (a.From == null || a.From <= to) && (a.To == null || a.To >= from))
            .Select(a => a.EmployeeId).ToListAsync(ct)).ToHashSet();
        var months = Enumerable.Range(0, 1 + (to.Year - from.Year) * 12 + to.Month - from.Month).Select(k => new DateOnly(from.Year, from.Month, 1).AddMonths(k).ToString("yyyy-MM")).ToList();
        var ratings = await db.FleetHelperRatings.AsNoTracking().Where(r => hIds.Contains(r.HelperId) && ((r.DayId != null && dayIds.Contains(r.DayId.Value)) || (r.Month != null && months.Contains(r.Month)))).ToListAsync(ct);
        var raw = helpers.Select(h =>
        {
            var hd = OnePerDate(days.Where(d => d.Helper1Id == h.Id || d.Helper2Id == h.Id), jobs);
            var ids = hd.Select(d => d.Id).ToHashSet();
            var hj = jobs.Where(j => ids.Contains(j.DayId!.Value)).ToList();
            var collectedJobs = hj.Where(j => j.Status == FleetJobStatus.Collected).ToList();
            double exp = 0, act = 0; int measured = 0, waiting = 0;
            foreach (var j in collectedJobs)
            {
                var e = LoadingEffort.Expected(j, items); var a = LoadingEffort.Actual(j);
                if (e is null) { waiting++; continue; }
                if (a is null || e <= 0) continue;
                exp += e.Value; act += a.Value; measured++;
            }
            var cj = collectedJobs.Select(j => j.Id).ToHashSet();
            var mine = items.Where(i => cj.Contains(i.JobId)).ToList();
            var effort = collectedJobs.Sum(j => LoadingEffort.Expected(j, items) ?? 0);
            var wait = collectedJobs.Where(j => j.ArrivedUtc != null && j.LoadingUtc != null && j.LoadingUtc > j.ArrivedUtc).Sum(j => Math.Min(120, (j.LoadingUtc!.Value - j.ArrivedUtc!.Value).TotalMinutes));
            return (h, hd, hj, exp, act, measured, waiting, effortPerDay: hd.Count > 0 ? effort / hd.Count : 0, mine, wait,
                places: collectedJobs.Where(j => (j.PlaceKind ?? j.SiteKind) != null).GroupBy(j => j.PlaceKind ?? j.SiteKind!).ToDictionary(g => g.Key, g => g.Count()));
        }).ToList();
        var effAvg = raw.Where(x => x.effortPerDay > 0).Select(x => x.effortPerDay).DefaultIfEmpty().Average();
        // v0.17.85: a helper with few measured visits is pulled towards the team's loading speed
        var totAvg = raw.Where(x => x.effortPerDay > 0).Select(x => x.effortPerDay * x.hd.Count).DefaultIfEmpty().Average();
        var eTot = raw.Sum(x => x.exp); var aTot = raw.Sum(x => x.act);
        double? loadAvg = aTot > 0 ? Math.Clamp(eTot / aTot * 100, 0, 100) : null;
        var care = await VehicleCareController.CareAsync(db, from, to, ct);
        return raw.Select(x =>
        {
            var outcome = x.hj.Where(j => j.Status is FleetJobStatus.Collected or FleetJobStatus.Rejected or FleetJobStatus.NotAvailable or FleetJobStatus.Rescheduled).ToList();
            var col = x.hj.Count(j => j.Status == FleetJobStatus.Collected);
            double? colPct = outcome.Count > 0 ? 100.0 * col / outcome.Count : null;
            var dates = x.hd.Count;
            double? att = workDates > 0 && !whStaff.Contains(x.h.Id) ? Math.Min(100, 100.0 * dates / workDates) : null;
            double? speedPct = x.measured > 0 && x.act > 0 ? x.exp / x.act * 100 : null;
            double? load = speedPct is double sp ? Shrunk(Math.Clamp(sp, 0, 100), x.measured, loadAvg) : null;
            // v0.17.86: compared with the other helpers - half how much work a day, half how much work in the period
            double? eff = effAvg > 0 && totAvg > 0 && x.hd.Count > 0 && !whStaff.Contains(x.h.Id)
                ? (Math.Clamp(x.effortPerDay / effAvg * 75, 0, 100) + Math.Clamp(x.effortPerDay * x.hd.Count / totAvg * 75, 0, 100)) / 2 : null;
            var dr = ratings.Where(r => r.HelperId == x.h.Id && r.Source == "Driver").Select(r => RateScore(r.Rating)).ToList();
            var sr = ratings.Where(r => r.HelperId == x.h.Id && r.Source == "Supervisor").Select(r => RateScore(r.Rating)).ToList();
            double? drv = dr.Count > 0 ? dr.Average() : null, sup = sr.Count > 0 ? sr.Average() : null;
            double? rating = drv is not null && sup is not null ? (drv + sup) / 2 : drv ?? sup;
            // v0.16.5 (agreed 25 Dec 2026): loading 30, effort 20, attendance 15, ratings 25, vehicle care 10
            double? carePart = x.hd.Count > 0 ? (care.TryGetValue(x.h.Id, out var cc) ? cc.Points : 100) : null;
            var parts = new (double? v, double w, string k)[] { (load, .30, "loading"), (eff, .20, "effort"), (att, .15, "attendance"), (rating, .25, "rating"), (carePart, .10, "care") };
            var ws = parts.Where(p => p.v != null).Sum(p => p.w);
            int? score = x.hd.Count > 0 && ws > 0 && col >= MinDonors ? (int)Math.Round(parts.Where(p => p.v != null).Sum(p => p.v!.Value * p.w) / ws) : null;
            var pieces = x.mine.Sum(i => i.Count);
            var loadMin = x.hj.Where(j => j.Status == FleetJobStatus.Collected).Sum(j => LoadingEffort.Actual(j) ?? 0);
            return new HelperPerf(x.h.Id, x.h.FullName, dates, workDates, att is null ? null : Math.Round(att.Value), pieces > 0 && loadMin > 0 ? Math.Round(loadMin / pieces, 1) : null,
                colPct is null ? null : Math.Round(colPct.Value), x.hj.Count, col, pieces,
                drv is null ? null : Math.Round(drv.Value), sup is null ? null : Math.Round(sup.Value), score,
                parts.ToDictionary(p => p.k, p => p.v is null ? (int?)null : (int)Math.Round(p.v.Value)))
            {
                SpeedPct = speedPct is null ? null : Math.Round(speedPct.Value), ExpectedMin = Math.Round(x.exp), ActualMin = Math.Round(x.act), VisitsMeasured = x.measured,
                VisitsWaiting = x.waiting, EffortPerDay = Math.Round(x.effortPerDay), Kg = Math.Round(x.mine.Sum(i => (i.WeightKg ?? 0) * i.Count)),
                HeavyPieces = x.mine.Where(i => i.WeightKg >= 40 || i.Carriers >= 2).Sum(i => i.Count), TakenApart = x.mine.Where(i => i.Dismantle == "yes").Sum(i => i.Count),
                HardPlaces = x.hj.Count(j => j.Status == FleetJobStatus.Collected && LoadingEffort.HardPlace(j.PlaceKind ?? j.SiteKind)), WaitMin = Math.Round(x.wait), Places = x.places,
            };
        }).ToList();
    }

    [HttpGet("helpers-performance")]
    public async Task<IActionResult> Helpers([FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        if (!IsOffice(await MeAsync(ct))) return Forbid();
        var (f, t) = Period(from, to);
        var all = await HelpersAsync(f, t, ct);
        return Ok(new { from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), helpers = all.OrderByDescending(p => p.Score ?? -1).ThenBy(p => p.Name),
            avgMinPerItem = all.Where(p => p.MinPerItem != null).Select(p => p.MinPerItem!.Value).DefaultIfEmpty().Average() });
    }

    [HttpGet("helpers-performance/{id:guid}")]
    public async Task<IActionResult> Helper(Guid id, [FromQuery] string? from, [FromQuery] string? to, CancellationToken ct)
    {
        if (!IsOffice(await MeAsync(ct))) return Forbid();
        return await HelperReportAsync(id, from, to, ct);
    }

    /// <summary>v0.16: also used for "My performance" (the helper himself) and Tarahum AI.</summary>
    internal async Task<IActionResult> HelperReportAsync(Guid id, string? from, string? to, CancellationToken ct)
    {
        var (f, t) = Period(from, to);
        var all = await HelpersAsync(f, t, ct);
        var me = all.FirstOrDefault(p => p.Id == id);
        if (me is null) return NotFound();
        var trend = new List<object>();
        for (var k = 5; k >= 0; k--)
        {
            var m0 = new DateOnly(t.Year, t.Month, 1).AddMonths(-k); var m1 = m0.AddMonths(1).AddDays(-1);
            var p = (await HelpersAsync(m0, m1, ct)).FirstOrDefault(x => x.Id == id);
            trend.Add(new { month = m0.ToString("yyyy-MM"), score = p?.Score, days = p?.Days ?? 0 });
        }
        var fu = f.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = t.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var days0 = await db.FleetDays.AsNoTracking().Where(d => (d.Helper1Id == id || d.Helper2Id == id) && d.StartUtc >= fu && d.StartUtc < tu).ToListAsync(ct);
        var d0 = days0.Select(d => d.Id).ToList();
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.DayId != null && d0.Contains(j.DayId.Value)).ToListAsync(ct);
        var days = OnePerDate(days0, jobs).OrderByDescending(d => d.StartUtc).ToList();
        var dIds = days.Select(d => d.Id).ToList();
        jobs = jobs.Where(j => dIds.Contains(j.DayId!.Value)).ToList();
        var jIds = jobs.Select(j => j.Id).ToList();
        var its = await db.FleetItems.AsNoTracking().Where(i => jIds.Contains(i.JobId) && i.Condition != ItemCondition.Rejected).ToListAsync(ct);
        var rates = await db.FleetHelperRatings.AsNoTracking().Where(r => r.HelperId == id && ((r.DayId != null && dIds.Contains(r.DayId.Value)) || r.Source == "Supervisor")).ToListAsync(ct);
        var people = days.Select(d => d.DriverId).Distinct().ToList();
        var names = await db.Employees.AsNoTracking().Where(e => people.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var vans = days.Select(d => d.VehicleId).Distinct().ToList();
        var plates = await db.FleetVehicles.AsNoTracking().Where(v => vans.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.PlateNo, ct);
        var history = days.Select(d => new
        {
            d.Id, date = DateOnly.FromDateTime(d.StartUtc.AddHours(4)).ToString("yyyy-MM-dd"), van = plates.GetValueOrDefault(d.VehicleId), driver = names.GetValueOrDefault(d.DriverId),
            donors = jobs.Count(j => j.DayId == d.Id), collected = jobs.Count(j => j.DayId == d.Id && j.Status == FleetJobStatus.Collected),
            items = its.Where(i => jobs.Any(j => j.Id == i.JobId && j.DayId == d.Id)).Sum(i => i.Count),
            kg = Math.Round(its.Where(i => jobs.Any(j => j.Id == i.JobId && j.DayId == d.Id)).Sum(i => (i.WeightKg ?? 0) * i.Count)),
            expectedMin = jobs.Where(j => j.DayId == d.Id && j.Status == FleetJobStatus.Collected && LoadingEffort.Actual(j) != null).Sum(j => LoadingEffort.Expected(j, its) ?? 0),
            actualMin = jobs.Where(j => j.DayId == d.Id && j.Status == FleetJobStatus.Collected && LoadingEffort.Expected(j, its) != null).Sum(j => LoadingEffort.Actual(j) ?? 0),
            driverRating = rates.FirstOrDefault(r => r.DayId == d.Id && r.Source == "Driver")?.Rating, note = rates.FirstOrDefault(r => r.DayId == d.Id && r.Source == "Driver")?.Note,
        });
        var monthly = rates.Where(r => r.Source == "Supervisor").OrderByDescending(r => r.Month).Take(12).Select(r => new { r.Month, r.Rating, r.Note });
        var avg = all.Where(p => p.MinPerItem != null).Select(p => p.MinPerItem!.Value).DefaultIfEmpty().Average();
        var effAvg = all.Where(p => p.EffortPerDay > 0).Select(p => p.EffortPerDay).DefaultIfEmpty().Average();
        // the visits behind the loading measure (for the appraisal: what was loaded, where, expected and actual time)
        var visits = jobs.Where(j => j.Status == FleetJobStatus.Collected).OrderByDescending(j => j.DoneUtc).Select(j => new
        {
            j.Id, j.DonorName, date = j.DoneUtc, j.SiteKind, j.SiteNote, j.PlaceKind, j.PlaceNote, j.PlaceFloor, j.PlaceLift, j.PlaceWalkM, expectedMin = LoadingEffort.Expected(j, its), actualMin = LoadingEffort.Actual(j),
            waitMin = j.ArrivedUtc != null && j.LoadingUtc != null && j.LoadingUtc > j.ArrivedUtc ? Math.Round((j.LoadingUtc.Value - j.ArrivedUtc.Value).TotalMinutes) : (double?)null,
            items = its.Where(i => i.JobId == j.Id).Sum(i => i.Count), kg = Math.Round(its.Where(i => i.JobId == j.Id).Sum(i => (i.WeightKg ?? 0) * i.Count)),
            takenApart = its.Where(i => i.JobId == j.Id && i.Dismantle == "yes").Sum(i => i.Count),
            big = its.Where(i => i.JobId == j.Id && (i.WeightKg >= 40 || i.Carriers >= 2)).Select(i => $"{i.Count} x {i.Category}").Take(4),
        }).ToList();
        string Pl(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
        var sum = new List<string>();
        if (me.Days == 0) sum.Add("No working days in this period.");
        else
        {
            sum.Add($"Worked {Pl(me.Days, "day", "days")} of {me.WorkingDays} fleet working days. The team collected from {Pl(me.Collected, "donor", "donors")}: {Pl(me.Items, "item", "items")}, about {me.Kg:N0} kg.");
            if (me.SpeedPct is double sp)
                sum.Add(sp >= 95 ? $"Loads in the time Tarahum AI expects for the work or faster ({me.ActualMin:0} min for work expected to take {me.ExpectedMin:0} min)."
                    : sp >= 75 ? $"Loading is a little slower than expected: {me.ActualMin:0} min for work expected to take {me.ExpectedMin:0} min."
                    : $"Loading is slow for the work: {me.ActualMin:0} min for work expected to take {me.ExpectedMin:0} min – worth a talk.");
            else if (me.VisitsWaiting > 0) sum.Add("Tarahum AI is still estimating the loading work of these visits; the loading measure shows when it is done.");
            var hard = new List<string>();
            if (me.HeavyPieces > 0) hard.Add(Pl(me.HeavyPieces, "heavy or two-person item", "heavy or two-person items"));
            if (me.TakenApart > 0) hard.Add(Pl(me.TakenApart, "item taken apart", "items taken apart"));
            if (me.HardPlaces > 0) hard.Add(Pl(me.HardPlaces, "visit in a hard place (basement, stairs, corridor or cluttered storage)", "visits in hard places (basement, stairs, corridors or cluttered storage)"));
            if (hard.Count > 0) sum.Add("Hard work: " + string.Join(", ", hard) + ".");
            if (effAvg > 0 && me.EffortPerDay > 0) sum.Add(me.EffortPerDay >= effAvg * 1.15 ? "Does more loading work per day than most helpers." : me.EffortPerDay <= effAvg * 0.85 ? "Does less loading work per day than most helpers." : "Does about as much loading work per day as other helpers.");
            if (me.WaitMin >= 30) sum.Add($"About {me.WaitMin:0} min were spent waiting for donors; this is not counted against him.");
            if (me.DriverRating is double dr) sum.Add(dr >= 85 ? "Drivers rate him well." : dr >= 60 ? "Drivers rate him OK." : "Drivers often rate him poor – worth a talk.");
            if (me.SupervisorRating is null) sum.Add("No supervisor rating for this period yet.");
        }
        // v0.17.86 (asked 31 Dec 2026): a helper who is also warehouse staff - his stock-in work and score are shown in the same appraisal
        object? warehouse = null;
        var wr = (await new WorkService(db).ScoreAsync(id, f, t, await new SettingsService(db).GetAsync(), ct)).FirstOrDefault(r => r.Role == WorkService.WarehouseRole);
        if (wr is not null)
        {
            var tl = await db.WarehouseTallies.AsNoTracking().Where(x => x.EmployeeId == id && x.Date >= f && x.Date <= t).ToListAsync(ct);
            var fu2 = f.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu2 = t.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
            var rec = (await db.FleetItems.AsNoTracking().Where(i => i.ReceivedById == id && i.ReceivedUtc >= fu2 && i.ReceivedUtc < tu2).Select(i => i.ReceivedCount ?? i.Count).ToListAsync(ct)).Sum();
            warehouse = new { score = wr.Score, days = wr.Days, checkedPieces = tl.Sum(x => x.CheckedPieces), addedPieces = tl.Sum(x => x.AddedPieces), receivedPieces = rec,
                workedDays = tl.Where(x => x.CheckedPieces + x.AddedPieces > 0).Select(x => x.Date).Distinct().Count(),
                parts = wr.Parts.Select(x => new { x.Label, x.Weight, x.Points }), indicators = wr.Indicators.Select(x => new { label = x.Label, value = x.Value, note = x.Note }) };
            sum.Insert(0, $"Warehouse staff: checked {tl.Sum(x => x.CheckedPieces)} and added {tl.Sum(x => x.AddedPieces)} pieces in BMS Warehouse stock-in, received {rec} from the vans - warehouse score {(wr.Score is int ws ? ws + " / 100" : "not yet")}.");
        }
        return Ok(new { from = f.ToString("yyyy-MM-dd"), to = t.ToString("yyyy-MM-dd"), helper = me, avgMinPerItem = Math.Round(avg, 1), avgEffortPerDay = Math.Round(effAvg), trend, history, monthly, summary = sum, visits, warehouse });
    }

    /// <summary>Short appraisal notes from the numbers, in plain words (v0.15.7: no rates per 100 km).</summary>
    internal static List<string> Summary(Perf p, List<Perf> all, List<int?> trend)
    {
        var s = new List<string>();
        if (p.Days == 0) { s.Add("No working days in this period."); return s; }
        var w = all.Where(x => x.Km > 5).ToList();
        double Avg(Func<Perf, double> f) => w.Count > 0 ? w.Average(f) : 0;
        string Pl(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
        s.Add($"Worked {Pl(p.Days, "day", "days")} and had {Pl(p.Assigned, "donor", "donors")}: collected from {p.Collected}" +
              (p.NotCollected > 0 ? $", {p.NotCollected} could not be collected (donor not home, items refused or moved to another day)" : "") +
              (p.Open > 0 ? $", {p.Open} not finished" : "") + $". {Pl(p.Items, "item", "items")} worth about AED {p.ValueAed:N0}.");
        if (p.Timed > 0) s.Add(p.OnTimePct >= 90 ? $"Reached donors on time: {p.OnTime} of {p.Timed} by {LateAt:HH\\:mm}."
            : $"Reached {p.OnTime} of {p.Timed} donors by {LateAt:HH\\:mm}; {Pl(p.Late, "donor was", "donors were")} reached later or not at all.");
        if (p.Km > 5)
        {
            var hp = p.HarshPer100; var fh = Avg(x => x.HarshPer100);
            var harsh = (int)Math.Round(hp * p.Km / 100);
            var bits = new List<string>();
            if (p.TopKmh is double tk) bits.Add($"top speed {tk:0} km/h");
            bits.Add(p.OverLimitMin >= 1 ? $"{p.OverLimitMin:0} minutes above the road speed limit" : p.OverLimitMin > 0 ? "less than a minute above the road speed limit" : "never above the road speed limit");
            bits.Add(harsh == 0 ? "no harsh braking or sudden starts" : $"{Pl(harsh, "harsh brake or sudden start", "harsh brakes or sudden starts")}");
            s.Add($"Drove {p.Km:0} km: " + string.Join(", ", bits) + ".");
            var worse = new List<string>();
            if (p.OverLimitMin * 100 / p.Km > Math.Max(0.5, Avg(x => x.Km > 5 ? x.OverLimitMin * 100 / x.Km : 0) * 1.5)) worse.Add("speeding");
            if (hp > Math.Max(0.5, fh * 1.5)) worse.Add("harsh braking and sudden starts");
            if (p.IdlePct > Math.Max(15, Avg(x => x.IdlePct) * 1.3)) worse.Add($"engine left running while parked ({p.IdlePct:0}% of engine time)");
            s.Add(worse.Count == 0 ? "Driving is as good as the rest of the fleet or better." : "Worth a talk: " + string.Join(", ", worse) + ".");
        }
        if (p.Fines > 0) s.Add($"{Pl(p.Fines, "road fine", "road fines")} in this period: AED {p.FinesAed:N0}, {Pl(p.BlackPoints, "black point", "black points")}.");
        var tr = trend.Where(x => x != null).Select(x => x!.Value).ToList();
        if (tr.Count >= 3) s.Add(tr[^1] > tr[0] + 4 ? $"Improving: score went from {tr[0]} to {tr[^1]} over the months." : tr[^1] < tr[0] - 4 ? $"Going down: score went from {tr[0]} to {tr[^1]} over the months." : "Score is steady over the months.");
        return s;
    }
}
