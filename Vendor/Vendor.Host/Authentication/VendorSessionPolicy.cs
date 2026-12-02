using System.Security.Claims;
using Faranou.Vendor.Persistence.Identity;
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

    public const string SessionIdClaimType = "sid";

    private const string AuthenticationMethodClaimType = "amr";

    public static bool IsProbeRequest(HttpContext context) => IsProbe(context);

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

        // AddIdentityCookies registers the security stamp validator here; keep it, validate any
        // server-side VendorAdminSession bound to the "sid" claim, and prevent probes from renewing.
        var validatePrincipal = options.Events.OnValidatePrincipal;
        options.Events.OnValidatePrincipal = async context =>
        {
            await validatePrincipal(context);
            if (context.Principal?.Identity?.IsAuthenticated == true)
            {
                var sessionService = context.HttpContext.RequestServices.GetService<VendorAdminSessionService>();
                if (sessionService is not null)
                {
                    await sessionService.ValidateAndTouchPrincipalAsync(context);
                }
            }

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
        // which would drop the "amr" and "sid" claims recorded at sign-in. Preserve both so
        // VendorAdminAccessHandler and server-side session revocation remain enforced.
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

                var sid = context.CurrentPrincipal.FindFirstValue(SessionIdClaimType);
                if (!string.IsNullOrWhiteSpace(sid) && !identity.HasClaim(SessionIdClaimType, sid))
                {
                    identity.AddClaim(new Claim(SessionIdClaimType, sid));
                }
            }

            return Task.CompletedTask;
        };
    }

    /// <summary>
    /// Re-issues the application cookie after a SecurityStamp-rotating operation while preserving
    /// both <c>amr</c> and server-side session <c>sid</c> claims so active session revocation remains enforced.
    /// </summary>
    public static async Task RefreshSignInPreservingClaimsAsync(
        SignInManager<VendorAdminUser> signInManager,
        ClaimsPrincipal? currentPrincipal,
        VendorAdminUser user)
    {
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(user);

        var preserved = new List<Claim>();
        if (currentPrincipal is not null)
        {
            foreach (var amr in currentPrincipal.FindAll(AuthenticationMethodClaimType))
            {
                preserved.Add(new Claim(AuthenticationMethodClaimType, amr.Value));
            }

            var sid = currentPrincipal.FindFirstValue(SessionIdClaimType);
            if (!string.IsNullOrWhiteSpace(sid))
            {
                preserved.Add(new Claim(SessionIdClaimType, sid));
            }
        }

        if (preserved.Count == 0)
        {
            await signInManager.RefreshSignInAsync(user);
            return;
        }

        await signInManager.SignInWithClaimsAsync(user, isPersistent: false, preserved);
    }

    private static bool IsProbe(HttpContext context) =>
        context.Request.Headers.ContainsKey(ProbeHeaderName);
}
