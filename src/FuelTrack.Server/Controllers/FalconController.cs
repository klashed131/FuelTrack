// v0.17.49 (agreed 29 Dec 2026): Falcon GPS tracker settings, status, test and per-vehicle data. (c) 2026 Faraz Moula. All rights reserved.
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
[Route("api/falcon")]
public class FalconController(AppDbContext db, FalconSync sync, AuditService audit) : ControllerBase
{
    async Task<bool> OfficeAsync(CancellationToken ct)
    {
        var me = await db.Employees.AsNoTracking().FirstAsync(e => e.Id == User.UserId(), ct);
        return me.FleetRole == FleetRole.Supervisor || User.IsAdmin() || User.Role() == UserRole.Manager;
    }
    async Task<string?> Get(string k, CancellationToken ct) => (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == k, ct))?.Value;

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        await FalconSync.SeedAsync(db, ct);   // v0.17.50: trackers from Falcon's device list, by plate
        var fleet = await db.FleetVehicles.AsNoTracking().Where(v => v.IsActive).Select(v => new { v.Id, plate = v.PlateNo, imei = v.TrackerImei, kind = "fleet" }).ToListAsync(ct);
        var cars = await db.Vehicles.AsNoTracking().Where(v => v.IsActive && (v.Ownership == "TarahumAssigned" || v.Ownership == "TarahumPool" || v.TrackerImei != null)).Select(v => new { v.Id, plate = v.PlateNumber, imei = v.TrackerImei, kind = "car" }).ToListAsync(ct);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
        var days = await db.FalconDays.AsNoTracking().Where(d => d.Date == today).ToListAsync(ct);
        var lives = await db.FalconLives.AsNoTracking().ToListAsync(ct);
        var urls = new Dictionary<string, string?>();
        foreach (var k in FalconSync.Defaults.Keys) urls[k.Replace("Falcon.", "")] = await FalconSync.UrlAsync(db, k, ct);
        return Ok(new
        {
            urls,
            lastOk = await Get(FalconSync.KeyLastOk, ct), lastError = await Get(FalconSync.KeyLastError, ct),
            username = await Get(FalconSync.KeyUser, ct), hasPassword = !string.IsNullOrEmpty(await Get(FalconSync.KeyPass, ct)),
            tokenUrl = await Get(FalconSync.KeyTokenUrl, ct) ?? FalconSync.DefaultTokenUrl, frequencySec = FalconSync.FrequencySec,
            vehicles = fleet.Concat(cars).OrderBy(v => v.plate).Select(v => new { v.Id, v.plate, v.imei, v.kind,
                today = days.FirstOrDefault(d => d.VehicleId == v.Id) is { } d ? new { d.RunningKm, d.RunMin, d.IdleMin, d.MaxKmh, d.Speeding, updated = d.UpdatedUtc } : null,
                live = lives.FirstOrDefault(l => l.VehicleId == v.Id) is { } l ? new { l.Lat, l.Lng, l.SpeedKmh, l.Ignition, l.Status, l.Place, l.LastDataUtc, l.InactiveDays,
                    silentHours = l.LastDataUtc is DateTime ld ? Math.Round((DateTime.UtcNow - ld).TotalHours, 1) : (double?)null } : null }),
        });
    }

    public record SettingsReq(Dictionary<string, string?> Urls, string? Username = null, string? Password = null, string? TokenUrl = null, int? FrequencySec = null);

    [HttpPut("settings")]
    public async Task<IActionResult> Save(SettingsReq r, CancellationToken ct)
    {
        if (!User.IsAdmin()) return Forbid();
        foreach (var k in FalconSync.Defaults.Keys)
        {
            if (r.Urls is null || !r.Urls.TryGetValue(k.Replace("Falcon.", ""), out var v)) continue;
            var val = (v ?? "").Trim();
            if (val.Length == 0) val = "-";   // emptied on purpose = switched off
            if (val != "-" && !Uri.TryCreate(val, UriKind.Absolute, out _)) return BadRequest(new { message = "That address is not a web address." });
            var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == k, ct);
            if (row is null) db.AppSettings.Add(new AppSetting { Key = k, Value = val }); else row.Value = val;
        }
        // v0.17.76: the Falcon login (the password is only replaced when a new one is typed)
        async Task Put(string k, string v) { var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == k, ct); if (row is null) db.AppSettings.Add(new AppSetting { Key = k, Value = v }); else row.Value = v; }
        if (r.Username is not null) await Put(FalconSync.KeyUser, r.Username.Trim());
        if (!string.IsNullOrEmpty(r.Password)) await Put(FalconSync.KeyPass, r.Password.Trim());
        if (!string.IsNullOrWhiteSpace(r.TokenUrl)) { if (!Uri.TryCreate(r.TokenUrl.Trim(), UriKind.Absolute, out _)) return BadRequest(new { message = "The login address is not a web address." }); await Put(FalconSync.KeyTokenUrl, r.TokenUrl.Trim()); }
        FalconSync.ForgetToken();
        if (r.FrequencySec is int fq && fq >= 2) { await Put("Falcon.FrequencySec", Math.Min(3600, fq).ToString()); FalconSync.FrequencySec = Math.Min(3600, fq); }
        await db.AppSettings.Where(x => x.Key == FalconSync.KeyPerImei).ExecuteDeleteAsync(ct);
        audit.Log(User.UserId(), "FalconSettings", "AppSetting", null, "Falcon API addresses saved");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    public record ImeiReq(Guid VehicleId, string? Imei);

    /// <summary>The tracker IMEI of a van or car (one IMEI belongs to one vehicle).</summary>
    [HttpPut("imei")]
    public async Task<IActionResult> SetImei(ImeiReq r, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var imei = new string((r.Imei ?? "").Where(char.IsDigit).ToArray());
        if (imei.Length is > 0 and (< 10 or > 20)) return BadRequest(new { message = "A tracker IMEI is a 15-digit number." });
        var fv = await db.FleetVehicles.FirstOrDefaultAsync(x => x.Id == r.VehicleId, ct);
        var cv = fv is null ? await db.Vehicles.FirstOrDefaultAsync(x => x.Id == r.VehicleId, ct) : null;
        if (fv is null && cv is null) return NotFound();
        if (imei.Length > 0)
        {
            var other = await db.FleetVehicles.AsNoTracking().Where(x => x.TrackerImei == imei && x.Id != r.VehicleId).Select(x => x.PlateNo).FirstOrDefaultAsync(ct)
                ?? await db.Vehicles.AsNoTracking().Where(x => x.TrackerImei == imei && x.Id != r.VehicleId).Select(x => x.PlateNumber).FirstOrDefaultAsync(ct);
            if (other is not null) return Conflict(new { message = $"This IMEI is already on {other}. One tracker belongs to one vehicle." });
        }
        if (fv is not null) { fv.TrackerImei = imei.Length > 0 ? imei : null; fv.TrackerOffsetKm = null; }
        else { cv!.TrackerImei = imei.Length > 0 ? imei : null; cv.TrackerOffsetKm = null; }
        audit.Log(User.UserId(), "TrackerImeiSet", fv is not null ? nameof(FleetVehicle) : nameof(Vehicle), r.VehicleId, imei);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Asks Falcon now for one IMEI (today so far) and shows what came back - to check the link.</summary>
    [HttpPost("test")]
    public async Task<IActionResult> Test([FromBody] ImeiReq r, CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var url = await FalconSync.UrlAsync(db, FalconSync.KeyTravelUrl, ct);
        if (string.IsNullOrWhiteSpace(url)) return BadRequest(new { message = "Save the Travel Summary address first." });
        var imei = new string((r.Imei ?? "").Where(char.IsDigit).ToArray());
        if (imei.Length < 10) return BadRequest(new { message = "Type the tracker IMEI." });
        var now = DateTime.UtcNow.AddHours(4);
        try { return Ok(await sync.PullAsync(url, new[] { imei }, now.Date, now, ct)); }
        catch (FalconSync.LaterException) { return BadRequest(new { message = $"Falcon allows each report once every {FalconSync.FrequencySec} seconds and it was just asked - press Test again in a minute (the list already shows the latest answer)." }); }
        catch (Exception ex) { return BadRequest(new { message = "Falcon did not answer: " + ex.Message }); }
    }

    /// <summary>v0.17.82 (asked 31 Dec 2026): EVERY vehicle with a Falcon tracker on the live map - fleet vans, Tarahum cars and any other
    /// tracker Falcon sends - at its real tracker position, whether it is working, idle or off.</summary>
    [HttpGet("map")]
    public async Task<IActionResult> Map(CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        string Clean(string? s) => new((s ?? "").Where(char.IsDigit).ToArray());
        var vans = await db.FleetVehicles.AsNoTracking().Where(v => v.IsActive).Select(v => new { v.Id, plate = v.PlateNo, v.Name, v.TrackerImei }).ToListAsync(ct);
        var cars = await db.Vehicles.AsNoTracking().Where(v => v.IsActive && v.TrackerImei != null && v.TrackerImei != "").Select(v => new { v.Id, plate = v.PlateNumber, Name = (string?)null, v.TrackerImei }).ToListAsync(ct);
        var lives = await db.FalconLives.AsNoTracking().Where(l => l.Lat != null && l.Lng != null).ToListAsync(ct);
        var since = DateTime.UtcNow.AddHours(-18);
        var working = await db.FleetDays.AsNoTracking().Where(d => d.Status == FleetDayStatus.Active && d.StartUtc >= since).Select(d => d.VehicleId).ToListAsync(ct);
        var known = new Dictionary<string, (Guid Id, string Plate, string? Name, string Kind)>();
        foreach (var v in vans) if (!string.IsNullOrEmpty(v.TrackerImei)) known.TryAdd(Clean(v.TrackerImei), (v.Id, v.plate, v.Name, "van"));
        foreach (var c in cars) known.TryAdd(Clean(c.TrackerImei), (c.Id, c.plate, c.Name, "car"));
        var rows = lives.Select(l =>
        {
            var k = known.TryGetValue(l.Imei, out var kk) ? kk : ((Guid Id, string Plate, string? Name, string Kind)?)null;
            return new
            {
                id = k?.Id.ToString() ?? "imei-" + l.Imei, plate = k?.Plate ?? l.Plate ?? l.Imei, name = k?.Name, kind = k?.Kind ?? "tracker",
                working = k is not null && working.Contains(k.Value.Id), lat = l.Lat, lng = l.Lng, speedKmh = l.SpeedKmh, ignition = l.Ignition, place = l.Place,
                minutesAgo = l.LastDataUtc is DateTime t ? Math.Round((DateTime.UtcNow - t).TotalMinutes) : (double?)null,
            };
        }).OrderBy(x => x.plate).ToList();
        return Ok(new { vehicles = rows });
    }

    /// <summary>v0.17.76: tries the Falcon login now and shows the answer.</summary>
    [HttpPost("login-test")]
    public async Task<IActionResult> LoginTest(CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        try
        {
            var t = await sync.TokenAsync(true, ct);
            if (t is null) return BadRequest(new { message = "Save the Falcon username and password first." });
            return Ok(new { ok = true, message = $"Login OK – Falcon gave a token (…{t[^Math.Min(4, t.Length)..]})." });
        }
        catch (Exception ex) { return BadRequest(new { message = ex.Message }); }
    }

    /// <summary>Pull everything now (instead of waiting up to 2 minutes).</summary>
    [HttpPost("sync")]
    public async Task<IActionResult> SyncNow(CancellationToken ct)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        // v0.17.78: Falcon allows calls only every so often - the collection runs in the background and the page answers at once
        FalconSync.Poke();
        return Ok(new { ok = true, started = true });
    }

    /// <summary>A vehicle's tracker days (vehicle page).</summary>
    [HttpGet("vehicle/{id:guid}")]
    public async Task<IActionResult> Vehicle(Guid id, [FromQuery] int days = 31, CancellationToken ct = default)
    {
        if (!await OfficeAsync(ct)) return Forbid();
        var from = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4)).AddDays(-Math.Clamp(days, 1, 366));
        return Ok(await db.FalconDays.AsNoTracking().Where(d => d.VehicleId == id && d.Date >= from).OrderByDescending(d => d.Date).ToListAsync(ct));
    }
}
