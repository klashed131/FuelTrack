using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>Usage between two fuel bills of the same car, worked out from the odometer km typed on the bills.</summary>
public record FuelUsage(
    Guid ReceiptId, DateTime PreviousUtc, double PreviousOdometerKm, double OdometerKm, double KmDriven, double Days,
    double WorkKm, double OtherKm, double? LPer100Km, double ExpectedLPer100Km, decimal? AedPerKm, bool FullToFull, string Summary);

/// <summary>
/// For every bill with an odometer reading, finds the same car's previous bill with a reading (by receipt date, so a bill
/// uploaded late still lands in the right place) and works out: km driven, work-trip km logged in between, and, when
/// both bills are full-tank fills, the real consumption (litres of this fill ÷ km since the last full tank).
/// Always calculated from the current data, so it corrects itself when an older bill is added later.
/// </summary>
public class FuelUsageService(AppDbContext db)
{
    public async Task<Dictionary<Guid, FuelUsage>> ForReceiptsAsync(IReadOnlyCollection<Guid> receiptIds, CancellationToken ct = default)
    {
        var result = new Dictionary<Guid, FuelUsage>();
        if (receiptIds.Count == 0) return result;
        var wanted = await db.FuelReceipts.AsNoTracking().Where(r => receiptIds.Contains(r.Id) && r.OdometerKm != null)
            .Select(r => new { r.Id, r.VehicleId }).ToListAsync(ct);
        if (wanted.Count == 0) return result;
        var vehicleIds = wanted.Select(w => w.VehicleId).Distinct().ToList();

        var bills = await db.FuelReceipts.AsNoTracking()
            .Where(r => vehicleIds.Contains(r.VehicleId) && r.OdometerKm != null && r.OdometerKm > 0 && r.Status != ReceiptStatus.Rejected)
            .Select(r => new { r.Id, r.VehicleId, r.ReceiptUtc, Odo = r.OdometerKm!.Value, r.Litres, r.TotalAed, r.IsFullTank })
            .ToListAsync(ct);
        // v0.12: every fill of these cars, with or without an odometer reading (fills in between count towards the litres)
        var allFills = await db.FuelReceipts.AsNoTracking()
            .Where(r => vehicleIds.Contains(r.VehicleId) && r.Status != ReceiptStatus.Rejected)
            .Select(r => new { r.Id, r.VehicleId, r.ReceiptUtc, r.Litres, r.TotalAed }).ToListAsync(ct);
        var vehicles = await db.Vehicles.AsNoTracking().Where(v => vehicleIds.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, ct);
        var minUtc = bills.Count == 0 ? DateTime.UtcNow : bills.Min(b => b.ReceiptUtc);
        var trips = await db.Trips.AsNoTracking()
            .Where(t => vehicleIds.Contains(t.VehicleId) && t.StartUtc >= minUtc.AddDays(-1) && (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded))
            .Select(t => new { t.VehicleId, t.StartUtc, Km = t.FinalDistanceKm ?? 0 })
            .ToListAsync(ct);

        foreach (var w in wanted)
        {
            var list = bills.Where(b => b.VehicleId == w.VehicleId).OrderBy(b => b.ReceiptUtc).ToList();
            var i = list.FindIndex(b => b.Id == w.Id);
            if (i <= 0) continue;
            var cur = list[i];
            var prev = list[i - 1];
            var km = cur.Odo - prev.Odo;
            if (km <= 0) continue;
            var v = vehicles[w.VehicleId];
            var expected = FuelTrack.Core.Calc.FuelCalculator.EffectiveLPer100Km(v);   // v0.12: the same figure the trips use
            var workKm = trips.Where(t => t.VehicleId == w.VehicleId && t.StartUtc >= prev.ReceiptUtc && t.StartUtc < cur.ReceiptUtc).Sum(t => t.Km);

            // Full-to-full: the litres of this fill = fuel used since the previous full tank
            double? lPer100 = null; decimal? aedPerKm = null;
            var fullToFull = cur.IsFullTank && prev.IsFullTank;
            if (fullToFull && km >= 20)
            {
                // v0.12 fix: fills between the two full tanks that have no odometer reading were burned over the same km
                var between = allFills.Where(f => f.VehicleId == w.VehicleId && f.Id != cur.Id && f.ReceiptUtc > prev.ReceiptUtc && f.ReceiptUtc < cur.ReceiptUtc).ToList();
                lPer100 = Math.Round((cur.Litres + between.Sum(f => f.Litres)) / km * 100, 1);
                aedPerKm = Math.Round((cur.TotalAed + between.Sum(f => f.TotalAed)) / (decimal)km, 2);
            }
            var days = Math.Round((cur.ReceiptUtc - prev.ReceiptUtc).TotalDays, 1);
            var other = Math.Max(0, km - workKm);
            var summary = $"Since the previous bill on {prev.ReceiptUtc.AddHours(4):d MMM}: {km:0} km driven in {days:0.#} days, {workKm:0} km logged as work trips"
                          + (lPer100 is double c ? $", {c:0.0} L/100 km (normal for this car about {expected:0.0})." : ".");
            result[w.Id] = new FuelUsage(w.Id, prev.ReceiptUtc, prev.Odo, cur.Odo, Math.Round(km, 1), days,
                Math.Round(workKm, 1), Math.Round(other, 1), lPer100, Math.Round(expected, 1), aedPerKm, fullToFull, summary);
        }
        return result;
    }
}
