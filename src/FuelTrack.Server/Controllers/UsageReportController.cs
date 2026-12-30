// Usage & driving report (v0.11): daily / weekly / monthly, all staff or one person.
// Distance, litres, cost, Tarahum vs personal, speed, driving and idle time, driving behaviour, places and time spent there.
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
[Route("api/reports/usage")]
public class UsageReportController(AppDbContext db, AccessService access, PlacesService places) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] DateTime from, [FromQuery] DateTime to, [FromQuery] Guid? employeeId, CancellationToken ct)
    {
        var visible = access.VisibleEmployeeIds(User);
        var q = db.Trips.AsNoTracking().Where(t => visible.Contains(t.EmployeeId) && t.StartUtc >= from && t.StartUtc < to
            && t.Status != TripStatus.Active && t.Status != TripStatus.Cancelled);
        if (employeeId is Guid e) q = q.Where(t => t.EmployeeId == e);
        var trips = await q.OrderBy(t => t.StartUtc).Select(t => new Row(
            t.Id, t.EmployeeId, t.Employee!.FullName, t.StartUtc, t.StartLat, t.StartLng, t.StartPlace, t.EndPlace,
            t.FinalDistanceKm ?? 0, t.EstimatedLitres ?? 0, t.EstimatedCostAed ?? 0,
            t.OfficialKm ?? (t.IsPersonal ? 0 : t.FinalDistanceKm ?? 0), t.PersonalKm ?? (t.IsPersonal ? t.FinalDistanceKm ?? 0 : 0),
            t.OfficialLitres ?? (t.IsPersonal ? 0 : t.EstimatedLitres ?? 0), t.PersonalLitres ?? (t.IsPersonal ? t.EstimatedLitres ?? 0 : 0),
            t.OfficialCostAed ?? (t.IsPersonal ? 0 : t.EstimatedCostAed ?? 0), t.PersonalCostAed ?? (t.IsPersonal ? t.EstimatedCostAed ?? 0 : 0),
            t.AvgSpeedKmh, t.MaxSpeedKmh, t.DrivingMinutes, t.IdleMinutes, t.LongIdleCount, t.HarshBrakeCount, t.HarshAccelCount,
            t.Over120Count, t.Over120Minutes, t.NightMinutes, t.DrivingScore, t.IsPersonal, t.Vehicle!.PlateNumber)).ToListAsync(ct);
        var stays = await places.StaysBeforeAsync(trips.Select(t => (t.Id, t.EmployeeId, t.StartUtc, t.StartLat, t.StartLng)).ToList(), ct);

        var byDay = trips.GroupBy(t => t.StartUtc.AddHours(4).Date).OrderByDescending(g => g.Key).Select(g => new
        {
            day = g.Key.ToString("yyyy-MM-dd"),
            summary = Summary(g.ToList()),
            places = g.Select(t => stays.TryGetValue(t.Id, out var s) ? new { name = s.Place ?? t.StartPlace, minutes = s.Minutes } : null)
                .Where(x => x is not null && x.name != null && x.name != "Home").Select(x => new { x!.name, x.minutes }).ToList(),
        }).ToList();
        var byStaff = employeeId is null ? trips.GroupBy(t => new { t.EmployeeId, t.Name }).OrderByDescending(g => g.Sum(x => x.Km))
            .Select(g => new { employeeId = g.Key.EmployeeId, name = g.Key.Name, summary = Summary(g.ToList()) }).ToList() : null;
        var visits = trips.Where(t => t.EndPlace != null && t.EndPlace != "Home").GroupBy(t => t.EndPlace!)
            .Select(g => new
            {
                name = g.Key, visits = g.Count(),
                avgMinutes = g.Select(t => trips.Where(n => n.EmployeeId == t.EmployeeId && n.StartUtc > t.StartUtc).Select(n => stays.GetValueOrDefault(n.Id)).FirstOrDefault())
                    .Where(s => s is not null).Select(s => s!.Minutes).DefaultIfEmpty().Average() is double av ? Math.Round(av) : 0,
            }).OrderByDescending(x => x.visits).Take(10).ToList();
        // v0.17.17 (asked 27 Dec 2026): every figure on the report opens the trips behind it
        var list = trips.OrderByDescending(t => t.StartUtc).Select(t => new
        {
            id = t.Id, t.EmployeeId, name = t.Name, plate = t.Plate, utc = t.StartUtc, day = t.StartUtc.AddHours(4).ToString("yyyy-MM-dd"), from = t.StartPlace, to = t.EndPlace,
            km = Math.Round(t.Km, 1), workKm = Math.Round(t.OffKm, 1), personalKm = Math.Round(t.PerKm, 1), litres = Math.Round(t.Litres, 1), aed = Math.Round(t.Cost, 2),
            workAed = Math.Round(t.OffAed, 2), personalAed = Math.Round(t.PerAed, 2),
            avg = t.AvgSpeedKmh, top = t.MaxSpeedKmh, driving = t.DrivingMinutes, idle = t.IdleMinutes, longIdles = t.LongIdleCount, brakes = t.HarshBrakeCount, accels = t.HarshAccelCount,
            over120 = t.Over120Count, over120Min = t.Over120Minutes, night = t.NightMinutes, score = t.DrivingScore, personal = t.IsPersonal,
        });
        return Ok(new { summary = Summary(trips), byDay, byStaff, places = visits, trips = list });
    }

    private record Row(Guid Id, Guid EmployeeId, string Name, DateTime StartUtc, double StartLat, double StartLng, string? StartPlace, string? EndPlace,
        double Km, double Litres, decimal Cost, double OffKm, double PerKm, double OffL, double PerL, decimal OffAed, decimal PerAed,
        double? AvgSpeedKmh, double? MaxSpeedKmh, double? DrivingMinutes, double? IdleMinutes, int LongIdleCount, int HarshBrakeCount, int HarshAccelCount,
        int Over120Count, double Over120Minutes, double NightMinutes, int? DrivingScore, bool IsPersonal, string? Plate = null);

    private static object Summary(List<Row> l)
    {
        double km = l.Sum(x => x.Km), drive = l.Sum(x => x.DrivingMinutes ?? 0);
        var scored = l.Where(x => x.DrivingScore != null && x.Km > 0).ToList();
        var scoreKm = scored.Sum(x => x.Km);
        var timed = l.Where(x => x.AvgSpeedKmh != null && x.DrivingMinutes is > 0).ToList();
        double? avgMoving = timed.Count > 0 ? timed.Sum(x => x.AvgSpeedKmh!.Value * x.DrivingMinutes!.Value) / timed.Sum(x => x.DrivingMinutes!.Value) : null;
        int? score = scoreKm > 0 ? (int)Math.Round(scored.Sum(x => x.DrivingScore!.Value * x.Km) / scoreKm) : null;
        return new
        {
            trips = l.Count, km = Math.Round(km, 1), litres = Math.Round(l.Sum(x => x.Litres), 1), costAed = Math.Round(l.Sum(x => x.Cost), 2),
            tarahumKm = Math.Round(l.Sum(x => x.OffKm), 1), personalKm = Math.Round(l.Sum(x => x.PerKm), 1),
            tarahumLitres = Math.Round(l.Sum(x => x.OffL), 1), personalLitres = Math.Round(l.Sum(x => x.PerL), 1),
            tarahumAed = Math.Round(l.Sum(x => x.OffAed), 2), personalAed = Math.Round(l.Sum(x => x.PerAed), 2),
            lPer100 = km > 0 ? Math.Round(l.Sum(x => x.Litres) / km * 100, 1) : (double?)null,
            avgSpeedKmh = avgMoving is double a ? Math.Round(a) : (double?)null,
            topSpeedKmh = l.Max(x => x.MaxSpeedKmh),
            drivingMinutes = Math.Round(drive), idleMinutes = Math.Round(l.Sum(x => x.IdleMinutes ?? 0)),
            longIdles = l.Sum(x => x.LongIdleCount), harshBrakes = l.Sum(x => x.HarshBrakeCount), harshAccels = l.Sum(x => x.HarshAccelCount),
            over120Count = l.Sum(x => x.Over120Count), over120Minutes = Math.Round(l.Sum(x => x.Over120Minutes), 1),
            nightMinutes = Math.Round(l.Sum(x => x.NightMinutes)), score, rating = score is int s ? DrivingBehaviour.Rating(s) : null,
            allowanceTrips = l.Where(x => !x.IsPersonal && x.Km >= AllowanceController.MinKm)
                .GroupBy(x => x.StartUtc.AddHours(4).Date).Sum(g => Math.Min(g.Count(), AllowanceController.MaxPerDay)),
            allowancePerTripAed = AllowanceController.PerTrip,
        };
    }
}
