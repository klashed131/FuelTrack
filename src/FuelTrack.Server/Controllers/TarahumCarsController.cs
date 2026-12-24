// v0.15 (agreed with Faraz Moula, 24 Dec 2026): Tarahum cars in the app - take and return with an odometer photo.
// (c) 2026 Faraz Moula. All rights reserved.
using FuelTrack.Server.Auth;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Authorize]
[Route("api/tarahum-cars")]
public class TarahumCarsController(CarCustodyService cars) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await cars.CarsAsync(User.UserId(), ct));

    [HttpPost("{id:guid}/take")]
    [RequestSizeLimit(20_000_000)]
    public Task<IActionResult> Take(Guid id, [FromForm] double km, [FromForm] double? lat, [FromForm] double? lng, IFormFile? photo, CancellationToken ct) =>
        Run(async () => await cars.TakeAsync(id, User.UserId(), km, photo?.OpenReadStream(), lat, lng, ct));

    [HttpPost("{id:guid}/return")]
    [RequestSizeLimit(20_000_000)]
    public Task<IActionResult> Return(Guid id, [FromForm] double km, [FromForm] double? lat, [FromForm] double? lng, IFormFile? photo, CancellationToken ct) =>
        Run(async () => await cars.ReturnAsync(id, User.UserId(), km, photo?.OpenReadStream(), lat, lng, ct));

    [HttpGet("{id:guid}/report")]
    public async Task<IActionResult> Report(Guid id, CancellationToken ct)
    {
        if (!User.SeesEveryone()) return Forbid();
        return Ok(await cars.CarReportAsync(id, ct));
    }

    private async Task<IActionResult> Run(Func<Task<string>> f)
    {
        try { return Ok(new { message = await f() }); }
        catch (KeyNotFoundException e) { return NotFound(new { message = e.Message }); }
        catch (InvalidOperationException e) { return BadRequest(new { message = e.Message }); }
    }
}
