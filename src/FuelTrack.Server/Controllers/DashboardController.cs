// v0.15 (agreed with Faraz Moula, 24 Dec 2026): the management dashboard - collections, value, km, fuel cost,
// cost per collection, value per km, by month and by driver / area. (c) 2026 Faraz Moula. All rights reserved.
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
[Route("api/fleet/dashboard")]
public class DashboardController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int months = 6, [FromQuery] string? month = null, CancellationToken ct = default)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        if (!(me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager || User.SeesEveryone())) return Forbid();
        months = Math.Clamp(months, 1, 24);
        var today = DateTime.UtcNow.AddHours(4);
        var focus = DateOnly.TryParseExact((month ?? "") + "-01", "yyyy-MM-dd", out var fm) ? fm : new DateOnly(today.Year, today.Month, 1);
        var first = focus.AddMonths(-(months - 1));
        var last = focus.AddMonths(1);
        var jobs = await db.FleetJobs.AsNoTracking().Where(j => j.Date >= first && j.Date < last && j.Status != FleetJobStatus.Cancelled)
            .Select(j => new { j.Id, j.Date, j.Status, j.DriverId, j.Address, j.DayId }).ToListAsync(ct);
        var ids = jobs.Select(j => j.Id).ToList();
        var items = (await db.FleetItems.AsNoTracking().Where(i => ids.Contains(i.JobId))
            .Select(i => new { i.JobId, i.Count, i.Condition, i.UnitValueLowAed }).ToListAsync(ct))
            .Select(i => new { i.JobId, n = i.Condition == ItemCondition.Rejected ? 0 : i.Count, v = FleetCalc.ReportValue(i.Condition, i.Count, i.UnitValueLowAed) }).ToList();
        var fromUtc = first.ToDateTime(TimeOnly.MinValue).AddHours(-4); var toUtc = last.ToDateTime(TimeOnly.MinValue).AddHours(-4);
        var days = await db.FleetDays.AsNoTracking().Where(d => d.StartUtc >= fromUtc && d.StartUtc < toUtc)
            .Select(d => new { d.Id, d.StartUtc, d.DriverId, d.GpsKm, d.StartOdometerKm, d.EndOdometerKm, d.FuelCostAed, d.Litres, d.DrivingMinutes }).ToListAsync(ct);
        var unloads = await db.FleetUnloads.AsNoTracking().Where(u => u.StartUtc >= fromUtc && u.StartUtc < toUtc && u.CancelledUtc == null).Select(u => new { u.StartUtc, u.DayId }).ToListAsync(ct);
        var names = await db.Employees.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        static double Km(double gps, double s, double? e) => e is double x && x > s && x - s < 1500 ? x - s : gps;
        string M(DateOnly d) => d.ToString("yyyy-MM");
        string Mu(DateTime u) => u.AddHours(4).ToString("yyyy-MM");
        var monthsList = Enumerable.Range(0, months).Select(k => first.AddMonths(k)).ToList();
        var byMonth = monthsList.Select(m =>
        {
            var key = M(m);
            var mj = jobs.Where(j => M(j.Date) == key).ToList();
            var col = mj.Count(j => j.Status == FleetJobStatus.Collected);
            var jset = mj.Select(j => j.Id).ToHashSet();
            var mi = items.Where(i => jset.Contains(i.JobId)).ToList();
            var md = days.Where(d => Mu(d.StartUtc) == key).ToList();
            var km = md.Sum(d => Km(d.GpsKm, d.StartOdometerKm, d.EndOdometerKm));
            var fuel = md.Sum(d => d.FuelCostAed ?? 0);
            var value = mi.Sum(i => i.v);
            return new
            {
                month = key, visits = mj.Count(j => j.Status != FleetJobStatus.Pending), collected = col,
                notCollected = mj.Count(j => j.Status is FleetJobStatus.Rejected or FleetJobStatus.NotAvailable or FleetJobStatus.Rescheduled),
                items = mi.Sum(i => i.n), valueAed = Math.Round(value), km = Math.Round(km), fuelAed = Math.Round(fuel, 2), workingDays = md.Count,
                unloadTrips = unloads.Count(u => Mu(u.StartUtc) == key),
                costPerCollection = col > 0 ? Math.Round(fuel / col, 2) : (decimal?)null,
                valuePerKm = km > 0 ? Math.Round((double)value / km, 1) : (double?)null,
                kmPerCollection = col > 0 ? Math.Round(km / col, 1) : (double?)null,
            };
        }).ToList();
        // the chosen month by driver and by area
        var fk = M(focus);
        var fj = jobs.Where(j => M(j.Date) == fk).ToList();
        var fd = days.Where(d => Mu(d.StartUtc) == fk).ToList();
        var drivers = fj.Where(j => j.DriverId != null).GroupBy(j => j.DriverId!.Value).Select(g =>
        {
            var js = g.Select(j => j.Id).ToHashSet();
            var dd = fd.Where(d => d.DriverId == g.Key).ToList();
            var km = dd.Sum(d => Km(d.GpsKm, d.StartOdometerKm, d.EndOdometerKm)); var fuel = dd.Sum(d => d.FuelCostAed ?? 0);
            var col = g.Count(j => j.Status == FleetJobStatus.Collected);
            var value = items.Where(i => js.Contains(i.JobId)).Sum(i => i.v);
            return new { driverId = g.Key, driver = names.GetValueOrDefault(g.Key), visits = g.Count(j => j.Status != FleetJobStatus.Pending), collected = col,
                items = items.Where(i => js.Contains(i.JobId)).Sum(i => i.n), valueAed = Math.Round(value), km = Math.Round(km), fuelAed = Math.Round(fuel, 2), days = dd.Count,
                costPerCollection = col > 0 ? Math.Round(fuel / col, 2) : (decimal?)null, valuePerKm = km > 0 ? Math.Round((double)value / km, 1) : (double?)null,
                successPct = g.Count(j => j.Status != FleetJobStatus.Pending) > 0 ? Math.Round(100.0 * col / g.Count(j => j.Status != FleetJobStatus.Pending)) : (double?)null };
        }).OrderByDescending(x => x.collected).ToList();
        var areas = fj.GroupBy(j => FleetReportService.AreaOf(j.Address)).Select(g =>
        {
            var js = g.Select(j => j.Id).ToHashSet();
            var col = g.Count(j => j.Status == FleetJobStatus.Collected);
            return new { area = g.Key, donors = g.Count(), collected = col, items = items.Where(i => js.Contains(i.JobId)).Sum(i => i.n),
                valueAed = Math.Round(items.Where(i => js.Contains(i.JobId)).Sum(i => i.v)),
                successPct = g.Count(j => j.Status != FleetJobStatus.Pending) > 0 ? Math.Round(100.0 * col / g.Count(j => j.Status != FleetJobStatus.Pending)) : (double?)null };
        }).OrderByDescending(x => x.collected).Take(25).ToList();
        return Ok(new { focus = fk, months = byMonth, drivers, areas });
    }
}
