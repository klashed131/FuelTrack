namespace FuelTrack.Core.Calc;

public readonly record struct TrackPoint(DateTime Utc, double Lat, double Lng, double? AccuracyM = null, bool IsMock = false);

public record TrackAnalysis(
    double DistanceKm,
    double GapMinutes,
    double LongestGapMinutes,
    int PointsUsed,
    int PointsRejected,
    bool MockDetected);

public static class GeoMath
{
    private const double EarthRadiusKm = 6371.0088;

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

        foreach (var p in ordered)
        {
            if (p.AccuracyM is > 0 && p.AccuracyM > maxAccuracyM) { rejected++; continue; }
            if (last is null) { last = p; used++; continue; }

            var stepKm = HaversineKm(last.Value.Lat, last.Value.Lng, p.Lat, p.Lng);
            var hours = (p.Utc - last.Value.Utc).TotalHours;
            if (hours <= 0) { rejected++; continue; }

            if (stepKm / hours > maxSpeedKmh) { rejected++; continue; }

            var noiseM = Math.Max(minStepM, Math.Max(last.Value.AccuracyM ?? 0, p.AccuracyM ?? 0));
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
