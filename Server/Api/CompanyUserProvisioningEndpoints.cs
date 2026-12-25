using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Server.Api;

/// <summary>
/// D-078: creates a user account for — or adds an existing account to — the route company.
/// The same-company membership becomes active immediately; no Pending request, no
/// destination re-approval, and no role, permission or fiscal grant of any kind (the role
/// stays unset until <c>roles.assign</c>, under the D-071 delegation ceiling).
/// Cross-company provisioning is impossible by construction: the actor must already hold
/// an active membership plus <c>users.create</c> in the very company of the route, so a
/// manager of company A can never create an active membership in company B; the only path
/// into another company remains the destination-approved membership request workflow.
/// </summary>
public static class CompanyUserProvisioningEndpoints
{
    /// <summary>The company-scoped permission gating this endpoint (D-078 seed).</summary>
    public const string CreateUserPermissionCode = "users.create";

    public static RouteGroupBuilder MapCompanyUserProvisioningEndpoints(this RouteGroupBuilder api)
    {
        var users = api.MapGroup("/companies/{companyId:guid}/users")
            .RequireAuthorization(policy => policy.RequireClaim(
                Infrastructure.Tenancy.CompanyAccessService.AccountKindClaimType,
                Infrastructure.Tenancy.CompanyAccessService.UserAccountKind));

        users.MapPost("", CreateUserForCompanyAsync)
            .RequireRateLimiting(Infrastructure.Security.RateLimitingPolicies.ApiSensitivePolicy);
        return users;
    }

    /// <summary>
    /// POST /api/v1/companies/{companyId}/users (sensitive rate limit + anti-forgery).
    /// The response is deliberately uniform: 201 whether the account was created or an
    /// existing account was reused, so the endpoint cannot be abused to enumerate which
    /// usernames exist in the installation. The payload states what actually happened.
    /// </summary>
    public static async Task<IResult> CreateUserForCompanyAsync(
        Guid companyId,
        HttpContext httpContext,
        ClaimsPrincipal principal,
        [FromBody] CreateUserRequest request,
        [FromServices] IAntiforgery antiforgery,
        Data.DatabaseContext database,
        Infrastructure.Security.PasswordHashService passwordHashService,
        [FromServices] Infrastructure.Tenancy.CompanyAccessService companyAccess,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var actorId = Infrastructure.Tenancy.CompanyAccessService.GetUserId(principal);
        if (actorId is null)
            return TypedResults.Unauthorized();

        var (authorizationFailure, isInstallationAdministrator) = await AuthorizeCompanyUserCreatorAsync(
            database, companyAccess, actorId.Value, companyId, cancellationToken);
        if (authorizationFailure is not null)
            return authorizationFailure;

        if (request is null)
            return TypedResults.BadRequest(new { error = "اطلاعات کاربر یا سیاست رمز عبور معتبر نیست." });
        if (!await antiforgery.IsRequestValidAsync(httpContext))
            return TypedResults.Problem(title: "درخواست نامعتبر است.", statusCode: StatusCodes.Status400BadRequest);

        if (UserCreationValidation.Validate(request,
                out var email, out var username, out var firstName, out var lastName,
                out var cellPhone, out var password) is { } validationError)
            return TypedResults.BadRequest(new { error = validationError });

        var targetCompany = await database.Companies.AsNoTracking()
            .Where(item => item.Id == companyId && item.IsActive)
            .Select(item => new { item.Id, item.TenantId, item.CustomerBoundaryId })
            .FirstOrDefaultAsync(cancellationToken);
        if (targetCompany is null)
            return TypedResults.NotFound();

        // Seat capacity (D-059 §2/§5, block-new): a new active membership consumes one seat of the
        // signed company entitlement. The service is resolved from the request services so the
        // endpoint keeps its signature; a missing service fails closed when enforcement is enabled.
        if (Infrastructure.Licensing.CompanySeatEnforcementEndpointHelper.TryResolve(
                httpContext, out var seatEnforcement) is { } seatFailure)
            return seatFailure;

        Infrastructure.Licensing.CompanySeatReservation? seatReservation = null;
        try
        {
            if (seatEnforcement is not null)
            {
                seatReservation = await seatEnforcement.ReserveAsync(companyId, cancellationToken);
                if (!seatReservation.Decision.Allowed)
                    return Infrastructure.Licensing.CompanySeatDecisionResults.ToFailureResult(seatReservation.Decision);
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;

            var existingUser = await database.Users
                .Where(user => user.TenantId == targetCompany.TenantId)
                .FirstOrDefaultAsync(user => user.Username != null && user.Username.ToLower() == username.ToLower(),
                    cancellationToken);
            if (existingUser is not null)
                return await AddExistingUserToCompanyAsync(
                    httpContext, database, existingUser, companyId, targetCompany.TenantId,
                    targetCompany.CustomerBoundaryId, actorId.Value,
                    isInstallationAdministrator, now, seatReservation, cancellationToken);

            return await CreateNewUserWithMembershipAsync(
                httpContext, database, passwordHashService, companyId, targetCompany.TenantId, actorId.Value,
                isInstallationAdministrator, request, email, username, firstName, lastName,
                cellPhone, password!, now, seatReservation, cancellationToken);
        }
        catch (Exception exception) when (Infrastructure.Licensing.CompanySeatConcurrency.IsRetryableFailure(exception))
        {
            // The database chose this request as the deadlock victim (or a lock wait timed out) while
            // the seat reservation and the duplicate probes were serialised: nothing was written.
            return TypedResults.Conflict(new ProblemDetails
            {
                Title = "عملیات هم‌زمان دیگری روی همین اطلاعات در حال انجام بود؛ وضعیت را بررسی و دوباره تلاش کنید.",
                Status = StatusCodes.Status409Conflict,
            });
        }
        finally
        {
            if (seatReservation is not null)
                await seatReservation.DisposeAsync();
        }
    }

    private static async Task<IResult> AddExistingUserToCompanyAsync(
        HttpContext httpContext,
        Data.DatabaseContext database,
        Domain.User existingUser,
        Guid companyId,
        Guid? companyTenantId,
        Guid? companyCustomerBoundaryId,
        Guid actorId,
        bool isInstallationAdministrator,
        DateTime now,
        Infrastructure.Licensing.CompanySeatReservation? seatReservation,
        CancellationToken cancellationToken)
    {
        if (existingUser.TenantId != companyTenantId)
            return TypedResults.Conflict(new { error = "نام کاربری، ایمیل یا شماره همراه قبلاً ثبت شده است." });

        // Fail closed when the matched account belongs to another customer boundary (D-038):
        // never attach a foreign customer's user and never disclose its active/inactive status or UserId.
        var crossesCustomerBoundary = await database.UserCompanyMemberships.AsNoTracking()
            .AnyAsync(membership =>
                membership.UserId == existingUser.Id &&
                membership.CompanyId != companyId &&
                membership.Company.CustomerBoundaryId != companyCustomerBoundaryId,
                cancellationToken);
        if (crossesCustomerBoundary)
            return TypedResults.Conflict(new { error = "نام کاربری، ایمیل یا شماره همراه قبلاً ثبت شده است." });

        if (!existingUser.IsActive)
            return TypedResults.Conflict(new
            {
                error = "حساب کاربری با این نام کاربری فعال نیست؛ فعال‌سازی حساب از مسیر مدیر نصب سامانه است.",
            });

        var existingMembership = await database.UserCompanyMemberships
            .FirstOrDefaultAsync(membership =>
                membership.UserId == existingUser.Id &&
                membership.CompanyId == companyId,
                cancellationToken);
        if (existingMembership is { IsActive: true })
            return TypedResults.Conflict(new { error = "کاربر در این شرکت از قبل عضویت فعال دارد." });
        if (existingMembership is not null)
            return TypedResults.Conflict(new
            {
                error = "عضویت جدید یا غیرفعال باید ابتدا از مسیر درخواست و تأیید شرکت تعیین تکلیف شود.",
            });

        database.UserCompanyMemberships.Add(new Domain.UserCompanyMembership
        {
            UserId = existingUser.Id,
            TenantId = companyTenantId,
            CompanyId = companyId,
            RoleId = null,
            Role = null,
            IsActive = true,
            CreatedAtUtc = now,
        });
        database.SecurityAuditEvents.Add(CreateAudit(
            actorId, companyTenantId, companyId, "UserMembershipCreated", existingUser.Id, now, httpContext,
            new
            {
                userId = existingUser.Id,
                userCreated = false,
                membershipCreated = true,
                roleId = (string?)null,
            }));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            if (seatReservation is not null)
                await seatReservation.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            return TypedResults.Conflict(new { error = "عضویت کاربر در این شرکت هم‌زمان ایجاد شده است." });
        }

        SetNoStore(httpContext);
        return TypedResults.Created(
            $"/api/v1/companies/{companyId}/users",
            new CompanyUserProvisionedResponse(existingUser.Id, UserCreated: false));
    }

    private static async Task<IResult> CreateNewUserWithMembershipAsync(
        HttpContext httpContext,
        Data.DatabaseContext database,
        Infrastructure.Security.PasswordHashService passwordHashService,
        Guid companyId,
        Guid? companyTenantId,
        Guid actorId,
        bool isInstallationAdministrator,
        CreateUserRequest request,
        string? email,
        string username,
        string? firstName,
        string? lastName,
        string? cellPhone,
        string password,
        DateTime now,
        Infrastructure.Licensing.CompanySeatReservation? seatReservation,
        CancellationToken cancellationToken)
    {
        await using var activationHold = await Infrastructure.Licensing.ActivationSqlLock.TryHoldOffActivationAsync(
            database, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, cancellationToken);
        if (activationHold is null)
            return TypedResults.Conflict(new { error = Infrastructure.Licensing.ActivationSqlLock.BusyMessage });

        var duplicate = await database.Users.AsNoTracking().AnyAsync(user =>
            (email != null && user.EmailAddress != null && user.EmailAddress.ToLower() == email.ToLower()) ||
            (user.TenantId == companyTenantId && user.Username != null && user.Username.ToLower() == username.ToLower()) ||
            cellPhone != null && user.CellPhoneNumber == cellPhone,
            cancellationToken);
        if (duplicate)
            return TypedResults.Conflict(new { error = "نام کاربری، ایمیل یا شماره همراه قبلاً ثبت شده است." });

        var user = new Domain.User(email)
        {
            TenantId = companyTenantId,
            Username = username,
            FirstName = firstName,
            LastName = lastName,
            CellPhoneNumber = cellPhone,
            Password = passwordHashService.Hash(password),
            IsActive = request.IsActive,
            IsSystemic = false,
            IsUndeletable = false,
        };

        database.Users.Add(user);
        database.UserCompanyMemberships.Add(new Domain.UserCompanyMembership
        {
            UserId = user.Id,
            TenantId = companyTenantId,
            CompanyId = companyId,
            RoleId = null,
            Role = null,
            IsActive = true,
            CreatedAtUtc = now,
        });
        database.SecurityAuditEvents.Add(CreateAudit(
            actorId, companyTenantId, companyId, "UserCreated", user.Id, now, httpContext,
            new { username = user.Username, isActive = user.IsActive }));
        database.SecurityAuditEvents.Add(CreateAudit(
            actorId, companyTenantId, companyId, "UserMembershipCreated", user.Id, now, httpContext,
            new
            {
                userId = user.Id,
                userCreated = true,
                membershipCreated = true,
                roleId = (string?)null,
            }));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            if (seatReservation is not null)
                await seatReservation.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            return TypedResults.Conflict(new { error = "نام کاربری، ایمیل یا شماره همراه قبلاً ثبت شده است." });
        }

        SetNoStore(httpContext);
        return TypedResults.Created(
            $"/api/v1/companies/{companyId}/users",
            new CompanyUserProvisionedResponse(user.Id, UserCreated: true));
    }

    private static async Task<(IResult? Failure, bool IsInstallationAdministrator)>
        AuthorizeCompanyUserCreatorAsync(
            Data.DatabaseContext database,
            Infrastructure.Tenancy.CompanyAccessService companyAccess,
            Guid actorId,
            Guid companyId,
            CancellationToken cancellationToken)
    {
        if (await UserAdministrationEndpoints.IsInstallationAdministratorAsync(
                actorId, database, cancellationToken))
        {
            if (!companyId.Equals(Guid.Empty) && await database.Companies.AsNoTracking()
                    .AnyAsync(company => company.Id == companyId && company.IsActive, cancellationToken))
                return (null, true);
            return (TypedResults.NotFound(), false);
        }

        if (await companyAccess.FindAccessibleCompanyAsync(actorId, companyId, cancellationToken) is null)
            return (TypedResults.NotFound(), false);

        if (!await companyAccess.HasPermissionAsync(
                actorId, companyId, CreateUserPermissionCode, cancellationToken))
            return (TypedResults.Json(
                new { error = "شما مجاز به ایجاد کاربر در این شرکت نیستید." },
                statusCode: StatusCodes.Status403Forbidden), false);

        return (null, false);
    }

    private static Domain.SecurityAuditEvent CreateAudit(
        Guid actorId,
        Guid? tenantId,
        Guid companyId,
        string eventType,
        Guid targetUserId,
        DateTime occurredAtUtc,
        HttpContext httpContext,
        object details) => new()
    {
        UserId = actorId,
        TenantId = tenantId,
        CompanyId = companyId,
        EventType = eventType,
        EntityType = "User",
        EntityId = targetUserId.ToString(),
        OccurredAtUtc = occurredAtUtc,
        CorrelationId = System.Diagnostics.Activity.Current?.Id ?? httpContext.TraceIdentifier,
        IpAddress = httpContext.Connection.RemoteIpAddress?.ToString(),
        DetailsJson = System.Text.Json.JsonSerializer.Serialize(details),
    };

    private static bool IsUniqueConstraintViolation(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException!)
        {
            if (current is SqlException sqlException && sqlException.Number is 2601 or 2627)
                return true;
        }
        return false;
    }

    private static void SetNoStore(HttpContext httpContext)
    {
        httpContext.Response.Headers.CacheControl = "no-store";
        httpContext.Response.Headers.Pragma = "no-cache";
    }
}

public sealed record CompanyUserProvisionedResponse(Guid UserId, bool UserCreated);
