// Official vs personal use per month (v0.9.7 rules). Staff see their own, managers their team, office everyone.
// (c) 2026 Faraz Moula. All rights reserved.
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
[Route("api/usage")]
public class UsageController(AppDbContext db, AccessService access, PriceService prices) : ControllerBase
{
    /// <summary>month = yyyy-MM (Dubai time). employeeId optional (default: everyone you may see; staff: yourself).</summary>
    [HttpGet("monthly")]
    public async Task<IActionResult> Monthly([FromQuery] string? month, [FromQuery] Guid? employeeId, CancellationToken ct)
    {
        var local = DateTime.UtcNow.AddHours(4);
        var (y, m) = (local.Year, local.Month);
        if (month is { Length: 7 } && int.TryParse(month[..4], out var yy) && int.TryParse(month[5..], out var mm) && mm is >= 1 and <= 12) (y, m) = (yy, mm);
        var fromUtc = new DateTime(y, m, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-4);
        var toUtc = fromUtc.AddMonths(1);

        var visible = access.VisibleEmployeeIds(User);
        var empQ = db.Employees.AsNoTracking().Where(e => visible.Contains(e.Id));
        if (employeeId is Guid one) empQ = empQ.Where(e => e.Id == one);
        var emps = await empQ.Select(e => new { e.Id, e.FullName, e.EmployeeNo }).ToListAsync(ct);
        var ids = emps.Select(e => e.Id).ToList();

        var vehicles = await db.Vehicles.AsNoTracking().Where(v => ids.Contains(v.EmployeeId)).ToListAsync(ct);
        var vIds = vehicles.Select(v => v.Id).ToList();
        var trips = await db.Trips.AsNoTracking()
            .Where(t => vIds.Contains(t.VehicleId) && t.Status != TripStatus.Cancelled && t.Status != TripStatus.PendingApproval
                        && t.StartUtc >= fromUtc.AddDays(-45) && t.StartUtc < toUtc)
            .Select(t => new { t.Id, t.VehicleId, t.EmployeeId, t.StartUtc, t.StartOdometerKm, t.EndOdometerKm, t.DistanceSource, t.IsPersonal,
                t.FinalDistanceKm, t.OfficialKm, t.PersonalKm, t.OfficialLitres, t.PersonalLitres, t.OfficialCostAed, t.PersonalCostAed,
                t.EstimatedLitres, t.EstimatedCostAed })
            .ToListAsync(ct);
        var bills = await db.FuelReceipts.AsNoTracking()
            .Where(r => ids.Contains(r.EmployeeId) && r.Status != ReceiptStatus.Rejected && r.ReceiptUtc >= fromUtc && r.ReceiptUtc < toUtc)
            .Select(r => new { r.EmployeeId, r.Litres, r.TotalAed, r.IsPersonal }).ToListAsync(ct);

        var rows = new List<object>();
        foreach (var e in emps)
        {
            var myCars = vehicles.Where(v => v.EmployeeId == e.Id).ToList();
            double offKm = 0, offL = 0, perKm = 0, perL = 0, gapKm = 0, gapL = 0; decimal offAed = 0, perAed = 0, gapAed = 0; int count = 0;
            foreach (var v in myCars)
            {
                var vt = trips.Where(t => t.VehicleId == v.Id).OrderBy(t => t.StartUtc).ToList();
                foreach (var t in vt.Where(t => t.StartUtc >= fromUtc))
                {
                    count++;
                    var km = t.FinalDistanceKm ?? 0;
                    var ok = t.OfficialKm ?? (t.IsPersonal ? 0 : km);
                    var pk = t.PersonalKm ?? (t.IsPersonal ? km : 0);
                    offKm += ok; perKm += pk;
                    offL += t.OfficialLitres ?? (t.IsPersonal ? 0 : t.EstimatedLitres ?? 0);
                    perL += t.PersonalLitres ?? (t.IsPersonal ? t.EstimatedLitres ?? 0 : 0);
                    offAed += t.OfficialCostAed ?? (t.IsPersonal ? 0 : t.EstimatedCostAed ?? 0);
                    perAed += t.PersonalCostAed ?? (t.IsPersonal ? t.EstimatedCostAed ?? 0 : 0);
                }
                // km the car was driven with no trip running: the gap between one trip's end reading and the next one's start
                var trusted = vt.Where(t => t.DistanceSource == DistanceSource.Odometer && t.StartOdometerKm != null && t.EndOdometerKm != null).ToList();
                var l100 = FuelCalculator.EffectiveLPer100Km(v);
                for (int i = 1; i < trusted.Count; i++)
                {
                    if (trusted[i].StartUtc < fromUtc) continue;
                    var gap = trusted[i].StartOdometerKm!.Value - trusted[i - 1].EndOdometerKm!.Value;
                    if (gap > 5000) continue;
                    // v0.12 fix: trips in between that were measured by GPS or typed by hand are already counted above,
                    // so their km are not "driven with no trip running" (they were counted twice before)
                    var prevStart = trusted[i - 1].StartUtc; var nextStart = trusted[i].StartUtc;
                    gap -= vt.Where(t => t.StartUtc > prevStart && t.StartUtc < nextStart && t.DistanceSource != DistanceSource.Odometer)
                             .Sum(t => t.FinalDistanceKm ?? 0);
                    if (gap <= 0.5) continue;
                    gapKm += gap;
                    var litres = gap * l100 / 100;
                    gapL += litres;
                    var price = await prices.GetAsync(trusted[i].StartUtc, v.FuelGrade) ?? 0;
                    gapAed += Math.Round((decimal)litres * price, 2);
                }
            }
            var car = myCars.FirstOrDefault();
            var b = bills.Where(x => x.EmployeeId == e.Id && !x.IsPersonal).ToList();
            var own = bills.Where(x => x.EmployeeId == e.Id && x.IsPersonal).ToList();
            if (count == 0 && b.Count == 0 && gapKm == 0 && employeeId is null) continue;
            rows.Add(new
            {
                EmployeeId = e.Id, Employee = e.FullName, e.EmployeeNo, Plate = car?.PlateNumber, Trips = count,
                OfficialKm = Math.Round(offKm, 1), OfficialLitres = Math.Round(offL, 1), OfficialAed = offAed,
                PersonalTripKm = Math.Round(perKm, 1), PersonalTripLitres = Math.Round(perL, 1), PersonalTripAed = perAed,
                UnloggedKm = Math.Round(gapKm, 1), UnloggedLitres = Math.Round(gapL, 1), UnloggedAed = gapAed,
                PersonalKm = Math.Round(perKm + gapKm, 1), PersonalLitres = Math.Round(perL + gapL, 1), PersonalAed = perAed + gapAed,
                BillsLitres = Math.Round(b.Sum(x => x.Litres), 1), BillsAed = b.Sum(x => x.TotalAed), Bills = b.Count,
                PersonalBillsLitres = Math.Round(own.Sum(x => x.Litres), 1), PersonalBillsAed = own.Sum(x => x.TotalAed),
                LPer100Km = car is null ? (double?)null : FuelCalculator.EffectiveLPer100Km(car),
                FigureSource = car is null ? null : car.MeasuredLPer100Km != null ? "measured" : car.LearnedLPer100Km != null ? "full tank" : "provisional",
                MeasuredKm = car?.MeasuredKm, MeasuredLitres = car?.MeasuredLitres,
            });
        }
        return Ok(new { month = $"{y:0000}-{m:00}", rows });
    }
}
