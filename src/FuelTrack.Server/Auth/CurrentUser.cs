using System.Security.Claims;
using FuelTrack.Core.Domain;
using FuelTrack.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace FuelTrack.Server.Auth;

public static class Policies
{
    public const string Approver = "Approver";      // Manager, Finance, Admin
    public const string FinanceOrAdmin = "FinanceOrAdmin";
    public const string AdminOnly = "AdminOnly";
    public const string DeveloperOnly = "DeveloperOnly";   // system settings, branding, sample data, devices, audit log
    public const string Procurement = "Procurement";   // Procurement, Finance, Admin — load approved top-ups
}

public static class ClaimsExtensions
{
    public static Guid UserId(this ClaimsPrincipal u) => Guid.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!);
    public static UserRole Role(this ClaimsPrincipal u) => Enum.Parse<UserRole>(u.FindFirstValue(ClaimTypes.Role) ?? nameof(UserRole.Employee));
    public static bool SeesEveryone(this ClaimsPrincipal u) => u.IsSuper() || u.Role() is UserRole.Admin or UserRole.Developer or UserRole.Finance or UserRole.Procurement or UserRole.ProcurementManager;
    public static bool IsAdmin(this ClaimsPrincipal u) => u.IsSuper() || u.Role() is UserRole.Admin or UserRole.Developer;
    /// <summary>The role used for permissions: a super user always acts as Developer (full access), whatever their job role.</summary>
    public static UserRole EffectiveRole(this ClaimsPrincipal u) => u.IsSuper() ? UserRole.Developer : u.Role();
    /// <summary>Super user (developer role or the super-user flag): may act on anything, including their own items (logged).</summary>
    public static bool IsSuper(this ClaimsPrincipal u) => u.IsInRole(nameof(UserRole.Developer));
}

/// <summary>Who may see / act on whose data.</summary>
public class AccessService(AppDbContext db)
{
    /// <summary>Employees visible to this user: everyone (Admin/Finance), team + self (Manager), self (Employee).</summary>
    public IQueryable<Guid> VisibleEmployeeIds(ClaimsPrincipal u)
    {
        var me = u.UserId();
        if (u.IsSuper()) return db.Employees.Select(e => e.Id);   // super user: full access everywhere
        return u.Role() switch
        {
            UserRole.Admin or UserRole.Developer or UserRole.Finance or UserRole.Procurement or UserRole.ProcurementManager => db.Employees.Select(e => e.Id),
            UserRole.Manager => db.Employees.Where(e => e.Id == me || e.ManagerId == me).Select(e => e.Id),
            _ => db.Employees.Where(e => e.Id == me).Select(e => e.Id)
        };
    }

    public async Task<bool> CanViewAsync(ClaimsPrincipal u, Guid employeeId)
    {
        if (u.SeesEveryone() || u.UserId() == employeeId) return true;
        if (u.Role() != UserRole.Manager) return false;
        return await db.Employees.AnyAsync(e => e.Id == employeeId && e.ManagerId == u.UserId());
    }

    /// <summary>Approve top-ups / review trips: the employee's manager, Finance or Admin — never yourself.
    /// Procurement can see everything but does not approve (they load the card after approval).</summary>
    public async Task<bool> CanApproveAsync(ClaimsPrincipal u, Guid employeeId)
    {
        if (u.IsSuper()) return true;
        if (u.UserId() == employeeId) return false;
        if (u.Role() is UserRole.Admin or UserRole.Developer or UserRole.Finance) return true;
        if (u.Role() != UserRole.Manager) return false;
        return await db.Employees.AnyAsync(e => e.Id == employeeId && e.ManagerId == u.UserId());
    }
}
