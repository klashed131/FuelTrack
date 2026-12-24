// v0.14.4 (agreed with Faraz Moula, 24 Dec 2026): the TomTom map and route inside the app, loaded through this server so the
// TomTom key never goes to the phones. Google / Apple Maps can still be opened from the app.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Route("api/map")]
[Authorize]
public class MapController(AiService ai, IHttpClientFactory http, FileStorage files, ILogger<MapController> log) : ControllerBase
{
    private static readonly ConcurrentDictionary<string, (DateTime utc, byte[] png)> Traffic = new();

    /// <summary>Is the TomTom map available (key saved)? The app uses OpenStreetMap when not.</summary>
    [HttpGet("info")]
    public async Task<IActionResult> Info(CancellationToken ct) =>
        Ok(new { tomtom = !string.IsNullOrWhiteSpace((await ai.GetSettingsAsync(ct)).TomTomApiKey) });

    /// <summary>One map picture (256 px). layer = basic (streets, kept 14 days on the server) or traffic (live, kept 2 minutes).</summary>
    [HttpGet("tile/{layer}/{z:int}/{x:int}/{y:int}.png")]
    public async Task<IActionResult> Tile(string layer, int z, int x, int y, CancellationToken ct)
    {
        if (z is < 0 or > 22 || x < 0 || y < 0) return BadRequest();
        var key = (await ai.GetSettingsAsync(ct)).TomTomApiKey?.Trim();
        if (string.IsNullOrWhiteSpace(key)) return NotFound();
        var traffic = layer == "traffic";
        var id = $"{z}/{x}/{y}";
        if (traffic)
        {
            if (Traffic.TryGetValue(id, out var t) && (DateTime.UtcNow - t.utc).TotalMinutes < 2) return File(t.png, "image/png");
        }
        else
        {
            var path = files.Under("tilecache", "basic", z.ToString(), x.ToString(), y + ".png");
            if (System.IO.File.Exists(path) && (DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(path)).TotalDays < 14)
                return PhysicalFile(path, "image/png");
        }
        var url = traffic
            ? $"https://api.tomtom.com/traffic/map/4/tile/flow/relative0/{z}/{x}/{y}.png?tileSize=256&key={Uri.EscapeDataString(key)}"
            : $"https://api.tomtom.com/map/1/tile/basic/main/{z}/{x}/{y}.png?tileSize=256&view=Unified&language=en-GB&key={Uri.EscapeDataString(key)}";
        try
        {
            using var c = http.CreateClient("geo");
            var r = await c.GetAsync(url, ct);
            if (!r.IsSuccessStatusCode) return StatusCode((int)r.StatusCode);
            var png = await r.Content.ReadAsByteArrayAsync(ct);
            if (traffic)
            {
                Traffic[id] = (DateTime.UtcNow, png);
                if (Traffic.Count > 3000) foreach (var old in Traffic.Where(kv => (DateTime.UtcNow - kv.Value.utc).TotalMinutes > 2).Select(kv => kv.Key).ToList()) Traffic.TryRemove(old, out _);
            }
            else
            {
                var path = files.Under("tilecache", "basic", z.ToString(), x.ToString(), y + ".png");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await System.IO.File.WriteAllBytesAsync(path, png, ct);
            }
            Response.Headers.CacheControl = traffic ? "private, max-age=60" : "private, max-age=86400";
            return File(png, "image/png");
        }
        catch (Exception ex) { log.LogWarning(ex, "TomTom tile {Id} failed", id); return StatusCode(502); }
    }

    /// <summary>The road route with live traffic: line to draw, km and minutes. TomTom when a key is saved, else OpenStreetMap.</summary>
    [HttpGet("route")]
    public async Task<IActionResult> RouteLine([FromQuery] double fromLat, [FromQuery] double fromLng, [FromQuery] double toLat, [FromQuery] double toLng, CancellationToken ct)
    {
        string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        var key = (await ai.GetSettingsAsync(ct)).TomTomApiKey?.Trim();
        using var c = http.CreateClient("geo");
        if (!string.IsNullOrWhiteSpace(key))
        {
            try
            {
                var url = $"https://api.tomtom.com/routing/1/calculateRoute/{F(fromLat)},{F(fromLng)}:{F(toLat)},{F(toLng)}/json?traffic=true&travelMode=car&routeType=fastest&key={Uri.EscapeDataString(key)}";
                using var doc = JsonDocument.Parse(await c.GetStringAsync(url, ct));
                var route = doc.RootElement.GetProperty("routes")[0];
                var sum = route.GetProperty("summary");
                var pts = route.GetProperty("legs")[0].GetProperty("points").EnumerateArray()
                    .Select(p => new[] { Math.Round(p.GetProperty("latitude").GetDouble(), 6), Math.Round(p.GetProperty("longitude").GetDouble(), 6) }).ToList();
                return Ok(new { source = "TomTom", traffic = true, km = Math.Round(sum.GetProperty("lengthInMeters").GetDouble() / 1000, 1),
                    minutes = Math.Round(sum.GetProperty("travelTimeInSeconds").GetDouble() / 60), delayMinutes = Math.Round(sum.TryGetProperty("trafficDelayInSeconds", out var dl) ? dl.GetDouble() / 60 : 0),
                    points = Thin(pts) });
            }
            catch (Exception ex) { log.LogWarning(ex, "TomTom route failed"); }
        }
        try
        {
            var url = $"https://router.project-osrm.org/route/v1/driving/{F(fromLng)},{F(fromLat)};{F(toLng)},{F(toLat)}?overview=full&geometries=geojson";
            using var doc = JsonDocument.Parse(await c.GetStringAsync(url, ct));
            var route = doc.RootElement.GetProperty("routes")[0];
            var pts = route.GetProperty("geometry").GetProperty("coordinates").EnumerateArray()
                .Select(p => new[] { Math.Round(p[1].GetDouble(), 6), Math.Round(p[0].GetDouble(), 6) }).ToList();
            return Ok(new { source = "OpenStreetMap", traffic = false, km = Math.Round(route.GetProperty("distance").GetDouble() / 1000, 1),
                minutes = Math.Round(route.GetProperty("duration").GetDouble() / 60), delayMinutes = 0.0, points = Thin(pts) });
        }
        catch (Exception ex) { log.LogWarning(ex, "Route line failed"); return StatusCode(502, new { message = "The route could not be found right now." }); }
    }

    private static List<double[]> Thin(List<double[]> pts)
    {
        if (pts.Count <= 1500) return pts;
        var step = (int)Math.Ceiling(pts.Count / 1500.0);
        return pts.Where((_, i) => i % step == 0 || i == pts.Count - 1).ToList();
    }
}
