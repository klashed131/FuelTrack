using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>
/// Sample drivers, cars, cards, trips, bills and top-up requests so the dashboard can be tried
/// before the mobile app exists. Everything is marked with employee numbers starting "DEMO-"
/// and can be removed completely with one call.
/// </summary>
public class DemoDataService(AppDbContext db, IPasswordHasher<Employee> hasher, TripProcessor trips,
    ReceiptProcessor receipts, TopUpService topUps, AuditService audit)
{
    public const string Prefix = "DEMO-";
    private const string DemoPassword = "Demo@1234";

    // Office: Business Bay, Dubai
    private static readonly (double lat, double lng, string name) Office = (25.1850, 55.2650, "Head Office, Business Bay");

    private static readonly (double lat, double lng, string name)[] Places =
    {
        (25.0118, 55.0619, "Jebel Ali Free Zone"),
        (24.9857, 55.1747, "Dubai Investments Park"),
        (25.2697, 55.3095, "Deira, Port Saeed"),
        (25.1214, 55.3773, "Dubai Silicon Oasis"),
        (25.1412, 55.2269, "Al Quoz Industrial 3"),
        (25.3463, 55.4209, "Sharjah, Al Nahda"),
        (25.0657, 55.1713, "Dubai Marina office"),
        (25.2285, 55.2867, "DIFC client meeting"),
        (25.2532, 55.3657, "Dubai Airport Free Zone"),
        (25.1124, 55.1390, "Al Barsha supplier"),
    };

    private static readonly string[] Stations = { "ENOC Al Quoz", "ENOC Sheikh Zayed Rd", "ENOC Business Bay", "ENOC Al Khail Rd", "EPPCO Al Barsha" };

    public async Task<bool> ExistsAsync() => await db.Employees.AnyAsync(e => e.EmployeeNo.StartsWith(Prefix));

    public async Task<string> CreateAsync(Guid actorId, CancellationToken ct = default)
    {
        if (await ExistsAsync()) return "Demo data already exists. Remove it first to create it again.";
        var rnd = new Random(2026);

        var manager = NewEmployee("M01", "Khalid Al Mansoori", "Operations", UserRole.Manager, null, false);
        db.Employees.Add(manager);
        db.Employees.Add(NewEmployee("PM1", "Mariam Saeed", "Procurement", UserRole.ProcurementManager, null, false));
        db.Employees.Add(NewEmployee("P01", "Ravi Kumar", "Procurement", UserRole.Procurement, null, false));

        // name, dept, make, model, grade, tank, L/100, profile
        var people = new (string no, string name, string dept, string make, string model, FuelGrade grade, double tank, double l100, string profile)[]
        {
            ("001", "Ahmed Khan",        "Sales",      "Toyota",     "Corolla",      FuelGrade.Special95, 50, 6.5,  "clean"),
            ("002", "Sara Mathew",       "Sales",      "Nissan",     "Sunny",        FuelGrade.Special95, 41, 6.0,  "overspend"),
            ("003", "Rashid Al Hammadi", "Projects",   "Mitsubishi", "Pajero",       FuelGrade.Special95, 88, 11.5, "mismatch"),
            ("004", "Priya Nair",        "Admin",      "Hyundai",    "Elantra",      FuelGrade.Special95, 47, 7.0,  "clean"),
            ("005", "Omar Farouk",       "Projects",   "Toyota",     "Land Cruiser", FuelGrade.Super98,   93, 14.0, "weekend"),
            ("006", "John D'Souza",      "Logistics",  "Kia",        "Picanto",      FuelGrade.EPlus91,   35, 5.5,  "duplicate"),
        };

        var nowLocal = DateTime.UtcNow.AddHours(4);
        var monthStartLocal = new DateTime(nowLocal.Year, nowLocal.Month, 1);
        var lastDayLocal = nowLocal.Date.AddDays(-1);
        if (lastDayLocal < monthStartLocal) lastDayLocal = monthStartLocal; // first day of month: still make one day of data

        var allTrips = new List<Trip>();
        var allReceipts = new List<FuelReceipt>();
        var created = new List<(Employee emp, FuelCard card, string profile)>();

        foreach (var p in people)
        {
            var emp = NewEmployee(p.no, p.name, p.dept, UserRole.Employee, manager.Id, true);
            db.Employees.Add(emp);

            var car = new Vehicle
            {
                EmployeeId = emp.Id, PlateNumber = $"DXB {(char)('A' + rnd.Next(0, 26))} {rnd.Next(10000, 99999)}",
                Make = p.make, Model = p.model, Year = rnd.Next(2017, 2025), FuelGrade = p.grade,
                TankCapacityLitres = p.tank, RatedLPer100Km = p.l100, CityFactor = 1.15,
                OdometerDisplayType = OdometerDisplayType.DigitalTft, OdometerDigitCount = 6,
                OdoRegionX = 0.35, OdoRegionY = 0.55, OdoRegionW = 0.3, OdoRegionH = 0.08
            };
            db.Vehicles.Add(car);

            var card = new FuelCard { CardLast4 = rnd.Next(1000, 9999).ToString(), Label = $"ENOC card — {p.name}", AssignedEmployeeId = emp.Id };
            db.FuelCards.Add(card);
            db.CardTopUps.Add(new CardTopUp
            {
                FuelCardId = card.Id, EmployeeId = emp.Id, AmountAed = 500m,
                TopUpUtc = monthStartLocal.AddHours(8).AddHours(-4), RecordedById = actorId, Notes = "Demo: monthly load"
            });
            created.Add((emp, card, p.profile));

            // ---- Trips ----
            double odo = rnd.Next(25000, 140000);
            double litresSinceFill = 0;
            int tripNo = 0;
            for (var day = monthStartLocal; day <= lastDayLocal; day = day.AddDays(1))
            {
                var isWeekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
                if (isWeekend && !(p.profile == "weekend" && day.DayOfWeek == DayOfWeek.Saturday && tripNo > 0)) continue;

                var tripsToday = isWeekend ? 1 : rnd.Next(1, 3);
                var startHour = 9.0 + rnd.NextDouble();
                for (int k = 0; k < tripsToday; k++)
                {
                    tripNo++;
                    var dest = Places[rnd.Next(Places.Length)];
                    var startLocal = day.AddHours(startHour);
                    var trip = BuildTrip(emp.Id, car, dest, startLocal.AddHours(-4), rnd, ref odo,
                        plantGap: p.profile == "mismatch" && tripNo == 3,
                        plantOdoMismatch: p.profile == "mismatch" && tripNo == 5,
                        editReading: p.profile == "mismatch" && tripNo == 5);
                    trip.Purpose = PurposeFor(rnd);
                    trip.ClientOrProject = dest.name;
                    allTrips.Add(trip);
                    litresSinceFill += (trip.EndOdometerKm!.Value - trip.StartOdometerKm!.Value) * p.l100 * 1.15 / 100;
                    startHour = (trip.EndUtc!.Value.AddHours(4) - day).TotalHours + 0.5;

                    // Fill up when about 60–80% of a tank has been used
                    if (litresSinceFill >= p.tank * (0.6 + rnd.NextDouble() * 0.2))
                    {
                        var fillUtc = trip.EndUtc.Value.AddMinutes(25);
                        allReceipts.Add(NewReceipt(emp.Id, car, card.Id, fillUtc, litresSinceFill * (0.97 + rnd.NextDouble() * 0.06), odo, car.FuelGrade, rnd));
                        litresSinceFill = 0;
                    }
                }
            }
            car.LastOdometerKm = odo;

            // ---- Planted findings ----
            var lastUtc = lastDayLocal.AddHours(17).AddHours(-4);
            switch (p.profile)
            {
                case "overspend":
                    // a fill bigger than the tank + extra fuel with no matching trips
                    allReceipts.Add(NewReceipt(emp.Id, car, card.Id, lastUtc.AddDays(-2), 62, odo, car.FuelGrade, rnd));
                    allReceipts.Add(NewReceipt(emp.Id, car, card.Id, lastUtc.AddDays(-1), 38, odo, car.FuelGrade, rnd));
                    break;
                case "weekend":
                    allReceipts.Add(NewReceipt(emp.Id, car, card.Id, lastUtc.AddDays(-1), 70, odo, FuelGrade.Super98, rnd, overridePrice: 3.40m));
                    break;
                case "duplicate":
                    var first = allReceipts.LastOrDefault(r => r.EmployeeId == emp.Id)
                                ?? NewReceipt(emp.Id, car, card.Id, lastUtc.AddDays(-3), 24, odo, car.FuelGrade, rnd);
                    if (!allReceipts.Contains(first)) allReceipts.Add(first);
                    var dup = NewReceipt(emp.Id, car, card.Id, first.ReceiptUtc.AddHours(26), first.Litres, odo, car.FuelGrade, rnd);
                    dup.ReceiptNumber = first.ReceiptNumber; dup.StationName = first.StationName; dup.TotalAed = first.TotalAed;
                    allReceipts.Add(dup);
                    break;
            }
        }

        db.Trips.AddRange(allTrips);
        db.FuelReceipts.AddRange(allReceipts);
        await db.SaveChangesAsync(ct);

        foreach (var t in allTrips) await trips.ProcessAsync(t, ct);
        await db.SaveChangesAsync(ct);
        foreach (var r in allReceipts) await receipts.ProcessAsync(r, ct);
        await db.SaveChangesAsync(ct);

        // ---- Top-up requests ----
        foreach (var (emp, card, profile) in created)
        {
            if (profile is "clean" && emp.EmployeeNo.EndsWith("001"))
                await topUps.SubmitAsync(emp.Id, card, 500m, null, null, ct);
            if (profile is "overspend")
                await topUps.SubmitAsync(emp.Id, card, 500m,
                    "Had three urgent client visits to Jebel Ali and forgot to start the trip in the app twice. Also filled a jerry can for the site generator on the manager's request.", null, ct);
            if (profile is "weekend")
                await topUps.SubmitAsync(emp.Id, card, 500m, null, null, ct);
        }

        audit.Log(actorId, "DemoDataCreated", "Demo", null, $"{allTrips.Count} trips, {allReceipts.Count} receipts");
        await db.SaveChangesAsync(ct);
        return $"Created 9 demo staff (password {DemoPassword}), {allTrips.Count} trips and {allReceipts.Count} fuel bills.";
    }

    public async Task<string> RemoveAsync(Guid actorId, CancellationToken ct = default)
    {
        var empIds = await db.Employees.Where(e => e.EmployeeNo.StartsWith(Prefix)).Select(e => e.Id).ToListAsync(ct);
        if (empIds.Count == 0) return "There is no demo data.";

        var tripIds = await db.Trips.Where(t => empIds.Contains(t.EmployeeId)).Select(t => t.Id).ToListAsync(ct);
        var cardIds = await db.FuelCards.Where(c => c.AssignedEmployeeId != null && empIds.Contains(c.AssignedEmployeeId.Value)).Select(c => c.Id).ToListAsync(ct);
        var topUpIds = await db.TopUpRequests.Where(t => empIds.Contains(t.EmployeeId)).Select(t => t.Id).ToListAsync(ct);

        await db.GpsPoints.Where(p => tripIds.Contains(p.TripId)).ExecuteDeleteAsync(ct);
        await db.TripStops.Where(s => tripIds.Contains(s.TripId)).ExecuteDeleteAsync(ct);
        await db.Flags.Where(f => empIds.Contains(f.EmployeeId)).ExecuteDeleteAsync(ct);
        await db.OdometerReadings.Where(r => empIds.Contains(r.EmployeeId)).ExecuteDeleteAsync(ct);
        await db.Trips.Where(t => empIds.Contains(t.EmployeeId)).ExecuteDeleteAsync(ct);
        await db.FuelReceipts.Where(r => empIds.Contains(r.EmployeeId)).ExecuteDeleteAsync(ct);
        await db.CardTopUps.Where(t => empIds.Contains(t.EmployeeId) || cardIds.Contains(t.FuelCardId)).ExecuteDeleteAsync(ct);
        await db.TopUpRequests.Where(t => empIds.Contains(t.EmployeeId)).ExecuteDeleteAsync(ct);
        var topUpLinks = topUpIds.Select(id => $"/topups/{id}").ToList();
        await db.Notifications.Where(n => (n.RecipientId != null && empIds.Contains(n.RecipientId.Value)) ||
                                          (n.Link != null && topUpLinks.Contains(n.Link))).ExecuteDeleteAsync(ct);
        await db.FuelCards.Where(c => cardIds.Contains(c.Id)).ExecuteDeleteAsync(ct);
        await db.Vehicles.Where(v => v.EmployeeId != null && empIds.Contains(v.EmployeeId.Value)).ExecuteDeleteAsync(ct);
        await db.DeviceSyncs.Where(d => empIds.Contains(d.EmployeeId)).ExecuteDeleteAsync(ct);
        await db.Employees.Where(e => empIds.Contains(e.Id) && e.ManagerId != null).ExecuteDeleteAsync(ct);
        await db.Employees.Where(e => empIds.Contains(e.Id)).ExecuteDeleteAsync(ct);

        audit.Log(actorId, "DemoDataRemoved", "Demo", null, $"{empIds.Count} staff, {tripIds.Count} trips");
        await db.SaveChangesAsync(ct);
        return $"Removed all demo data ({empIds.Count} staff, {tripIds.Count} trips).";
    }

    // ------------------------------------------------------------------

    private Employee NewEmployee(string no, string name, string dept, UserRole role, Guid? managerId, bool driver)
    {
        var e = new Employee
        {
            EmployeeNo = Prefix + no, FullName = name, Department = dept, Role = role, ManagerId = managerId,
            IsDriver = driver, MustChangePassword = false,
            Email = name.ToLowerInvariant().Replace(" ", ".").Replace("'", "") + "@demo.local"
        };
        e.PasswordHash = hasher.HashPassword(e, DemoPassword);
        return e;
    }

    private Trip BuildTrip(Guid empId, Vehicle car, (double lat, double lng, string name) dest, DateTime startUtc, Random rnd,
        ref double odo, bool plantGap, bool plantOdoMismatch, bool editReading)
    {
        var trip = new Trip
        {
            EmployeeId = empId, VehicleId = car.Id, Status = TripStatus.Completed, StartUtc = startUtc,
            StartLat = Office.lat, StartLng = Office.lng, StartPlace = Office.name,
            EndLat = Office.lat, EndLng = Office.lng, EndPlace = Office.name
        };

        var points = new List<GpsPoint>();
        var t = startUtc;
        Leg(points, trip.Id, Office.lat, Office.lng, dest.lat, dest.lng, ref t, rnd, plantGap);
        var arrived = t;
        // parked at destination: a few points with small jitter
        var dwell = rnd.Next(25, 75);
        for (int i = 0; i < dwell; i += 3)
        {
            t = t.AddMinutes(3);
            points.Add(new GpsPoint { TripId = trip.Id, TimestampUtc = t, Lat = dest.lat + Jit(rnd, 0.00003), Lng = dest.lng + Jit(rnd, 0.00003), AccuracyM = 12, SpeedKmh = 0 });
        }
        var left = t;
        Leg(points, trip.Id, dest.lat, dest.lng, Office.lat, Office.lng, ref t, rnd, false);
        trip.EndUtc = t;
        trip.Stops.Add(new TripStop { TripId = trip.Id, Lat = dest.lat, Lng = dest.lng, PlaceName = dest.name, ArrivedUtc = arrived, LeftUtc = left });
        db.GpsPoints.AddRange(points);

        var gpsKm = GeoMath.AnalyseTrack(points.Select(p => new TrackPoint(p.TimestampUtc, p.Lat, p.Lng, p.AccuracyM)), 3).DistanceKm;
        var driven = plantOdoMismatch ? gpsKm * 1.45 : gpsKm * (0.98 + rnd.NextDouble() * 0.05);
        var startOdo = Math.Round(odo);
        var endOdo = Math.Round(odo + driven);
        odo = endOdo;

        var r1 = new OdometerReading
        {
            EmployeeId = empId, VehicleId = car.Id, TripId = trip.Id, Kind = OdometerReadingKind.TripStart, CapturedUtc = startUtc.AddMinutes(-1),
            Lat = Office.lat, Lng = Office.lng, OcrValueKm = startOdo, OcrConfidence = OcrConfidenceLevel.High, ConfirmedValueKm = startOdo
        };
        var r2 = new OdometerReading
        {
            EmployeeId = empId, VehicleId = car.Id, TripId = trip.Id, Kind = OdometerReadingKind.TripEnd, CapturedUtc = t.AddMinutes(1),
            Lat = Office.lat, Lng = Office.lng, OcrValueKm = editReading ? endOdo - 30 : endOdo,
            OcrConfidence = editReading ? OcrConfidenceLevel.Low : OcrConfidenceLevel.High, ConfirmedValueKm = endOdo, WasEdited = editReading
        };
        db.OdometerReadings.AddRange(r1, r2);
        trip.StartOdometerReadingId = r1.Id; trip.EndOdometerReadingId = r2.Id;
        trip.StartOdometerKm = startOdo; trip.EndOdometerKm = endOdo;
        return trip;
    }

    /// <summary>Drives from A to B with points every 20 s at city speeds, following a slightly bent path.</summary>
    private static void Leg(List<GpsPoint> pts, Guid tripId, double lat1, double lng1, double lat2, double lng2, ref DateTime t, Random rnd, bool gap)
    {
        var km = GeoMath.HaversineKm(lat1, lng1, lat2, lng2);
        var speed = 45 + rnd.NextDouble() * 25;               // km/h average
        var steps = Math.Max(4, (int)(km / speed * 3600 / 20)); // every 20 s
        // bend the route a little (roads are not straight lines)
        var bendLat = (lng2 - lng1) * 0.08 * (rnd.NextDouble() - 0.5);
        var bendLng = (lat1 - lat2) * 0.08 * (rnd.NextDouble() - 0.5);
        for (int i = 1; i <= steps; i++)
        {
            var f = (double)i / steps;
            var arc = Math.Sin(f * Math.PI);
            t = t.AddSeconds(20);
            if (gap && f > 0.35 && f < 0.6) continue; // GPS off for part of the drive
            pts.Add(new GpsPoint
            {
                TripId = tripId, TimestampUtc = t,
                Lat = lat1 + (lat2 - lat1) * f + bendLat * arc + Jit(rnd, 0.00005),
                Lng = lng1 + (lng2 - lng1) * f + bendLng * arc + Jit(rnd, 0.00005),
                AccuracyM = 6 + rnd.Next(0, 8), SpeedKmh = Math.Round(speed + Jit(rnd, 10), 1)
            });
        }
    }

    private FuelReceipt NewReceipt(Guid empId, Vehicle car, Guid cardId, DateTime utc, double litres, double odo, FuelGrade grade, Random rnd, decimal? overridePrice = null)
    {
        var price = overridePrice ?? grade switch
        {
            FuelGrade.Super98 => 3.28m, FuelGrade.EPlus91 => 3.09m, FuelGrade.Diesel => 4.24m, _ => 3.16m
        };
        litres = Math.Round(litres, 2);
        return new FuelReceipt
        {
            EmployeeId = empId, VehicleId = car.Id, FuelCardId = cardId, ReceiptUtc = utc,
            ReceiptNumber = rnd.Next(100000, 999999).ToString(), StationName = Stations[rnd.Next(Stations.Length)],
            FuelGrade = grade, Litres = litres, PricePerLitre = price, TotalAed = Math.Round((decimal)litres * price, 2),
            IsFullTank = true, OdometerKm = Math.Round(odo), UploadLat = Office.lat, UploadLng = Office.lng
        };
    }

    private static string PurposeFor(Random rnd) =>
        new[] { "Client meeting", "Site visit", "Document delivery", "Supplier pickup", "Bank / government errand", "Installation follow-up" }[rnd.Next(6)];

    private static double Jit(Random rnd, double amount) => (rnd.NextDouble() - 0.5) * 2 * amount;
}
