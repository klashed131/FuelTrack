using System.Text.Json;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Controllers;

/// <summary>
/// Organisation name and logo shown on the login page, dashboard and printed reports.
/// The developer credit is fixed in the software and cannot be changed from the dashboard.
/// </summary>
[ApiController]
[Route("api/branding")]
public class BrandingController(AppDbContext db, IConfiguration config, AuditService audit) : ControllerBase
{
    public const string Developer = "Faraz Moula";
    private const string Key = "branding";
    private static readonly string[] Allowed = { ".png", ".jpg", ".jpeg", ".svg", ".webp" };

    private string Dir => Path.Combine(config["Storage:Root"] ?? Path.Combine(AppContext.BaseDirectory, "data"), "branding");

    private record Brand(string OrganizationName);

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Get()
    {
        var b = await LoadAsync();
        return Ok(new
        {
            organizationName = b.OrganizationName,
            hasLogo = FindLogo() is not null,
            developer = Developer,
            copyright = $"© {DateTime.UtcNow.AddHours(4).Year} {Developer}. All rights reserved."
        });
    }

    [HttpGet("logo")]
    [AllowAnonymous]
    [ResponseCache(Duration = 300)]
    public IActionResult Logo()
    {
        var path = FindLogo();
        if (path is null) return NotFound();
        var type = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".svg" => "image/svg+xml", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", _ => "image/png"
        };
        return PhysicalFile(path, type);
    }

    /// <summary>Admin: set the organisation name and (optionally) upload a new logo.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.DeveloperOnly)]
    [RequestSizeLimit(5_000_000)]
    public async Task<IActionResult> Save([FromForm] string? organizationName, IFormFile? logo, CancellationToken ct)
    {
        var b = await LoadAsync();
        var name = string.IsNullOrWhiteSpace(organizationName) ? b.OrganizationName : organizationName.Trim();
        var row = await db.AppSettings.FirstOrDefaultAsync(x => x.Key == Key, ct);
        var json = JsonSerializer.Serialize(new Brand(name), SettingsService.Json);
        if (row is null) db.AppSettings.Add(new AppSetting { Key = Key, Value = json }); else row.Value = json;

        if (logo is { Length: > 0 })
        {
            var ext = Path.GetExtension(logo.FileName).ToLowerInvariant();
            if (!Allowed.Contains(ext)) return BadRequest(new { message = "Logo must be PNG, JPG, SVG or WEBP." });
            Directory.CreateDirectory(Dir);
            foreach (var old in Directory.GetFiles(Dir, "logo.*")) System.IO.File.Delete(old);
            await using var fs = System.IO.File.Create(Path.Combine(Dir, "logo" + ext));
            await logo.CopyToAsync(fs, ct);
        }
        audit.Log(User.UserId(), "BrandingChanged", "Branding", null, name);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private async Task<Brand> LoadAsync()
    {
        var row = await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(x => x.Key == Key);
        return row is null ? new Brand("Tarahum Charity Foundation")
                           : JsonSerializer.Deserialize<Brand>(row.Value, SettingsService.Json) ?? new Brand("Tarahum Charity Foundation");
    }

    private string? FindLogo() => Directory.Exists(Dir) ? Directory.GetFiles(Dir, "logo.*").FirstOrDefault() : null;
}
