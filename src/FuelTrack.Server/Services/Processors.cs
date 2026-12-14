using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Rules;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>Calculates distance, fuel and cost for a finished trip and raises its flags.</summary>
public class TripProcessor(AppDbContext db, PriceService prices, SettingsService settings, RouteService routes, AuditService audit)
{
    public async Task<List<Flag>> ProcessAsync(Trip trip, CancellationToken ct = default)
    {
        if (trip.Status is TripStatus.Active or TripStatus.Cancelled) return new();
        var s = await settings.GetAsync();
        var vehicle = await db.Vehicles.FirstAsync(v => v.Id == trip.VehicleId, ct);

        // 1. GPS track
        var pts = await db.GpsPoints.AsNoTracking().Where(p => p.TripId == trip.Id)
            .Select(p => new TrackPoint(p.TimestampUtc, p.Lat, p.Lng, p.AccuracyM, p.IsMock)).ToListAsync(ct);
        var track = GeoMath.AnalyseTrack(pts, s.GpsGapMinutes);
        trip.GpsDistanceKm = pts.Count >= 2 ? track.DistanceKm : null;
        trip.GpsGapMinutes = track.GapMinutes;
        trip.MockLocationDetected = trip.MockLocationDetected || track.MockDetected;
        var speedRows = await db.GpsPoints.AsNoTracking().Where(p => p.TripId == trip.Id)
            .Select(p => new { p.TimestampUtc, p.SpeedKmh, p.AccuracyM }).ToListAsync(ct);
        var sp = GeoMath.Speeds(speedRows.Select(p => (p.TimestampUtc, p.SpeedKmh, p.AccuracyM)), s.SpeedLimitKmh);
        trip.MaxSpeedKmh = sp.MaxKmh;
        trip.AvgSpeedKmh = sp.AvgMovingKmh;
        trip.OverSpeedMinutes = sp.OverLimitMinutes;

        // 2. Odometer pair
        var readingIds = new[] { trip.StartOdometerReadingId, trip.EndOdometerReadingId }.Where(i => i is not null).Select(i => i!.Value).ToList();
        var readings = await db.OdometerReadings.AsNoTracking().Where(r => readingIds.Contains(r.Id)).ToListAsync(ct);
        var startR = readings.FirstOrDefault(r => r.Id == trip.StartOdometerReadingId);
        var endR = readings.FirstOrDefault(r => r.Id == trip.EndOdometerReadingId);
        if (startR is not null) trip.StartOdometerKm = startR.ConfirmedValueKm;
        if (endR is not null) trip.EndOdometerKm = endR.ConfirmedValueKm;
        trip.OdometerDistanceKm = trip.StartOdometerKm is double a && trip.EndOdometerKm is double b && b >= a ? b - a : null;

        // 3. Expected road route (if a routing server is configured)
        if (trip.ExpectedRouteKm is null && trip.EndLat is double eLat && trip.EndLng is double eLng)
        {
            var firstLeg = await routes.DrivingKmAsync(trip.StartLat, trip.StartLng, eLat, eLng, ct);
            trip.ExpectedRouteKm = firstLeg;
        }

        // 4. Distance + fuel + cost
        double? hours = trip.EndUtc is DateTime endUtc && endUtc > trip.StartUtc ? (endUtc - trip.StartUtc).TotalHours : null;
        var decision = FuelCalculator.DecideDistance(trip.GpsDistanceKm, trip.OdometerDistanceKm, s.OdometerGpsTolerancePct, s.MinOdometerGapKm,
            hours, gpsTracked: pts.Count >= 2 && !trip.IsManual);
        if (trip.IsManual && decision.FinalKm is null && trip.ManualKm is double mk)
            decision = decision with { FinalKm = mk, Source = DistanceSource.None };   // km typed by the employee
        trip.FinalDistanceKm = decision.FinalKm;
        trip.DistanceSource = decision.Source;
        var price = await prices.GetAsync(trip.StartUtc, vehicle.FuelGrade);
        if (decision.FinalKm is double km && price is decimal p)
        {
            var est = FuelCalculator.Estimate(km, FuelCalculator.EffectiveLPer100Km(vehicle), p);
            trip.LPer100KmUsed = est.LPer100Km;
            trip.EstimatedLitres = est.Litres;
            trip.FuelPriceAed = p;
            trip.EstimatedCostAed = est.CostAed;
        }
        else if (decision.FinalKm is null)
        {
            trip.EstimatedLitres = null; trip.EstimatedCostAed = null;   // no trustworthy distance: nothing is counted
        }

        // The car's current reading = the end reading of its most recent trip (not the highest ever, so one misread
        // high number does not stick and make every later reading look wrong)
        var isLatest = !await db.Trips.AsNoTracking().AnyAsync(t => t.VehicleId == trip.VehicleId && t.Id != trip.Id
            && t.StartUtc > trip.StartUtc && t.EndOdometerKm != null, ct);
        if (trip.EndOdometerKm is double end && !decision.OdometerRejected && (isLatest || vehicle.LastOdometerKm is null))
            vehicle.LastOdometerKm = end;

        // 5. Flags (re-created each time so re-syncs don't duplicate them; resolved ones are kept)
        var prevEnd = await db.Trips.AsNoTracking()
            .Where(t => t.VehicleId == trip.VehicleId && t.Id != trip.Id && t.StartUtc < trip.StartUtc && t.EndOdometerKm != null)
            .OrderByDescending(t => t.StartUtc).Select(t => t.EndOdometerKm).FirstOrDefaultAsync(ct);

        var lowest = readings.Count == 0 ? OcrConfidenceLevel.High : readings.Min(r => r.OcrConfidence);
        var results = FlagRules.CheckTrip(new TripCheckInput(trip, decision.Mismatch, decision.DifferencePct, prevEnd,
            startR?.WasEdited ?? false, endR?.WasEdited ?? false, lowest), s);
        if (decision.OdometerRejected)
        {
            var mins = hours is double h ? Math.Max(1, (int)Math.Round(h * 60)) : (int?)null;
            var why = decision.OdometerKmh is double kmh && kmh > 160
                ? $"in {mins} minutes ({kmh:N0} km/h)"
                : $"while GPS recorded {trip.GpsDistanceKm ?? 0:0.#} km";
            results.RemoveAll(f => f.Code == FlagCode.OdometerGpsMismatch);
            results.Add(new FlagResult(FlagCode.ImpossibleOdometer, FlagSeverity.Critical,
                $"The odometer readings {trip.StartOdometerKm:N0} → {trip.EndOdometerKm:N0} give {trip.OdometerDistanceKm:0.#} km {why}. " +
                (decision.Source == DistanceSource.Gps ? $"The readings must be wrong, so the GPS distance ({trip.FinalDistanceKm:0.#} km) is used." : "The readings must be wrong, so no distance or fuel is counted until they are corrected.")));
        }
        if (trip.IsManual)
        {
            // added later: no GPS checks possible; GPS-gap style findings don't apply
            results.RemoveAll(f => f.Code is FlagCode.GpsGap or FlagCode.OdometerGpsMismatch or FlagCode.LowOcrConfidence);
            results.Add(trip.Status == TripStatus.PendingApproval
                ? new FlagResult(FlagCode.ManualTrip, FlagSeverity.Warning,
                    $"Added later without GPS ({trip.FinalDistanceKm:0.#} km). Reason: {trip.ManualReason ?? "-"}. Counts as work only after the manager approves it.")
                : new FlagResult(FlagCode.ManualTrip, FlagSeverity.Info, $"Added later without GPS. Reason: {trip.ManualReason ?? "-"}."));
        }

        var flags = await ReplaceFlagsAsync(trip.EmployeeId, results, tripId: trip.Id, ct: ct);

        if (trip.ReviewStatus != ReviewStatus.Reviewed)
            trip.ReviewStatus = results.Any(f => f.Severity >= FlagSeverity.Warning) ? ReviewStatus.Flagged : ReviewStatus.Ok;
        trip.UpdatedUtc = DateTime.UtcNow;
        audit.Log(trip.EmployeeId, "TripProcessed", nameof(Trip), trip.Id, $"{trip.FinalDistanceKm:0.#} km, {trip.EstimatedCostAed:0.00} AED");
        return flags;
    }

    /// <summary>Removes this item's open auto-flags and adds the new set. Resolved/dismissed flags stay as history.</summary>
    public async Task<List<Flag>> ReplaceFlagsAsync(Guid employeeId, List<FlagResult> results,
        Guid? tripId = null, Guid? receiptId = null, CancellationToken ct = default)
    {
        var resolvedCodes = await db.Flags
            .Where(f => (tripId != null && f.TripId == tripId) || (receiptId != null && f.ReceiptId == receiptId))
            .Where(f => f.Status != FlagStatus.Open).Select(f => f.Code).ToListAsync(ct);
        var open = await db.Flags
            .Where(f => (tripId != null && f.TripId == tripId) || (receiptId != null && f.ReceiptId == receiptId))
            .Where(f => f.Status == FlagStatus.Open).ToListAsync(ct);
        db.Flags.RemoveRange(open);

        var added = results.Where(r => !resolvedCodes.Contains(r.Code)).Select(r => new Flag
        {
            EmployeeId = employeeId, TripId = tripId, ReceiptId = receiptId,
            Code = r.Code, Severity = r.Severity, Message = r.Message
        }).ToList();
        db.Flags.AddRange(added);
        return added;
    }
}

/// <summary>Checks a fuel bill and updates the car's learned consumption on full-tank fills.</summary>
public class ReceiptProcessor(AppDbContext db, PriceService prices, SettingsService settings, TripProcessor trips)
{
    public async Task<List<Flag>> ProcessAsync(FuelReceipt r, CancellationToken ct = default)
    {
        var s = await settings.GetAsync();
        var vehicle = await db.Vehicles.FirstAsync(v => v.Id == r.VehicleId, ct);
        var grade = r.FuelGrade ?? vehicle.FuelGrade;
        var official = await prices.GetExactAsync(r.ReceiptUtc, grade);

        var duplicate = await db.FuelReceipts.AsNoTracking().AnyAsync(o => o.Id != r.Id && (
            (r.ImageHash != null && o.ImageHash == r.ImageHash) ||
            (r.ReceiptNumber != null && r.ReceiptNumber != "" && o.ReceiptNumber == r.ReceiptNumber &&
             (r.ReceiptNumber.Length >= 12 || o.StationName == r.StationName))), ct);   // long ENOC sale numbers are unique everywhere

        // Fuel is often bought before or after the trips it is used for
        var from = r.ReceiptUtc.AddDays(-10);
        var until = r.ReceiptUtc.AddDays(3);
        var tripsAround = await db.Trips.AsNoTracking().CountAsync(t =>
            t.EmployeeId == r.EmployeeId && t.StartUtc >= from && t.StartUtc <= until &&
            t.Status != TripStatus.Cancelled, ct);

        // In the first 2 days of a month, a bill at last month's price is normal (prices change at midnight)
        decimal? prevPrice = null;
        if (r.ReceiptUtc.AddHours(4).Day <= 2)
            prevPrice = await prices.GetExactAsync(r.ReceiptUtc.AddHours(4).AddDays(-3).AddHours(-4), grade);

        var results = FlagRules.CheckReceipt(new ReceiptCheckInput(r, vehicle, official, duplicate, tripsAround, prevPrice), s);
        // Compare what was submitted with what the receipt photo says (OCR text from the phone)
        var read = FuelTrack.Core.Ocr.ReceiptText.Read(r.OcrRawText);
        if (read.TotalAed is decimal ocrTotal && Math.Abs(ocrTotal - r.TotalAed) > Math.Max(1m, s.MinVarianceAed / 10m))
            results.Add(new FlagResult(FlagCode.ReceiptEdited, FlagSeverity.Warning,
                $"The receipt photo shows {ocrTotal:0.00} AED but {r.TotalAed:0.00} AED was submitted."));
        else if (r.WasEdited)
            results.Add(new FlagResult(FlagCode.ReceiptEdited, FlagSeverity.Info, "Receipt details were corrected by hand (photo kept for checking)."));

        // The receipt is for another vehicle (ENOC prints the plate linked to the fuel card / RFID tag)
        var platePhoto = FuelTrack.Core.Ocr.ReceiptText.PlateKey(read.Plate);
        var plateCar = FuelTrack.Core.Ocr.ReceiptText.PlateKey(vehicle.PlateNumber);
        if (platePhoto.Length > 0 && plateCar.Length > 0 && platePhoto.Split(' ').Last() != plateCar.Split(' ').Last())
            results.Add(new FlagResult(FlagCode.ReceiptVehicleMismatch, FlagSeverity.Warning,
                $"The receipt is for vehicle {read.Plate}, but the bill was submitted for {vehicle.PlateNumber}."));
        // Bought on a fuel card that is not Tarahum's
        if (!string.IsNullOrWhiteSpace(read.CustomerName) && !read.CustomerName.Contains("TARAHUM", StringComparison.OrdinalIgnoreCase))
            results.Add(new FlagResult(FlagCode.ReceiptCustomerMismatch, FlagSeverity.Warning,
                $"The receipt customer is \"{read.CustomerName}\", not Tarahum Charity Foundation."));
        // Litres or date different from the photo
        if (read.Litres is double photoLitres && Math.Abs(photoLitres - r.Litres) > 0.5)
            results.Add(new FlagResult(FlagCode.ReceiptDetailsMismatch, FlagSeverity.Warning,
                $"The receipt photo shows {photoLitres:0.00} litres but {r.Litres:0.00} litres were submitted."));
        if (read.LocalDate is DateTime photoLocal && Math.Abs((photoLocal.AddHours(-4) - r.ReceiptUtc).TotalHours) > 2)
            results.Add(new FlagResult(FlagCode.ReceiptDetailsMismatch, FlagSeverity.Warning,
                $"The receipt photo is dated {photoLocal:dd MMM yyyy HH:mm} but {r.ReceiptUtc.AddHours(4):dd MMM yyyy HH:mm} was submitted."));

        // Odometer typed on the bill: compare with the car's previous bill (by receipt date, so late uploads fit in)
        if (r.OdometerKm is double odo && odo > 0)
        {
            var prev = await db.FuelReceipts.AsNoTracking()
                .Where(o => o.Id != r.Id && o.VehicleId == r.VehicleId && o.OdometerKm != null && o.OdometerKm > 0 &&
                            o.ReceiptUtc < r.ReceiptUtc && o.Status != ReceiptStatus.Rejected)
                .OrderByDescending(o => o.ReceiptUtc).FirstOrDefaultAsync(ct);
            if (prev is not null)
            {
                var km = odo - prev.OdometerKm!.Value;
                if (km < 0)
                    results.Add(new FlagResult(FlagCode.ReceiptDetailsMismatch, FlagSeverity.Warning,
                        $"Odometer {odo:0} km is lower than {prev.OdometerKm:0} km on the previous bill ({prev.ReceiptUtc.AddHours(4):d MMM})."));
                else if (r.IsFullTank && prev.IsFullTank && km >= 50)
                {
                    var used = r.Litres / km * 100;
                    var normal = vehicle.LearnedLPer100Km ?? vehicle.RatedLPer100Km * vehicle.CityFactor;
                    if (used > normal * (1 + s.ConsumptionAbovePct / 100))
                        results.Add(new FlagResult(FlagCode.ConsumptionAboveNormal, FlagSeverity.Warning,
                            $"This fill works out at {used:0.0} L/100 km over {km:0} km since the last full tank - normal for this car is about {normal:0.0}."));
                }
            }
        }

        var flags = await trips.ReplaceFlagsAsync(r.EmployeeId, results, receiptId: r.Id, ct: ct);

        if (r.IsFullTank && r.OdometerKm is > 0)
            await RelearnConsumptionAsync(vehicle, ct);

        r.UpdatedUtc = DateTime.UtcNow;
        return flags;
    }

    private async Task RelearnConsumptionAsync(Vehicle v, CancellationToken ct)
    {
        var fills = await db.FuelReceipts.AsNoTracking()
            .Where(x => x.VehicleId == v.Id && x.OdometerKm != null && x.Status != ReceiptStatus.Rejected)
            .Select(x => new FullTankFill(x.ReceiptUtc, x.OdometerKm!.Value, x.Litres, x.IsFullTank))
            .ToListAsync(ct);
        var learned = FuelCalculator.LearnConsumption(fills);
        if (learned is not null) v.LearnedLPer100Km = learned;
    }
}
