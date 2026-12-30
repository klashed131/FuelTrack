// Where Tarahum is and how far it is from the phone (v0.10.2): used when a trip starts away from Tarahum.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/route")]
public class RouteInfoController(SettingsService settings, RouteService routes) : ControllerBase
{
    /// <summary>Office location, straight-line km and the Salik-free road km from (lat, lng) to Tarahum.</summary>
    [HttpGet("office")]
    public async Task<IActionResult> Office([FromQuery] double? lat, [FromQuery] double? lng, CancellationToken ct)
    {
        var s = await settings.GetAsync();
        double? straight = null, road = null;
        var tollFree = true;
        if (lat is double la && lng is double lo)
        {
            straight = Math.Round(GeoMath.HaversineKm(la, lo, s.OfficeLat, s.OfficeLng), 2);
            if (straight > 0.5)
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(12));
                try { var r = await routes.TollFreeKmAsync(la, lo, s.OfficeLat, s.OfficeLng, cts.Token); road = r.Km is double k ? Math.Round(k, 1) : null; tollFree = r.TollFree; }
                catch { }
            }
        }
        return Ok(new { officeLat = s.OfficeLat, officeLng = s.OfficeLng, straightKm = straight, roadKm = road, tollFree, nearKm = s.OfficeRadiusM / 1000 });
    }
}
