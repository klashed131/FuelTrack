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
        var no = (req.EmployeeNo ?? "").Trim();
        var emp = await db.Employees.FirstOrDefaultAsync(e => e.EmployeeNo == no);
        if (emp?.LockedUntilUtc is DateTime until && until > DateTime.UtcNow)
        {
            var mins = Math.Max(1, (int)Math.Ceiling((until - DateTime.UtcNow).TotalMinutes));
            return StatusCode(423, new { message = $"Too many wrong passwords. Try again in {mins} min, or ask the admin to unlock your account." });
        }
        if (emp is null || !emp.IsActive || string.IsNullOrEmpty(emp.PasswordHash) ||
            hasher.VerifyHashedPassword(emp, emp.PasswordHash, req.Password ?? "") == PasswordVerificationResult.Failed)
        {
            audit.Log(emp?.Id, "LoginFailed", nameof(Employee), no);
            if (emp is not null)
            {
                emp.FailedLogins++;
                if (emp.FailedLogins >= MaxFailedLogins)
                {
                    emp.LockedUntilUtc = DateTime.UtcNow.AddMinutes(LockMinutes);
                    emp.FailedLogins = 0;
                    audit.Log(emp.Id, "AccountLocked", nameof(Employee), emp.Id, $"{MaxFailedLogins} wrong passwords");
                    audit.Notify(null, UserRole.Admin, "Account locked",
                        $"{emp.FullName} ({emp.EmployeeNo}) was locked for {LockMinutes} minutes after {MaxFailedLogins} wrong passwords.", "/employees");
                    await db.SaveChangesAsync();
                    return StatusCode(423, new { message = $"Too many wrong passwords. Your account is locked for {LockMinutes} min, or ask the admin to unlock it." });
                }
            }
            await db.SaveChangesAsync();
            await Task.Delay(400); // slows down password guessing
            return Unauthorized(new { message = "Wrong username or password." });
        }

        emp.FailedLogins = 0; emp.LockedUntilUtc = null;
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
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));   // v0.17.32: in a job role today (My daily work)
        var roles = await db.JobAssignments.AsNoTracking().AnyAsync(a => a.EmployeeId == e.Id && (a.From == null || a.From <= today) && (a.To == null || a.To >= today));
        var reports = await db.Employees.AsNoTracking().AnyAsync(x => x.ManagerId == e.Id && x.IsActive);   // v0.20.0: appraisals for his people
        return new MeDto(e.Id, e.EmployeeNo, e.FullName, e.Role, e.Department, e.MustChangePassword, e.IsDriver, e.IsSuperUser || e.Role == UserRole.Developer, e.LocationConsentUtc, e.FleetRole, e.IsVehicleInspector, roles, reports);
    }

    public const int MaxFailedLogins = 5, LockMinutes = 15;
    public const string ConsentVersion = "2026-12";

    /// <summary>Records that the employee accepted the location-tracking notice in the app.</summary>
    [Authorize]
    [HttpPost("consent")]
    public async Task<IActionResult> Consent()
    {
        var e = await db.Employees.FirstAsync(x => x.Id == User.UserId());
        e.LocationConsentUtc = DateTime.UtcNow; e.LocationConsentVersion = ConsentVersion;
        audit.Log(e.Id, "LocationConsent", nameof(Employee), e.Id, ConsentVersion);
        await db.SaveChangesAsync();
        return Ok(new { e.LocationConsentUtc });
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
