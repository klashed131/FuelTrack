using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Contracts;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/trips")]
public class TripsController(AppDbContext db, AccessService access, TripProcessor processor, AuditService audit, PlacesService places) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? employeeId, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] ReviewStatus? review, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var visible = access.VisibleEmployeeIds(User);
        var q = db.Trips.AsNoTracking().Where(t => visible.Contains(t.EmployeeId));
        if (employeeId is Guid e) q = q.Where(t => t.EmployeeId == e);
        if (from is DateTime f) q = q.Where(t => t.StartUtc >= f);
        if (to is DateTime tt) q = q.Where(t => t.StartUtc < tt);
        if (review is ReviewStatus r) q = q.Where(t => t.ReviewStatus == r);
        pageSize = Math.Clamp(pageSize, 1, 200);

        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(t => t.StartUtc).Skip((Math.Max(1, page) - 1) * pageSize).Take(pageSize)
            .Select(t => new
            {
                t.Id, t.EmployeeId, Employee = t.Employee!.FullName, Plate = t.Vehicle!.PlateNumber, t.Purpose, Notes = t.DriverNote, t.ClientOrProject,
                t.Status, t.StartUtc, t.EndUtc, t.StartPlace, t.EndPlace, t.FinalDistanceKm, t.DistanceSource,
                t.GpsDistanceKm, t.OdometerDistanceKm, t.EstimatedLitres, t.EstimatedCostAed, t.MaxSpeedKmh, t.OverSpeedMinutes, t.ReviewStatus,
                t.IsPersonal, t.StartedFromHome, t.EndedAtHome, t.AwayChoice, t.Destination, t.OfficialKm, t.PersonalKm, t.OfficialLitres, t.PersonalLitres,
                t.OfficialCostAed, t.PersonalCostAed, t.StartLat, t.StartLng, t.AvgSpeedKmh, t.DrivingMinutes, t.IdleMinutes, t.DrivingScore,
                t.HarshBrakeCount, t.HarshAccelCount, t.Over120Count, t.Over120Minutes, t.LongIdleCount, t.NightMinutes,
                OpenFlags = db.Flags.Count(fl => fl.TripId == t.Id && fl.Status == FlagStatus.Open)
            }).ToListAsync(ct);
        var stays = await places.StaysBeforeAsync(items.Select(i => (i.Id, i.EmployeeId, i.StartUtc, i.StartLat, i.StartLng)).ToList(), ct);
        return Ok(new { total, page, pageSize, items = items.Select(i => new {
            i.Id, i.EmployeeId, i.Employee, i.Plate, i.Purpose, i.Notes, i.ClientOrProject, i.Status, i.StartUtc, i.EndUtc, i.StartPlace, i.EndPlace,
            i.FinalDistanceKm, i.DistanceSource, i.GpsDistanceKm, i.OdometerDistanceKm, i.EstimatedLitres, i.EstimatedCostAed, i.MaxSpeedKmh,
            i.OverSpeedMinutes, i.ReviewStatus, i.IsPersonal, i.StartedFromHome, i.EndedAtHome, i.AwayChoice, i.Destination, i.OfficialKm, i.PersonalKm,
            i.OfficialLitres, i.PersonalLitres, i.OfficialCostAed, i.PersonalCostAed, i.AvgSpeedKmh, i.DrivingMinutes, i.IdleMinutes, i.DrivingScore, i.OpenFlags,
            i.HarshBrakeCount, i.HarshAccelCount, i.Over120Count, i.Over120Minutes, i.LongIdleCount, i.NightMinutes,   // v0.17.11: why the driving score
            StayBeforeMinutes = stays.TryGetValue(i.Id, out var st) ? st.Minutes : (double?)null, StayPlace = st?.Place }) });
    }

    /// <summary>Full trip: details, stops, GPS track (for map replay), odometer photos and flags.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        // v0.14.5: a finished trip whose calculation failed at upload is worked out now, when it is opened
        var pending = await db.Trips.FirstOrDefaultAsync(x => x.Id == id && (x.Status == TripStatus.Completed || x.Status == TripStatus.AutoEnded)
            && x.ReviewStatus != ReviewStatus.Reviewed
            && ((x.StartOdometerReadingId != null && x.EndOdometerReadingId != null && (x.StartOdometerKm == null || x.EndOdometerKm == null))
                || (x.FinalDistanceKm == null && !x.IsManual)), ct);   // v0.17.6: a trip with no km is worked out again when opened
        string? calcError = null;
        if (pending is not null && await access.CanViewAsync(User, pending.EmployeeId))
        {
            var pl = HttpContext.RequestServices.GetRequiredService<ProblemLog>();
            try
            {
                await processor.ProcessAsync(pending, ct); await db.SaveChangesAsync(ct); await pl.ResolveAsync($"trip-calc:{id}");
                if (processor.Warnings.Count > 0) calcError = "Worked out, but some parts failed: " + string.Join(" | ", processor.Warnings);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                calcError = ex.GetBaseException().Message; db.ChangeTracker.Clear();
                await pl.ReportAsync($"trip-calc:{id}", "Trips", "A trip could not be calculated", ProblemLog.Detail(ex), $"#/trips?id={id}", "Error");
            }
        }
        var t = await db.Trips.AsNoTracking().Include(x => x.Stops).Include(x => x.Vehicle).Include(x => x.Employee)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null || !await access.CanViewAsync(User, t.EmployeeId)) return NotFound();

        var track = await db.GpsPoints.AsNoTracking().Where(p => p.TripId == id).OrderBy(p => p.TimestampUtc)
            .Select(p => new { t = p.TimestampUtc, lat = p.Lat, lng = p.Lng, acc = p.AccuracyM, speed = p.SpeedKmh }).ToListAsync(ct);
        var readings = await db.OdometerReadings.AsNoTracking().Where(r => r.TripId == id)
            .Select(r => new { r.Id, r.Kind, r.CapturedUtc, r.OcrValueKm, r.OcrConfidence, r.ConfirmedValueKm, r.WasEdited, r.ExpectedValueKm, r.AiValueKm, r.AiStatus, r.AiNote,
                Photo = r.PhotoPath == null ? null : $"/api/files/odometer/{r.Id}" }).ToListAsync(ct);
        var flags = await db.Flags.AsNoTracking().Where(f => f.TripId == id).OrderByDescending(f => f.Severity).ToListAsync(ct);
        var stay = (await places.StaysBeforeAsync(new[] { (t.Id, t.EmployeeId, t.StartUtc, t.StartLat, t.StartLng) }, ct)).GetValueOrDefault(t.Id);

        // v0.17.6: when a finished trip still has no km, say exactly why (what the server has for it), in plain words
        string? noKm = null;
        if (t.FinalDistanceKm is null && t.Status is not (TripStatus.Completed or TripStatus.AutoEnded or TripStatus.Cancelled))
            noKm = $"The server still has this trip as {t.Status} (running): the end of the trip has not reached the server, so nothing is calculated yet. "
                + $"Trip end time on the server: {(t.EndUtc is DateTime eu ? eu.AddHours(4).ToString("dd MMM HH:mm") : "none")} · GPS points: {track.Count}";
        else if (t.FinalDistanceKm is null && t.Status is TripStatus.Completed or TripStatus.AutoEnded)
        {
            var good = track.Count(p => p.acc is null or <= 500);
            var parts = new List<string>
            {
                $"GPS: {track.Count} points received" + (track.Count >= 2 ? $", {good} usable, distance from them {(t.GpsDistanceKm is double g ? g.ToString("0.#") + " km" : "none")}" : ""),
                $"Odometer: start {(t.StartOdometerKm is double a1 ? a1.ToString("#,##0") : readings.Any(r => r.Kind == OdometerReadingKind.TripStart) ? "photo not read" : "no photo")}, end {(t.EndOdometerKm is double b1 ? b1.ToString("#,##0") : readings.Any(r => r.Kind == OdometerReadingKind.TripEnd) ? "photo not read" : "no photo")}",
                $"Road route start → end: {(t.ExpectedRouteKm is double rk ? rk.ToString("0.#") + " km" : "not found")}",
            };
            if (calcError is not null) parts.Insert(0, "The calculation failed: " + calcError);
            noKm = string.Join(" · ", parts);
        }

        return Ok(new
        {
            noKm,
            trip = new
            {
                t.Id, t.EmployeeId, Employee = t.Employee?.FullName, Vehicle = new { t.Vehicle!.Id, t.Vehicle.PlateNumber, t.Vehicle.Make, t.Vehicle.Model, t.Vehicle.Year, t.Vehicle.EngineLitres, t.Vehicle.Cylinders, t.Vehicle.FuelGrade,
                    t.Vehicle.RatedLPer100Km, t.Vehicle.CityFactor, t.Vehicle.LearnedLPer100Km, t.Vehicle.StartingFigureSource,
                    t.Vehicle.MeasuredLPer100Km, t.Vehicle.MeasuredKm, t.Vehicle.MeasuredLitres, t.Vehicle.MeasuredFromUtc, t.Vehicle.MeasuredToUtc },
                t.Purpose, Notes = t.DriverNote, t.ClientOrProject, t.Status, t.StartUtc, t.EndUtc, t.StartLat, t.StartLng, t.StartPlace, t.EndLat, t.EndLng, t.EndPlace,
                t.StartOdometerKm, t.EndOdometerKm, t.GpsDistanceKm, t.OdometerDistanceKm, t.ExpectedRouteKm, t.FinalDistanceKm, t.DistanceSource,
                t.LPer100KmUsed, t.EstimatedLitres, t.FuelPriceAed, t.EstimatedCostAed, t.GpsGapMinutes, t.IdleAlertsCount, t.MockLocationDetected,
                t.MaxSpeedKmh, t.AvgSpeedKmh, t.OverSpeedMinutes,
                t.DrivingMinutes, t.IdleMinutes, t.LongIdleCount, t.HarshBrakeCount, t.HarshAccelCount, t.Over120Count, t.Over120Minutes, t.NightMinutes, t.DrivingScore,
                DrivingRating = t.DrivingScore is int sc ? FuelTrack.Core.Calc.DrivingBehaviour.Rating(sc) : null,
                StayBeforeMinutes = stay?.Minutes, StayPlace = stay?.Place,
                t.ReviewStatus, t.ReviewNote, t.IsManual, t.ManualReason,
                t.IsPersonal, t.StartedFromHome, t.EndedAtHome, t.AwayChoice, t.Destination, t.OfficialKm, t.PersonalKm, t.OfficialLitres, t.PersonalLitres,
                t.OfficialCostAed, t.PersonalCostAed, t.TrafficFactor, t.SplitNote,
                Stops = t.Stops.OrderBy(s => s.ArrivedUtc).Select(s => new { s.Lat, s.Lng, s.PlaceName, s.ArrivedUtc, s.LeftUtc, s.Note })
            },
            track, readings, calcError,
            flags = flags.Select(f => new FlagDto(f.Id, f.Code, f.Severity, f.Message, f.Status, f.TripId, f.ReceiptId, f.CreatedUtc))
        });
    }

    public record ManualTripRequest(Guid VehicleId, DateTime StartUtc, DateTime EndUtc, string? StartPlace, string? EndPlace,
        string? Purpose, double? Km, double? StartOdometerKm, double? EndOdometerKm, string? Reason);

    public const int ManualTripMaxDays = 3;   // v0.14.0 (agreed 24 Dec 2026): forgotten work trips within 3 days, manager approves

    /// <summary>
    /// A work trip the employee forgot to record. No GPS, so it is marked "added later" and only counts as work
    /// (fuel needed, top-ups) after the direct manager approves it.
    /// </summary>
    public record TripDetailsRequest(string? Purpose, string? Notes, bool? IsPersonal = null, bool? StartedFromHome = null, bool? EndedAtHome = null, string? Destination = null, string? AwayChoice = null);

    /// <summary>The driver adds or corrects the purpose and other information of their own trip (until it is reviewed).</summary>
    [HttpPost("{id:guid}/details")]
    public async Task<IActionResult> Details(Guid id, TripDetailsRequest req, CancellationToken ct)
    {
        var t = await db.Trips.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null || (t.EmployeeId != User.UserId() && !User.IsAdmin())) return NotFound();
        if (t.ReviewStatus == ReviewStatus.Reviewed && !User.IsAdmin()) return BadRequest(new { message = "This trip has already been reviewed and can no longer be changed." });
        t.Purpose = string.IsNullOrWhiteSpace(req.Purpose) ? null : req.Purpose.Trim()[..Math.Min(req.Purpose.Trim().Length, 200)];
        t.DriverNote = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim()[..Math.Min(req.Notes.Trim().Length, 1000)];
        var resplit = false;
        if (req.IsPersonal is bool ip && ip != t.IsPersonal) { t.IsPersonal = ip; resplit = true; }
        if (req.StartedFromHome is bool sh && sh != t.StartedFromHome) { t.StartedFromHome = sh; resplit = true; }
        if (req.EndedAtHome is bool eh && eh != t.EndedAtHome) { t.EndedAtHome = eh; resplit = true; }
        if (req.AwayChoice is string ac && ac != (t.AwayChoice ?? "")) { t.AwayChoice = ac is "ToTarahum" or "WorkPlace" or "NotWork" ? ac : null; resplit = true; }
        if (req.Destination is not null) t.Destination = string.IsNullOrWhiteSpace(req.Destination) ? null : req.Destination.Trim()[..Math.Min(req.Destination.Trim().Length, 200)];
        audit.Log(User.UserId(), "Trip details updated", "Trip", t.Id,
            $"{t.Purpose}{(t.IsPersonal ? " · personal" : " · official")}{(t.StartedFromHome ? " · from home" : "")}{(t.EndedAtHome ? " · to home" : "")}");
        if (resplit && t.Status is TripStatus.Completed or TripStatus.AutoEnded) await processor.ProcessAsync(t, ct);
        await db.SaveChangesAsync(ct);
        return Ok(new { t.Purpose, Notes = t.DriverNote, t.IsPersonal, t.StartedFromHome, t.EndedAtHome, t.AwayChoice, t.Destination, t.OfficialKm, t.PersonalKm });
    }

    [HttpPost("manual")]
    public async Task<IActionResult> AddManual(ManualTripRequest req, [FromServices] AgreementService agreements, CancellationToken ct)
    {
        var me = User.UserId();
        if (await agreements.MustSignAsync(me, ct)) return BadRequest(new { message = "Please sign the staff agreement first." });
        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == req.VehicleId && x.EmployeeId == me, ct);
        if (v is null) return BadRequest(new { message = "Choose one of your cars." });
        if (v.RegistrationCardPath is null) return BadRequest(new { message = "Upload your car registration card (Mulkiya) before recording trips." });
        var start = DateTime.SpecifyKind(req.StartUtc.ToUniversalTime(), DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(req.EndUtc.ToUniversalTime(), DateTimeKind.Utc);
        if (end <= start) return BadRequest(new { message = "The end time must be after the start time." });
        if (end > DateTime.UtcNow.AddMinutes(10)) return BadRequest(new { message = "The trip can't be in the future." });
        if (start < DateTime.UtcNow.AddDays(-ManualTripMaxDays))
            return BadRequest(new { message = $"Missed trips can be added up to {ManualTripMaxDays} days later. Ask your manager about older trips." });
        if (string.IsNullOrWhiteSpace(req.Purpose) || string.IsNullOrWhiteSpace(req.EndPlace))
            return BadRequest(new { message = "Enter where you went and the purpose of the trip." });
        if (string.IsNullOrWhiteSpace(req.Reason)) return BadRequest(new { message = "Say briefly why the trip wasn't recorded." });
        double? km = req.StartOdometerKm is double a && req.EndOdometerKm is double b ? b - a : req.Km;
        if (req.StartOdometerKm is double a2 && req.EndOdometerKm is double b2 && b2 <= a2)
            return BadRequest(new { message = "The odometer at the end must be higher than at the start." });
        if (km is not double k || k < 0.5 || k > 1000) return BadRequest(new { message = "Enter the distance in km (or the odometer at start and end)." });
        if (k / Math.Max(0.1, (end - start).TotalHours) > 150)
            return BadRequest(new { message = "That distance isn't possible in that time - check the km and the times." });
        var overlap = await db.Trips.AnyAsync(t => t.EmployeeId == me && t.Status != TripStatus.Cancelled &&
            t.StartUtc < end && (t.EndUtc ?? t.StartUtc) > start, ct);
        if (overlap) return BadRequest(new { message = "You already have a trip at that time." });

        var trip = new Trip
        {
            EmployeeId = me, VehicleId = v.Id, Purpose = req.Purpose!.Trim(), Status = TripStatus.PendingApproval,
            StartUtc = start, EndUtc = end, StartPlace = req.StartPlace?.Trim(), EndPlace = req.EndPlace!.Trim(),
            StartOdometerKm = req.StartOdometerKm, EndOdometerKm = req.EndOdometerKm,
            IsManual = true, ManualReason = req.Reason!.Trim(), ManualKm = Math.Round(k, 1),
        };
        db.Trips.Add(trip);
        await processor.ProcessAsync(trip, ct);
        var emp = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == me, ct);
        audit.Log(me, "ManualTripAdded", nameof(Trip), trip.Id, $"{k:0.#} km, {trip.ManualReason}");
        if (emp.ManagerId is Guid m)
            audit.Notify(m, null, "Missed trip to approve",
                $"{emp.FullName} added a trip later: {trip.EndPlace}, {k:0.#} km on {start.AddHours(4):d MMM}. Please approve or reject it.", $"/trips/{trip.Id}");
        else
            audit.Notify(null, UserRole.Admin, "Missed trip to approve",
                $"{emp.FullName} added a trip later: {trip.EndPlace}, {k:0.#} km on {start.AddHours(4):d MMM}. Please approve or reject it.", $"/trips/{trip.Id}");
        await db.SaveChangesAsync(ct);
        return Ok(new { trip.Id, km = trip.FinalDistanceKm, costAed = trip.EstimatedCostAed });
    }

    /// <summary>Manager/Finance marks a trip as reviewed (locks it from further phone edits).
    /// For a trip added later: accept = approved as work trip, not accepted = rejected (not counted).</summary>
    [HttpPost("{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, ReviewRequest req, CancellationToken ct)
    {
        var t = await db.Trips.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!await access.CanApproveAsync(User, t.EmployeeId)) return Forbid();
        if (t.EmployeeId == User.UserId() && !User.IsSuper()) return BadRequest(new { message = "You cannot approve your own trip." });
        if (t.EmployeeId == User.UserId()) req = req with { Note = string.IsNullOrWhiteSpace(req.Note) ? "Own trip, reviewed by super user" : req.Note + " (own trip, reviewed by super user)" };
        if (t.Status == TripStatus.PendingApproval)
        {
            if (!req.Accept && string.IsNullOrWhiteSpace(req.Note)) return BadRequest(new { message = "Please give the reason for rejecting." });
            t.Status = req.Accept ? TripStatus.Completed : TripStatus.Cancelled;
            t.ReviewStatus = req.Accept ? ReviewStatus.Reviewed : ReviewStatus.Flagged;
            t.ReviewNote = req.Note; t.ReviewedById = User.UserId(); t.UpdatedUtc = DateTime.UtcNow;
            if (req.Accept) await processor.ProcessAsync(t, ct);
            foreach (var f in await db.Flags.Where(f => f.TripId == id && f.Status == FlagStatus.Open).ToListAsync(ct))
            { f.Status = FlagStatus.Resolved; f.ResolvedById = User.UserId(); f.ResolutionNote = req.Note ?? (req.Accept ? "Approved as work trip" : "Rejected"); }
            audit.Notify(t.EmployeeId, null, req.Accept ? "Missed trip approved" : "Missed trip rejected",
                req.Accept ? $"Your trip to {t.EndPlace} ({t.FinalDistanceKm:0.#} km) was approved as a work trip."
                           : $"Your trip to {t.EndPlace} was not approved: {req.Note}", $"/trips/{t.Id}");
            audit.Log(User.UserId(), req.Accept ? "ManualTripApproved" : "ManualTripRejected", nameof(Trip), id, req.Note);
            await db.SaveChangesAsync(ct);
            return NoContent();
        }
        t.ReviewStatus = req.Accept ? ReviewStatus.Reviewed : ReviewStatus.Flagged;
        t.ReviewNote = req.Note; t.ReviewedById = User.UserId(); t.UpdatedUtc = DateTime.UtcNow;
        if (req.Accept)
            foreach (var f in await db.Flags.Where(f => f.TripId == id && f.Status == FlagStatus.Open).ToListAsync(ct))
            { f.Status = FlagStatus.Resolved; f.ResolvedById = User.UserId(); f.ResolutionNote = req.Note ?? "Trip reviewed"; }
        audit.Log(User.UserId(), req.Accept ? "TripAccepted" : "TripQueried", nameof(Trip), id, req.Note);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Re-run calculations (e.g. after a fuel price was corrected).</summary>
    [HttpPost("{id:guid}/recalculate")]
    [Authorize(Policy = Policies.FinanceOrAdmin)]
    public async Task<IActionResult> Recalculate(Guid id, CancellationToken ct)
    {
        var t = await db.Trips.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        await processor.ProcessAsync(t, ct);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Authorize]
[Route("api/receipts")]
public class ReceiptsController(AppDbContext db, AccessService access, AuditService audit, FuelUsageService usage) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? employeeId, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] ReceiptStatus? status, CancellationToken ct)
    {
        var visible = access.VisibleEmployeeIds(User);
        var q = db.FuelReceipts.AsNoTracking().Where(r => visible.Contains(r.EmployeeId));
        if (employeeId is Guid e) q = q.Where(r => r.EmployeeId == e);
        if (from is DateTime f) q = q.Where(r => r.ReceiptUtc >= f);
        if (to is DateTime t) q = q.Where(r => r.ReceiptUtc < t);
        if (status is ReceiptStatus s) q = q.Where(r => r.Status == s);

        var items = await q.OrderByDescending(r => r.ReceiptUtc).Take(500)
            .Join(db.Employees, r => r.EmployeeId, emp => emp.Id, (r, emp) => new
            {
                r.Id, r.EmployeeId, r.VehicleId, Employee = emp.FullName, r.ReceiptUtc, r.StationName, r.ReceiptNumber, r.FuelGrade, r.Litres,
                r.PricePerLitre, r.TotalAed, r.IsFullTank, r.IsPersonal, r.OdometerKm, r.Status, r.WasEdited, r.AiStatus, r.AiJson,
                Photo = r.PhotoPath == null ? null : "/api/files/receipt/" + r.Id,
                Flags = db.Flags.Where(fl => fl.ReceiptId == r.Id && fl.Status == FlagStatus.Open)
                    .Select(fl => new { fl.Code, fl.Severity, fl.Message }).ToList(),
                r.OcrRawText
            }).ToListAsync(ct);
        var use = await usage.ForReceiptsAsync(items.Select(i => i.Id).ToList(), ct);
        // What the receipt photo itself says (plate, transaction no., VAT ...) for checking against the bill
        return Ok(items.Select(r =>
        {
            var o = FuelTrack.Core.Ocr.ReceiptText.Read(r.OcrRawText);
            return new
            {
                r.Id, r.EmployeeId, r.Employee, r.ReceiptUtc, r.StationName, r.ReceiptNumber, r.FuelGrade, r.Litres,
                r.PricePerLitre, r.TotalAed, r.IsFullTank, r.IsPersonal, r.OdometerKm, r.Status, r.WasEdited, r.Photo, r.Flags,
                r.AiStatus, ai = r.AiJson == null ? (System.Text.Json.JsonElement?)null : System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(r.AiJson),
                usage = use.GetValueOrDefault(r.Id),
                fromPhoto = string.IsNullOrWhiteSpace(r.OcrRawText) ? null : new
                {
                    o.Plate, o.ReceiptNumber, o.PaymentTransaction, o.AuthCode, o.SiteNo, o.PumpNo, o.CustomerName, o.PaymentMethod,
                    o.Litres, o.PricePerLitre, o.TotalAed, o.AmountExVatAed, o.VatAed, o.LocalDate, o.Grade, o.Consistent
                }
            };
        }));
    }

    [HttpPost("{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, ReviewRequest req, CancellationToken ct)
    {
        var r = await db.FuelReceipts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound();
        // v0.13.6: an admin may reject any bill, their own too (rejecting pays nobody). Verifying your own bill stays with
        // another approver (agreement clause 2.7: nobody approves their own item), and the reason is said plainly.
        var own = r.EmployeeId == User.UserId();
        var admin = User.Role() is UserRole.Admin or UserRole.Developer || User.IsSuper();
        if (!(own && admin && !req.Accept) && !await access.CanApproveAsync(User, r.EmployeeId))
            return BadRequest(new { message = own
                ? "You can reject your own bill, but verifying it needs another approver (nobody approves their own item)."
                : "Only this employee's manager, an admin or finance can verify or reject this bill." });
        r.Status = req.Accept ? ReceiptStatus.Verified : ReceiptStatus.Rejected;
        r.ReviewNote = req.Note; r.ReviewedById = User.UserId(); r.UpdatedUtc = DateTime.UtcNow;
        foreach (var f in await db.Flags.Where(f => f.ReceiptId == id && f.Status == FlagStatus.Open).ToListAsync(ct))
        { f.Status = FlagStatus.Resolved; f.ResolvedById = User.UserId(); f.ResolutionNote = req.Note ?? (req.Accept ? "Receipt verified" : "Receipt rejected"); }
        audit.Notify(r.EmployeeId, null, req.Accept ? "Receipt verified" : "Receipt rejected", req.Note ?? $"{r.TotalAed:0.00} AED on {r.ReceiptUtc.AddHours(4):d MMM}");
        audit.Log(User.UserId(), req.Accept ? "ReceiptVerified" : "ReceiptRejected", nameof(FuelReceipt), id, req.Note);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Authorize]
[Route("api/flags")]
public class FlagsController(AppDbContext db, AccessService access, AuditService audit) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? employeeId, [FromQuery] FlagStatus status = FlagStatus.Open, CancellationToken ct = default)
    {
        var visible = access.VisibleEmployeeIds(User);
        var q = db.Flags.AsNoTracking().Where(f => visible.Contains(f.EmployeeId) && f.Status == status);
        if (employeeId is Guid e) q = q.Where(f => f.EmployeeId == e);
        var items = await q.OrderByDescending(f => f.Severity).ThenByDescending(f => f.CreatedUtc).Take(500)
            .Join(db.Employees, f => f.EmployeeId, emp => emp.Id, (f, emp) => new
            {
                f.Id, f.EmployeeId, Employee = emp.FullName, f.Code, f.Severity, f.Message, f.Status, f.TripId, f.ReceiptId, f.TopUpRequestId, f.CreatedUtc
            }).ToListAsync(ct);
        return Ok(items);
    }

    [HttpPost("{id:guid}/resolve")]
    public async Task<IActionResult> Resolve(Guid id, ResolveFlagRequest req, CancellationToken ct)
    {
        var f = await db.Flags.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound();
        if (!await access.CanApproveAsync(User, f.EmployeeId)) return Forbid();
        f.Status = req.Dismiss ? FlagStatus.Dismissed : FlagStatus.Resolved;
        f.ResolvedById = User.UserId(); f.ResolutionNote = req.Note; f.UpdatedUtc = DateTime.UtcNow;
        audit.Log(User.UserId(), "FlagResolved", nameof(Flag), id, $"{f.Code}: {req.Note}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}
