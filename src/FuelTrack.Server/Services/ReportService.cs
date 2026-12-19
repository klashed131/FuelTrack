using System.Globalization;
using System.Text;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Reports;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public record OverviewRow(
    Guid EmployeeId, string EmployeeNo, string Name, string? Department,
    int Trips, double Km, double ExpectedLitres, decimal ExpectedCostAed,
    int Receipts, decimal ReceiptsAed, decimal TopUpsAed, double? VariancePct,
    int OpenWarnings, int OpenCritical, string Status);

public class ReportService(AppDbContext db, SettingsService settings, FuelAccountService fuel)
{
    public async Task<(DriverSummaryResult summary, DriverPeriodStats stats)> DriverAsync(Guid employeeId, DateTime fromUtc, DateTime toUtc, string label, CancellationToken ct = default)
    {
        var s = await settings.GetAsync();
        var emp = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == employeeId, ct);

        var trips = await db.Trips.AsNoTracking()
            .Where(t => t.EmployeeId == employeeId && t.StartUtc >= fromUtc && t.StartUtc < toUtc &&
                        (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded))
            .Select(t => new { t.FinalDistanceKm, t.EstimatedLitres, t.EstimatedCostAed }).ToListAsync(ct);
        var receipts = await db.FuelReceipts.AsNoTracking()
            .Where(r => r.EmployeeId == employeeId && r.ReceiptUtc >= fromUtc && r.ReceiptUtc < toUtc && r.Status != ReceiptStatus.Rejected && !r.IsPersonal)
            .Select(r => new { r.Litres, r.TotalAed }).ToListAsync(ct);
        var topUps = await db.CardTopUps.AsNoTracking()
            .Where(t => t.EmployeeId == employeeId && t.TopUpUtc >= fromUtc && t.TopUpUtc < toUtc)
            .SumAsync(t => (decimal?)t.AmountAed, ct) ?? 0;
        var readings = await db.OdometerReadings.AsNoTracking()
            .Where(r => r.EmployeeId == employeeId && r.CapturedUtc >= fromUtc && r.CapturedUtc < toUtc)
            .Select(r => r.WasEdited).ToListAsync(ct);
        var flags = await db.Flags.AsNoTracking()
            .Where(f => f.EmployeeId == employeeId && f.Status == FlagStatus.Open)
            .Select(f => new { f.Code, f.Severity, f.Message }).ToListAsync(ct);
        var car = await db.Vehicles.AsNoTracking().Where(v => v.EmployeeId == employeeId && v.IsActive)
            .OrderByDescending(v => v.UpdatedUtc).FirstOrDefaultAsync(ct);

        var stats = new DriverPeriodStats(
            emp.FullName, label,
            trips.Count, trips.Sum(t => t.FinalDistanceKm ?? 0), trips.Sum(t => t.EstimatedLitres ?? 0), trips.Sum(t => t.EstimatedCostAed ?? 0),
            receipts.Count, receipts.Sum(r => r.Litres), receipts.Sum(r => r.TotalAed), topUps,
            readings.Count, readings.Count(e => e),
            car is null ? null : car.RatedLPer100Km * car.CityFactor, car?.MeasuredLPer100Km ?? car?.LearnedLPer100Km,
            flags.Select(f => (f.Code, f.Severity, f.Message)).ToList(),
            await fuel.ForEmployeeAsync(employeeId, fromUtc, toUtc, ct));

        return (DriverSummary.Build(stats, s.SpendVarianceThresholdPct, s.FrequentEditPct, s.ConsumptionAbovePct, s.MinVarianceAed), stats);
    }

    /// <summary>One row per driver (all active drivers, even with no activity), sorted by most findings.</summary>
    public async Task<List<OverviewRow>> OverviewAsync(IQueryable<Guid> visibleIds, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
    {
        var s = await settings.GetAsync();
        var emps = await db.Employees.AsNoTracking()
            .Where(e => e.IsActive && e.IsDriver && visibleIds.Contains(e.Id))
            .Select(e => new { e.Id, e.EmployeeNo, e.FullName, e.Department }).ToListAsync(ct);

        var trips = await db.Trips.AsNoTracking()
            .Where(t => t.StartUtc >= fromUtc && t.StartUtc < toUtc && (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded))
            .GroupBy(t => t.EmployeeId)
            .Select(g => new { g.Key, Count = g.Count(), Km = g.Sum(t => t.FinalDistanceKm ?? 0), L = g.Sum(t => t.EstimatedLitres ?? 0), Cost = g.Sum(t => t.EstimatedCostAed ?? 0) })
            .ToDictionaryAsync(x => x.Key, ct);
        var receipts = await db.FuelReceipts.AsNoTracking()
            .Where(r => r.ReceiptUtc >= fromUtc && r.ReceiptUtc < toUtc && r.Status != ReceiptStatus.Rejected && !r.IsPersonal)
            .GroupBy(r => r.EmployeeId)
            .Select(g => new { g.Key, Count = g.Count(), Aed = g.Sum(r => r.TotalAed) })
            .ToDictionaryAsync(x => x.Key, ct);
        var topUps = await db.CardTopUps.AsNoTracking()
            .Where(t => t.TopUpUtc >= fromUtc && t.TopUpUtc < toUtc)
            .GroupBy(t => t.EmployeeId).Select(g => new { g.Key, Aed = g.Sum(t => t.AmountAed) })
            .ToDictionaryAsync(x => x.Key, x => x.Aed, ct);
        var flags = await db.Flags.AsNoTracking()
            .Where(f => f.Status == FlagStatus.Open && f.Severity != FlagSeverity.Info)
            .GroupBy(f => new { f.EmployeeId, f.Severity }).Select(g => new { g.Key.EmployeeId, g.Key.Severity, Count = g.Count() })
            .ToListAsync(ct);

        var accounts = await fuel.ForEmployeesAsync(emps.Select(e => e.Id).ToList(), fromUtc, toUtc, ct);
        var rows = emps.Select(e =>
        {
            trips.TryGetValue(e.Id, out var t);
            receipts.TryGetValue(e.Id, out var r);
            topUps.TryGetValue(e.Id, out var tu);
            var cost = t?.Cost ?? 0;
            var spent = r?.Aed ?? 0;
            // Fuel account: share of the card fuel added in the period that was used for non-work driving
            var acc = accounts.GetValueOrDefault(e.Id);
            double? variance = acc is { FilledLitres: > 0 } ? Math.Round(acc.NonWorkLitres / acc.FilledLitres * 100, 1) : null;
            var material = (acc?.NonWorkAed ?? 0) > s.MinVarianceAed;
            var warn = flags.Where(f => f.EmployeeId == e.Id && f.Severity == FlagSeverity.Warning).Sum(f => f.Count);
            var crit = flags.Where(f => f.EmployeeId == e.Id && f.Severity == FlagSeverity.Critical).Sum(f => f.Count);
            var status = crit > 0 ? "Needs attention"
                : warn > 0 || material ? "Review recommended"
                : (t is null && r is null) ? "No activity" : "All clear";
            return new OverviewRow(e.Id, e.EmployeeNo, e.FullName, e.Department,
                t?.Count ?? 0, Math.Round(t?.Km ?? 0, 1), Math.Round(t?.L ?? 0, 1), cost,
                r?.Count ?? 0, spent, tu, variance, warn, crit, status);
        });

        return rows.OrderByDescending(x => x.OpenCritical).ThenByDescending(x => x.OpenWarnings)
                   .ThenByDescending(x => x.VariancePct ?? 0).ToList();
    }

    public async Task<string> TripsCsvAsync(IQueryable<Guid> visibleIds, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
    {
        var rows = await db.Trips.AsNoTracking()
            .Where(t => visibleIds.Contains(t.EmployeeId) && t.StartUtc >= fromUtc && t.StartUtc < toUtc)
            .OrderBy(t => t.StartUtc)
            .Select(t => new
            {
                t.Employee!.EmployeeNo, t.Employee.FullName, t.Vehicle!.PlateNumber, t.StartUtc, t.EndUtc, t.StartPlace, t.EndPlace,
                t.Purpose, t.ClientOrProject, t.StartOdometerKm, t.EndOdometerKm, t.GpsDistanceKm, t.FinalDistanceKm,
                t.DistanceSource, t.EstimatedLitres, t.FuelPriceAed, t.EstimatedCostAed, t.Status, t.ReviewStatus
            }).ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("EmployeeNo,Name,Plate,Start (UAE),End (UAE),From,To,Purpose,Client/Project,Odo start,Odo end,GPS km,Final km,Source,Litres,Price AED/L,Cost AED,Status,Review");
        foreach (var t in rows)
            sb.AppendLine(string.Join(",", Csv(t.EmployeeNo), Csv(t.FullName), Csv(t.PlateNumber), Local(t.StartUtc), Local(t.EndUtc),
                Csv(t.StartPlace), Csv(t.EndPlace), Csv(t.Purpose), Csv(t.ClientOrProject), N(t.StartOdometerKm), N(t.EndOdometerKm),
                N(t.GpsDistanceKm), N(t.FinalDistanceKm), t.DistanceSource, N(t.EstimatedLitres), N(t.FuelPriceAed), N(t.EstimatedCostAed),
                t.Status, t.ReviewStatus));
        return sb.ToString();
    }

    public async Task<string> ReceiptsCsvAsync(IQueryable<Guid> visibleIds, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default)
    {
        var rows = await db.FuelReceipts.AsNoTracking()
            .Where(r => visibleIds.Contains(r.EmployeeId) && r.ReceiptUtc >= fromUtc && r.ReceiptUtc < toUtc)
            .OrderBy(r => r.ReceiptUtc)
            .Join(db.Employees, r => r.EmployeeId, e => e.Id, (r, e) => new
            {
                e.EmployeeNo, e.FullName, r.ReceiptUtc, r.StationName, r.ReceiptNumber, r.FuelGrade, r.Litres,
                r.PricePerLitre, r.TotalAed, r.IsFullTank, r.OdometerKm, r.Status
            }).ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("EmployeeNo,Name,Date (UAE),Station,Receipt No,Fuel,Litres,Price AED/L,Total AED,Full tank,Odometer,Status");
        foreach (var r in rows)
            sb.AppendLine(string.Join(",", Csv(r.EmployeeNo), Csv(r.FullName), Local(r.ReceiptUtc), Csv(r.StationName), Csv(r.ReceiptNumber),
                r.FuelGrade, N(r.Litres), N(r.PricePerLitre), N(r.TotalAed), r.IsFullTank ? "Yes" : "No", N(r.OdometerKm), r.Status));
        return sb.ToString();
    }

    private static string Csv(string? v) => v is null ? "" : "\"" + v.Replace("\"", "\"\"") + "\"";
    private static string Local(DateTime? utc) => utc is null ? "" : utc.Value.AddHours(4).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    private static string N(double? v) => v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
    private static string N(decimal? v) => v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
}
