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
    /// <summary>One employee's figures for one month.</summary>
    private record Month(Guid EmployeeId, int Trips, double OffKm, double OffL, decimal OffAed, double PerKm, double PerL, decimal PerAed,
        double GapKm, double GapL, decimal GapAed, double BillsL, decimal BillsAed, int Bills, double OwnL, decimal OwnAed)
    {
        public double PersonalL => PerL + GapL;
        public decimal PersonalAed => PerAed + GapAed;
    }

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
        var vehicles = await db.Vehicles.AsNoTracking().Where(v => v.EmployeeId != null && ids.Contains(v.EmployeeId.Value)).ToListAsync(ct);
        var months = await ComputeAsync(ids, vehicles, fromUtc, toUtc, ct);

        // v0.13.6 (agreed 20 Dec 2026): fuel paid from the employee's own pocket covers their personal use. What is left over
        // is their fuel credit, carried to the next months and used for their next personal driving. Counted from the month of
        // their first own-pocket bill (12 months at most), so it only runs for staff who pay for fuel themselves.
        var firstOwn = await db.FuelReceipts.AsNoTracking()
            .Where(r => ids.Contains(r.EmployeeId) && r.IsPersonal && r.Status != ReceiptStatus.Rejected && r.ReceiptUtc < toUtc)
            .GroupBy(r => r.EmployeeId).Select(g => new { g.Key, First = g.Min(r => r.ReceiptUtc) }).ToDictionaryAsync(x => x.Key, x => x.First, ct);
        var carried = new Dictionary<Guid, (double L, decimal Aed)>();
        foreach (var (emp, first) in firstOwn)
        {
            var f = first.AddHours(4);
            var from = new DateTime(f.Year, f.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-4);
            if (from < fromUtc.AddMonths(-12)) from = fromUtc.AddMonths(-12);
            double l = 0; decimal a = 0;
            for (var mf = from; mf < fromUtc; mf = mf.AddMonths(1))
            {
                var pm = (await ComputeAsync(new List<Guid> { emp }, vehicles.Where(v => v.EmployeeId == emp).ToList(), mf, mf.AddMonths(1), ct)).GetValueOrDefault(emp);
                if (pm is null) continue;
                l += pm.OwnL - pm.PersonalL; a += pm.OwnAed - pm.PersonalAed;
            }
            carried[emp] = (l, a);
        }

        var rows = new List<object>();
        foreach (var e in emps)
        {
            var x = months.GetValueOrDefault(e.Id);
            if (x is null || (x.Trips == 0 && x.Bills == 0 && x.GapKm == 0 && x.OwnL == 0 && employeeId is null)) continue;
            var car = vehicles.Where(v => v.EmployeeId == e.Id).FirstOrDefault();
            var hasOwn = firstOwn.ContainsKey(e.Id);
            var (cL, cAed) = carried.GetValueOrDefault(e.Id);
            var balL = cL + x.OwnL - x.PersonalL; var balAed = cAed + x.OwnAed - x.PersonalAed;
            rows.Add(new
            {
                EmployeeId = e.Id, Employee = e.FullName, e.EmployeeNo, Plate = car?.PlateNumber, x.Trips,
                OfficialKm = Math.Round(x.OffKm, 1), OfficialLitres = Math.Round(x.OffL, 1), OfficialAed = x.OffAed,
                PersonalTripKm = Math.Round(x.PerKm, 1), PersonalTripLitres = Math.Round(x.PerL, 1), PersonalTripAed = x.PerAed,
                UnloggedKm = Math.Round(x.GapKm, 1), UnloggedLitres = Math.Round(x.GapL, 1), UnloggedAed = x.GapAed,
                PersonalKm = Math.Round(x.PerKm + x.GapKm, 1), PersonalLitres = Math.Round(x.PersonalL, 1), PersonalAed = x.PersonalAed,
                BillsLitres = Math.Round(x.BillsL, 1), BillsAed = x.BillsAed, x.Bills,
                PersonalBillsLitres = Math.Round(x.OwnL, 1), PersonalBillsAed = x.OwnAed,
                // own fuel against personal use (only for staff who have paid for fuel themselves)
                OwnFuel = !hasOwn ? null : new
                {
                    CarriedLitres = Math.Round(cL, 1), CarriedAed = Math.Round(cAed, 2),
                    PaidLitres = Math.Round(x.OwnL, 1), PaidAed = x.OwnAed,
                    UsedLitres = Math.Round(x.PersonalL, 1), UsedAed = x.PersonalAed,
                    CoveredAed = Math.Round(Math.Min(x.PersonalAed, Math.Max(0, cAed + x.OwnAed)), 2),
                    BalanceLitres = Math.Round(balL, 1), BalanceAed = Math.Round(balAed, 2),   // + credit left, − still to cover
                },
                LPer100Km = car is null ? (double?)null : FuelCalculator.EffectiveLPer100Km(car),
                FigureSource = car is null ? null : car.MeasuredLPer100Km != null ? "measured" : car.LearnedLPer100Km != null ? "full tank" : "provisional",
                MeasuredKm = car?.MeasuredKm, MeasuredLitres = car?.MeasuredLitres,
            });
        }
        return Ok(new { month = $"{y:0000}-{m:00}", rows });
    }

    private async Task<Dictionary<Guid, Month>> ComputeAsync(List<Guid> ids, List<Vehicle> vehicles, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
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

        var result = new Dictionary<Guid, Month>();
        foreach (var empId in ids)
        {
            var myCars = vehicles.Where(v => v.EmployeeId == empId).ToList();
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
            var b = bills.Where(x => x.EmployeeId == empId && !x.IsPersonal).ToList();
            var own = bills.Where(x => x.EmployeeId == empId && x.IsPersonal).ToList();
            result[empId] = new Month(empId, count, offKm, offL, offAed, perKm, perL, perAed, gapKm, gapL, gapAed,
                b.Sum(x => x.Litres), b.Sum(x => x.TotalAed), b.Count, own.Sum(x => x.Litres), own.Sum(x => x.TotalAed));
        }
        return result;
    }
}
