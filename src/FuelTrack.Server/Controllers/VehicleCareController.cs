// v0.16.1 (agreed with Faraz Moula, 25 Dec 2026): vehicle care for the fleet vans and the Tarahum cars -
//  - bills, invoices and maintenance reports dropped in any number: Tarahum AI reads them, finds the vehicle and files them
//  - cost per vehicle (fuel, maintenance, renewals, fines) and Tarahum AI advice (keep / repair / watch / sell / replace,
//    likely causes for that make and model found online, what the next inspection should check)
//  - the weekly inspection (photos of each side and inside the cabin, damages found by Tarahum AI, two signatures, declaration, PDF)
//    with new damage alerts naming who had the vehicle in between
//  - the weekly preventive-maintenance checklist with corrective actions that stay open until fixed
// (c) 2026 Faraz Moula. All rights reserved.
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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
[Route("api/care")]
public partial class VehicleCareController(AppDbContext db, AiService ai, FileStorage files, AuditService audit, FleetVehicleService fleetVehicles,
    IWebHostEnvironment env, ILogger<VehicleCareController> log, IServiceScopeFactory scopes) : ControllerBase
{
    public static readonly (string Key, string Label, string LabelAr)[] CheckItems =
    {
        ("toolbox", "Toolbox", "صندوق العدة"), ("extinguisher", "Fire extinguisher", "طفاية الحريق"), ("firstaid", "First aid kit", "حقيبة الإسعافات الأولية"),
        ("triangle", "Warning triangle", "مثلث التحذير"), ("sticker", "Sticker", "الملصق"), ("cleaning", "Inside cleaning", "النظافة الداخلية"),
    };
    public static readonly string[] Sides = { "Front", "Back", "Left", "Right", "Cabin" };   // v0.16.8: inside the cabin instead of the AC photo (agreed 25 Dec 2026)

    private async Task<Employee> MeAsync(CancellationToken ct) => await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
    private bool IsOffice(Employee me) => me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;
    private bool CanCare(Employee me) => IsOffice(me) || me.IsVehicleInspector;
    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
    private static DateOnly? D(string? s) => DateOnly.TryParse(s, out var d) ? d : null;
    private static string Norm(string? s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    // ------------------------------------------------------------------ one list of vehicles: fleet vans + Tarahum cars
    public record Ref(Guid Id, string Kind, string Plate, string Name, string? Make, string? Model, int? Year, double? Km, decimal? MarketValue, DateOnly? Acquired);

    private async Task<List<Ref>> VehiclesAsync(CancellationToken ct)
    {
        var fleet = await db.FleetVehicles.AsNoTracking().Where(v => v.IsActive).ToListAsync(ct);
        // v0.17.42 (agreed 29 Dec 2026): staff private cars too (kind "private") - they run on Tarahum fuel, and their bills are filed on them
        var cars = await db.Vehicles.AsNoTracking().Where(v => v.IsActive).ToListAsync(ct);
        var owners = await db.Employees.AsNoTracking().Where(e => cars.Select(c => c.EmployeeId).Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        return fleet.Select(v => new Ref(v.Id, "fleet", v.PlateNo, string.IsNullOrWhiteSpace(v.Name) ? v.Type : v.Name, v.Make, v.Model, v.Year, v.LastOdometerKm, v.MarketValueLowAed, v.AcquiredDate))
            .Concat(cars.Select(c => new Ref(c.Id, c.Ownership is "TarahumAssigned" or "TarahumPool" ? "car" : "private", c.PlateNumber,
                $"{c.Make} {c.Model}".Trim() + (c.Ownership is "TarahumAssigned" or "TarahumPool" ? "" : $" · {owners.GetValueOrDefault(c.EmployeeId)}"), c.Make, c.Model, c.Year, c.LastOdometerKm, null, null)))
            .OrderBy(v => v.Plate).ToList();
    }

    /// <summary>Which vehicle a plate written on a document belongs to (the digits must match; letters and emirate help).</summary>
    private static Ref? Match(List<Ref> all, string? plate)
    {
        var n = Norm(plate); if (n.Length < 3) return null;
        var digits = new string(n.Where(char.IsDigit).ToArray());
        var byDigits = all.Where(v => digits.Length >= 3 && new string(Norm(v.Plate).Where(char.IsDigit).ToArray()) == digits).ToList();
        if (byDigits.Count == 1) return byDigits[0];
        return byDigits.FirstOrDefault(v => n.EndsWith(Norm(v.Plate)) || Norm(v.Plate).EndsWith(n)) ?? all.FirstOrDefault(v => Norm(v.Plate) == n);
    }

    /// <summary>v0.17.42: every vehicle a bill can be filed on (fleet, Tarahum cars, private cars), and the people a car can belong to.</summary>
    [HttpGet("vehicles/refs")]
    public async Task<IActionResult> Refs(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var all = await VehiclesAsync(ct);
        var people = await db.Employees.AsNoTracking().Where(e => e.IsActive).OrderBy(e => e.FullName).Select(e => new { e.Id, e.FullName }).ToListAsync(ct);
        return Ok(new { vehicles = all.Select(v => new { v.Id, v.Plate, v.Name, v.Kind }), people });
    }

    public record QuickVehicle(string Plate, string Kind, string? Make, string? Model, string? Type, Guid? EmployeeId);

    /// <summary>v0.17.42 (agreed 29 Dec 2026): a bill's plate is not in the system - add the vehicle from the bill card.</summary>
    [HttpPost("vehicles/quick")]
    public async Task<IActionResult> QuickAdd(QuickVehicle r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var plate = (r.Plate ?? "").Trim().ToUpperInvariant();
        if (Norm(plate).Length < 3) return BadRequest(new { message = "Type the plate number." });
        var all = await VehiclesAsync(ct);
        if (all.FirstOrDefault(v => Plates.Same(v.Plate, plate)) is { } have) return Ok(new { have.Id, plate = have.Plate, name = have.Name, kind = have.Kind, existed = true });
        if (await Plates.FindAsync(db, plate, null, ct) is { } inactive) return Conflict(new { message = Plates.Message(inactive) + " It is marked inactive - make it active again." });
        var make = (r.Make ?? "").Trim(); var model = (r.Model ?? "").Trim();
        if (r.Kind == "fleet")
        {
            var v = new FleetVehicle { PlateNo = plate, Make = make.Length > 0 ? make : null, Model = model.Length > 0 ? model : null, Type = r.Type is "Van" or "Pickup" or "Truck" ? r.Type : "Van",
                Name = $"{make} {model}".Trim(), Fuel = FleetFuel.Petrol, IsActive = true };
            db.FleetVehicles.Add(v);
            audit.Log(me.Id, "VehicleQuickAdded", nameof(FleetVehicle), v.Id, plate);
            await db.SaveChangesAsync(ct);
            return Ok(new { v.Id, plate, name = string.IsNullOrWhiteSpace(v.Name) ? v.Type : v.Name, kind = "fleet" });
        }
        if (r.EmployeeId is not Guid emp || !await db.Employees.AnyAsync(e => e.Id == emp, ct))
            return BadRequest(new { message = r.Kind == "private" ? "Choose whose car it is." : "Choose the person who mainly uses this car." });
        var c = new Vehicle { PlateNumber = plate, Make = make, Model = model, EmployeeId = emp, Ownership = r.Kind == "private" ? "Personal" : "TarahumAssigned", IsActive = true };
        db.Vehicles.Add(c);
        audit.Log(me.Id, "VehicleQuickAdded", nameof(Vehicle), c.Id, $"{plate} ({c.Ownership})");
        await db.SaveChangesAsync(ct);
        var owner = await db.Employees.AsNoTracking().Where(e => e.Id == emp).Select(e => e.FullName).FirstOrDefaultAsync(ct);
        return Ok(new { c.Id, plate, name = $"{make} {model}".Trim() + (r.Kind == "private" ? $" · {owner}" : ""), kind = r.Kind == "private" ? "private" : "car" });
    }

    // ------------------------------------------------------------------ v0.17.43 (asked 29 Dec 2026): duplicates, merge and delete
    /// <summary>Vehicles that share one plate (code + number): the same vehicle entered more than once.</summary>
    [HttpGet("vehicles/duplicates")]
    public async Task<IActionResult> Duplicates(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var all = await AllWithHistoryAsync(ct);
        var groups = new List<List<VRow>>();
        foreach (var v in all)
        {
            var g = groups.FirstOrDefault(x => x.Any(y => Plates.Same(y.Plate, v.Plate)));
            if (g is null) groups.Add(new() { v }); else g.Add(v);
        }
        return Ok(groups.Where(g => g.Count > 1).Select(g => g.OrderByDescending(x => x.History).ThenByDescending(x => x.Active)));
    }

    public record VRow(Guid Id, string Kind, string Plate, string Name, string? Owner, bool Active, int History);

    private async Task<List<VRow>> AllWithHistoryAsync(CancellationToken ct)
    {
        var fleet = await db.FleetVehicles.AsNoTracking().Select(v => new { v.Id, v.PlateNo, v.Name, v.Type, v.IsActive }).ToListAsync(ct);
        var cars = await db.Vehicles.AsNoTracking().Select(v => new { v.Id, v.PlateNumber, v.Make, v.Model, v.Year, v.IsActive, v.EmployeeId, v.Ownership }).ToListAsync(ct);
        var names = await db.Employees.AsNoTracking().Where(e => cars.Select(c => c.EmployeeId).Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var ids = fleet.Select(f => f.Id).Concat(cars.Select(c => c.Id)).ToList();
        var h = new Dictionary<Guid, int>();
        void Add(IEnumerable<Guid> xs) { foreach (var x in xs) h[x] = h.GetValueOrDefault(x) + 1; }
        Add(await db.Trips.AsNoTracking().Select(t => t.VehicleId).ToListAsync(ct));
        Add(await db.FleetDays.AsNoTracking().Select(t => t.VehicleId).ToListAsync(ct));
        Add(await db.FleetVehicleRecords.AsNoTracking().Select(t => t.VehicleId).ToListAsync(ct));
        Add(await db.FuelReceipts.AsNoTracking().Select(t => t.VehicleId).ToListAsync(ct));
        Add(await db.VehicleInspections.AsNoTracking().Select(t => t.VehicleId).ToListAsync(ct));
        return fleet.Select(f => new VRow(f.Id, "fleet", f.PlateNo, string.IsNullOrWhiteSpace(f.Name) ? f.Type : f.Name, null, f.IsActive, h.GetValueOrDefault(f.Id)))
            .Concat(cars.Select(c => new VRow(c.Id, c.Ownership is "TarahumAssigned" or "TarahumPool" ? "car" : "private", c.PlateNumber, $"{c.Make} {c.Model} {c.Year}".Trim(), names.GetValueOrDefault(c.EmployeeId), c.IsActive, h.GetValueOrDefault(c.Id))))
            .ToList();
    }

    public record MergeReq(Guid KeepId, List<Guid> RemoveIds, string? Confirm);

    /// <summary>Joins duplicates into the one to keep: every trip, day, bill, receipt, inspection and paper moves to it, then the copies are removed.</summary>
    [HttpPost("vehicles/merge")]
    public async Task<IActionResult> Merge(MergeReq r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (!string.Equals(r.Confirm?.Trim(), "MERGE", StringComparison.OrdinalIgnoreCase)) return BadRequest(new { message = "Type MERGE to confirm." });
        var all = await AllWithHistoryAsync(ct);
        var keep = all.FirstOrDefault(x => x.Id == r.KeepId);
        if (keep is null) return NotFound();
        var gone = all.Where(x => r.RemoveIds.Contains(x.Id) && x.Id != keep.Id).ToList();
        if (gone.Count == 0) return BadRequest(new { message = "Choose the copies to join into it." });
        if (gone.FirstOrDefault(x => !Plates.Same(x.Plate, keep.Plate)) is { } other) return BadRequest(new { message = $"{other.Plate} is a different plate from {keep.Plate} - only the same plate can be joined." });
        // a car's trips and fuel bills belong to cars, a van's working days to the fleet: across the two, only an empty copy can be joined
        foreach (var g in gone.Where(x => (x.Kind == "fleet") != (keep.Kind == "fleet")))
        {
            var busy = await db.Trips.AnyAsync(x => x.VehicleId == g.Id, ct) || await db.FuelReceipts.AnyAsync(x => x.VehicleId == g.Id, ct)
                || await db.OdometerReadings.AnyAsync(x => x.VehicleId == g.Id, ct) || await db.FleetDays.AnyAsync(x => x.VehicleId == g.Id, ct);
            if (busy) return BadRequest(new { message = $"{g.Plate} ({(g.Kind == "fleet" ? "fleet" : "car")}) has its own trips or working days - keep that one and join the other into it." });
        }
        // v0.17.44: SQL Server's retrying strategy runs the whole move as one retriable unit (it refused a plain transaction)
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            foreach (var g in gone)
            {
                var from = g.Id; var to = keep.Id;
                await db.Trips.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, to), ct);
                await db.OdometerReadings.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, to), ct);
                await db.FuelReceipts.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, to), ct);
                await db.FuelSettlements.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, to), ct);
                await db.FleetFuelFills.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, (Guid?)to), ct);
                await db.FleetVehicleRecords.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, to).SetProperty(x => x.VehicleKind, keep.Kind == "fleet" ? "fleet" : "car"), ct);
                await db.FleetDays.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, to), ct);
                await db.VehicleCustodies.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, to), ct);
                await db.FleetJobs.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, (Guid?)to), ct);
                await db.FleetFines.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, (Guid?)to), ct);
                await db.VehicleInspections.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, to), ct);
                await db.DamageCases.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, to), ct);
                await db.VehicleChecks.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, to), ct);
                await db.SupervisorTasks.Where(x => x.VehicleId == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.VehicleId, (Guid?)to), ct);
                await RemoveVehicleRowAsync(g, me.Id, $"joined into {keep.Plate}", ct);
            }
            audit.Log(me.Id, "VehiclesMerged", g0(keep), keep.Id, $"{string.Join(", ", gone.Select(x => x.Plate))} -> {keep.Plate}");
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });
        await db.AppSettings.Where(x => x.Key == "Veh.Advice." + keep.Id).ExecuteDeleteAsync(ct);
        PerfCache.Clear();
        return Ok(new { merged = gone.Count });
        static string g0(VRow v) => v.Kind == "fleet" ? nameof(FleetVehicle) : nameof(Vehicle);
    }

    private async Task RemoveVehicleRowAsync(VRow g, Guid by, string why, CancellationToken ct)
    {
        object? row = g.Kind == "fleet" ? await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == g.Id, ct) : await db.Vehicles.FirstOrDefaultAsync(x => x.Id == g.Id, ct);
        if (row is null) return;
        db.AppSettings.Add(new AppSetting { Key = $"Deleted.Vehicle.{DateTime.UtcNow:yyyyMMddHHmmss}.{g.Id:N}", Value = JsonSerializer.Serialize(new { byId = by, utc = DateTime.UtcNow, why, row }) });
        if (row is FleetVehicle fv) db.FleetVehicles.Remove(fv); else if (row is Vehicle cv) db.Vehicles.Remove(cv);
        audit.Log(by, "VehicleDeleted", g.Kind == "fleet" ? nameof(FleetVehicle) : nameof(Vehicle), g.Id, $"{g.Plate} ({why})");
    }

    public record DelReq(string? Confirm);

    /// <summary>Deletes a vehicle. One with history (trips, days, bills...) is made inactive instead, so nothing that happened is lost;
    /// a duplicate with history is joined into the right one with Merge.</summary>
    [HttpPost("vehicles/{id:guid}/delete")]
    public async Task<IActionResult> DeleteVehicle(Guid id, DelReq r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (!string.Equals(r.Confirm?.Trim(), "DELETE", StringComparison.OrdinalIgnoreCase)) return BadRequest(new { message = "Type DELETE to confirm." });
        var v = (await AllWithHistoryAsync(ct)).FirstOrDefault(x => x.Id == id);
        if (v is null) return NotFound();
        if (v.History > 0)
        {
            if (v.Kind == "fleet") await db.FleetVehicles.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false), ct);
            else await db.Vehicles.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false), ct);
            audit.Log(me.Id, "VehicleDeactivated", nameof(Vehicle), id, $"{v.Plate}: has {v.History} records, made inactive");
            await db.SaveChangesAsync(ct);
            PerfCache.Clear();
            return Ok(new { deleted = false, inactive = true, message = $"{v.Plate} has {v.History} trips, bills or other records, so it was made inactive instead of deleted (its history stays). If it is a copy of another vehicle, use Join duplicates." });
        }
        await RemoveVehicleRowAsync(v, me.Id, "deleted by the office", ct);
        await db.SaveChangesAsync(ct);
        PerfCache.Clear();
        return Ok(new { deleted = true });
    }

    /// <summary>v0.17.42: the cars (Tarahum and private) for the Vehicles & costs list.</summary>
    [HttpGet("cars")]
    public async Task<IActionResult> Cars(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var cars = await db.Vehicles.AsNoTracking().ToListAsync(ct);
        var names = await db.Employees.AsNoTracking().Where(e => cars.Select(c => c.EmployeeId).Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var onTrip = await db.Trips.AsNoTracking().Where(t => t.Status == TripStatus.Active).Select(t => new { t.VehicleId, t.EmployeeId }).ToListAsync(ct);
        return Ok(cars.OrderBy(c => c.PlateNumber).Select(c => new
        {
            c.Id, plateNo = c.PlateNumber, name = $"{c.Make} {c.Model}".Trim(), c.Year, kind = c.Ownership is "TarahumAssigned" or "TarahumPool" ? "car" : "private",
            c.Ownership, owner = names.GetValueOrDefault(c.EmployeeId), fuel = c.FuelGrade.ToString(), lastOdometerKm = c.LastOdometerKm, c.IsActive,
            inUseBy = onTrip.FirstOrDefault(t => t.VehicleId == c.Id) is { } t ? names.GetValueOrDefault(t.EmployeeId) ?? "" : null,
        }));
    }

    [HttpGet("vehicles")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var all = (await VehiclesAsync(ct)).Where(v => v.Kind != "private").ToList();
        var ids = all.Select(v => v.Id).ToList();
        var insp = await db.VehicleInspections.AsNoTracking().Where(i => ids.Contains(i.VehicleId) && i.Status == "Done").GroupBy(i => i.VehicleId)
            .Select(g => new { g.Key, Last = g.Max(i => i.Date), Next = g.Max(i => i.NextDate) }).ToListAsync(ct);
        var checks = await db.VehicleChecks.AsNoTracking().Where(c => ids.Contains(c.VehicleId)).GroupBy(c => c.VehicleId)
            .Select(g => new { g.Key, Last = g.Max(c => c.Date), Next = g.Max(c => c.NextDate), Open = g.Sum(c => c.OpenIssues) }).ToListAsync(ct);
        var from = Today().AddYears(-1).AddDays(1); var to = Today();
        var rows = new List<object>();
        foreach (var v in all)
        {
            var c = await CostsAsync(v, from, to, ct);
            var i = insp.FirstOrDefault(x => x.Key == v.Id); var k = checks.FirstOrDefault(x => x.Key == v.Id);
            rows.Add(new
            {
                v.Id, v.Kind, v.Plate, v.Name, v.Make, v.Model, v.Year, costs = c,
                lastInspection = i?.Last.ToString("yyyy-MM-dd"), nextInspection = (i?.Next ?? i?.Last.AddDays(7))?.ToString("yyyy-MM-dd"),
                inspectionDue = i is null || (i.Next ?? i.Last.AddDays(7)) <= Today(),
                lastCheck = k?.Last.ToString("yyyy-MM-dd"), nextCheck = (k?.Next ?? k?.Last.AddDays(7))?.ToString("yyyy-MM-dd"),
                checkDue = k is null || (k.Next ?? k.Last.AddDays(7)) <= Today(), openIssues = k?.Open ?? 0,
                advice = await AdviceCachedAsync(v.Id, ct) is { } a ? new { a.Verdict, a.Headline } : null,
            });
        }
        var waiting = await db.FleetVehicleRecords.AsNoTracking().CountAsync(r => !r.Confirmed && r.FileHash != null, ct);
        return Ok(new { from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd"), vehicles = rows, waiting, inspector = CanCare(me), office = IsOffice(me) });
    }

    // ------------------------------------------------------------------ costs (last 12 months unless asked)
    public record CostLine(decimal Fuel, decimal Maintenance, decimal Tyres, decimal Accident, decimal Renewals, decimal Fines, decimal Other, double Km, decimal Total, decimal? PerKm, Dictionary<string, decimal> ByCategory, decimal Wash = 0);

    private async Task<CostLine> CostsAsync(Ref v, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var recs = await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == v.Id && r.Confirmed && r.Date >= from && r.Date <= to && r.CostAed != null).ToListAsync(ct);
        decimal fuel; double km;
        if (v.Kind == "fleet")
        {
            var fv = await db.FleetVehicles.AsNoTracking().FirstAsync(x => x.Id == v.Id, ct);
            var c = await fleetVehicles.CostsAsync(fv, from, to, ct);   // ENOC statement + petrol bills not already on it (v0.17.15)
            fuel = c.Fuel; km = c.Km;
        }
        else
        {
            var fu = from.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = to.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
            var trips = await db.Trips.AsNoTracking().Where(t => t.VehicleId == v.Id && t.StartUtc >= fu && t.StartUtc < tu && t.Status != TripStatus.Cancelled)
                .Select(t => new { t.EstimatedCostAed, t.FinalDistanceKm, t.IsPersonal, t.OfficialKm, t.OfficialCostAed }).ToListAsync(ct);
            var bills = recs.Where(r => r.Kind == VehicleRecordKind.Fuel).Sum(r => r.CostAed ?? 0);
            if (v.Kind == "private")
            {
                // v0.17.42: a private car counts only what Tarahum pays - the official part of its trips - plus bills filed on it
                var off = trips.Where(t => !t.IsPersonal).ToList();
                km = off.Sum(t => t.OfficialKm ?? t.FinalDistanceKm ?? 0);
                fuel = off.Sum(t => t.OfficialCostAed ?? t.EstimatedCostAed ?? 0) + bills;
            }
            else
            {
                km = trips.Sum(t => t.FinalDistanceKm ?? 0);
                // v0.17.15: petrol bills uploaded for the car are the real cost; without any, the trips' estimate is used
                fuel = bills > 0 ? bills : trips.Sum(t => t.EstimatedCostAed ?? 0);
            }
        }
        decimal Sum(params VehicleRecordKind[] k) => recs.Where(r => k.Contains(r.Kind)).Sum(r => r.CostAed ?? 0);
        var maint = Sum(VehicleRecordKind.Service, VehicleRecordKind.Repair); var tyres = Sum(VehicleRecordKind.Tyres); var acc = Sum(VehicleRecordKind.Accident);
        var ren = Sum(VehicleRecordKind.Registration, VehicleRecordKind.Insurance, VehicleRecordKind.Permit); var fines = Sum(VehicleRecordKind.Fine);
        var other = Sum(VehicleRecordKind.Other, VehicleRecordKind.Purchase);
        var wash = Sum(VehicleRecordKind.CarWash);
        var total = fuel + maint + tyres + acc + ren + fines + other + wash;
        // parts of the bills by category (from what Tarahum AI read on each line)
        var cats = new Dictionary<string, decimal>();
        foreach (var r in recs.Where(r => r.AiJson != null))
            try
            {
                var b = JsonSerializer.Deserialize<AiService.BillRead>(r.AiJson!);
                foreach (var l in b?.Lines ?? new()) if (l.AmountAed is decimal a) cats[l.Category] = cats.GetValueOrDefault(l.Category) + a;
            }
            catch { }
        return new CostLine(Math.Round(fuel), Math.Round(maint), Math.Round(tyres), Math.Round(acc), Math.Round(ren), Math.Round(fines), Math.Round(other),
            Math.Round(km), Math.Round(total), km > 0 ? Math.Round(total / (decimal)km, 2) : null, cats.ToDictionary(x => x.Key, x => Math.Round(x.Value)), Math.Round(wash));
    }

    // ------------------------------------------------------------------ bills dropped in any number
    private static string? TextOf(byte[] bytes, string ext)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes));
            if (ext == ".docx")
            {
                var e = zip.GetEntry("word/document.xml"); if (e is null) return null;
                using var r = new StreamReader(e.Open());
                var xml = r.ReadToEnd().Replace("</w:p>", "\n").Replace("<w:tab/>", "\t");
                return WebUtility.HtmlDecode(Regex.Replace(xml, "<[^>]+>", ""));
            }
            if (ext == ".xlsx")
            {
                var shared = new List<string>();
                if (zip.GetEntry("xl/sharedStrings.xml") is { } ss)
                {
                    using var r = new StreamReader(ss.Open());
                    foreach (Match m in Regex.Matches(r.ReadToEnd(), "<si>(.*?)</si>", RegexOptions.Singleline))
                        shared.Add(WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, "<[^>]+>", "")));
                }
                var sb = new StringBuilder();
                foreach (var sh in zip.Entries.Where(x => x.FullName.StartsWith("xl/worksheets/sheet")))
                {
                    using var r = new StreamReader(sh.Open());
                    foreach (Match row in Regex.Matches(r.ReadToEnd(), "<row[^>]*>(.*?)</row>", RegexOptions.Singleline))
                    {
                        var cells = new List<string>();
                        foreach (Match c in Regex.Matches(row.Groups[1].Value, "<c([^>]*)>(.*?)</c>", RegexOptions.Singleline))
                        {
                            var v = Regex.Match(c.Groups[2].Value, "<v>(.*?)</v>").Groups[1].Value;
                            if (c.Groups[1].Value.Contains("t=\"s\"") && int.TryParse(v, out var si) && si < shared.Count) v = shared[si];
                            else if (c.Groups[2].Value.Contains("<is>")) v = Regex.Replace(c.Groups[2].Value, "<[^>]+>", "");
                            if (v.Length > 0) cells.Add(WebUtility.HtmlDecode(v));
                        }
                        if (cells.Count > 0) sb.AppendLine(string.Join(" | ", cells));
                    }
                }
                return sb.ToString();
            }
        }
        catch { }
        return null;
    }

    [HttpPost("bills")]
    [RequestSizeLimit(150_000_000)]
    public async Task<IActionResult> Bills([FromForm(Name = "files")] List<IFormFile> uploads, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        if (uploads.Count == 0) return BadRequest(new { message = "Choose one or more files." });
        var all = await VehiclesAsync(ct);
        var plates = all.Select(v => v.Plate).ToList();
        var results = new List<object>();
        foreach (var file in uploads.Take(40))
        {
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            var mime = ext switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", ".jpg" or ".jpeg" => "image/jpeg", _ => "" };
            if (mime.Length == 0 && ext is not (".docx" or ".xlsx")) { results.Add(new { file = file.FileName, ok = false, message = "Use PDF, a photo, Word (.docx) or Excel (.xlsx)." }); continue; }
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            var bytes = ms.ToArray();
            var hash = Convert.ToHexString(SHA256.HashData(bytes))[..32];
            var dup = await db.FleetVehicleRecords.AsNoTracking().FirstOrDefaultAsync(r => r.FileHash == hash, ct);
            if (dup is not null) { results.Add(new { file = file.FileName, ok = false, duplicate = true, message = "This file was uploaded before." }); continue; }
            var text = mime.Length == 0 ? TextOf(bytes, ext) : null;
            var read = await ai.ReadBillAsync(mime.Length > 0 ? bytes : null, mime.Length > 0 ? mime : null, text, plates, ct);
            var v = Match(all, read?.PlateNo);
            // the same invoice number from the same supplier already filed (a second copy or a photo of it)
            if (read?.InvoiceNo is string inv && inv.Length >= 3 && await db.FleetVehicleRecords.AsNoTracking().AnyAsync(r => r.ReferenceNo == inv && r.Workshop == read.Supplier, ct))
            { results.Add(new { file = file.FileName, ok = false, duplicate = true, message = $"Invoice {inv} from {read.Supplier} is already filed." }); continue; }
            var rec = new FleetVehicleRecord
            {
                VehicleId = v?.Id ?? Guid.Empty, VehicleKind = v?.Kind ?? "fleet", CreatedById = me.Id, Confirmed = false, FileHash = hash, PlateOnDocument = read?.PlateNo,
                Kind = Enum.TryParse<VehicleRecordKind>(read?.Kind, true, out var k) ? k : VehicleRecordKind.Other,
                Date = D(read?.Date) ?? Today(), Title = (read?.Title ?? Path.GetFileNameWithoutExtension(file.FileName)) is var t && t.Length > 200 ? t[..200] : t,
                Details = read?.Notes, Workshop = read?.Supplier, CostAed = read?.TotalAed ?? (read?.Lines.Where(l => l.AmountAed != null).Sum(l => l.AmountAed) is decimal s && s > 0 ? s : null),
                OdometerKm = read?.OdometerKm, ReferenceNo = read?.InvoiceNo, ExpiryDate = D(read?.ExpiryDate),
                AiJson = read is null ? null : JsonSerializer.Serialize(read), DocumentName = file.FileName,
            };
            var rel = Path.Combine((v?.Id ?? Guid.Empty).ToString("N"), rec.Id.ToString("N") + ext);
            var full = files.Under("documents", "vehicles", rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await System.IO.File.WriteAllBytesAsync(full, bytes, ct);
            rec.DocumentPath = rel;
            db.FleetVehicleRecords.Add(rec);
            audit.Log(me.Id, "VehicleBillUploaded", nameof(FleetVehicleRecord), rec.Id, $"{file.FileName} -> {v?.Plate ?? "not matched"}");
            await db.SaveChangesAsync(ct);
            results.Add(new { file = file.FileName, ok = true, read = read is not null, rec.Id, vehicleId = v?.Id, plate = v?.Plate, plateOnDocument = read?.PlateNo,
                kind = rec.Kind.ToString(), rec.Title, date = rec.Date.ToString("yyyy-MM-dd"), costAed = rec.CostAed, supplier = rec.Workshop });
        }
        return Ok(results);
    }

    /// <summary>Bills waiting for a person to check them (and the ones whose vehicle could not be found).</summary>
    [HttpGet("bills/waiting")]
    public async Task<IActionResult> Waiting(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var all = (await VehiclesAsync(ct)).ToDictionary(v => v.Id);
        var recs = await db.FleetVehicleRecords.AsNoTracking().Where(r => !r.Confirmed && r.FileHash != null).OrderByDescending(r => r.CreatedUtc).Take(200).ToListAsync(ct);
        return Ok(recs.Select(r => new
        {
            r.Id, r.VehicleId, plate = all.GetValueOrDefault(r.VehicleId)?.Plate, r.PlateOnDocument, kind = r.Kind.ToString(), date = r.Date.ToString("yyyy-MM-dd"), r.Title,
            r.Workshop, r.CostAed, r.OdometerKm, r.ReferenceNo, r.Details, r.DocumentName,
            lines = r.AiJson is null ? null : (JsonSerializer.Deserialize<AiService.BillRead>(r.AiJson)?.Lines),
        }));
    }

    public record Confirm(Guid? VehicleId, string? Kind, string? Date, string? Title, decimal? CostAed, double? OdometerKm, bool? Remove);

    [HttpPost("bills/{id:guid}/confirm")]
    public async Task<IActionResult> ConfirmBill(Guid id, Confirm r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var rec = await db.FleetVehicleRecords.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec is null) return NotFound();
        if (r.Remove == true) { db.FleetVehicleRecords.Remove(rec); await db.SaveChangesAsync(ct); return NoContent(); }
        var all = await VehiclesAsync(ct);
        if (r.VehicleId is Guid vid) { var v = all.FirstOrDefault(x => x.Id == vid); if (v is null) return BadRequest(new { message = "Vehicle not found." }); rec.VehicleId = v.Id; rec.VehicleKind = v.Kind; }
        if (rec.VehicleId == Guid.Empty) return BadRequest(new { message = "Choose the vehicle first." });
        if (Enum.TryParse<VehicleRecordKind>(r.Kind, true, out var k)) rec.Kind = k;
        if (D(r.Date) is DateOnly d) rec.Date = d;
        if (!string.IsNullOrWhiteSpace(r.Title)) rec.Title = r.Title.Trim();
        if (r.CostAed is decimal c) rec.CostAed = c;
        if (r.OdometerKm is double o) rec.OdometerKm = o;
        rec.Confirmed = true; rec.UpdatedUtc = DateTime.UtcNow;
        await ApplyConfirmedAsync(rec, ct);
        audit.Log(me.Id, "VehicleBillConfirmed", nameof(FleetVehicleRecord), rec.Id, $"{rec.Kind} {rec.Title} {rec.CostAed}");
        await db.SaveChangesAsync(ct);
        await db.AppSettings.Where(x => x.Key == "Veh.Advice." + rec.VehicleId).ExecuteDeleteAsync(ct);   // costs changed: advice is made again
        return NoContent();
    }

    /// <summary>v0.17.34: a confirmed bill updates the vehicle (renewal and insurance dates, oil change and next service).</summary>
    private async Task ApplyConfirmedAsync(FleetVehicleRecord rec, CancellationToken ct)
    {
        // v0.17.15: Tarahum cars too (registration, insurance, service and oil from their bills)
        IServicedVehicle? fv = rec.VehicleKind == "fleet" ? await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == rec.VehicleId, ct)
            : await db.Vehicles.FirstOrDefaultAsync(x => x.Id == rec.VehicleId, ct);
        if (fv is not null)
        {
            FleetVehicleService.ApplyRecord(fv, rec);
            // v0.17.3: oil change from the bill (the km on it), for the oil-change reminder
            var read = rec.AiJson is null ? null : JsonSerializer.Deserialize<AiService.BillRead>(rec.AiJson);
            if (read?.OilChange == true)
            {
                var prev = await db.FleetVehicleRecords.AsNoTracking().Where(x => x.VehicleId == rec.VehicleId && x.Id != rec.Id && x.Confirmed && x.OdometerKm != null
                    && x.Date <= rec.Date && x.AiJson != null && (x.AiJson.Contains("\"OilChange\":true") || x.AiJson.Contains("\"Category\":\"oil\""))).OrderByDescending(x => x.Date).Select(x => x.OdometerKm).FirstOrDefaultAsync(ct);
                FleetVehicleService.ApplyOil(fv, rec, read, prev);
            }
        }
    }

    [HttpGet("records/{id:guid}/file")]
    public async Task<IActionResult> RecordFile(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var rec = await db.FleetVehicleRecords.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec?.DocumentPath is null) return NotFound();
        var full = files.Under("documents", "vehicles", rec.DocumentPath);
        if (!System.IO.File.Exists(full)) return NotFound();
        var ext = Path.GetExtension(full).ToLowerInvariant();
        var type = ext switch { ".pdf" => "application/pdf", ".png" => "image/png", ".webp" => "image/webp", ".jpg" or ".jpeg" => "image/jpeg",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", _ => "application/octet-stream" };
        return PhysicalFile(full, type, rec.DocumentName ?? Path.GetFileName(full));
    }

    // ------------------------------------------------------------------ one vehicle: costs, bills, inspections, checks, advice
    [HttpGet("vehicles/{id:guid}")]
    public async Task<IActionResult> Vehicle(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var v = (await VehiclesAsync(ct)).FirstOrDefault(x => x.Id == id);
        if (v is null) return NotFound();
        var to = Today();
        var year = await CostsAsync(v, to.AddYears(-1).AddDays(1), to, ct);
        var all = await CostsAsync(v, v.Acquired ?? to.AddYears(-10), to, ct);
        var recs = await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == id).OrderByDescending(r => r.Date).Take(300).ToListAsync(ct);
        var insp = await db.VehicleInspections.AsNoTracking().Where(i => i.VehicleId == id).OrderByDescending(i => i.Date).Take(60).ToListAsync(ct);
        var checks = await db.VehicleChecks.AsNoTracking().Where(c => c.VehicleId == id).OrderByDescending(c => c.Date).Take(60).ToListAsync(ct);
        var names = await Names(insp.SelectMany(i => new[] { i.Inspector1Id, i.Inspector2Id }).Concat(checks.SelectMany(c => new[] { c.DriverId, c.InspectorId })), ct);
        return Ok(new
        {
            vehicle = v, costsYear = year, costsAll = all,
            records = recs.Select(r => new { r.Id, kind = r.Kind.ToString(), date = r.Date.ToString("yyyy-MM-dd"), r.Title, r.Workshop, r.CostAed, r.OdometerKm, r.Confirmed, hasFile = r.DocumentPath != null, r.Details, r.EstimateAed, r.Supporting, r.SharePct, r.ReferenceNo, checks = r.Warnings == null ? 0 : r.Warnings.Split('\n').Length }),
            inspections = insp.Select(i => new { i.Id, date = i.Date.ToString("yyyy-MM-dd"), next = i.NextDate?.ToString("yyyy-MM-dd"), i.Status, i.NewDamages, i.AiSummary,
                inspector1 = i.Inspector1Id is Guid a ? names.GetValueOrDefault(a) : null, inspector2 = i.Inspector2Id is Guid b ? names.GetValueOrDefault(b) : null, i.UsersBetween }),
            checks = checks.Select(c => new { c.Id, date = c.Date.ToString("yyyy-MM-dd"), next = c.NextDate?.ToString("yyyy-MM-dd"), c.OpenIssues, c.CorrectiveAction,
                driver = c.DriverId is Guid a ? names.GetValueOrDefault(a) : null, inspector = c.InspectorId is Guid b ? names.GetValueOrDefault(b) : null, items = JsonDocument.Parse(c.ItemsJson).RootElement }),
            advice = await AdviceCachedAsync(id, ct),
            adviceStale = CanCare(me) && await AdviceFpAsync(id, ct) != await db.AppSettings.AsNoTracking().Where(x => x.Key == "Veh.AdviceFp." + id).Select(x => x.Value).FirstOrDefaultAsync(ct),
            service = await ServiceOfAsync(id, ct),   // v0.17.15
            canEditDates = IsOffice(me),
        });
    }

    // ------------------------------------------------------------------ v0.17.15: papers, oil and service dates (vans and Tarahum cars)
    private async Task<IServicedVehicle?> ServicedAsync(Guid id, CancellationToken ct) =>
        (IServicedVehicle?)await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == id, ct)
        ?? await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id && (x.Ownership == "TarahumAssigned" || x.Ownership == "TarahumPool"), ct);

    private async Task<object?> ServiceOfAsync(Guid id, CancellationToken ct)
    {
        var v = await ServicedAsync(id, ct);
        if (v is null) return null;
        string? S(DateOnly? d) => d?.ToString("yyyy-MM-dd");
        return new { registrationExpiry = S(v.RegistrationExpiry), insuranceExpiry = S(v.InsuranceExpiry), nextServiceDate = S(v.NextServiceDate), v.NextServiceKm,
            v.ServiceIntervalKm, v.ServiceIntervalMonths, v.OilNextKm, oilNextDate = S(v.OilNextDate), v.OilNextSource, oilLastDate = S(v.OilLastDate), v.OilLastKm, km = v.LastOdometerKm };
    }

    public record DatesUpsert(string? RegistrationExpiry, string? InsuranceExpiry, string? NextServiceDate, double? NextServiceKm,
        int? ServiceIntervalKm, int? ServiceIntervalMonths, double? OilNextKm);

    [HttpPut("vehicles/{id:guid}/dates")]
    public async Task<IActionResult> SaveDates(Guid id, [FromBody] DatesUpsert r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var v = await ServicedAsync(id, ct);
        if (v is null) return NotFound();
        v.RegistrationExpiry = D(r.RegistrationExpiry); v.InsuranceExpiry = D(r.InsuranceExpiry);
        v.NextServiceDate = D(r.NextServiceDate); v.NextServiceKm = r.NextServiceKm is > 0 ? r.NextServiceKm : null;
        v.ServiceIntervalKm = r.ServiceIntervalKm is > 0 ? r.ServiceIntervalKm : null; v.ServiceIntervalMonths = r.ServiceIntervalMonths is > 0 ? r.ServiceIntervalMonths : null;
        if (r.OilNextKm != v.OilNextKm) { v.OilNextKm = r.OilNextKm is > 0 ? r.OilNextKm : null; v.OilNextSource = "entered by hand"; }
        v.UpdatedUtc = DateTime.UtcNow;
        audit.Log(me.Id, "VehicleDatesChanged", "Vehicle", id, $"reg {v.RegistrationExpiry} ins {v.InsuranceExpiry} service {v.NextServiceDate}/{v.NextServiceKm} oil {v.OilNextKm}");
        await db.SaveChangesAsync(ct);
        await SupervisorTodo.RefreshAsync(scopes, ct);   // the to-do list follows the new dates straight away
        return NoContent();
    }

    private async Task<Dictionary<Guid, string>> Names(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var l = ids.Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        return await db.Employees.AsNoTracking().Where(e => l.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
    }

    // v0.17.16 (agreed 27 Dec 2026): the advice is made again by itself when new confirmed bills or a finished inspection came in since
    private async Task<string> AdviceFpAsync(Guid id, CancellationToken ct)
    {
        var recs = await db.FleetVehicleRecords.AsNoTracking().CountAsync(r => r.VehicleId == id && r.Confirmed, ct);
        var insp = await db.VehicleInspections.AsNoTracking().CountAsync(i => i.VehicleId == id && i.Status == "Done", ct);
        return $"{recs}:{insp}";
    }
    private async Task SetFpAsync(Guid id, string fp, CancellationToken ct)
    {
        var k = "Veh.AdviceFp." + id;
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == k, ct);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = k, Value = fp }); else row.Value = fp;
    }

    private async Task<AiService.VehicleAdvice?> AdviceCachedAsync(Guid id, CancellationToken ct)
    {
        var s = await db.AppSettings.AsNoTracking().Where(x => x.Key == "Veh.Advice." + id).Select(x => x.Value).FirstOrDefaultAsync(ct);
        try { return s is null ? null : JsonSerializer.Deserialize<AiService.VehicleAdvice>(s); } catch { return null; }
    }

    [HttpPost("vehicles/{id:guid}/advice")]
    public async Task<IActionResult> Advice(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var all = await VehiclesAsync(ct);
        var v = all.FirstOrDefault(x => x.Id == id);
        if (v is null) return NotFound();
        var to = Today();
        var year = await CostsAsync(v, to.AddYears(-1).AddDays(1), to, ct);
        // the fleet average for comparison
        var others = new List<CostLine>();
        foreach (var o in all.Where(x => x.Kind == v.Kind && x.Id != v.Id).Take(30)) others.Add(await CostsAsync(o, to.AddYears(-1).AddDays(1), to, ct));
        var avgPerKm = others.Where(o => o.PerKm != null).Select(o => o.PerKm!.Value).DefaultIfEmpty().Average();
        var recs = await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == id && r.Confirmed).OrderByDescending(r => r.Date).Take(60).ToListAsync(ct);
        var insp = await db.VehicleInspections.AsNoTracking().Where(i => i.VehicleId == id && i.Status == "Done").OrderByDescending(i => i.Date).Take(6).ToListAsync(ct);
        var checks = await db.VehicleChecks.AsNoTracking().Where(c => c.VehicleId == id).OrderByDescending(c => c.Date).Take(6).ToListAsync(ct);
        var sb = new StringBuilder();
        sb.AppendLine($"Vehicle: {v.Plate}, {v.Make} {v.Model} {v.Year}, {(v.Kind == "fleet" ? "collection van/pickup" : v.Kind == "private" ? "staff member's private car used for Tarahum work (fuel paid by Tarahum)" : "Tarahum staff car")}; odometer {v.Km:0} km; market value {(v.MarketValue is decimal mv ? $"about AED {mv:N0}" : "unknown")}.");
        sb.AppendLine($"Last 12 months: total AED {year.Total:N0} (fuel {year.Fuel:N0}, service+repairs {year.Maintenance:N0}, tyres {year.Tyres:N0}, accident {year.Accident:N0}, renewals {year.Renewals:N0}, fines {year.Fines:N0}); {year.Km:N0} km; cost per km {year.PerKm?.ToString("0.00") ?? "-"} AED (similar vehicles average {avgPerKm:0.00}).");
        if (year.ByCategory.Count > 0) sb.AppendLine("Bill parts by category: " + string.Join(", ", year.ByCategory.OrderByDescending(x => x.Value).Select(x => $"{x.Key} AED {x.Value:N0}")));
        sb.AppendLine("Maintenance records (newest first):");
        foreach (var r in recs) sb.AppendLine($"- {r.Date:yyyy-MM-dd} {r.Kind}: {r.Title}{(r.CostAed is decimal c ? $", AED {c:N0}" : "")}{(r.OdometerKm is double o ? $", at {o:0} km" : "")}{(string.IsNullOrWhiteSpace(r.Details) ? "" : " - " + (r.Details.Length > 200 ? r.Details[..200] : r.Details))}");
        foreach (var i in insp) sb.AppendLine($"- Inspection {i.Date:yyyy-MM-dd}: {i.AiSummary} ({i.NewDamages} new damages)");
        foreach (var c in checks.Where(c => c.OpenIssues > 0)) sb.AppendLine($"- Checklist {c.Date:yyyy-MM-dd}: {c.OpenIssues} items not OK. {c.CorrectiveAction}");
        // v0.17.34 (agreed 28 Dec 2026): the detective view - estimates waiting, what the bills flagged, and who drove it and how
        foreach (var r in await db.FleetVehicleRecords.AsNoTracking().Where(r => r.VehicleId == id && r.EstimateAed != null && r.CostAed == null).OrderByDescending(r => r.Date).Take(10).ToListAsync(ct))
            sb.AppendLine($"- ESTIMATE not approved yet {r.Date:yyyy-MM-dd}: {r.Title}, AED {r.EstimateAed:N0}{(r.OdometerKm is double o2 ? $", at {o2:0} km" : "")}");
        foreach (var r in recs.Where(r => r.Warnings != null).Take(10)) sb.AppendLine($"- Flag on {r.Date:yyyy-MM-dd} {r.Title}: {r.Warnings!.Replace('\n', ';')}");
        if (v.Kind == "fleet")
        {
            var f0 = to.AddYears(-1).AddDays(1);
            var fu = f0.ToDateTime(TimeOnly.MinValue).AddHours(-4);
            var used = await db.FleetDays.AsNoTracking().Where(d => d.VehicleId == id && d.StartUtc >= fu).GroupBy(d => d.DriverId)
                .Select(g => new { g.Key, Days = g.Count(), Km = g.Sum(d => d.GpsKm) }).ToListAsync(ct);
            if (used.Count > 0)
            {
                var perf = await ActivatorUtilities.CreateInstance<FleetInsightsController>(HttpContext.RequestServices).AllAsync(f0, to, ct);
                sb.AppendLine("WHO DROVE IT in the last 12 months (driving per 100 km; fleet average in brackets):");
                var w = perf.Where(p => p.Km > 50).ToList();
                double Avg(Func<FleetInsightsController.Perf, double> g) => w.Count > 0 ? w.Average(g) : 0;
                foreach (var u in used.OrderByDescending(x => x.Km))
                {
                    var p = perf.FirstOrDefault(x => x.Id == u.Key);
                    sb.AppendLine(p is null ? $"- driver {u.Key}: {u.Days} days, {u.Km:0} km"
                        : $"- {p.Name}: {u.Days} days and {u.Km:0} km on this vehicle; harsh braking {p.BrakesPer100:0.#} ({Avg(x => x.BrakesPer100):0.#}), harsh acceleration {p.AccelsPer100:0.#} ({Avg(x => x.AccelsPer100):0.#}), harsh events {p.HarshPer100:0.#} ({Avg(x => x.HarshPer100):0.#}), over-speeding {p.OverSpeedPer100:0.#} ({Avg(x => x.OverSpeedPer100):0.#}), idling {p.IdlePct:0}% ({Avg(x => x.IdlePct):0}%), top speed {p.TopKmh:0} km/h, items per day {(p.Days > 0 ? p.Items / (double)p.Days : 0):0} ({Avg(x => x.Days > 0 ? x.Items / (double)x.Days : 0):0}), fines {p.Fines}");
                }
            }
        }
        var a = await ai.VehicleAdviceAsync(sb.ToString(), ct);
        if (a is null) return StatusCode(503, new { message = "Tarahum AI could not answer right now. Try again in a minute." });
        var key = "Veh.Advice." + id;
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
        var json = JsonSerializer.Serialize(a);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = json }); else row.Value = json;
        await SetFpAsync(id, await AdviceFpAsync(id, ct), ct);   // v0.17.16: what the advice was made from
        await db.SaveChangesAsync(ct);
        return Ok(a);
    }

    // ------------------------------------------------------------------ the weekly inspection
    public record NewInspection(Guid VehicleId, string? Date, double? OdometerKm);

    [HttpPost("inspections")]
    public async Task<IActionResult> StartInspection(NewInspection r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var v = (await VehiclesAsync(ct)).FirstOrDefault(x => x.Id == r.VehicleId);
        if (v is null) return NotFound();
        var date = D(r.Date) ?? Today();
        var ins = new VehicleInspection { VehicleId = v.Id, VehicleKind = v.Kind, Plate = v.Plate, Date = date, NextDate = date.AddDays(7), OdometerKm = r.OdometerKm, Inspector1Id = me.Id };
        // v0.17.27: the secondary inspector confirms (2nd signature) - chosen by itself
        var roles = await new SettingsService(db).GetAsync();
        if (roles.SecondInspectorId is Guid sec && sec != me.Id) ins.Inspector2Id = sec;
        else if (roles.PrimaryInspectorId is Guid pri && pri != me.Id) ins.Inspector2Id = pri;
        db.VehicleInspections.Add(ins);
        await db.SaveChangesAsync(ct);
        return Ok(new { ins.Id });
    }

    [HttpGet("inspections/{id:guid}")]
    public async Task<IActionResult> Inspection(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var i = await db.VehicleInspections.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        var photos = await db.InspectionPhotos.AsNoTracking().Where(p => p.InspectionId == id).OrderBy(p => p.CreatedUtc).ToListAsync(ct);
        var names = await Names(new[] { i.Inspector1Id, i.Inspector2Id }, ct);
        var inspectors = await db.Employees.AsNoTracking().Where(e => e.IsActive && (e.IsVehicleInspector || e.FleetRole == FleetRole.Supervisor)).OrderBy(e => e.FullName).Select(e => new { e.Id, e.FullName }).ToListAsync(ct);
        return Ok(new
        {
            i.Id, i.VehicleId, i.Plate, date = i.Date.ToString("yyyy-MM-dd"), next = i.NextDate?.ToString("yyyy-MM-dd"), i.OdometerKm, i.Notes, i.Status, i.NewDamages, i.AiSummary, i.UsersBetween,
            i.Inspector1Id, inspector1 = i.Inspector1Id is Guid a ? names.GetValueOrDefault(a) : null, signed1 = i.Inspector1Sign != null,
            i.Inspector2Id, inspector2 = i.Inspector2Id is Guid b ? names.GetValueOrDefault(b) : null, signed2 = i.Inspector2Sign != null,
            photos = photos.Select(p => new { p.Id, p.Side, p.Note, damages = p.DamagesJson is null ? (JsonElement?)null : JsonDocument.Parse(p.DamagesJson).RootElement }),
            inspectors, sides = Sides, declaration = Declaration,
            marks = i.MarksJson is null ? (JsonElement?)null : JsonDocument.Parse(i.MarksJson).RootElement, kind = i.VehicleKind,
        });
    }

    public const string Declaration = "This inspection report records the existing dents, scratches and damages shown in the pictures and listed in the report. " +
        "Any company vehicle used for official company work must be returned in the same condition. If any additional damage is found other than the damages " +
        "already recorded in this report, the person using the vehicle will be held responsible.";

    [HttpPost("inspections/{id:guid}/photo")]
    [RequestSizeLimit(40_000_000)]
    public async Task<IActionResult> InspectionPhotoUpload(Guid id, [FromForm] string side, IFormFile file, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var i = await db.VehicleInspections.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        if (i.Status == "Done") return BadRequest(new { message = "This inspection is finished." });
        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        var p = new InspectionPhoto { InspectionId = id, Side = Sides.Contains(side) ? side : "Other" };
        var rel = Path.Combine(i.VehicleId.ToString("N"), id.ToString("N"), p.Id.ToString("N") + ".jpg");
        var full = files.Under("documents", "inspections", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await System.IO.File.WriteAllBytesAsync(full, bytes, ct);
        p.PhotoPath = rel;
        // the same side at the last finished inspection, to find new damage
        var prevIns = await db.VehicleInspections.AsNoTracking().Where(x => x.VehicleId == i.VehicleId && x.Status == "Done" && x.Id != id).OrderByDescending(x => x.Date).FirstOrDefaultAsync(ct);
        byte[]? prev = null;
        if (prevIns is not null && await db.InspectionPhotos.AsNoTracking().Where(x => x.InspectionId == prevIns.Id && x.Side == p.Side).OrderByDescending(x => x.CreatedUtc).FirstOrDefaultAsync(ct) is { } pp
            && System.IO.File.Exists(files.Under("documents", "inspections", pp.PhotoPath)))
            prev = await System.IO.File.ReadAllBytesAsync(files.Under("documents", "inspections", pp.PhotoPath), ct);
        var v = (await VehiclesAsync(ct)).FirstOrDefault(x => x.Id == i.VehicleId);
        var res = await ai.InspectPhotoAsync(bytes, p.Side, $"{v?.Make} {v?.Model} {v?.Year} ({i.Plate})", prev, ct);
        if (res is not null)
        {
            p.DamagesJson = JsonSerializer.Serialize(res.Damages.Select(d => new { type = d.Type, where = d.Where, zone = d.Zone, severity = d.Severity, isNew = d.IsNew && prev != null, confirmed = true }));
            p.Note = res.Summary + (res.AcWorking == false ? " AC does not seem to be working." : "");
        }
        db.InspectionPhotos.Add(p);
        await db.SaveChangesAsync(ct);
        return Ok(new { p.Id, p.Side, p.Note, damages = p.DamagesJson is null ? (JsonElement?)null : JsonDocument.Parse(p.DamagesJson).RootElement, ai = res is not null, compared = prev != null });
    }

    [HttpGet("photos/{id:guid}")]
    public async Task<IActionResult> InspectionPhotoFile(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var p = await db.InspectionPhotos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        var full = files.Under("documents", "inspections", p.PhotoPath);
        return System.IO.File.Exists(full) ? PhysicalFile(full, "image/jpeg") : NotFound();
    }

    public record PhotoEdit(string? DamagesJson, string? Note, bool? Remove);
    [HttpPut("photos/{id:guid}")]
    public async Task<IActionResult> EditPhoto(Guid id, PhotoEdit r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var p = await db.InspectionPhotos.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (r.Remove == true) db.InspectionPhotos.Remove(p);
        else
        {
            if (r.DamagesJson is not null) { try { JsonDocument.Parse(r.DamagesJson); p.DamagesJson = r.DamagesJson; } catch { return BadRequest(new { message = "Damages list not valid." }); } }
            if (r.Note is not null) p.Note = r.Note.Trim();
        }
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    public record InspectionEdit(string? Date, string? NextDate, double? OdometerKm, string? Notes, Guid? Inspector2Id);
    [HttpPut("inspections/{id:guid}")]
    public async Task<IActionResult> EditInspection(Guid id, InspectionEdit r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var i = await db.VehicleInspections.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        if (D(r.Date) is DateOnly d) i.Date = d;
        if (D(r.NextDate) is DateOnly n) i.NextDate = n;
        if (r.OdometerKm is double o) i.OdometerKm = o;
        if (r.Notes is not null) i.Notes = r.Notes.Trim();
        if (r.Inspector2Id is Guid i2 && i2 != i.Inspector2Id) { i.Inspector2Id = i2; i.Inspector2Sign = null; i.Inspector2SignedUtc = null; }
        i.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    public record Sign(int Who, string Png);
    /// <summary>A signature drawn on the screen (who = 1 or 2). The inspector signs on his own device or hands it over.</summary>
    [HttpPost("inspections/{id:guid}/sign")]
    public async Task<IActionResult> SignInspection(Guid id, Sign r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var i = await db.VehicleInspections.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        var b64 = r.Png.Contains(',') ? r.Png[(r.Png.IndexOf(',') + 1)..] : r.Png;
        byte[] png; try { png = Convert.FromBase64String(b64); } catch { return BadRequest(new { message = "Signature not readable." }); }
        if (png.Length < 200 || png.Length > 2_000_000) return BadRequest(new { message = "Please sign in the box." });
        var rel = Path.Combine(i.VehicleId.ToString("N"), id.ToString("N"), $"sign{r.Who}.png");
        var full = files.Under("documents", "inspections", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await System.IO.File.WriteAllBytesAsync(full, png, ct);
        if (r.Who == 2) { i.Inspector2Sign = rel; i.Inspector2SignedUtc = DateTime.UtcNow; } else { i.Inspector1Sign = rel; i.Inspector1SignedUtc = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Who had the vehicle between two dates: van drivers and helpers, or the car's custody holders and trip drivers.</summary>
    private async Task<List<string>> UsersBetweenAsync(Guid vehicleId, string kind, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var fu = from.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = to.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var ids = new List<Guid>();
        if (kind == "fleet")
        {
            var days = await db.FleetDays.AsNoTracking().Where(d => d.VehicleId == vehicleId && d.StartUtc >= fu && d.StartUtc < tu).ToListAsync(ct);
            ids.AddRange(days.Select(d => d.DriverId)); ids.AddRange(days.Where(d => d.Helper1Id != null).Select(d => d.Helper1Id!.Value)); ids.AddRange(days.Where(d => d.Helper2Id != null).Select(d => d.Helper2Id!.Value));
        }
        else
        {
            ids.AddRange(await db.VehicleCustodies.AsNoTracking().Where(c => c.VehicleId == vehicleId && c.TakenUtc < tu && (c.ReturnedUtc == null || c.ReturnedUtc >= fu)).Select(c => c.EmployeeId).ToListAsync(ct));
            ids.AddRange(await db.Trips.AsNoTracking().Where(t => t.VehicleId == vehicleId && t.StartUtc >= fu && t.StartUtc < tu).Select(t => t.EmployeeId).Distinct().ToListAsync(ct));
        }
        var n = await Names(ids.Distinct().Select(x => (Guid?)x), ct);
        return n.Values.OrderBy(x => x).ToList();
    }

    /// <summary>v0.16.5: who had the vehicle, with their days, km and trips, for the investigation.</summary>
    private async Task<List<object>> CandidatesAsync(Guid vehicleId, string kind, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var fu = from.ToDateTime(TimeOnly.MinValue).AddHours(-4); var tu = to.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var rows = new List<(Guid id, string role, DateOnly date, double km, string detail)>();
        if (kind == "fleet")
        {
            foreach (var d in await db.FleetDays.AsNoTracking().Where(d => d.VehicleId == vehicleId && d.StartUtc >= fu && d.StartUtc < tu).ToListAsync(ct))
            {
                var km = FuelTrack.Core.Calc.FleetCalc.DayKm(d.StartOdometerKm, d.EndOdometerKm, d.AiStartKm, d.AiEndKm, d.GpsKm, d.StartUtc, d.EndUtc).Km;
                var date = DateOnly.FromDateTime(d.StartUtc.AddHours(4));
                var donors = await db.FleetJobs.AsNoTracking().CountAsync(j => j.DayId == d.Id, ct);
                rows.Add((d.DriverId, "Driver", date, km, $"{donors} donors"));
                if (d.Helper1Id is Guid h1) rows.Add((h1, "Helper", date, km, $"{donors} donors"));
                if (d.Helper2Id is Guid h2) rows.Add((h2, "Helper", date, km, $"{donors} donors"));
            }
        }
        else
        {
            foreach (var c in await db.VehicleCustodies.AsNoTracking().Where(c => c.VehicleId == vehicleId && c.TakenUtc < tu && (c.ReturnedUtc == null || c.ReturnedUtc >= fu)).ToListAsync(ct))
                rows.Add((c.EmployeeId, "Had the car", DateOnly.FromDateTime(c.TakenUtc.AddHours(4)), c.ReturnedKm is double rk ? rk - c.TakenKm : 0, "custody"));
            foreach (var t in await db.Trips.AsNoTracking().Where(t => t.VehicleId == vehicleId && t.StartUtc >= fu && t.StartUtc < tu).Select(t => new { t.EmployeeId, t.StartUtc, t.FinalDistanceKm }).ToListAsync(ct))
                rows.Add((t.EmployeeId, "Drove", DateOnly.FromDateTime(t.StartUtc.AddHours(4)), t.FinalDistanceKm ?? 0, "trip"));
        }
        var names = await Names(rows.Select(r => (Guid?)r.id), ct);
        return rows.GroupBy(r => r.id).Select(g => (object)new
        {
            employeeId = g.Key, name = names.GetValueOrDefault(g.Key) ?? "?", role = string.Join("/", g.Select(x => x.role).Distinct()),
            days = g.Select(x => x.date).Distinct().Count(), lastDate = g.Max(x => x.date).ToString("yyyy-MM-dd"),
            dates = string.Join(", ", g.Select(x => x.date).Distinct().OrderBy(x => x).Select(x => x.ToString("dd MMM"))), km = Math.Round(g.Sum(x => x.km)),
            detail = string.Join(", ", g.GroupBy(x => x.detail).Select(x => x.Key == "trip" ? $"{x.Count()} trips" : x.Key == "custody" ? "had custody" : $"{x.Count()} days")),
        }).OrderByDescending(x => ((dynamic)x).lastDate).ToList();
    }

    [HttpPost("inspections/{id:guid}/finish")]
    public async Task<IActionResult> FinishInspection(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var i = await db.VehicleInspections.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        var photos = await db.InspectionPhotos.AsNoTracking().Where(p => p.InspectionId == id).ToListAsync(ct);
        var missing = Sides.Where(s => !photos.Any(p => p.Side == s)).ToList();
        if (missing.Count > 0) return BadRequest(new { message = "Add a photo of: " + string.Join(", ", missing) + "." });
        if (i.Inspector1Sign is null) return BadRequest(new { message = "The first inspector has to sign." });
        if (i.Inspector2Id is null) return BadRequest(new { message = "Choose the 2nd inspector." });
        if (i.Inspector2Sign is null) return BadRequest(new { message = "The 2nd inspector has not signed yet: let him sign in his box." });
        var damages = new List<(string side, string type, string where, string sev, bool isNew)>();
        foreach (var p in photos.Where(p => p.DamagesJson != null))
            foreach (var d in JsonDocument.Parse(p.DamagesJson!).RootElement.EnumerateArray())
                if (!d.TryGetProperty("confirmed", out var c) || c.ValueKind != JsonValueKind.False)
                    damages.Add((p.Side, d.GetProperty("type").GetString() ?? "", d.GetProperty("where").GetString() ?? "", d.GetProperty("severity").GetString() ?? "", d.TryGetProperty("isNew", out var n) && n.ValueKind == JsonValueKind.True));
        // v0.16.5: damage the inspector marked by hand on the 3D model
        if (!string.IsNullOrWhiteSpace(i.MarksJson))
            foreach (var m in JsonDocument.Parse(i.MarksJson).RootElement.EnumerateArray())
                damages.Add(("3D", m.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "", (m.TryGetProperty("zone", out var z) ? z.GetString() ?? "" : "").Replace('-', ' ')
                    + (m.TryGetProperty("note", out var nt) && nt.GetString() is string ns && ns.Length > 0 ? " - " + ns : ""),
                    m.TryGetProperty("severity", out var sv) ? sv.GetString() ?? "minor" : "minor", m.TryGetProperty("isNew", out var nw) && nw.ValueKind == JsonValueKind.True));
        i.NewDamages = damages.Count(d => d.isNew);
        i.AiSummary = damages.Count == 0 ? "No damage found." : $"{damages.Count} damage(s) recorded" + (i.NewDamages > 0 ? $", {i.NewDamages} NEW since the last inspection: " + string.Join("; ", damages.Where(d => d.isNew).Select(d => $"{d.type} {d.where}")) : ".");
        var prev = await db.VehicleInspections.AsNoTracking().Where(x => x.VehicleId == i.VehicleId && x.Status == "Done" && x.Id != id).OrderByDescending(x => x.Date).FirstOrDefaultAsync(ct);
        var users = prev is null ? new List<string>() : await UsersBetweenAsync(i.VehicleId, i.VehicleKind, prev.Date, i.Date, ct);
        i.UsersBetween = users.Count == 0 ? null : string.Join(", ", users);
        i.Status = "Done"; i.UpdatedUtc = DateTime.UtcNow;
        if (i.NewDamages > 0)
        {
            // v0.16.5: an investigation is opened with the people who had the vehicle since the last inspection
            var sevRank = new Dictionary<string, int> { ["minor"] = 1, ["medium"] = 2, ["major"] = 3 };
            var worst = damages.Where(d => d.isNew).Select(d => d.sev).OrderByDescending(x => sevRank.GetValueOrDefault(x)).FirstOrDefault() ?? "minor";
            var cands = prev is null ? new List<object>() : await CandidatesAsync(i.VehicleId, i.VehicleKind, prev.Date, i.Date, ct);
            db.DamageCases.Add(new DamageCase { InspectionId = i.Id, VehicleId = i.VehicleId, Plate = i.Plate, Date = i.Date, SinceDate = prev?.Date, Severity = worst,
                Description = string.Join("; ", damages.Where(d => d.isNew).Select(d => $"{d.type} – {d.where} ({d.sev})")), CandidatesJson = JsonSerializer.Serialize(cands) });
            var body = $"{i.Plate}: {i.NewDamages} new damage(s) found on {i.Date:dd MMM} - " + string.Join("; ", damages.Where(d => d.isNew).Select(d => $"{d.type} {d.where}")) +
                (users.Count > 0 ? $". Used since the last inspection ({prev!.Date:dd MMM}) by: {string.Join(", ", users)}." : ".");
            foreach (var sid in await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor).Select(e => e.Id).ToListAsync(ct))
                audit.Notify(sid, null, "New vehicle damage found", body, $"care:inspection:{i.Id}");
            audit.Notify(null, UserRole.Admin, "New vehicle damage found", body, $"care:inspection:{i.Id}");
        }
        audit.Log(me.Id, "VehicleInspected", nameof(VehicleInspection), i.Id, $"{i.Plate}: {i.AiSummary}");
        await db.SaveChangesAsync(ct);
        Vehicle3DMaker.Poke();   // v0.16.6: the real 3D model, if this vehicle has none yet
        return Ok(new { i.NewDamages, i.AiSummary, i.UsersBetween });
    }

    [HttpDelete("inspections/{id:guid}")]
    public async Task<IActionResult> DeleteInspection(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var i = await db.VehicleInspections.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        if (i.Status == "Done" && !User.IsAdmin()) return BadRequest(new { message = "A finished inspection can only be removed by an admin." });
        db.InspectionPhotos.RemoveRange(await db.InspectionPhotos.Where(p => p.InspectionId == id).ToListAsync(ct));
        db.VehicleInspections.Remove(i);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>The inspection report (Tarahum logo top right, watermark), as a page or a PDF.</summary>
    /// <summary>v0.17.12: Tarahum AI's summary box (cached until the inspection's photos, marks or findings change).</summary>
    async Task<string?> InspectionReviewHtmlAsync(VehicleInspection i, List<InspectionPhoto> photos, DateOnly? prevDate, string? vehicle, Func<string?, string> E, CancellationToken ct)
    {
        var facts = new StringBuilder();
        facts.AppendLine($"Vehicle: {vehicle ?? i.Plate} ({i.Plate}). Inspection date {i.Date:dd MMM yyyy}. Odometer {i.OdometerKm:N0} km. Last inspection: {(prevDate is DateOnly pd ? pd.ToString("dd MMM yyyy") : "none (first)")}.");
        if (i.UsersBetween is not null) facts.AppendLine($"Used since the last inspection by: {i.UsersBetween}.");
        foreach (var p in photos.OrderBy(p => p.CreatedUtc))
        {
            facts.Append($"{p.Side} photo: ");
            try
            {
                var ds = p.DamagesJson is null ? new List<JsonElement>() : JsonDocument.Parse(p.DamagesJson).RootElement.EnumerateArray().Where(d => !d.TryGetProperty("confirmed", out var c) || c.ValueKind != JsonValueKind.False).ToList();
                facts.AppendLine(ds.Count == 0 ? "no damage." : string.Join("; ", ds.Select(d => $"{d.GetProperty("type").GetString()} at {d.GetProperty("where").GetString()} ({d.GetProperty("severity").GetString()}{(d.TryGetProperty("isNew", out var n) && n.ValueKind == JsonValueKind.True ? ", NEW" : ", earlier")})")));
            }
            catch { facts.AppendLine("not read."); }
            if (!string.IsNullOrWhiteSpace(p.Note)) facts.AppendLine($"  note: {p.Note}");
        }
        if (!string.IsNullOrWhiteSpace(i.MarksJson)) facts.AppendLine("Marked by the inspector on the 3D model: " + i.MarksJson);
        if (!string.IsNullOrWhiteSpace(i.Notes)) facts.AppendLine("Inspector's notes: " + i.Notes);
        if (photos.Count == 0 && string.IsNullOrWhiteSpace(i.MarksJson)) facts.AppendLine("No photos were taken yet.");
        var key = "Insp.Review." + i.Id;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(facts.ToString())))[..16];
        AiService.InspectionReview? rv = null;
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (row?.Value is string cached && cached.StartsWith(hash + "|"))
            try { rv = JsonSerializer.Deserialize<AiService.InspectionReview>(cached[(hash.Length + 1)..]); } catch { }
        if (rv is null)
        {
            try { rv = await ai.InspectionReviewAsync(facts.ToString(), ct); } catch { rv = null; }
            if (rv is null) return null;
            var val = hash + "|" + JsonSerializer.Serialize(rv);
            if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = val }); else row.Value = val;
            await db.SaveChangesAsync(ct);
        }
        var col = rv.Condition switch { "Excellent" or "Good" => "#16A34A", "Fair" => "#D97706", _ => "#DC2626" };
        var h = new StringBuilder();
        h.Append($"<div style=\"margin-top:14px;border:1px solid #C7D2FE;background:#F5F7FF;border-radius:12px;padding:12px 14px;page-break-inside:avoid\">");
        h.Append($"<div style=\"display:flex;justify-content:space-between;align-items:center\"><b style=\"font-size:11pt\">✦ Tarahum AI summary</b><span style=\"background:{col};color:#fff;border-radius:999px;padding:2px 10px;font-weight:700;font-size:9pt\">Condition: {E(rv.Condition)}</span></div>");
        h.Append($"<p style=\"margin:8px 0;line-height:1.5\">{E(rv.Summary)}</p>");
        if (rv.Points.Count > 0) h.Append("<b style=\"font-size:9.5pt\">Findings</b><ul class=\"pts\" style=\"margin-top:4px\">" + string.Concat(rv.Points.Select(x => $"<li>{E(x)}</li>")) + "</ul>");
        if (rv.Actions.Count > 0) h.Append("<b style=\"font-size:9.5pt\">Recommended actions</b><ol style=\"margin:4px 0 0 18px;padding:0\">" + string.Concat(rv.Actions.Select(x => $"<li>{E(x)}</li>")) + "</ol>");
        h.Append("</div>");
        return h.ToString();
    }

    static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s[1..];

    [HttpGet("inspections/{id:guid}/report")]
    public async Task<IActionResult> InspectionReport(Guid id, [FromQuery] string? format, [FromQuery] string? lang, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var i = await db.VehicleInspections.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        var photos = await db.InspectionPhotos.AsNoTracking().Where(p => p.InspectionId == id).ToListAsync(ct);
        var names = await Names(new[] { i.Inspector1Id, i.Inspector2Id }, ct);
        var v = (await VehiclesAsync(ct)).FirstOrDefault(x => x.Id == i.VehicleId);
        string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        async Task<string> Img(string rel, string css)
        {
            var f = files.Under("documents", "inspections", rel);
            if (!System.IO.File.Exists(f)) return "";
            var small = f + ".m.jpg";
            var big = f + ".r2.jpg";   // v0.17.25: 1200 px is sharp on A4 and makes the PDF much quicker and lighter
            var use = rel.EndsWith(".png") ? f : await Thumbnails.MakeAsync(f, big, null, 1200) ? big : f;
            return $"<img style=\"{css}\" src=\"data:{(use.EndsWith(".png") ? "image/png" : "image/jpeg")};base64,{Convert.ToBase64String(await System.IO.File.ReadAllBytesAsync(use, ct))}\">";
        }
        var sb = new StringBuilder();
        sb.Append($"<div class=\"tiles\" style=\"grid-template-columns:repeat(4,1fr)\"><div class=\"tile hi\"><div class=\"tl\">Vehicle No.</div><div class=\"tv\">{E(i.Plate)}</div><div class=\"ts\">{E($"{v?.Make} {v?.Model} {v?.Year}")}</div></div>" +
            $"<div class=\"tile\"><div class=\"tl\">Inspection date</div><div class=\"tv\">{i.Date:dd/MM/yyyy}</div></div><div class=\"tile\"><div class=\"tl\">Next inspection</div><div class=\"tv\">{i.NextDate:dd/MM/yyyy}</div></div>" +
            $"<div class=\"tile\"><div class=\"tl\">Odometer</div><div class=\"tv\">{(i.OdometerKm is double o ? $"{o:N0} km" : "—")}</div></div></div>");
        // v0.17.12 (asked 26 Dec 2026): the vehicle's details and Tarahum AI's summary
        var fv = i.VehicleKind == "fleet" ? await db.FleetVehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == i.VehicleId, ct) : null;
        var car = fv is null ? await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == i.VehicleId, ct) : null;
        string? shapeNote = null, colour = null;
        if (await db.AppSettings.AsNoTracking().Where(x => x.Key == "Veh.Shape." + i.VehicleId).Select(x => x.Value).FirstOrDefaultAsync(ct) is string shj)
            try { using var sd = JsonDocument.Parse(shj); shapeNote = sd.RootElement.TryGetProperty("note", out var nn) ? nn.GetString() : null; colour = sd.RootElement.TryGetProperty("colorHex", out var cc) ? cc.GetString() : null; } catch { }
        var prev = await db.VehicleInspections.AsNoTracking().Where(x => x.VehicleId == i.VehicleId && x.Id != i.Id && x.Status == "Done" && x.Date <= i.Date)
            .OrderByDescending(x => x.Date).Select(x => new { x.Date, x.NewDamages, x.AiSummary }).FirstOrDefaultAsync(ct);
        var rows = new List<(string, string)>
        {
            ("Plate", i.Plate), ("Vehicle", shapeNote ?? $"{v?.Make} {v?.Model} {v?.Year}".Trim()),
            ("Type", fv?.Type ?? car?.Ownership ?? ""), ("Year", (fv?.Year ?? car?.Year)?.ToString() ?? ""),
            ("Fuel", fv?.Fuel.ToString() ?? car?.FuelGrade.ToString() ?? ""), ("Odometer now", fv?.LastOdometerKm is double lk ? $"{lk:N0} km" : car?.LastOdometerKm is double lk2 ? $"{lk2:N0} km" : ""),
            ("Registration until", fv?.RegistrationExpiry?.ToString("dd/MM/yyyy") ?? ""), ("Insurance until", fv?.InsuranceExpiry?.ToString("dd/MM/yyyy") ?? ""),
            ("Last oil change", fv?.OilLastDate is DateOnly od ? $"{od:dd/MM/yyyy}{(fv.OilLastKm is double ok ? $" at {ok:N0} km" : "")}" : ""), ("Next oil change", fv?.OilNextKm is double nk ? $"at {nk:N0} km" : ""),
            ("Next service", fv?.NextServiceDate?.ToString("dd/MM/yyyy") ?? (fv?.NextServiceKm is double sk ? $"at {sk:N0} km" : "")),
            ("Last inspection", prev is null ? "First inspection" : $"{prev.Date:dd/MM/yyyy}{(prev.NewDamages > 0 ? $" ({prev.NewDamages} new damage)" : "")}"),
            ("Used since then by", i.UsersBetween ?? ""),
        };
        sb.Append("<h2 class=\"sec\">Vehicle details</h2><table style=\"width:100%;border-collapse:collapse;font-size:9.5pt\">");
        var shown = rows.Where(r => !string.IsNullOrWhiteSpace(r.Item2)).ToList();
        for (int k = 0; k < shown.Count; k += 2)
        {
            sb.Append("<tr>");
            foreach (var (l, val) in shown.Skip(k).Take(2))
                sb.Append($"<td style=\"padding:5px 8px;color:#64748B;width:18%;border-bottom:1px solid #EEF2F7\">{E(l)}</td><td style=\"padding:5px 8px;font-weight:600;width:32%;border-bottom:1px solid #EEF2F7\">{(l == "Vehicle" && colour is not null ? $"<span style=\"display:inline-block;width:10px;height:10px;border-radius:50%;background:{E(colour)};border:1px solid #CBD5E1;margin-right:6px\"></span>" : "")}{E(val)}</td>");
            sb.Append("</tr>");
        }
        sb.Append("</table>");
        var aiBox = await InspectionReviewHtmlAsync(i, photos, prev?.Date, shapeNote, E, ct);
        if (aiBox is not null) sb.Append(aiBox);
        sb.Append($"<h2 class=\"sec\">Vehicle Inspection &amp; Damage Responsibility Declaration</h2><p class=\"sum\">{E(Declaration)}</p>");
        // v0.16.5: the 3D model with the marks, from four sides
        var viewDir = files.Under("documents", "inspections", i.VehicleId.ToString("N"), id.ToString("N"));
        var views = new[] { "front", "back", "left", "right" }.Select(n => (n, f: Path.Combine(viewDir, $"view-{n}.png"))).Where(x => System.IO.File.Exists(x.f)).ToList();
        if (views.Count > 0)
        {
            // v0.17.12: big pictures, two per row (they were too small to see)
            sb.Append("<h2 class=\"sec\">3D model – damage marks</h2><table style=\"width:100%;border-collapse:separate;border-spacing:8px\">");
            for (int k = 0; k < views.Count; k += 2)
            {
                sb.Append("<tr>");
                foreach (var (n, f) in views.Skip(k).Take(2))
                    sb.Append($"<td style=\"width:50%;text-align:center;vertical-align:top;background:#F8FAFC;border:1px solid #E2E8F0;border-radius:10px;padding:6px\"><img style=\"width:100%\" src=\"data:image/png;base64,{Convert.ToBase64String(await System.IO.File.ReadAllBytesAsync(f, ct))}\"><div class=\"snote\"><b>{char.ToUpper(n[0]) + n[1..]}</b></div></td>");
                sb.Append("</tr>");
            }
            sb.Append("</table>");
        }
        // v0.17.0: every mark, numbered as on the 3D model (Tarahum AI's from the photos first, then the inspector's), with its comment
        var all = new List<(string Type, string Zone, string Sev, bool New, string By, string Note)>();
        static string P(JsonElement e, string n) => e.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "";
        static bool B(JsonElement e, string n) => e.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.True;
        foreach (var p in photos.OrderBy(p => p.CreatedUtc).Where(p => !string.IsNullOrWhiteSpace(p.DamagesJson)))
            try
            {
                foreach (var d in JsonDocument.Parse(p.DamagesJson!).RootElement.EnumerateArray())
                    if (!(d.TryGetProperty("confirmed", out var cf) && cf.ValueKind == JsonValueKind.False))
                        all.Add((P(d, "type"), P(d, "zone") is { Length: > 0 } z ? z : "other", P(d, "severity"), B(d, "isNew"), "Tarahum AI (" + (p.Side == "Cabin" ? "cabin" : p.Side.ToLower()) + " photo)", P(d, "where")));
            }
            catch { }
        if (!string.IsNullOrWhiteSpace(i.MarksJson))
            try { foreach (var m in JsonDocument.Parse(i.MarksJson).RootElement.EnumerateArray()) all.Add((P(m, "type"), P(m, "zone"), P(m, "severity"), B(m, "isNew"), "Inspector", P(m, "note"))); } catch { }
        if (all.Count > 0)
        {
            sb.Append("<h2 class=\"sec\">Damage found – numbers match the 3D model</h2><table class=\"grid\" style=\"width:100%;border-collapse:collapse;font-size:9pt\"><tr style=\"background:#F1F5F9\"><th style=\"padding:5px;text-align:left\">No.</th><th style=\"text-align:left\">Damage</th><th style=\"text-align:left\">Body part</th><th style=\"text-align:left\">Size</th><th style=\"text-align:left\">New</th><th style=\"text-align:left\">Found by</th><th style=\"text-align:left\">Comment</th></tr>");
            foreach (var (m, k) in all.Select((m, k) => (m, k)))
            {
                var col = m.Sev == "major" ? "#DC2626" : m.Sev == "medium" ? "#EA580C" : "#F59E0B";
                sb.Append($"<tr style=\"border-top:1px solid #E2E8F0\"><td style=\"padding:5px\"><span style=\"display:inline-block;width:20px;height:20px;line-height:20px;border-radius:50%;background:{col};color:#fff;text-align:center;font-weight:700\">{k + 1}</span></td><td><b>{E(Cap(m.Type))}</b></td><td>{E(Cap(m.Zone.Replace('-', ' ')))}</td><td>{E(m.Sev)}</td><td>{(m.New ? "<b style=\"color:#DC2626\">NEW</b>" : "earlier")}</td><td>{E(m.By)}</td><td>{E(m.Note)}</td></tr>");
            }
            sb.Append("</table>");
        }
        else sb.Append("<div class=\"check\">No damage found.</div>");
        if (aiBox is null && !string.IsNullOrWhiteSpace(i.AiSummary)) sb.Append($"<div class=\"check\">{E(i.AiSummary)}{(i.UsersBetween is null ? "" : $" Used since the last inspection by: {E(i.UsersBetween)}.")}</div>");
        // v0.17.25 (asked 28 Dec 2026): two photos side by side, so the report is a few pages instead of one page per photo
        var cells = new List<string>();
        foreach (var side in Sides.Concat(photos.Select(p => p.Side)).Distinct())
            foreach (var p in photos.Where(p => p.Side == side))
            {
                var c = new StringBuilder();
                c.Append($"<b style=\"font-size:10pt\">{E(side == "AC" ? "AC" : side == "Cabin" ? "Inside the cabin" : side + " side")}</b>");
                c.Append($"<div style=\"text-align:center;margin-top:4px\">{await Img(p.PhotoPath, "width:100%;max-height:7.2cm;object-fit:contain;border-radius:8px")}</div>");
                var list = p.DamagesJson is null ? new List<JsonElement>() : JsonDocument.Parse(p.DamagesJson).RootElement.EnumerateArray().Where(d => !d.TryGetProperty("confirmed", out var cf) || cf.ValueKind != JsonValueKind.False).ToList();
                c.Append(list.Count == 0 ? "<p style=\"margin:4px 0\">No damage.</p>" : "<ul class=\"pts\">" + string.Concat(list.Select(d => $"<li><b>{E(d.GetProperty("type").GetString())}</b> – {E(d.GetProperty("where").GetString())} ({E(d.GetProperty("severity").GetString())}){(d.TryGetProperty("isNew", out var n) && n.ValueKind == JsonValueKind.True ? " <b style=\"color:#dc2626\">NEW</b>" : "")}</li>")) + "</ul>");
                if (!string.IsNullOrWhiteSpace(p.Note)) c.Append($"<p class=\"snote\">{E(p.Note)}</p>");
                cells.Add(c.ToString());
            }
        if (cells.Count > 0)
        {
            sb.Append("<h2 class=\"sec\">Photos</h2><table style=\"width:100%;border-collapse:separate;border-spacing:8px\">");
            for (int k = 0; k < cells.Count; k += 2)
                sb.Append("<tr style=\"page-break-inside:avoid\">" + string.Concat(cells.Skip(k).Take(2).Select(x => $"<td style=\"width:50%;vertical-align:top;border:1px solid #E2E8F0;border-radius:10px;padding:8px\">{x}</td>")) + (k + 1 >= cells.Count ? "<td style=\"width:50%\"></td>" : "") + "</tr>");
            sb.Append("</table>");
        }
        if (!string.IsNullOrWhiteSpace(i.Notes)) sb.Append($"<h2 class=\"sec\">Notes</h2><p>{E(i.Notes)}</p>");
        sb.Append("<table style=\"width:100%;margin-top:18px;page-break-inside:avoid\"><tr>");
        foreach (var (who, idv, sign, at) in new[] { ("1st Inspected By", i.Inspector1Id, i.Inspector1Sign, i.Inspector1SignedUtc), ("2nd Inspected By", i.Inspector2Id, i.Inspector2Sign, i.Inspector2SignedUtc) })
            sb.Append($"<td style=\"width:50%;vertical-align:top\"><b>{who}:</b> {E(idv is Guid g ? names.GetValueOrDefault(g) : "")}<br>Signature:<br>{(sign is null ? "" : await Img(sign, "height:70px"))}<br><span class=\"snote\">{(at is DateTime t ? t.AddHours(4).ToString("dd MMM yyyy HH:mm") : "")}</span></td>");
        sb.Append("</tr></table>");
        var html = FleetReportService.Shell2(env.WebRootPath ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"), false, $"VEHICLE INSPECTION REPORT ({i.Date.Year}){(i.Status == "Done" ? "" : " – DRAFT, NOT FINISHED")}",
            $"{i.Plate} · {i.Date:dd MMM yyyy}", sb.ToString() + "<style>.pts{margin:4px 0;padding-left:18px}.snote{color:#64748B;font-size:8.5pt}</style>");
        var name = DocRender.SafeName($"Vehicle inspection {i.Plate} {i.Date:yyyy-MM-dd}");
        if (format != "pdf") return Content(html, "text/html; charset=utf-8");
        // v0.17.25: the finished PDF is kept; opening it again is instant until something in the inspection changes
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(html)))[..16];
        var cache = files.Under("documents", "inspections", "pdf-cache", $"{i.Id}-{hash}.pdf");
        if (System.IO.File.Exists(cache)) return File(await System.IO.File.ReadAllBytesAsync(cache, ct), "application/pdf", name + ".pdf");
        var pdf = await PdfPrinter.HtmlToPdfAsync(html, null, ct);
        if (pdf is null) return Content(html, "text/html; charset=utf-8");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            foreach (var old in Directory.GetFiles(Path.GetDirectoryName(cache)!, $"{i.Id}-*.pdf")) System.IO.File.Delete(old);
            await System.IO.File.WriteAllBytesAsync(cache, pdf, ct);
        }
        catch { }
        return File(pdf, "application/pdf", name + ".pdf");
    }

    // ------------------------------------------------------------------ v0.16.5: the 3D model, marks, views and investigations
    [HttpGet("vehicles/{id:guid}/shape")]
    public async Task<IActionResult> Shape(Guid id, [FromQuery] bool refresh, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var key = "Veh.Shape." + id;
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == key, ct);
        if (row is not null && !refresh) return Content(row.Value, "application/json");
        var v = (await VehiclesAsync(ct)).FirstOrDefault(x => x.Id == id);
        if (v is null) return NotFound();
        string type = v.Kind == "fleet" ? (await db.FleetVehicles.AsNoTracking().Where(x => x.Id == id).Select(x => x.Type).FirstOrDefaultAsync(ct)) ?? "Pickup" : "Car";
        // a side photo from the last inspection gives the real colour
        byte[]? photo = null;
        var lastSide = await db.InspectionPhotos.AsNoTracking().Where(p => (p.Side == "Left" || p.Side == "Right") && db.VehicleInspections.Any(x => x.Id == p.InspectionId && x.VehicleId == id))
            .OrderByDescending(p => p.CreatedUtc).FirstOrDefaultAsync(ct);
        if (lastSide is not null && System.IO.File.Exists(files.Under("documents", "inspections", lastSide.PhotoPath)))
        {
            var f = files.Under("documents", "inspections", lastSide.PhotoPath);
            var small = f + ".m.jpg";
            photo = await System.IO.File.ReadAllBytesAsync(await Thumbnails.MakeAsync(f, small, null, 800) ? small : f, ct);
        }
        var shape = await ai.VehicleShapeAsync($"{v.Make} {v.Model} {v.Year} ({type}, plate {v.Plate}, name {v.Name})", photo, ct)
            ?? new AiService.VehicleShape(type.Contains("Van", StringComparison.OrdinalIgnoreCase) ? "van" : type.Contains("Truck", StringComparison.OrdinalIgnoreCase) ? "truck" : type == "Car" ? "sedan" : "pickup",
                type == "Pickup" ? "double" : "none", type == "Car" ? 4.6 : 5.3, type == "Car" ? 1.78 : 1.8, type == "Car" ? 1.48 : 1.8, type == "Car" ? 2.7 : 3.0, "#FFFFFF", "standard size");
        var json = JsonSerializer.Serialize(shape, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if (row is null) db.AppSettings.Add(new AppSetting { Key = key, Value = json }); else row.Value = json;
        await db.SaveChangesAsync(ct);
        return Content(json, "application/json");
    }

    // v0.16.6: the real 3D model (Tripo3D, from the vehicle's own photos)
    [HttpGet("vehicles/{id:guid}/model3d/state")]
    public async Task<IActionResult> Model3DStateGet(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var hasKey = !string.IsNullOrWhiteSpace((await ai.GetSettingsAsync(ct)).Tripo3dApiKey);
        var st = await Vehicle3D.GetAsync(db, id, ct);
        var ready = st?.State == "ready" && System.IO.File.Exists(Vehicle3D.FilePath(files, id));
        var photos = ready ? null : await Vehicle3D.PhotosAsync(db, files, id, null, ct);
        return Ok(new { hasKey, state = ready ? "ready" : st?.State == "ready" ? "none" : st?.State ?? "none", st?.Message, st?.Progress, made = st?.Utc, office = IsOffice(me), canRemake = me.IsSuperUser || User.IsInRole(nameof(UserRole.Developer)),
            canMake = photos is not null, url = ready ? $"/api/care/vehicles/{id}/model3d?v={st!.Utc?.Ticks}" : null });
    }

    [HttpGet("vehicles/{id:guid}/model3d")]
    public async Task<IActionResult> Model3DFile(Guid id, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var f = Vehicle3D.FilePath(files, id);
        if (!System.IO.File.Exists(f)) return NotFound();
        Response.Headers.CacheControl = "private, max-age=604800";
        return PhysicalFile(f, "model/gltf-binary");
    }

    public record Remake(Guid? InspectionId);
    [HttpPost("vehicles/{id:guid}/model3d/remake")]
    public async Task<IActionResult> Model3DRemake(Guid id, Remake r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!(me.IsSuperUser || User.IsInRole(nameof(UserRole.Developer)))) return BadRequest(new { message = "Only a super user can make or remake a vehicle's 3D model." });   // agreed 25 Dec 2026
        if (string.IsNullOrWhiteSpace((await ai.GetSettingsAsync(ct)).Tripo3dApiKey)) return BadRequest(new { message = "Add the Tripo3D key first: Settings > AI services." });
        var st = await Vehicle3D.GetAsync(db, id, ct);
        if (st?.State == "making") return BadRequest(new { message = "The 3D model is already being made." });
        if (await Vehicle3D.PhotosAsync(db, files, id, r.InspectionId, ct) is null) return BadRequest(new { message = "Take the front photo and at least one more side (left, back or right) first." });
        await Vehicle3D.SetAsync(db, id, new Model3DState("queued", null, r.InspectionId, "Waiting to start"), ct);
        audit.Log(me.Id, "Vehicle3DRemake", "Vehicle", id, "3D model to be made again");
        await db.SaveChangesAsync(ct);
        Vehicle3DMaker.Poke();
        return Ok(new { ok = true });
    }

    public record Marks(string MarksJson);
    [HttpPut("inspections/{id:guid}/marks")]
    public async Task<IActionResult> SaveMarks(Guid id, Marks r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var i = await db.VehicleInspections.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        if (i.Status == "Done") return BadRequest(new { message = "This inspection is finished." });
        try { JsonDocument.Parse(r.MarksJson); } catch { return BadRequest(new { message = "Marks not valid." }); }
        i.MarksJson = r.MarksJson; i.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    public record View(string Name, string Png);
    /// <summary>Pictures of the 3D model with the marks (front, back, left, right), for the report.</summary>
    [HttpPost("inspections/{id:guid}/views")]
    [RequestSizeLimit(30_000_000)]
    public async Task<IActionResult> SaveViews(Guid id, List<View> views, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var i = await db.VehicleInspections.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return NotFound();
        foreach (var v in views.Where(v => v.Name is "front" or "back" or "left" or "right" or "top"))
        {
            var b64 = v.Png.Contains(',') ? v.Png[(v.Png.IndexOf(',') + 1)..] : v.Png;
            byte[] png; try { png = Convert.FromBase64String(b64); } catch { continue; }
            var full = files.Under("documents", "inspections", i.VehicleId.ToString("N"), id.ToString("N"), $"view-{v.Name}.png");
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await System.IO.File.WriteAllBytesAsync(full, png, ct);
        }
        return NoContent();
    }

    [HttpGet("cases")]
    public async Task<IActionResult> Cases([FromQuery] bool all, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var q = db.DamageCases.AsNoTracking().AsQueryable();
        if (!all) q = q.Where(c => c.Status != "Confirmed");
        var list = await q.OrderByDescending(c => c.Date).Take(200).ToListAsync(ct);
        var names = await Names(list.SelectMany(c => new[] { c.DecidedById, c.ConfirmedById }), ct);
        return Ok(new
        {
            canConfirm = IsOffice(me),
            cases = list.Select(c => new
            {
                c.Id, c.InspectionId, c.VehicleId, c.Plate, date = c.Date.ToString("yyyy-MM-dd"), since = c.SinceDate?.ToString("yyyy-MM-dd"), c.Description, c.Severity, c.Status,
                candidates = c.CandidatesJson is null ? (JsonElement?)null : JsonDocument.Parse(c.CandidatesJson).RootElement,
                decisions = c.DecisionsJson is null ? (JsonElement?)null : JsonDocument.Parse(c.DecisionsJson).RootElement,
                decidedBy = c.DecidedById is Guid a ? names.GetValueOrDefault(a) : null, confirmedBy = c.ConfirmedById is Guid b ? names.GetValueOrDefault(b) : null, c.ConfirmNote,
            }),
        });
    }

    public record Decision(Guid EmployeeId, string Outcome, string? Note);
    public record Decide(List<Decision> Decisions);
    /// <summary>The inspector's decision after investigating: responsible / not / can't tell, for each person.</summary>
    [HttpPut("cases/{id:guid}")]
    public async Task<IActionResult> DecideCase(Guid id, Decide r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var c = await db.DamageCases.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (c.Status == "Confirmed") return BadRequest(new { message = "This case is already confirmed." });
        var names = await Names(r.Decisions.Select(d => (Guid?)d.EmployeeId), ct);
        c.DecisionsJson = JsonSerializer.Serialize(r.Decisions.Where(d => d.Outcome is "responsible" or "not" or "unknown")
            .Select(d => new { employeeId = d.EmployeeId, name = names.GetValueOrDefault(d.EmployeeId), outcome = d.Outcome, note = d.Note?.Trim() }));
        c.DecidedById = me.Id; c.DecidedUtc = DateTime.UtcNow; c.Status = "Proposed"; c.UpdatedUtc = DateTime.UtcNow;
        var resp = r.Decisions.Where(d => d.Outcome == "responsible").Select(d => names.GetValueOrDefault(d.EmployeeId)).ToList();
        foreach (var sid in await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor && e.Id != me.Id).Select(e => e.Id).ToListAsync(ct))
            audit.Notify(sid, null, "Vehicle damage: please confirm", $"{c.Plate}: {me.FullName} found {(resp.Count == 0 ? "nobody responsible" : string.Join(", ", resp) + " responsible")} for {c.Description}.", $"care:case:{c.Id}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    public record ConfirmCase(bool Agree, string? Note);
    /// <summary>A supervisor or admin confirms the decision (or sends it back to the inspector).</summary>
    [HttpPost("cases/{id:guid}/confirm")]
    public async Task<IActionResult> ConfirmCaseDecision(Guid id, ConfirmCase r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!IsOffice(me)) return Forbid();
        var c = await db.DamageCases.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        if (c.Status != "Proposed") return BadRequest(new { message = "The inspector has not decided yet." });
        if (c.DecidedById == me.Id && !User.IsAdmin()) return BadRequest(new { message = "Another supervisor or an admin has to confirm your own decision." });
        if (!r.Agree) { c.Status = "Open"; c.ConfirmNote = r.Note?.Trim(); if (c.DecidedById is Guid d) audit.Notify(d, null, "Vehicle damage: sent back", $"{c.Plate}: {me.FullName} sent the decision back. {r.Note}", $"care:case:{c.Id}"); }
        else
        {
            c.Status = "Confirmed"; c.ConfirmedById = me.Id; c.ConfirmedUtc = DateTime.UtcNow; c.ConfirmNote = r.Note?.Trim();
            foreach (var d in JsonDocument.Parse(c.DecisionsJson ?? "[]").RootElement.EnumerateArray().Where(d => d.GetProperty("outcome").GetString() == "responsible"))
                audit.Notify(d.GetProperty("employeeId").GetGuid(), null, "Vehicle damage recorded", $"{c.Plate}: you were found responsible for {c.Description}. Please take care of the vehicle; this counts in your Vehicle care score.", "performance");
        }
        c.UpdatedUtc = DateTime.UtcNow;
        audit.Log(me.Id, r.Agree ? "DamageCaseConfirmed" : "DamageCaseReturned", nameof(DamageCase), c.Id, c.Plate);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>v0.16.5: the Vehicle care part of a score: 100, minus each confirmed damage the person was responsible for in
    /// the period (minor 15, medium 30, major 50). A clean period is 100 again.</summary>
    internal static async Task<Dictionary<Guid, (int Cases, double Points, List<string> Lines)>> CareAsync(AppDbContext db, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var cases = await db.DamageCases.AsNoTracking().Where(c => c.Status == "Confirmed" && c.Date >= from && c.Date <= to).ToListAsync(ct);
        var res = new Dictionary<Guid, (int, double, List<string>)>();
        foreach (var c in cases)
            foreach (var d in JsonDocument.Parse(c.DecisionsJson ?? "[]").RootElement.EnumerateArray().Where(d => d.GetProperty("outcome").GetString() == "responsible"))
            {
                var id = d.GetProperty("employeeId").GetGuid();
                var (n, pts, lines) = res.TryGetValue(id, out var x) ? x : (0, 100.0, new List<string>());
                pts -= c.Severity switch { "major" => 50, "medium" => 30, _ => 15 };
                lines.Add($"{c.Date:dd MMM}: {c.Plate} – {c.Description}");
                res[id] = (n + 1, Math.Max(0, pts), lines);
            }
        return res;
    }

    // ------------------------------------------------------------------ the weekly preventive-maintenance checklist
    public record CheckItem(string Key, bool Ok, string? Note);
    public record NewCheck(Guid VehicleId, string? Date, Guid? DriverId, List<CheckItem> Items, string? CorrectiveAction);

    [HttpGet("checks/form")]
    public async Task<IActionResult> CheckForm(CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var drivers = await db.Employees.AsNoTracking().Where(e => e.IsActive && (e.FleetRole == FleetRole.Driver || db.Vehicles.Any(v => v.EmployeeId == e.Id && v.Ownership != "Personal")))
            .OrderBy(e => e.FullName).Select(e => new { e.Id, e.FullName }).ToListAsync(ct);
        return Ok(new { items = CheckItems.Select(x => new { key = x.Key, label = x.Label, labelAr = x.LabelAr }), drivers });
    }

    [HttpPost("checks")]
    public async Task<IActionResult> SaveCheck(NewCheck r, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var v = (await VehiclesAsync(ct)).FirstOrDefault(x => x.Id == r.VehicleId);
        if (v is null) return NotFound();
        var date = D(r.Date) ?? Today();
        var items = CheckItems.Select(ci =>
        {
            var got = r.Items.FirstOrDefault(x => x.Key == ci.Key);
            return new Dictionary<string, object?> { ["key"] = ci.Key, ["label"] = ci.Label, ["ok"] = got?.Ok ?? false, ["note"] = got?.Note?.Trim(), ["photo"] = null, ["fixedUtc"] = null, ["fixedBy"] = null };
        }).ToList();
        var open = items.Count(x => x["ok"] is false);
        if (open > 0 && string.IsNullOrWhiteSpace(r.CorrectiveAction)) return BadRequest(new { message = "Write the corrective action for the items that are not OK." });
        var c = new VehicleCheck { VehicleId = v.Id, VehicleKind = v.Kind, Plate = v.Plate, Date = date, NextDate = date.AddDays(7), DriverId = r.DriverId, InspectorId = me.Id,
            ItemsJson = JsonSerializer.Serialize(items), CorrectiveAction = r.CorrectiveAction?.Trim(), OpenIssues = open };
        db.VehicleChecks.Add(c);
        if (open > 0)
        {
            var body = $"{v.Plate}: {string.Join(", ", items.Where(x => x["ok"] is false).Select(x => x["label"]))} not OK on {date:dd MMM}. Action: {c.CorrectiveAction}";
            foreach (var sid in await db.Employees.AsNoTracking().Where(e => e.IsActive && e.FleetRole == FleetRole.Supervisor && e.Id != me.Id).Select(e => e.Id).ToListAsync(ct))
                audit.Notify(sid, null, "Vehicle checklist: items to fix", body, $"care:check:{c.Id}");
        }
        audit.Log(me.Id, "VehicleChecked", nameof(VehicleCheck), c.Id, $"{v.Plate}: {open} not OK");
        await db.SaveChangesAsync(ct);
        return Ok(new { c.Id, open });
    }

    [HttpPost("checks/{id:guid}/fix/{key}")]
    public async Task<IActionResult> FixItem(Guid id, string key, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var c = await db.VehicleChecks.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        var items = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(c.ItemsJson) ?? new();
        var list = items.Select(x => x.ToDictionary(k => k.Key, k => (object?)k.Value)).ToList();
        var it = list.FirstOrDefault(x => x["key"]?.ToString() == key);
        if (it is null) return NotFound();
        it["fixedUtc"] = DateTime.UtcNow; it["fixedBy"] = me.FullName;
        c.ItemsJson = JsonSerializer.Serialize(list);
        c.OpenIssues = list.Count(x => x["ok"] is JsonElement ok && ok.ValueKind == JsonValueKind.False && (x["fixedUtc"] is null || x["fixedUtc"] is JsonElement f && f.ValueKind == JsonValueKind.Null));
        await db.SaveChangesAsync(ct);
        return Ok(new { c.OpenIssues });
    }

    [HttpPost("checks/{id:guid}/photo/{key}")]
    [RequestSizeLimit(30_000_000)]
    public async Task<IActionResult> CheckPhoto(Guid id, string key, IFormFile file, CancellationToken ct)
    {
        var me = await MeAsync(ct);
        if (!CanCare(me)) return Forbid();
        var c = await db.VehicleChecks.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        var rel = Path.Combine(c.VehicleId.ToString("N"), "checks", $"{id:N}-{Regex.Replace(key, "[^a-z]", "")}.jpg");
        var full = files.Under("documents", "inspections", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await using (var f = System.IO.File.Create(full)) await file.CopyToAsync(f, ct);
        var list = (JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(c.ItemsJson) ?? new()).Select(x => x.ToDictionary(k => k.Key, k => (object?)k.Value)).ToList();
        if (list.FirstOrDefault(x => x["key"]?.ToString() == key) is { } it) it["photo"] = rel;
        c.ItemsJson = JsonSerializer.Serialize(list);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Everything overdue or open, for the Vehicle care page and the weekly reminder.</summary>
    internal static async Task<List<string>> DueAsync(AppDbContext db, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
        var fleet = await db.FleetVehicles.AsNoTracking().Where(v => v.IsActive).Select(v => new { v.Id, Plate = v.PlateNo }).ToListAsync(ct);
        var cars = await db.Vehicles.AsNoTracking().Where(v => v.IsActive && (v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool")).Select(v => new { v.Id, Plate = v.PlateNumber }).ToListAsync(ct);
        var all = fleet.Concat(cars).ToList();
        var ids = all.Select(v => v.Id).ToList();
        var lastI = await db.VehicleInspections.AsNoTracking().Where(i => ids.Contains(i.VehicleId) && i.Status == "Done").GroupBy(i => i.VehicleId).Select(g => new { g.Key, Next = g.Max(i => i.NextDate) }).ToListAsync(ct);
        var lastC = await db.VehicleChecks.AsNoTracking().Where(c => ids.Contains(c.VehicleId)).GroupBy(c => c.VehicleId).Select(g => new { g.Key, Next = g.Max(c => c.NextDate) }).ToListAsync(ct);
        var due = new List<string>();
        foreach (var v in all)
        {
            var ni = lastI.FirstOrDefault(x => x.Key == v.Id)?.Next; var nc = lastC.FirstOrDefault(x => x.Key == v.Id)?.Next;
            if (ni is null || ni <= today) due.Add($"{v.Plate}: inspection");
            if (nc is null || nc <= today) due.Add($"{v.Plate}: checklist");
        }
        return due;
    }
}

/// <summary>v0.16.1: every Sunday morning the supervisors and inspectors are told which vehicles are due for the weekly
/// inspection and checklist.</summary>
public class VehicleCareReminder(IServiceScopeFactory scopes, ILogger<VehicleCareReminder> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await Task.Delay(TimeSpan.FromMinutes(5), stop);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.UtcNow.AddHours(4);
                if (now.DayOfWeek == DayOfWeek.Sunday && now.Hour >= 8)
                {
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var key = "Care.Reminder." + now.ToString("yyyy-MM-dd");
                    if (!await db.AppSettings.AnyAsync(x => x.Key == key, stop))
                    {
                        var due = await VehicleCareController.DueAsync(db, stop);
                        if (due.Count > 0)
                        {
                            var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
                            // v0.17.15: supervisors now get these on their To-do list; this Sunday summary is for the other inspectors
                            foreach (var id in await db.Employees.AsNoTracking().Where(e => e.IsActive && e.IsVehicleInspector && e.FleetRole != FleetRole.Supervisor).Select(e => e.Id).ToListAsync(stop))
                                audit.Notify(id, null, "Weekly vehicle inspections due", string.Join("; ", due.Take(30)) + (due.Count > 30 ? $" and {due.Count - 30} more" : ""), "care:due");
                        }
                        db.AppSettings.Add(new AppSetting { Key = key, Value = due.Count.ToString() });
                        await db.SaveChangesAsync(stop);
                    }
                }
            }
            catch (Exception ex) when (!stop.IsCancellationRequested) { log.LogWarning(ex, "Vehicle care reminder"); }
            await Task.Delay(TimeSpan.FromHours(1), stop);
        }
    }
}
