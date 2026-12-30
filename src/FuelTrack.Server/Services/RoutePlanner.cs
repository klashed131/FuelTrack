// v0.15 (agreed with Faraz Moula, 24 Dec 2026): the best order for a day's donors - least driving with live traffic,
// from the office and back. TomTom (computeBestOrder) when a key is saved, else nearest-next. (c) 2026 Faraz Moula. All rights reserved.
using System.Globalization;
using System.Text.Json;
using FuelTrack.Core.Calc;

namespace FuelTrack.Server.Services;

public class RoutePlanner(AiService ai, IHttpClientFactory http, ILogger<RoutePlanner> log)
{
    public record Plan(List<Guid> Order, double? Km, double? Minutes, string Source);

    /// <summary>Stops without a map position keep their place at the end.</summary>
    public async Task<Plan> BestOrderAsync(double fromLat, double fromLng, double backLat, double backLng, IReadOnlyList<StopPoint> stops, CancellationToken ct)
    {
        var placed = stops.Where(s => s.Lat is not null && s.Lng is not null).ToList();
        var rest = stops.Where(s => s.Lat is null || s.Lng is null).Select(s => s.Id).ToList();
        if (placed.Count <= 1) return new Plan(placed.Select(s => s.Id).Concat(rest).ToList(), null, null, "none");
        var key = (await ai.GetSettingsAsync(ct)).TomTomApiKey?.Trim();
        if (!string.IsNullOrWhiteSpace(key) && placed.Count <= 140)
        {
            try
            {
                string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
                var pts = string.Join(":", new[] { $"{F(fromLat)},{F(fromLng)}" }.Concat(placed.Select(s => $"{F(s.Lat!.Value)},{F(s.Lng!.Value)}")).Append($"{F(backLat)},{F(backLng)}"));
                var url = $"https://api.tomtom.com/routing/1/calculateRoute/{pts}/json?computeBestOrder=true&traffic=true&routeType=fastest&travelMode=car&routeRepresentation=summaryOnly&key={Uri.EscapeDataString(key)}";
                using var c = http.CreateClient("geo");
                c.Timeout = TimeSpan.FromSeconds(25);
                using var doc = JsonDocument.Parse(await c.GetStringAsync(url, ct));
                var root = doc.RootElement;
                var sum = root.GetProperty("routes")[0].GetProperty("summary");
                var opt = root.GetProperty("optimizedWaypoints").EnumerateArray()
                    .Select(w => (provided: w.GetProperty("providedIndex").GetInt32(), optimized: w.GetProperty("optimizedIndex").GetInt32()))
                    .OrderBy(w => w.optimized).Select(w => placed[w.provided].Id).ToList();
                if (opt.Count == placed.Count)
                    return new Plan(opt.Concat(rest).ToList(), Math.Round(sum.GetProperty("lengthInMeters").GetDouble() / 1000, 1),
                        Math.Round(sum.GetProperty("travelTimeInSeconds").GetDouble() / 60), "TomTom");
            }
            catch (Exception ex) { log.LogWarning(ex, "TomTom best order failed; nearest-next used"); }
        }
        var order = FleetCalc.OrderStops(fromLat, fromLng, placed, false);
        double km = 0; double la = fromLat, lo = fromLng;
        foreach (var id in order) { var s = placed.First(x => x.Id == id); km += GeoMath.HaversineKm(la, lo, s.Lat!.Value, s.Lng!.Value) * 1.3; la = s.Lat!.Value; lo = s.Lng!.Value; }
        km += GeoMath.HaversineKm(la, lo, backLat, backLng) * 1.3;
        return new Plan(order.Concat(rest).ToList(), Math.Round(km, 1), null, "nearest");
    }
}
