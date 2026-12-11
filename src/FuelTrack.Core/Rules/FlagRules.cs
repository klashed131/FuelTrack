using FuelTrack.Core.Domain;

namespace FuelTrack.Core.Rules;

public record FlagResult(FlagCode Code, FlagSeverity Severity, string Message);

public record TripCheckInput(
    Trip Trip,
    bool OdometerMismatch,
    double? MismatchPct,
    double? PreviousEndOdometerKm,
    bool StartReadingEdited,
    bool EndReadingEdited,
    OcrConfidenceLevel LowestOcrConfidence);

public record ReceiptCheckInput(
    FuelReceipt Receipt,
    Vehicle Vehicle,
    decimal? OfficialPrice,
    bool DuplicateFound,
    int TripsAroundFill,
    decimal? PreviousMonthPrice = null);

/// <summary>
/// The findings rules. Design principle: only raise something a person actually needs to verify.
///   • Critical  = strong sign of misuse (fake GPS, fill bigger than the tank, duplicate receipt, odometer going backwards)
///   • Warning   = a real, material difference that needs an explanation
///   • Info      = context only (weekend trip, auto-ended trip, …). Info notes are NOT counted as findings,
///                 never block a top-up, and are hidden from the "needs checking" lists.
/// Small differences (rounding, a few km, a few dirhams, an OCR misread the driver corrected consistently) are ignored.
/// </summary>
public static class FlagRules
{
    public static List<FlagResult> CheckTrip(TripCheckInput x, RuleSettings s)
    {
        var t = x.Trip;
        var flags = new List<FlagResult>();

        // --- Strong signals ---
        if (t.MockLocationDetected)
            flags.Add(new(FlagCode.MockLocation, FlagSeverity.Critical,
                "A fake-GPS (mock location) app was active during this trip, so the route cannot be trusted."));

        if (x.PreviousEndOdometerKm is double prev && t.StartOdometerKm is double start && start < prev - 1)
            flags.Add(new(FlagCode.OdometerWentBackwards, FlagSeverity.Critical,
                $"Start odometer {start:N0} km is lower than the previous trip's end reading {prev:N0} km."));

        // --- Distance does not add up (the only distance finding; it already explains gaps and typed readings) ---
        if (x.OdometerMismatch)
        {
            var extra = (t.OdometerDistanceKm ?? 0) - (t.GpsDistanceKm ?? 0);
            var why = new List<string>();
            if (t.GpsGapMinutes >= s.GpsGapMinutes && extra > 0) why.Add($"GPS was off for {t.GpsGapMinutes:0} min");
            if (x.StartReadingEdited || x.EndReadingEdited) why.Add("an odometer reading was typed by hand");
            if (x.LowestOcrConfidence is OcrConfidenceLevel.Low or OcrConfidenceLevel.None) why.Add("an odometer photo is unclear");
            flags.Add(new(FlagCode.OdometerGpsMismatch, FlagSeverity.Warning,
                $"Odometer shows {t.OdometerDistanceKm:0.#} km but the GPS route is {t.GpsDistanceKm:0.#} km " +
                $"({(extra > 0 ? "+" : "")}{extra:0.#} km, {x.MismatchPct:0}%)" + (why.Count > 0 ? $" — {string.Join(", ", why)}." : ".")));
        }
        else if (t.OdometerDistanceKm is null && t.GpsGapMinutes >= Math.Max(10, s.GpsGapMinutes * 3))
        {
            // No odometer to cross-check and a long GPS gap: distance may be under-counted
            flags.Add(new(FlagCode.GpsGap, FlagSeverity.Info,
                $"GPS was off for {t.GpsGapMinutes:0} min and there is no odometer reading to confirm the distance."));
        }

        if (t.ExpectedRouteKm is > 0 && t.FinalDistanceKm is > 0 &&
            t.FinalDistanceKm > t.ExpectedRouteKm * (1 + s.RouteDetourPct / 100) &&
            t.FinalDistanceKm - t.ExpectedRouteKm > Math.Max(5, s.MinOdometerGapKm))
            flags.Add(new(FlagCode.RouteDetour, FlagSeverity.Warning,
                $"Drove {t.FinalDistanceKm:0.#} km for a route of about {t.ExpectedRouteKm:0.#} km (+{t.FinalDistanceKm - t.ExpectedRouteKm:0.#} km)."));

        // --- Context notes (not counted as findings) ---
        if (t.Status == TripStatus.AutoEnded)
            flags.Add(new(FlagCode.TripAutoEnded, FlagSeverity.Info,
                "The driver did not stop the trip; it was ended automatically after the idle alerts."));

        var local = t.StartUtc.AddHours(s.UtcOffsetHours);
        if (s.WeekendDays.Contains(local.DayOfWeek))
            flags.Add(new(FlagCode.WeekendTrip, FlagSeverity.Info, $"Trip on a weekend ({local:dddd})."));
        else
        {
            var time = TimeOnly.FromDateTime(local);
            if (time < s.WorkDayStart || time > s.WorkDayEnd)
                flags.Add(new(FlagCode.OutsideWorkHours, FlagSeverity.Info, $"Trip started outside work hours ({local:HH:mm})."));
        }

        return flags;
    }

    public static List<FlagResult> CheckReceipt(ReceiptCheckInput x, RuleSettings s)
    {
        var r = x.Receipt;
        var flags = new List<FlagResult>();

        if (x.DuplicateFound)
            flags.Add(new(FlagCode.DuplicateReceipt, FlagSeverity.Critical,
                "This receipt (same receipt number or same photo) was already submitted."));

        if (r.Litres > x.Vehicle.TankCapacityLitres * 1.05)
            flags.Add(new(FlagCode.OverTankCapacity, FlagSeverity.Critical,
                $"{r.Litres:0.#} L filled but this car's tank holds only {x.Vehicle.TankCapacityLitres:0} L — fuel may have gone into another vehicle or container."));

        // A more expensive grade than the car needs is worth a note; a cheaper one is not
        if (r.FuelGrade is FuelGrade g && g != x.Vehicle.FuelGrade && Rank(g) > Rank(x.Vehicle.FuelGrade))
            flags.Add(new(FlagCode.FuelGradeMismatch, FlagSeverity.Info,
                $"Bought {Name(g)} but the car is set up for {Name(x.Vehicle.FuelGrade)}."));

        // Price: accept this month's or (in the first days of a month) last month's official price
        if (x.OfficialPrice is decimal official && r.PricePerLitre > 0)
        {
            var okNow = Math.Abs(r.PricePerLitre - official) <= s.PriceToleranceAed;
            var okPrev = x.PreviousMonthPrice is decimal p && Math.Abs(r.PricePerLitre - p) <= s.PriceToleranceAed;
            var overpaid = (r.PricePerLitre - official) * (decimal)r.Litres;
            if (!okNow && !okPrev && Math.Abs(overpaid) >= 5m)
                flags.Add(new(FlagCode.PriceMismatch, FlagSeverity.Warning,
                    $"Receipt price {r.PricePerLitre:0.00} AED/L differs from the official {official:0.00} AED/L ({overpaid:+0.00;-0.00} AED on this bill)."));
        }

        if (r.Litres > 0 && r.PricePerLitre > 0)
        {
            var calc = (decimal)r.Litres * r.PricePerLitre;
            if (Math.Abs(calc - r.TotalAed) > Math.Max(2m, r.TotalAed * 0.02m))
                flags.Add(new(FlagCode.ReceiptMathMismatch, FlagSeverity.Warning,
                    $"Litres × price = {calc:0.00} AED, but the total on the bill is {r.TotalAed:0.00} AED."));
        }

        if (x.TripsAroundFill == 0 && r.Litres >= s.MinFillLitresToCheck)
            flags.Add(new(FlagCode.NoTripsAroundFill, FlagSeverity.Warning,
                $"{r.Litres:0.#} L bought, but no work trips were logged in the 10 days before or 3 days after."));

        return flags;
    }

    private static int Rank(FuelGrade g) => g switch
    {
        FuelGrade.EPlus91 => 1, FuelGrade.Special95 => 2, FuelGrade.Super98 => 3, _ => 0
    };

    public static string Name(FuelGrade g) => g switch
    {
        FuelGrade.EPlus91 => "E-Plus 91",
        FuelGrade.Special95 => "Special 95",
        FuelGrade.Super98 => "Super 98",
        FuelGrade.Diesel => "Diesel",
        _ => g.ToString()
    };
}
