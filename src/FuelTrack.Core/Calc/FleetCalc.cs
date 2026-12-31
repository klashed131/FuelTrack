// Fleet collections (v0.12): stop order, time breakdown per stop, item condition and value, reject reasons.
// Pure calculations, so they can be tested without the server.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Text.RegularExpressions;
using FuelTrack.Core.Domain;

namespace FuelTrack.Core.Calc;

public record StopPoint(Guid Id, double? Lat, double? Lng);

/// <summary>Drive, waiting and loading minutes of one stop (null = that step was not recorded).</summary>
public record StopTimes(double? DriveMinutes, double? WaitingMinutes, double? LoadingMinutes);

public static class FleetCalc
{
    /// <summary>
    /// v0.13.6: km actually driven on a working day. Only that day's own readings count (out and in), never an earlier reading.
    /// The odometer is used when the two readings make sense together (not more than the van could drive in the hours it was out,
    /// and close to the GPS track); otherwise Tarahum AI's reading of the two photos when that makes sense; otherwise the GPS km.
    /// Source: "odometer", "ai" or "gps".
    /// </summary>
    public static (double Km, string Source, bool OdometerOk) DayKm(double startKm, double? endKm, double? aiStartKm, double? aiEndKm,
        double gpsKm, DateTime startUtc, DateTime? endUtc, double? trackerKm = null)
    {
        var hours = Math.Max(0, ((endUtc ?? DateTime.UtcNow) - startUtc).TotalHours);
        // v0.17.49 (agreed 29 Dec 2026): the van's GPS tracker is the official km when it reported for the day;
        // the odometer photos are only checked against it (a gap over 5 km, or 10%, is "not OK")
        if (trackerKm is double tk && tk >= 0 && (tk > 0 || endUtc is not null))
        {
            var ok = endKm is not double e2 || Math.Abs((e2 - startKm) - tk) <= Math.Max(5, tk * 0.10);
            return (Math.Round(tk, 1), "tracker", ok);
        }
        bool Fits(double km) => km >= 0 && km <= hours * 110 + 15 && (gpsKm < 1 || (km <= gpsKm * 1.6 + 20 && km >= gpsKm * 0.6 - 5));
        if (endKm is not double end) return (Math.Round(gpsKm, 1), "gps", true);
        var odo = end - startKm;
        if (Fits(odo)) return (Math.Round(odo, 1), "odometer", true);
        var a = aiStartKm ?? startKm; var b = aiEndKm ?? end;
        if ((aiStartKm is not null || aiEndKm is not null) && Fits(b - a)) return (Math.Round(b - a, 1), "ai", false);
        return (Math.Round(gpsKm, 1), "gps", false);
    }

    /// <summary>Within this distance of the donor's pin the stop shows "Nearby" (pins are often a little off).</summary>
    public const double NearbyMeters = 500;
    /// <summary>Tarahum rule: items below this condition score are not collected.</summary>
    public const int MinCollectScore = 65;

    // ------------------------------------------------------------------ stop order
    /// <summary>
    /// Suggested order from Tarahum. Nearest first: always drive to the closest stop not yet visited.
    /// Farthest first: start with the stop farthest from Tarahum, then the closest one each time (working back home).
    /// Stops without a location keep their place at the end, in their planned order.
    /// </summary>
    public static List<Guid> OrderStops(double fromLat, double fromLng, IReadOnlyList<StopPoint> stops, bool farthestFirst)
    {
        var located = stops.Where(s => s.Lat is not null && s.Lng is not null).ToList();
        var result = new List<Guid>();
        double lat = fromLat, lng = fromLng;
        if (farthestFirst && located.Count > 0)
        {
            var far = located.MaxBy(s => GeoMath.HaversineKm(fromLat, fromLng, s.Lat!.Value, s.Lng!.Value))!;
            result.Add(far.Id); located.Remove(far);
            lat = far.Lat!.Value; lng = far.Lng!.Value;
        }
        while (located.Count > 0)
        {
            var next = located.MinBy(s => GeoMath.HaversineKm(lat, lng, s.Lat!.Value, s.Lng!.Value))!;
            result.Add(next.Id); located.Remove(next);
            lat = next.Lat!.Value; lng = next.Lng!.Value;
        }
        result.AddRange(stops.Where(s => s.Lat is null || s.Lng is null).Select(s => s.Id));
        return result;
    }

    public static bool IsNearby(double lat, double lng, double? pinLat, double? pinLng) =>
        pinLat is double a && pinLng is double b && GeoMath.HaversineKm(lat, lng, a, b) * 1000 <= NearbyMeters;

    // ------------------------------------------------------------------ time per stop
    /// <summary>
    /// Drive = leg start → Arrived; waiting for the donor = Arrived → Start loading; loading = Start loading → Done here.
    /// Stops recorded before v0.12 (no "Start loading") count Arrived → Done as loading.
    /// </summary>
    public static StopTimes Times(DateTime? legStart, DateTime? arrived, DateTime? loading, DateTime? done)
    {
        static double? Mins(DateTime? a, DateTime? b) => a is DateTime x && b is DateTime y && y >= x ? Math.Round((y - x).TotalMinutes, 1) : null;
        var drive = Mins(legStart, arrived);
        if (loading is null) return new StopTimes(drive, null, Mins(arrived, done));
        return new StopTimes(drive, Mins(arrived, loading), Mins(loading, done));
    }

    // ------------------------------------------------------------------ donor pins
    /// <summary>Key that recognises the same donor next time: the last 9 digits of the phone, otherwise the name.</summary>
    public static string? DonorKey(string? phone, string? name)
    {
        var digits = Regex.Replace(phone ?? "", @"\D", "");
        if (digits.Length >= 7) return "tel:" + (digits.Length > 9 ? digits[^9..] : digits);
        var n = Regex.Replace((name ?? "").Trim().ToLowerInvariant(), @"\s+", " ");
        return n.Length >= 3 ? "name:" + n : null;
    }

    // ------------------------------------------------------------------ condition and value
    /// <summary>Share of the typical second-hand price for each condition (agreed table).</summary>
    public static (double Low, double High) ConditionShare(ItemCondition c) => c switch
    {
        // v0.13.3 (20 Dec 2026): fair second-hand market price, share by condition (0.13.1 was too low)
        ItemCondition.New => (0.90, 1.00),
        ItemCondition.Excellent => (0.75, 0.90),
        ItemCondition.Good => (0.60, 0.75),
        ItemCondition.Fair => (0.40, 0.60),   // v0.17.71
        _ => (0, 0),
    };

    /// <summary>Condition the app suggests from the AI score. Below 65 it suggests Rejected (the driver has the final say).</summary>
    public static ItemCondition SuggestCondition(int? score) => score switch
    {
        null => ItemCondition.Good,
        >= 90 => ItemCondition.New,
        >= 78 => ItemCondition.Excellent,
        // v0.13.50 (23 Dec 2026): Tarahum AI never rejects by itself; a low score is only flagged (red) for the team to check
        _ => ItemCondition.Good,
    };

    /// <summary>
    /// Value of ONE item: the typical UAE second-hand price range × the condition's share. Rejected items are worth 0.
    /// Rounded to whole dirhams; the low end is what every report uses.
    /// </summary>
    public static (decimal Low, decimal High) UnitValue(decimal typicalLow, decimal typicalHigh, ItemCondition c)
    {
        if (typicalHigh < typicalLow) (typicalLow, typicalHigh) = (typicalHigh, typicalLow);
        var (lo, hi) = ConditionShare(c);
        return (Math.Round(typicalLow * (decimal)lo, 0), Math.Round(typicalHigh * (decimal)hi, 0));
    }

    /// <summary>Value counted in reports for a group of items: low end × count, nothing for rejected items.</summary>
    public static decimal ReportValue(ItemCondition c, int count, decimal? unitLow) =>
        c == ItemCondition.Rejected || unitLow is null ? 0 : unitLow.Value * Math.Max(0, count);

    // ------------------------------------------------------------------ reasons from what was said
    private static readonly (RejectReason Reason, string[] Words)[] ReasonWords =
    {
        (RejectReason.Damaged, new[] { "damage", "broken", "break", "torn", "crack", "stain", "dirty", "not working", "doesn't work", "مكسور", "تالف", "متضرر", "خربان", "ممزق", "ٹوٹ", "خراب", "پھٹ", "گندا", "داغ" }),
        (RejectReason.TooOld, new[] { "old", "worn", "rust", "قديم", "مستهلك", "صدأ", "پرانا", "پرانی", "زنگ" }),
        (RejectReason.NotFitToDistribute, new[] { "not fit", "unfit", "unsafe", "not suitable", "can't give", "cannot give", "expired", "غير صالح", "لا يصلح", "منتهي", "قابل نہیں", "استعمال کے قابل نہیں", "میعاد" }),
    };

    /// <summary>Picks the reason from the list that matches what was said; Other when nothing matches.</summary>
    public static RejectReason MatchReason(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return RejectReason.Other;
        var t = text.ToLowerInvariant();
        foreach (var (reason, words) in ReasonWords)
            if (words.Any(w => t.Contains(w))) return reason;
        return RejectReason.Other;
    }

    // ------------------------------------------------------------------ leg estimate
    /// <summary>Litres and cost of a leg from the vehicle's L/100 km and the month's price.</summary>
    public static (double Litres, decimal CostAed) LegFuel(double km, double lPer100Km, decimal pricePerLitre)
    {
        var litres = Math.Round(km * lPer100Km / 100, 2);
        return (litres, Math.Round((decimal)litres * pricePerLitre, 2, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// Litres per 100 km for a fleet vehicle (point 37): measured from its ENOC VIP statements once known; until then the maker's
    /// official figure × the UAE driving factor; then the figure typed by the office; then a cautious figure for the type.
    /// </summary>
    public static double FleetLPer100Km(double? measured, double? official, double factor, double? set, string? type) =>
        measured ?? (official is double o ? Math.Round(o * factor, 2) : set ?? (type switch { "Van" => 13.0, "Truck" => 22.0, _ => 15.0 }));

    public static string FleetFigureSource(double? measured, double? official, double? set) =>
        measured is not null ? "measured from ENOC VIP statements" : official is not null ? "maker's figure × UAE factor" : set is not null ? "set by the office" : "type estimate";
}
