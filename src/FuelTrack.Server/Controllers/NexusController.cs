// v0.17.61 (Tarahum Nexus, agreed with Faraz Moula, 30 Dec 2026): the first API link between Tarahum BMS and Tarahum Logistics.
// BMS sends an Emirates ID photo; Tarahum AI (already set up here) finds the card, says how to crop and turn it, and reads it.
// BMS proves who it is with a link key made here (only its SHA-256 is stored) and pasted into BMS by the super user.
// Photos are not stored here. (c) 2026 Faraz Moula. All rights reserved.
using System.Security.Cryptography;
using System.Text;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Route("api/nexus")]
public class NexusController(AppDbContext db, AiService ai, AuditService audit) : ControllerBase
{
    const string KeyHash = "Nexus.BmsKeyHash", KeyMade = "Nexus.BmsKeyMade", KeyUsed = "Nexus.BmsLastUsed", KeyCount = "Nexus.BmsReads";

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.Trim())));

    async Task<string?> Get(string k, CancellationToken ct) => (await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == k, ct))?.Value;
    async Task Set(string k, string v, CancellationToken ct)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == k, ct);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = k, Value = v }); else row.Value = v;
    }

    /// <summary>The link's state for the Settings page (super user).</summary>
    [HttpGet("link")]
    [Authorize]
    public async Task<IActionResult> Link(CancellationToken ct)
    {
        if (!User.IsSuper()) return Forbid();
        return Ok(new { hasKey = await Get(KeyHash, ct) is not null, made = await Get(KeyMade, ct), lastUsed = await Get(KeyUsed, ct), reads = await Get(KeyCount, ct) ?? "0", aiReady = await ai.VisionReadyAsync(ct) });
    }

    /// <summary>Makes a new link key (the old one stops working). The key is shown once.</summary>
    [HttpPost("link/new")]
    [Authorize]
    public async Task<IActionResult> NewKey(CancellationToken ct)
    {
        if (!User.IsSuper()) return Forbid();
        var key = "tnx_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        await Set(KeyHash, Hash(key), ct);
        await Set(KeyMade, DateTime.UtcNow.ToString("o"), ct);
        audit.Log(User.UserId(), "NexusBmsKeyMade", "AppSetting", null, "A new Tarahum BMS link key was made (the old one stopped working).");
        await db.SaveChangesAsync(ct);
        // v0.18.0: the new key is put into BMS by itself (no copying); if BMS can't be reached it is shown to copy by hand
        var (code, body) = await NexusGateway.BmsCallAsync(db, HttpMethod.Post, "/api/nexus/sync", new { key }, ct);
        var sent = code == 200;
        return Ok(new { key = sent ? null : key, sentToBms = sent, bmsMessage = sent ? null : (code == 0 ? "Tarahum BMS could not be reached: " + body : NexusGateway.BmsMessage(body)) });
    }

    public record ReadIdIn(string Image);

    /// <summary>Tarahum BMS: read one Emirates ID photo. Header X-Nexus-Key. Body { image: base64 JPEG/PNG }.</summary>
    [HttpPost("read-id")]
    [AllowAnonymous]
    [RequestSizeLimit(15_000_000)]
    public async Task<IActionResult> ReadId([FromBody] ReadIdIn r, CancellationToken ct)
    {
        var given = Request.Headers["X-Nexus-Key"].ToString();
        var stored = await Get(KeyHash, ct);
        if (stored is null || given.Length < 10 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(given)), Encoding.ASCII.GetBytes(stored)))
            return Unauthorized(new { message = "The Tarahum BMS link key is not valid. Make a new key in Tarahum Logistics → Settings → Tarahum BMS link." });
        if (!await ai.VisionReadyAsync(ct)) return StatusCode(503, new { message = "Tarahum AI is not set up in Tarahum Logistics." });
        byte[] img;
        try { var data = r.Image.Contains(',') ? r.Image[(r.Image.IndexOf(',') + 1)..] : r.Image; img = Convert.FromBase64String(data); }
        catch { return BadRequest(new { message = "The photo could not be read." }); }
        if (img.Length < 1000 || img.Length > 12_000_000) return BadRequest(new { message = "Send one ID photo up to 12 MB." });
        var x = await ai.ReadEmiratesIdAsync(img, ct);
        if (x is null) return StatusCode(503, new { message = AiService.LastGeminiError ?? "Tarahum AI could not read the photo right now." });
        await Set(KeyUsed, DateTime.UtcNow.ToString("o"), ct);
        await Set(KeyCount, ((int.TryParse(await Get(KeyCount, ct), out var n) ? n : 0) + 1).ToString(), ct);
        await db.SaveChangesAsync(ct);
        // the number's check digit (Luhn) confirms it was read right
        var digits = new string((x.Number ?? "").Where(char.IsDigit).ToArray());
        var numberOk = digits.Length == 15 && digits.StartsWith("784") && Luhn(digits);
        return Ok(new
        {
            ok = true, isEmiratesId = x.IsEmiratesId, side = x.Side, number = numberOk ? $"{digits[..3]}-{digits[3..7]}-{digits[7..14]}-{digits[14..]}" : null,
            numberRead = x.Number, numberCheck = numberOk, nameEn = x.NameEn, nameAr = x.NameAr, dob = x.Dob, expiry = x.Expiry, issue = x.Issue,
            nationality = x.Nationality, sex = x.Sex, box = x.Box, rotate = x.Rotate, readable = x.Readable, note = x.Note,
        });
    }

    static bool Luhn(string d)
    {
        var sum = 0;
        for (var i = 0; i < d.Length; i++)
        {
            var v = d[d.Length - 1 - i] - '0';
            if (i % 2 == 1) { v *= 2; if (v > 9) v -= 9; }
            sum += v;
        }
        return sum % 10 == 0;
    }
}
