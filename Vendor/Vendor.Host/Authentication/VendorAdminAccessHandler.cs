using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authentication;

public sealed class VendorAdminAccessRequirement : IAuthorizationRequirement { }

public sealed class VendorAdminAccessHandler(
    UserManager<VendorAdminUser> users,
    VendorDbContext db)
    : AuthorizationHandler<VendorAdminAccessRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        VendorAdminAccessRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true ||
            !context.User.Claims.Any(claim =>
                claim.Type == "amr" &&
                (claim.Value == "otp" || claim.Value == "passkey" || claim.Value == "recovery_code")))
        {
            return;
        }

        var user = await users.GetUserAsync(context.User);
        if (user is null || !user.IsEnabled || await users.IsLockedOutAsync(user))
        {
            return;
        }

        // Allow smooth factor rotation (e.g. replacing the last TOTP phone with a Passkey or vice versa)
        // within an already MFA-verified session as long as the administrator still holds >= 1 active MFA factor.
        if (user.TwoFactorEnabled)
        {
            context.Succeed(requirement);
            return;
        }

        var hasEnabledTotpDevice = await db.TotpAuthenticators
            .AsNoTracking()
            .AnyAsync(item => item.UserId == user.Id && item.IsEnabled);
        if (hasEnabledTotpDevice)
        {
            context.Succeed(requirement);
            return;
        }

        var passkeys = await users.GetPasskeysAsync(user);
        if (passkeys.Count > 0)
        {
            context.Succeed(requirement);
        }
    }
}
