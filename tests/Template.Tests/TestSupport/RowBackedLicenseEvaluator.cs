using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Microsoft.EntityFrameworkCore;

namespace Template.Tests.TestSupport;

/// <summary>
/// Test-only stand-in for the signature-verifying <see cref="ICustomerLicenseRuntimeEvaluator"/>. It models the
/// outcome of a successful validation by returning the payload of the current installed row (the SQL harnesses seed
/// rows with placeholder signatures). Production code must never do this: the production evaluator re-validates
/// signature, trust, binding and revocation, and Provisioning no longer reads rows on its own.
/// </summary>
internal sealed class RowBackedLicenseEvaluator : ICustomerLicenseRuntimeEvaluator
{
    private readonly Data.DatabaseContext _database;

    public RowBackedLicenseEvaluator(Data.DatabaseContext database) => _database = database;

    public async Task<CustomerLicenseRuntimeResult> EvaluateCurrentAsync(
        string localInstallationId,
        CancellationToken cancellationToken = default)
    {
        var row = await _database.InstalledLicenses.AsNoTracking()
            .Where(item => item.InstallationId == localInstallationId &&
                item.State == Domain.InstalledLicense.StateCurrent)
            .OrderByDescending(item => item.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
            return CustomerLicenseRuntimeResult.Rejected("license_missing");

        return CanonicalJson.TryParsePayload(row.PayloadJson, out var payload, out _) && payload is not null
            ? CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, payload)
            : CustomerLicenseRuntimeResult.Rejected("payload_unparseable", row.LicenseId, row.Sequence);
    }
}
