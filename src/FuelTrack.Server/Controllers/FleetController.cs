// Fleet (vans / pickups) — v0.10, step A.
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
public class FleetController(AppDbContext db, FileStorage files, PriceService prices, AuditService audit) : ControllerBase
{
    private const double StopRadiusM = 150, StopMinutes = 4, ArrivedNearM = 300;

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
            fleetRole = me.FleetRole.ToString(), office = IsOffice(me),
            activeDay = active is null ? null : await DayDtoAsync(active, false, ct),
        });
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
        return Ok(new { date = d.ToString("yyyy-MM-dd"), jobs = jobs.Select(j => JobDto(j, names)) });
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
        var names = await NamesAsync(busy.Select(b => b.DriverId), ct);
        return Ok(list.Select(v => new
        {
            v.Id, v.PlateNo, v.Name, v.Type, v.CapacityTons, v.CargoLengthM, v.CargoWidthM, v.CargoHeightM,
            fuel = v.Fuel.ToString(), v.VipTagNo, v.LPer100Km, odometerDigitCount = v.OdometerDigitCount,
            odometerDisplayType = v.OdometerDisplayType, v.LastOdometerKm, v.IsActive,
            inUseBy = busy.FirstOrDefault(b => b.VehicleId == v.Id) is { } b ? names.GetValueOrDefault(b.DriverId) : null,
        }));
    }

    /// <summary>Staff marked as fleet helpers (or drivers) for the helper dropdowns.</summary>
    [HttpGet("crew")]
    public async Task<IActionResult> Crew(CancellationToken ct) =>
        Ok(await db.Employees.AsNoTracking()
            .Where(e => e.IsActive && (e.FleetRole == FleetRole.Helper || e.FleetRole == FleetRole.Driver))
            .OrderBy(e => e.FleetRole).ThenBy(e => e.FullName)
            .Select(e => new { e.Id, e.FullName, e.EmployeeNo, e.Phone, fleetRole = e.FleetRole.ToString() }).ToListAsync(ct));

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
        { j.DayId = day.Id; j.VehicleId = v.Id; }
        audit.Log(me.Id, "FleetDayStarted", nameof(FleetDay), day.Id, $"{v.PlateNo} at {r.OdometerKm:0} km");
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
        if (day.LastSeenUtc is null || last.Utc > day.LastSeenUtc)
        { day.LastLat = last.Lat; day.LastLng = last.Lng; day.LastSpeedKmh = last.SpeedKmh; day.LastSeenUtc = DateTime.SpecifyKind(last.Utc, DateTimeKind.Utc); }
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    public record EndDayRequest(double OdometerKm, double? Lat, double? Lng);

    [HttpPost("day/{id:guid}/end")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> EndDay(Guid id, [FromForm] string data, IFormFile? photo, CancellationToken ct)
    {
        var day = await db.FleetDays.FirstOrDefaultAsync(d => d.Id == id && d.DriverId == User.UserId(), ct);
        if (day is null) return NotFound();
        if (day.Status == FleetDayStatus.Completed) return Ok(await DayDtoAsync(day, true, ct));
        var r = System.Text.Json.JsonSerializer.Deserialize<EndDayRequest>(data, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        day.EndUtc = DateTime.UtcNow; day.EndOdometerKm = r.OdometerKm; day.EndLat = r.Lat; day.EndLng = r.Lng;
        day.Status = FleetDayStatus.Completed;
        if (photo is not null) { await using var s = photo.OpenReadStream(); day.EndPhotoPath = (await files.SaveAsync("fleet", Guid.NewGuid(), s)).path; }
        await SummariseAsync(day, ct);
        var v = await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == day.VehicleId, ct);
        if (v is not null && r.OdometerKm > (v.LastOdometerKm ?? 0)) v.LastOdometerKm = r.OdometerKm;
        audit.Log(day.DriverId, "FleetDayEnded", nameof(FleetDay), day.Id, $"{r.OdometerKm:0} km");
        await db.SaveChangesAsync(ct);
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
            var mins = (pts[i - 1].Utc - pts[start].Utc).TotalMinutes;
            if (i < pts.Count) mins = (pts[i].Utc - pts[start].Utc).TotalMinutes;   // stood there until it moved again
            if (mins >= StopMinutes)
                stops.Add(new FleetStop { DayId = day.Id, FromUtc = pts[start].Utc, ToUtc = i < pts.Count ? pts[i].Utc : pts[i - 1].Utc,
                    Lat = pts[start].Lat, Lng = pts[start].Lng, Minutes = Math.Round(mins, 1) });
            start = i;
        }
        var jobs = await db.FleetJobs.Where(j => j.DayId == day.Id).ToListAsync(ct);
        foreach (var s in stops)
        {
            var near = jobs.Where(j => j.ArrivedUtc is not null && j.ArrivedUtc >= s.FromUtc.AddMinutes(-10) && j.ArrivedUtc <= s.ToUtc.AddMinutes(5))
                .OrderBy(j => Math.Abs((j.ArrivedUtc!.Value - s.FromUtc).TotalMinutes)).FirstOrDefault();
            s.JobId = near?.Id;
        }
        db.FleetStops.AddRange(stops);
        var total = ((day.EndUtc ?? DateTime.UtcNow) - day.StartUtc).TotalMinutes;
        day.GpsKm = Math.Round(km, 1);
        day.StopCount = stops.Count;
        day.StoppedMinutes = Math.Round(stops.Sum(s => s.Minutes), 0);
        day.DrivingMinutes = Math.Round(Math.Max(0, total - day.StoppedMinutes), 0);

        // fuel: odometer km when it makes sense, otherwise GPS km × the vehicle's L/100 km × the month's price
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == day.VehicleId, ct);
        var odoKm = day.EndOdometerKm - day.StartOdometerKm;
        var useKm = odoKm is > 0 && (day.GpsKm < 1 || odoKm < day.GpsKm * 1.6 + 20) ? odoKm.Value : day.GpsKm;
        var lp100 = v?.LPer100Km ?? (v?.Type switch { "Van" => 13.0, "Truck" => 22.0, _ => 15.0 });
        day.Litres = Math.Round(useKm * lp100 / 100, 1);
        var price = await prices.GetAsync(day.StartUtc, v?.Fuel == FleetFuel.Diesel ? FuelGrade.Diesel : FuelGrade.Special95);
        day.FuelCostAed = price is decimal pr ? Math.Round((decimal)day.Litres.Value * pr, 2) : null;
    }

    // ------------------------------------------------------------------ at the donor
    public record ArriveRequest(double? Lat, double? Lng);

    [HttpPost("jobs/{id:guid}/arrive")]
    public async Task<IActionResult> Arrive(Guid id, [FromBody] ArriveRequest r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || (job.DriverId != me.Id && !IsOffice(me))) return NotFound();
        job.Status = FleetJobStatus.Arrived;
        job.ArrivedUtc = DateTime.UtcNow; job.ArrivedLat = r.Lat; job.ArrivedLng = r.Lng;
        job.ArrivedDistanceM = r.Lat is double la && r.Lng is double lo && job.Lat is double jl && job.Lng is double jg
            ? Math.Round(GeoMath.HaversineKm(la, lo, jl, jg) * 1000) : null;
        job.DayId ??= await db.FleetDays.Where(d => d.DriverId == me.Id && d.Status == FleetDayStatus.Active).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        job.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(JobDto(job, new()));
    }

    public record OutcomeRequest(string Status, string? Note, string? RescheduleDate, bool? VehicleFull);

    [HttpPost("jobs/{id:guid}/outcome")]
    [RequestSizeLimit(20_000_000)]
    public async Task<IActionResult> Outcome(Guid id, [FromForm] string data, IFormFile? photo, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || (job.DriverId != me.Id && !IsOffice(me))) return NotFound();
        var r = System.Text.Json.JsonSerializer.Deserialize<OutcomeRequest>(data, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        if (!Enum.TryParse<FleetJobStatus>(r.Status, true, out var st) || st is FleetJobStatus.Pending or FleetJobStatus.Arrived)
            return BadRequest(new { message = "Choose what happened." });
        job.Status = st; job.DoneUtc = DateTime.UtcNow; job.OutcomeNote = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim();
        job.VehicleFull = r.VehicleFull;
        if (st == FleetJobStatus.Rescheduled)
        {
            var nd = ParseDate(r.RescheduleDate);
            if (nd is null || nd <= job.Date) return BadRequest(new { message = "Choose the new date." });
            job.RescheduleDate = nd;
            // a new collection on the new date, same driver unless the supervisor changes it
            db.FleetJobs.Add(new FleetJob
            {
                Date = nd.Value, DriverId = job.DriverId, DonorName = job.DonorName, DonorPhone = job.DonorPhone, Address = job.Address,
                MapLink = job.MapLink, Lat = job.Lat, Lng = job.Lng, Items = job.Items,
                Notes = $"Rescheduled from {job.Date:dd MMM}" + (job.OutcomeNote is null ? "" : $": {job.OutcomeNote}"), Sequence = job.Sequence,
            });
        }
        if (photo is not null) { await using var s = photo.OpenReadStream(); job.OutcomePhotoPath = (await files.SaveAsync("fleet", Guid.NewGuid(), s)).path; }
        job.DayId ??= await db.FleetDays.Where(d => d.DriverId == me.Id && d.Status == FleetDayStatus.Active).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        job.UpdatedUtc = DateTime.UtcNow;
        audit.Log(me.Id, "FleetJob" + st, nameof(FleetJob), job.Id, job.OutcomeNote);
        await db.SaveChangesAsync(ct);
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

    [HttpGet("days/{id:guid}")]
    public async Task<IActionResult> Day(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        var d = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null || (!IsOffice(me) && d.DriverId != me.Id && d.Helper1Id != me.Id && d.Helper2Id != me.Id)) return NotFound();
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
    public async Task<IActionResult> Photo(string kind, Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        string? path = null;
        if (kind is "start" or "end")
        {
            var d = await db.FleetDays.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (d is not null && (IsOffice(me) || d.DriverId == me.Id || d.Helper1Id == me.Id || d.Helper2Id == me.Id))
                path = kind == "start" ? d.StartPhotoPath : d.EndPhotoPath;
        }
        else if (kind == "job")
        {
            var j = await db.FleetJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (j is not null && (IsOffice(me) || j.DriverId == me.Id)) path = j.OutcomePhotoPath;
        }
        if (path is null) return NotFound();
        var full = files.FullPath(path);
        return System.IO.File.Exists(full) ? PhysicalFile(full, "image/jpeg") : NotFound();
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
        var job = new FleetJob();
        Apply(job, r, d.Value);
        db.FleetJobs.Add(job);
        await db.SaveChangesAsync(ct);
        return Ok(JobDto(job, new()));
    }

    [HttpPut("jobs/{id:guid}")]
    public async Task<IActionResult> EditJob(Guid id, [FromBody] JobUpsert r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var job = await db.FleetJobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        var d = ParseDate(r.Date);
        if (job is null) return NotFound();
        if (d is null || string.IsNullOrWhiteSpace(r.DonorName)) return BadRequest(new { message = "Date and donor name are needed." });
        if (job.DriverId != r.DriverId) job.DayId = null;
        Apply(job, r, d.Value);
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
        db.FleetJobs.Remove(job);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static void Apply(FleetJob job, JobUpsert r, DateOnly d)
    {
        job.Date = d; job.DriverId = r.DriverId; job.DonorName = r.DonorName.Trim(); job.DonorPhone = r.DonorPhone?.Trim();
        job.Address = r.Address?.Trim(); job.MapLink = r.MapLink?.Trim(); job.Items = r.Items?.Trim(); job.Notes = r.Notes?.Trim();
        job.Sequence = r.Sequence ?? job.Sequence;
        if (r.Lat is not null && r.Lng is not null) { job.Lat = r.Lat; job.Lng = r.Lng; }
        else if (MapLinkCoords(r.MapLink) is { } c) { job.Lat = c.lat; job.Lng = c.lng; }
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

    private object JobDto(FleetJob j, Dictionary<Guid, string> names) => new
    {
        j.Id, date = j.Date.ToString("yyyy-MM-dd"), j.DriverId, driverName = j.DriverId is Guid d ? names.GetValueOrDefault(d) : null,
        j.DayId, j.DonorName, j.DonorPhone, j.Address, j.MapLink, j.Lat, j.Lng, j.Items, j.Notes, j.Sequence,
        status = j.Status.ToString(), j.ArrivedUtc, j.ArrivedDistanceM, j.DoneUtc, j.OutcomeNote, hasPhoto = j.OutcomePhotoPath != null,
        rescheduleDate = j.RescheduleDate?.ToString("yyyy-MM-dd"), j.VehicleFull,
        minutesThere = j.ArrivedUtc is DateTime a ? Math.Round(((j.DoneUtc ?? DateTime.UtcNow) - a).TotalMinutes) : (double?)null,
    };

    private async Task<object> DayDtoAsync(FleetDay d, bool detail, CancellationToken ct)
    {
        var names = await NamesAsync(new[] { d.DriverId, d.Helper1Id ?? Guid.Empty, d.Helper2Id ?? Guid.Empty }.Where(x => x != Guid.Empty), ct);
        var v = await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d.VehicleId, ct);
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.DayId == d.Id).OrderBy(j => j.Sequence).ThenBy(j => j.CreatedUtc).ToListAsync(ct);
        var running = d.Status == FleetDayStatus.Active;
        var minutes = ((d.EndUtc ?? DateTime.UtcNow) - d.StartUtc).TotalMinutes;
        object? route = null, stops = null;
        if (detail)
        {
            route = (await db.FleetPoints.AsNoTracking().Where(p => p.DayId == d.Id).OrderBy(p => p.Utc).Select(p => new { p.Lat, p.Lng, p.Utc, p.SpeedKmh }).ToListAsync(ct));
            stops = (await db.FleetStops.AsNoTracking().Where(s => s.DayId == d.Id).OrderBy(s => s.FromUtc).ToListAsync(ct))
                .Select(s => new { s.FromUtc, s.ToUtc, s.Lat, s.Lng, s.Minutes, s.JobId, donor = jobs.FirstOrDefault(j => j.Id == s.JobId)?.DonorName });
        }
        return new
        {
            d.Id, status = d.Status.ToString(), d.DriverId, driverName = names.GetValueOrDefault(d.DriverId),
            helpers = new[] { d.Helper1Id, d.Helper2Id }.Where(h => h != null).Select(h => new { id = h, name = names.GetValueOrDefault(h!.Value) }),
            vehicle = v is null ? null : new { v.Id, v.PlateNo, v.Name, v.Type, fuel = v.Fuel.ToString(), odometerDigitCount = v.OdometerDigitCount, odometerDisplayType = v.OdometerDisplayType, v.LastOdometerKm },
            d.StartUtc, d.EndUtc, d.StartOdometerKm, d.EndOdometerKm,
            odometerKm = d.EndOdometerKm is double e ? Math.Round(e - d.StartOdometerKm, 1) : (double?)null,
            d.GpsKm, d.DrivingMinutes, d.StoppedMinutes, d.StopCount, totalMinutes = Math.Round(minutes), d.Litres, d.FuelCostAed,
            hasStartPhoto = d.StartPhotoPath != null, hasEndPhoto = d.EndPhotoPath != null,
            last = d.LastSeenUtc is null ? null : new { lat = d.LastLat, lng = d.LastLng, speedKmh = d.LastSpeedKmh, utc = d.LastSeenUtc,
                minutesAgo = Math.Round((DateTime.UtcNow - d.LastSeenUtc.Value).TotalMinutes) },
            atDonor = running ? jobs.FirstOrDefault(j => j.Status == FleetJobStatus.Arrived)?.DonorName : null,
            jobsTotal = jobs.Count, jobsDone = jobs.Count(j => j.Status is not (FleetJobStatus.Pending or FleetJobStatus.Arrived)),
            collected = jobs.Count(j => j.Status == FleetJobStatus.Collected),
            jobs = jobs.Select(j => JobDto(j, names)), route, stops,
        };
    }

    // ------------------------------------------------------------------ vehicles (supervisor, admin)
    public record VehicleUpsert(string PlateNo, string Name, string? Type, double? CapacityTons, double? CargoLengthM, double? CargoWidthM,
        double? CargoHeightM, string? Fuel, string? VipTagNo, double? LPer100Km, int? OdometerDigitCount, string? OdometerDisplayType, bool? IsActive);

    [HttpPost("vehicles")]
    public async Task<IActionResult> AddVehicle([FromBody] VehicleUpsert r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (string.IsNullOrWhiteSpace(r.PlateNo)) return BadRequest(new { message = "Plate number is needed." });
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
    }
}
