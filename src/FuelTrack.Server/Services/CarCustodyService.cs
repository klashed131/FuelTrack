// v0.15 (agreed with Faraz Moula, 24 Dec 2026): Tarahum cars - assigned (a main user, also shared) and pool cars.
//   Take car / Return car with an odometer photo. The taker's photo is enough: it closes the last person's period and the main
//   user is told. Each person's km in their periods: recorded work trips = work, the rest (also home <-> office) = personal.
//   Own fuel put in is a credit for the next personal km (never cash). Assigned car: time nobody took it counts for the main user.
//   Pool car: km with nobody holding the car is flagged for the office. No allowance for Tarahum cars.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

public class CarCustodyService(AppDbContext db, FileStorage files, AuditService audit, FuelStatementService statements, PriceService prices)
{
    public static bool IsTarahum(Vehicle v) => v.Ownership is "TarahumAssigned" or "TarahumPool";
    public static bool IsTarahum(string? o) => o is "TarahumAssigned" or "TarahumPool";

    /// <summary>Tarahum cars anyone can see in the app, with who has each one now.</summary>
    public async Task<List<object>> CarsAsync(Guid me, CancellationToken ct)
    {
        var cars = await db.Vehicles.AsNoTracking().Where(v => v.IsActive && (v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool"))
            .OrderBy(v => v.PlateNumber).ToListAsync(ct);
        var ids = cars.Select(c => c.Id).ToList();
        var open = await db.VehicleCustodies.AsNoTracking().Where(c => ids.Contains(c.VehicleId) && c.ReturnedUtc == null).ToListAsync(ct);
        var people = open.Select(o => o.EmployeeId).Concat(cars.Where(c => c.EmployeeId != null).Select(c => c.EmployeeId!.Value)).Distinct().ToList();
        var names = await db.Employees.AsNoTracking().Where(e => people.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        return cars.Select(c =>
        {
            var o = open.Where(x => x.VehicleId == c.Id).OrderByDescending(x => x.TakenUtc).FirstOrDefault();
            return (object)new
            {
                c.Id, plate = c.PlateNumber, c.Make, c.Model, ownership = c.Ownership, mainUserId = c.EmployeeId, mainUser = c.EmployeeId is Guid cm ? names.GetValueOrDefault(cm) : null,
                holderId = o?.EmployeeId, holder = o is null ? null : names.GetValueOrDefault(o.EmployeeId), takenUtc = o?.TakenUtc, takenKm = o?.TakenKm,
                mine = o?.EmployeeId == me, lastKm = c.LastOdometerKm, c.OdometerDigitCount, odometerDisplayType = c.OdometerDisplayType.ToString(),
            };
        }).ToList();
    }

    public async Task<VehicleCustody?> OpenAsync(Guid vehicleId, CancellationToken ct) =>
        await db.VehicleCustodies.Where(c => c.VehicleId == vehicleId && c.ReturnedUtc == null).OrderByDescending(c => c.TakenUtc).FirstOrDefaultAsync(ct);

    /// <summary>Take the car (photo of the odometer). Ends the last person's period at this reading.</summary>
    public async Task<string> TakeAsync(Guid vehicleId, Guid me, double km, Stream? photo, double? lat, double? lng, CancellationToken ct)
    {
        var car = await db.Vehicles.FirstOrDefaultAsync(v => v.Id == vehicleId && v.IsActive, ct) ?? throw new KeyNotFoundException("The car was not found.");
        if (!IsTarahum(car)) throw new InvalidOperationException("Only Tarahum cars are taken and returned.");
        Check(car, km);
        var now = DateTime.UtcNow;
        var reading = await ReadingAsync(car, me, km, photo, lat, lng, ct);
        var open = await OpenAsync(vehicleId, ct);
        var myName = await db.Employees.AsNoTracking().Where(e => e.Id == me).Select(e => e.FullName).FirstOrDefaultAsync(ct);
        if (open is not null)
        {
            if (open.EmployeeId == me) return "You already have this car.";
            open.ReturnedUtc = now; open.ReturnedKm = km; open.ReturnedReadingId = reading.Id; open.ClosedByNextTaker = true; open.UpdatedUtc = now;
            audit.Notify(open.EmployeeId, null, "Car taken", $"{myName} took {car.PlateNumber} at {km:N0} km. Your period with the car ended there.", "/");
        }
        db.VehicleCustodies.Add(new VehicleCustody { VehicleId = car.Id, EmployeeId = me, TakenUtc = now, TakenKm = km, TakenReadingId = reading.Id });
        if (car.EmployeeId != me && open?.EmployeeId != car.EmployeeId)
            audit.Notify(car.EmployeeId, null, "Your Tarahum car was taken", $"{myName} took {car.PlateNumber} at {km:N0} km.", "/");
        car.LastOdometerKm = Math.Max(car.LastOdometerKm ?? 0, km); car.UpdatedUtc = now;
        audit.Log(me, "CarTaken", nameof(Vehicle), car.Id, $"{car.PlateNumber} at {km:N0} km");
        await db.SaveChangesAsync(ct);
        return $"You have {car.PlateNumber} now (from {km:N0} km). Record your Tarahum trips; other km are personal.";
    }

    public async Task<string> ReturnAsync(Guid vehicleId, Guid me, double km, Stream? photo, double? lat, double? lng, CancellationToken ct)
    {
        var car = await db.Vehicles.FirstOrDefaultAsync(v => v.Id == vehicleId, ct) ?? throw new KeyNotFoundException("The car was not found.");
        var open = await OpenAsync(vehicleId, ct);
        if (open is null || open.EmployeeId != me) throw new InvalidOperationException("You don't have this car.");
        Check(car, km, open.TakenKm);
        var reading = await ReadingAsync(car, me, km, photo, lat, lng, ct);
        open.ReturnedUtc = DateTime.UtcNow; open.ReturnedKm = km; open.ReturnedReadingId = reading.Id; open.UpdatedUtc = DateTime.UtcNow;
        car.LastOdometerKm = Math.Max(car.LastOdometerKm ?? 0, km);
        audit.Log(me, "CarReturned", nameof(Vehicle), car.Id, $"{car.PlateNumber} at {km:N0} km ({km - open.TakenKm:N0} km)");
        await db.SaveChangesAsync(ct);
        return $"Returned {car.PlateNumber} at {km:N0} km. You drove {km - open.TakenKm:N0} km with it.";
    }

    private static void Check(Vehicle car, double km, double? from = null)
    {
        if (km <= 0) throw new InvalidOperationException("Type the odometer reading.");
        var min = from ?? car.LastOdometerKm ?? 0;
        if (min > 0 && km < min - 1) throw new InvalidOperationException($"{km:N0} km is less than the last reading ({min:N0} km). Check the number.");
        if (min > 0 && km > min + 5000) throw new InvalidOperationException($"{km:N0} km is {km - min:N0} km more than the last reading ({min:N0} km). Check the number.");
    }

    private async Task<OdometerReading> ReadingAsync(Vehicle car, Guid me, double km, Stream? photo, double? lat, double? lng, CancellationToken ct)
    {
        var r = new OdometerReading { Id = Guid.NewGuid(), EmployeeId = me, VehicleId = car.Id, Kind = OdometerReadingKind.Manual, CapturedUtc = DateTime.UtcNow,
            Lat = lat, Lng = lng, ConfirmedValueKm = km };
        if (photo is not null) r.PhotoPath = (await files.SaveAsync("odometer", r.Id, photo)).path;
        db.OdometerReadings.Add(r);
        return r;
    }

    // ------------------------------------------------------------------ periods and statements
    public record Period(Guid EmployeeId, DateTime FromUtc, DateTime? ToUtc, double? FromKm, double? ToKm, bool Assumed);

    /// <summary>Who had the car when, since the fuel rules started. Assigned car: gaps belong to the main user ("assumed").
    /// Pool car: gaps stay empty (unassigned).</summary>
    public async Task<(List<Period> periods, List<(DateTime from, DateTime to, double km)> unassigned)> PeriodsAsync(Vehicle car, DateTime start, CancellationToken ct)
    {
        var rows = await db.VehicleCustodies.AsNoTracking().Where(c => c.VehicleId == car.Id && (c.ReturnedUtc == null || c.ReturnedUtc > start))
            .OrderBy(c => c.TakenUtc).ToListAsync(ct);
        var reads = await KmLineAsync(car.Id, start, ct);
        double? KmAt(DateTime t) => reads.Where(r => r.utc <= t.AddMinutes(1)).Select(r => (double?)r.km).LastOrDefault() ?? reads.Select(r => (double?)r.km).FirstOrDefault();
        var periods = new List<Period>();
        var gaps = new List<(DateTime, DateTime, double)>();
        var cursor = start;
        foreach (var c in rows)
        {
            var from = c.TakenUtc < start ? start : c.TakenUtc;
            if (from > cursor.AddMinutes(5)) AddGap(cursor, from);
            periods.Add(new Period(c.EmployeeId, from, c.ReturnedUtc, c.TakenUtc < start ? KmAt(start) : c.TakenKm, c.ReturnedKm, false));
            cursor = c.ReturnedUtc ?? DateTime.MaxValue;
        }
        if (cursor < DateTime.UtcNow.AddMinutes(-5)) AddGap(cursor, DateTime.UtcNow);
        return (periods, gaps);

        void AddGap(DateTime a, DateTime b)
        {
            var ka = KmAt(a); var kb = reads.Where(r => r.utc <= b).Select(r => (double?)r.km).LastOrDefault();
            var km = ka is double x && kb is double y ? Math.Max(0, y - x) : 0;
            if (car.Ownership == "TarahumAssigned" && car.EmployeeId is Guid mu) periods.Add(new Period(mu, a, b == DateTime.UtcNow ? null : b, ka, b == DateTime.UtcNow ? null : kb, true));
            else if (km > 0.5) gaps.Add((a, b, km));
        }
    }

    /// <summary>Every odometer figure of the car (photos and fuel bills), cleaned of mis-reads.</summary>
    private async Task<List<(DateTime utc, double km)>> KmLineAsync(Guid carId, DateTime start, CancellationToken ct)
    {
        var a = await db.OdometerReadings.AsNoTracking().Where(r => r.VehicleId == carId && r.CapturedUtc >= start.AddDays(-30) && r.ConfirmedValueKm > 0)
            .Select(r => new { Utc = r.CapturedUtc, Km = r.ConfirmedValueKm }).ToListAsync(ct);
        var b = await db.FuelReceipts.AsNoTracking().Where(r => r.VehicleId == carId && r.ReceiptUtc >= start.AddDays(-30) && r.OdometerKm != null && r.Status != ReceiptStatus.Rejected)
            .Select(r => new { Utc = r.ReceiptUtc, Km = r.OdometerKm!.Value }).ToListAsync(ct);
        var all = a.Concat(b).OrderBy(x => x.Utc).Select(x => (x.Utc, x.Km)).ToList();
        var outp = new List<(DateTime, double)>();
        foreach (var x in all)
        {
            if (outp.Count > 0 && (x.Km < outp[^1].Item2 - 1 || x.Km > outp[^1].Item2 + Math.Max(2000, (x.Utc - outp[^1].Item1).TotalDays * 1500))) continue;
            outp.Add(x);
        }
        return outp;
    }

    /// <summary>The fuel statement of one person for the Tarahum cars they had (all their periods together).</summary>
    public async Task<FuelStatementService.Statement?> StatementAsync(Guid employeeId, CancellationToken ct)
    {
        var start = await statements.RulesStartAsync(ct);
        var carIds = await db.VehicleCustodies.AsNoTracking().Where(c => c.EmployeeId == employeeId && (c.ReturnedUtc == null || c.ReturnedUtc > start)).Select(c => c.VehicleId)
            .Union(db.Vehicles.AsNoTracking().Where(v => v.EmployeeId == employeeId && v.Ownership == "TarahumAssigned" && v.IsActive).Select(v => v.Id)).Distinct().ToListAsync(ct);
        if (carIds.Count == 0) return null;
        double driven = 0, work = 0, own = 0, l100 = 9; double tank = 60; var plates = new List<string>(); string rateSource = "provisional";
        DateTime? firstUtc = null, lastUtc = null;
        decimal price = 0;
        foreach (var id in carIds)
        {
            var car = await db.Vehicles.AsNoTracking().FirstAsync(v => v.Id == id, ct);
            var (periods, _) = await PeriodsAsync(car, start, ct);
            var mine = periods.Where(p => p.EmployeeId == employeeId).ToList();
            if (mine.Count == 0) continue;
            var reads = await KmLineAsync(car.Id, start, ct);
            plates.Add(car.PlateNumber);
            l100 = FuelCalculator.EffectiveLPer100Km(car); tank = car.TankCapacityLitres;
            rateSource = car.MeasuredLPer100Km != null ? "measured" : car.LearnedLPer100Km != null ? "full tank" : "provisional";
            foreach (var p in mine)
            {
                var to = p.ToUtc ?? DateTime.UtcNow;
                var fromKm = p.FromKm ?? reads.Where(r => r.utc >= p.FromUtc).Select(r => (double?)r.km).FirstOrDefault();
                var toKm = p.ToKm ?? reads.Where(r => r.utc <= to).Select(r => (double?)r.km).LastOrDefault();
                if (fromKm is double fk && toKm is double tk && tk > fk) driven += tk - fk;
                work += await db.Trips.AsNoTracking().Where(t => t.VehicleId == car.Id && t.EmployeeId == employeeId && !t.IsPersonal && t.StartUtc >= p.FromUtc.AddMinutes(-2) && t.StartUtc < to
                        && (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded)).SumAsync(t => (double?)(t.OfficialKm ?? t.FinalDistanceKm ?? 0), ct) ?? 0;
                own += await db.FuelReceipts.AsNoTracking().Where(r => r.VehicleId == car.Id && r.EmployeeId == employeeId && r.IsPersonal && r.ReceiptUtc >= p.FromUtc && r.ReceiptUtc < to
                        && r.Status != ReceiptStatus.Rejected).SumAsync(r => (double?)r.Litres, ct) ?? 0;
                firstUtc = firstUtc is null || p.FromUtc < firstUtc ? p.FromUtc : firstUtc;
                lastUtc = lastUtc is null || to > lastUtc ? to : lastUtc;
            }
            price = price == 0 ? await prices.GetAsync(DateTime.UtcNow, car.FuelGrade) ?? 2.9m : price;
        }
        if (plates.Count == 0) return null;
        var settled = await db.FuelSettlements.AsNoTracking().Where(x => x.EmployeeId == employeeId && x.Utc >= start && carIds.Contains(x.VehicleId))
            .SumAsync(x => (double?)x.Litres, ct) ?? 0;
        // card fuel is checked for the car as a whole (the car report), not per person
        var res = FuelStatement.Compute(new FuelStatementInput(start, 0, driven, lastUtc, work, l100, rateSource, 0, own, settled, tank, price));
        var lines = FuelStatementService.Lines(res);
        lines.Insert(0, $"Tarahum car{(plates.Count > 1 ? "s" : "")} {string.Join(", ", plates)}: your km while you had {(plates.Count > 1 ? "them" : "it")}. Home ↔ office is personal.");
        return new FuelStatementService.Statement(res, carIds[0], string.Join(", ", plates), start, firstUtc, 0, driven, lastUtc, lines);
    }

    /// <summary>The car as a whole: who drove how much, km nobody holds, and card fuel against what all the km needed.</summary>
    public async Task<object> CarReportAsync(Guid vehicleId, CancellationToken ct)
    {
        var car = await db.Vehicles.AsNoTracking().FirstAsync(v => v.Id == vehicleId, ct);
        var start = await statements.RulesStartAsync(ct);
        var (periods, gaps) = await PeriodsAsync(car, start, ct);
        var reads = await KmLineAsync(car.Id, start, ct);
        var names = await db.Employees.AsNoTracking().ToDictionaryAsync(e => e.Id, e => e.FullName, ct);
        var l100 = FuelCalculator.EffectiveLPer100Km(car);
        var rows = new List<object>();
        double total = 0;
        foreach (var p in periods.OrderBy(p => p.FromUtc))
        {
            var to = p.ToUtc ?? DateTime.UtcNow;
            var fromKm = p.FromKm ?? reads.Where(r => r.utc >= p.FromUtc).Select(r => (double?)r.km).FirstOrDefault();
            var toKm = p.ToKm ?? reads.Where(r => r.utc <= to).Select(r => (double?)r.km).LastOrDefault();
            var km = fromKm is double a && toKm is double b ? Math.Max(0, b - a) : 0;
            var work = await db.Trips.AsNoTracking().Where(t => t.VehicleId == car.Id && t.EmployeeId == p.EmployeeId && !t.IsPersonal && t.StartUtc >= p.FromUtc.AddMinutes(-2) && t.StartUtc < to
                    && (t.Status == TripStatus.Completed || t.Status == TripStatus.AutoEnded)).SumAsync(t => (double?)(t.OfficialKm ?? t.FinalDistanceKm ?? 0), ct) ?? 0;
            total += km;
            rows.Add(new { employeeId = p.EmployeeId, employee = names.GetValueOrDefault(p.EmployeeId), fromUtc = p.FromUtc, toUtc = p.ToUtc, fromKm, toKm,
                km = Math.Round(km, 1), workKm = Math.Round(Math.Min(work, km), 1), personalKm = Math.Round(Math.Max(0, km - work), 1), assumed = p.Assumed });
        }
        var gapKm = gaps.Sum(g => g.km);
        total += gapKm;
        var card = await db.FuelReceipts.AsNoTracking().Where(r => r.VehicleId == car.Id && r.ReceiptUtc >= start && !r.IsPersonal && r.Status != ReceiptStatus.Rejected)
            .Select(r => new { r.Litres, r.TotalAed }).ToListAsync(ct);
        var ownL = await db.FuelReceipts.AsNoTracking().Where(r => r.VehicleId == car.Id && r.ReceiptUtc >= start && r.IsPersonal && r.Status != ReceiptStatus.Rejected).SumAsync(r => (double?)r.Litres, ct) ?? 0;
        var needed = total * l100 / 100;
        var cardL = card.Sum(c => c.Litres);
        var unexplained = Math.Max(0, cardL + ownL - needed - car.TankCapacityLitres);
        return new
        {
            car = new { car.Id, plate = car.PlateNumber, car.Make, car.Model, ownership = car.Ownership, mainUser = car.EmployeeId is Guid mid ? names.GetValueOrDefault(mid) : null, car.RegisteredOwner },
            fromUtc = start, periods = rows,
            unassigned = gaps.Select(g => new { fromUtc = g.from, toUtc = g.to, km = Math.Round(g.km, 1) }), unassignedKm = Math.Round(gapKm, 1),
            totalKm = Math.Round(total, 1), lPer100Km = Math.Round(l100, 2), neededLitres = Math.Round(needed, 1), cardLitres = Math.Round(cardL, 1),
            cardAed = card.Sum(c => c.TotalAed), ownLitres = Math.Round(ownL, 1), unexplainedLitres = Math.Round(unexplained, 1),
        };
    }
}
