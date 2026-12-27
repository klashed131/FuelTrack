using FuelTrack.Server.Auth;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FuelTrack.Server.Controllers;

/// <summary>v0.14.2: Clean data (developer only): test donors, card balances, fresh start.</summary>
[ApiController]
[Route("api/admin/cleanup")]
[Authorize(Policy = Policies.DeveloperOnly)]
public class CleanupController(DataCleanupService cleanup) : ControllerBase
{
    public record DeleteDonors(List<string> Keys);
    public record CardBalance(Guid CardId, decimal BalanceAed);
    public record FreshStart(string Confirm, List<string>? Parts = null);

    [HttpGet("donors")]
    public async Task<IActionResult> Donors(CancellationToken ct) => Ok(await cleanup.DonorsAsync(ct));

    [HttpPost("donors/delete")]
    public async Task<IActionResult> DeleteDonorsAsync([FromBody] DeleteDonors body, CancellationToken ct)
    {
        if (body.Keys is null || body.Keys.Count == 0) return BadRequest(new { error = "Tick at least one donor." });
        return Ok(new { message = await cleanup.DeleteDonorsAsync(body.Keys, User.UserId(), ct) });
    }

    [HttpGet("cards")]
    public async Task<IActionResult> Cards(CancellationToken ct) => Ok(await cleanup.CardsAsync(ct));

    [HttpPost("cards")]
    public async Task<IActionResult> SetCards([FromBody] List<CardBalance> rows, CancellationToken ct) =>
        Ok(new { message = await cleanup.SetBalancesAsync(rows.Select(r => (r.CardId, r.BalanceAed)), User.UserId(), ct) });

    [HttpGet("counts")]
    public async Task<IActionResult> Counts(CancellationToken ct) => Ok(await cleanup.CountsAsync(ct));

    [HttpPost("fresh-start")]
    public async Task<IActionResult> Fresh([FromBody] FreshStart body, CancellationToken ct)
    {
        if (!string.Equals(body.Confirm?.Trim(), "DELETE", StringComparison.Ordinal)) return BadRequest(new { error = "Type DELETE in capitals to confirm." });
        try { return Ok(new { message = await cleanup.FreshStartAsync(User.UserId(), ct, body.Parts) }); }
        catch (Exception ex) { return BadRequest(new { error = "Fresh start stopped: " + ex.Message + " Nothing was deleted." }); }
    }
}
