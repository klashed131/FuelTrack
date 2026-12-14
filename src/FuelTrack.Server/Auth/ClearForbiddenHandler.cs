// Explains a refused request ("needs Admin; your sign-in has: Manager") instead of an empty 403.
// (c) 2026 Faraz Moula. All rights reserved.
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;

namespace FuelTrack.Server.Auth;

public class ClearForbiddenHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _default = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext ctx, AuthorizationPolicy policy, PolicyAuthorizationResult result)
    {
        if (result.Forbidden && !ctx.Response.HasStarted)
        {
            var have = ctx.User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray();
            var needs = policy.Requirements.OfType<Microsoft.AspNetCore.Authorization.Infrastructure.RolesAuthorizationRequirement>()
                .SelectMany(r => r.AllowedRoles).Distinct().ToArray();
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new
            {
                message = $"You do not have permission for this. Needs: {string.Join(" / ", needs)}. Your sign-in has: {(have.Length == 0 ? "no role" : string.Join(", ", have))}. Sign out and in again if your role was changed.",
                needs,
                have,
            });
            return;
        }
        await _default.HandleAsync(next, ctx, policy, result);
    }
}
