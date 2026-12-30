using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>Builds each employee's fuel account (Tarahum fuel in the car) from card bills, paid reimbursements and work trips.</summary>
public class FuelAccountService(AppDbContext db, SettingsService settings)
{
    public async Task<FuelAccountResult?> ForEmployeeAsync(Guid employeeId, DateTime? periodFromUtc = null, DateTime? toUtc = null, CancellationToken ct = default) =>
        (await ForEmployeesAsync(new List<Guid> { employeeId }, periodFromUtc, toUtc, ct)).GetValueOrDefault(employeeId);

    public async Task<Dictionary<Guid, FuelAccountResult>> ForEmployeesAsync(List<Guid> employeeIds, DateTime? periodFromUtc = null, DateTime? toUtc = null, CancellationToken ct = default)
    {
        var to = toUtc ?? DateTime.UtcNow.AddMinutes(5);
        var s = await settings.GetAsync();
        var cars = (await db.Vehicles.AsNoTracking().Where(v => v.EmployeeId != null && employeeIds.Contains(v.EmployeeId.Value) && v.IsActive).ToListAsync(ct))
            .GroupBy(v => v.EmployeeId!.Value).ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.UpdatedUtc).First());
        var carIds = cars.Values.Select(c => c.Id).ToList();
        var fills = await db.FuelReceipts.AsNoTracking()
            .Where(r => carIds.Contains(r.VehicleId) && r.Status != ReceiptStatus.Rejected && r.ReceiptUtc < to)
            .Select(r => new { r.VehicleId, r.ReceiptUtc, r.Litres, r.TotalAed, r.IsPersonal }).ToListAsync(ct);
        var claims = await db.TopUpRequests.AsNoTracking()
            .Where(t => t.Kind == RequestKind.Reimbursement && t.Status == TopUpStatus.ToppedUp && t.ClaimVehicleId != null &&
                        carIds.Contains(t.ClaimVehicleId.Value) && t.ClaimLitres != null && t.ClaimReceiptUtc < to)
            .Select(t => new { VehicleId = t.ClaimVehicleId!.Value, Utc = t.ClaimReceiptUtc!.Value, Litres = t.ClaimLitres!.Value, Aed = t.RequestedAmountAed }).ToListAsync(ct);
        var trips = await db.Trips.AsNoTracking()
            .Where(t => carIds.Contains(t.VehicleId) && t.StartUtc < to && t.EstimatedLitres != null &&
                        (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded))
            .Select(t => new { t.VehicleId, t.StartUtc, L = t.EstimatedLitres!.Value, Km = t.FinalDistanceKm ?? 0, t.IsPersonal, t.OfficialLitres, t.PersonalLitres, t.OfficialKm, t.PersonalKm }).ToListAsync(ct);

        var result = new Dictionary<Guid, FuelAccountResult>();
        foreach (var (emp, car) in cars)
        {
            // v0.12 (point 38): own-pocket bills are the employee's fuel; the personal part of trips uses it first
            var events = fills.Where(f => f.VehicleId == car.Id).Select(f => new FuelEvent(f.ReceiptUtc, f.Litres, f.TotalAed, 0, true, f.IsPersonal))
                .Concat(claims.Where(c => c.VehicleId == car.Id).Select(c => new FuelEvent(c.Utc, c.Litres, c.Aed, 0, true)))
                .Concat(trips.Where(t => t.VehicleId == car.Id).SelectMany(t =>
                {
                    var work = t.IsPersonal ? 0 : t.OfficialLitres ?? t.L;
                    var own = t.IsPersonal ? t.L : t.PersonalLitres ?? 0;
                    var list = new List<FuelEvent>();
                    if (work > 0) list.Add(new FuelEvent(t.StartUtc, work, 0, t.IsPersonal ? 0 : t.OfficialKm ?? t.Km, false));
                    if (own > 0) list.Add(new FuelEvent(t.StartUtc, own, 0, t.IsPersonal ? t.Km : t.PersonalKm ?? 0, false, IsPersonal: true));
                    return list;
                }));
            result[emp] = FuelAccount.Compute(events, car.TankCapacityLitres, FuelTrack.Core.Calc.FuelCalculator.EffectiveLPer100Km(car), periodFromUtc, s.FuelAccountTolerancePct);
        }
        return result;
    }
}
