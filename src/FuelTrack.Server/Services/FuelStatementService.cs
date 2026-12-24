// v0.14.0 (agreed with Faraz Moula, 24 Dec 2026): the staff fuel statement.
//   Odometer km − recorded work km = personal km. Personal km × the car's consumption − own fuel − already paid back
//   = Tarahum fuel the employee owes. Fuel bought that the km can't explain (more than the driving needed plus one tank)
//   goes to review. The statement starts fresh from the day this version is installed (older months stay as they were).
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class FuelStatementService(AppDbContext db, PriceService prices, IServiceProvider sp)
{
    private const string StartKey = "FuelRules.v2.StartUtc";

    /// <summary>The day the new rules started (set once, the first time a statement is asked for).</summary>
    public async Task<DateTime> RulesStartAsync(CancellationToken ct = default)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == StartKey, ct);
        if (row is not null && DateTime.TryParse(row.Value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d)) return d;
        var now = DateTime.UtcNow;
        db.AppSettings.Add(new AppSetting { Key = StartKey, Value = now.ToString("o") });
        await db.SaveChangesAsync(ct);
        return now;
    }

    public record Statement(FuelStatementResult Result, Guid? VehicleId, string? Plate, DateTime RulesStartUtc, DateTime? FromUtc,
        double? StartOdometerKm, double? LatestOdometerKm, DateTime? LatestUtc, List<string> Lines);

    public async Task<Statement> ForEmployeeAsync(Guid employeeId, CancellationToken ct = default)
    {
        var start = await RulesStartAsync(ct);
        // v0.15: the employee's own car; Tarahum cars (assigned / pool) are counted by who had them (CarCustodyService)
        var car = await db.Vehicles.AsNoTracking().Where(v => v.EmployeeId == employeeId && v.IsActive && v.Ownership != "TarahumAssigned" && v.Ownership != "TarahumPool")
            .OrderByDescending(v => v.UpdatedUtc).FirstOrDefaultAsync(ct);
        if (car is null && await sp.GetRequiredService<CarCustodyService>().StatementAsync(employeeId, ct) is Statement tarahum) return tarahum;
        if (car is null)
            return new Statement(FuelStatement.Compute(new FuelStatementInput(start, null, null, null, 0, 9, "provisional", 0, 0, 0, 60, 0)),
                null, null, start, null, null, null, null, new() { "No car is registered for you yet." });

        // odometer readings: trips and fills (photos read by Tarahum AI), plus the odometer typed on fuel bills
        var readings = await db.OdometerReadings.AsNoTracking().Where(r => r.VehicleId == car.Id && r.CapturedUtc >= start && r.ConfirmedValueKm > 0)
            .Select(r => new { Utc = r.CapturedUtc, Km = r.ConfirmedValueKm }).ToListAsync(ct);
        var billOdo = await db.FuelReceipts.AsNoTracking().Where(r => r.VehicleId == car.Id && r.ReceiptUtc >= start && r.OdometerKm != null && r.Status != ReceiptStatus.Rejected)
            .Select(r => new { Utc = r.ReceiptUtc, Km = r.OdometerKm!.Value }).ToListAsync(ct);
        var all = readings.Concat(billOdo).OrderBy(r => r.Utc).ToList();
        // a reading far below the first one (a mis-read) or impossibly far ahead is ignored
        var first = all.FirstOrDefault();
        var clean = first is null ? all : all.Where(r => r.Km >= first.Km - 1 && r.Km <= first.Km + Math.Max(2000, (r.Utc - first.Utc).TotalDays * 1500)).ToList();
        var from = clean.FirstOrDefault();
        var last = clean.LastOrDefault();
        var fromUtc = from?.Utc;

        var work = fromUtc is null ? 0 : await db.Trips.AsNoTracking()
            .Where(t => t.VehicleId == car.Id && t.StartUtc >= fromUtc.Value.AddMinutes(-2) && !t.IsPersonal
                        && (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded))
            .SumAsync(t => (double?)(t.OfficialKm ?? t.FinalDistanceKm ?? 0), ct) ?? 0;
        // fuel bought after the first reading (a fill at that same moment was already in the tank)
        var billFrom = (fromUtc ?? start).AddMinutes(30);
        var bills = await db.FuelReceipts.AsNoTracking().Where(r => r.VehicleId == car.Id && r.ReceiptUtc > billFrom && r.Status != ReceiptStatus.Rejected)
            .Select(r => new { r.Litres, r.IsPersonal, r.TotalAed }).ToListAsync(ct);
        var settled = await db.FuelSettlements.AsNoTracking().Where(x => x.EmployeeId == employeeId && x.Utc >= start).SumAsync(x => (double?)x.Litres, ct) ?? 0;

        // price: what the card paid on average in the last 90 days, else this month's official price
        var since = DateTime.UtcNow.AddDays(-90);
        var recent = await db.FuelReceipts.AsNoTracking().Where(r => r.VehicleId == car.Id && !r.IsPersonal && r.ReceiptUtc >= since && r.Litres > 0 && r.Status != ReceiptStatus.Rejected)
            .Select(r => new { r.Litres, r.TotalAed }).ToListAsync(ct);
        decimal price = recent.Sum(r => r.Litres) > 0 ? Math.Round(recent.Sum(r => r.TotalAed) / (decimal)recent.Sum(r => r.Litres), 2)
            : await prices.GetAsync(DateTime.UtcNow, car.FuelGrade) ?? 2.9m;

        var rateSource = car.MeasuredLPer100Km != null ? "measured" : car.LearnedLPer100Km != null ? "full tank" : "provisional";
        var res = FuelStatement.Compute(new FuelStatementInput(start, from?.Km, last?.Km, last?.Utc, work, FuelCalculator.EffectiveLPer100Km(car), rateSource,
            bills.Where(b => !b.IsPersonal).Sum(b => b.Litres), bills.Where(b => b.IsPersonal).Sum(b => b.Litres), settled, car.TankCapacityLitres, price));
        return new Statement(res, car.Id, car.PlateNumber, start, fromUtc, from?.Km, last?.Km, last?.Utc, Lines(res));
    }

    /// <summary>The statement in plain sentences (English; the app and portal translate them).</summary>
    public static List<string> Lines(FuelStatementResult r)
    {
        var l = new List<string>();
        if (!r.Started) { l.Add("Your statement starts with your next odometer photo (a trip or a fuel bill)."); return l; }
        l.Add($"You drove {r.DrivenKm:0} km: {r.WorkKm:0} km recorded as work, {r.PersonalKm:0} km personal.");
        l.Add($"Personal km need {r.PersonalLitres:0.#} L ({r.LPer100Km:0.#} L per 100 km).");
        if (r.OwnLitres > 0) l.Add($"Your own fuel bills: {r.OwnLitres:0.#} L.");
        if (r.SettledLitres > 0) l.Add($"Already paid back: {r.SettledLitres:0.#} L.");
        if (r.OwedLitres > 0.5) l.Add($"You owe Tarahum {r.OwedLitres:0.#} L ({r.OwedAed:0.00} AED). It will be taken off your next top-up, or fill with your own fuel.");
        else l.Add(r.CreditLitres > 0.5 ? $"All settled. {r.CreditLitres:0.#} L of your own fuel is still unused." : "All settled.");
        if (r.NeedsReview) l.Add($"{r.UnexplainedLitres:0.#} L of fuel bought is more than your km and one full tank can explain. Your next top-up needs an explanation.");
        return l;
    }
}
