using System.Data;
using Faranou.Licensing.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// Configuration of company seat (MaxUsers) enforcement (D-059 §2/§5, block-new).
/// The enforcement is opt-in: with Enabled=false the host behaves exactly as before, which keeps
/// the rollout a deployment decision. When enabled, every new or reactivated company membership
/// is checked against the signed, validated company entitlement of the current license.
/// </summary>
public sealed class CompanySeatEnforcementOptions
{
    public const string SectionName = "Licensing:SeatEnforcement";

    public bool Enabled { get; set; }
}

/// <summary>Outcome of one seat-capacity evaluation. A bypassed decision is not an allow under enforcement.</summary>
public sealed record CompanySeatDecision(
    bool Allowed,
    bool Enforced,
    string? DenyCode,
    int? MaxUsers,
    int ActiveUsers)
{
    public static CompanySeatDecision Bypassed() => new(true, false, null, null, 0);

    public static CompanySeatDecision Allow(int maxUsers, int activeUsers) =>
        new(true, true, null, maxUsers, activeUsers);

    public static CompanySeatDecision Deny(string denyCode, int? maxUsers, int activeUsers) =>
        new(false, true, denyCode, maxUsers, activeUsers);
}

/// <summary>
/// Holds the serializable transaction and the SQL Server application lock that make the
/// count-then-insert seat check atomic. The caller must commit after its own SaveChanges;
/// disposing without a commit rolls everything back.
/// </summary>
public sealed class CompanySeatReservation : IAsyncDisposable
{
    private readonly IDbContextTransaction? _transaction;
    private bool _completed;

    internal CompanySeatReservation(CompanySeatDecision decision, IDbContextTransaction? transaction)
    {
        Decision = decision;
        _transaction = transaction;
    }

    public CompanySeatDecision Decision { get; }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (_transaction is null || _completed)
            return;

        await _transaction.CommitAsync(cancellationToken);
        _completed = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is null)
            return;

        // Disposing an uncommitted EF transaction rolls it back; no explicit rollback is needed.
        await _transaction.DisposeAsync();
    }
}

public interface ICompanySeatEnforcementService
{
    /// <summary>Read-only evaluation (no lock, no transaction) for status and reporting.</summary>
    Task<CompanySeatDecision> EvaluateAsync(Guid companyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomic reservation of one seat: takes the per-company lock, recounts under it and returns a
    /// reservation the caller commits together with its own write.
    /// </summary>
    Task<CompanySeatReservation> ReserveAsync(Guid companyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomic reservation of the first seat of a company that a verified Vendor provisioning
    /// package is about to create (D-132 §8). The signed <see cref="Domain.CompanySetupRecord"/>
    /// mapping does not exist yet, so the caller passes the Vendor-signed company reference and
    /// installation binding of the package it has already verified. A package without a company
    /// reference has no signed mapping and is denied fail-closed like any unmapped company.
    /// </summary>
    Task<CompanySeatReservation> ReserveForProvisioningAsync(
        Guid companyId,
        string? companyReference,
        string installationId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Central, fail-closed enforcement of the signed per-company <c>MaxUsers</c> entitlement.
/// A seat is one active <see cref="Domain.UserCompanyMembership"/> of a non-systemic user in the
/// company (D-059 §2: a user in two companies consumes one seat in each). The cap comes only from
/// the validated payload of the current license; a lowered cap never deactivates existing members
/// (block-new). The Vendor never reads this database; it receives signed usage reports instead.
/// </summary>
/// <remarks>
/// D-169: this service is deliberately independent of the Development test bypass. It reads only
/// the actual license snapshot (<see cref="ILicenseRuntimeStateService"/>), so a usable license
/// keeps enforcing its real <c>MaxUsers</c> cap with the bypass on, and a missing/invalid license
/// still denies new seats fail-closed — the bypass neither fabricates a payload nor grants
/// unlimited seats. The only bypass here is the pre-existing opt-in
/// <see cref="CompanySeatEnforcementOptions.Enabled"/> rollout switch.
/// </remarks>
public sealed class CompanySeatEnforcementService(
    Data.DatabaseContext database,
    ILicenseRuntimeStateService licenseState,
    IOptions<CompanySeatEnforcementOptions> options) : ICompanySeatEnforcementService
{
    public const string DenyLicenseNotActive = "seat_license_not_active";
    public const string DenyCompanyNotProvisioned = "seat_company_not_provisioned";
    public const string DenyEntitlementMissing = "seat_entitlement_missing";
    public const string DenyCapacityExceeded = "seat_capacity_exceeded";
    public const string DenyLockUnavailable = "seat_lock_unavailable";

    private const int LockTimeoutMilliseconds = 5_000;

    public async Task<CompanySeatDecision> EvaluateAsync(
        Guid companyId, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
            return CompanySeatDecision.Bypassed();

        return await EvaluateCoreAsync(companyId, cancellationToken);
    }

    public async Task<CompanySeatReservation> ReserveAsync(
        Guid companyId, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
            return new CompanySeatReservation(CompanySeatDecision.Bypassed(), null);

        var transaction = await BeginOwnTransactionAsync(cancellationToken);
        var decision = await TryAcquireLockAsync(companyId, cancellationToken)
            ? await EvaluateCoreAsync(companyId, cancellationToken)
            : CompanySeatDecision.Deny(DenyLockUnavailable, null, 0);

        return new CompanySeatReservation(decision, transaction);
    }

    public async Task<CompanySeatReservation> ReserveForProvisioningAsync(
        Guid companyId,
        string? companyReference,
        string installationId,
        CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
            return new CompanySeatReservation(CompanySeatDecision.Bypassed(), null);

        var transaction = await BeginOwnTransactionAsync(cancellationToken);
        var decision = await TryAcquireLockAsync(companyId, cancellationToken)
            ? await EvaluateProspectiveMappingAsync(companyId, companyReference, installationId, cancellationToken)
            : CompanySeatDecision.Deny(DenyLockUnavailable, null, 0);

        return new CompanySeatReservation(decision, transaction);
    }

    /// <summary>
    /// Atomicity is provided by SQL Server (the only supported production provider): a SERIALIZABLE
    /// transaction plus a transaction-owned application lock. Other providers are test-only and get
    /// an unsynchronised evaluation, never a weaker production guarantee. When the caller already
    /// owns a transaction (provisioning, membership approval) no second transaction is started and
    /// the application lock is released by that transaction's commit or rollback.
    /// </summary>
    private async Task<IDbContextTransaction?> BeginOwnTransactionAsync(CancellationToken cancellationToken)
    {
        if (!database.Database.IsSqlServer() || database.Database.CurrentTransaction is not null)
            return null;

        return await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
    }

    private async Task<CompanySeatDecision> EvaluateCoreAsync(
        Guid companyId, CancellationToken cancellationToken)
    {
        if (companyId == Guid.Empty)
            return CompanySeatDecision.Deny(DenyCompanyNotProvisioned, null, 0);

        var activeUsers = await CountActiveSeatsAsync(companyId, cancellationToken);

        // Block-new on any non-active license state: existing members are never touched, but a new
        // membership is refused until a valid license is installed (fail-closed).
        var snapshot = await licenseState.ResolveAsync(cancellationToken);
        if (snapshot.State != LicenseRuntimeState.Active || snapshot.ValidatedPayload is null)
            return CompanySeatDecision.Deny(DenyLicenseNotActive, null, activeUsers);

        var mapping = await database.CompanySetupRecords.AsNoTracking()
            .Where(record => record.CompanyId == companyId)
            .Select(record => new { record.CompanyReference, record.InstallationId })
            .FirstOrDefaultAsync(cancellationToken);
        if (mapping is null)
            return CompanySeatDecision.Deny(DenyCompanyNotProvisioned, null, activeUsers);

        return Decide(snapshot.ValidatedPayload, mapping.CompanyReference, mapping.InstallationId, activeUsers);
    }

    /// <summary>
    /// The same decision for a company whose signed mapping is created by the very transaction that
    /// is reserving the seat. The mapping values come from an already verified Vendor package; they
    /// are never read from client input.
    /// </summary>
    private async Task<CompanySeatDecision> EvaluateProspectiveMappingAsync(
        Guid companyId,
        string? companyReference,
        string installationId,
        CancellationToken cancellationToken)
    {
        if (companyId == Guid.Empty)
            return CompanySeatDecision.Deny(DenyCompanyNotProvisioned, null, 0);

        var activeUsers = await CountActiveSeatsAsync(companyId, cancellationToken);

        var snapshot = await licenseState.ResolveAsync(cancellationToken);
        if (snapshot.State != LicenseRuntimeState.Active || snapshot.ValidatedPayload is null)
            return CompanySeatDecision.Deny(DenyLicenseNotActive, null, activeUsers);

        if (string.IsNullOrWhiteSpace(companyReference) || string.IsNullOrWhiteSpace(installationId))
            return CompanySeatDecision.Deny(DenyCompanyNotProvisioned, null, activeUsers);

        return Decide(snapshot.ValidatedPayload, companyReference, installationId, activeUsers);
    }

    private static CompanySeatDecision Decide(
        LicensePayload payload,
        string companyReference,
        string installationId,
        int activeUsers)
    {
        if (!string.Equals(installationId, payload.InstallationId, StringComparison.Ordinal))
            return CompanySeatDecision.Deny(DenyCompanyNotProvisioned, null, activeUsers);

        // Payload v3: the company must be allocated from exactly one existing Subject of this payload before
        // its seat cap counts. OD-35 is open, so the cap stays the per-company MaxUsers of the allocation
        // (v2 semantics); no Subject-wide pool is invented. MaxConcurrentSessions is never consulted (D-133).
        if (payload.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion &&
            !EntitlementPolicyEngine.EvaluateCompanyV3(payload, companyReference).Allowed)
            return CompanySeatDecision.Deny(DenyEntitlementMissing, null, activeUsers);

        var entitlement = payload.CompanyEntitlements?.FirstOrDefault(item =>
            item is not null &&
            string.Equals(item.CompanyReference, companyReference, StringComparison.Ordinal));
        if (entitlement is null)
            return CompanySeatDecision.Deny(DenyEntitlementMissing, null, activeUsers);

        return activeUsers >= entitlement.MaxUsers
            ? CompanySeatDecision.Deny(DenyCapacityExceeded, entitlement.MaxUsers, activeUsers)
            : CompanySeatDecision.Allow(entitlement.MaxUsers, activeUsers);
    }

    private Task<int> CountActiveSeatsAsync(Guid companyId, CancellationToken cancellationToken) =>
        (from membership in database.UserCompanyMemberships.AsNoTracking()
         join user in database.Users.AsNoTracking() on membership.UserId equals user.Id
         where membership.CompanyId == companyId &&
               membership.IsActive &&
               !user.IsSystemic
         select membership.Id).CountAsync(cancellationToken);

    /// <summary>
    /// Takes an exclusive SQL Server application lock owned by the current transaction (released on
    /// commit or rollback) so concurrent seat checks for the same company are serialised. Raw SQL is
    /// used because EF Core has no API for application locks; the resource name is built from the
    /// company id and passed as a parameter.
    /// </summary>
    private async Task<bool> TryAcquireLockAsync(Guid companyId, CancellationToken cancellationToken)
    {
        if (!database.Database.IsSqlServer())
            return true;

        var result = new SqlParameter("@result", SqlDbType.Int) { Direction = ParameterDirection.Output };
        await database.Database.ExecuteSqlRawAsync(
            "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', @LockTimeout = @timeout;",
            new object[]
            {
                result,
                new SqlParameter("@resource", $"faranou.seat.{companyId:D}"),
                new SqlParameter("@timeout", LockTimeoutMilliseconds),
            },
            cancellationToken);

        // 0 = granted immediately, 1 = granted after waiting; negative values are timeout, cancellation, deadlock, error.
        return result.Value is int code && code >= 0;
    }
}

/// <summary>
/// Recognises the retryable SQL Server failures a seat reservation can meet: the database chose this
/// request as the deadlock victim (1205) or a lock request timed out (1222). In both cases the
/// transaction is rolled back and nothing was written, so the caller may answer with a controlled,
/// retryable response instead of an unhandled error. Mirrors CustomerBoundaryEndpoints.
/// </summary>
public static class CompanySeatConcurrency
{
    private const int DeadlockVictim = 1205;
    private const int LockTimeout = 1222;

    public static bool IsRetryableFailure(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql &&
                sql.Errors.Cast<SqlError>().Any(error => error.Number is DeadlockVictim or LockTimeout))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Maps a denied seat decision to a clear, stable API response.</summary>
public static class CompanySeatDecisionResults
{
    public static IResult ToFailureResult(this CompanySeatDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var statusCode = decision.DenyCode switch
        {
            CompanySeatEnforcementService.DenyCapacityExceeded => StatusCodes.Status409Conflict,
            CompanySeatEnforcementService.DenyLockUnavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status403Forbidden,
        };

        return TypedResults.Json(
            new
            {
                error = ToMessage(decision),
                code = decision.DenyCode,
                maxUsers = decision.MaxUsers,
                activeUsers = decision.ActiveUsers,
            },
            statusCode: statusCode);
    }

    private static string ToMessage(CompanySeatDecision decision) => decision.DenyCode switch
    {
        CompanySeatEnforcementService.DenyLicenseNotActive =>
            "افزودن کاربر جدید نیازمند لایسنس معتبر و فعال برای این نصب است.",
        CompanySeatEnforcementService.DenyCompanyNotProvisioned =>
            "این شرکت به مرجع معتبر شرکتی در لایسنس فعلی متصل نیست؛ افزودن کاربر مجاز نیست.",
        CompanySeatEnforcementService.DenyEntitlementMissing =>
            "در لایسنس فعلی برای این شرکت سقف کاربر معتبری ثبت نشده است.",
        CompanySeatEnforcementService.DenyCapacityExceeded =>
            $"سقف کاربران مجاز این شرکت پر شده است ({decision.ActiveUsers} از {decision.MaxUsers}).",
        CompanySeatEnforcementService.DenyLockUnavailable =>
            "کنترل ظرفیت کاربران این شرکت هم‌زمان در حال انجام است؛ دوباره تلاش کنید.",
        _ => "افزودن کاربر جدید در این شرکت مجاز نیست.",
    };
}

/// <summary>
/// Endpoint-side resolution of the seat service. When enforcement is enabled but the service is not
/// registered, the request fails closed instead of silently skipping the check.
/// </summary>
public static class CompanySeatEnforcementEndpointHelper
{
    public static IResult? TryResolve(
        HttpContext httpContext, out ICompanySeatEnforcementService? service)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        var services = httpContext.RequestServices;
        service = services?.GetService<ICompanySeatEnforcementService>();
        if (service is not null)
            return null;

        var configured = services?.GetService<IOptions<CompanySeatEnforcementOptions>>()?.Value;
        return configured?.Enabled == true
            ? TypedResults.Problem(
                title: "سرویس کنترل ظرفیت کاربران در دسترس نیست.",
                statusCode: StatusCodes.Status503ServiceUnavailable)
            : null;
    }
}
