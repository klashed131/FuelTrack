// v0.15: push notification setup and phone registration. (c) 2026 Faraz Moula. All rights reserved.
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
public class PushController(AppDbContext db, PushService push) : ControllerBase
{
    public record Register(string Token, string? Platform);
    public record Setup(string? TeamId, string? KeyId, string? BundleId, bool Sandbox, string? KeyP8);

    /// <summary>The phone sends its push token after sign-in.</summary>
    [HttpPost("api/push/register")]
    public async Task<IActionResult> RegisterDevice([FromBody] Register r, CancellationToken ct)
    {
        var tok = (r.Token ?? "").Trim();
        if (tok.Length is < 20 or > 200) return BadRequest();
        var d = await db.PushDevices.FirstOrDefaultAsync(x => x.Token == tok, ct);
        if (d is null) db.PushDevices.Add(d = new PushDevice { Token = tok });
        d.EmployeeId = User.UserId(); d.Platform = r.Platform ?? "ios"; d.LastSeenUtc = DateTime.UtcNow; d.LastError = null;
        await db.SaveChangesAsync(ct);
        return Ok(new { ok = true });
    }

    [HttpGet("api/admin/push")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var s = await PushService.LoadAsync(db, ct);
        return Ok(new { s.TeamId, s.KeyId, s.BundleId, s.Sandbox, hasKey = !string.IsNullOrWhiteSpace(s.KeyP8), ready = s.Ready,
            phones = await db.PushDevices.CountAsync(d => d.LastError == null, ct) });
    }

    [HttpPut("api/admin/push")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> Save([FromBody] Setup r, CancellationToken ct)
    {
        async Task Set(string k, string? v)
        {
            var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == k, ct);
            if (row is null) db.AppSettings.Add(new AppSetting { Key = k, Value = v ?? "" }); else row.Value = v ?? "";
        }
        await Set(PushService.KTeam, r.TeamId?.Trim()); await Set(PushService.KKey, r.KeyId?.Trim());
        await Set(PushService.KBundle, string.IsNullOrWhiteSpace(r.BundleId) ? "ae.tarahum.fueltrack" : r.BundleId.Trim());
        await Set(PushService.KSandbox, r.Sandbox ? "true" : "false");
        if (!string.IsNullOrWhiteSpace(r.KeyP8)) await Set(PushService.KP8, r.KeyP8.Trim());
        await db.SaveChangesAsync(ct);
        push.Reset();
        return Ok(new { ok = true });
    }

    /// <summary>Sends a test push to the developer's own phones.</summary>
    [HttpPost("api/admin/push/test")]
    [Authorize(Policy = Policies.DeveloperOnly)]
    public async Task<IActionResult> Test(CancellationToken ct)
    {
        var s = await PushService.LoadAsync(db, ct);
        if (!s.Ready) return BadRequest(new { message = "Enter the Team ID, Key ID and the .p8 key first." });
        var mine = await db.PushDevices.Where(d => d.EmployeeId == User.UserId()).ToListAsync(ct);
        if (mine.Count == 0) return BadRequest(new { message = "Your phone has not registered for push yet. Open the app once (signed in) after installing the TestFlight version." });
        var res = new List<string>();
        foreach (var d in mine) { var (ok, why) = await push.SendAsync(s, d.Token, "Tarahum Logistics", "Push notifications work.", null, ct); res.Add(ok ? "sent" : why ?? "failed"); }
        return Ok(new { message = string.Join(", ", res) });
    }
}
