// Named places and home location (v0.11). (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Core.Calc;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/places")]
public class PlacesController(AppDbContext db, PlacesService places) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await db.Places.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.Name)
            .Select(p => new { p.Id, p.Name, p.Lat, p.Lng, p.RadiusM, p.CreatedById }).ToListAsync(ct));

    /// <summary>Unnamed spots the signed-in person keeps starting or ending trips at (3+ times): the app asks to name them once.</summary>
    [HttpGet("suggest")]
    public async Task<IActionResult> Suggest(CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        var skipped = (await db.AppSettings.AsNoTracking().Where(a => a.Key == "Places.Skip." + me.Id).Select(a => a.Value).FirstOrDefaultAsync(ct)) ?? "";
        var list = (await places.SuggestAsync(me, ct)).Where(c => !skipped.Split(';').Contains(Key(c.Lat, c.Lng)));
        return Ok(list.Select(c => new { lat = c.Lat, lng = c.Lng, visits = c.Visits, key = Key(c.Lat, c.Lng) }));
    }

    private static string Key(double lat, double lng) => $"{Math.Round(lat, 3)},{Math.Round(lng, 3)}";

    /// <summary>"Not now" on a suggestion: don't ask about that spot again.</summary>
    [HttpPost("suggest/skip")]
    public async Task<IActionResult> Skip([FromBody] SkipRequest r, CancellationToken ct)
    {
        var key = "Places.Skip." + User.UserId();
        var row = await db.AppSettings.FirstOrDefaultAsync(a => a.Key == key, ct);
        if (row is null) db.AppSettings.Add(row = new AppSetting { Key = key, Value = "" });
        row.Value = string.Join(';', row.Value.Split(';', StringSplitOptions.RemoveEmptyEntries).Append(r.Key).Distinct().TakeLast(100));
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
    public record SkipRequest(string Key);

    public record PlaceUpsert(string Name, double Lat, double Lng, double? RadiusM);

    /// <summary>Name a place. Trips that started or ended there get the name.</summary>
    [HttpPost]
    public async Task<IActionResult> Add([FromBody] PlaceUpsert r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 120) return BadRequest(new { message = "Give the place a short name." });
        var existing = (await places.AllAsync(ct)).FirstOrDefault(p => GeoMath.HaversineKm(r.Lat, r.Lng, p.Lat, p.Lng) * 1000 <= Math.Max(p.RadiusM, 100));
        if (existing is not null) return BadRequest(new { message = $"This place already has a name: {existing.Name}." });
        var p = new Place { Name = r.Name.Trim(), Lat = r.Lat, Lng = r.Lng, RadiusM = Math.Clamp(r.RadiusM ?? 150, 50, 1000), CreatedById = User.UserId() };
        db.Places.Add(p);
        await NameTripsAsync(p, ct);
        await db.SaveChangesAsync(ct);
        return Ok(new { p.Id, p.Name });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Edit(Guid id, [FromBody] PlaceUpsert r, CancellationToken ct)
    {
        var p = await db.Places.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (p.CreatedById != User.UserId() && !User.SeesEveryone()) return Forbid();
        if (string.IsNullOrWhiteSpace(r.Name)) return BadRequest(new { message = "Give the place a short name." });
        var old = p.Name;
        p.Name = r.Name.Trim(); p.Lat = r.Lat; p.Lng = r.Lng; p.RadiusM = Math.Clamp(r.RadiusM ?? p.RadiusM, 50, 1000); p.UpdatedUtc = DateTime.UtcNow;
        foreach (var t in await db.Trips.Where(t => t.StartPlace == old || t.EndPlace == old).ToListAsync(ct))
        { if (t.StartPlace == old) t.StartPlace = p.Name; if (t.EndPlace == old) t.EndPlace = p.Name; }
        await NameTripsAsync(p, ct);
        await db.SaveChangesAsync(ct);
        return Ok(new { p.Id, p.Name });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var p = await db.Places.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound();
        if (p.CreatedById != User.UserId() && !User.SeesEveryone()) return Forbid();
        p.IsActive = false;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private async Task NameTripsAsync(Place p, CancellationToken ct)
    {
        var d = p.RadiusM / 111_000.0 * 1.5;
        var near = await db.Trips.Where(t => (t.StartLat > p.Lat - d && t.StartLat < p.Lat + d && t.StartLng > p.Lng - d * 1.1 && t.StartLng < p.Lng + d * 1.1)
            || (t.EndLat > p.Lat - d && t.EndLat < p.Lat + d && t.EndLng > p.Lng - d * 1.1 && t.EndLng < p.Lng + d * 1.1)).ToListAsync(ct);
        foreach (var t in near)
        {
            if (t.StartPlace != "Home" && GeoMath.HaversineKm(t.StartLat, t.StartLng, p.Lat, p.Lng) * 1000 <= p.RadiusM) t.StartPlace = p.Name;
            if (t.EndLat is double la && t.EndLng is double lo && t.EndPlace != "Home" && GeoMath.HaversineKm(la, lo, p.Lat, p.Lng) * 1000 <= p.RadiusM) t.EndPlace = p.Name;
        }
    }
}

[ApiController]
[Authorize]
[Route("api/me/home")]
public class HomeLocationController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var e = await db.Employees.AsNoTracking().FirstAsync(x => x.Id == User.UserId(), ct);
        return Ok(new { saved = e.HomeLat != null, lat = e.HomeLat, lng = e.HomeLng });
    }

    public record HomeRequest(double Lat, double Lng);

    /// <summary>Optional. Private: only used to recognise trips from / to home; never shown on a map to others.</summary>
    [HttpPut]
    public async Task<IActionResult> Put([FromBody] HomeRequest r, CancellationToken ct)
    {
        var e = await db.Employees.FirstAsync(x => x.Id == User.UserId(), ct);
        e.HomeLat = Math.Round(r.Lat, 5); e.HomeLng = Math.Round(r.Lng, 5); e.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete]
    public async Task<IActionResult> Delete(CancellationToken ct)
    {
        var e = await db.Employees.FirstAsync(x => x.Id == User.UserId(), ct);
        e.HomeLat = null; e.HomeLng = null;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}
