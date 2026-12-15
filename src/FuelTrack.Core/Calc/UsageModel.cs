// v0.9.7 calculation rules (agreed with Faraz Moula, 15 Dec 2026):
//  1. A car's consumption is measured from its own ENOC bills ÷ its own odometer km. Until enough data exists,
//     a provisional starting figure for the model and engine is used (clearly labelled).
//  2. Each trip gets a fair share of the measured fuel, weighted by traffic, stops and speed (average weight = 1).
//  3. Official / personal: personal trips are personal; a drive home after a work visit is official only up to the
//     shortest toll-free route back to Tarahum (staff pay their own Salik); the same in the morning from home.
// (c) 2026 Faraz Moula. All rights reserved.
namespace FuelTrack.Core.Calc;

public record OdoPoint(DateTime Utc, double Km);
public record BillPoint(DateTime Utc, double Litres);
public record Measured(double LPer100Km, double Km, double Litres, DateTime FromUtc, DateTime ToUtc);

public static class UsageModel
{
    // ---------- 1. Starting figure for a model / engine (real-world, city-heavy UAE driving with A/C) ----------
    // Litres per 100 km. Typical real-world values reported by drivers for these engines; used only until the
    // car's own bills measure its real figure.
    private static readonly (string Make, string Model, double? Engine, double L100)[] Known =
    {
        ("toyota", "corolla", null, 8.0), ("toyota", "yaris", null, 7.0), ("toyota", "camry", 2.5, 9.0), ("toyota", "camry", 3.5, 11.5),
        ("toyota", "rav4", null, 9.5), ("toyota", "fortuner", 2.7, 13.0), ("toyota", "fortuner", 4.0, 16.0), ("toyota", "prado", 2.7, 14.0),
        ("toyota", "prado", 4.0, 16.5), ("toyota", "land cruiser", 4.0, 17.0), ("toyota", "land cruiser", 4.6, 18.5), ("toyota", "land cruiser", 5.7, 20.0),
        ("toyota", "land cruiser", 3.5, 15.0), ("toyota", "hilux", 2.7, 12.5), ("toyota", "hilux", 4.0, 15.5), ("toyota", "hiace", null, 13.5),
        ("toyota", "innova", null, 10.5), ("toyota", "rush", null, 9.0), ("toyota", "highlander", null, 12.0),
        ("nissan", "sunny", null, 7.5), ("nissan", "altima", 2.5, 9.0), ("nissan", "altima", 3.5, 11.5), ("nissan", "x-trail", null, 9.5),
        ("nissan", "kicks", null, 7.5), ("nissan", "patrol", 4.0, 17.0), ("nissan", "patrol", 5.6, 20.5), ("nissan", "patrol", 4.8, 19.0),
        ("nissan", "pathfinder", null, 13.0), ("nissan", "navara", null, 12.0), ("nissan", "urvan", null, 13.5),
        ("mitsubishi", "pajero", 3.0, 15.5), ("mitsubishi", "pajero", 3.8, 17.0), ("mitsubishi", "pajero", 3.5, 16.5),
        ("mitsubishi", "attrage", null, 6.5), ("mitsubishi", "lancer", null, 8.5), ("mitsubishi", "outlander", null, 9.5),
        ("mitsubishi", "asx", null, 8.5), ("mitsubishi", "l200", null, 12.0), ("mitsubishi", "montero sport", null, 13.0),
        ("honda", "civic", null, 8.0), ("honda", "accord", 1.5, 8.5), ("honda", "accord", 2.4, 9.5), ("honda", "accord", 3.5, 11.5),
        ("honda", "cr-v", null, 9.5), ("honda", "city", null, 7.0), ("honda", "pilot", null, 13.0),
        ("hyundai", "accent", null, 7.0), ("hyundai", "elantra", null, 8.0), ("hyundai", "sonata", null, 9.0), ("hyundai", "tucson", null, 10.0),
        ("hyundai", "santa fe", null, 11.5), ("hyundai", "creta", null, 8.0), ("hyundai", "h1", null, 13.0),
        ("kia", "pegas", null, 6.8), ("kia", "rio", null, 7.0), ("kia", "cerato", null, 8.0), ("kia", "k5", null, 9.0), ("kia", "sportage", null, 10.0),
        ("kia", "sorento", null, 11.5), ("kia", "seltos", null, 8.0), ("kia", "carnival", null, 12.5),
        ("chevrolet", "tahoe", null, 19.0), ("chevrolet", "malibu", null, 9.0), ("chevrolet", "captiva", null, 10.5), ("chevrolet", "spark", null, 6.5),
        ("gmc", "yukon", null, 19.0), ("gmc", "sierra", null, 18.0), ("ford", "explorer", null, 13.5), ("ford", "expedition", null, 17.5),
        ("ford", "ranger", null, 12.0), ("ford", "f-150", null, 17.0), ("ford", "edge", null, 12.0), ("ford", "mustang", null, 13.5),
        ("jeep", "wrangler", null, 15.0), ("jeep", "grand cherokee", null, 14.0), ("dodge", "durango", null, 15.5), ("dodge", "charger", null, 13.0),
        ("lexus", "lx", null, 18.5), ("lexus", "gx", null, 16.0), ("lexus", "es", null, 9.5), ("lexus", "rx", null, 11.0),
        ("mazda", "3", null, 7.5), ("mazda", "6", null, 8.5), ("mazda", "cx-5", null, 9.0), ("mazda", "cx-9", null, 11.5),
        ("suzuki", "swift", null, 6.5), ("suzuki", "dzire", null, 6.5), ("suzuki", "ciaz", null, 7.0), ("suzuki", "jimny", null, 9.0),
        ("mg", "zs", null, 8.0), ("mg", "5", null, 7.5), ("mg", "rx5", null, 9.0), ("geely", "coolray", null, 8.0), ("chery", "tiggo", null, 9.0),
        ("volkswagen", "golf", null, 7.5), ("volkswagen", "passat", null, 8.5), ("volkswagen", "tiguan", null, 9.5), ("volkswagen", "teramont", null, 12.0),
        ("mercedes", "c", null, 9.0), ("mercedes", "e", null, 10.0), ("mercedes", "g", null, 17.5), ("bmw", "3", null, 8.5), ("bmw", "5", null, 9.5),
        ("bmw", "x5", null, 12.0), ("audi", "a4", null, 8.5), ("audi", "q7", null, 12.5), ("land rover", "range rover", null, 15.0),
        ("land rover", "defender", null, 14.0), ("isuzu", "d-max", null, 11.0), ("tesla", "", null, 0),
    };

    /// <summary>Typical real-world litres per 100 km for an engine size, when the model is not in the list.</summary>
    public static double ForEngine(double engineLitres, int? cylinders = null)
    {
        var l = Math.Clamp(engineLitres, 0.8, 7.0);
        var v = 3.6 + 3.0 * l;                                     // 1.5 L ≈ 8.1 · 2.5 L ≈ 11.1 · 4.0 L ≈ 15.6 · 5.6 L ≈ 20.4
        if (cylinders is >= 8 && l < 4.5) v += 1.0;
        return Math.Round(v, 1);
    }

    /// <summary>Starting figure (L/100 km) and where it came from. Null when nothing is known about the car.</summary>
    public static (double L100, string Source)? StartingFigure(string? make, string? model, double? engineLitres, int? cylinders)
    {
        static string N(string? x) => (x ?? "").Trim().ToLowerInvariant().Replace("mercedes-benz", "mercedes").Replace("landcruiser", "land cruiser");
        var mk = N(make); var md = N(model);
        if (mk.Length > 0 && md.Length > 0)
        {
            var hits = Known.Where(k => k.Make == mk && k.Model.Length > 0 && (md == k.Model || md.StartsWith(k.Model + " ") || md.Contains(k.Model))).ToList();
            if (hits.Count > 0)
            {
                var best = engineLitres is double e
                    ? hits.Where(h => h.Engine is not null).OrderBy(h => Math.Abs(h.Engine!.Value - e)).FirstOrDefault()
                    : default;
                if (best.Make is not null && Math.Abs(best.Engine!.Value - engineLitres!.Value) <= 0.6) return (best.L100, "model");
                var generic = hits.FirstOrDefault(h => h.Engine is null);
                if (generic.Make is not null) return (generic.L100, "model");
                if (engineLitres is double e2) return (ForEngine(e2, cylinders), "engine size");
                return (hits.Average(h => h.L100), "model");
            }
        }
        if (engineLitres is double el and > 0) return (ForEngine(el, cylinders), "engine size");
        return null;
    }

    // ---------- 2. Measured consumption from bills ÷ odometer ----------

    /// <summary>Removes readings that go backwards or jump impossibly (misreads), keeping the car's real odometer line.</summary>
    public static List<OdoPoint> CleanOdometer(IEnumerable<OdoPoint> raw)
    {
        var pts = raw.Where(p => p.Km > 0).OrderBy(p => p.Utc).ToList();
        var kept = new List<OdoPoint>();
        for (int i = 0; i < pts.Count; i++)
        {
            var p = pts[i];
            if (kept.Count > 0)
            {
                var last = kept[^1];
                var days = Math.Max((p.Utc - last.Utc).TotalDays, 0.02);
                if (p.Km < last.Km - 0.5) continue;                              // backwards: misread
                if (p.Km - last.Km > 1500 * days + 100)
                {
                    // a jump: keep it only if the following reading agrees with it (otherwise this one was misread)
                    var next = i + 1 < pts.Count ? pts[i + 1] : null;
                    if (next is null || next.Km < p.Km - 0.5 || next.Km - p.Km > 1500 * Math.Max((next.Utc - p.Utc).TotalDays, 0.02) + 100) continue;
                }
            }
            kept.Add(p);
        }
        return kept;
    }

    /// <summary>The car's odometer at a moment, from the readings before and after it (straight line between them).</summary>
    public static double? OdometerAt(IReadOnlyList<OdoPoint> line, DateTime utc)
    {
        if (line.Count == 0) return null;
        OdoPoint? before = null, after = null;
        foreach (var p in line)
        {
            if (p.Utc <= utc) before = p;
            else { after = p; break; }
        }
        if (before is null) return null;               // bill before the first reading: unknown
        if (after is null) return before.Km;           // after the last reading: the car's latest known reading
        var span = (after.Utc - before.Utc).TotalSeconds;
        if (span <= 0) return before.Km;
        return before.Km + (after.Km - before.Km) * (utc - before.Utc).TotalSeconds / span;
    }

    /// <summary>
    /// Litres put in after the first bill (up to and including the last) were burned over the km between the two bills.
    /// The longer the period, the smaller the effect of how full the tank was at each end.
    /// </summary>
    public static Measured? Measure(IReadOnlyList<OdoPoint> odometerLine, IEnumerable<BillPoint> bills, double minKm = 300)
    {
        var list = bills.Where(b => b.Litres > 0).OrderBy(b => b.Utc).ToList();
        if (list.Count < 2 || odometerLine.Count < 2) return null;
        // earliest bill that has an odometer reading before it, and the latest one
        for (int first = 0; first < list.Count - 1; first++)
        {
            var o1 = OdometerAt(odometerLine, list[first].Utc);
            if (o1 is null) continue;
            var lastIdx = list.Count - 1;
            var o2 = OdometerAt(odometerLine, list[lastIdx].Utc);
            if (o2 is null) return null;
            var km = o2.Value - o1.Value;
            if (km < minKm) return null;
            var litres = list.Skip(first + 1).Sum(b => b.Litres);
            var l100 = litres / km * 100;
            if (l100 is < 3 or > 45) return null;                               // impossible: bad data somewhere
            return new Measured(Math.Round(l100, 2), Math.Round(km, 0), Math.Round(litres, 2), list[first].Utc, list[lastIdx].Utc);
        }
        return null;
    }

    // ---------- 3. How hard a trip was on fuel ----------

    /// <summary>
    /// 1.0 = an average trip for this car. Stop-and-go and slow traffic use more per km, steady roads less
    /// (research: stop-and-go/aggressive driving costs roughly 10–40% more). Limited to 0.85–1.40.
    /// </summary>
    public static double TrafficWeight(double? avgMovingKmh, double stoppedShare)
    {
        var w = 1.0;
        if (avgMovingKmh is double v)
            w += v < 25 ? 0.20 : v < 40 ? 0.12 : v < 60 ? 0.05 : v > 95 ? -0.05 : 0;
        w += Math.Clamp(stoppedShare, 0, 0.6) * 0.35;                         // time standing with the engine on
        return Math.Round(Math.Clamp(w, 0.85, 1.40), 3);
    }

    // ---------- 4. Official / personal ----------

    public record Split(double OfficialKm, double PersonalKm, string Note);

    /// <summary>
    /// <paramref name="firstLegKm"/>/<paramref name="lastLegKm"/>: km of the drive from home to the first work visit,
    /// and from the last work visit (or the start, if there was none) to home. <paramref name="routeFromOfficeKm"/> /
    /// <paramref name="routeBackKm"/>: shortest toll-free route between Tarahum and that visit.
    /// </summary>
    public static Split SplitTrip(double totalKm, bool isPersonal, bool startedFromHome, bool endedAtHome,
        double? firstLegKm, double? routeFromOfficeKm, double? lastLegKm, double? routeBackKm)
    {
        if (totalKm <= 0) return new Split(0, 0, "");
        if (isPersonal) return new Split(0, totalKm, "Marked personal by the driver.");
        double personal = 0;
        var notes = new List<string>();
        if (startedFromHome && firstLegKm is double f && f > 0)
        {
            var allowed = routeFromOfficeKm ?? 0;
            var extra = Math.Max(0, f - allowed);
            personal += extra;
            notes.Add(extra > 0.05
                ? $"From home: {f:0.#} km driven to the first visit; {Math.Min(f, allowed):0.#} km counted as work (the route from Tarahum is {allowed:0.#} km), {extra:0.#} km personal."
                : $"From home: {f:0.#} km to the first visit, within the {allowed:0.#} km route from Tarahum — all work.");
        }
        if (endedAtHome && lastLegKm is double l && l > 0)
        {
            var allowed = routeBackKm ?? 0;
            var extra = Math.Max(0, l - allowed);
            personal += extra;
            notes.Add(allowed < 0.3
                ? $"Drive home from Tarahum ({l:0.#} km) — personal, like a normal commute."
                : extra > 0.05
                ? $"To home: {l:0.#} km driven after the last visit; {Math.Min(l, allowed):0.#} km counted as work (the route back to Tarahum is {allowed:0.#} km), {extra:0.#} km personal."
                : $"To home: {l:0.#} km after the last visit, within the {allowed:0.#} km route back to Tarahum — all work.");
        }
        personal = Math.Min(Math.Round(personal, 2), totalKm);
        return new Split(Math.Round(totalKm - personal, 2), personal, string.Join("\n", notes));
    }
}
