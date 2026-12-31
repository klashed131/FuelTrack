// Fleet (vans / pickups) — v0.10, step A; v0.12 fleet collections (legs, Nearby → Arrived → Waiting → Loading, calls,
// one continuous day trip that ends only when every stop has an outcome, stop order, Excel upload of the donors).
// Drivers log their working day: vehicle + up to two helpers, km out/in, time out/in, the route, every stop,
// and what happened at each donor (collected, not available / rescheduled, cancelled, rejected).
// Supervisors plan the donors per driver and day; supervisors, managers and admins watch the vehicles live.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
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
public class FleetController(AppDbContext db, FileStorage files, AuditService audit, FleetCollectionService fleet, FleetReportService reports, SettingsService settings) : ControllerBase
{
    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
    private const double StopRadiusM = 150, StopMinutes = 4, ArrivedNearM = 300, UnexplainedMinutes = 10;

    // ------------------------------------------------------------------ who may do what
    private async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    /// <summary>Supervisor (fleet), manager, admin / super user: plan donors, see every driver and the live map.</summary>
    private bool IsOffice(Employee me) => me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;
    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
    private static DateOnly? ParseDate(string? s) =>
        DateOnly.TryParseExact(s ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    private static (DateTime from, DateTime to) DayRange(DateOnly d)
    {
        var from = d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-4);
        return (from, from.AddDays(1));
    }

    // ------------------------------------------------------------------ the signed-in person's fleet view
    /// <summary>Fleet role, the running day (if any) and today's donors for the dashboard.</summary>
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var active = await db.FleetDays.AsNoTracking()
            .Where(d => d.Status == FleetDayStatus.Active && (d.DriverId == me.Id || d.Helper1Id == me.Id || d.Helper2Id == me.Id))
            .OrderByDescending(d => d.StartUtc).FirstOrDefaultAsync(ct);
        return Ok(new
        {
            fleetRole = me.FleetRole.ToString(), office = IsOffice(me), inspector = me.IsVehicleInspector || IsOffice(me),   // v0.16.1
            lateAt = (await new SettingsService(db).GetAsync()).FleetLateAt,   // v0.17.28
            activeDay = active is null ? null : await DayDtoAsync(active, false, ct),
            duty = await DutyAsync(me, ct),
            // v0.15: drive reminders on the phone (motion sensor) - only after signing clause 7.1A
            driveReminders = await HttpContext.RequestServices.GetRequiredService<AgreementService>().WorkHoursConsentAsync(me.Id, ct),
        });
    }

    public record EtaDto(Guid JobId, double Km, double Minutes, DateTime Utc);
    /// <summary>v0.13.53: the driver's iPhone sends Apple Maps' road km and minutes with live traffic to the donors still to visit.</summary>
    [HttpPost("day/{id:guid}/etas")]
    public async Task<IActionResult> Etas(Guid id, [FromBody] List<EtaDto> etas, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (day is null || day.DriverId != me.Id) return NotFound();
        var ids = etas.Select(e => e.JobId).ToList();
        var jobs = await db.FleetJobs.Where(j => j.DayId == id && ids.Contains(j.Id)).ToListAsync(ct);
        foreach (var e in etas)
            if (jobs.FirstOrDefault(j => j.Id == e.JobId) is { } j && e.Km is >= 0 and < 500 && e.Minutes is >= 0 and < 600)
            { j.EtaKm = Math.Round(e.Km, 1); j.EtaMinutes = Math.Round(e.Minutes); j.EtaUtc = DateTime.SpecifyKind(e.Utc, DateTimeKind.Utc) > DateTime.UtcNow ? DateTime.UtcNow : DateTime.SpecifyKind(e.Utc, DateTimeKind.Utc); }
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ------------------------------------------------------------------ v0.13.52: working-hours location (fleet drivers)
    // Agreed with Faraz Moula (23 Dec 2026): fleet drivers only, on days they have donors, 07:00-16:00 Dubai time; after 16:00
    // only while the collection day is still running (recorded with the day as before). The driver sees a notice in the app.
    private const int DutyFromHour = 7, DutyToHour = 16;

    private static (DateTime from, DateTime to) DutyWindow(DateOnly d)
    {
        var start = d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-4);
        return (start.AddHours(DutyFromHour), start.AddHours(DutyToHour));
    }

    private async Task<object?> DutyAsync(Employee me, CancellationToken ct)
    {
        var d = Today();
        var (from, to) = DutyWindow(d);
        if (me.FleetRole == FleetRole.Driver && await db.FleetJobs.AsNoTracking().AnyAsync(j => j.Date == d && j.DriverId == me.Id, ct))
            return new { date = d.ToString("yyyy-MM-dd"), fromUtc = from, toUtc = to, kind = "fleet" };
        // v0.15 (agreed 24 Dec 2026): someone who has a Tarahum car: location in work hours (Monday to Friday) while they have it
        if (WorkDay(d) && await db.VehicleCustodies.AsNoTracking().AnyAsync(c => c.EmployeeId == me.Id && c.ReturnedUtc == null, ct)
            && await HttpContext.RequestServices.GetRequiredService<AgreementService>().WorkHoursConsentAsync(me.Id, ct))
            return new { date = d.ToString("yyyy-MM-dd"), fromUtc = from, toUtc = to, kind = "custody" };
        return null;
    }

    private static bool WorkDay(DateOnly d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    /// <summary>Working-hours points from the driver's phone. Points outside the window, or on a day without donors, are dropped.</summary>
    [HttpPost("duty/points")]
    public async Task<IActionResult> DutyPoints([FromBody] List<PointDto> points, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (points.Count == 0) return NoContent();
        var dates = points.Select(p => DateOnly.FromDateTime(p.Utc.AddHours(4))).Distinct().ToList();
        var ok = me.FleetRole != FleetRole.Driver ? new HashSet<DateOnly>()
            : (await db.FleetJobs.AsNoTracking().Where(j => j.DriverId == me.Id && dates.Contains(j.Date)).Select(j => j.Date).Distinct().ToListAsync(ct)).ToHashSet();
        // v0.15: or while they had a Tarahum car (work days)
        var consent = await HttpContext.RequestServices.GetRequiredService<AgreementService>().WorkHoursConsentAsync(me.Id, ct);
        var held = !consent ? new() : await db.VehicleCustodies.AsNoTracking().Where(c => c.EmployeeId == me.Id).Select(c => new { c.TakenUtc, c.ReturnedUtc }).ToListAsync(ct);
        bool Held(DateTime u) => WorkDay(DateOnly.FromDateTime(u.AddHours(4))) && held.Any(c => c.TakenUtc <= u && (c.ReturnedUtc == null || c.ReturnedUtc >= u));
        var keep = points.Where(p => (ok.Contains(DateOnly.FromDateTime(p.Utc.AddHours(4))) || Held(p.Utc))
            && DutyWindow(DateOnly.FromDateTime(p.Utc.AddHours(4))) is var w && p.Utc >= w.from && p.Utc <= w.to).DistinctBy(p => p.Utc).ToList();
        if (keep.Count == 0) return NoContent();
        var lo = keep.Min(p => p.Utc); var hi = keep.Max(p => p.Utc);
        var have = (await db.FleetDutyPoints.AsNoTracking().Where(p => p.EmployeeId == me.Id && p.Utc >= lo && p.Utc <= hi).Select(p => p.Utc).ToListAsync(ct)).ToHashSet();
        foreach (var p in keep.Where(p => !have.Contains(p.Utc)))
            db.FleetDutyPoints.Add(new FleetDutyPoint { EmployeeId = me.Id, Utc = DateTime.SpecifyKind(p.Utc, DateTimeKind.Utc), Lat = p.Lat, Lng = p.Lng, SpeedKmh = p.SpeedKmh, AccuracyM = p.AccuracyM });
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Office: a driver's working-hours movement on one date (outside his collection day).</summary>
    [HttpGet("duty")]
    public async Task<IActionResult> Duty([FromQuery] Guid employeeId, [FromQuery] string? date, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var d = ParseDate(date) ?? Today();
        var (from, to) = DutyWindow(d);
        var pts = await db.FleetDutyPoints.AsNoTracking().Where(p => p.EmployeeId == employeeId && p.Utc >= from && p.Utc <= to)
            .OrderBy(p => p.Utc).Select(p => new { p.Utc, p.Lat, p.Lng, p.SpeedKmh }).ToListAsync(ct);
        double km = 0;
        for (var i = 1; i < pts.Count; i++)
        {
            var step = GeoMath.HaversineKm(pts[i - 1].Lat, pts[i - 1].Lng, pts[i].Lat, pts[i].Lng);
            var h = (pts[i].Utc - pts[i - 1].Utc).TotalHours;
            if (h <= 0 || step / h < 160) km += step;
        }
        var last = pts.LastOrDefault();
        return Ok(new { fromUtc = from, toUtc = to, km = Math.Round(km, 1), points = pts, firstUtc = pts.FirstOrDefault()?.Utc, lastUtc = last?.Utc, last });
    }

    /// <summary>Donors for one date. Drivers: their own. Helpers: those of the driver they work with that day.
    /// Office: one driver (driverId) or everyone.</summary>
    [HttpGet("schedule")]
    public async Task<IActionResult> Schedule([FromQuery] string? date, [FromQuery] Guid? driverId, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var d = ParseDate(date) ?? Today();
        var q = db.FleetJobs.AsNoTracking().Where(j => j.Date == d);
        if (IsOffice(me)) { if (driverId is Guid id) q = q.Where(j => j.DriverId == id); }
        else if (me.FleetRole == FleetRole.Helper)
        {
            var (from, to) = DayRange(d);
            var drivers = await db.FleetDays.AsNoTracking()
                .Where(x => (x.Helper1Id == me.Id || x.Helper2Id == me.Id) && x.StartUtc >= from && x.StartUtc < to)
                .Select(x => x.DriverId).ToListAsync(ct);
            q = q.Where(j => j.DriverId != null && drivers.Contains(j.DriverId.Value));
        }
        else q = q.Where(j => j.DriverId == me.Id);
        var jobs = await q.OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).ToListAsync(ct);
        var names = await NamesAsync(jobs.Where(j => j.DriverId != null).Select(j => j.DriverId!.Value), ct);
        // v0.13.35: items, value and the driver's phone per donor (for the donor cards on the Today map)
        var ids = jobs.Select(j => j.Id).ToList();
        var items = await db.FleetItems.AsNoTracking().Where(i => ids.Contains(i.JobId)).ToListAsync(ct);
        var drvIds = jobs.Where(j => j.DriverId != null).Select(j => j.DriverId!.Value).Distinct().ToList();
        var phones = await db.Employees.AsNoTracking().Where(e => drvIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Phone, ct);
        var vehIds = jobs.Where(j => j.VehicleId != null).Select(j => j.VehicleId!.Value).Distinct().ToList();
        var plates = await db.FleetVehicles.AsNoTracking().Where(v => vehIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.PlateNo, ct);
        return Ok(new
        {
            date = d.ToString("yyyy-MM-dd"),
            jobs = jobs.Select(j => new
            {
                job = JobDto(j, names, items),
                driverPhone = IsOffice(me) && j.DriverId is Guid dp ? phones.GetValueOrDefault(dp) : null,
                vehiclePlate = j.VehicleId is Guid vp ? plates.GetValueOrDefault(vp) : null,
            }).Select(x => Merge(x.job, x.driverPhone, x.vehiclePlate)),
        });
    }

    // ------------------------------------------------------------------ lists for the start screen
    [HttpGet("vehicles")]
    public async Task<IActionResult> Vehicles([FromQuery] bool all, CancellationToken ct)
    {
        var q = db.FleetVehicles.AsNoTracking();
        if (!all) q = q.Where(v => v.IsActive);
        var list = await q.OrderBy(v => v.Name).ThenBy(v => v.PlateNo).ToListAsync(ct);
        var busy = await db.FleetDays.AsNoTracking().Where(d => d.Status == FleetDayStatus.Active)
            .Select(d => new { d.VehicleId, d.DriverId }).ToListAsync(ct);
        var names = await NamesAsync(busy.Select(b => b.DriverId).Concat(list.Where(v => v.AssignedToId != null).Select(v => v.AssignedToId!.Value)), ct);
        return Ok(list.Select(v => new
        {
            v.Id, v.PlateNo, v.Name, v.Type, v.CapacityTons, v.CargoLengthM, v.CargoWidthM, v.CargoHeightM,
            v.Section, v.AssignedToId, assignedTo = v.AssignedToId is Guid ai ? names.GetValueOrDefault(ai) : null, v.Make, v.Model, v.Year,   // v0.17.16
            fuel = v.Fuel.ToString(), v.VipTagNo, v.TrackerImei, v.LPer100Km, odometerDigitCount = v.OdometerDigitCount,
            odometerDisplayType = v.OdometerDisplayType, v.LastOdometerKm, v.IsActive,
            inUseBy = busy.FirstOrDefault(b => b.VehicleId == v.Id) is { } b ? names.GetValueOrDefault(b.DriverId) : null,
        }));
    }

    /// <summary>Staff marked as fleet helpers (or drivers) for the helper dropdowns.</summary>
    [HttpGet("crew")]
    public async Task<IActionResult> Crew(CancellationToken ct)
    {
        // v0.17.55: helpers already out today with another driver say so (and cannot be chosen again)
        var busy = await HelpersOutAsync(null, ct);
        var list = await db.Employees.AsNoTracking()
            .Where(e => e.IsActive && (e.FleetRole == FleetRole.Helper || e.FleetRole == FleetRole.Driver))
            .OrderBy(e => e.FleetRole).ThenBy(e => e.FullName)
            .Select(e => new { e.Id, e.FullName, e.EmployeeNo, e.Phone, fleetRole = e.FleetRole.ToString() }).ToListAsync(ct);
        return Ok(list.Select(e => new { e.Id, e.FullName, e.EmployeeNo, e.Phone, e.fleetRole, outWith = busy.GetValueOrDefault(e.Id) }));
    }

    /// <summary>Helpers on a working day that is still open → the driver they are out with. [except] = that driver's own open day is ignored.</summary>
    async Task<Dictionary<Guid, string>> HelpersOutAsync(Guid? exceptDriver, CancellationToken ct)
    {
        var days = await db.FleetDays.AsNoTracking().Where(d => d.Status == FleetDayStatus.Active && (exceptDriver == null || d.DriverId != exceptDriver))
            .Select(d => new { d.DriverId, d.Helper1Id, d.Helper2Id }).ToListAsync(ct);
        var ids = days.Select(d => d.DriverId).Distinct().ToList();
        var names = await db.Employees.AsNoTracking().Where(e => ids.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var map = new Dictionary<Guid, string>();
        foreach (var d in days)
        {
            var n = names.GetValueOrDefault(d.DriverId) ?? "another driver";
            if (d.Helper1Id is Guid h1) map[h1] = n;
            if (d.Helper2Id is Guid h2) map[h2] = n;
        }
        return map;
    }

    // ------------------------------------------------------------------ the working day
    public record StartDayRequest(Guid VehicleId, Guid? Helper1Id, Guid? Helper2Id, double OdometerKm, double? Lat, double? Lng);

    [HttpPost("day/start")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> StartDay([FromForm] string data, IFormFile? photo, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (me.FleetRole is not (FleetRole.Driver or FleetRole.Supervisor)) return BadRequest(new { message = "Only fleet drivers can start a working day. Ask the admin to mark you as a driver in employee access." });
        var r = System.Text.Json.JsonSerializer.Deserialize<StartDayRequest>(data, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var v = await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == r.VehicleId && x.IsActive, ct);
        if (v is null) return BadRequest(new { message = "Vehicle not found." });
        var open = await db.FleetDays.FirstOrDefaultAsync(d => d.DriverId == me.Id && d.Status == FleetDayStatus.Active, ct);
        if (open is not null) return Ok(await DayDtoAsync(open, false, ct));     // already started (e.g. sent twice)
        var other = await db.FleetDays.AsNoTracking().AnyAsync(d => d.VehicleId == v.Id && d.Status == FleetDayStatus.Active, ct);
        if (other) return BadRequest(new { message = "This vehicle is already out with another driver today." });
        if (r.Helper1Id is not null && r.Helper1Id == r.Helper2Id) return BadRequest(new { message = "Choose two different helpers." });
        var busyHelpers = await HelpersOutAsync(me.Id, ct);
        foreach (var h in new[] { r.Helper1Id, r.Helper2Id })
            if (h is Guid hid && busyHelpers.TryGetValue(hid, out var with))
                return BadRequest(new { message = $"This helper is already out working with {with}. Choose another helper." });

        var day = new FleetDay
        {
            DriverId = me.Id, VehicleId = v.Id, Helper1Id = r.Helper1Id, Helper2Id = r.Helper2Id, Status = FleetDayStatus.Active,
            StartUtc = DateTime.UtcNow, StartOdometerKm = r.OdometerKm, StartLat = r.Lat, StartLng = r.Lng,
            LastLat = r.Lat, LastLng = r.Lng, LastSeenUtc = r.Lat is null ? null : DateTime.UtcNow,
        };
        if (photo is not null) { await using var s = photo.OpenReadStream(); day.StartPhotoPath = (await files.SaveAsync("fleet", Guid.NewGuid(), s)).path; }
        db.FleetDays.Add(day);
        // today's donors of this driver belong to this day
        foreach (var j in await db.FleetJobs.Where(j => j.Date == Today() && j.DriverId == me.Id && j.DayId == null).ToListAsync(ct))
        { j.DayId = day.Id; j.VehicleId = v.Id; await fleet.ApplyPinAsync(j, ct); }
        audit.Log(me.Id, "FleetDayStarted", nameof(FleetDay), day.Id, $"{v.PlateNo} at {r.OdometerKm:0} km");
        await db.SaveChangesAsync(ct);
        // v0.12: the odometer photo starts the day trip and the first leg (from where the van is now)
        await fleet.StartNextLegAsync(day, r.Lat, r.Lng, ct);
        await db.SaveChangesAsync(ct);
        return Ok(await DayDtoAsync(day, false, ct));
    }

    public record PointDto(DateTime Utc, double Lat, double Lng, double? SpeedKmh, double? AccuracyM);

    /// <summary>Route points from the phone (sent in batches; the same point sent twice is ignored).</summary>
    [HttpPost("day/{id:guid}/points")]
    public async Task<IActionResult> Points(Guid id, [FromBody] List<PointDto> points, CancellationToken ct)
    {
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == id && d.DriverId == User.UserId(), ct);
        if (day is null) return NotFound();
        if (points.Count == 0) return NoContent();
        var times = points.Select(p => p.Utc).ToList();
        var have = (await db.FleetPoints.AsNoTracking().Where(p => p.DayId == id && times.Contains(p.Utc)).Select(p => p.Utc).ToListAsync(ct)).ToHashSet();
        foreach (var p in points.Where(p => !have.Contains(p.Utc)).DistinctBy(p => p.Utc))
            db.FleetPoints.Add(new FleetPoint { DayId = id, Utc = DateTime.SpecifyKind(p.Utc, DateTimeKind.Utc), Lat = p.Lat, Lng = p.Lng, SpeedKmh = p.SpeedKmh, AccuracyM = p.AccuracyM });
        var last = points.MaxBy(p => p.Utc)!;
        // v0.17.85 (agreed 31 Dec 2026): a fleet van with a working Falcon tracker is followed by the tracker - the phone's points are
        // only kept to see where the team walked while loading (building or villa); position, Nearby, unloading and speed come from Falcon
        var tracked = await FalconSync.LiveTrackedAsync(db, day.VehicleId, ct);
        if (tracked) { await db.SaveChangesAsync(ct); await SummariseAsync(day, ct); await db.SaveChangesAsync(ct); return NoContent(); }
        if (day.LastSeenUtc is null || last.Utc > day.LastSeenUtc)
        { day.LastLat = last.Lat; day.LastLng = last.Lng; day.LastSpeedKmh = last.SpeedKmh; day.LastSeenUtc = DateTime.SpecifyKind(last.Utc, DateTimeKind.Utc); }
        if (day.Status == FleetDayStatus.Active)
            foreach (var p in points.Where(p => p.AccuracyM is null or <= 80).TakeLast(20)) await fleet.CheckNearbyAsync(day, p.Lat, p.Lng, ct);
        // v0.15.7: road limits of fast stretches are looked up in the background; over 120 km/h tells the supervisors (once a day)
        foreach (var p in points.Where(p => p.SpeedKmh >= 60 && (p.AccuracyM is null || p.AccuracyM <= 35))) SpeedService.Want(p.Lat, p.Lng);
        if (day.SpeedAlertUtc is null && SpeedService.Over120(points.Select(p => new SpeedPoint(p.Utc, p.Lat, p.Lng, p.SpeedKmh, p.AccuracyM)).ToList()))
        {
            day.SpeedAlertUtc = DateTime.UtcNow;
            var fast = points.Where(p => p.SpeedKmh > 120).MaxBy(p => p.SpeedKmh)!;
            var plate = await db.FleetVehicles.AsNoTracking().Where(v => v.Id == day.VehicleId).Select(v => v.PlateNo).FirstOrDefaultAsync(ct);
            var who = await db.Employees.AsNoTracking().Where(e => e.Id == day.DriverId).Select(e => e.FullName).FirstOrDefaultAsync(ct);
            var body = $"{who} ({plate}) drove at {fast.SpeedKmh:0} km/h at {fast.Utc.AddHours(4):HH:mm}. https://www.google.com/maps?q={fast.Lat.ToString(System.Globalization.CultureInfo.InvariantCulture)},{fast.Lng.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            foreach (var sid in await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => e.Id).ToListAsync(ct))
                audit.Notify(sid, null, "Van over 120 km/h", body, $"fleet:day:{day.Id}");
            audit.Notify(null, UserRole.Admin, "Van over 120 km/h", body, $"fleet:day:{day.Id}");
        }
        if (day.Status == FleetDayStatus.Active)   // v0.14.4: reached the office to unload
            await fleet.CheckUnloadArrivedAsync(day, points.Where(p => p.AccuracyM is null or <= 80).Select(p => (p.Utc, p.Lat, p.Lng)), ct);
        await db.SaveChangesAsync(ct);
        // v0.12.1: km, stops and stopped time update while the day runs (not only when it ends)
        await SummariseAsync(day, ct);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    public record EndDayRequest(double OdometerKm, double? Lat, double? Lng, bool? Early = null, string? Reason = null);

    [HttpPost("day/{id:guid}/end")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> EndDay(Guid id, [FromForm] string data, IFormFile? photo, CancellationToken ct)
    {
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == id && d.DriverId == User.UserId(), ct);
        if (day is null) return NotFound();
        if (day.Status == FleetDayStatus.Completed) return Ok(await DayDtoAsync(day, true, ct));
        // v0.12 (point 4): one continuous trip; End day unlocks only when every stop has an outcome
        // v0.17.34 (asked 28 Dec 2026): or ended early with a reason (van broke down, switching vans...): the donors not
        // visited are freed from this van (kept for the same driver and day, so they join his next van, or the supervisor moves them)
        var early = System.Text.Json.JsonSerializer.Deserialize<EndDayRequest>(data, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        if (early?.Early == true && !string.IsNullOrWhiteSpace(early.Reason))
        {
            var left = await db.FleetJobs.Where(j => j.DayId == day.Id && (j.Status == FleetJobStatus.Pending || j.Status == FleetJobStatus.Arrived || j.Status == FleetJobStatus.Loading)).ToListAsync(ct);
            foreach (var j in left) { j.Status = FleetJobStatus.Pending; j.DayId = null; j.VehicleId = null; j.ArrivedUtc = null; j.LoadingUtc = null; j.LegStartUtc = null; j.UpdatedUtc = DateTime.UtcNow; }
            var drv = (await db.Employees.AsNoTracking().FirstAsync(e => e.Id == day.DriverId, ct)).FullName;
            var veh = await db.FleetVehicles.AsNoTracking().Where(v => v.Id == day.VehicleId).Select(v => v.PlateNo).FirstOrDefaultAsync(ct);
            var sups = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => e.Id).ToListAsync(ct);
            foreach (var sid in sups) audit.Notify(sid, null, $"Van {veh} ended early: {early.Reason.Trim()}",
                $"{drv} ended the day early ({early.Reason.Trim()}). {left.Count} donor(s) were not visited: {string.Join(", ", left.Take(8).Select(j => j.DonorName))}. They stay with {drv} for today and join his next van when he starts again, or move them to another driver.",
                "#/fleet?t=today");
            audit.Log(User.UserId(), "FleetDayEndedEarly", nameof(FleetDay), day.Id, $"{early.Reason.Trim()} - {left.Count} donors freed");
            await db.SaveChangesAsync(ct);
        }
        var open = await db.FleetJobs.AsNoTracking().Where(j => j.DayId == day.Id &&
            (j.Status == FleetJobStatus.Pending || j.Status == FleetJobStatus.Arrived || j.Status == FleetJobStatus.Loading)).Select(j => j.DonorName).ToListAsync(ct);
        if (open.Count > 0)
            return BadRequest(new { message = $"Finish every stop first: {string.Join(", ", open)}. Mark each one collected, not available, rescheduled, cancelled or rejected.", openStops = open });
        // v0.17.34 (asked 28 Dec 2026): items that need the team's answer are cleared before the day ends
        var dayJobIds = await db.FleetJobs.AsNoTracking().Where(j => j.DayId == day.Id && j.Status == FleetJobStatus.Collected).Select(j => j.Id).ToListAsync(ct);
        var needs = await db.FleetItems.AsNoTracking().Where(i => dayJobIds.Contains(i.JobId) && i.Condition != ItemCondition.Rejected &&
            (!i.Confirmed || (i.DupOfId != null && !i.DupChecked))).CountAsync(ct);
        // v0.17.41 (asked 29 Dec 2026): never keep the driver waiting - what is left (and electrical items to test) goes to the supervisors
        var untestedN = await db.FleetItems.AsNoTracking().CountAsync(i => dayJobIds.Contains(i.JobId) && i.Condition != ItemCondition.Rejected && i.IsElectrical && (i.WorkingStatus == null || i.WorkingStatus == "NotTested"), ct);
        if (needs > 0 || untestedN > 0)
        {
            var drvN = (await db.Employees.AsNoTracking().FirstAsync(e => e.Id == day.DriverId, ct)).FullName;
            var vehN = await db.FleetVehicles.AsNoTracking().Where(v => v.Id == day.VehicleId).Select(v => v.PlateNo).FirstOrDefaultAsync(ct);
            var supIds = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => e.Id).ToListAsync(ct);
            var what = new List<string>();
            if (needs - untestedN > 0 || (needs > 0 && untestedN == 0)) what.Add($"{needs} item(s) not checked by the driver");
            if (untestedN > 0) what.Add($"{untestedN} electrical item(s) to test (works / not working)");
            foreach (var sid in supIds) audit.Notify(sid, null, $"Van {vehN}: items to check at the office",
                $"{drvN} ended the day. {string.Join(" and ", what)}. Check them when the van is unloaded.", "#/fleet?t=warehouse&v=receive");
        }
        if (await fleet.OpenUnloadAsync(day.Id, ct) is { } ou) await fleet.FinishUnloadAsync(day, ou, ct);   // v0.14.4
        var r = System.Text.Json.JsonSerializer.Deserialize<EndDayRequest>(data, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        day.EndUtc = DateTime.UtcNow; day.EndOdometerKm = r.OdometerKm; day.EndLat = r.Lat; day.EndLng = r.Lng;
        day.Status = FleetDayStatus.Completed;
        if (photo is not null) { await using var s = photo.OpenReadStream(); day.EndPhotoPath = (await files.SaveAsync("fleet", Guid.NewGuid(), s)).path; }
        await SummariseAsync(day, ct);
        var v = await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == day.VehicleId, ct);
        if (v is not null && r.OdometerKm > (v.LastOdometerKm ?? 0)) v.LastOdometerKm = r.OdometerKm;
        audit.Log(day.DriverId, "FleetDayEnded", nameof(FleetDay), day.Id, $"{r.OdometerKm:0} km");
        await db.SaveChangesAsync(ct);
        await reports.RefreshAsync(day.Id, ct);   // the day's one bilingual report, made automatically
        return Ok(await DayDtoAsync(day, true, ct));
    }

    /// <summary>Km, driving / stopped time, stops (linked to donors) and fuel for the day.</summary>
    private async Task SummariseAsync(FleetDay day, CancellationToken ct)
    {
        var pts = await db.FleetPoints.AsNoTracking().Where(p => p.DayId == day.Id).OrderBy(p => p.Utc).ToListAsync(ct);
        pts = pts.Where(p => p.AccuracyM is null or <= 60).ToList();
        double km = 0;
        for (var i = 1; i < pts.Count; i++)
        {
            var d = GeoMath.HaversineKm(pts[i - 1].Lat, pts[i - 1].Lng, pts[i].Lat, pts[i].Lng);
            var h = (pts[i].Utc - pts[i - 1].Utc).TotalHours;
            if (h > 0 && d / h > 160) continue;                  // GPS jump
            km += d;
        }
        // stops: stayed within 150 m for 4 minutes or more
        db.FleetStops.RemoveRange(db.FleetStops.Where(s => s.DayId == day.Id));
        var stops = new List<FleetStop>();
        var start = 0;
        for (var i = 1; i <= pts.Count; i++)
        {
            var leave = i == pts.Count || GeoMath.HaversineKm(pts[start].Lat, pts[start].Lng, pts[i].Lat, pts[i].Lng) * 1000 > StopRadiusM;
            if (!leave) continue;
            // a day still running: the van is still standing at its last place until a new point says it moved
            var lastUtc = day.Status == FleetDayStatus.Active && DateTime.UtcNow > pts[i - 1].Utc ? DateTime.UtcNow : pts[i - 1].Utc;
            var mins = (lastUtc - pts[start].Utc).TotalMinutes;
            if (i < pts.Count) mins = (pts[i].Utc - pts[start].Utc).TotalMinutes;   // stood there until it moved again
            if (mins >= StopMinutes)
                stops.Add(new FleetStop { DayId = day.Id, FromUtc = pts[start].Utc, ToUtc = i < pts.Count ? pts[i].Utc : lastUtc,
                    Lat = pts[start].Lat, Lng = pts[start].Lng, Minutes = Math.Round(mins, 1) });
            start = i;
        }
        // v0.17.85: a van followed by its Falcon tracker - its stops are the tracker's (the phone's points are not used)
        var tracked = await FalconSync.DayTrackedAsync(db, day, ct);
        if (tracked)
        {
            var fs = await db.FalconStops.AsNoTracking().Where(x => x.DayId == day.Id && x.Lat != null && x.Lng != null).OrderBy(x => x.ArrivalUtc).ToListAsync(ct);
            stops = fs.Where(x => x.ParkMin >= StopMinutes || ((x.DepartUtc ?? DateTime.UtcNow) - x.ArrivalUtc).TotalMinutes >= StopMinutes)
                .Select(x => new FleetStop { DayId = day.Id, FromUtc = x.ArrivalUtc, ToUtc = x.DepartUtc ?? (day.Status == FleetDayStatus.Active ? DateTime.UtcNow : day.EndUtc ?? x.ArrivalUtc.AddMinutes(x.ParkMin)),
                    Lat = x.Lat!.Value, Lng = x.Lng!.Value, Minutes = Math.Round(x.ParkMin > 0 ? x.ParkMin : ((x.DepartUtc ?? DateTime.UtcNow) - x.ArrivalUtc).TotalMinutes, 1) }).ToList();
        }
        var jobs = await db.FleetJobs.Where(j => j.DayId == day.Id).ToListAsync(ct);
        // v0.13.49: "Arrived" tapped too early (still at the last donor or on the way): when the stop is finished, the place the van
        // really stood during the visit is found; if it is far from where "Arrived" was tapped, the arrival time becomes the
        // time the van got there and the donor's pin moves to that place.
        foreach (var j in jobs.Where(j => !j.ArrivedChecked && j.ArrivedUtc != null && j.DoneUtc != null))
        {
            j.ArrivedChecked = true;
            var at = stops.Where(s => s.ToUtc > j.ArrivedUtc && s.FromUtc < j.DoneUtc)
                .OrderByDescending(s => (Min(s.ToUtc, j.DoneUtc!.Value) - Max(s.FromUtc, j.ArrivedUtc!.Value)).TotalMinutes).FirstOrDefault();
            if (at is null || at.FromUtc <= j.ArrivedUtc!.Value.AddMinutes(2)) continue;
            var tapFar = j.ArrivedLat is double tl && j.ArrivedLng is double tg && GeoMath.HaversineKm(tl, tg, at.Lat, at.Lng) * 1000 > ArrivedNearM;
            if (!tapFar) continue;
            j.ArrivedPressedUtc = j.ArrivedUtc;
            j.ArrivedUtc = at.FromUtc;
            if (j.NearbyUtc < at.FromUtc) j.NearbyUtc = at.FromUtc;
            if (j.LoadingUtc < at.FromUtc) j.LoadingUtc = at.FromUtc;
            j.ArrivedLat = at.Lat; j.ArrivedLng = at.Lng;
            j.ArrivedDistanceM = j.Lat is double jl && j.Lng is double jg ? Math.Round(GeoMath.HaversineKm(at.Lat, at.Lng, jl, jg) * 1000) : null;
            if (j.Lat is null || j.PinApprox) { j.Lat = at.Lat; j.Lng = at.Lng; j.PinApprox = false; }
            await fleet.SavePinAsync(j, ct);
        }
        foreach (var s in stops)
        {
            var near = jobs.Where(j => j.ArrivedUtc is not null && j.ArrivedUtc >= s.FromUtc.AddMinutes(-10) && j.ArrivedUtc <= s.ToUtc.AddMinutes(5))
                .OrderBy(j => Math.Abs((j.ArrivedUtc!.Value - s.FromUtc).TotalMinutes)).FirstOrDefault();
            s.JobId = near?.Id;
        }
        // v0.13.47: only a real standstill counts as an "unexplained stop": 10 min or more, the van not moving at all
        // (every GPS point within 60 m, almost no speed), away from the base, a saved place and the donors.
        // Slow traffic and waiting at signals move the van, so they are never counted.
        var rs = await settings.GetAsync();
        var places = await db.Places.AsNoTracking().Where(p => p.IsActive).ToListAsync(ct);
        foreach (var s in stops.Where(s => s.JobId is null && s.Minutes >= UnexplainedMinutes))
        {
            if (s.ToUtc <= day.StartUtc.AddMinutes(2)) continue;                                   // before he left
            if (GeoMath.HaversineKm(s.Lat, s.Lng, rs.OfficeLat, rs.OfficeLng) * 1000 <= rs.OfficeRadiusM) continue;   // at the base
            if (places.Any(p => GeoMath.HaversineKm(s.Lat, s.Lng, p.Lat, p.Lng) * 1000 <= Math.Max(p.RadiusM, 150))) continue;
            if (jobs.Any(j => j.Lat is double la && j.Lng is double lo && GeoMath.HaversineKm(s.Lat, s.Lng, la, lo) * 1000 < ArrivedNearM)) continue;
            var inside = tracked ? new() : pts.Where(p => p.Utc >= s.FromUtc && p.Utc <= s.ToUtc).ToList();   // the tracker says it was parked
            if (inside.Count >= 2)
            {
                var mLat = inside.Select(p => p.Lat).OrderBy(x => x).ElementAt(inside.Count / 2);
                var mLng = inside.Select(p => p.Lng).OrderBy(x => x).ElementAt(inside.Count / 2);
                var spread = inside.Count(p => GeoMath.HaversineKm(p.Lat, p.Lng, mLat, mLng) * 1000 > 60);
                var moving = inside.Count(p => (p.SpeedKmh ?? 0) > 5);
                if (spread > inside.Count * 0.15 || moving > inside.Count * 0.15) continue;      // creeping in traffic
                // the longest stretch without moving must itself be 10 min (a jam with short stops in between is not one)
                double best = 0, run = 0;
                for (var k = 1; k < inside.Count; k++)
                {
                    var still = GeoMath.HaversineKm(inside[k].Lat, inside[k].Lng, inside[k - 1].Lat, inside[k - 1].Lng) * 1000 < 25 && (inside[k].SpeedKmh ?? 0) <= 5;
                    run = still ? run + (inside[k].Utc - inside[k - 1].Utc).TotalMinutes : 0; best = Math.Max(best, run);
                }
                if (inside.Last().Utc < s.ToUtc && (inside.Last().SpeedKmh ?? 0) <= 5) best = Math.Max(best, run + (s.ToUtc - inside.Last().Utc).TotalMinutes);
                if (best < UnexplainedMinutes) continue;
            }
            s.Unexplained = true;
        }
        db.FleetStops.AddRange(stops);
        var total = ((day.EndUtc ?? DateTime.UtcNow) - day.StartUtc).TotalMinutes;
        day.GpsKm = Math.Round(km, 1);
        day.StopCount = stops.Count;
        day.StoppedMinutes = Math.Round(stops.Sum(s => s.Minutes), 0);
        day.DrivingMinutes = Math.Round(Math.Max(0, total - day.StoppedMinutes), 0);

        // fuel: odometer km when it makes sense, otherwise GPS km × the vehicle's L/100 km × the month's price of its own fuel
        await fleet.RecalcDayFuelAsync(day, ct);
    }

    // ------------------------------------------------------------------ at the donor
    public record ArriveRequest(double? Lat, double? Lng);

    [HttpPost("jobs/{id:guid}/arrive")]
    public async Task<IActionResult> Arrive(Guid id, [FromBody] ArriveRequest r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || (job.DriverId != me.Id && !IsOffice(me))) return NotFound();
        if (job.Status is not (FleetJobStatus.Pending or FleetJobStatus.Arrived)) return Ok(JobDto(job, new()));
        job.Status = FleetJobStatus.Arrived;                          // at the door: waiting for the donor
        job.ArrivedUtc ??= DateTime.UtcNow; job.ArrivedLat = r.Lat; job.ArrivedLng = r.Lng;
        job.NearbyUtc ??= job.ArrivedUtc;
        await fleet.SavePinAsync(job, ct);                            // where the van really stopped: the pin for next time
        job.ArrivedDistanceM = r.Lat is double la && r.Lng is double lo && job.Lat is double jl && job.Lng is double jg
            ? Math.Round(GeoMath.HaversineKm(la, lo, jl, jg) * 1000) : null;
        job.DayId ??= await db.FleetDays.Where(d => d.DriverId == me.Id && d.Status == FleetDayStatus.Active).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        job.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await FleetDuplicates.ArchiveExactAsync(db, ct);   // v0.13.42
        return Ok(JobDto(job, new()));
    }

    /// <summary>v0.12: the team was let in and starts loading (ends the waiting time).</summary>
    [HttpPost("jobs/{id:guid}/loading")]
    public async Task<IActionResult> Loading(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || (job.DriverId != me.Id && !IsOffice(me))) return NotFound();
        if (job.Status is FleetJobStatus.Pending or FleetJobStatus.Arrived)
        {
            job.ArrivedUtc ??= DateTime.UtcNow;
            job.LoadingUtc = DateTime.UtcNow;
            job.Status = FleetJobStatus.Loading;
            job.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        return Ok(JobDto(job, new()));
    }

    /// <summary>v0.12: the driver called the donor from the app (every call is counted).</summary>
    [HttpPost("jobs/{id:guid}/call")]
    public async Task<IActionResult> Call(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || (job.DriverId != me.Id && !IsOffice(me) && !await HelperOfAsync(me.Id, job, ct))) return NotFound();
        job.CallCount++;
        db.FleetCalls.Add(new FleetCall { JobId = job.Id, ByEmployeeId = me.Id });
        await db.SaveChangesAsync(ct);
        return Ok(new { job.CallCount });
    }

    private async Task<bool> HelperOfAsync(Guid me, FleetJob job, CancellationToken ct) =>
        job.DayId is Guid d && await db.FleetDays.AsNoTracking().AnyAsync(x => x.Id == d && (x.Helper1Id == me || x.Helper2Id == me), ct);

    public record OrderRequest(string Mode);

    /// <summary>v0.12 (point 3): reorders the stops still to do, nearest first or farthest first from where the van is.</summary>
    [HttpPost("day/{id:guid}/order")]
    public async Task<IActionResult> Order(Guid id, [FromBody] OrderRequest r, CancellationToken ct)
    {
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == id && d.DriverId == User.UserId(), ct);
        if (day is null) return NotFound();
        var jobs = await db.FleetJobs.Where(j => j.DayId == id).OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).ToListAsync(ct);
        var done = jobs.Where(j => j.Status != FleetJobStatus.Pending).ToList();
        var todo = jobs.Where(j => j.Status == FleetJobStatus.Pending).ToList();
        var s = await HttpContext.RequestServices.GetRequiredService<SettingsService>().GetAsync();
        var busy = done.Any(j => j.Status is FleetJobStatus.Arrived or FleetJobStatus.Loading);
        var from = busy ? done.First(j => j.Status is FleetJobStatus.Arrived or FleetJobStatus.Loading) : null;
        double la = from?.Lat ?? day.LastLat ?? s.OfficeLat, lo = from?.Lng ?? day.LastLng ?? s.OfficeLng;
        var order = string.Equals(r.Mode, "best", StringComparison.OrdinalIgnoreCase)   // v0.15: least driving with live traffic, back to the office
            ? (await HttpContext.RequestServices.GetRequiredService<RoutePlanner>().BestOrderAsync(la, lo, s.OfficeLat, s.OfficeLng,
                todo.Select(j => new StopPoint(j.Id, j.Lat, j.Lng)).ToList(), ct)).Order
            : FleetCalc.OrderStops(la, lo, todo.Select(j => new StopPoint(j.Id, j.Lat, j.Lng)).ToList(),
                string.Equals(r.Mode, "farthest", StringComparison.OrdinalIgnoreCase));
        var seq = 1;
        foreach (var j in done.OrderBy(j => j.DoneUtc ?? j.ArrivedUtc ?? DateTime.MaxValue)) j.Sequence = seq++;
        foreach (var jid in order) todo.First(j => j.Id == jid).Sequence = seq++;
        foreach (var j in todo) { j.LegStartUtc = null; j.LegPlannedKm = null; j.LegPlannedMinutes = null; j.LegRouteSource = null; j.LegFuelAed = null; }
        await db.SaveChangesAsync(ct);
        if (!busy) { await fleet.StartNextLegAsync(day, day.LastLat, day.LastLng, ct); await db.SaveChangesAsync(ct); }
        return Ok(await DayDtoAsync(day, false, ct));
    }

    public record NextRequest(Guid JobId);

    /// <summary>v0.17.28: the donors still to visit with road km and minutes from the van (nearest first) - the driver's choice list.</summary>
    [HttpGet("day/{id:guid}/next-options")]
    public async Task<IActionResult> NextOptions(Guid id, CancellationToken ct)
    {
        var me = User.UserId();
        var day = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id && (d.DriverId == me || d.Helper1Id == me || d.Helper2Id == me || User.IsAdmin()), ct);
        if (day is null) return NotFound();
        return Ok(await fleet.NextOptionsAsync(day, ct));
    }

    /// <summary>
    /// v0.13.31 (agreed 21 Dec 2026): the driver chooses which donor to go to next (or follows the schedule). A donor the team is
    /// waiting at, who asked them to come back later, goes back into the list (nothing is closed); a donor with items already
    /// photographed must be finished first.
    /// </summary>
    [HttpPost("day/{id:guid}/next")]
    public async Task<IActionResult> ChooseNext(Guid id, [FromBody] NextRequest r, CancellationToken ct)
    {
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == id && d.DriverId == User.UserId() && d.Status == FleetDayStatus.Active, ct);
        if (day is null) return NotFound();
        var jobs = await db.FleetJobs.Where(j => j.DayId == id).OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).ToListAsync(ct);
        var pick = jobs.FirstOrDefault(j => j.Id == r.JobId);
        if (pick is null) return NotFound();
        if (await fleet.OpenUnloadAsync(id, ct) is not null)
            return BadRequest(new { message = "You are going back to the office to unload. Tap Unloaded when done (or cancel the unload) first." });
        if (pick.Status is not (FleetJobStatus.Pending or FleetJobStatus.Arrived or FleetJobStatus.Loading))
            return BadRequest(new { message = "This donor is closed. Reopen it first." });
        foreach (var busy in jobs.Where(j => j.Id != pick.Id && j.Status is FleetJobStatus.Arrived or FleetJobStatus.Loading))
        {
            if (await db.FleetItems.AnyAsync(i => i.JobId == busy.Id, ct))
                return BadRequest(new { message = $"Items are already photographed at {busy.DonorName}. Finish that donor first (Collected or another outcome)." });
            var at = (busy.ArrivedUtc ?? DateTime.UtcNow).AddHours(4);
            busy.OutcomeNote = string.Join(" · ", new[] { busy.OutcomeNote, $"Visited at {at:HH:mm}, the team will come back later" }.Where(x => !string.IsNullOrWhiteSpace(x)));
            busy.OutcomeNoteAr = null;
            busy.Status = FleetJobStatus.Pending; busy.ArrivedUtc = null; busy.LoadingUtc = null; busy.NearbyUtc = null; busy.UpdatedUtc = DateTime.UtcNow;
        }
        var seq = 1;
        var closed = jobs.Where(j => j.Status is not (FleetJobStatus.Pending or FleetJobStatus.Arrived or FleetJobStatus.Loading)).OrderBy(j => j.DoneUtc ?? DateTime.MaxValue).ToList();
        foreach (var j in closed) j.Sequence = seq++;
        pick.Sequence = seq++;
        foreach (var j in jobs.Where(j => j.Id != pick.Id && !closed.Contains(j))) j.Sequence = seq++;
        foreach (var j in jobs.Where(j => j.Status == FleetJobStatus.Pending)) { j.LegStartUtc = null; j.LegPlannedKm = null; j.LegPlannedMinutes = null; j.LegRouteSource = null; j.LegFuelAed = null; }
        await db.SaveChangesAsync(ct);
        if (pick.Status == FleetJobStatus.Pending) { await fleet.StartNextLegAsync(day, day.LastLat, day.LastLng, ct, nearest: false); await db.SaveChangesAsync(ct); }
        return Ok(await DayDtoAsync(day, false, ct));
    }

    /// <summary>v0.13.31: a closed donor is opened again (wrong outcome, or the donor called back) - on the running day it goes
    /// back into today's list; the outcome and items stay until a new outcome is given.</summary>
    [HttpPost("jobs/{id:guid}/reopen")]
    public async Task<IActionResult> Reopen(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || (job.DriverId != me.Id && !IsOffice(me))) return NotFound();
        var day = job.DayId is Guid d ? await db.FleetDays.FirstOrDefaultAsync(x => x.Id == d, ct) : null;
        if (day is null || day.Status != FleetDayStatus.Active)
            return BadRequest(new { message = "Only a donor of the running day can be reopened. For a finished day, change its outcome instead." });
        if (job.Status is FleetJobStatus.Pending or FleetJobStatus.Arrived or FleetJobStatus.Loading) return Ok(JobDto(job, new()));
        var hasItems = await db.FleetItems.AnyAsync(i => i.JobId == job.Id, ct);
        job.Status = hasItems ? FleetJobStatus.Loading : FleetJobStatus.Pending;
        await DropRescheduleCopyAsync(job, ct);
        job.DoneUtc = null; job.UpdatedUtc = DateTime.UtcNow;
        if (!hasItems) { job.ArrivedUtc = null; job.LoadingUtc = null; job.NearbyUtc = null; }
        await db.SaveChangesAsync(ct);
        return Ok(JobDto(job, new()));
    }

    /// <summary>The new-date copy a "Rescheduled" outcome made is removed when that outcome is undone (not yet started).</summary>
    private async Task DropRescheduleCopyAsync(FleetJob job, CancellationToken ct)
    {
        if (job.Status != FleetJobStatus.Rescheduled || job.RescheduleDate is not DateOnly nd) return;
        var copy = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id != job.Id && j.Date == nd && j.DonorName == job.DonorName && j.DayId == null
            && j.Status == FleetJobStatus.Pending && j.Notes != null && j.Notes.StartsWith("Rescheduled from"), ct);
        if (copy is not null) db.FleetJobs.Remove(copy);
        job.RescheduleDate = null;
    }

    public record OutcomeRequest(string Status, string? Note, string? RescheduleDate, bool? VehicleFull, string? RejectReason = null, Guid? VoiceId = null);

    [HttpPost("jobs/{id:guid}/outcome")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> Outcome(Guid id, [FromForm] string data, IFormFile? photo, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || (job.DriverId != me.Id && !IsOffice(me))) return NotFound();
        var editFrom = DateTime.UtcNow.AddHours(4).Date.AddDays(-1);   // v0.13.30: that day and the next day
        if (!IsOffice(me) && job.DayId is Guid jd && await db.FleetDays.AsNoTracking().AnyAsync(x => x.Id == jd && x.Status == FleetDayStatus.Completed
                && x.StartUtc.AddHours(4).Date < editFrom, ct))
            return BadRequest(new { message = "A finished day can be corrected on that day and the next day. After that, ask the supervisor." });
        var r = System.Text.Json.JsonSerializer.Deserialize<OutcomeRequest>(data, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        if (!Enum.TryParse<FleetJobStatus>(r.Status, true, out var st) || st is FleetJobStatus.Pending or FleetJobStatus.Arrived)
            return BadRequest(new { message = "Choose what happened." });
        var wasOpen = job.Status is FleetJobStatus.Pending or FleetJobStatus.Arrived or FleetJobStatus.Loading;
        // v0.13.39: the office (admin / supervisor) can close or cancel a donor; it says why, and the driver is told
        var byOffice = IsOffice(me) && job.DriverId != me.Id;
        if (byOffice && string.IsNullOrWhiteSpace(r.Note) && st != FleetJobStatus.Collected) return BadRequest(new { message = "Write the reason." });
        if (job.Status == FleetJobStatus.Rescheduled && !string.Equals(r.Status, "Rescheduled", StringComparison.OrdinalIgnoreCase)) await DropRescheduleCopyAsync(job, ct);
        job.Status = st; job.DoneUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(r.Note)) { job.OutcomeNote = r.Note.Trim(); job.OutcomeNoteAr = null; }
        job.VehicleFull = r.VehicleFull;
        job.RejectReason = st == FleetJobStatus.Rejected && Enum.TryParse<RejectReason>(r.RejectReason, true, out var rr) ? rr : RejectReason.None;
        // v0.12 (point 31): the spoken note (recorded first) is the outcome note, in English and Arabic
        if (r.VoiceId is Guid vid && await db.VoiceNotes.FirstOrDefaultAsync(v => v.Id == vid, ct) is { } voice)
        {
            voice.JobId = job.Id; job.OutcomeVoiceId = voice.Id;
            if (voice.Done) await fleet.ApplyVoiceAsync(voice, ct);
        }
        if (st == FleetJobStatus.Rescheduled)
        {
            var nd = ParseDate(r.RescheduleDate);
            if (nd is null || nd <= job.Date) return BadRequest(new { message = "Choose the new date." });
            job.RescheduleDate = nd;
            // a new collection on the new date, same driver unless the supervisor changes it
            db.FleetJobs.Add(new FleetJob
            {
                Date = nd.Value, DriverId = job.DriverId, AssignedUtc = job.DriverId is null ? null : DateTime.UtcNow, DonorName = job.DonorName, DonorPhone = job.DonorPhone, Address = job.Address,
                MapLink = job.MapLink, Lat = job.Lat, Lng = job.Lng, Items = job.Items,
                Notes = $"Rescheduled from {job.Date:dd MMM}" + (job.OutcomeNote is null ? "" : $": {job.OutcomeNote}"), Sequence = job.Sequence,
            });
        }
        if (photo is not null) { await using var s = photo.OpenReadStream(); job.OutcomePhotoPath = (await files.SaveAsync("fleet", Guid.NewGuid(), s)).path; }
        job.DayId ??= await db.FleetDays.Where(d => d.DriverId == me.Id && d.Status == FleetDayStatus.Active).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        job.UpdatedUtc = DateTime.UtcNow;
        audit.Log(me.Id, "FleetJob" + st + (byOffice ? "ByOffice" : ""), nameof(FleetJob), job.Id, job.OutcomeNote);
        if (byOffice && wasOpen)
            TellDriver(job.DriverId, st == FleetJobStatus.Cancelled ? "Collection cancelled by the office" : $"The office closed this donor: {StatusWord(st)}", job, job.OutcomeNote);
        if (wasOpen && job.DayId is Guid dayId && job.LegStartUtc is DateTime legStart)
            job.LegActualKm = await fleet.GpsKmAsync(dayId, legStart, job.ArrivedUtc ?? job.DoneUtc.Value, ct);
        await db.SaveChangesAsync(ct);
        // the next stop starts by itself with its own estimates (point 8)
        if (wasOpen && job.DayId is Guid did && await db.FleetDays.FirstOrDefaultAsync(d => d.Id == did && d.Status == FleetDayStatus.Active, ct) is { } day)
        {
            await fleet.StartNextLegAsync(day, job.ArrivedLat ?? day.LastLat, job.ArrivedLng ?? day.LastLng, ct);
            await db.SaveChangesAsync(ct);
        }
        if (job.DayId is Guid cd && await db.FleetDays.AsNoTracking().AnyAsync(x => x.Id == cd && x.Status == FleetDayStatus.Completed, ct))
            await reports.RefreshAsync(cd, ct);   // same-day correction: the report is made again
        return Ok(JobDto(job, new()));
    }

    // ------------------------------------------------------------------ history and live view
    /// <summary>Working days between two dates. Drivers / helpers: their own; office: everyone (or one driver).</summary>
    [HttpGet("days")]
    public async Task<IActionResult> Days([FromQuery] string? from, [FromQuery] string? to, [FromQuery] Guid? driverId, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var f = ParseDate(from) ?? Today().AddDays(-30);
        var t = ParseDate(to) ?? Today();
        var (fu, _) = DayRange(f);
        var (_, tu) = DayRange(t);
        var q = db.FleetDays.AsNoTracking().Where(d => d.StartUtc >= fu && d.StartUtc < tu);
        if (!IsOffice(me)) q = q.Where(d => d.DriverId == me.Id || d.Helper1Id == me.Id || d.Helper2Id == me.Id);
        else if (driverId is Guid id) q = q.Where(d => d.DriverId == id);
        var days = await q.OrderByDescending(d => d.StartUtc).Take(500).ToListAsync(ct);
        var list = new List<object>();
        foreach (var d in days) list.Add(await DayDtoAsync(d, false, ct));
        return Ok(list);
    }

    /// <summary>v0.14.1 "Play the day": every GPS point of the day (thinned to ~5000) with time and speed, for the replay.</summary>
    // ------------------------------------------------------------------ v0.14.4: back to the office to unload (van full)
    public record UnloadRequest(string? Reason, Guid? AfterJobId);

    [HttpPost("day/{id:guid}/unload")]
    public async Task<IActionResult> StartUnload(Guid id, [FromBody] UnloadRequest r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == id && d.DriverId == me.Id && d.Status == FleetDayStatus.Active, ct);
        if (day is null) return NotFound();
        if (await fleet.OpenUnloadAsync(id, ct) is null)
        {
            var busy = await db.FleetJobs.FirstOrDefaultAsync(j => j.DayId == id && (j.Status == FleetJobStatus.Arrived || j.Status == FleetJobStatus.Loading), ct);
            if (busy is not null && await db.FleetItems.AnyAsync(i => i.JobId == busy.Id, ct))
                return BadRequest(new { message = $"Finish {busy.DonorName} first (Done here), then go to unload." });
            if (busy is not null) { busy.Status = FleetJobStatus.Pending; busy.ArrivedUtc = null; busy.LoadingUtc = null; busy.NearbyUtc = null; busy.UpdatedUtc = DateTime.UtcNow; }
            var u = await fleet.StartUnloadAsync(day, r.Reason ?? "Button", r.AfterJobId, ct);
            var sups = await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => e.Id).ToListAsync(ct);
            var plate = await db.FleetVehicles.AsNoTracking().Where(v => v.Id == day.VehicleId).Select(v => v.PlateNo).FirstOrDefaultAsync(ct);
            var eta = u.PlannedMinutes is double pm ? $" About {Math.Round(pm)} min away." : "";
            foreach (var sid in sups)
                audit.Notify(sid, null, "Van coming back to unload", $"{me.FullName} ({plate}) is coming back to the office to unload{(u.Reason == "VehicleFull" ? " - the van is full" : "")}.{eta} Please have the team ready.", $"fleet:day:{day.Id}");
            audit.Log(me.Id, "FleetUnloadStarted", nameof(FleetDay), day.Id, u.Reason);
            await db.SaveChangesAsync(ct);
        }
        return Ok(await DayDtoAsync(day, false, ct));
    }

    [HttpPost("day/{id:guid}/unload/arrived")]
    public async Task<IActionResult> UnloadArrived(Guid id, CancellationToken ct)
    {
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == id && d.DriverId == User.UserId(), ct);
        if (day is null) return NotFound();
        if (await fleet.OpenUnloadAsync(id, ct) is { } u && u.ArrivedUtc is null) { u.ArrivedUtc = DateTime.UtcNow; u.UpdatedUtc = DateTime.UtcNow; await db.SaveChangesAsync(ct); }
        return Ok(await DayDtoAsync(day, false, ct));
    }

    [HttpPost("day/{id:guid}/unload/done")]
    public async Task<IActionResult> UnloadDone(Guid id, CancellationToken ct)
    {
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == id && d.DriverId == User.UserId(), ct);
        if (day is null) return NotFound();
        if (await fleet.OpenUnloadAsync(id, ct) is { } u) { await fleet.FinishUnloadAsync(day, u, ct); await db.SaveChangesAsync(ct); }
        return Ok(await DayDtoAsync(day, false, ct));
    }

    [HttpPost("day/{id:guid}/unload/cancel")]
    public async Task<IActionResult> UnloadCancel(Guid id, CancellationToken ct)
    {
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == id && d.DriverId == User.UserId(), ct);
        if (day is null) return NotFound();
        if (await fleet.OpenUnloadAsync(id, ct) is { } u)
        {
            u.CancelledUtc = DateTime.UtcNow; u.UpdatedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await fleet.StartNextLegAsync(day, day.LastLat, day.LastLng, ct);
            await db.SaveChangesAsync(ct);
        }
        return Ok(await DayDtoAsync(day, false, ct));
    }

    public record BestOrderRequest(string Date, Guid DriverId);

    /// <summary>v0.15 (agreed 24 Dec 2026): the office puts a driver's donors for a date in the best order (least driving with
    /// live traffic, from the office and back). Donors already visited keep their place.</summary>
    [HttpPost("plan/best-order")]
    public async Task<IActionResult> BestOrder([FromBody] BestOrderRequest r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var date = ParseDate(r.Date);
        if (date is null) return BadRequest(new { message = "Choose a date." });
        var jobs = await db.FleetJobs.Where(j => j.Date == date && j.DriverId == r.DriverId && j.Status != FleetJobStatus.Cancelled).OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).ToListAsync(ct);
        if (jobs.Count == 0) return BadRequest(new { message = "This driver has no donors that day." });
        var s = await settings.GetAsync();
        var done = jobs.Where(j => j.Status != FleetJobStatus.Pending).ToList();
        var todo = jobs.Where(j => j.Status == FleetJobStatus.Pending).ToList();
        var day = await db.FleetDays.AsNoTracking().Where(d => d.DriverId == r.DriverId && d.Status == FleetDayStatus.Active).OrderByDescending(d => d.StartUtc).FirstOrDefaultAsync(ct);
        double la = day?.LastLat ?? s.OfficeLat, lo = day?.LastLng ?? s.OfficeLng;
        var plan = await HttpContext.RequestServices.GetRequiredService<RoutePlanner>().BestOrderAsync(la, lo, s.OfficeLat, s.OfficeLng,
            todo.Select(j => new StopPoint(j.Id, j.Lat, j.Lng)).ToList(), ct);
        var seq = 1;
        foreach (var j in done.OrderBy(j => j.DoneUtc ?? j.ArrivedUtc ?? DateTime.MaxValue)) j.Sequence = seq++;
        foreach (var id in plan.Order) todo.First(j => j.Id == id).Sequence = seq++;
        foreach (var j in todo) { j.LegStartUtc = null; j.LegPlannedKm = null; j.LegPlannedMinutes = null; j.LegRouteSource = null; j.LegFuelAed = null; }
        audit.Log(me.Id, "FleetBestOrder", nameof(FleetJob), null, $"{r.Date}: {todo.Count} donors, {plan.Source}");
        await db.SaveChangesAsync(ct);
        if (day is not null) { var live = await db.FleetDays.FirstAsync(d => d.Id == day.Id, ct); await fleet.StartNextLegAsync(live, live.LastLat, live.LastLng, ct); await db.SaveChangesAsync(ct); }
        return Ok(new { plan.Km, plan.Minutes, plan.Source, count = todo.Count,
            order = plan.Order.Select(id => todo.First(j => j.Id == id).DonorName) });
    }

    [HttpGet("days/{id:guid}/playback")]
    public async Task<IActionResult> Playback(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var d = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || !IsOffice(me)) return NotFound();
        var pts = await db.FleetPoints.AsNoTracking().Where(p => p.DayId == id).OrderBy(p => p.Utc)
            .Select(p => new { p.Utc, p.Lat, p.Lng, p.SpeedKmh, AccuracyM = (double?)p.AccuracyM }).ToListAsync(ct);
        // v0.15: the phone recorded (almost) nothing - use the van's GPS tracker (Falcon import) for that time, when there is one
        var source = "phone";
        // v0.17.85: a van followed by its Falcon tracker plays back the tracker's route
        var trackedDay = await FalconSync.DayTrackedAsync(db, d, ct);
        if (pts.Count < 10 || trackedDay)
        {
            var vanPlate = TrackerController.Digits(await db.FleetVehicles.AsNoTracking().Where(v => v.Id == d.VehicleId).Select(v => v.PlateNo).FirstOrDefaultAsync(ct));
            var end = d.EndUtc ?? DateTime.UtcNow;
            if (vanPlate is not null)
            {
                var tp = await db.TrackerPoints.AsNoTracking().Where(p => p.Plate == vanPlate && p.Utc >= d.StartUtc.AddMinutes(-5) && p.Utc <= end.AddMinutes(5)).OrderBy(p => p.Utc)
                    .Select(p => new { p.Utc, p.Lat, p.Lng, p.SpeedKmh, AccuracyM = (double?)null }).ToListAsync(ct);
                if (tp.Count > pts.Count || (trackedDay && tp.Count >= 10)) { pts = tp; source = "tracker"; }
            }
        }
        // v0.14.2: drop poor fixes (over 80 m accuracy) and points that jump faster than a van can drive
        var good = pts.Where(p => p.AccuracyM is null || p.AccuracyM <= 80).ToList();
        var clean = new List<(DateTime Utc, double Lat, double Lng, double? V)>();
        foreach (var p in good)
        {
            if (clean.Count > 0)
            {
                var l = clean[^1];
                var km1 = GeoMath.HaversineKm(l.Lat, l.Lng, p.Lat, p.Lng);
                var h = (p.Utc - l.Utc).TotalHours;
                if (h > 0 && km1 / h > 160) continue;
            }
            clean.Add((p.Utc, p.Lat, p.Lng, p.SpeedKmh));
        }
        var step = Math.Max(1, clean.Count / 6000);
        var list = clean.Where((_, n) => n % step == 0 || n == clean.Count - 1).ToList();
        double km = 0;
        var outp = new List<object>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            if (i > 0)
            {
                var step1 = GeoMath.HaversineKm(list[i - 1].Lat, list[i - 1].Lng, list[i].Lat, list[i].Lng);
                if (step1 > 0.015 || (list[i].V ?? 0) > 5) km += step1;   // standing still: GPS drift is not distance
            }
            outp.Add(new { t = DateTime.SpecifyKind(list[i].Utc, DateTimeKind.Utc), lat = list[i].Lat, lng = list[i].Lng, v = list[i].V, km = Math.Round(km, 3) });
        }
        var (l100, price, plate) = await fleet.FuelRateAsync(d.VehicleId, d.StartUtc, ct);   // v0.14.4: the fleet van's own figure
        return Ok(new { points = outp, plate, lPer100Km = l100, pricePerLitre = price, source });
    }

    [HttpGet("days/{id:guid}")]
    public async Task<IActionResult> Day(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var d = await db.FleetDays.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || (!IsOffice(me) && d.DriverId != me.Id && d.Helper1Id != me.Id && d.Helper2Id != me.Id)) return NotFound();
        if (d.Status == FleetDayStatus.Active) { await SummariseAsync(d, ct); await db.SaveChangesAsync(ct); }   // live figures
        // v0.13.47: a finished day from before the new stop rule is checked again once (its stops kept the old rule)
        else if (d.StartUtc > DateTime.UtcNow.AddDays(-90) && !await db.AppSettings.AnyAsync(x => x.Key == "Stops.v0.13.47." + d.Id, ct))
        {
            await SummariseAsync(d, ct);
            db.AppSettings.Add(new AppSetting { Key = "Stops.v0.13.47." + d.Id, Value = "1" });
            await db.SaveChangesAsync(ct);
        }
        // v0.13.49: the same item on two photos of one donor is marked for the team to confirm
        foreach (var jid in await db.FleetJobs.Where(x => x.DayId == d.Id).Select(x => x.Id).ToListAsync(ct)) await fleet.FlagDuplicatesAsync(jid, ct);
        return Ok(await DayDtoAsync(d, true, ct));
    }

    /// <summary>Vehicles out now with their last position (supervisor, manager, admin).</summary>
    [HttpGet("live")]
    public async Task<IActionResult> Live(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var days = await db.FleetDays.AsNoTracking().Where(d => d.Status == FleetDayStatus.Active).ToListAsync(ct);
        var list = new List<object>();
        foreach (var d in days) list.Add(await DayDtoAsync(d, false, ct));
        return Ok(list);
    }

    [HttpGet("photo/{kind}/{id:guid}")]
    public async Task<IActionResult> Photo(string kind, Guid id, CancellationToken ct, [FromQuery(Name = "thumb")] string? thumbArg = null, [FromQuery] string? whole = null)
    {
        var me = await MeAsync(ct);
        string? path = null, crop = null;
        if (kind is "start" or "end")
        {
            var d = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d is not null && (IsOffice(me) || d.DriverId == me.Id || d.Helper1Id == me.Id || d.Helper2Id == me.Id))
                path = kind == "start" ? d.StartPhotoPath : d.EndPhotoPath;
        }
        else if (kind == "job")
        {
            var j = await db.FleetJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (j is not null && (IsOffice(me) || j.DriverId == me.Id || await HelperOfAsync(me.Id, j, ct))) path = j.OutcomePhotoPath;
        }
        else if (kind == "item")
        {
            var i = await db.FleetItems.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            // v0.17.74: stock-in entries (warehouse, handover, bought) are hidden from the donor-visit lists - their item photos still show
            var j = i is null ? null : await db.FleetJobs.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == i.JobId, ct);
            if (j is not null && (IsOffice(me) || j.DriverId == me.Id || await HelperOfAsync(me.Id, j, ct))) { path = i!.PhotoPath; crop = i.CropBox; }
        }
        if (path is null) return NotFound();
        var full = files.FullPath(path);
        // v0.15.1: the small preview ("?thumb=1" or "?thumb=true"); made here for older photos that came without one
        var thumb = thumbArg is "1" or "true" or "True";
        // v0.15.2: an item on a shared photo shows its own part of it everywhere ("?whole=1" = the whole photo)
        if (System.IO.File.Exists(full) && (thumb || crop is not null))
            full = await Thumbnails.ItemImageAsync(full, whole is "1" or "true" ? null : crop, thumb);
        // item pictures can change (cut out later): the browser checks again (a quick "not changed" answer when the same)
        Response.Headers.CacheControl = kind == "item" ? "private, no-cache" : "private, max-age=86400";
        return System.IO.File.Exists(full) ? PhysicalFile(full, "image/jpeg", System.IO.File.GetLastWriteTimeUtc(full), new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{System.IO.File.GetLastWriteTimeUtc(full).Ticks:x}-{Path.GetFileName(full).GetHashCode():x}\"")) : NotFound();
    }

    // ------------------------------------------------------------------ planning (supervisor, manager, admin)
    public record JobUpsert(string Date, Guid? DriverId, string DonorName, string? DonorPhone, string? Address, string? MapLink,
        double? Lat, double? Lng, string? Items, string? Notes, int? Sequence);

    [HttpPost("jobs")]
    public async Task<IActionResult> AddJob([FromBody] JobUpsert r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var d = ParseDate(r.Date);
        if (d is null || string.IsNullOrWhiteSpace(r.DonorName)) return BadRequest(new { message = "Date and donor name are needed." });
        var job = new FleetJob { CreatedById = me.Id };   // v0.17.32: counts as a donor call accepted by him
        Apply(job, r, d.Value);
        await fleet.ApplyPinAsync(job, ct);
        await LinkToRunningDayAsync(job, ct);
        db.FleetJobs.Add(job);
        TellDriver(job.DriverId, "New collection assigned", job);
        await db.SaveChangesAsync(ct);
        return Ok(JobDto(job, new()));
    }

    /// <summary>v0.13.4: the driver (and the day's helpers see it in the schedule) is told about a new or changed collection,
    /// with the details. Shown in the app's bell, as a banner on Today and as a phone alert while the app is active.</summary>
    private static string StatusWord(FleetJobStatus s) => s switch
    {
        FleetJobStatus.Collected => "collected", FleetJobStatus.Rejected => "rejected", FleetJobStatus.NotAvailable => "not available",
        FleetJobStatus.Rescheduled => "rescheduled", FleetJobStatus.Cancelled => "cancelled", _ => s.ToString().ToLowerInvariant(),
    };

    public record BulkJobs(List<Guid> Ids, bool SetDriver, Guid? DriverId, string? Date);

    /// <summary>v0.13.39: several donors not visited yet get a driver and / or a date at once. Each driver gets ONE notice listing
    /// his new donors (and one when donors are taken from him), not one per donor.</summary>
    [HttpPost("jobs/bulk")]
    public async Task<IActionResult> Bulk([FromBody] BulkJobs r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var date = string.IsNullOrWhiteSpace(r.Date) ? null : ParseDate(r.Date);
        if (!string.IsNullOrWhiteSpace(r.Date) && date is null) return BadRequest(new { message = "Choose a valid date." });
        if (!r.SetDriver && date is null) return BadRequest(new { message = "Choose a driver or a date." });
        if (r.SetDriver && r.DriverId is Guid dv && !await db.Employees.AnyAsync(e => e.Id == dv && e.IsActive, ct)) return BadRequest(new { message = "Driver not found." });
        var jobs = await db.FleetJobs.Where(j => r.Ids.Contains(j.Id)).ToListAsync(ct);
        var skipped = jobs.Count(j => j.Status != FleetJobStatus.Pending);
        var gained = new Dictionary<Guid, List<FleetJob>>(); var lost = new Dictionary<Guid, List<FleetJob>>();
        var changed = 0;
        foreach (var j in jobs.Where(j => j.Status == FleetJobStatus.Pending))
        {
            var oldDrv = j.DriverId; var oldDate = j.Date;
            var newDrv = r.SetDriver ? r.DriverId : j.DriverId; var newDate = date ?? j.Date;
            if (newDrv == oldDrv && newDate == oldDate) continue;
            j.DriverId = newDrv; j.Date = newDate; j.DayId = null; j.Sequence = 0; j.UpdatedUtc = DateTime.UtcNow;
            if (newDrv is not null) j.AssignedUtc = DateTime.UtcNow;   // v0.16
            await LinkToRunningDayAsync(j, ct);
            if (oldDrv is Guid o && o != newDrv) (lost.TryGetValue(o, out var l) ? l : lost[o] = new()).Add(j);
            if (newDrv is Guid n) (gained.TryGetValue(n, out var g) ? g : gained[n] = new()).Add(j);
            changed++;
        }
        string When(DateOnly d) => d == Today() ? "today" : d == Today().AddDays(1) ? "tomorrow" : d.ToString("ddd d MMM", System.Globalization.CultureInfo.InvariantCulture);
        string List(List<FleetJob> js) { var t = string.Join(" · ", js.Take(8).Select(j => $"{j.DonorName} ({When(j.Date)})")); return js.Count > 8 ? t + $" · +{js.Count - 8} more" : t; }
        foreach (var (drv, js) in gained)
        {
            foreach (var j in js) foreach (var n in db.Notifications.Where(n => n.RecipientId == drv && n.Link == $"fleet:{j.Id}" && !n.IsRead).ToList()) db.Notifications.Remove(n);
            audit.Notify(drv, null, js.Count == 1 ? "New collection for you" : $"{js.Count} collections for you", List(js), js.Count == 1 ? $"fleet:{js[0].Id}" : $"fleet:list:{DateTime.UtcNow.Ticks}");
        }
        foreach (var (drv, js) in lost)
            audit.Notify(drv, null, js.Count == 1 ? "A collection was moved to another driver" : $"{js.Count} collections moved to another driver", List(js), $"fleet:list:{DateTime.UtcNow.Ticks}");
        audit.Log(me.Id, "FleetJobsBulk", nameof(FleetJob), null, $"{changed} donors · driver {(r.SetDriver ? r.DriverId?.ToString() ?? "none" : "kept")} · date {date?.ToString() ?? "kept"}");
        await db.SaveChangesAsync(ct);
        return Ok(new { changed, skipped });
    }

    private void TellDriver(Guid? driverId, string title, FleetJob job, string? extra = null)
    {
        if (driverId is not Guid id) return;
        var when = job.Date == Today() ? "today" : job.Date == Today().AddDays(1) ? "tomorrow" : job.Date.ToString("ddd d MMM", System.Globalization.CultureInfo.InvariantCulture);
        var body = $"{job.DonorName} · {when}" + (string.IsNullOrWhiteSpace(job.Address) ? "" : $" · {job.Address}") +
                   (string.IsNullOrWhiteSpace(job.Items) ? "" : $" · {job.Items}") + (extra is null ? "" : $" · {extra}");
        // v0.13.35: one notice per donor for the driver: an older unread notice about the same donor is replaced, not repeated
        var link = $"fleet:{job.Id}";
        foreach (var n in db.Notifications.Where(n => n.RecipientId == id && n.Link == link && !n.IsRead).ToList()) db.Notifications.Remove(n);
        audit.Notify(id, null, title, body.Length > 480 ? body[..480] : body, link);
    }

    [HttpPut("jobs/{id:guid}")]
    public async Task<IActionResult> EditJob(Guid id, [FromBody] JobUpsert r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        var d = ParseDate(r.Date);
        if (job is null) return NotFound();
        // v0.13.6: a stop with an outcome is a finished record; changing it would make its report misleading
        if (job.Status is not (FleetJobStatus.Pending or FleetJobStatus.Arrived or FleetJobStatus.Loading))
            return BadRequest(new { message = "This collection is finished and can't be edited. Its record and report stay as they were." });
        if (d is null || string.IsNullOrWhiteSpace(r.DonorName)) return BadRequest(new { message = "Date and donor name are needed." });
        // v0.13.38: a donor moved to another driver or another date leaves the running day (tomorrow's donors were showing in today's list)
        if ((job.DriverId != r.DriverId || job.Date != d.Value) && job.Status == FleetJobStatus.Pending) { job.DayId = null; job.Sequence = 0; }
        var oldDriver = job.DriverId; var oldDate = job.Date; var oldAddr = job.Address;
        Apply(job, r, d.Value);
        if (oldDriver != job.DriverId)
        {
            if (oldDriver is Guid od) TellDriver(od, "Collection moved to another driver", job);
            TellDriver(job.DriverId, "New collection assigned", job);
        }
        else if (oldDate != job.Date || oldAddr != job.Address) TellDriver(job.DriverId, "Collection changed", job);
        if (job.DayId is null) await LinkToRunningDayAsync(job, ct);
        job.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(JobDto(job, new()));
    }

    [HttpDelete("jobs/{id:guid}")]
    public async Task<IActionResult> DeleteJob(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return NotFound();
        if (job.Status != FleetJobStatus.Pending) return BadRequest(new { message = "The driver already worked on this donor. It can't be deleted." });
        TellDriver(job.DriverId, "Collection cancelled by the office", job);
        db.FleetJobs.Remove(job);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>A donor added for today to a driver who is already out joins that driver's running day.</summary>
    private async Task LinkToRunningDayAsync(FleetJob job, CancellationToken ct)
    {
        if (job.Date != Today() || job.DriverId is not Guid drv) return;
        var day = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.DriverId == drv && x.Status == FleetDayStatus.Active, ct);
        if (day is null) return;
        job.DayId = day.Id; job.VehicleId = day.VehicleId;
        if (job.Sequence == 0) job.Sequence = 1 + (await db.FleetJobs.Where(x => x.DayId == day.Id).MaxAsync(x => (int?)x.Sequence, ct) ?? 0);
    }

    // ------------------------------------------------------------------ Excel upload of the day's donors (point 1)
    /// <summary>
    /// Supervisor uploads the donors as Excel (.xlsx) or CSV. Columns (any order, English or Arabic headings): Date, Driver
    /// (employee no. or name), Donor, Mobile, Address / Area, Map link (or "lat, lng"), Items, Note, Order.
    /// A row for the same donor, date and driver that is already planned is updated instead of added twice.
    /// </summary>
    [HttpPost("jobs/import")]
    [RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> Import(IFormFile file, [FromForm] string? date, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        List<string[]> rows;
        await using (var st = file.OpenReadStream())
            rows = SheetReader.ReadAny(st, file.FileName);
        if (rows.Count < 2) return BadRequest(new { message = "The file has no rows under the headings." });
        // v0.13.38: the heading row may sit under a title; "Driver name" is the driver, not the donor
        var hr = Enumerable.Range(0, Math.Min(10, rows.Count)).FirstOrDefault(r => rows[r].Any(h => { var x = h.Trim().ToLowerInvariant(); return x.Contains("donor") || x.Contains("المتبرع") || x == "name" || x == "الاسم"; }));
        if (hr > 0) rows = rows.Skip(hr).ToList();
        var head = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToArray();
        var taken = new HashSet<int>();
        int Col(params string[] names)
        {
            var c = Array.FindIndex(head, h => names.Any(n => h == n));
            if (c < 0 || taken.Contains(c)) c = Enumerable.Range(0, head.Length).FirstOrDefault(k => !taken.Contains(k) && names.Any(n => head[k].Contains(n)), -1);
            if (c >= 0) taken.Add(c);
            return c;
        }
        int cDrv = Col("driver", "employee", "staff", "assigned", "السائق", "الموظف"), cDate = Col("date", "appointment", "day", "schedule", "التاريخ", "الموعد", "اليوم"),
            cDonor = Col("donor", "name", "المتبرع", "الاسم"),
            cPhone = Col("mobile", "phone", "contact", "الهاتف", "الجوال", "رقم"), cAddr = Col("address", "area", "location name", "العنوان", "المنطقة"),
            cMap = Col("map", "google", "lat", "الخريطة", "الموقع"), cItems = Col("item", "الأغراض", "المواد"), cNote = Col("note", "ملاحظ"),
            cSeq = Col("order", "sequence", "seq", "الترتيب");
        if (cDonor < 0) return BadRequest(new { message = "A \"Donor\" column is needed." });
        var fallback = ParseDate(date) ?? Today();
        var crew = (await db.Employees.AsNoTracking().Where(e => e.IsActive)
            .Select(e => new { e.Id, e.EmployeeNo, e.FullName, e.FleetRole }).ToListAsync(ct))
            .Select(e => new CrewName(e.Id, e.EmployeeNo, e.FullName, e.FleetRole)).ToList();
        int added = 0, updated = 0;
        var problems = new List<string>();
        var newFor = new Dictionary<Guid, int>();
        for (var i = 1; i < rows.Count; i++)
        {
            string Cell(int c) => c >= 0 && c < rows[i].Length ? rows[i][c].Trim() : "";
            var donor = Cell(cDonor);
            if (donor.Length == 0) continue;
            var d = SheetReader.ParseDate(Cell(cDate)) ?? fallback;
            Guid? drv = null;
            var dn = Cell(cDrv);
            if (dn.Length > 0)
            {
                var (hit, why) = MatchCrew(crew, dn);
                if (hit is null) problems.Add($"Row {i + 1}: driver \"{dn}\" {why}, left unassigned.");
                drv = hit?.Id;
            }
            var req = new JobUpsert(d.ToString("yyyy-MM-dd"), drv, donor, NullIf(Cell(cPhone)), NullIf(Cell(cAddr)), NullIf(Cell(cMap)), null, null,
                NullIf(Cell(cItems)), NullIf(Cell(cNote)), int.TryParse(Cell(cSeq), out var sq) ? sq : i);
            var existing = await db.FleetJobs.FirstOrDefaultAsync(j => j.Date == d && j.DriverId == drv && j.DonorName == donor && j.Status == FleetJobStatus.Pending, ct);
            if (existing is null && drv is Guid nd) newFor[nd] = newFor.GetValueOrDefault(nd) + 1;
            if (existing is not null) { Apply(existing, req, d); existing.UpdatedUtc = DateTime.UtcNow; updated++; continue; }
            var job = new FleetJob { CreatedById = User.UserId() };
            Apply(job, req, d);
            await fleet.ApplyPinAsync(job, ct);
            await LinkToRunningDayAsync(job, ct);
            db.FleetJobs.Add(job);

            added++;
        }
        audit.Log(me.Id, "FleetJobsImported", nameof(FleetJob), null, $"{file.FileName}: {added} added, {updated} updated");
        foreach (var (drvId, n) in newFor)
            audit.Notify(drvId, null, "New collections assigned", $"{n} new donor{(n == 1 ? "" : "s")} added to your schedule. Open Schedule to see them.", "fleet:schedule");
        await db.SaveChangesAsync(ct);
        await FleetDuplicates.ArchiveExactAsync(db, ct);   // v0.13.42
        return Ok(new { added, updated, problems });
    }

    private static string? NullIf(string s) => s.Length == 0 ? null : s;

    private sealed record CrewName(Guid Id, string EmployeeNo, string FullName, FleetRole Role);

    /// <summary>v0.13.38: a driver written as staff write it: employee no., full name, or just one name ("yousaf", "Khalid"),
    /// with small spelling differences (Yousaf / Yousif / Yusuf). Drivers come before helpers and other staff.</summary>
    private static (CrewName? hit, string why) MatchCrew(List<CrewName> crew, string written)
    {
        static string N(string x) => new string(x.ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch) || ch == ' ').ToArray()).Trim();
        var w = N(written);
        if (w.Length == 0) return (null, "is empty");
        var byNo = crew.FirstOrDefault(c => string.Equals(c.EmployeeNo, written.Trim(), StringComparison.OrdinalIgnoreCase));
        if (byNo is not null) return (byNo, "");
        var exact = crew.Where(c => N(c.FullName) == w).ToList();
        if (exact.Count == 1) return (exact[0], "");
        var wt = w.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        static int Lev(string a, string b)
        {
            var d = new int[b.Length + 1];
            for (var j = 0; j <= b.Length; j++) d[j] = j;
            for (var i = 1; i <= a.Length; i++)
            {
                var prev = d[0]; d[0] = i;
                for (var j = 1; j <= b.Length; j++) { var t = d[j]; d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1)); prev = t; }
            }
            return d[b.Length];
        }
        // how well the written words fit a person's name: 3 = same word, 2 = one letter off, 1 = start of a word
        int Fit(CrewName c)
        {
            var nt = N(c.FullName).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var total = 0;
            foreach (var t in wt)
            {
                var best = nt.Select(n => n == t ? 3 : t.Length >= 4 && Lev(n, t) <= (t.Length >= 6 ? 2 : 1) ? 2 : t.Length >= 3 && n.StartsWith(t) ? 1 : 0).DefaultIfEmpty(0).Max();
                if (best == 0) return 0;
                total += best;
            }
            return total;
        }
        var scored = crew.Select(c => (c, fit: Fit(c))).Where(x => x.fit > 0).ToList();
        if (scored.Count == 0) return (null, "not found");
        var top = scored.Max(x => x.fit);
        var best = scored.Where(x => x.fit == top).Select(x => x.c).ToList();
        if (best.Count > 1) { var drivers = best.Where(c => c.Role == FleetRole.Driver).ToList(); if (drivers.Count >= 1) best = drivers; }
        if (best.Count == 1) return (best[0], "");
        return (null, $"matches {best.Count} people ({string.Join(", ", best.Take(3).Select(b => b.FullName))}) - write the full name or employee no.");
    }

    private static void Apply(FleetJob job, JobUpsert r, DateOnly d)
    {
        var placeChanged = (job.MapLink ?? "") != (r.MapLink?.Trim() ?? "") || (job.Address ?? "") != (r.Address?.Trim() ?? "");
        if (r.DriverId is not null && (job.DriverId != r.DriverId || job.Date != d)) job.AssignedUtc = DateTime.UtcNow;   // v0.16
        job.Date = d; job.DriverId = r.DriverId; job.DonorName = r.DonorName.Trim(); job.DonorPhone = r.DonorPhone?.Trim();
        job.Address = r.Address?.Trim(); job.MapLink = r.MapLink?.Trim(); job.Items = r.Items?.Trim(); job.Notes = r.Notes?.Trim();
        job.Sequence = r.Sequence ?? job.Sequence;
        if (r.Lat is not null && r.Lng is not null) { job.Lat = r.Lat; job.Lng = r.Lng; job.PinApprox = false; }
        else if (MapLinkCoords(r.MapLink) is { } c) { job.Lat = c.lat; job.Lng = c.lng; job.PinApprox = false; }
        else if (job.Lat is null || (placeChanged && !job.PinCorrected))
        {
            // v0.13.45: short links and addresses are opened / looked up by the server (DonorLocator)
            if (placeChanged) { job.Lat = null; job.Lng = null; job.PinApprox = false; }
            job.GeoTriedUtc = null; DonorLocator.Kick();
        }
    }

    /// <summary>Coordinates written in a Google Maps link (…@25.23,55.56… or ?q=25.23,55.56 or …!3d25.23!4d55.56).</summary>
    public static (double lat, double lng)? MapLinkCoords(string? link)
    {
        if (string.IsNullOrWhiteSpace(link)) return null;
        var pats = new[] { @"!3d(-?\d+\.\d+)!4d(-?\d+\.\d+)", @"@(-?\d+\.\d+),(-?\d+\.\d+)", @"[?&](?:q|query|ll|destination)=(-?\d+\.\d+)(?:,|%2C)\s*(-?\d+\.\d+)", @"^\s*(-?\d+\.\d+)\s*,\s*(-?\d+\.\d+)\s*$" };
        foreach (var p in pats)
        {
            var m = System.Text.RegularExpressions.Regex.Match(link, p);
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var la)
                && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lo)
                && Math.Abs(la) <= 90 && Math.Abs(lo) <= 180) return (la, lo);
        }
        return null;
    }

    // ------------------------------------------------------------------ shapes sent to the apps
    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var l = ids.Distinct().ToList();
        return l.Count == 0 ? new() : await db.Employees.AsNoTracking().Where(e => l.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
    }

    /// <summary>The job's fields plus the driver's phone and the van's plate, as one JSON object.</summary>
    private static Dictionary<string, object?> Merge(object job, string? driverPhone, string? vehiclePlate)
    {
        var o = System.Text.Json.JsonSerializer.SerializeToElement(job, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var dict = new Dictionary<string, object?>();
        foreach (var p in o.EnumerateObject()) dict[p.Name] = p.Value.Clone();
        dict["driverPhone"] = driverPhone; dict["vehiclePlate"] = vehiclePlate;
        return dict;
    }

    private object JobDto(FleetJob j, Dictionary<Guid, string> names, List<FleetItem>? items = null)
    {
        var times = FleetCalc.Times(j.LegStartUtc, j.ArrivedUtc, j.LoadingUtc, j.DoneUtc);
        var mine = items?.Where(i => i.JobId == j.Id).ToList();
        var stage = j.Status switch
        {
            FleetJobStatus.Pending => j.NearbyUtc is null ? "Driving" : "Nearby",
            FleetJobStatus.Arrived => "Waiting",
            FleetJobStatus.Loading => "Loading",
            _ => "Done",
        };
        var stageSince = stage switch { "Driving" => j.LegStartUtc, "Nearby" => j.NearbyUtc, "Waiting" => j.ArrivedUtc, "Loading" => j.LoadingUtc, _ => j.DoneUtc };
        return new
        {
            j.Id, date = j.Date.ToString("yyyy-MM-dd"), j.DriverId, driverName = j.DriverId is Guid d ? names.GetValueOrDefault(d) : null,
            j.DayId, j.DonorName, j.DonorPhone, j.Address, j.MapLink, j.Lat, j.Lng, j.Items, j.Notes, j.Sequence,
            status = j.Status.ToString(), j.ArrivedUtc, j.TrackerArrivedUtc, j.TrackerLeftUtc, j.ArrivedDistanceM, j.DoneUtc, j.OutcomeNote, j.OutcomeNoteAr, hasPhoto = j.OutcomePhotoPath != null,
            rescheduleDate = j.RescheduleDate?.ToString("yyyy-MM-dd"), j.VehicleFull,
            minutesThere = j.ArrivedUtc is DateTime a ? Math.Round(((j.DoneUtc ?? DateTime.UtcNow) - a).TotalMinutes) : (double?)null,
            // v0.12
            stage, stageSince, stageMinutes = stageSince is DateTime ss && stage != "Done" ? Math.Round((DateTime.UtcNow - ss).TotalMinutes) : (double?)null,
            j.NearbyUtc, j.LoadingUtc, j.CallCount, j.LegStartUtc, j.LegPlannedKm, j.LegPlannedMinutes, j.LegRouteSource, j.LegFuelAed, j.EtaKm, j.EtaMinutes, j.EtaUtc, j.LegActualKm, j.PinCorrected, j.PinApprox, j.ArrivedPressedUtc,
            rejectReason = j.RejectReason == RejectReason.None ? null : j.RejectReason.ToString(), voiceId = j.OutcomeVoiceId,
            driveMinutes = times.DriveMinutes, waitingMinutes = times.WaitingMinutes, loadingMinutes = times.LoadingMinutes,
            itemsCollected = mine?.Where(i => i.Condition != ItemCondition.Rejected).Sum(i => i.Count),
            itemsRejected = mine?.Where(i => i.Condition == ItemCondition.Rejected).Sum(i => i.Count),
            valueLowAed = mine?.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)),
            itemsToConfirm = mine?.Count(i => !i.Confirmed),
        };
    }

    private static (double? km, double? min) UnloadLeft(FleetUnload u, FleetDay d, double oLat, double oLng)
    {
        if (u.DoneUtc is not null || u.ArrivedUtc is not null || d.LastLat is not double la || d.LastLng is not double lo) return (null, null);
        var km = Math.Round(GeoMath.HaversineKm(la, lo, oLat, oLng) * 1.35, 1);
        var h = DateTime.UtcNow.AddHours(4).Hour;
        return (km, km < 0.3 ? 0 : Math.Round(km / (h is >= 7 and < 10 or >= 16 and < 20 ? 28 : 38) * 60 + 2));
    }

    private static object UnloadDto(FleetUnload u, FleetDay d, double oLat, double oLng)
    {
        var now = DateTime.UtcNow;
        var stage = u.DoneUtc is not null ? "Done" : u.ArrivedUtc is not null ? "Unloading" : "Driving";
        var (kmLeft, minLeft) = UnloadLeft(u, d, oLat, oLng);
        return new
        {
            u.Id, u.Reason, u.AfterJobId, u.StartUtc, u.ArrivedUtc, u.ArrivedAuto, u.DoneUtc, stage, u.PlannedKm, u.PlannedMinutes, u.RouteSource,
            km = u.ActualKm, u.FuelAed, kmLeft, minutesLeft = minLeft, lat = oLat, lng = oLng,
            driveMinutes = u.ArrivedUtc is DateTime a ? Math.Round((a - u.StartUtc).TotalMinutes) : Math.Round((now - u.StartUtc).TotalMinutes),
            unloadMinutes = u.ArrivedUtc is DateTime a2 ? Math.Round(((u.DoneUtc ?? now) - a2).TotalMinutes) : (double?)null,
            totalMinutes = Math.Round(((u.DoneUtc ?? now) - u.StartUtc).TotalMinutes),
        };
    }

    private async Task<object> DayDtoAsync(FleetDay d, bool detail, CancellationToken ct)
    {
        var names = await NamesAsync(new[] { d.DriverId, d.Helper1Id ?? Guid.Empty, d.Helper2Id ?? Guid.Empty }.Where(x => x != Guid.Empty), ct);
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d.VehicleId, ct);
        // v0.13.38: a donor not visited yet whose date is not this day's goes back to its own date
        var dayDate = DateOnly.FromDateTime(d.StartUtc.AddHours(4));
        // v0.13.45: also a donor of another date closed without any visit (it showed in this day's timeline)
        var stray = await db.FleetJobs.Where(j => j.DayId == d.Id && j.Date != dayDate && j.ArrivedUtc == null && !db.FleetItems.Any(i => i.JobId == j.Id)).ToListAsync(ct);
        if (stray.Count > 0) { foreach (var j in stray) { j.DayId = null; j.Sequence = 0; } await db.SaveChangesAsync(ct); }
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.DayId == d.Id).OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).ToListAsync(ct);
        var jobIds = jobs.Select(j => j.Id).ToList();
        var items = await db.FleetItems.AsNoTracking().Where(i => jobIds.Contains(i.JobId)).ToListAsync(ct);
        var running = d.Status == FleetDayStatus.Active;
        var minutes = ((d.EndUtc ?? DateTime.UtcNow) - d.StartUtc).TotalMinutes;
        object? route = null, stops = null;
        List<FleetStop> stopRows = new();
        if (detail)
        {
            var pts = await db.FleetPoints.AsNoTracking().Where(p => p.DayId == d.Id).OrderBy(p => p.Utc).Select(p => new { p.Lat, p.Lng, p.Utc, p.SpeedKmh }).ToListAsync(ct);
            var step = Math.Max(1, pts.Count / 800);   // at most ~800 points for the maps
            route = pts.Where((_, n) => n % step == 0 || n == pts.Count - 1).ToList();
            stopRows = await db.FleetStops.AsNoTracking().Where(s => s.DayId == d.Id).OrderBy(s => s.FromUtc).ToListAsync(ct);
            stops = stopRows.Select(s => new { s.FromUtc, s.ToUtc, s.Lat, s.Lng, s.Minutes, s.JobId, donor = jobs.FirstOrDefault(j => j.Id == s.JobId)?.DonorName,
                unplanned = s.Unexplained });
        }
        // v0.17.52: the van's GPS tracker - where it is now (when newer than the phone) and its stops this day
        var trk = v?.TrackerImei is string ti ? await db.FalconLives.AsNoTracking().FirstOrDefaultAsync(x => x.Imei == ti, ct) : null;
        var useTracker = running && trk?.LastDataUtc is DateTime lt && trk.Lat is not null && (lt > DateTime.UtcNow.AddMinutes(-15) || d.LastSeenUtc is null || lt > d.LastSeenUtc.Value.AddMinutes(1));   // v0.17.85: the tracker first
        var trackerStops = detail ? (await db.FalconStops.AsNoTracking().Where(x => x.DayId == d.Id).OrderBy(x => x.ArrivalUtc).ToListAsync(ct))
            .Select(x => new { x.ArrivalUtc, x.DepartUtc, x.Lat, x.Lng, x.Place, minutes = Math.Round(x.ParkMin), x.IdleMin, x.Kind, x.JobName }).ToList() : null;
        var unloads = await db.FleetUnloads.AsNoTracking().Where(u => u.DayId == d.Id && u.CancelledUtc == null).OrderBy(u => u.StartUtc).ToListAsync(ct);
        var openUnload = running ? FleetCollectionService.OpenUnload(unloads) : null;
        var current = running && openUnload is null ? FleetCollectionService.Current(jobs) : null;
        if (running && current is not null) { try { await fleet.ServerEtaAsync(d, current, ct); } catch { } }   // v0.13.54
        var office = await settings.GetAsync();
        var live = running ? await LiveStatusAsync(d, current, ct, openUnload, office.OfficeLat, office.OfficeLng, office.OfficeRadiusM) : null;
        var attention = detail || running ? Attention(d, jobs, items, current) : null;
        var times = jobs.Select(j => FleetCalc.Times(j.LegStartUtc, j.ArrivedUtc, j.LoadingUtc, j.DoneUtc)).ToList();
        var dk = FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc, d.TrackerKm);
        return new
        {
            d.Id, status = d.Status.ToString(), d.DriverId, driverName = names.GetValueOrDefault(d.DriverId),
            driverPhone = running || detail ? await db.Employees.AsNoTracking().Where(e => e.Id == d.DriverId).Select(e => e.Phone).FirstOrDefaultAsync(ct) : null,
            helpers = new[] { d.Helper1Id, d.Helper2Id }.Where(h => h != null).Select(h => new { id = h, name = names.GetValueOrDefault(h!.Value) }),
            vehicle = v is null ? null : new { v.Id, v.PlateNo, v.Name, v.Type, fuel = v.Fuel.ToString(), odometerDigitCount = v.OdometerDigitCount, odometerDisplayType = v.OdometerDisplayType, v.LastOdometerKm },
            d.StartUtc, d.EndUtc, d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiStartStatus, d.AiEndKm, d.AiEndStatus, d.AiSummaryEn, d.AiSummaryAr,
            odometerKm = d.EndOdometerKm is double e ? Math.Round(e - d.StartOdometerKm, 1) : (double?)null,
            kmUsed = dk.Km, kmSource = dk.Source, odometerOk = dk.OdometerOk, d.TrackerNote, d.TrackerMaxKmh, d.TrackerSpeeding, d.TrackerKm,   // v0.17.49
            d.GpsKm, d.DrivingMinutes, d.StoppedMinutes, d.StopCount, totalMinutes = Math.Round(minutes), d.Litres, d.FuelCostAed,
            hasStartPhoto = d.StartPhotoPath != null, hasEndPhoto = d.EndPhotoPath != null,
            last = useTracker ? new { lat = trk!.Lat, lng = trk.Lng, speedKmh = trk.SpeedKmh, utc = trk.LastDataUtc, minutesAgo = Math.Round((DateTime.UtcNow - trk.LastDataUtc!.Value).TotalMinutes), source = "tracker" }
                : d.LastSeenUtc is null ? null : new { lat = d.LastLat, lng = d.LastLng, speedKmh = d.LastSpeedKmh, utc = d.LastSeenUtc,
                minutesAgo = Math.Round((DateTime.UtcNow - d.LastSeenUtc.Value).TotalMinutes), source = "phone" },
            trackerStops,
            atDonor = running ? jobs.FirstOrDefault(j => j.Status is FleetJobStatus.Arrived or FleetJobStatus.Loading)?.DonorName : null,
            jobsTotal = jobs.Count, jobsDone = jobs.Count(j => j.Status is not (FleetJobStatus.Pending or FleetJobStatus.Arrived or FleetJobStatus.Loading)),
            collected = jobs.Count(j => j.Status == FleetJobStatus.Collected),
            // v0.12: the current leg, time breakdown, items and value
            current = current is null ? null : JobDto(current, names, items),
            live, attention,
            // v0.17.41: items never stop the day ending (what is left goes to the supervisor); itemsToClear stays 0 for older apps
            canEnd = running && jobs.All(j => j.Status is not (FleetJobStatus.Pending or FleetJobStatus.Arrived or FleetJobStatus.Loading)),
            itemsToClear = 0,
            itemsOpen = items.Count(i => i.Condition != ItemCondition.Rejected && (!i.Confirmed || (i.DupOfId != null && !i.DupChecked))),
            plannedKm = Math.Round(jobs.Sum(j => j.LegPlannedKm ?? 0), 1), actualLegKm = Math.Round(jobs.Sum(j => j.LegActualKm ?? 0), 1),
            plannedDriveMinutes = Math.Round(jobs.Sum(j => j.LegPlannedMinutes ?? 0)),
            driveMinutesAtStops = Math.Round(times.Sum(t => t.DriveMinutes ?? 0)), waitingMinutes = Math.Round(times.Sum(t => t.WaitingMinutes ?? 0)),
            loadingMinutes = Math.Round(times.Sum(t => t.LoadingMinutes ?? 0)), calls = jobs.Sum(j => j.CallCount),
            unplannedStops = detail ? stopRows.Count(s => s.Unexplained) : (int?)null,
            unplannedMinutes = detail ? Math.Round(stopRows.Where(s => s.Unexplained).Sum(s => s.Minutes)) : (double?)null,
            itemsCollected = items.Where(i => i.Condition != ItemCondition.Rejected).Sum(i => i.Count),
            itemsRejected = items.Where(i => i.Condition == ItemCondition.Rejected).Sum(i => i.Count),
            valueLowAed = items.Sum(i => FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed)),
            reports = detail ? (await db.FleetReports.AsNoTracking().Where(r => r.DayId == d.Id).OrderByDescending(r => r.CreatedUtc)
                .Select(r => new { r.Id, r.Language, r.IsPdf, r.CreatedUtc }).ToListAsync(ct)) : null,
            // v0.14.4: trips back to the office to unload
            unload = openUnload is null ? null : UnloadDto(openUnload, d, office.OfficeLat, office.OfficeLng),
            unloads = unloads.Select(u => UnloadDto(u, d, office.OfficeLat, office.OfficeLng)),
            unloadTrips = unloads.Count, unloadKm = Math.Round(unloads.Sum(u => u.ActualKm ?? u.PlannedKm ?? 0), 1),
            unloadMinutes = Math.Round(unloads.Sum(u => ((u.DoneUtc ?? DateTime.UtcNow) - u.StartUtc).TotalMinutes)),
            unloadFuelAed = unloads.Sum(u => u.FuelAed ?? 0),
            officeLat = office.OfficeLat, officeLng = office.OfficeLng,
            jobs = jobs.Select(j => JobDto(j, names, items)), route, stops,
            items = detail ? items.OrderBy(i => i.CreatedUtc).Select(FleetItemsController.ItemDto) : null,
        };
    }

    // ------------------------------------------------------------------ v0.13.4: live status and attention list
    /// <summary>Green / yellow / red for the live map (agreed 20 Dec 2026, looser limits): yellow from 20 minutes behind the plan or
    /// stopped 20+ min away from a donor; red from 45 minutes, or no signal for 10+ minutes. Also the heading and the next stop.</summary>
    private async Task<object> LiveStatusAsync(FleetDay d, FleetJob? current, CancellationToken ct, FleetUnload? unload = null, double oLat = 0, double oLng = 0, double oRadiusM = 500)
    {
        var now = DateTime.UtcNow;
        // v0.17.21: within the office radius the van is "at the office"
        var atOffice = d.LastLat is double ol && d.LastLng is double og && (oLat != 0 || oLng != 0) && GeoMath.HaversineKm(ol, og, oLat, oLng) * 1000 <= oRadiusM;
        var silent = d.LastSeenUtc is DateTime ls ? (now - ls).TotalMinutes : (now - d.StartUtc).TotalMinutes;
        double? late = null;
        if (current is { Status: FleetJobStatus.Pending, LegStartUtc: DateTime legStart, LegPlannedMinutes: double planned })
            late = Math.Round((now - legStart.AddMinutes(planned)).TotalMinutes);
        var stop = await db.FleetStops.AsNoTracking().Where(s => s.DayId == d.Id && s.Unexplained && s.ToUtc > now.AddMinutes(-4))
            .OrderByDescending(s => s.ToUtc).FirstOrDefaultAsync(ct);
        double? stoppedAway = null;
        if (stop is not null && current?.Status != FleetJobStatus.Arrived && current?.Status != FleetJobStatus.Loading)
        {
            var nearDonor = current?.Lat is double jl && current.Lng is double jg && GeoMath.HaversineKm(stop.Lat, stop.Lng, jl, jg) < 0.3;
            if (!nearDonor) stoppedAway = Math.Round(stop.Minutes);
        }
        var reasons = new List<string>();
        var color = "green";
        if (silent >= 10) { color = "red"; reasons.Add($"No signal for {Math.Round(silent)} min"); }
        if (late >= 45 || stoppedAway >= 45) color = "red";
        else if ((late >= 20 || stoppedAway >= 20) && color == "green") color = "yellow";
        if (late >= 20) reasons.Add($"{late} min behind plan to {current!.DonorName}");
        if (stoppedAway >= 20) reasons.Add($"Stopped {stoppedAway} min away from any donor");
        // heading from the last two points
        double? heading = null;
        var two = await db.FleetPoints.AsNoTracking().Where(p => p.DayId == d.Id).OrderByDescending(p => p.Utc).Take(6).ToListAsync(ct);
        if (two.Count >= 2)
        {
            var a = two.Last(); var b = two[0];
            if (GeoMath.HaversineKm(a.Lat, a.Lng, b.Lat, b.Lng) > 0.02)
            {
                double R(double x) => x * Math.PI / 180;
                var y = Math.Sin(R(b.Lng - a.Lng)) * Math.Cos(R(b.Lat));
                var x = Math.Cos(R(a.Lat)) * Math.Sin(R(b.Lat)) - Math.Sin(R(a.Lat)) * Math.Cos(R(b.Lat)) * Math.Cos(R(b.Lng - a.Lng));
                heading = Math.Round((Math.Atan2(y, x) * 180 / Math.PI + 360) % 360);
            }
        }
        // v0.13.47: from where the van is now to the donor he is driving to (road ≈ straight line × 1.35; Dubai rush hours slower; +3 min to park)
        (double km, double min)? leg = null;
        var traffic = false;
        if (current is { Status: FleetJobStatus.Pending, EtaUtc: DateTime eu, EtaKm: double ek, EtaMinutes: double em } && eu > now.AddMinutes(-10))
        {
            // v0.13.53: Apple Maps on the driver's iPhone, with live traffic (time already driven since then taken off)
            var gone = (now - eu).TotalMinutes;
            leg = (ek, Math.Max(0, Math.Round(em - gone))); traffic = true;
        }
        else if (current is { Status: FleetJobStatus.Pending, Lat: double tl, Lng: double tg } && d.LastLat is double vl && d.LastLng is double vg)
        {
            var km = Math.Round(GeoMath.HaversineKm(vl, vg, tl, tg) * 1.35, 1);
            var h = now.AddHours(4).Hour;
            var kmh = h is >= 7 and < 10 or >= 16 and < 20 ? 28 : 38;
            leg = (km, km < 0.3 ? 0 : Math.Round(km / kmh * 60 + 3));
        }
        double? etaMin = current is { Status: FleetJobStatus.Pending, LegStartUtc: DateTime l2, LegPlannedMinutes: double p2 }
            ? Math.Max(0, Math.Round((l2.AddMinutes(p2) - now).TotalMinutes)) : null;
        if (unload is not null)   // v0.14.4: going back to the office to unload
        {
            var (uKm, uMin) = UnloadLeft(unload, d, oLat, oLng);
            return new
            {
                color, reasons, lateMinutes = (double?)null, stoppedAwayMinutes = stoppedAway, silentMinutes = Math.Round(silent), heading, unloading = true, atOffice,
                next = new { id = unload.Id, donorName = unload.ArrivedUtc is null ? "Tarahum office (unload)" : "Unloading at the office", address = (string?)null,
                    lat = (double?)oLat, lng = (double?)oLng, status = unload.ArrivedUtc is null ? "Unload" : "Unloading", etaMinutes = (double?)null,
                    kmLeft = uKm, minutesLeft = uMin, arriveUtc = uMin is double m ? now.AddMinutes(m) : (DateTime?)null, traffic = false },
            };
        }
        return new
        {
            color, reasons, lateMinutes = late, stoppedAwayMinutes = stoppedAway, silentMinutes = Math.Round(silent), heading, atOffice,
            next = current is null ? null : new { current.Id, current.DonorName, current.Address, current.Lat, current.Lng, status = current.Status.ToString(), etaMinutes = etaMin,
                kmLeft = leg?.km, minutesLeft = leg?.min, arriveUtc = leg is { } lg ? now.AddMinutes(lg.min) : (DateTime?)null, traffic },
        };
    }

    /// <summary>What the driver should look at now (shown on Today and in My days), each with the stop it belongs to.</summary>
    private static List<object> Attention(FleetDay d, List<FleetJob> jobs, List<FleetItem> items, FleetJob? current)
    {
        var list = new List<object>();
        // v0.17.41 (asked 29 Dec 2026): ONE list for the driver - every donor with items to check or "same item on two photos?".
        // Electrical items are NOT the driver's job: they are tested at the office (supervisor / warehouse). Nothing here blocks ending the day.
        var open = items.Where(i => i.Condition != ItemCondition.Rejected && (!i.Confirmed || (i.DupOfId != null && !i.DupChecked))).ToList();
        if (open.Count > 0)
        {
            var per = open.GroupBy(i => i.JobId).Select(g => new
            {
                jobId = g.Key, donor = jobs.FirstOrDefault(j => j.Id == g.Key)?.DonorName,
                toCheck = g.Count(i => !i.Confirmed), sameItem = g.Count(i => i.DupOfId != null && !i.DupChecked),
            }).ToList();
            var nc = open.Count(i => !i.Confirmed); var nd = open.Count(i => i.DupOfId != null && !i.DupChecked);
            var parts = new List<string>();
            if (nc > 0) parts.Add($"{nc} to check");
            if (nd > 0) parts.Add($"{nd} same item on two photos?");
            list.Add(new { kind = "items", text = $"Items from {per.Count} donor(s): {string.Join(", ", parts)}", jobId = per[0].jobId, donors = per });
        }
        if (current is { Status: FleetJobStatus.Arrived } && current.ArrivedUtc is DateTime arr && (DateTime.UtcNow - arr).TotalMinutes >= 20)
            list.Add(new { kind = "waiting", text = $"Waiting {Math.Round((DateTime.UtcNow - arr).TotalMinutes)} min at {current.DonorName}: call the donor or mark the outcome", jobId = current.Id });
        var noPin = jobs.Where(j => j.Status == FleetJobStatus.Pending && j.Lat is null).ToList();
        if (noPin.Count > 0) list.Add(new { kind = "nopin", text = $"{noPin.Count} donor(s) without a map location: call before driving", jobId = noPin[0].Id });
        if (d.AiStartStatus is "Differs" or "Suspicious") list.Add(new { kind = "odometer", text = "Tarahum AI could not confirm the odometer photo out", jobId = (Guid?)null });
        return list;
    }

    // ------------------------------------------------------------------ vehicles (supervisor, admin)
    public record VehicleUpsert(string PlateNo, string Name, string? Type, double? CapacityTons, double? CargoLengthM, double? CargoWidthM,
        double? CargoHeightM, string? Fuel, string? VipTagNo, double? LPer100Km, int? OdometerDigitCount, string? OdometerDisplayType, bool? IsActive,
        string? Section = null, Guid? AssignedToId = null);

    [HttpPost("vehicles")]
    public async Task<IActionResult> AddVehicle([FromBody] VehicleUpsert r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (string.IsNullOrWhiteSpace(r.PlateNo)) return BadRequest(new { message = "Plate number is needed." });
        if (await Services.Plates.FindAsync(db, r.PlateNo, null, ct) is { } dupP) return Conflict(new { message = Services.Plates.Message(dupP), existingId = dupP.Id });
        var v = new FleetVehicle();
        ApplyVehicle(v, r);
        db.FleetVehicles.Add(v);
        await db.SaveChangesAsync(ct);
        return Ok(new { v.Id });
    }

    [HttpPut("vehicles/{id:guid}")]
    public async Task<IActionResult> EditVehicle(Guid id, [FromBody] VehicleUpsert r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var v = await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (await Services.Plates.FindAsync(db, r.PlateNo, id, ct) is { } dupP) return Conflict(new { message = Services.Plates.Message(dupP), existingId = dupP.Id });
        ApplyVehicle(v, r);
        v.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { v.Id });
    }

    private static void ApplyVehicle(FleetVehicle v, VehicleUpsert r)
    {
        v.PlateNo = r.PlateNo.Trim(); v.Name = (r.Name ?? "").Trim(); v.Type = string.IsNullOrWhiteSpace(r.Type) ? "Pickup" : r.Type.Trim();
        v.CapacityTons = r.CapacityTons; v.CargoLengthM = r.CargoLengthM; v.CargoWidthM = r.CargoWidthM; v.CargoHeightM = r.CargoHeightM;
        v.Fuel = string.Equals(r.Fuel, "Diesel", StringComparison.OrdinalIgnoreCase) ? FleetFuel.Diesel : FleetFuel.Petrol;
        v.VipTagNo = r.VipTagNo?.Trim(); v.LPer100Km = r.LPer100Km is > 1 and < 60 ? r.LPer100Km : null;
        v.OdometerDigitCount = r.OdometerDigitCount is >= 4 and <= 8 ? r.OdometerDigitCount.Value : 6;
        v.OdometerDisplayType = r.OdometerDisplayType; v.IsActive = r.IsActive ?? true;
        v.Section = string.IsNullOrWhiteSpace(r.Section) ? null : r.Section.Trim(); v.AssignedToId = r.AssignedToId;   // v0.17.16
    }
}
