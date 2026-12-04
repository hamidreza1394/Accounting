using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Infrastructure.VendorCommands;

/// <summary>Active company-level operational lock derived from applied signed Vendor commands.</summary>
public sealed record ActiveCompanyOperationalLock(
    Guid? CompanyId,
    string CompanyReference,
    Guid CommandId,
    int Sequence,
    string ReasonCode,
    DateTime AppliedAtUtc);

/// <summary>
/// Server-authoritative operational control state of the installation and optional active company.
/// Derived strictly from cryptographically verified, <c>Applied</c> Vendor operational commands
/// in <see cref="VendorOperationalCommandInbox"/> — never from hardware changes (D-099) and never
/// from unapplied <c>Validated</c> rows (D-134).
/// </summary>
public sealed record CustomerOperationalControlSnapshot(
    string? InstallationId,
    bool InstallationLocked,
    bool CompanyLocked,
    string? LockScope,
    Guid? ActiveLockCommandId,
    int? ActiveLockSequence,
    string? ActiveLockReasonCode,
    DateTime? LockedAtUtc,
    IReadOnlyList<ActiveCompanyOperationalLock> ActiveCompanyLocks)
{
    public bool IsLocked => InstallationLocked || CompanyLocked;
}

public interface ICustomerOperationalControlStateService
{
    Task<CustomerOperationalControlSnapshot> ResolveAsync(
        Guid? companyId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Evaluates the effective operational lock state of an installation and its companies from
/// durable <c>Applied</c> command records. Higher-sequence installation-wide commands override
/// older company-scoped commands; higher-sequence company-scoped commands override older states
/// for that company only.
/// </summary>
public sealed class CustomerOperationalControlStateService(
    Data.DatabaseContext database,
    IOptions<CustomerProvisioningSettings> provisioningSettings) : ICustomerOperationalControlStateService
{
    public async Task<CustomerOperationalControlSnapshot> ResolveAsync(
        Guid? companyId = null,
        CancellationToken cancellationToken = default)
    {
        var installationId = provisioningSettings.Value.InstallationId;
        if (string.IsNullOrWhiteSpace(installationId) ||
            !string.Equals(installationId, installationId.Trim(), StringComparison.Ordinal))
        {
            return new CustomerOperationalControlSnapshot(
                InstallationId: null,
                InstallationLocked: false,
                CompanyLocked: false,
                LockScope: null,
                ActiveLockCommandId: null,
                ActiveLockSequence: null,
                ActiveLockReasonCode: null,
                LockedAtUtc: null,
                ActiveCompanyLocks: Array.Empty<ActiveCompanyOperationalLock>());
        }

        // Only Applied rows govern runtime operational control (D-134). Filter ordinally in memory
        // so case-insensitive SQL Server collations can never merge distinct installation IDs.
        var appliedRows = await database.VendorOperationalCommandInbox.AsNoTracking()
            .Where(item =>
                item.InstallationId == installationId &&
                item.State == VendorOperationalCommandInbox.StateApplied)
            .OrderByDescending(item => item.Sequence)
            .Select(item => new
            {
                item.InstallationId,
                item.CommandId,
                item.Sequence,
                item.Action,
                item.ReasonCode,
                item.CompanyId,
                item.CompanyReference,
                item.AppliedAtUtc
            })
            .ToListAsync(cancellationToken);

        var installationRows = appliedRows
            .Where(item => string.Equals(item.InstallationId, installationId, StringComparison.Ordinal))
            .ToList();

        var latestInstallationWide = installationRows
            .FirstOrDefault(item => item.CompanyReference is null);

        var installationLocked = latestInstallationWide is not null &&
            string.Equals(latestInstallationWide.Action, VendorOperationalCommandValidator.ActionLock, StringComparison.Ordinal);

        // Compute active per-company locks: for each company that has an applied command with a
        // sequence higher than any installation-wide command, its latest applied command decides.
        var installWideSeq = latestInstallationWide?.Sequence ?? 0;
        var activeCompanyLocks = new List<ActiveCompanyOperationalLock>();
        foreach (var group in installationRows
                     .Where(item => item.CompanyReference is not null)
                     .GroupBy(item => item.CompanyReference!, StringComparer.Ordinal))
        {
            var latestForCompany = group.First(); // already ordered descending by Sequence
            if (latestForCompany.Sequence < installWideSeq)
            {
                continue;
            }

            if (string.Equals(latestForCompany.Action, VendorOperationalCommandValidator.ActionLock, StringComparison.Ordinal))
            {
                activeCompanyLocks.Add(new ActiveCompanyOperationalLock(
                    latestForCompany.CompanyId,
                    latestForCompany.CompanyReference!,
                    latestForCompany.CommandId,
                    latestForCompany.Sequence,
                    latestForCompany.ReasonCode,
                    latestForCompany.AppliedAtUtc ?? DateTime.UtcNow));
            }
        }

        ActiveCompanyOperationalLock? matchedCompanyLock = null;
        var targetCompanyExplicitlyUnlockedAfterInstallation = false;
        if (companyId.HasValue && companyId.Value != Guid.Empty)
        {
            // If an explicit company-scoped command has a HIGHER sequence than the latest
            // installation-wide command, that company's own latest command decides for this company
            // (e.g., Installation Lock seq 10 followed by Company A Unlock seq 11 reopens Company A
            // while keeping Company B locked under seq 10).
            var latestForTargetCompany = installationRows
                .FirstOrDefault(item => item.CompanyId == companyId.Value);

            if (latestForTargetCompany is not null && latestForTargetCompany.Sequence > installWideSeq)
            {
                if (string.Equals(latestForTargetCompany.Action, VendorOperationalCommandValidator.ActionLock, StringComparison.Ordinal))
                {
                    matchedCompanyLock = activeCompanyLocks.FirstOrDefault(x => x.CompanyId == companyId.Value);
                }
                else if (string.Equals(latestForTargetCompany.Action, VendorOperationalCommandValidator.ActionUnlock, StringComparison.Ordinal))
                {
                    targetCompanyExplicitlyUnlockedAfterInstallation = true;
                }
            }
        }

        if (installationLocked && !targetCompanyExplicitlyUnlockedAfterInstallation)
        {
            return new CustomerOperationalControlSnapshot(
                InstallationId: installationId,
                InstallationLocked: true,
                CompanyLocked: matchedCompanyLock is not null,
                LockScope: "installation",
                ActiveLockCommandId: latestInstallationWide!.CommandId,
                ActiveLockSequence: latestInstallationWide.Sequence,
                ActiveLockReasonCode: latestInstallationWide.ReasonCode,
                LockedAtUtc: latestInstallationWide.AppliedAtUtc,
                ActiveCompanyLocks: activeCompanyLocks);
        }

        if (matchedCompanyLock is not null)
        {
            return new CustomerOperationalControlSnapshot(
                InstallationId: installationId,
                InstallationLocked: false,
                CompanyLocked: true,
                LockScope: "company",
                ActiveLockCommandId: matchedCompanyLock.CommandId,
                ActiveLockSequence: matchedCompanyLock.Sequence,
                ActiveLockReasonCode: matchedCompanyLock.ReasonCode,
                LockedAtUtc: matchedCompanyLock.AppliedAtUtc,
                ActiveCompanyLocks: activeCompanyLocks);
        }

        return new CustomerOperationalControlSnapshot(
            InstallationId: installationId,
            InstallationLocked: false,
            CompanyLocked: false,
            LockScope: null,
            ActiveLockCommandId: null,
            ActiveLockSequence: null,
            ActiveLockReasonCode: null,
            LockedAtUtc: null,
            ActiveCompanyLocks: activeCompanyLocks);
    }
}
