using FuelTrack.Core.Domain;

namespace FuelTrack.Core.Calc;

public record DistanceDecision(double? FinalKm, DistanceSource Source, bool Mismatch, double? DifferencePct, bool OdometerRejected = false, double? OdometerKmh = null);

public record FuelEstimate(double LPer100Km, double Litres, decimal PricePerLitre, decimal CostAed);

public record FullTankFill(DateTime Utc, double OdometerKm, double Litres, bool IsFullTank);

public static class FuelCalculator
{
    /// <summary>
    /// The confirmed odometer is the car's own record, so it wins when available.
    /// GPS is used as a cross-check, or as the distance when there is no odometer pair.
    /// </summary>
    public static DistanceDecision DecideDistance(double? gpsKm, double? odometerKm, double tolerancePct, double minAbsKm = 3,
        double? durationHours = null, bool gpsTracked = false, double maxPlausibleKmh = 160, bool officeConfirmed = false)
    {
        var hasGps = gpsKm is > 0;
        var hasOdo = odometerKm is >= 0;

        // Impossible odometer distance: faster than any car on the road for the trip time, or the GPS shows the car
        // never moved. The readings are wrong (misread or mistyped), so they are not used for fuel.
        if (hasOdo && odometerKm!.Value > minAbsKm)
        {
            double? kmh = durationHours is > 0 ? odometerKm.Value / durationHours.Value : null;
            var tooFast = kmh > maxPlausibleKmh;
            var gpsSaysStill = gpsTracked && (gpsKm ?? 0) < 0.5;
            if (tooFast || gpsSaysStill)
            {
                double? diff = hasGps ? Math.Round(Math.Abs(odometerKm.Value - gpsKm!.Value) / Math.Max(odometerKm.Value, gpsKm.Value) * 100, 1) : null;
                return new DistanceDecision(gpsTracked ? Math.Round(gpsKm ?? 0, 2) : null, gpsTracked ? DistanceSource.Gps : DistanceSource.None,
                    false, diff, OdometerRejected: true, OdometerKmh: kmh is double k ? Math.Round(k) : null);
            }
        }

        if (hasOdo && hasGps)
        {
            var diffPct = Math.Abs(odometerKm!.Value - gpsKm!.Value) / Math.Max(odometerKm.Value, gpsKm.Value) * 100;
            // Both the % and the km difference must be meaningful (short trips / whole-km odometers are not flagged)
            var mismatch = diffPct > tolerancePct && Math.Abs(odometerKm.Value - gpsKm.Value) > minAbsKm;
            // v0.12 (point 36): when they disagree, the lower distance counts until the office confirms the odometer photo
            if (mismatch && !officeConfirmed && gpsKm.Value < odometerKm.Value)
                return new DistanceDecision(Math.Round(gpsKm.Value, 2), DistanceSource.Gps, true, Math.Round(diffPct, 1));
            return new DistanceDecision(odometerKm, DistanceSource.Odometer, mismatch, Math.Round(diffPct, 1));
        }
        if (hasOdo) return new DistanceDecision(odometerKm, DistanceSource.Odometer, false, null);
        if (hasGps) return new DistanceDecision(gpsKm, DistanceSource.Gps, false, null);
        return new DistanceDecision(null, DistanceSource.None, false, null);
    }

    /// <summary>
    /// v0.12 (point 32, agreed 19 Dec 2026): one fixed figure per car = the maker's official combined figure × the UAE driving
    /// factor in the policy (CityFactor, the same for every car). The car's bills are only a check: they never change it.
    /// </summary>
    public static double EffectiveLPer100Km(Vehicle v) => Math.Round(v.RatedLPer100Km * v.CityFactor, 2);

    public static FuelEstimate Estimate(double km, double lPer100Km, decimal pricePerLitre)
    {
        var litres = Math.Round(km * lPer100Km / 100.0, 2);
        var cost = Math.Round((decimal)litres * pricePerLitre, 2, MidpointRounding.AwayFromZero);
        return new FuelEstimate(lPer100Km, litres, pricePerLitre, cost);
    }

    /// <summary>
    /// Real consumption from the full-tank method: between two full-tank fills, all litres put in
    /// after the first full tank (up to and including the second) were burned over that distance.
    /// Averages the most recent intervals and ignores impossible values.
    /// </summary>
    public static double? LearnConsumption(IEnumerable<FullTankFill> fills, int maxIntervals = 5)
    {
        // v0.12 fix: every fill counts, including fills with no odometer reading typed on them. Only full-tank fills that
        // have an odometer reading can start or end an interval; the litres of all fills in between were burned over it.
        var list = fills.Where(f => f.Litres > 0).OrderBy(f => f.Utc).ToList();
        var results = new List<double>();
        int? lastFullIdx = null;

        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].IsFullTank || list[i].OdometerKm <= 0) continue;
            if (lastFullIdx is int start)
            {
                var km = list[i].OdometerKm - list[start].OdometerKm;
                var litres = list.Skip(start + 1).Take(i - start).Sum(f => f.Litres);
                if (km >= 50)
                {
                    var l100 = litres / km * 100;
                    if (l100 is >= 3 and <= 30) results.Add(l100);
                }
            }
            lastFullIdx = i;
        }

        if (results.Count == 0) return null;
        return Math.Round(results.TakeLast(maxIntervals).Average(), 2);
    }
}
