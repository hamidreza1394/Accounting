using System.Collections.Generic;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Server.Api.Inventory;
using Server.Api.Trade;

namespace Server.Api;

/// <summary>
/// The JSON API (version 1) used by the React client in <c>ClientApp</c>.
/// </summary>
/// <remarks>
/// <para>
/// The API is served from the same origin as the Razor Pages and is authenticated with
/// the same HttpOnly authentication cookie, so no token is ever exposed to JavaScript
/// and no CORS policy is needed. Requests that change state require the anti-forgery
/// request token in the <see cref="AntiforgeryHeaderName" /> header.
/// </para>
/// <para>
/// Every company-scoped endpoint resolves the company through
/// <see cref="Infrastructure.Tenancy.CompanyAccessService" />: the company identifier in the
/// route is accepted only for an active membership of the signed-in user. A company the
/// user may not access yields 404, exactly like a company that does not exist.
/// </para>
/// </remarks>
public static class ApiEndpoints
{
        /// <summary>The route prefix of the API; also used to answer 401/403 instead of redirects.</summary>
        public const string RoutePrefix = "/api";

        /// <summary>The header that carries the anti-forgery request token of the client.</summary>
        public const string AntiforgeryHeaderName = "X-XSRF-TOKEN";

        /// <summary>The upper bound of fiscal periods returned for one company.</summary>
        public const int MaxFiscalPeriods = 50;

        public static IEndpointRouteBuilder MapFaranouApi(this IEndpointRouteBuilder endpoints)
        {
                var api = endpoints
                        .MapGroup($"{RoutePrefix}/v1")
                        .RequireAuthorization()
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiPolicy)
                        .AddEndpointFilter<ApiResponseFilter>();

                api.MapGet("/session", GetSession);
                api.MapGet("/me/profile", GetMyProfileAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "User"));
                api.MapGet("/me/login-history", GetMyLoginHistoryAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "User"));
                api.MapPost("/me/password", ChangeMyPasswordAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "User"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapGet("/me/sessions", GetMySessionsAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "User"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapPost("/me/sessions/revoke-others", RevokeMyOtherSessionsAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "User"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapPost("/me/sessions/{sessionId:guid}/revoke", RevokeMySessionAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "User"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapPost("/session/logout", LogoutAsync)
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapGet("/antiforgery/token", GetAntiforgeryToken)
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapUserAdministrationEndpoints();
                api.MapTenantAdministrationEndpoints();
                api.MapAdminUserSessionEndpoints();
                api.MapSecurityAuditAdministrationEndpoints();
                api.MapCompanyRoleAdministrationEndpoints();
                api.MapCompanyModuleAdministrationEndpoints();
                api.MapFiscalPeriodAdministrationEndpoints();
                api.MapFileStorageAdministrationEndpoints();
                api.MapAccessCatalogEndpoints();
                api.MapCompanyUserDirectoryEndpoints();
                api.MapCompanyUserProvisioningEndpoints();
                api.MapCompanyMembershipRequestEndpoints();
                api.MapCorporateGroupDirectoryEndpoints();
                api.MapHrOrganizationalStructureEndpoints();
                api.MapMePermissionsEndpoints();
                api.MapGet("/companies", GetCompaniesAsync);
                api.MapGet("/companies/{companyId:guid}/overview", GetCompanyOverviewAsync);
                api.MapWorkContextEndpoints();
                api.MapTradeEndpoints();
                api.MapInventorySettingsEndpoints();
                api.MapStorageCenterEndpoints();
                api.MapInventoryPrintTemplateEndpoints();
                api.MapInventoryListLayoutEndpoints();
                api.MapCustomerBoundaryEndpoints();
                api.MapGet("/provisioning/enrollment/antiforgery", GetAntiforgeryToken)
                        .AllowAnonymous()
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapPost("/provisioning/enrollment/complete", CompleteProvisioningEnrollmentAsync)
                        .AllowAnonymous()
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapPost("/provisioning/{requestId:guid}/enrollment/reissue", ReissueProvisioningEnrollmentAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "Infrastructure"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapPost("/provisioning/apply", ApplyProvisioningAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "Infrastructure"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapPost("/licensing/installation-identity/enroll", EnrollCustomerInstallationIdentityAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "Infrastructure"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapPost("/licensing/import", ImportCustomerLicenseAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "Infrastructure"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapPost("/licensing/amendments/process", ProcessLicenseAmendmentAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "Infrastructure"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapPost("/licensing/vendor-commands/apply", ApplyVendorCommandAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "Infrastructure"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapGet("/licensing/vendor-commands/status", GetVendorCommandsStatusAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "Infrastructure"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapGet("/licensing/vendor-commands/{commandId:guid}/acknowledgement", DownloadVendorCommandAcknowledgementAsync)
                        .RequireAuthorization(policy => policy.RequireClaim("AccountKind", "Infrastructure"))
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
                api.MapLicensingActivationEndpoints();
                api.MapLicensingInstallationRegistrationEndpoints();
                api.MapCustomerOfflineRevocationEndpoints();
                api.MapGet("/licensing/status", GetLicensingStatusAsync)
                        .AllowAnonymous()
                        .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);

                return endpoints;
        }

        public static bool IsApiRequest(PathString path)
        {
                return path.StartsWithSegments(RoutePrefix, StringComparison.OrdinalIgnoreCase);
        }



        /// <summary>Completes the first administrator credential setup using the one-time enrollment token.</summary>
        public static async Task<IResult> CompleteProvisioningEnrollmentAsync(
                HttpContext httpContext,
                [FromBody] CompleteProvisioningEnrollmentRequest request,
                [FromServices] IAntiforgery antiforgery,
                [FromServices] Infrastructure.Provisioning.CustomerProvisioningApplyService applyService,
                CancellationToken cancellationToken)
        {
                if (!await antiforgery.IsRequestValidAsync(httpContext))
                        return EnrollmentFailure(
                                httpContext, Infrastructure.Errors.ErrorCatalog.BadRequest,
                                StatusCodes.Status400BadRequest, "درخواست نامعتبر است.", retryable: false);

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";
                var result = await applyService.CompleteEnrollmentAsync(
                        request.Username,
                        request.EnrollmentToken,
                        request.NewPassword,
                        httpContext.Connection.RemoteIpAddress?.ToString(),
                        cancellationToken);
                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                if (result.Success)
                        return TypedResults.NoContent();

                var status = result.ErrorCode switch
                {
                        "enrollment_expired" => StatusCodes.Status410Gone,
                        "enrollment_rate_limited" => StatusCodes.Status429TooManyRequests,
                        "enrollment_busy" => StatusCodes.Status409Conflict,
                        _ => StatusCodes.Status400BadRequest
                };
                var retryable = result.ErrorCode is "enrollment_busy" or "enrollment_rate_limited";
                return EnrollmentFailure(
                        httpContext, result.ErrorCode ?? "enrollment_invalid",
                        status, "فعال‌سازی حساب مدیر انجام نشد.", retryable);
        }

        /// <summary>
        /// Answers a handled enrollment failure with the same stable envelope the central error
        /// path emits (via ApiErrorResponses.BuildBody): the stable snake_case code, the server-
        /// generated 32-hex correlation id shared with the request log line, the Persian title and
        /// fixed suggested action, and the category/severity/timestamp/source — no exception text,
        /// SQL or stack. The client maps the stable code to its own guidance and shows the
        /// correlation id as a support reference.
        /// </summary>
        private static IResult EnrollmentFailure(
                HttpContext httpContext, string errorCode, int status, string title, bool retryable)
        {
                var correlationId = Infrastructure.Errors.ApiErrorResponses.GetOrCreateCorrelationId(httpContext);

                // A previous Retry-After may have leaked in from the pipeline; handled 4xx answers
                // are never retryable 5xx responses.
                httpContext.Response.Headers.Remove("Retry-After");
                httpContext.Response.Headers[Infrastructure.Errors.ApiErrorResponses.CorrelationIdHeader] = correlationId;

                var classification = new Infrastructure.Errors.ErrorClassification(
                        errorCode,
                        Infrastructure.Errors.ErrorCategory.BusinessValidation,
                        Infrastructure.Errors.ErrorSeverity.Low,
                        status,
                        retryable,
                        title,
                        EnrollmentSuggestedAction(errorCode),
                        "Server");

                return TypedResults.Json(
                        Infrastructure.Errors.ApiErrorResponses.BuildBody(classification, correlationId),
                        Infrastructure.Errors.ApiErrorResponses.JsonOptions,
                        "application/problem+json", status);
        }

        /// <summary>
        /// The fixed Persian operator action for one stable enrollment code. These are request-flow
        /// outcomes, not exception-driven failures, so the text is an explicit fixed mapping — never
        /// inferred from any exception or free-form text. Unknown codes get the generic support-
        /// reference guidance rather than an invented root cause.
        /// </summary>
        private static string EnrollmentSuggestedAction(string errorCode) => errorCode switch
        {
                "bad_request" => "لطفاً فرم ورودی را بررسی و دوباره تلاش کنید.",
                "enrollment_expired" => "با اپراتور نصب برای صدور مجدد تماس بگیرید.",
                "enrollment_rate_limited" => "چند لحظه بعد دوباره تلاش کنید.",
                "enrollment_busy" => "چند لحظه بعد دوباره تلاش کنید؛ اگر ادامه یافت با اپراتور نصب تماس بگیرید.",
                "enrollment_invalid" => "نام کاربری و توکن را بررسی کنید.",
                _ => "شناسهٔ پیگیری را به پشتیبان ارائه دهید تا بررسی شود.",
        };

        /// <summary>Issues a replacement enrollment token to an authenticated infrastructure operator.</summary>
        public static async Task<IResult> ReissueProvisioningEnrollmentAsync(
                Guid requestId,
                HttpContext httpContext,
                [FromBody] ReissueProvisioningEnrollmentRequest request,
                [FromServices] IAntiforgery antiforgery,
                [FromServices] Infrastructure.Provisioning.CustomerProvisioningApplyService applyService,
                CancellationToken cancellationToken)
        {
                if (!await antiforgery.IsRequestValidAsync(httpContext))
                        return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";
                var result = await applyService.ReissueEnrollmentTokenAsync(
                        requestId,
                        request.ReasonCode ?? string.Empty,
                        httpContext.Connection.RemoteIpAddress?.ToString(),
                        cancellationToken);
                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                if (!result.Success || result.EnrollmentToken is null)
                        return TypedResults.Conflict(new { error = result.ErrorCode ?? "enrollment_reissue_not_allowed" });

                return TypedResults.Ok(new { enrollmentToken = result.EnrollmentToken });
        }

        /// <summary>
        /// POST /api/v1/provisioning/apply — operator-only package application.
        /// The enrollment token is returned only after the database transaction commits.
        /// </summary>
        public static async Task<IResult> ApplyProvisioningAsync(
                HttpContext httpContext,
                [FromBody] Faranou.Licensing.Contracts.CustomerProvisioningPackage package,
                [FromServices] IAntiforgery antiforgery,
                [FromServices] Infrastructure.Provisioning.CustomerProvisioningApplyService applyService,
                CancellationToken cancellationToken)
        {
                if (!await antiforgery.IsRequestValidAsync(httpContext))
                        return TypedResults.Problem(
                                title: "درخواست نامعتبر است.",
                                statusCode: StatusCodes.Status400BadRequest);

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";
                var result = await applyService.ApplyAsync(package, cancellationToken);

                if (result.Acknowledgement is not null)
                {
                        if (result.Success)
                                return TypedResults.Ok(new
                                {
                                        result.Acknowledgement,
                                        result.Replayed,
                                        EnrollmentToken = result.EnrollmentToken
                                });

                        return TypedResults.Conflict(new
                        {
                                Error = result.ErrorCode ?? "provisioning_rejected",
                                result.Acknowledgement,
                                result.Replayed
                        });
                }

                var status = result.ErrorCode switch
                {
                        "provisioning_acknowledgement_signer_unavailable" => StatusCodes.Status503ServiceUnavailable,
                        "provisioning_acknowledgement_signer_key_untrusted" => StatusCodes.Status503ServiceUnavailable,
                        "provisioning_acknowledgement_signature_invalid" => StatusCodes.Status503ServiceUnavailable,
                        "provisioning_seat_enforcement_unavailable" or "provisioning_license_unavailable" => StatusCodes.Status503ServiceUnavailable,
                        "provisioning_request_id_conflict" or "provisioning_nonce_replayed" or
                                "provisioning_acknowledgement_missing" or "provisioning_apply_conflict" or
                                "provisioning_apply_busy" => StatusCodes.Status409Conflict,
                        _ => StatusCodes.Status400BadRequest
                };

                return TypedResults.Problem(
                        title: "بستهٔ راه‌اندازی قابل اعمال نیست.",
                        detail: result.ErrorCode ?? "provisioning_apply_failed",
                        statusCode: status);
        }

        /// <summary>
        /// The exception handler of the API branch. It also covers failures that happen before an
        /// endpoint filter runs (for example while a service of the endpoint is created): the
        /// details go to the log only, the client gets the structured error contract.
        /// </summary>
        public static async Task WriteUnexpectedErrorAsync(HttpContext httpContext)
        {
                // A response that already started cannot safely be replaced by a second body.
                if (httpContext.Response.HasStarted)
                {
                        return;
                }

                var exception = httpContext.Features
                        .Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;

                var correlationId = Infrastructure.Errors.ApiErrorResponses.GetOrCreateCorrelationId(httpContext);

                // Request-body binding failures are client errors, not unexpected server faults.
                // Preserve the framework-selected status while returning only a generic response;
                // malformed or truncated input must not produce an Error-level application log.
                if (exception is BadHttpRequestException badRequestException)
                {
                        var classification = Infrastructure.Errors.ErrorClassifier.Classify(badRequestException);
                        await Infrastructure.Errors.ApiErrorResponses.WriteProblemAsync(httpContext, classification, correlationId);
                        return;
                }

                var logger = httpContext.RequestServices.GetService<ILoggerFactory>()?
                        .CreateLogger(typeof(ApiEndpoints).FullName!);
                if (logger is not null)
                {
                        Infrastructure.Security.SafeExceptionLogging.LogRequestFailure(logger, httpContext, exception);
                }

                var effectiveException = exception ?? new InvalidOperationException();
                var effectiveClassification = Infrastructure.Errors.ErrorClassifier.Classify(effectiveException);
                await Infrastructure.Errors.ApiErrorResponses.WriteProblemAsync(httpContext, effectiveClassification, correlationId);
        }

        /// <summary>GET /api/v1/session — the verified identity of the current session.</summary>
        public static Ok<SessionResponse> GetSession(ClaimsPrincipal user)
        {
                var username = user.Identity?.Name ?? string.Empty;
                var fullName = user.FindFirst("FullName")?.Value;

                return TypedResults.Ok(new SessionResponse(
                        Username: username,
                        FullName: string.IsNullOrWhiteSpace(fullName) ? username : fullName,
                        AccountKind: user.FindFirst(Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType)?.Value
                                ?? string.Empty,
                        IsAdministrator: user.IsInRole(Constants.Role.Admin)));
        }

        /// <summary>
        /// GET /api/v1/antiforgery/token — issues the anti-forgery cookie and returns the
        /// matching request token. The token is bound to the signed-in user.
        /// </summary>
        public static Ok<AntiforgeryTokenResponse> GetAntiforgeryToken(
                HttpContext httpContext,
                [FromServices] IAntiforgery antiforgery)
        {
                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";
                var tokens = antiforgery.GetAndStoreTokens(httpContext);

                return TypedResults.Ok(new AntiforgeryTokenResponse(
                        HeaderName: tokens.HeaderName ?? AntiforgeryHeaderName,
                        RequestToken: tokens.RequestToken ?? string.Empty));
        }

        /// <summary>POST /api/v1/session/logout — ends the session (anti-forgery protected).</summary>
        public static async Task<Results<NoContent, ProblemHttpResult>> LogoutAsync(
                HttpContext httpContext,
                [FromServices] IAntiforgery antiforgery,
                CancellationToken cancellationToken)
        {
                if (!await antiforgery.IsRequestValidAsync(httpContext))
                {
                        return TypedResults.Problem(
                                title: "درخواست نامعتبر است. صفحه را دوباره بارگذاری کنید.",
                                statusCode: StatusCodes.Status400BadRequest);
                }

                // Logout must never be blocked by an unavailable audit store. Record the explicit
                // event when the customer database is available, then always clear the authentication
                // and work-context cookies.
                var sessionAudit = httpContext.RequestServices.GetService<Infrastructure.Security.UserSessionAuditService>();
                if (sessionAudit is not null)
                {
                        try
                        {
                                await sessionAudit.RecordLogoutAsync(
                                        httpContext.User,
                                        httpContext.Connection.RemoteIpAddress?.ToString(),
                                        System.Diagnostics.Activity.Current?.Id ?? httpContext.TraceIdentifier,
                                        cancellationToken);
                        }
                        catch (Exception exception)
                        {
                                httpContext.RequestServices.GetService<ILoggerFactory>()?
                                        .CreateLogger(typeof(ApiEndpoints).FullName!)?
                                        .LogError("Could not persist the explicit logout audit event. ExceptionType={ExceptionType}.", exception.GetType().FullName);
                        }
                }

                // D-069: the explicit logout also ends the server-side session row, so the
                // device disappears from the session list instead of lingering until the
                // idle window closes. A failure must not block the logout itself.
                var currentSessionId = GetCurrentSessionId(httpContext.User);
                var sessionService = httpContext.RequestServices.GetService<Infrastructure.Security.UserSessionService>();

                if (currentSessionId is not null && sessionService is not null)
                {
                        try
                        {
                                var userId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(httpContext.User);

                                if (userId is not null)
                                {
                                        await sessionService.RevokeAsync(
                                                userId.Value, currentSessionId.Value, userId.Value, cancellationToken);
                                }
                        }
                        catch (Exception exception)
                        {
                                httpContext.RequestServices.GetService<ILoggerFactory>()?
                                        .CreateLogger(typeof(ApiEndpoints).FullName!)?
                                        .LogError("Could not revoke the session row on logout. ExceptionType={ExceptionType}.", exception.GetType().FullName);
                        }
                }

                await httpContext.SignOutAsync(Infrastructure.Security.Utility.AuthenticationScheme);
                httpContext.RequestServices.GetService<Infrastructure.Tenancy.WorkContextCookie>()?.Delete(httpContext);
                httpContext.Response.Headers.CacheControl = "no-store";

                return TypedResults.NoContent();
        }

        /// <summary>GET /api/v1/me/profile — safe profile fields of the authenticated company user only.</summary>
        public static async Task<Results<Ok<MyProfileResponse>, UnauthorizedHttpResult, NotFound>> GetMyProfileAsync(
                HttpContext httpContext,
                ClaimsPrincipal user,
                [FromServices] Data.DatabaseContext databaseContext,
                CancellationToken cancellationToken)
        {
                var userId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(user);
                if (userId is null)
                {
                        return TypedResults.Unauthorized();
                }

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                var profile = await databaseContext.Users
                        .AsNoTracking()
                        .Where(account => account.Id == userId.Value)
                        .Select(account => new MyProfileResponse(
                                account.Username ?? string.Empty,
                                account.FirstName,
                                account.LastName,
                                account.EmailAddress,
                                account.CellPhoneNumber,
                                account.IsEmailAddressVerified,
                                account.IsCellPhoneNumberVerified,
                                account.LastLoginDateTime,
                                account.InsertDateTime))
                        .FirstOrDefaultAsync(cancellationToken);

                return profile is null ? TypedResults.NotFound() : TypedResults.Ok(profile);
        }

        /// <summary>GET /api/v1/me/login-history — authentication events of the current user only.</summary>
        public static async Task<Results<Ok<IReadOnlyList<LoginHistoryItemResponse>>, UnauthorizedHttpResult>> GetMyLoginHistoryAsync(
                HttpContext httpContext,
                ClaimsPrincipal user,
                [FromServices] Data.DatabaseContext databaseContext,
                int take = 50,
                CancellationToken cancellationToken = default)
        {
                var userId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(user);
                if (userId is null)
                {
                        return TypedResults.Unauthorized();
                }

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";
                var pageSize = Math.Clamp(take, 1, 100);

                var events = await databaseContext.SecurityAuditEvents
                        .AsNoTracking()
                        .Where(item => item.UserId == userId.Value)
                        .Where(item =>
                                item.EventType == "LoginSucceeded" ||
                                item.EventType == "LoginFailed" ||
                                item.EventType == "LoginDeniedInactive" ||
                                item.EventType == "LoginDeniedEnrollmentPending" ||
                                item.EventType == "LogoutSucceeded")
                        .OrderByDescending(item => item.OccurredAtUtc)
                        .ThenByDescending(item => item.Id)
                        .Take(pageSize)
                        .Select(item => new LoginHistoryItemResponse(
                                item.EventType,
                                item.OccurredAtUtc,
                                item.IpAddress))
                        .ToListAsync(cancellationToken);

                return TypedResults.Ok<IReadOnlyList<LoginHistoryItemResponse>>(events);
        }

        /// <summary>POST /api/v1/me/password — changes the password of the authenticated company user.</summary>
        public static async Task<IResult> ChangeMyPasswordAsync(
                HttpContext httpContext,
                [FromBody] ChangeMyPasswordRequest request,
                [FromServices] IAntiforgery antiforgery,
                [FromServices] Infrastructure.Security.UserPasswordService passwordService,
                CancellationToken cancellationToken)
        {
                if (request is null || !await antiforgery.IsRequestValidAsync(httpContext))
                {
                        return TypedResults.Problem(
                                title: "درخواست نامعتبر است. صفحه را دوباره بارگذاری کنید.",
                                statusCode: StatusCodes.Status400BadRequest);
                }

                var userId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(httpContext.User);
                if (userId is null)
                {
                        return TypedResults.Unauthorized();
                }

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                var result = await passwordService.ChangePasswordAsync(
                        userId.Value,
                        request.CurrentPassword,
                        request.NewPassword,
                        request.ConfirmNewPassword,
                        httpContext.Connection.RemoteIpAddress?.ToString(),
                        cancellationToken);

                if (result.Outcome == Infrastructure.Security.ChangePasswordOutcome.Changed)
                {
                        // The credential stamp invalidates every old cookie on its next request. Sign out
                        // this browser immediately as well, so the user explicitly signs in with the new secret.
                        await httpContext.SignOutAsync(Infrastructure.Security.Utility.AuthenticationScheme);
                        httpContext.RequestServices.GetService<Infrastructure.Tenancy.WorkContextCookie>()?.Delete(httpContext);
                        return TypedResults.NoContent();
                }

                var (title, statusCode) = result.Outcome switch
                {
                        Infrastructure.Security.ChangePasswordOutcome.AccountUnavailable =>
                                ("حساب کاربری در دسترس نیست.", StatusCodes.Status404NotFound),
                        Infrastructure.Security.ChangePasswordOutcome.CurrentPasswordInvalid =>
                                ("رمز فعلی صحیح نیست.", StatusCodes.Status400BadRequest),
                        Infrastructure.Security.ChangePasswordOutcome.ConfirmationMismatch =>
                                ("رمز جدید و تکرار آن یکسان نیست.", StatusCodes.Status400BadRequest),
                        Infrastructure.Security.ChangePasswordOutcome.NewPasswordMustDiffer =>
                                ("رمز جدید باید با رمز فعلی متفاوت باشد.", StatusCodes.Status400BadRequest),
                        _ => ("رمز جدید شرایط امنیتی لازم را ندارد.", StatusCodes.Status400BadRequest),
                };

                return TypedResults.Problem(title: title, statusCode: statusCode);
        }

        /// <summary>GET /api/v1/me/sessions — the active server-side sessions of the authenticated user (D-069).</summary>
        public static async Task<Results<Ok<IReadOnlyList<MySessionResponse>>, UnauthorizedHttpResult>> GetMySessionsAsync(
                HttpContext httpContext,
                ClaimsPrincipal user,
                [FromServices] Infrastructure.Security.UserSessionService sessionService,
                CancellationToken cancellationToken)
        {
                var userId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(user);
                if (userId is null)
                {
                        return TypedResults.Unauthorized();
                }

                var currentSessionId = GetCurrentSessionId(user);

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                var sessions = await sessionService.ListActiveSessionsAsync(userId.Value, currentSessionId, cancellationToken);

                return TypedResults.Ok<IReadOnlyList<MySessionResponse>>(
                        sessions.Select(session => new MySessionResponse(
                                session.SessionId,
                                session.SessionId == currentSessionId,
                                session.CreatedAtUtc,
                                session.LastSeenAtUtc))
                                .ToList());
        }

        /// <summary>POST /api/v1/me/sessions/{sessionId}/revoke — ends one session of the authenticated user (anti-forgery protected).</summary>
        public static async Task<IResult> RevokeMySessionAsync(
                Guid sessionId,
                HttpContext httpContext,
                ClaimsPrincipal user,
                [FromServices] IAntiforgery antiforgery,
                [FromServices] Infrastructure.Security.UserSessionService sessionService,
                [FromServices] Data.DatabaseContext databaseContext,
                [FromServices] TimeProvider timeProvider,
                CancellationToken cancellationToken)
        {
                var userId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(user);
                if (userId is null || sessionId == Guid.Empty)
                {
                        return TypedResults.Unauthorized();
                }

                if (!await antiforgery.IsRequestValidAsync(httpContext))
                {
                        return TypedResults.Problem(
                                title: "درخواست نامعتبر است. صفحه را دوباره بارگذاری کنید.",
                                statusCode: StatusCodes.Status400BadRequest);
                }

                httpContext.Response.Headers.CacheControl = "no-store";

                // The ownership check is part of the UPDATE predicate: a foreign or unknown
                // identifier is never distinguishable, and a concurrent revocation makes this
                // call an idempotent no-op instead of an error.
                var revoked = await sessionService.RevokeAsync(userId.Value, sessionId, userId.Value, cancellationToken);

                if (!revoked && !await sessionService.ExistsAsync(userId.Value, sessionId, cancellationToken))
                {
                        // Same answer for "does not exist" and "belongs to someone else" (no probing).
                        return TypedResults.NotFound();
                }

                if (revoked)
                {
                        databaseContext.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
                        {
                                UserId = userId.Value,
                                EventType = "UserSessionRevoked",
                                EntityType = "UserSession",
                                EntityId = sessionId.ToString(),
                                OccurredAtUtc = timeProvider.GetUtcNow().UtcDateTime,
                                CorrelationId = System.Diagnostics.Activity.Current?.Id,
                                IpAddress = httpContext.Connection.RemoteIpAddress?.ToString(),
                                DetailsJson = System.Text.Json.JsonSerializer.Serialize(
                                        new { reason = Infrastructure.Security.UserSessionService.SelfRevokedReasonCode }),
                        });
                        await databaseContext.SaveChangesAsync(cancellationToken);
                }

                if (sessionId == GetCurrentSessionId(user))
                {
                        await httpContext.SignOutAsync(Infrastructure.Security.Utility.AuthenticationScheme);
                        httpContext.RequestServices.GetService<Infrastructure.Tenancy.WorkContextCookie>()?.Delete(httpContext);
                }

                return TypedResults.NoContent();
        }

        /// <summary>POST /api/v1/me/sessions/revoke-others — ends every other session of the authenticated user (anti-forgery protected).</summary>
        public static async Task<IResult> RevokeMyOtherSessionsAsync(
                HttpContext httpContext,
                ClaimsPrincipal user,
                [FromServices] IAntiforgery antiforgery,
                [FromServices] Infrastructure.Security.UserSessionService sessionService,
                [FromServices] Data.DatabaseContext databaseContext,
                [FromServices] TimeProvider timeProvider,
                CancellationToken cancellationToken)
        {
                var userId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(user);
                var currentSessionId = GetCurrentSessionId(user);

                if (userId is null || currentSessionId is null)
                {
                        return TypedResults.Unauthorized();
                }

                if (!await antiforgery.IsRequestValidAsync(httpContext))
                {
                        return TypedResults.Problem(
                                title: "درخواست نامعتبر است. صفحه را دوباره بارگذاری کنید.",
                                statusCode: StatusCodes.Status400BadRequest);
                }

                httpContext.Response.Headers.CacheControl = "no-store";

                var revokedCount = await sessionService.RevokeOthersAsync(userId.Value, currentSessionId.Value, userId.Value, cancellationToken);

                if (revokedCount > 0)
                {
                        databaseContext.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
                        {
                                UserId = userId.Value,
                                EventType = "UserSessionsRevokedOthers",
                                EntityType = "UserSession",
                                OccurredAtUtc = timeProvider.GetUtcNow().UtcDateTime,
                                CorrelationId = System.Diagnostics.Activity.Current?.Id,
                                IpAddress = httpContext.Connection.RemoteIpAddress?.ToString(),
                                DetailsJson = System.Text.Json.JsonSerializer.Serialize(
                                        new { revokedCount }),
                        });
                        await databaseContext.SaveChangesAsync(cancellationToken);
                }

                return TypedResults.Ok(new RevokeOthersResponse(revokedCount));
        }

        /// <summary>The identifier of the server-side session this cookie was issued for, or <c>null</c>.</summary>
        private static Guid? GetCurrentSessionId(ClaimsPrincipal user)
        {
                var value = user.FindFirst(Infrastructure.Tenancy.WorkContextCookie.SessionIdClaimType)?.Value;

                return System.Guid.TryParse(value, out var sessionId) && sessionId != Guid.Empty
                        ? sessionId
                        : null;
        }

        /// <summary>GET /api/v1/companies — the companies the user may work in.</summary>
        public static async Task<Results<Ok<IReadOnlyList<CompanySummaryResponse>>, UnauthorizedHttpResult>>
                GetCompaniesAsync(
                        ClaimsPrincipal user,
                        [FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccessService,
                        CancellationToken cancellationToken)
        {
                var userId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(user);

                if (userId is null)
                {
                        // The infrastructure account is not a company user and has no companies. A
                        // company user without the identifier claim holds a cookie issued by an older
                        // version and has to sign in again.
                        return IsCompanyUser(user)
                                ? TypedResults.Unauthorized()
                                : TypedResults.Ok<IReadOnlyList<CompanySummaryResponse>>(Array.Empty<CompanySummaryResponse>());
                }

                var companies = await companyAccessService.GetAccessibleCompaniesAsync(userId.Value, cancellationToken);

                return TypedResults.Ok<IReadOnlyList<CompanySummaryResponse>>(
                        companies.Select(ToSummary).ToList());
        }

        /// <summary>
        /// GET /api/v1/companies/{companyId}/overview — real data of one company the user may
        /// access. Nothing here is sample data; an empty list means the company has no data yet.
        /// </summary>
        public static async Task<Results<Ok<CompanyOverviewResponse>, NotFound, UnauthorizedHttpResult>>
                GetCompanyOverviewAsync(
                        Guid companyId,
                        ClaimsPrincipal user,
                        [FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccessService,
                        [FromServices] Data.DatabaseContext databaseContext,
                        CancellationToken cancellationToken)
        {
                var userId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(user);

                if (userId is null)
                {
                        return IsCompanyUser(user) ? TypedResults.Unauthorized() : TypedResults.NotFound();
                }

                var access = await companyAccessService.FindAccessibleCompanyAsync(
                        userId.Value, companyId, cancellationToken);

                if (access is null)
                {
                        // Same answer for "does not exist" and "belongs to someone else".
                        return TypedResults.NotFound();
                }

                // The company predicate uses the company identifier verified above, never the raw
                // route value.
                var fiscalPeriods = await databaseContext.FiscalPeriods
                        .AsNoTracking()
                        .Where(period => period.CompanyId == access.CompanyId)
                        .OrderByDescending(period => period.StartDate)
                        .ThenBy(period => period.Id)
                        .Take(MaxFiscalPeriods)
                        .Select(period => new
                        {
                                period.Id,
                                period.Title,
                                period.StartDate,
                                period.EndDate,
                                period.Status,
                        })
                        .ToListAsync(cancellationToken);

                return TypedResults.Ok(new CompanyOverviewResponse(
                        Company: ToSummary(access),
                        FiscalPeriods: fiscalPeriods
                                .Select(period => new FiscalPeriodResponse(
                                        Id: period.Id,
                                        Title: period.Title,
                                        StartDate: period.StartDate,
                                        EndDate: period.EndDate,
                                        Status: period.Status.ToString()))
                                .ToList()));
        }

        /// <summary>Persists public metadata for the pre-provisioned local CNG identity key.</summary>
        public static async Task<IResult> EnrollCustomerInstallationIdentityAsync(
                HttpContext httpContext,
                [FromBody] CustomerInstallationIdentityEnrollmentRequest request,
                [FromServices] IAntiforgery antiforgery,
                [FromServices] Infrastructure.Licensing.CustomerInstallationIdentityEnrollmentService enrollmentService,
                CancellationToken cancellationToken)
        {
                if (request is null)
                        return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

                if (!await antiforgery.IsRequestValidAsync(httpContext))
                        return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                // F3 (D-142): the Infrastructure master principal has no NameIdentifier by design (D-064).
                // The route is already restricted to AccountKind=Infrastructure, so a missing id means
                // "master" and the audit actor stays null; a PRESENT but malformed id is still refused.
                if (!TryResolveInfrastructureActor(httpContext.User, out var userId))
                        return TypedResults.Unauthorized();

                var result = await enrollmentService.EnrollAsync(
                        userId,
                        request.ConfirmSoftwareProviderRisk,
                        cancellationToken,
                        userId is null ? "infrastructure-master" : null);

                if (result.Success)
                        return TypedResults.Ok(new
                        {
                                result.AlreadyEnrolled,
                                result.KeyId,
                                result.AssuranceLevel
                        });

                var statusCode = result.ErrorCode is "installation_identity_platform_unsupported" or
                        "installation_identity_key_unavailable" or "installation_identity_proof_failed" or
                        "license_audit_unavailable"
                        ? StatusCodes.Status503ServiceUnavailable
                        : result.ErrorCode == "installation_identity_enrollment_busy"
                                ? StatusCodes.Status409Conflict
                                : StatusCodes.Status400BadRequest;

                return TypedResults.Problem(
                        title: "ثبت هویت نصب انجام نشد.",
                        detail: result.ErrorCode,
                        statusCode: statusCode);
        }

        /// <summary>
        /// License-first status projection (D-060): reachable in every gate state and derived only
        /// from the server-resolved signed payload; client input is never trusted here.
        /// D-169: <c>State</c>/<c>Status</c>/<c>ErrorCode</c>/<c>License</c> always describe the
        /// actual installed license; effective Development runtime access is reported separately
        /// as <c>DevelopmentTestBypassEnabled</c> and never upgrades the reported state.
        /// </summary>
        public static async Task<IResult> GetLicensingStatusAsync(
                HttpContext httpContext,
                [FromServices] Infrastructure.Licensing.ILicenseRuntimeStateService stateService,
                CancellationToken cancellationToken)
        {
                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                var snapshot = await stateService.ResolveAsync(cancellationToken);

                // OD-E (D-142): LicenseId / CompanyReference detail is disclosed to Infrastructure callers only;
                // anonymous and ordinary callers get state, mode, status and error code.
                var isInfrastructure = httpContext.User.Identity?.IsAuthenticated == true &&
                        string.Equals(httpContext.User.FindFirstValue("AccountKind"), "Infrastructure", StringComparison.Ordinal);
                object? license = null;
                if (isInfrastructure && snapshot.ValidatedPayload is { } payload)
                {
                        license = new
                        {
                                payload.LicenseId,
                                payload.Sequence,
                                payload.ProductCode,
                                payload.LicenseKind,
                                payload.IssuedAtUtc,
                                payload.NotBeforeUtc,
                                payload.ExpiresAtUtc,
                                payload.SupportUntilUtc,
                                payload.UpdatesUntilUtc,
                                MaxCompanies = payload.Limits?.MaxCompanies,
                                Subsystems = payload.Limits?.Subsystems ?? Array.Empty<string>(),
                                CompanyEntitlements = (payload.CompanyEntitlements ?? Array.Empty<Faranou.Licensing.Contracts.CompanyLicenseEntitlement>())
                                        .Where(item => item is not null)
                                        .Select(item => new
                                        {
                                                item!.CompanyReference,
                                                item.Modules,
                                                item.MaxUsers,
                                                item.Features
                                        })
                                        .ToArray()
                        };
                }

                return TypedResults.Ok(new
                {
                        State = snapshot.State.ToString().ToLowerInvariant(),
                        DeploymentMode = snapshot.DeploymentMode.ToLowerInvariant(),
                        Status = snapshot.Status?.ToString(),
                        snapshot.ErrorCode,
                        License = license,
                        snapshot.ResolvedAtUtc,
                        snapshot.DevelopmentTestBypassEnabled
                });
        }

        /// <summary>
        /// POST /api/v1/licensing/amendments/process: imports the delivered amendment envelope through the
        /// existing import path and returns the signed customer outcome (D-137 stage 4). The installation
        /// identity comes from server settings, never from the request.
        /// </summary>
        public static async Task<IResult> ProcessLicenseAmendmentAsync(
                HttpContext httpContext,
                [FromBody] CustomerLicenseAmendmentRequest request,
                [FromServices] IAntiforgery antiforgery,
                [FromServices] Infrastructure.Licensing.CustomerLicenseAmendmentAcknowledgementService service,
                [FromServices] Microsoft.Extensions.Options.IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings> settings,
                CancellationToken cancellationToken)
        {
                if (request is null)
                        return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

                if (!await antiforgery.IsRequestValidAsync(httpContext))
                        return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                var installationId = settings.Value.InstallationId;
                if (string.IsNullOrWhiteSpace(installationId))
                        return TypedResults.Problem(title: "هویت نصب پیکربندی نشده است.", statusCode: StatusCodes.Status503ServiceUnavailable);

                // The master Infrastructure sign-in has no user id claim; audit actor is optional there.
                Guid? userId = Guid.TryParse(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedUserId)
                        ? parsedUserId
                        : null;

                var result = await service.ProcessAsync(
                        new Infrastructure.Licensing.CustomerLicenseAmendmentPacket(
                                request.RequestId ?? string.Empty,
                                request.Nonce ?? string.Empty,
                                request.PayloadSha256 ?? string.Empty,
                                request.CustomerReference ?? string.Empty),
                        request.EnvelopeJson ?? string.Empty,
                        installationId,
                        userId,
                        cancellationToken);

                if (result.Acknowledged)
                        return TypedResults.Ok(result.Acknowledgement);

                var status = result.NotAcknowledgedCode is "amendment_not_processed" or
                        "amendment_ack_signer_unavailable" or "amendment_ack_signer_key_untrusted" or
                        "amendment_ack_signature_invalid"
                        ? StatusCodes.Status503ServiceUnavailable
                        : StatusCodes.Status400BadRequest;
                return TypedResults.Json(new { error = result.NotAcknowledgedCode }, statusCode: status);
        }

        /// <summary>
        /// Actor of an Infrastructure-only route. The master account carries no NameIdentifier (D-064), so an
        /// absent claim yields a null actor; a claim that is present but not a non-empty Guid is rejected.
        /// Callers must already be restricted to AccountKind=Infrastructure by the endpoint policy.
        /// </summary>
        internal static bool TryResolveInfrastructureActor(ClaimsPrincipal user, out Guid? actor)
        {
                actor = null;
                if (!string.Equals(user.FindFirstValue("AccountKind"), "Infrastructure", StringComparison.Ordinal))
                        return false;
                var value = user.FindFirstValue(ClaimTypes.NameIdentifier);
                if (value is null)
                        return true;
                if (!Guid.TryParse(value, out var parsed) || parsed == Guid.Empty)
                        return false;
                actor = parsed;
                return true;
        }

        /// <summary>Imports a customer license for the installation configured by the server, never by the request.</summary>
        public static async Task<IResult> ImportCustomerLicenseAsync(
                HttpContext httpContext,
                [FromBody] CustomerLicenseImportRequest request,
                [FromServices] IAntiforgery antiforgery,
                [FromServices] Infrastructure.Licensing.CustomerLicenseImportService importService,
                [FromServices] Microsoft.Extensions.Options.IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings> settings,
                CancellationToken cancellationToken)
        {
                if (request is null)
                        return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

                if (!await antiforgery.IsRequestValidAsync(httpContext))
                        return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                var installationId = settings.Value.InstallationId;
                if (string.IsNullOrWhiteSpace(installationId))
                        return TypedResults.Problem(title: "هویت نصب پیکربندی نشده است.", statusCode: StatusCodes.Status503ServiceUnavailable);

                if (!TryResolveInfrastructureActor(httpContext.User, out var userId))
                        return TypedResults.Unauthorized();

                var result = await importService.ImportAsync(
                        request.EnvelopeJson ?? string.Empty,
                        installationId,
                        userId,
                        cancellationToken);

                if (result.Success)
                        return TypedResults.Ok(new
                        {
                                result.AlreadyInstalled,
                                Status = result.Status?.ToString()
                        });

                var statusCode = result.ErrorCode is "license_audit_unavailable" or
                        "installation_identity_proof_unavailable" or "offline_revocation_unavailable"
                        ? StatusCodes.Status503ServiceUnavailable
                        : result.ErrorCode is "license_import_busy" or
                                "license_import_conflict" or "license_import_concurrency_conflict" or
                                "license_sequence_replay_or_downgrade" or
                                "license_id_change_requires_reactivation" or
                                "installation_identity_changed_reactivation_required"
                                ? StatusCodes.Status409Conflict
                                : StatusCodes.Status400BadRequest;

                return TypedResults.Problem(
                        title: "فعال‌سازی مجوز انجام نشد.",
                        detail: result.ErrorCode,
                        statusCode: statusCode);
        }

        /// <summary>
        /// POST /api/v1/licensing/vendor-commands/apply — operator-only delivery of a signed Vendor
        /// operational command (D-131/D-134). The consumer decides; this handler only maps the
        /// decision to an HTTP status and never echoes free text from the envelope.
        /// </summary>
        public static async Task<IResult> ApplyVendorCommandAsync(
                HttpContext httpContext,
                [FromBody] Faranou.Licensing.Contracts.VendorOperationalCommandEnvelope envelope,
                [FromServices] IAntiforgery antiforgery,
                [FromServices] Infrastructure.VendorCommands.VendorOperationalCommandConsumer consumer,
                CancellationToken cancellationToken)
        {
                if (!await antiforgery.IsRequestValidAsync(httpContext))
                        return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                if (!consumer.Enabled)
                        return TypedResults.Problem(
                                title: "مصرف فرمان عملیاتی برای این نصب فعال نیست.",
                                detail: Infrastructure.VendorCommands.VendorCommandCodes.ConsumerNotConfigured,
                                statusCode: StatusCodes.Status503ServiceUnavailable);

                var result = await consumer.ConsumeAsync(envelope, cancellationToken);
                if (result.Success)
                {
                        if (!consumer.ExecuteCommands)
                        {
                                // Stage 1 D-134 compatibility: no lock/unlock effect executed, Applied is false.
                                return TypedResults.Ok(new { Applied = false, result.Replayed });
                        }

                        return TypedResults.Ok(new
                        {
                                result.Applied,
                                result.Replayed,
                                result.State,
                                result.Acknowledgement
                        });
                }

                var statusCode = result.ErrorCode switch
                {
                        Infrastructure.VendorCommands.VendorCommandCodes.ConsumerNotConfigured or
                                Infrastructure.VendorCommands.VendorCommandCodes.InternalError or
                                Infrastructure.VendorCommands.VendorCommandCodes.ApplyFailed
                                => StatusCodes.Status503ServiceUnavailable,
                        Infrastructure.VendorCommands.VendorCommandCodes.ConsumerBusy or
                                Infrastructure.VendorCommands.VendorCommandCodes.PersistenceConflict or
                                Infrastructure.VendorCommands.VendorCommandCodes.ReplayDetected or
                                Infrastructure.VendorCommands.VendorCommandCodes.SequenceInvalid
                                => StatusCodes.Status409Conflict,
                        Infrastructure.VendorCommands.VendorCommandCodes.Expired or
                                Infrastructure.VendorCommands.VendorCommandCodes.BindingMismatch
                                => StatusCodes.Status403Forbidden,
                        _ => StatusCodes.Status400BadRequest
                };

                var extensions = consumer.ExecuteCommands && result.Acknowledgement is not null
                        ? new Dictionary<string, object?> { ["acknowledgement"] = result.Acknowledgement }
                        : null;

                return TypedResults.Problem(
                        title: "فرمان عملیاتی پذیرفته نشد.",
                        detail: result.ErrorCode,
                        statusCode: statusCode,
                        extensions: extensions);
        }

        public static async Task<IResult> GetVendorCommandsStatusAsync(
                HttpContext httpContext,
                [FromServices] Data.DatabaseContext database,
                [FromServices] Infrastructure.VendorCommands.VendorOperationalCommandConsumer consumer,
                [FromServices] Infrastructure.VendorCommands.ICustomerOperationalControlStateService controlStateService,
                [FromServices] Microsoft.Extensions.Options.IOptions<Infrastructure.Licensing.LicenseRuntimeGateOptions> gateOptions,
                CancellationToken cancellationToken)
        {
                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                var control = await controlStateService.ResolveAsync(companyId: null, cancellationToken);
                var currentInstallationId = control.InstallationId;
                if (string.IsNullOrWhiteSpace(currentInstallationId))
                {
                        return TypedResults.Ok(new
                        {
                                enabled = consumer.Enabled,
                                executeCommands = consumer.ExecuteCommands,
                                deploymentMode = gateOptions.Value.DeploymentMode,
                                operationalControl = control,
                                commands = Array.Empty<object>()
                        });
                }

                var rawItems = await database.VendorOperationalCommandInbox.AsNoTracking()
                        .Where(item => item.InstallationId == currentInstallationId)
                        .OrderByDescending(item => item.Sequence)
                        .ThenByDescending(item => item.ReceivedAtUtc)
                        .Take(50)
                        .Select(item => new
                        {
                                item.CommandId,
                                item.InstallationId,
                                item.CustomerReference,
                                item.CompanyReference,
                                item.Sequence,
                                item.Action,
                                item.ReasonCode,
                                item.ReasonNote,
                                item.ReferenceDocument,
                                item.State,
                                item.IssuedAtUtc,
                                item.ExpiresAtUtc,
                                item.ReceivedAtUtc,
                                item.AppliedAtUtc,
                                item.ProcessingStartedAtUtc,
                                item.ProcessingCompletedAtUtc,
                                item.ProcessingMilliseconds,
                                item.ExecutionErrorCode,
                                item.AcknowledgementId,
                                item.AcknowledgementResult,
                                item.AcknowledgementSigningKeyId,
                                HasSignedAcknowledgement = item.AcknowledgementEnvelopeJson != null
                        })
                        .ToListAsync(cancellationToken);

                var items = rawItems
                        .Where(item => string.Equals(item.InstallationId, currentInstallationId, StringComparison.Ordinal))
                        .ToList();

                return TypedResults.Ok(new
                {
                        enabled = consumer.Enabled,
                        executeCommands = consumer.ExecuteCommands,
                        deploymentMode = gateOptions.Value.DeploymentMode,
                        operationalControl = control,
                        commands = items
                });
        }

        public static async Task<IResult> DownloadVendorCommandAcknowledgementAsync(
                HttpContext httpContext,
                Guid commandId,
                [FromServices] Data.DatabaseContext database,
                [FromServices] Microsoft.Extensions.Options.IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings> provisioningSettings,
                CancellationToken cancellationToken)
        {
                httpContext.Response.Headers.CacheControl = "no-store";
                httpContext.Response.Headers.Pragma = "no-cache";

                var currentInstallationId = provisioningSettings.Value.InstallationId;
                if (string.IsNullOrWhiteSpace(currentInstallationId) ||
                    !string.Equals(currentInstallationId, currentInstallationId.Trim(), StringComparison.Ordinal))
                {
                        return TypedResults.Problem(
                                title: "هویت نصب پیکربندی نشده است.",
                                statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                var row = await database.VendorOperationalCommandInbox.AsNoTracking()
                        .Where(item => item.CommandId == commandId)
                        .Select(item => new
                        {
                                item.CommandId,
                                item.InstallationId,
                                item.AcknowledgementEnvelopeJson
                        })
                        .SingleOrDefaultAsync(cancellationToken);

                if (row is null ||
                    !string.Equals(row.InstallationId, currentInstallationId, StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(row.AcknowledgementEnvelopeJson))
                {
                        return TypedResults.Problem(
                                title: "رسید امضاشده برای این فرمان یافت نشد.",
                                statusCode: StatusCodes.Status404NotFound);
                }

                var bytes = System.Text.Encoding.UTF8.GetBytes(row.AcknowledgementEnvelopeJson);
                return TypedResults.File(
                        bytes,
                        contentType: "application/json; charset=utf-8",
                        fileDownloadName: $"command-ack-{commandId:D}.json");
        }

        private static bool IsCompanyUser(ClaimsPrincipal user)
        {
                return string.Equals(
                        user.FindFirst(Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType)?.Value,
                        Infrastructure.Tenancy.CompanyAccessService.UserAccountKind,
                        StringComparison.Ordinal);
        }

        private static CompanySummaryResponse ToSummary(Infrastructure.Tenancy.CompanyAccess access)
        {
                return new CompanySummaryResponse(
                        Id: access.CompanyId,
                        Name: access.CompanyName,
                        NationalId: access.NationalId,
                        RoleName: access.RoleName);
        }
}

public sealed record MyProfileResponse(
        string Username,
        string? FirstName,
        string? LastName,
        string? EmailAddress,
        string? CellPhoneNumber,
        bool IsEmailAddressVerified,
        bool IsCellPhoneNumberVerified,
        DateTime? LastLoginDateTime,
        DateTime InsertDateTime);

public sealed record LoginHistoryItemResponse(
        string EventType,
        DateTime OccurredAtUtc,
        string? IpAddress);

/// <summary>Allowlisted view of one active session (D-069: no IP, no user agent).</summary>
public sealed record MySessionResponse(
        Guid SessionId,
        bool IsCurrent,
        DateTime CreatedAtUtc,
        DateTime LastSeenAtUtc);

public sealed record RevokeOthersResponse(int RevokedCount);

public sealed record ChangeMyPasswordRequest(
        string? CurrentPassword,
        string? NewPassword,
        string? ConfirmNewPassword);

public sealed record SessionResponse(
        string Username,
        string FullName,
        string AccountKind,
        bool IsAdministrator);

public sealed record CompleteProvisioningEnrollmentRequest(
        string? Username, string? EnrollmentToken, string? NewPassword);

public sealed record ReissueProvisioningEnrollmentRequest(string? ReasonCode);

public sealed record CustomerInstallationIdentityEnrollmentRequest(bool ConfirmSoftwareProviderRisk);

public sealed record CustomerLicenseImportRequest(string? EnvelopeJson);

public sealed record CustomerLicenseAmendmentRequest(
        string? RequestId,
        string? Nonce,
        string? PayloadSha256,
        string? CustomerReference,
        string? EnvelopeJson);

public sealed record AntiforgeryTokenResponse(
        string HeaderName,
        string RequestToken);

public sealed record CompanySummaryResponse(
        Guid Id,
        string Name,
        string? NationalId,
        string RoleName);

/// <summary>
/// A fiscal period. The dates are calendar dates (ISO <c>yyyy-MM-dd</c>, Gregorian) as
/// stored in the database; the client converts them to the Persian calendar for display.
/// </summary>
public sealed record FiscalPeriodResponse(
        Guid Id,
        string Title,
        DateOnly StartDate,
        DateOnly EndDate,
        string Status);

public sealed record CompanyOverviewResponse(
        CompanySummaryResponse Company,
        IReadOnlyList<FiscalPeriodResponse> FiscalPeriods);
