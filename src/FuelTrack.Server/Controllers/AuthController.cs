using System.Security.Claims;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Auth;
using FuelTrack.Server.Contracts;
using FuelTrack.Server.Data;
using FuelTrack.Server.Services;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FuelTrack.Server.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController(AppDbContext db, IPasswordHasher<Employee> hasher, AuditService audit) : ControllerBase
{
    /// <summary>Returns { accessToken, refreshToken, expiresIn }. Send the access token as "Authorization: Bearer …".</summary>
    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest req)
    {
        var emp = await db.Employees.FirstOrDefaultAsync(e => e.EmployeeNo == req.EmployeeNo.Trim());
        if (emp is null || !emp.IsActive || string.IsNullOrEmpty(emp.PasswordHash) ||
            hasher.VerifyHashedPassword(emp, emp.PasswordHash, req.Password) == PasswordVerificationResult.Failed)
        {
            audit.Log(emp?.Id, "LoginFailed", nameof(Employee), req.EmployeeNo);
            await db.SaveChangesAsync();
            return Unauthorized(new { message = "Wrong employee number or password." });
        }

        audit.Log(emp.Id, "Login", nameof(Employee), emp.Id);
        await db.SaveChangesAsync();
        return SignIn(Principal(emp), BearerTokenDefaults.AuthenticationScheme);
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh(RefreshRequest req, [FromServices] IOptionsMonitor<BearerTokenOptions> options)
    {
        var ticket = options.Get(BearerTokenDefaults.AuthenticationScheme).RefreshTokenProtector.Unprotect(req.RefreshToken);
        if (ticket?.Properties.ExpiresUtc is not { } expires || DateTimeOffset.UtcNow >= expires)
            return Unauthorized();

        var id = ticket.Principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var emp = id is null ? null : await db.Employees.FirstOrDefaultAsync(e => e.Id == Guid.Parse(id));
        if (emp is null || !emp.IsActive) return Unauthorized();
        return SignIn(Principal(emp), BearerTokenDefaults.AuthenticationScheme);
    }

    [Authorize]
    [HttpGet("me")]
    public async Task<ActionResult<MeDto>> Me()
    {
        var e = await db.Employees.AsNoTracking().FirstAsync(x => x.Id == User.UserId());
        return new MeDto(e.Id, e.EmployeeNo, e.FullName, e.Role, e.Department, e.MustChangePassword, e.IsDriver, e.IsSuperUser || e.Role == UserRole.Developer);
    }

    [Authorize]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest req)
    {
        var e = await db.Employees.FirstAsync(x => x.Id == User.UserId());
        if (hasher.VerifyHashedPassword(e, e.PasswordHash, req.CurrentPassword) == PasswordVerificationResult.Failed)
            return BadRequest(new { message = "Current password is wrong." });
        if (req.NewPassword.Length < 8)
            return BadRequest(new { message = "New password must be at least 8 characters." });

        e.PasswordHash = hasher.HashPassword(e, req.NewPassword);
        e.MustChangePassword = false;
        e.UpdatedUtc = DateTime.UtcNow;
        audit.Log(e.Id, "PasswordChanged", nameof(Employee), e.Id);
        await db.SaveChangesAsync();
        return NoContent();
    }

    // First role claim = the person's role (approvals, what they see). A super user also gets "Developer" (system settings).
    private static ClaimsPrincipal Principal(Employee e) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, e.Id.ToString()),
        new Claim(ClaimTypes.Name, e.FullName),
        new Claim(ClaimTypes.Role, e.Role.ToString()),
        new Claim("employee_no", e.EmployeeNo)
    }.Concat(e.IsSuperUser && e.Role != UserRole.Developer ? new[] { new Claim(ClaimTypes.Role, nameof(UserRole.Developer)) } : Array.Empty<Claim>()),
        BearerTokenDefaults.AuthenticationScheme));
}
