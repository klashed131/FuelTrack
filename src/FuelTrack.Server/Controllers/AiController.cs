// v0.13.5: Tarahum AI helpers the app calls directly (any signed-in user).
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/ai")]
public class AiController(AiService ai) : ControllerBase
{
    /// <summary>v0.13.7: reads the odometer photo right after the scan, so the driver can correct a misread number.</summary>
    [HttpPost("read-odometer")]
    [RequestSizeLimit(15_000_000)]
    public async Task<IActionResult> ReadOdometer(IFormFile photo, [FromForm] int? digits, CancellationToken ct)
    {
        if (!await ai.VisionReadyAsync(ct)) return Ok(new { ok = false });
        await using var ms = new MemoryStream();
        await photo.CopyToAsync(ms, ct);
        var r = await ai.ReadOdometerAsync(ms.ToArray(), digits, ct);
        return Ok(new { ok = r?.Km is not null, km = r?.Km, status = r?.Status, note = r?.Note });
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
