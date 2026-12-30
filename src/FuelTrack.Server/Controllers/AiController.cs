// v0.13.5: Tarahum AI helpers the app calls directly (any signed-in user).
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Server.Auth;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/ai")]
public class AiController(AiService ai) : ControllerBase
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (DateTime Last, DateOnly Day, int Count)> liveUse = new();

    /// <summary>v0.13.13: live item camera. A small frame (about 640 px) every few seconds: items in view with a box, type,
    /// brand, condition and value. Limited per person (one frame every 2.5 s, 800 a day) so the free Gemini limit stays
    /// available for the real readings of the photos.</summary>
    private static DateTime pausedUntil = DateTime.MinValue;
    private static string? pausedWhy;

    [HttpPost("live-scan")]
    [RequestSizeLimit(3_000_000)]
    public async Task<IActionResult> LiveScan(IFormFile frame, [FromQuery] bool single, [FromQuery] bool marked, CancellationToken ct)
    {
        var me = User.UserId();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
        var u = liveUse.GetValueOrDefault(me);
        if (u.Day != today) u = (DateTime.MinValue, today, 0);
        if (DateTime.UtcNow - u.Last < TimeSpan.FromSeconds(single ? 0.5 : 0.9)) return Ok(new { ok = false, wait = true });
        // v0.13.24: live prices switch by themselves - while Gemini's allowance or credit is used up the camera shows the
        // iPhone's own names and the details come when an item is captured; live prices come back when Google allows again
        var mode = (await ai.GetSettingsAsync(ct)).LivePrices;
        if (mode == "off") return Ok(new { ok = false, paused = true, retryIn = 300, message = "Live prices are off (Settings → AI services)." });
        if (mode != "on" && DateTime.UtcNow < pausedUntil)
            return Ok(new { ok = false, paused = true, retryIn = (int)Math.Max(15, (pausedUntil - DateTime.UtcNow).TotalSeconds), message = pausedWhy });
        if (u.Count >= 1000) return Ok(new { ok = false, message = "Live reading is paused for today. Photos are still read by Tarahum AI." });
        liveUse[me] = (DateTime.UtcNow, today, u.Count + 1);
        if (!await ai.VisionReadyAsync(ct)) return Ok(new { ok = false, message = "Tarahum AI is not set up." });
        await using var ms = new MemoryStream();
        await frame.CopyToAsync(ms, ct);
        var items = await ai.LiveScanAsync(ms.ToArray(), ct, single, me, marked);
        if (items is null)
        {
            if (mode != "on" && AiService.LastGeminiStatus is 429 or 402)
            {
                var now = DateTime.UtcNow;
                var noon = now.Date.AddHours(8);   // Google resets daily limits at midnight Pacific = 12:00 noon in Dubai
                pausedUntil = AiService.LastGeminiStatus == 402 ? now.AddMinutes(10)
                    : AiService.LastGeminiDaily ? (noon > now ? noon : noon.AddDays(1)) : now.AddSeconds(60);
                pausedWhy = AiService.LastGeminiError;
                return Ok(new { ok = false, paused = true, retryIn = (int)(pausedUntil - now).TotalSeconds, message = pausedWhy });
            }
            return Ok(new { ok = false, message = AiService.LastGeminiError });
        }
        return Ok(new { ok = true, engine = AiService.LastLiveEngine, took = AiService.LastLiveMs, items = items.Select(i => new { box = i.Box, i.Type, i.Brand, i.Score, i.ValueLowAed, i.ValueHighAed, i.Branded, i.Electrical, i.Count, set = i.Set }) });
    }

    /// <summary>v0.13.7: reads the odometer photo right after the scan, so the driver can correct a misread number.</summary>
    [HttpPost("read-odometer")]
    [RequestSizeLimit(15_000_000)]
    public async Task<IActionResult> ReadOdometer(IFormFile photo, [FromForm] int? digits, CancellationToken ct)
    {
        if (!await ai.VisionReadyAsync(ct)) return Ok(new { ok = false });
        await using var ms = new MemoryStream();
        await photo.CopyToAsync(ms, ct);
        var r = await ai.ReadOdometerAsync(ms.ToArray(), digits, ct);
        return Ok(new { ok = r?.Km is not null, km = r?.Km, guess = r?.Guess, box = r?.Box, status = r?.Status, note = r?.Note, showsOdometer = r?.ShowsOdometer });   // v0.15; v0.17.40 box + best guess
    }

    /// <summary>Reads a fuel bill photo before it is saved, so the app can correct what the phone's own reading got wrong.</summary>
    [HttpPost("read-receipt")]
    [RequestSizeLimit(15_000_000)]
    public async Task<IActionResult> ReadReceipt(IFormFile photo, CancellationToken ct)
    {
        if (!await ai.VisionReadyAsync(ct)) return Ok(new { ok = false, message = "Tarahum AI is not set up." });
        await using var ms = new MemoryStream();
        await photo.CopyToAsync(ms, ct);
        var r = await ai.ReadFuelReceiptAsync(ms.ToArray(), ct);
        if (r is null) return Ok(new { ok = false, message = AiService.LastGeminiError ?? "Tarahum AI could not read the bill." });
        // the bill's own arithmetic decides when litres x price and the total disagree
        var litres = r.Litres; var price = r.PricePerLitre; var total = r.TotalAed;
        if (litres is double l && price is decimal p && total is decimal t && Math.Abs((decimal)l * p - t) > Math.Max(1m, t * 0.02m))
            price = l > 0 ? Math.Round(t / (decimal)l, 2) : price;
        return Ok(new
        {
            ok = r.IsFuelReceipt, r.Station, r.ReceiptNo, r.DateTime, r.Grade, litres, pricePerLitre = price, totalAed = total, r.Note,
            message = r.IsFuelReceipt ? null : "This does not look like a fuel receipt.",
        });
    }
}
