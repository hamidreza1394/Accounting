using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Infrastructure.Licensing;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Server.Api;

/// <summary>
/// Anonymous first-activation surface (D-142, Issue #929; NeedsApproval). Both routes answer 404 unless
/// <c>Licensing:FirstActivation:Enabled</c> is true. The caller gets no session, cookie or permission:
/// the endpoint only runs the import steps and afterwards the user signs in normally.
/// </summary>
public static class LicensingActivationEndpoints
{
    public const int MaximumBodyBytes = 1_048_576;

    private static readonly string[] LocalHosts = ["localhost", "127.0.0.1", "[::1]", "::1"];
    private static readonly string[] ForwardingHeaders = ["X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto", "Forwarded"];

    public static IEndpointRouteBuilder MapLicensingActivationEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/licensing/activation/state", GetStateAsync)
            .AllowAnonymous()
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ActivationPolicy);
        api.MapPost("/licensing/activation", ActivateAsync)
            .AllowAnonymous()
            .WithMetadata(new RequestSizeLimitAttribute(MaximumBodyBytes))
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ActivationPolicy);
        api.MapPost("/licensing/activation/inspect", InspectAsync)
            .AllowAnonymous()
            .WithMetadata(new RequestSizeLimitAttribute(MaximumBodyBytes))
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ActivationPolicy);
        return api;
    }

    private static bool IsEnabled(HttpContext context) =>
        FirstActivationOptions.IsEnabled(
            context.RequestServices.GetService<IOptions<FirstActivationOptions>>()?.Value, DateTimeOffset.UtcNow);

    /// <summary>Loopback peer, local Host header and no unprocessed forwarding header (D-142 T-A7).</summary>
    internal static bool IsLocalRequest(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is null)
            return false;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (!System.Net.IPAddress.IsLoopback(address))
            return false;
        if (ForwardingHeaders.Any(header => context.Request.Headers.ContainsKey(header)))
            return false;
        var host = context.Request.Host.Host;
        return LocalHosts.Contains(host, StringComparer.OrdinalIgnoreCase) || LocalHosts.Contains("[" + host + "]");
    }

    private static IResult Fail(HttpContext context, string code, int status)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        return TypedResults.Problem(
            title: "فعال‌سازی نصب انجام نشد.", detail: code, statusCode: status);
    }

    private static async Task<IResult> GetStateAsync(
        HttpContext context,
        [FromServices] CustomerActivationService service,
        [FromServices] Infrastructure.Security.ActivationGlobalLimiter globalLimiter,
        [FromServices] FirstActivationBootstrapToken bootstrapToken,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled(context))
            return TypedResults.NotFound();
        context.Response.Headers.CacheControl = "no-store";
        // L-1: a non-local caller learns nothing about the installation phase. Locality is decided
        // BEFORE the shared limiter, so remote traffic never consumes the capacity reserved for the
        // local first activation (D-173); the per-client activation rate limit still applies to all.
        if (!IsLocalRequest(context))
            return TypedResults.Ok(new { localClient = false });
        var state = await service.GetStateAsync(cancellationToken);
        if (state.Phase is not (ActivationPhase.Unlicensed or ActivationPhase.BootstrapPending))
        {
            // The anonymous bootstrap window is closed: the credential was consumed with the first
            // administrator and the public /api/v1/licensing/status gate already publishes this
            // fact without credentials, so the minimal phase-free answer leaks nothing new. This
            // keeps the operator's fallback page (import + gate-admitted sign-in link) reachable
            // on a completed installation without a credential that is no longer valid (D-173).
            return TypedResults.Ok(new { localClient = true, bootstrapWindowClosed = true });
        }

        // D-173: loopback alone cannot exclude a same-host forwarder, so an OPEN bootstrap window
        // is only ever described to the caller that presents the one-time credential; the phase is
        // never revealed without it, the shared limiter stays behind the credential, and the page
        // renders the credential gate until the operator types the file's content.
        if (!bootstrapToken.TryEnsure() ||
            !bootstrapToken.Matches(context.Request.Headers[FirstActivationBootstrapToken.HeaderName].ToString()))
            return Fail(context, "activation_bootstrap_required", StatusCodes.Status403Forbidden);
        if (!globalLimiter.TryAcquire())
            return Fail(context, "activation_rate_limited", StatusCodes.Status429TooManyRequests);
        return TypedResults.Ok(new
        {
            phase = state.Phase switch
            {
                ActivationPhase.Unlicensed => "unlicensed",
                ActivationPhase.BootstrapPending => "bootstrap_pending",
                ActivationPhase.RecoveryRequired => "recovery_required",
                _ => "completed"
            },
            deploymentMode = state.DeploymentMode,
            localClient = IsLocalRequest(context),
            installationConfigured = state.InstallationConfigured,
            softwareKeyConsentRequired = state.SoftwareKeyConsentRequired,
            cloudBlocked = state.CloudBlocked
        });
    }

    // Not records: nothing may ever print the password through a generated ToString.
    private sealed class AdministratorRequest
    {
        public string? UserName { get; init; }
        public string? Email { get; init; }
        public string? Password { get; init; }
    }

    private sealed class ActivationRequest
    {
        public string? BundleJson { get; init; }
        public bool ConfirmSoftwareProviderRisk { get; init; }
        public AdministratorRequest? Administrator { get; init; }
    }

    /// <summary>The guards shared by every anonymous POST of this surface, in their fixed order.</summary>
    private static async Task<(IResult? Refusal, ActivationRequest? Request)> ReadGuardedRequestAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        ILoggerFactory loggerFactory,
        CustomerActivationService service,
        Infrastructure.Security.ActivationGlobalLimiter globalLimiter,
        FirstActivationBootstrapToken bootstrapToken,
        CancellationToken cancellationToken)
    {
        if (!IsEnabled(context))
            return (TypedResults.NotFound(), null);

        var logger = loggerFactory.CreateLogger("Server.Api.LicensingActivation");
        if (!IsLocalRequest(context))
        {
            logger.LogWarning("First activation refused: request is not local.");
            return (Fail(context, "activation_local_only", StatusCodes.Status403Forbidden), null);
        }

        // The activation phase is evaluated FIRST and it is the same evaluation that authorizes the
        // activation handler: a closed window (the credential was consumed with the first
        // administrator, or the installation is in recovery) is answered with activation_closed
        // before the shared limiter and before any body is read, so an unauthenticated request never
        // consumes the capacity reserved for the local first activation. The phase is never revealed
        // beyond what the credential-free /api/v1/licensing/status gate already publishes. Evaluating
        // it here (never again later) is what closes the tokenless RecoveryRequired -> BootstrapPending
        // race: a request without the credential can only ever be answered by activation_closed.
        var phase = (await service.GetStateAsync(cancellationToken)).Phase;
        if (phase is not (ActivationPhase.Unlicensed or ActivationPhase.BootstrapPending))
        {
            // The refusal is audited exactly like a service-level refusal (same event type and code,
            // best effort), so a closed window stays visible in the security audit even though the
            // request is now answered before the service runs.
            await service.RecordRefusalAsync(
                "activation_closed", phase, context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
            logger.LogInformation("First activation refused: the activation phase is closed.");
            return (Fail(context, "activation_closed", StatusCodes.Status409Conflict), null);
        }

        // D-173: the one-time local bootstrap credential closes the same-host forwarder gap the
        // loopback check cannot close. An open window is only ever served to the caller that presents
        // it, and an unauthenticated request never reaches the shared limiter or a body read. The
        // credential is therefore checked exactly against the phase that authorizes activation.
        if (!bootstrapToken.TryEnsure() ||
            !bootstrapToken.Matches(context.Request.Headers[FirstActivationBootstrapToken.HeaderName].ToString()))
        {
            logger.LogWarning("First activation refused: the local bootstrap credential is missing or wrong.");
            return (Fail(context, "activation_bootstrap_required", StatusCodes.Status403Forbidden), null);
        }

        if (!globalLimiter.TryAcquire())
            return (Fail(context, "activation_rate_limited", StatusCodes.Status429TooManyRequests), null);

        // L-2: cheap structural refusals before the anti-forgery validation and any body read.
        if (context.Request.ContentLength is > MaximumBodyBytes)
            return (Fail(context, "activation_payload_too_large", StatusCodes.Status413PayloadTooLarge), null);
        if (!(context.Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ?? false))
            return (Fail(context, "activation_content_type_invalid", StatusCodes.Status415UnsupportedMediaType), null);

        if (!await antiforgery.IsRequestValidAsync(context))
            return (Fail(context, "activation_antiforgery_invalid", StatusCodes.Status400BadRequest), null);

        // Bounded read independent of Content-Length (chunked bodies included).
        var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaximumBodyBytes)
                return (Fail(context, "activation_payload_too_large", StatusCodes.Status413PayloadTooLarge), null);
            buffer.Write(chunk, 0, read);
        }

        ActivationRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<ActivationRequest>(
                buffer.ToArray(), new JsonSerializerOptions(JsonSerializerDefaults.Web) { MaxDepth = 8 });
        }
        catch (JsonException)
        {
            request = null;
        }

        return request is null
            ? (Fail(context, "activation_bundle_invalid", StatusCodes.Status400BadRequest), null)
            : (null, request);
    }

    private static async Task<IResult> InspectAsync(
        HttpContext context,
        [FromServices] IAntiforgery antiforgery,
        [FromServices] CustomerActivationService service,
        [FromServices] ILoggerFactory loggerFactory,
        [FromServices] Infrastructure.Security.ActivationGlobalLimiter globalLimiter,
        [FromServices] FirstActivationBootstrapToken bootstrapToken,
        CancellationToken cancellationToken)
    {
        var (refusal, request) = await ReadGuardedRequestAsync(
            context, antiforgery, loggerFactory, service, globalLimiter, bootstrapToken, cancellationToken);
        if (refusal is not null)
            return refusal;

        var inspection = await service.InspectAsync(request!.BundleJson, cancellationToken);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        return inspection.Success
            ? TypedResults.Ok(new { inspection.CompanyName, inspection.RequiresAdministrator })
            : Fail(context, inspection.ErrorCode!, MapStatus(inspection.ErrorCode));
    }

    private static async Task<IResult> ActivateAsync(
        HttpContext context,
        [FromServices] IAntiforgery antiforgery,
        [FromServices] CustomerActivationService service,
        [FromServices] ILoggerFactory loggerFactory,
        [FromServices] Infrastructure.Security.ActivationGlobalLimiter globalLimiter,
        [FromServices] FirstActivationBootstrapToken bootstrapToken,
        CancellationToken cancellationToken)
    {
        var (refusal, request) = await ReadGuardedRequestAsync(
            context, antiforgery, loggerFactory, service, globalLimiter, bootstrapToken, cancellationToken);
        if (refusal is not null)
            return refusal;

        var administrator = request!.Administrator is { } typed
            ? new Infrastructure.Provisioning.CustomerProvisioningAdministrator(
                typed.UserName ?? string.Empty, typed.Email ?? string.Empty, typed.Password ?? string.Empty)
            : null;
        var result = await service.ActivateAsync(
            request.BundleJson,
            request.ConfirmSoftwareProviderRisk,
            context.Connection.RemoteIpAddress?.ToString(),
            cancellationToken,
            administrator);

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        if (!result.Success)
            return Fail(context, result.ErrorCode ?? "activation_failed", MapStatus(result.ErrorCode));

        // D-173: a completed bootstrap (first administrator created) consumes the one-time
        // credential. Consumption is durable (a marker latch next to the token file), so a restart,
        // a retry or a refused file deletion can never make the consumed value valid again.
        if (administrator is not null)
            bootstrapToken.Consume();

        return TypedResults.Ok(new
        {
            // Without a token to redeem (local administrator) the installation is finished.
            phase = administrator is null ? "bootstrap_pending" : "completed",
            alreadyActivated = result.AlreadyActivated,
            licenseStatus = result.LicenseStatus,
            companies = result.Companies.Select(company => new
            {
                company.CompanyReference,
                company.CompanyName,
                company.InitialAdminUserName,
                company.EnrollmentToken
            })
        });
    }

    internal static int MapStatus(string? code) => code switch
    {
        "activation_local_only" => StatusCodes.Status403Forbidden,
        "activation_bootstrap_required" => StatusCodes.Status403Forbidden,
        "activation_cloud_blocked" => StatusCodes.Status501NotImplemented,
        "activation_payload_too_large" => StatusCodes.Status413PayloadTooLarge,
        "activation_content_type_invalid" => StatusCodes.Status415UnsupportedMediaType,
        "activation_rate_limited" => StatusCodes.Status429TooManyRequests,
        "activation_closed" or "activation_busy" or "license_import_busy" or "license_import_conflict" or
            "license_import_concurrency_conflict" or "license_sequence_replay_or_downgrade" or
            "license_id_change_requires_reactivation" or "installation_identity_changed_reactivation_required" or
            "installation_identity_enrollment_busy" or "installation_identity_enrollment_conflict" or
            "provisioning_nonce_replayed" or "provisioning_request_id_conflict" or "provisioning_apply_conflict" or
            "provisioning_apply_busy" or "provisioning_acknowledgement_missing" or "offline_revocation_sequence_invalid" or
            "installation_binding_missing" => StatusCodes.Status409Conflict,
        "installation_not_configured" or "installation_identity_key_unavailable" or "installation_identity_proof_failed" or
            "installation_identity_proof_unavailable" or "offline_revocation_unavailable" or "license_audit_unavailable" or
            "installation_binding_unavailable" or
            "provisioning_acknowledgement_signer_unavailable" or "provisioning_acknowledgement_signer_key_untrusted" or
            "provisioning_acknowledgement_signature_invalid" or "provisioning_seat_enforcement_unavailable" or
            "provisioning_license_unavailable" or
            "installation_identity_configuration_invalid" => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status400BadRequest
    };
}
