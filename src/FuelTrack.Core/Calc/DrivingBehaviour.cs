namespace FuelTrack.Core.Calc;

/// <summary>How a trip was driven, from the phone's GPS speed alone (no adapter in the car).
/// Speeding, idling and night driving are reliable; harsh braking / acceleration are good estimates.</summary>
public record DrivingStats(
    double DrivingMinutes, double IdleMinutes, int LongIdles,
    int HarshBrakes, int HarshAccels, int Over120Count, double Over120Minutes,
    double NightMinutes, int Score);

public static class DrivingBehaviour
{
    public const double FastKmh = 120;
    /// <summary>Speed change (km/h per second) counted as harsh: 3.5 m/s² braking, 3.0 m/s² accelerating.</summary>
    public const double BrakeKmhPerS = 12.6, AccelKmhPerS = 10.8;
    public const double LongIdleMinutes = 5;

    /// <summary>Points: time (UTC), GPS speed km/h, GPS accuracy m. Local time = UTC + utcOffsetHours (Dubai +4).</summary>
    public static DrivingStats Analyse(IEnumerable<(DateTime Utc, double? Kmh, double? AccuracyM)> points, double utcOffsetHours = 4)
    {
        var p = points.Where(x => x.Kmh is >= 0 and <= 250 && (x.AccuracyM ?? 0) <= 30).OrderBy(x => x.Utc).ToList();
        if (p.Count < 2) return new(0, 0, 0, 0, 0, 0, 0, 0, 100);
        double driving = 0, idle = 0, over = 0, night = 0, idleRun = 0;
        int longIdles = 0, brakes = 0, accels = 0, overCount = 0;
        bool wasOver = false, inEvent = false;
        for (var i = 1; i < p.Count; i++)
        {
            var dt = (p[i].Utc - p[i - 1].Utc).TotalSeconds;
            if (dt <= 0) continue;
            double v0 = p[i - 1].Kmh!.Value, v1 = p[i].Kmh!.Value;
            var mins = Math.Min(dt, 120) / 60;               // a long GPS gap counts at most 2 minutes
            var moving = Math.Max(v0, v1) >= 5;
            if (moving)
            {
                driving += mins;
                if (idleRun >= LongIdleMinutes) longIdles++;
                idleRun = 0;
                var local = p[i].Utc.AddHours(utcOffsetHours).TimeOfDay;
                if (local >= TimeSpan.FromHours(22) || local < TimeSpan.FromHours(5)) night += mins;
            }
            else { idle += mins; idleRun += mins; }

            var fast = Math.Min(v0, v1) > FastKmh;               // both points above, so one glitch can't count
            if (fast) { over += mins; if (!wasOver) overCount++; }
            wasOver = fast;

            // harsh braking / accelerating: a big speed change between two close points; one event per manoeuvre
            if (dt is >= 0.5 and <= 4)
            {
                var rate = (v1 - v0) / dt;
                var harsh = rate <= -BrakeKmhPerS || rate >= AccelKmhPerS;
                if (harsh && !inEvent) { if (rate < 0) brakes++; else accels++; }
                inEvent = harsh;
            }
            else inEvent = false;
        }
        if (idleRun >= LongIdleMinutes) longIdles++;
        var score = 100 - 4 * brakes - 3 * accels - 5 * overCount - (int)Math.Round(2 * over) - 2 * longIdles;
        return new(Math.Round(driving, 1), Math.Round(idle, 1), longIdles, brakes, accels, overCount, Math.Round(over, 1),
            Math.Round(night, 1), Math.Clamp(score, 0, 100));
    }

    public static string Rating(int score) => score >= 85 ? "Good" : score >= 65 ? "Fair" : "Needs attention";
}
