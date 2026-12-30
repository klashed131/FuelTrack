// v0.17.21: the Tarahum office — where it is (read from its Google Maps link) and the radius inside which a car is "at the office".
// Shown on every map in the portal and the app. (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
public class OfficeController(AppDbContext db, SettingsService settings, IServiceScopeFactory scopes, IHttpClientFactory http, ILogger<DonorLocator> log) : ControllerBase
{
    [HttpGet("api/office")]
    public async Task<IActionResult> Get()
    {
        var s = await settings.GetAsync();
        return Ok(new { name = PlacesService.OfficeName, lat = s.OfficeLat, lng = s.OfficeLng, radiusM = s.OfficeRadiusM, link = s.OfficeMapLink,
            fromLink = s.OfficeMapLink != null && s.OfficeLinkResolved == s.OfficeMapLink, lateAt = s.FleetLateAt });
    }

    public record OfficeIn(string? Link, double? RadiusM, double? Lat, double? Lng);

    /// <summary>Admin: paste the office's Google Maps link (the server reads the position) or type the coordinates; set the radius.</summary>
    [HttpPost("api/admin/office")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Save(OfficeIn x, CancellationToken ct)
    {
        var s = await settings.GetAsync();
        var radius = x.RadiusM is double r && r >= 100 && r <= 3000 ? r : s.OfficeRadiusM;
        if (x.Lat is double la && x.Lng is double lo)
        {
            if (la is < 22 or > 27 || lo is < 51 or > 57) return BadRequest(new { message = "Those coordinates are not in the UAE." });
            await settings.SaveAsync(s with { OfficeLat = la, OfficeLng = lo, OfficeRadiusM = radius, OfficeLinkResolved = s.OfficeMapLink });
        }
        else
        {
            var link = string.IsNullOrWhiteSpace(x.Link) ? s.OfficeMapLink : x.Link.Trim();
            await settings.SaveAsync(s with { OfficeMapLink = link, OfficeRadiusM = radius });
            if (link != s.OfficeLinkResolved || !string.IsNullOrWhiteSpace(x.Link))
            {
                var ok = await new DonorLocator(scopes, http, log).OfficeAsync(db, ct, force: true);
                if (!ok) return BadRequest(new { message = "The location could not be read from that link. Open the place in Google Maps, tap Share, copy the link and paste it again – or type the coordinates." });
            }
        }
        return await Get();
    }
}
