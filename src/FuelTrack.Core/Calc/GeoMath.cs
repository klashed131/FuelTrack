namespace FuelTrack.Core.Calc;

public readonly record struct TrackPoint(DateTime Utc, double Lat, double Lng, double? AccuracyM = null, bool IsMock = false);

public record TrackAnalysis(
    double DistanceKm,
    double GapMinutes,
    double LongestGapMinutes,
    int PointsUsed,
    int PointsRejected,
    bool MockDetected);

/// <summary>Speed figures for one trip (km/h; minutes above the limit).</summary>
public record SpeedStats(double? MaxKmh, double? AvgMovingKmh, double OverLimitMinutes);

public static class GeoMath
{
    /// <summary>
    /// Top speed, average while moving (above 5 km/h) and time above the limit, from the phone's GPS speed.
    /// Inaccurate points and impossible values are ignored; the top speed must be seen on two points in a row
    /// so a single GPS glitch can't create a false "200 km/h".
    /// </summary>
    public static SpeedStats Speeds(IEnumerable<(DateTime Utc, double? Kmh, double? AccuracyM)> points, double limitKmh = 140)
    {
        var pts = points.Where(p => p.Kmh is >= 0 and <= 250 && (p.AccuracyM ?? 0) <= 30).OrderBy(p => p.Utc).ToList();
        if (pts.Count == 0) return new(null, null, 0);
        double max = 0, over = 0;
        for (var i = 1; i < pts.Count; i++)
        {
            var both = Math.Min(pts[i - 1].Kmh!.Value, pts[i].Kmh!.Value);
            if (both > max) max = both;
            var mins = (pts[i].Utc - pts[i - 1].Utc).TotalMinutes;
            if (mins is > 0 and < 2 && both > limitKmh) over += mins;
        }
        if (pts.Count == 1) max = pts[0].Kmh!.Value;
        var moving = pts.Where(p => p.Kmh > 5).Select(p => p.Kmh!.Value).ToList();
        return new(Math.Round(max, 0), moving.Count == 0 ? null : Math.Round(moving.Average(), 0), Math.Round(over, 1));
    }

    private const double EarthRadiusKm = 6371.0088;

    /// <summary>Metres from point P to the segment A–B (flat-earth approximation, fine for short segments).</summary>
    public static double DistanceToSegmentM(double pLat, double pLng, double aLat, double aLng, double bLat, double bLng)
    {
        var k = Math.Cos(pLat * Math.PI / 180) * 111_320.0;
        double ax = (aLng - pLng) * k, ay = (aLat - pLat) * 110_540.0, bx = (bLng - pLng) * k, by = (bLat - pLat) * 110_540.0;
        double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
        var t = len2 == 0 ? 0 : Math.Clamp(-(ax * dx + ay * dy) / len2, 0, 1);
        double cx = ax + t * dx, cy = ay + t * dy;
        return Math.Sqrt(cx * cx + cy * cy);
    }

    public static double HaversineKm(double lat1, double lng1, double lat2, double lng2)
    {
        static double Rad(double d) => d * Math.PI / 180.0;
        var dLat = Rad(lat2 - lat1);
        var dLng = Rad(lng2 - lng1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return 2 * EarthRadiusKm * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>
    /// Distance driven along a GPS track, with clean-up:
    ///  • points with poor accuracy (&gt; maxAccuracyM) are skipped
    ///  • impossible jumps (&gt; maxSpeedKmh) are skipped
    ///  • tiny movements below the GPS noise level are not added (stops a parked phone "drifting" km)
    /// Also measures GPS gaps: time without points while the car clearly moved.
    /// </summary>
    public static TrackAnalysis AnalyseTrack(
        IEnumerable<TrackPoint> points,
        int gapMinutes = 3,
        double maxAccuracyM = 50,
        double maxSpeedKmh = 220,
        double minStepM = 15)
    {
        var ordered = points.OrderBy(p => p.Utc).ToList();
        var mock = ordered.Any(p => p.IsMock);
        double distKm = 0, gapTotal = 0, gapLongest = 0;
        int used = 0, rejected = 0;
        TrackPoint? last = null;

        int fastInRow = 0;
        foreach (var p in ordered)
        {
            // v0.17.1: on highways (and with the app in the background) phones often give 65-200 m accuracy. Such a point is
            // still used when the car clearly moved much further than the error; only very poor points are dropped.
            if (p.AccuracyM is > 0 && p.AccuracyM > 500) { rejected++; continue; }
            if (last is null) { if (p.AccuracyM is > 0 && p.AccuracyM > maxAccuracyM) { rejected++; continue; } last = p; used++; continue; }

            var stepKm = HaversineKm(last.Value.Lat, last.Value.Lng, p.Lat, p.Lng);
            var hours = (p.Utc - last.Value.Utc).TotalHours;
            if (hours <= 0) { rejected++; continue; }
            if (p.AccuracyM is > 0 && p.AccuracyM > maxAccuracyM && stepKm * 1000 < 3 * p.AccuracyM.Value) { rejected++; continue; }

            if (stepKm / hours > maxSpeedKmh)
            {
                // v0.17.1: one bad point must not block the rest of the trip: after 3 "too fast" points in a row the
                // earlier point was the wrong one, so the track carries on from here (without counting the jump)
                rejected++;
                if (++fastInRow >= 3) { last = p; fastInRow = 0; }
                continue;
            }
            fastInRow = 0;

            var noiseM = Math.Max(minStepM, Math.Max(Math.Min(last.Value.AccuracyM ?? 0, maxAccuracyM), Math.Min(p.AccuracyM ?? 0, maxAccuracyM)));
            if (stepKm * 1000 < noiseM) { used++; continue; } // parked / jitter — keep anchor point

            var minutes = hours * 60;
            if (minutes > gapMinutes && stepKm > 0.5)
            {
                gapTotal += minutes;
                gapLongest = Math.Max(gapLongest, minutes);
            }

            distKm += stepKm;
            last = p;
            used++;
        }

        return new TrackAnalysis(Math.Round(distKm, 2), Math.Round(gapTotal, 1), Math.Round(gapLongest, 1), used, rejected, mock);
    }
}
