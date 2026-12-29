using FuelTrack.Core.Domain;
using FuelTrack.Core.Ocr;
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
[Route("api/files")]
public class FilesController(AppDbContext db, FileStorage files, AccessService access, ReceiptProcessor receipts) : ControllerBase
{
    /// <summary>Upload a photo. kind = odometer | receipt | odoref (odometer reference photo; id = vehicle id).</summary>
    [HttpPost("{kind}/{id:guid}")]
    [RequestSizeLimit(15_000_000)]
    public async Task<IActionResult> Upload(string kind, Guid id, IFormFile file, CancellationToken ct)
    {
        if (!FileStorage.Kinds.Contains(kind)) return BadRequest(new { message = "Unknown photo kind." });
        if (file.Length == 0) return BadRequest(new { message = "Empty file." });
        var me = User.UserId();

        // Ownership: if the record already exists it must be yours. (Photos may arrive before the record.)
        switch (kind)
        {
            case "odometer":
                var r = await db.OdometerReadings.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (r is not null && r.EmployeeId != me) return Forbid();
                var (p1, _) = await files.SaveAsync(kind, id, file.OpenReadStream());
                if (r is not null) r.PhotoPath = p1;
                break;
            case "receipt":
                var rc = await db.FuelReceipts.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (rc is not null && rc.EmployeeId != me) return Forbid();
                var (p2, hash) = await files.SaveAsync(kind, id, file.OpenReadStream());
                if (rc is not null)
                {
                    rc.PhotoPath = p2;
                    rc.ImageHash = hash;
                    // v0.13.6: the photo is kept first; a problem in the checks can no longer lose it
                    await db.SaveChangesAsync(ct);
                    try { await receipts.ProcessAsync(rc, ct); } // re-check for duplicate photo
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { HttpContext.RequestServices.GetRequiredService<ILogger<FilesController>>().LogWarning(ex, "Receipt {Id}: checks after photo failed", id); }
                }
                break;
            case "odoref":
                var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
                if (v is null) return NotFound();
                if (v.EmployeeId != me && !User.SeesEveryone()) return Forbid();
                var (p3, _) = await files.SaveAsync(kind, id, file.OpenReadStream());
                v.OdometerReferencePhoto = p3;
                break;
        }
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpGet("{kind}/{id:guid}")]
    public async Task<IActionResult> Get(string kind, Guid id, CancellationToken ct)
    {
        if (!FileStorage.Kinds.Contains(kind)) return NotFound();
        Guid? owner = kind switch
        {
            "odometer" => await db.OdometerReadings.Where(x => x.Id == id).Select(x => (Guid?)x.EmployeeId).FirstOrDefaultAsync(ct),
            "receipt" => await db.FuelReceipts.Where(x => x.Id == id).Select(x => (Guid?)x.EmployeeId).FirstOrDefaultAsync(ct),
            _ => await db.Vehicles.Where(x => x.Id == id).Select(x => (Guid?)x.EmployeeId).FirstOrDefaultAsync(ct)
        };
        if (owner is null || !await access.CanViewAsync(User, owner.Value)) return NotFound();
        var path = files.FullPath(FileStorage.RelativePath(kind, id));
        return System.IO.File.Exists(path) ? PhysicalFile(path, "image/jpeg") : NotFound();
    }
}

/// <summary>Employees register their own car and its odometer camera profile from the app.</summary>
[ApiController]
[Authorize]
[Route("api/vehicles")]
public class VehiclesController(AppDbContext db, AuditService audit, ConsumptionService consumption, TripProcessor trips) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<Guid>> Create(VehicleUpsert v, [FromQuery] Guid? id, CancellationToken ct)
    {
        // v0.17.43: a plate already in the system is never added twice - the driver's own car with that plate is used again
        if (id is Guid given && await db.Vehicles.AnyAsync(x => x.Id == given, ct)) return given;   // the app sent it before (retry)
        if (await Services.Plates.FindAsync(db, v.PlateNumber, null, ct) is { } dupP)
        {
            var mine = dupP.Kind == "car" && await db.Vehicles.AnyAsync(x => x.Id == dupP.Id && x.EmployeeId == User.UserId(), ct);
            if (mine) return dupP.Id;
            return Conflict(new { message = Services.Plates.Message(dupP) + " Ask the office if it should be yours." });
        }
        var vehicle = new Vehicle { Id = id ?? Guid.NewGuid(), EmployeeId = User.UserId() };
        Apply(vehicle, v);
        await consumption.RefreshAsync(vehicle, ct);
        db.Vehicles.Add(vehicle);
        // Anyone who registers a car in the app is a driver from now on (shows in reports and overview)
        var me = await db.Employees.FirstOrDefaultAsync(e => e.Id == vehicle.EmployeeId, ct);
        if (me is not null && !me.IsDriver) me.IsDriver = true;
        audit.Log(User.UserId(), "VehicleAdded", nameof(Vehicle), vehicle.Id, vehicle.PlateNumber);
        await db.SaveChangesAsync(ct);
        return vehicle.Id;
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, VehicleUpsert v, CancellationToken ct)
    {
        var vehicle = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (vehicle is null) return NotFound();
        if (vehicle.EmployeeId != User.UserId() && !User.SeesEveryone()) return Forbid();
        if (await Services.Plates.FindAsync(db, v.PlateNumber, id, ct) is { } dupP) return Conflict(new { message = Services.Plates.Message(dupP) });
        var modelChanged = vehicle.Make != v.Make.Trim() || vehicle.Model != v.Model.Trim() || vehicle.EngineLitres != v.EngineLitres || vehicle.Cylinders != v.Cylinders;
        var before = FuelTrack.Core.Calc.FuelCalculator.EffectiveLPer100Km(vehicle);
        // only office staff (portal) can set a car's figure by hand; drivers pick the model and engine
        var office = User.SeesEveryone() && vehicle.EmployeeId != User.UserId();
        if (office && !modelChanged && Math.Abs(vehicle.RatedLPer100Km - v.RatedLPer100Km) > 0.05 && string.IsNullOrWhiteSpace(v.FigureSource))
            return BadRequest(new { message = "Say where the maker's figure comes from (for example the maker's specification sheet), so the figure can't be questioned." });
        Apply(vehicle, v, manualFigure: office);
        if (v.MainUserId is Guid mu && User.SeesEveryone() && await db.Employees.AnyAsync(e => e.Id == mu, ct)) vehicle.EmployeeId = mu;   // v0.15: main user of a Tarahum car
        if (modelChanged && vehicle.StartingFigureSource != "manual") vehicle.StartingFigureSource = null;   // pick the figure for the new model
        await consumption.RefreshAsync(vehicle, ct);
        audit.Log(User.UserId(), "VehicleUpdated", nameof(Vehicle), id);
        // v0.12 (point 35): when the figure changes, trips from that date are recalculated and the change is logged
        var after = FuelTrack.Core.Calc.FuelCalculator.EffectiveLPer100Km(vehicle);
        var redone = 0;
        if (Math.Abs(after - before) > 0.005)
        {
            var fromLocal = DateOnly.TryParseExact(v.FigureFrom ?? "", "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var fd)
                ? fd : new DateOnly(DateTime.UtcNow.AddHours(4).Year, DateTime.UtcNow.AddHours(4).Month, 1);
            var fromUtc = fromLocal.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-4);
            audit.Log(User.UserId(), "FuelFigureChanged", nameof(Vehicle), id,
                $"{vehicle.PlateNumber}: {before:0.00} → {after:0.00} L/100 km from {fromLocal:yyyy-MM-dd}. Source: {vehicle.FigureSourceNote}");
            await db.SaveChangesAsync(ct);
            var ids = await db.Trips.Where(t => t.VehicleId == id && t.StartUtc >= fromUtc && t.EndUtc != null &&
                (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded)).OrderBy(t => t.StartUtc).Select(t => t.Id).ToListAsync(ct);
            foreach (var tid in ids) { await trips.ProcessAsync(await db.Trips.FirstAsync(t => t.Id == tid, ct), ct); redone++; }
        }
        await db.SaveChangesAsync(ct);
        return redone > 0 ? Ok(new { recalculatedTrips = redone }) : NoContent();
    }

    /// <summary>Saves the marked odometer area (from the reference photo) and display type for this car.</summary>
    [HttpPut("{id:guid}/odometer-profile")]
    public async Task<IActionResult> OdometerProfile(Guid id, OdometerProfileUpdate p, CancellationToken ct)
    {
        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (v.EmployeeId != User.UserId() && !User.SeesEveryone()) return Forbid();
        if (p.W <= 0 || p.H <= 0 || p.X < 0 || p.Y < 0 || p.X + p.W > 1.001 || p.Y + p.H > 1.001)
            return BadRequest(new { message = "Region must be inside the photo (values 0–1)." });
        v.OdometerDisplayType = p.DisplayType; v.OdometerDigitCount = Math.Clamp(p.DigitCount, 4, 7);
        v.OdoRegionX = p.X; v.OdoRegionY = p.Y; v.OdoRegionW = p.W; v.OdoRegionH = p.H;
        v.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>
    /// Server-side odometer check (same logic as the phone). Useful for testing OCR output and for
    /// the dashboard "re-check" button.
    /// </summary>
    [HttpPost("odometer-check")]
    public async Task<ActionResult<OdometerResult>> OdometerCheck(OdometerCheckRequest req, CancellationToken ct)
    {
        var v = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == req.VehicleId, ct);
        if (v is null) return NotFound();
        return OdometerReader.Read(req.Texts, v.OdometerDigitCount, v.LastOdometerKm, req.GpsKmSinceLast);
    }

    private static void Apply(Vehicle vehicle, VehicleUpsert v, bool manualFigure = false)
    {
        vehicle.PlateNumber = v.PlateNumber.Trim().ToUpperInvariant();
        vehicle.Make = v.Make.Trim(); vehicle.Model = v.Model.Trim(); vehicle.Year = v.Year;
        vehicle.FuelGrade = v.FuelGrade;
        vehicle.TankCapacityLitres = Math.Clamp(v.TankCapacityLitres, 20, 200);
        if (v.EngineLitres is double el) vehicle.EngineLitres = Math.Clamp(Math.Round(el, 1), 0.6, 8.0);
        if (v.Cylinders is int cy) vehicle.Cylinders = Math.Clamp(cy, 2, 16);
        // The starting figure now comes from the model/engine (ConsumptionService); a figure typed by an admin is kept as "manual"
        // v0.12 (point 32): the office enters the maker's official figure with its source; the UAE factor is the same for every car
        if (manualFigure && !string.IsNullOrWhiteSpace(v.FigureSource) && Math.Abs(vehicle.RatedLPer100Km - v.RatedLPer100Km) > 0.05)
        {
            vehicle.RatedLPer100Km = Math.Clamp(v.RatedLPer100Km, 3, 40);
            vehicle.StartingFigureSource = "manual";
            vehicle.FigureSourceNote = $"Maker's figure set by the office: {v.FigureSource?.Trim()}";
        }
        // v0.15 (agreed 24 Dec 2026): Personal | TarahumAssigned | TarahumPool
        if (v.Ownership is "Personal" or "TarahumAssigned" or "TarahumPool") vehicle.Ownership = v.Ownership;
        vehicle.UpdatedUtc = DateTime.UtcNow;
    }
}
