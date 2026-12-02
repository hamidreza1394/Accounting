using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace Faranou.Vendor.Host.Authentication;

/// <summary>
/// Idle-timeout policy for the Vendor administrator session cookie.
/// The session expires after <see cref="IdleTimeout"/> without authenticated activity and is
/// renewed (sliding) by authenticated requests; there is no absolute lifetime, matching D-069
/// for the main application. Revocation is preserved: account status and permissions are read
/// from the database on every authorized request, and the Identity security stamp is
/// re-validated every <see cref="SecurityStampValidationInterval"/>.
/// </summary>
public static class VendorSessionPolicy
{
    /// <summary>Maximum time without authenticated activity before the session expires.</summary>
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Minimum ticket age before an authenticated request re-issues the cookie. Keeps the
    /// effective idle window between 29 and 30 minutes instead of ASP.NET Core's default
    /// half-lifetime renewal (which would make it 15–30 minutes) without writing a cookie on
    /// every request.
    /// </summary>
    public static readonly TimeSpan RenewalThreshold = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How often the security stamp is checked against the database. A password change, reset
    /// or recovery updates the stamp and invalidates other sessions within this interval.
    /// </summary>
    public static readonly TimeSpan SecurityStampValidationInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Request header sent by the browser client's expiry probe. A probe request is
    /// authenticated normally but never renews the session, so checking whether the session is
    /// still alive is not itself counted as user activity.
    /// </summary>
    public const string ProbeHeaderName = "X-Faranou-Session-Probe";

    private const string AuthenticationMethodClaimType = "amr";

    public static void ConfigureApplicationCookie(CookieAuthenticationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.ExpireTimeSpan = IdleTimeout;
        options.SlidingExpiration = true;

        options.Events.OnCheckSlidingExpiration = context =>
        {
            context.ShouldRenew = !IsProbe(context.HttpContext) &&
                context.ElapsedTime >= RenewalThreshold;
            return Task.CompletedTask;
        };

        // AddIdentityCookies registers the security stamp validator here; keep it and only
        // prevent the stamp refresh from turning a probe into activity.
        var validatePrincipal = options.Events.OnValidatePrincipal;
        options.Events.OnValidatePrincipal = async context =>
        {
            await validatePrincipal(context);
            if (IsProbe(context.HttpContext))
            {
                context.ShouldRenew = false;
            }
        };
    }

    public static void ConfigureSecurityStampValidator(SecurityStampValidatorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.ValidationInterval = SecurityStampValidationInterval;

        // Identity rebuilds the principal from the user store after a successful stamp check,
        // which would drop the "amr" claims recorded at sign-in (otp, passkey, recovery_code).
        // VendorAdminAccessHandler requires them, so carry only those claims across; roles and
        // permissions are still evaluated from the database on every request.
        options.OnRefreshingPrincipal = context =>
        {
            if (context.NewPrincipal?.Identity is ClaimsIdentity identity && context.CurrentPrincipal is not null)
            {
                foreach (var claim in context.CurrentPrincipal.FindAll(AuthenticationMethodClaimType))
                {
                    if (!identity.HasClaim(AuthenticationMethodClaimType, claim.Value))
                    {
                        identity.AddClaim(new Claim(AuthenticationMethodClaimType, claim.Value));
                    }
                }
            }

            return Task.CompletedTask;
        };
    }

    private static bool IsProbe(HttpContext context) =>
        context.Request.Headers.ContainsKey(ProbeHeaderName);
}
