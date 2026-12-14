using System.Security.Claims;
using Infrastructure.Licensing;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Server.Api;

/// <summary>Body of <c>POST /api/v1/licensing/offline-revocation</c>: the serialized signed snapshot envelope.</summary>
public sealed record CustomerOfflineRevocationApplyRequest(string? EnvelopeJson);

/// <summary>
/// Operator-only standalone delivery of a signed offline revocation snapshot. Restricts access only;
/// it never deletes or modifies customer business data.
/// </summary>
public static class CustomerOfflineRevocationEndpoints
{
    public static RouteGroupBuilder MapCustomerOfflineRevocationEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/licensing/offline-revocation", ApplyOfflineRevocationAsync)
            .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "Infrastructure"))
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
        return api;
    }

    public static async Task<IResult> ApplyOfflineRevocationAsync(
        HttpContext httpContext,
        [FromBody] CustomerOfflineRevocationApplyRequest request,
        [FromServices] IAntiforgery antiforgery,
        [FromServices] ICustomerOfflineRevocationApplier applier,
        CancellationToken cancellationToken)
    {
        if (request is null || !await antiforgery.IsRequestValidAsync(httpContext))
            return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers.Pragma = "no-cache";

        // The Infrastructure principal carries no NameIdentifier today; the actor is optional.
        Guid? actor = Guid.TryParse(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
        var result = await applier.ApplyAsync(request.EnvelopeJson, actor, cancellationToken);
        if (result.Success)
            return TypedResults.Ok(new { result.AlreadyApplied, result.Sequence });

        var status = result.ErrorCode switch
        {
            CustomerOfflineRevocationApplyResult.AnchorUnavailableCode or
            CustomerOfflineRevocationApplyResult.StateUnavailableCode or
            "offline_revocation_trusted_key_invalid" => StatusCodes.Status503ServiceUnavailable,
            CustomerOfflineRevocationApplyResult.SequenceInvalidCode => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest
        };
        return TypedResults.Problem(
            title: "اعمال فهرست ابطال آفلاین انجام نشد.",
            detail: result.ErrorCode,
            statusCode: status);
    }
}
