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
public class TripsController(AppDbContext db, AccessService access, TripProcessor processor, AuditService audit) : ControllerBase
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
                t.Id, t.EmployeeId, Employee = t.Employee!.FullName, Plate = t.Vehicle!.PlateNumber, t.Purpose, t.ClientOrProject,
                t.Status, t.StartUtc, t.EndUtc, t.StartPlace, t.EndPlace, t.FinalDistanceKm, t.DistanceSource,
                t.GpsDistanceKm, t.OdometerDistanceKm, t.EstimatedLitres, t.EstimatedCostAed, t.MaxSpeedKmh, t.OverSpeedMinutes, t.ReviewStatus,
                OpenFlags = db.Flags.Count(fl => fl.TripId == t.Id && fl.Status == FlagStatus.Open)
            }).ToListAsync(ct);
        return Ok(new { total, page, pageSize, items });
    }

    /// <summary>Full trip: details, stops, GPS track (for map replay), odometer photos and flags.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var t = await db.Trips.AsNoTracking().Include(x => x.Stops).Include(x => x.Vehicle).Include(x => x.Employee)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null || !await access.CanViewAsync(User, t.EmployeeId)) return NotFound();

        var track = await db.GpsPoints.AsNoTracking().Where(p => p.TripId == id).OrderBy(p => p.TimestampUtc)
            .Select(p => new { t = p.TimestampUtc, lat = p.Lat, lng = p.Lng, acc = p.AccuracyM, speed = p.SpeedKmh }).ToListAsync(ct);
        var readings = await db.OdometerReadings.AsNoTracking().Where(r => r.TripId == id)
            .Select(r => new { r.Id, r.Kind, r.CapturedUtc, r.OcrValueKm, r.OcrConfidence, r.ConfirmedValueKm, r.WasEdited, r.ExpectedValueKm,
                Photo = r.PhotoPath == null ? null : $"/api/files/odometer/{r.Id}" }).ToListAsync(ct);
        var flags = await db.Flags.AsNoTracking().Where(f => f.TripId == id).OrderByDescending(f => f.Severity).ToListAsync(ct);

        return Ok(new
        {
            trip = new
            {
                t.Id, t.EmployeeId, Employee = t.Employee?.FullName, Vehicle = new { t.Vehicle!.Id, t.Vehicle.PlateNumber, t.Vehicle.Make, t.Vehicle.Model, t.Vehicle.FuelGrade },
                t.Purpose, t.ClientOrProject, t.Status, t.StartUtc, t.EndUtc, t.StartLat, t.StartLng, t.StartPlace, t.EndLat, t.EndLng, t.EndPlace,
                t.StartOdometerKm, t.EndOdometerKm, t.GpsDistanceKm, t.OdometerDistanceKm, t.ExpectedRouteKm, t.FinalDistanceKm, t.DistanceSource,
                t.LPer100KmUsed, t.EstimatedLitres, t.FuelPriceAed, t.EstimatedCostAed, t.GpsGapMinutes, t.IdleAlertsCount, t.MockLocationDetected,
                t.MaxSpeedKmh, t.AvgSpeedKmh, t.OverSpeedMinutes,
                t.ReviewStatus, t.ReviewNote,
                Stops = t.Stops.OrderBy(s => s.ArrivedUtc).Select(s => new { s.Lat, s.Lng, s.PlaceName, s.ArrivedUtc, s.LeftUtc, s.Note })
            },
            track, readings,
            flags = flags.Select(f => new FlagDto(f.Id, f.Code, f.Severity, f.Message, f.Status, f.TripId, f.ReceiptId, f.CreatedUtc))
        });
    }

    /// <summary>Manager/Finance marks a trip as reviewed (locks it from further phone edits).</summary>
    [HttpPost("{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, ReviewRequest req, CancellationToken ct)
    {
        var t = await db.Trips.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        if (!await access.CanApproveAsync(User, t.EmployeeId)) return Forbid();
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
                r.PricePerLitre, r.TotalAed, r.IsFullTank, r.OdometerKm, r.Status, r.WasEdited,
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
                r.PricePerLitre, r.TotalAed, r.IsFullTank, r.OdometerKm, r.Status, r.WasEdited, r.Photo, r.Flags,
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
        if (!await access.CanApproveAsync(User, r.EmployeeId)) return Forbid();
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
