using System.Text;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Rules;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Contracts;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/reports")]
public class ReportsController(ReportService reports, AccessService access) : ControllerBase
{
    /// <summary>Monthly driver summary in plain language + figures. month = yyyy-MM (UAE time), default this month.</summary>
    [HttpGet("driver/{employeeId:guid}")]
    public async Task<IActionResult> Driver(Guid employeeId, [FromQuery] string? month, CancellationToken ct)
    {
        if (!await access.CanViewAsync(User, employeeId)) return NotFound();
        var (from, to, label) = MonthRange(month);
        var (summary, stats) = await reports.DriverAsync(employeeId, from, to, label, ct);
        return Ok(new { summary.Status, summary.Text, summary.Cautions, stats });
    }

    /// <summary>Card balance and fuel usage for every card you can see (staff: own; manager: team; office: all).</summary>
    [HttpGet("cards")]
    public async Task<IActionResult> Cards([FromServices] CardStatusService cards, CancellationToken ct) =>
        Ok(await cards.ForAsync(access.VisibleEmployeeIds(User), ct));

    /// <summary>All drivers for the month, most findings first.</summary>
    [HttpGet("overview")]
    public async Task<IActionResult> Overview([FromQuery] string? month, CancellationToken ct)
    {
        var (from, to, label) = MonthRange(month);
        var rows = await reports.OverviewAsync(access.VisibleEmployeeIds(User), from, to, ct);
        return Ok(new
        {
            period = label,
            totals = new
            {
                drivers = rows.Count,
                trips = rows.Sum(r => r.Trips),
                km = Math.Round(rows.Sum(r => r.Km), 1),
                expectedCostAed = rows.Sum(r => r.ExpectedCostAed),
                receiptsAed = rows.Sum(r => r.ReceiptsAed),
                topUpsAed = rows.Sum(r => r.TopUpsAed),
                needsAttention = rows.Count(r => r.Status == "Needs attention"),
                reviewRecommended = rows.Count(r => r.Status == "Review recommended")
            },
            rows
        });
    }

    /// <summary>CSV exports (open in Excel). type = trips | receipts</summary>
    [HttpGet("export/{type}")]
    public async Task<IActionResult> Export(string type, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct)
    {
        var f = from ?? DateTime.UtcNow.AddDays(-30);
        var t = to ?? DateTime.UtcNow.AddDays(1);
        var visible = access.VisibleEmployeeIds(User);
        var csv = type switch
        {
            "trips" => await reports.TripsCsvAsync(visible, f, t, ct),
            "receipts" => await reports.ReceiptsCsvAsync(visible, f, t, ct),
            _ => null
        };
        if (csv is null) return NotFound();
        // UTF-8 with BOM so Excel shows Arabic names correctly
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
        return File(bytes, "text/csv", $"fueltrack-{type}-{f:yyyyMMdd}-{t:yyyyMMdd}.csv");
    }

    public static (DateTime fromUtc, DateTime toUtc, string label) MonthRange(string? month)
    {
        var local = DateTime.UtcNow.AddHours(4);
        var start = new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        if (!string.IsNullOrWhiteSpace(month) && DateTime.TryParseExact(month + "-01", "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var m))
            start = new DateTime(m.Year, m.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        // UAE midnight = 20:00 UTC the day before
        return (start.AddHours(-4), start.AddMonths(1).AddHours(-4), start.ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture));
    }
}

[ApiController]
[Authorize]
[Route("api/notifications")]
public class NotificationsController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var me = User.UserId();
        var role = User.Role();
        var items = await db.Notifications.AsNoTracking()
            .Where(n => n.RecipientId == me || (n.RecipientId == null && n.TargetRole == role) ||
                        (n.RecipientId == null && role == UserRole.Admin && (n.TargetRole == UserRole.Finance || n.TargetRole == UserRole.Procurement || n.TargetRole == UserRole.ProcurementManager)))
            .OrderByDescending(n => n.CreatedUtc).Take(100)
            .Select(n => new NotificationDto(n.Id, n.Title, n.Body, n.Link, n.IsRead, n.CreatedUtc)).ToListAsync(ct);
        return Ok(items);
    }

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct)
    {
        var n = await db.Notifications.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (n is null) return NotFound();
        n.IsRead = true;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Authorize(Policy = Policies.FinanceOrAdmin)]
[Route("api/admin")]
public class AdminController(AppDbContext db, IPasswordHasher<Employee> hasher, SettingsService settings, PriceService prices,
    AuditService audit, FuelPriceUpdater priceUpdater, DemoDataService demo) : ControllerBase
{
    // ----- Employees (all 50+ staff; IsDriver marks those using the app) -----
    [HttpGet("employees")]
    public async Task<IActionResult> Employees(CancellationToken ct) => Ok(await db.Employees.AsNoTracking()
        .OrderBy(e => e.FullName)
        .Select(e => new
        {
            e.Id, e.EmployeeNo, e.FullName, e.Email, e.Phone, e.Department, e.Role, e.ManagerId, e.IsDriver, e.IsActive,
            Vehicles = e.Vehicles.Count(v => v.IsActive),
            LastSyncUtc = db.DeviceSyncs.Where(d => d.EmployeeId == e.Id).Max(d => (DateTime?)d.LastSyncUtc)
        }).ToListAsync(ct));

    [HttpPost("employees")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> CreateEmployee(EmployeeUpsert req, CancellationToken ct)
    {
        if (await db.Employees.AnyAsync(e => e.EmployeeNo == req.EmployeeNo.Trim(), ct))
            return Conflict(new { message = "Employee number already exists." });
        if (string.IsNullOrWhiteSpace(req.NewPassword) || req.NewPassword.Length < 8)
            return BadRequest(new { message = "Set a first password (at least 8 characters). The employee must change it on first login." });
        var e = new Employee();
        Apply(e, req);
        e.PasswordHash = hasher.HashPassword(e, req.NewPassword);
        e.MustChangePassword = true;
        db.Employees.Add(e);
        audit.Log(User.UserId(), "EmployeeCreated", nameof(Employee), e.Id, e.EmployeeNo);
        await db.SaveChangesAsync(ct);
        return Ok(new { e.Id });
    }

    [HttpPut("employees/{id:guid}")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> UpdateEmployee(Guid id, EmployeeUpsert req, CancellationToken ct)
    {
        var e = await db.Employees.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) return NotFound();
        if (req.ManagerId == id) return BadRequest(new { message = "An employee cannot be their own manager." });
        Apply(e, req);
        if (!string.IsNullOrWhiteSpace(req.NewPassword))
        {
            e.PasswordHash = hasher.HashPassword(e, req.NewPassword);
            e.MustChangePassword = true;
        }
        audit.Log(User.UserId(), "EmployeeUpdated", nameof(Employee), id);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static void Apply(Employee e, EmployeeUpsert r)
    {
        e.EmployeeNo = r.EmployeeNo.Trim(); e.FullName = r.FullName.Trim(); e.Email = r.Email; e.Phone = r.Phone;
        e.Department = r.Department; e.Role = r.Role; e.ManagerId = r.ManagerId; e.IsDriver = r.IsDriver; e.IsActive = r.IsActive;
        e.UpdatedUtc = DateTime.UtcNow;
    }

    // ----- Vehicles -----
    [HttpGet("vehicles")]
    public async Task<IActionResult> Vehicles(CancellationToken ct) => Ok(await db.Vehicles.AsNoTracking()
        .OrderBy(v => v.PlateNumber)
        .Select(v => new
        {
            v.Id, v.EmployeeId, Owner = v.Employee!.FullName, v.PlateNumber, v.Make, v.Model, v.Year, v.FuelGrade, v.TankCapacityLitres,
            v.RatedLPer100Km, v.CityFactor, v.LearnedLPer100Km, v.LastOdometerKm, v.OdometerDisplayType, v.OdometerDigitCount,
            HasOdometerProfile = v.OdoRegionW > 0, v.IsActive
        }).ToListAsync(ct));

    /// <summary>Add a car for an employee (the employee can also add their own car from the app).</summary>
    [HttpPost("vehicles")]
    public async Task<IActionResult> CreateVehicle(AdminVehicleUpsert req, CancellationToken ct)
    {
        if (!await db.Employees.AnyAsync(e => e.Id == req.EmployeeId, ct)) return BadRequest(new { message = "Choose an employee." });
        if (string.IsNullOrWhiteSpace(req.PlateNumber)) return BadRequest(new { message = "Plate number is required." });
        var v = new Vehicle();
        ApplyVehicle(v, req);
        db.Vehicles.Add(v);
        audit.Log(User.UserId(), "VehicleAdded", nameof(Vehicle), v.Id, v.PlateNumber);
        await db.SaveChangesAsync(ct);
        return Ok(new { v.Id });
    }

    [HttpPut("vehicles/{id:guid}")]
    public async Task<IActionResult> UpdateVehicle(Guid id, AdminVehicleUpsert req, CancellationToken ct)
    {
        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (v is null) return NotFound();
        if (!await db.Employees.AnyAsync(e => e.Id == req.EmployeeId, ct)) return BadRequest(new { message = "Choose an employee." });
        ApplyVehicle(v, req);
        audit.Log(User.UserId(), "VehicleUpdated", nameof(Vehicle), id);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static void ApplyVehicle(Vehicle v, AdminVehicleUpsert r)
    {
        v.EmployeeId = r.EmployeeId;
        v.PlateNumber = r.PlateNumber.Trim().ToUpperInvariant();
        v.Make = r.Make.Trim(); v.Model = r.Model.Trim(); v.Year = r.Year; v.FuelGrade = r.FuelGrade;
        v.TankCapacityLitres = Math.Clamp(r.TankCapacityLitres, 20, 200);
        v.RatedLPer100Km = Math.Clamp(r.RatedLPer100Km, 3, 30);
        if (r.CityFactor is double f) v.CityFactor = Math.Clamp(f, 1.0, 1.6);
        if (r.OdometerDigitCount is int d) v.OdometerDigitCount = Math.Clamp(d, 4, 7);
        v.IsActive = r.IsActive;
        v.UpdatedUtc = DateTime.UtcNow;
    }

    // ----- Fuel cards -----
    [HttpGet("cards")]
    public async Task<IActionResult> Cards(CancellationToken ct) => Ok(await db.FuelCards.AsNoTracking()
        .Select(c => new
        {
            c.Id, c.Provider, c.CardLast4, c.Label, c.AssignedEmployeeId, AssignedTo = c.AssignedEmployee == null ? null : c.AssignedEmployee.FullName,
            c.StandardTopUpAed, c.IsActive,
            TopUpsAed = db.CardTopUps.Where(t => t.FuelCardId == c.Id).Sum(t => (decimal?)t.AmountAed) ?? 0,
            SpentAed = db.FuelReceipts.Where(r => r.FuelCardId == c.Id && r.Status != ReceiptStatus.Rejected).Sum(r => (decimal?)r.TotalAed) ?? 0,
            LastTopUpUtc = db.CardTopUps.Where(t => t.FuelCardId == c.Id).Max(t => (DateTime?)t.TopUpUtc)
        }).ToListAsync(ct));

    [HttpPost("cards")]
    public async Task<IActionResult> CreateCard(CardUpsert req, CancellationToken ct)
    {
        if (req.CardLast4.Length != 4 || !req.CardLast4.All(char.IsDigit))
            return BadRequest(new { message = "Enter only the last 4 digits of the card." });
        var c = new FuelCard();
        ApplyCard(c, req);
        db.FuelCards.Add(c);
        audit.Log(User.UserId(), "CardCreated", nameof(FuelCard), c.Id, $"••{c.CardLast4}");
        await db.SaveChangesAsync(ct);
        return Ok(new { c.Id });
    }

    [HttpPut("cards/{id:guid}")]
    public async Task<IActionResult> UpdateCard(Guid id, CardUpsert req, CancellationToken ct)
    {
        var c = await db.FuelCards.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        var previous = c.AssignedEmployeeId;
        ApplyCard(c, req);
        audit.Log(User.UserId(), "CardUpdated", nameof(FuelCard), id,
            previous != c.AssignedEmployeeId ? $"Reassigned {previous} → {c.AssignedEmployeeId}" : null);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Record a top-up made outside the request flow (e.g. the first 500 AED load).</summary>
    [HttpPost("cards/{id:guid}/topups")]
    public async Task<IActionResult> ManualTopUp(Guid id, ManualTopUp req, CancellationToken ct)
    {
        var c = await db.FuelCards.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (c.AssignedEmployeeId is null) return BadRequest(new { message = "Assign the card to an employee first." });
        if (req.AmountAed <= 0) return BadRequest(new { message = "Amount must be more than 0." });
        db.CardTopUps.Add(new CardTopUp
        {
            FuelCardId = id, EmployeeId = c.AssignedEmployeeId.Value, AmountAed = req.AmountAed,
            TopUpUtc = req.TopUpUtc ?? DateTime.UtcNow, RecordedById = User.UserId(), Notes = req.Notes
        });
        audit.Log(User.UserId(), "ManualTopUp", nameof(FuelCard), id, $"{req.AmountAed} AED");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static void ApplyCard(FuelCard c, CardUpsert r)
    {
        c.CardLast4 = r.CardLast4; c.Label = r.Label; c.AssignedEmployeeId = r.AssignedEmployeeId;
        c.StandardTopUpAed = r.StandardTopUpAed > 0 ? r.StandardTopUpAed : 500m; c.IsActive = r.IsActive;
        c.Provider = string.IsNullOrWhiteSpace(r.Provider) ? "ENOC" : r.Provider; c.UpdatedUtc = DateTime.UtcNow;
    }

    // ----- Fuel prices -----
    [HttpGet("prices")]
    public async Task<IActionResult> Prices(CancellationToken ct) => Ok(await db.FuelPrices.AsNoTracking()
        .OrderByDescending(p => p.Month).ThenBy(p => p.Grade).Take(200).ToListAsync(ct));

    [HttpPost("prices")]
    public async Task<IActionResult> SetPrice(PriceSet req, CancellationToken ct)
    {
        if (req.PriceAed is < 1m or > 10m) return BadRequest(new { message = "Price looks wrong (expected 1–10 AED/L)." });
        var month = new DateOnly(req.Year, req.Month, 1);
        await prices.SetAsync(month, req.Grade, req.PriceAed, PriceSource.Manual, null);
        audit.Log(User.UserId(), "FuelPriceSet", nameof(FuelPrice), $"{req.Year}-{req.Month:00}", $"{req.Grade}={req.PriceAed}");
        await db.SaveChangesAsync(ct);
        var updated = await FuelPriceUpdater.RecalculateMonthAsync(HttpContext.RequestServices, month, ct);
        return Ok(new { recalculated = updated });
    }

    /// <summary>Run the automatic price search now (this month, and next month from the 27th).</summary>
    [HttpPost("prices/check-now")]
    public async Task<IActionResult> CheckPricesNow(CancellationToken ct) => Ok(await priceUpdater.CheckAsync(ct));

    /// <summary>Prices found online that still need a one-click confirmation.</summary>
    [HttpGet("prices/suggestions")]
    public async Task<IActionResult> PriceSuggestions() => Ok(await FuelPriceUpdater.SuggestionsAsync(db));

    [HttpPost("prices/confirm/{month}")]
    public async Task<IActionResult> ConfirmPrices(string month, Dictionary<FuelGrade, decimal> prices, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", out var m)) return BadRequest(new { message = "Month must be yyyy-MM." });
        if (prices.Count == 0 || prices.Values.Any(v => v is < 1m or > 10m)) return BadRequest(new { message = "Prices look wrong (expected 1–10 AED/L)." });
        await priceUpdater.ConfirmAsync(HttpContext.RequestServices, m, prices, ct);
        audit.Log(User.UserId(), "FuelPricesConfirmed", nameof(FuelPrice), month, FuelPriceUpdater.Describe(prices));
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ----- Rules / thresholds -----
    [HttpGet("settings")]
    public async Task<RuleSettings> GetSettings() => await settings.GetAsync();

    [HttpPut("settings")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> SaveSettings(RuleSettings s)
    {
        await settings.SaveAsync(s);
        audit.Log(User.UserId(), "SettingsChanged", "RuleSettings");
        await db.SaveChangesAsync();
        return NoContent();
    }

    // ----- Demo data (to try the dashboard before the mobile app exists) -----
    [HttpGet("demo-data")]
    public async Task<IActionResult> DemoStatus() => Ok(new { exists = await demo.ExistsAsync() });

    [HttpPost("demo-data")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> CreateDemo(CancellationToken ct) => Ok(new { message = await demo.CreateAsync(User.UserId(), ct) });

    [HttpDelete("demo-data")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> RemoveDemo(CancellationToken ct) => Ok(new { message = await demo.RemoveAsync(User.UserId(), ct) });

    // ----- Devices & audit -----
    [HttpGet("devices")]
    public async Task<IActionResult> Devices(CancellationToken ct) => Ok(await db.DeviceSyncs.AsNoTracking()
        .Join(db.Employees, d => d.EmployeeId, e => e.Id, (d, e) => new { e.FullName, e.EmployeeNo, d.DeviceId, d.Platform, d.AppVersion, d.LastSyncUtc })
        .OrderBy(d => d.LastSyncUtc).ToListAsync(ct));

    [HttpGet("audit")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Audit([FromQuery] int take = 200, CancellationToken ct = default) => Ok(await db.AuditLogs.AsNoTracking()
        .OrderByDescending(a => a.Utc).Take(Math.Clamp(take, 1, 2000)).ToListAsync(ct));
}
