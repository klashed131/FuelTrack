using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Core.Rules;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Services;

/// <summary>Calculates distance, fuel and cost for a finished trip and raises its flags.</summary>
public class TripProcessor(AppDbContext db, PriceService prices, SettingsService settings, RouteService routes, AuditService audit, ConsumptionService consumption, PlacesService places)
{
    /// <summary>v0.17.8: parts that could not be worked out in the last run (the km and fuel were still saved).</summary>
    public List<string> Warnings { get; } = new();
    private void Soft(string what, Exception ex) => Warnings.Add($"{what}: {ex.GetBaseException().Message} ({ex.GetBaseException().GetType().Name} at {ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()})");

    public async Task<List<Flag>> ProcessAsync(Trip trip, CancellationToken ct = default)
    {
        if (trip.Status is TripStatus.Active or TripStatus.Cancelled) return new();
        var s = await settings.GetAsync();
        var vehicle = await db.Vehicles.FirstAsync(v => v.Id == trip.VehicleId, ct);

        // 1. GPS track
        var pts = await db.GpsPoints.AsNoTracking().Where(p => p.TripId == trip.Id)
            .Select(p => new TrackPoint(p.TimestampUtc, p.Lat, p.Lng, p.AccuracyM, p.IsMock)).ToListAsync(ct);
        Warnings.Clear();
        TrackAnalysis track;
        try { track = GeoMath.AnalyseTrack(pts, s.GpsGapMinutes); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Soft("GPS distance", ex);
            // plain distance along the points as a fallback
            var o = pts.OrderBy(p => p.Utc).ToList(); double k = 0;
            for (int i = 1; i < o.Count; i++) k += GeoMath.HaversineKm(o[i - 1].Lat, o[i - 1].Lng, o[i].Lat, o[i].Lng);
            track = new TrackAnalysis(Math.Round(k, 2), 0, 0, o.Count, 0, false);
        }
        trip.GpsDistanceKm = pts.Count >= 2 ? track.DistanceKm : null;
        trip.GpsGapMinutes = track.GapMinutes;
        trip.MockLocationDetected = trip.MockLocationDetected || track.MockDetected;
        var speedRows = await db.GpsPoints.AsNoTracking().Where(p => p.TripId == trip.Id)
            .Select(p => new { p.TimestampUtc, p.SpeedKmh, p.AccuracyM }).ToListAsync(ct);
        // v0.17.8: the extras (speed, driving style, fuel figure, findings) can never stop the km and fuel from being worked out;
        // a problem in one of them is noted (Problems page) and the rest carries on
        try
        {
            var sp = GeoMath.Speeds(speedRows.Select(p => (p.TimestampUtc, p.SpeedKmh, p.AccuracyM)), s.SpeedLimitKmh);
            trip.MaxSpeedKmh = sp.MaxKmh;
            trip.AvgSpeedKmh = sp.AvgMovingKmh;
            trip.OverSpeedMinutes = sp.OverLimitMinutes;
            if (speedRows.Count >= 2 && !trip.IsManual)
            {
                var dv = DrivingBehaviour.Analyse(speedRows.Select(p => (p.TimestampUtc, p.SpeedKmh, p.AccuracyM)));
                trip.DrivingMinutes = dv.DrivingMinutes; trip.IdleMinutes = dv.IdleMinutes; trip.LongIdleCount = dv.LongIdles;
                trip.HarshBrakeCount = dv.HarshBrakes; trip.HarshAccelCount = dv.HarshAccels; trip.Over120Count = dv.Over120Count;
                trip.Over120Minutes = dv.Over120Minutes; trip.NightMinutes = dv.NightMinutes; trip.DrivingScore = dv.Score;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Soft("speed and driving style", ex); }

        // place names (named places, or "Home" when the person saved one)
        var emp = await db.Employees.AsNoTracking().Where(e => e.Id == trip.EmployeeId).Select(e => new { e.HomeLat, e.HomeLng }).FirstOrDefaultAsync(ct) ?? new { HomeLat = (double?)null, HomeLng = (double?)null };
        // v0.14.5: a place-name lookup that fails never stops the fuel calculation
        try
        {
            trip.StartPlace = await places.NameAsync(trip.StartLat, trip.StartLng, emp.HomeLat, emp.HomeLng, ct) ?? (trip.StartPlace is "Home" ? null : trip.StartPlace);
            trip.EndPlace = await places.NameAsync(trip.EndLat, trip.EndLng, emp.HomeLat, emp.HomeLng, ct) ?? (trip.EndPlace is "Home" ? null : trip.EndPlace);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { _ = ex; }
        // a saved home makes "from home" / "to home" automatic (Tarahum never pays the commute)
        if (!trip.IsPersonal && !trip.IsManual)
        {
            if (trip.StartPlace == "Home" && !trip.StartedFromHome)
            {
                if (trip.AwayChoice == "NotWork") trip.IsPersonal = true;     // from home, not for work: personal
                else trip.StartedFromHome = true;
                trip.AwayChoice = null;
            }
            if (trip.EndPlace == "Home" && !trip.EndedAtHome && trip.AwayChoice is null) trip.EndedAtHome = true;
        }

        // 2. Odometer pair
        var readingIds = new[] { trip.StartOdometerReadingId, trip.EndOdometerReadingId }.Where(i => i is not null).Select(i => i!.Value).ToList();
        var readings = await db.OdometerReadings.AsNoTracking().Where(r => readingIds.Contains(r.Id)).ToListAsync(ct);
        var startR = readings.FirstOrDefault(r => r.Id == trip.StartOdometerReadingId);
        var endR = readings.FirstOrDefault(r => r.Id == trip.EndOdometerReadingId);
        // v0.15.4: an odometer reading that no longer exists (removed by a clean-up) is let go, so the trip is calculated from
        // GPS instead of waiting for it forever
        if (trip.StartOdometerReadingId is not null && startR is null) { trip.StartOdometerReadingId = null; trip.StartOdometerKm = null; }
        if (trip.EndOdometerReadingId is not null && endR is null) { trip.EndOdometerReadingId = null; trip.EndOdometerKm = null; }
        if (startR is not null) trip.StartOdometerKm = startR.ConfirmedValueKm;
        if (endR is not null) trip.EndOdometerKm = endR.ConfirmedValueKm;
        trip.OdometerDistanceKm = trip.StartOdometerKm is double a && trip.EndOdometerKm is double b && b >= a ? b - a : null;

        // 3. Expected road route (if a routing server is configured)
        if (trip.ExpectedRouteKm is null && trip.EndLat is double eLat && trip.EndLng is double eLng)
        {
            try { trip.ExpectedRouteKm = await routes.DrivingKmAsync(trip.StartLat, trip.StartLng, eLat, eLng, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _ = ex; }   // v0.14.5: route service down: carry on
        }

        // 4. Distance + fuel + cost
        double? hours = trip.EndUtc is DateTime endUtc && endUtc > trip.StartUtc ? (endUtc - trip.StartUtc).TotalHours : null;
        // v0.12 (point 36): when odometer and GPS disagree, the lower one counts until the office reviews the trip
        var decision = FuelCalculator.DecideDistance(trip.GpsDistanceKm, trip.OdometerDistanceKm, s.OdometerGpsTolerancePct, s.MinOdometerGapKm,
            hours, gpsTracked: pts.Count >= 2 && !trip.IsManual, officeConfirmed: trip.ReviewStatus == ReviewStatus.Reviewed);
        if (trip.IsManual && decision.FinalKm is null && trip.ManualKm is double mk)
            decision = decision with { FinalKm = mk, Source = DistanceSource.None };   // km typed by the employee
        // v0.17.1 (agreed 25 Dec 2026): no usable GPS or odometer, or a GPS track far shorter than the road between the start
        // and the end (points lost on the way): the road distance is used and the office is asked to check it
        string? routeWhy = null;
        if (!trip.IsManual && trip.ExpectedRouteKm is double rk && rk >= 0.5)
        {
            if (decision.FinalKm is null)
                routeWhy = pts.Count >= 2 ? $"The GPS points could not give a distance and there are no odometer photos"
                                          : "No GPS track and no odometer photos were received";
            else if (decision.Source == DistanceSource.Gps && trip.OdometerDistanceKm is null && decision.FinalKm < rk / 1.5 - 5)
                routeWhy = $"The GPS track gives only {decision.FinalKm:0.#} km, but the road from the start to the end is {rk:0.#} km (GPS was lost on the way) and there are no odometer photos";
            if (routeWhy is not null) decision = decision with { FinalKm = Math.Round(rk, 1), Source = DistanceSource.Route };
        }
        trip.FinalDistanceKm = decision.FinalKm;
        trip.DistanceSource = decision.Source;
        var price = await prices.GetAsync(trip.StartUtc, vehicle.FuelGrade);

        // How hard this trip was on fuel (traffic, stops, speed), relative to this car's average trip
        var stoppedShare = StoppedShare(speedRows.Select(p => (p.TimestampUtc, p.SpeedKmh)).ToList(), s.WorkVisitMinutes);
        trip.TrafficFactor = trip.IsManual || pts.Count < 2 ? 1.0 : UsageModel.TrafficWeight(trip.AvgSpeedKmh, stoppedShare);
        var since = trip.StartUtc.AddDays(-90);
        var others = await db.Trips.AsNoTracking()
            .Where(t => t.VehicleId == trip.VehicleId && t.Id != trip.Id && t.TrafficFactor != null && t.StartUtc >= since && t.Status != TripStatus.Cancelled)
            .Select(t => t.TrafficFactor!.Value).ToListAsync(ct);
        // v0.12 (point 34): traffic is shown as information only; every km of a car uses the same litres
        _ = others;
        const double weight = 1.0;

        if (decision.FinalKm is double km && price is decimal p)
        {
            var est = FuelCalculator.Estimate(km, Math.Round(FuelCalculator.EffectiveLPer100Km(vehicle) * weight, 2), p);
            trip.LPer100KmUsed = est.LPer100Km;
            trip.EstimatedLitres = est.Litres;
            trip.FuelPriceAed = p;
            trip.EstimatedCostAed = est.CostAed;

            // Official / personal (agreed rules: personal trips; the drive to/from home measured against the route via Tarahum)
            UsageModel.Split split;
            try { split = await SplitAsync(trip, pts, km, s, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Soft("work / personal split", ex);
                split = UsageModel.SplitTrip(km, trip.IsPersonal, false, false, null, null, null, null);
            }
            trip.OfficialKm = split.OfficialKm;
            trip.PersonalKm = split.PersonalKm;
            trip.SplitNote = split.Note.Length == 0 ? null : split.Note;
            var share = km > 0 ? split.OfficialKm / km : 1;
            trip.OfficialLitres = Math.Round(est.Litres * share, 2);
            trip.PersonalLitres = Math.Round(est.Litres - trip.OfficialLitres.Value, 2);
            trip.OfficialCostAed = Math.Round(est.CostAed * (decimal)share, 2);
            trip.PersonalCostAed = est.CostAed - trip.OfficialCostAed;
        }
        else if (decision.FinalKm is null)
        {
            trip.EstimatedLitres = null; trip.EstimatedCostAed = null;   // no trustworthy distance: nothing is counted
            trip.OfficialKm = trip.PersonalKm = trip.OfficialLitres = trip.PersonalLitres = null;
            trip.OfficialCostAed = trip.PersonalCostAed = null;
        }

        // The car's current reading = the end reading of its most recent trip (not the highest ever, so one misread
        // high number does not stick and make every later reading look wrong)
        var isLatest = !await db.Trips.AsNoTracking().AnyAsync(t => t.VehicleId == trip.VehicleId && t.Id != trip.Id
            && t.StartUtc > trip.StartUtc && t.EndOdometerKm != null, ct);
        if (trip.EndOdometerKm is double end && !decision.OdometerRejected && (isLatest || vehicle.LastOdometerKm is null))
            vehicle.LastOdometerKm = end;

        // The car's measured consumption follows its trips and bills
        try { await consumption.RefreshAsync(vehicle, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Soft("car fuel figure", ex); }

        // 5. Flags (re-created each time so re-syncs don't duplicate them; resolved ones are kept)
        var prevEnd = await db.Trips.AsNoTracking()
            .Where(t => t.VehicleId == trip.VehicleId && t.Id != trip.Id && t.StartUtc < trip.StartUtc && t.EndOdometerKm != null)
            .OrderByDescending(t => t.StartUtc).Select(t => t.EndOdometerKm).FirstOrDefaultAsync(ct);

        var lowest = readings.Count == 0 ? OcrConfidenceLevel.High : readings.Min(r => r.OcrConfidence);
        List<FlagResult> results;
        try { results = FlagRules.CheckTrip(new TripCheckInput(trip, decision.Mismatch, decision.DifferencePct, prevEnd,
            startR?.WasEdited ?? false, endR?.WasEdited ?? false, lowest), s); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Soft("findings", ex); results = new(); }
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

        if (routeWhy is not null)
            results.Add(new FlagResult(FlagCode.DistanceFromRoute, FlagSeverity.Warning,
                $"{routeWhy}. The road distance from {trip.StartPlace ?? "the start"} to {trip.EndPlace ?? "the end"} ({trip.FinalDistanceKm:0.#} km) is used. Please check it."));
        List<Flag> flags;
        try { flags = await ReplaceFlagsAsync(trip.EmployeeId, results, tripId: trip.Id, ct: ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Soft("saving the findings", ex); flags = new(); }

        if (trip.ReviewStatus != ReviewStatus.Reviewed)
            trip.ReviewStatus = results.Any(f => f.Severity >= FlagSeverity.Warning) ? ReviewStatus.Flagged : ReviewStatus.Ok;
        trip.UpdatedUtc = DateTime.UtcNow;
        audit.Log(trip.EmployeeId, "TripProcessed", nameof(Trip), trip.Id, $"{trip.FinalDistanceKm:0.#} km, {trip.EstimatedCostAed:0.00} AED");
        return flags;
    }

    /// <summary>Share of driving time spent standing with the engine on (short stops: lights, queues). Long stops are visits.</summary>
    private static double StoppedShare(List<(DateTime T, double? Kmh)> rows, int visitMinutes)
    {
        if (rows.Count < 2) return 0;
        rows.Sort((a, b) => a.T.CompareTo(b.T));
        double total = 0, stopped = 0, run = 0;
        for (int i = 1; i < rows.Count; i++)
        {
            var dt = (rows[i].T - rows[i - 1].T).TotalMinutes;
            if (dt <= 0 || dt > 10) { if (run < visitMinutes) { stopped += run; total += run; } run = 0; continue; }
            if ((rows[i].Kmh ?? 0) < 5) { run += dt; }
            else { if (run < visitMinutes) { stopped += run; total += run; } run = 0; total += dt; }
        }
        if (run < visitMinutes) { stopped += run; total += run; }
        return total <= 0 ? 0 : stopped / total;
    }

    private record Visit(int From, int To, double Lat, double Lng);

    /// <summary>Places where the car stayed (within 150 m) for at least the visit time — not counting Tarahum itself.</summary>
    private static List<Visit> FindVisits(List<TrackPoint> pts, RuleSettings s)
    {
        var visits = new List<Visit>();
        int i = 0;
        while (i < pts.Count)
        {
            int j = i;
            while (j + 1 < pts.Count && GeoMath.HaversineKm(pts[i].Lat, pts[i].Lng, pts[j + 1].Lat, pts[j + 1].Lng) <= 0.15) j++;
            if ((pts[j].Utc - pts[i].Utc).TotalMinutes >= s.WorkVisitMinutes && j > i)
            {
                var atOffice = GeoMath.HaversineKm(pts[i].Lat, pts[i].Lng, s.OfficeLat, s.OfficeLng) * 1000 <= s.OfficeRadiusM;
                if (!atOffice) visits.Add(new Visit(i, j, pts[i].Lat, pts[i].Lng));
                i = j + 1;
            }
            else i++;
        }
        return visits;
    }

    private static double PathKm(List<TrackPoint> pts, int from, int to)
    {
        double km = 0;
        for (int k = Math.Max(from, 0) + 1; k <= Math.Min(to, pts.Count - 1); k++)
            km += GeoMath.HaversineKm(pts[k - 1].Lat, pts[k - 1].Lng, pts[k].Lat, pts[k].Lng);
        return km;
    }

    private async Task<UsageModel.Split> SplitAsync(Trip trip, List<TrackPoint> rawPts, double km, RuleSettings s, CancellationToken ct)
    {
        // v0.10.2: started away from Tarahum (not from home) and "not going to work": Tarahum covers the Salik-free
        // distance from the start back to Tarahum, everything driven beyond it is personal.
        if (!trip.IsPersonal && !trip.StartedFromHome && trip.AwayChoice == "NotWork")
        {
            var (sLat, sLng) = rawPts.Count > 0 ? (rawPts.MinBy(p => p.Utc)!.Lat, rawPts.MinBy(p => p.Utc)!.Lng) : (trip.StartLat, trip.StartLng);
            var r = await routes.TollFreeKmAsync(sLat, sLng, s.OfficeLat, s.OfficeLng, ct);
            if (r.Km is not double back)
                return new UsageModel.Split(km, 0, "Route service unavailable — counted as work for now and will be rechecked.");
            var off = Math.Round(Math.Min(km, back), 1);
            var note = $"Not going to work: Tarahum covers the way from the start back to Tarahum ({back:0.#} km, Salik-free route). "
                + (km > back ? $"The remaining {km - off:0.#} km are personal." : "The whole trip is within that distance.");
            if (!r.TollFree) note += "\n(No Salik-free route found; the shortest route was used.)";
            return new UsageModel.Split(off, Math.Round(km - off, 1), note);
        }
        if (trip.AwayChoice is "ToTarahum" or "WorkPlace" && !trip.IsPersonal && !trip.StartedFromHome)
            return UsageModel.SplitTrip(km, false, false, false, null, null, null, null);
        if (trip.IsPersonal || (!trip.StartedFromHome && !trip.EndedAtHome) || trip.IsManual)
            return UsageModel.SplitTrip(km, trip.IsPersonal, false, false, null, null, null, null);
        var pts = rawPts.OrderBy(p => p.Utc).ToList();
        if (pts.Count < 2)
            return UsageModel.SplitTrip(km, false, false, false, null, null, null, null) with { Note = "No GPS route, so the home part could not be measured — counted as work." };

        var gpsKm = PathKm(pts, 0, pts.Count - 1);
        var scale = gpsKm > 0.1 ? km / gpsKm : 1;                          // GPS legs scaled to the trip's trusted distance
        var visits = FindVisits(pts, s);
        var notes = new List<string>();
        double? firstLeg = null, routeFrom = null, lastLeg = null, routeBack = null;

        if (visits.Count == 0 && trip.StartedFromHome && trip.EndedAtHome)
            return new UsageModel.Split(0, km, "From home to home with no work visit of " + s.WorkVisitMinutes + " minutes or more — personal.");

        if (trip.StartedFromHome)
        {
            var target = visits.Count > 0 ? visits[0] : null;
            firstLeg = (target is null ? gpsKm : PathKm(pts, 0, target.From)) * scale;
            var (tLat, tLng) = target is null ? (pts[^1].Lat, pts[^1].Lng) : (target.Lat, target.Lng);
            var r = await routes.TollFreeKmAsync(s.OfficeLat, s.OfficeLng, tLat, tLng, ct);
            routeFrom = r.Km;
            if (r.Km is null) notes.Add("Route service unavailable — the home part is counted as work for now and will be rechecked.");
            else if (!r.TollFree) notes.Add("(No Salik-free route found; the shortest route was used.)");
        }
        if (trip.EndedAtHome)
        {
            var lastVisit = visits.Count > 0 ? visits[^1] : null;
            lastLeg = (lastVisit is null ? gpsKm : PathKm(pts, lastVisit.To, pts.Count - 1)) * scale;
            var (fLat, fLng) = lastVisit is null ? (pts[0].Lat, pts[0].Lng) : (lastVisit.Lat, lastVisit.Lng);
            var atOffice = GeoMath.HaversineKm(fLat, fLng, s.OfficeLat, s.OfficeLng) * 1000 <= s.OfficeRadiusM;
            var r = atOffice ? (Km: (double?)0, TollFree: true) : await routes.TollFreeKmAsync(fLat, fLng, s.OfficeLat, s.OfficeLng, ct);
            routeBack = r.Km;
            if (r.Km is null) notes.Add("Route service unavailable — the home part is counted as work for now and will be rechecked.");
            else if (!r.TollFree) notes.Add("(No Salik-free route found; the shortest route was used.)");
        }
        // route unknown: do not charge the driver for it (counted as work, rechecked later)
        var split = UsageModel.SplitTrip(km, false, trip.StartedFromHome && routeFrom is not null, trip.EndedAtHome && routeBack is not null,
            firstLeg, routeFrom, lastLeg, routeBack);
        return notes.Count == 0 ? split : split with { Note = (split.Note + "\n" + string.Join("\n", notes.Distinct())).Trim() };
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
        // Tarahum AI's photo checks are made separately and stay until someone resolves them
        open = open.Where(f => f.Code is not (FlagCode.AiOdometerDiffers or FlagCode.AiPhotoSuspicious or FlagCode.AiReceiptDiffers
            or FlagCode.AiNotFuelReceipt or FlagCode.AiRegistrationDiffers)).ToList();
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
public class ReceiptProcessor(AppDbContext db, PriceService prices, SettingsService settings, TripProcessor trips, ConsumptionService consumption)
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
        if (r.IsPersonal) results.RemoveAll(f => f.Code == FlagCode.NoTripsAroundFill);   // own fuel needs no work trips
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
        // Bought on a fuel card that is not Tarahum's (a bill paid from the employee's own pocket is meant to be)
        if (!r.IsPersonal && !string.IsNullOrWhiteSpace(read.CustomerName) && !read.CustomerName.Contains("TARAHUM", StringComparison.OrdinalIgnoreCase))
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
                // v0.12 (point 32): bills only check the figure; a caution needs at least 500 km between full tanks
                else if (r.IsFullTank && prev.IsFullTank && km >= s.MinKmToMeasure)
                {
                    // v0.12 fix: fills in between without an odometer reading were burned over the same km
                    var between = await db.FuelReceipts.AsNoTracking()
                        .Where(o => o.Id != r.Id && o.VehicleId == r.VehicleId && o.Status != ReceiptStatus.Rejected &&
                                    o.ReceiptUtc > prev.ReceiptUtc && o.ReceiptUtc < r.ReceiptUtc)
                        .SumAsync(o => o.Litres, ct);
                    var used = (r.Litres + between) / km * 100;
                    // v0.12 fix: compare with the figure the trips use, not an older one
                    var normal = FuelCalculator.EffectiveLPer100Km(vehicle);
                    if (used > normal * (1 + s.ConsumptionAbovePct / 100))
                        results.Add(new FlagResult(FlagCode.ConsumptionAboveNormal, FlagSeverity.Warning,
                            $"This fill works out at {used:0.0} L/100 km over {km:0} km since the last full tank - normal for this car is about {normal:0.0}."));
                }
            }
        }

        var flags = await trips.ReplaceFlagsAsync(r.EmployeeId, results, receiptId: r.Id, ct: ct);

        if (r.IsFullTank && r.OdometerKm is > 0)
            await RelearnConsumptionAsync(vehicle, ct);
        await consumption.RefreshAsync(vehicle, ct);

        r.UpdatedUtc = DateTime.UtcNow;
        return flags;
    }

    private async Task RelearnConsumptionAsync(Vehicle v, CancellationToken ct)
    {
        var fills = await db.FuelReceipts.AsNoTracking()
            .Where(x => x.VehicleId == v.Id && x.Status != ReceiptStatus.Rejected)
            .Select(x => new FullTankFill(x.ReceiptUtc, x.OdometerKm ?? 0, x.Litres, x.IsFullTank))
            .ToListAsync(ct);
        var learned = FuelCalculator.LearnConsumption(fills);
        if (learned is not null) v.LearnedLPer100Km = learned;
    }
}
