using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>Balance and usage of one fuel card (same figures in the app, staff portal and manager/admin dashboards).</summary>
public record CardStatus(
    Guid Id, string Provider, string CardLast4, string? Label, Guid? EmployeeId, string? Employee, string? EmployeeNo,
    decimal StandardTopUpAed,
    decimal LastTopUpAed, DateTime? LastTopUpUtc,
    decimal LoadedTotalAed, decimal BillsTotalAed, decimal BalanceAed,
    // since the last top-up
    int TripsSinceTopUp, double KmSinceTopUp, double LitresSinceTopUp, decimal TripCostSinceTopUpAed, decimal BillsSinceTopUpAed,
    // this month (UAE time)
    int MonthTrips, double MonthKm, double MonthLitres, decimal MonthCostAed, decimal MonthBillsAed,
    bool LowBalance);

public class CardStatusService(AppDbContext db)
{
    /// <summary>Card status for every active card assigned to one of these employees.</summary>
    public async Task<List<CardStatus>> ForAsync(IQueryable<Guid> employeeIds, CancellationToken ct = default)
    {
        var cards = await db.FuelCards.AsNoTracking()
            .Where(c => c.IsActive && c.AssignedEmployeeId != null && employeeIds.Contains(c.AssignedEmployeeId.Value))
            .Select(c => new { Card = c, c.AssignedEmployee!.FullName, c.AssignedEmployee.EmployeeNo })
            .ToListAsync(ct);

        var local = DateTime.UtcNow.AddHours(4);
        var monthStart = new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-4);
        var result = new List<CardStatus>();

        foreach (var x in cards.OrderBy(c => c.FullName))
        {
            var c = x.Card;
            var emp = c.AssignedEmployeeId!.Value;
            var last = await db.CardTopUps.AsNoTracking().Where(t => t.FuelCardId == c.Id)
                .OrderByDescending(t => t.TopUpUtc).Select(t => new { t.AmountAed, t.TopUpUtc }).FirstOrDefaultAsync(ct);
            var loaded = await db.CardTopUps.Where(t => t.FuelCardId == c.Id).SumAsync(t => (decimal?)t.AmountAed, ct) ?? 0;

            var bills = db.FuelReceipts.AsNoTracking().Where(r => r.Status != ReceiptStatus.Rejected && !r.IsPersonal &&
                (r.FuelCardId == c.Id || (r.FuelCardId == null && r.EmployeeId == emp)));
            var billsTotal = await bills.SumAsync(r => (decimal?)r.TotalAed, ct) ?? 0;
            var since = last?.TopUpUtc ?? DateTime.MinValue;
            var billsSince = await bills.Where(r => r.ReceiptUtc >= since).SumAsync(r => (decimal?)r.TotalAed, ct) ?? 0;
            var billsMonth = await bills.Where(r => r.ReceiptUtc >= monthStart).SumAsync(r => (decimal?)r.TotalAed, ct) ?? 0;

            var trips = db.Trips.AsNoTracking().Where(t => t.EmployeeId == emp &&
                (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded));
            var s = await trips.Where(t => t.StartUtc >= since)
                .Select(t => new { t.FinalDistanceKm, t.EstimatedLitres, t.EstimatedCostAed }).ToListAsync(ct);
            var m = await trips.Where(t => t.StartUtc >= monthStart)
                .Select(t => new { t.FinalDistanceKm, t.EstimatedLitres, t.EstimatedCostAed }).ToListAsync(ct);

            var balance = Math.Max(0, loaded - billsTotal);
            var reference = last?.AmountAed ?? c.StandardTopUpAed;
            result.Add(new CardStatus(
                c.Id, c.Provider, c.CardLast4, c.Label, emp, x.FullName, x.EmployeeNo, c.StandardTopUpAed,
                last?.AmountAed ?? 0, last?.TopUpUtc, loaded, billsTotal, balance,
                s.Count, Math.Round(s.Sum(t => t.FinalDistanceKm ?? 0), 1), Math.Round(s.Sum(t => t.EstimatedLitres ?? 0), 1), s.Sum(t => t.EstimatedCostAed ?? 0), billsSince,
                m.Count, Math.Round(m.Sum(t => t.FinalDistanceKm ?? 0), 1), Math.Round(m.Sum(t => t.EstimatedLitres ?? 0), 1), m.Sum(t => t.EstimatedCostAed ?? 0), billsMonth,
                LowBalance: reference > 0 && balance < reference * 0.2m));
        }
        return result;
    }
}
