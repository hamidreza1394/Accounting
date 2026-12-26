using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed partial class VendorV3SubjectEntitlementTests
{
    [Fact]
    public async Task CompanyPackages_SelectionTakesOneValidPackagePerCompany_AndAnIncompleteSetIsRefused()
    {
        await using var world = await OpenVendorWorldAsync();
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var licenseId = world.License.Id;
        var installationCode = world.Material.License.InstallationId;
        var original = await world.Db.ProvisioningRequests.SingleAsync(ct);

        async Task<Guid> AddAsync(string company, int sequence = 1, DateTimeOffset? signedAtUtc = null) =>
            (await AddPackageRowAsync(world, await SignActivationPackageAsync(world.Keys, licenseId.ToString("D"), sequence,
                company, installationCode, signedAtUtc: signedAtUtc), "PendingDelivery")).Id;

        // Newer packages that are expired, stale or for another company never replace the valid one.
        await AddAsync(world.Material.CompanyReference, signedAtUtc: DateTimeOffset.UtcNow.AddDays(-3));
        await AddAsync(world.Material.CompanyReference, sequence: 9);
        await AddAsync("company-not-entitled");
        Assert.Equal([original.Id], await world.Assembler().SelectCompanyPackagesAsync(licenseId, ct));

        // Add a second licensed company and sign the envelope again with the same license key.
        var envelopeRow = await world.Db.SignedLicenseEnvelopes.SingleAsync(ct);
        var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(envelopeRow.EnvelopeJson, JsonSerializerOptions.Web)!;
        // Edit the canonical text itself: the validator rejects any other serialization of the same payload.
        using var document = JsonDocument.Parse(envelope.PayloadJson);
        var subject = document.RootElement.GetProperty("subjects")[0].GetRawText();
        var company = document.RootElement.GetProperty("companyEntitlements")[0].GetRawText();
        var subjectReference = document.RootElement.GetProperty("subjects")[0].GetProperty("subjectReference").GetString()!;
        // A legal subject is one company, so the second company gets its own subject.
        var secondSubject = subject.Replace(subjectReference, "subject-second", StringComparison.Ordinal);
        var secondCompany = company
            .Replace(subjectReference, "subject-second", StringComparison.Ordinal)
            .Replace(world.Material.CompanyReference, "company-second", StringComparison.Ordinal);
        // Canonical order is ordinal by company reference, and the first one is a random GUID.
        var companies = string.CompareOrdinal(world.Material.CompanyReference, "company-second") < 0
            ? company + "," + secondCompany
            : secondCompany + "," + company;
        var payloadJson = envelope.PayloadJson
            .Replace("\"maxCompanies\":1", "\"maxCompanies\":2", StringComparison.Ordinal)
            .Replace(subject, subject + "," + secondSubject, StringComparison.Ordinal)
            .Replace(company, companies, StringComparison.Ordinal);
        var signature = world.Keys.License.SignData(Encoding.UTF8.GetBytes(payloadJson), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        envelopeRow.EnvelopeJson = JsonSerializer.Serialize(envelope with
        {
            PayloadJson = payloadJson,
            SignatureBase64 = Convert.ToBase64String(signature)
        });
        envelopeRow.PayloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson))).ToLowerInvariant();
        await world.Db.SaveChangesAsync(ct);
        Assert.Empty(await world.Assembler().SelectCompanyPackagesAsync(licenseId, ct));
        var incomplete = await world.Assembler().AssembleAsync(Guid.NewGuid(), licenseId, [original.Id], Corr(), ct);
        Assert.Equal("activation_bundle_companies_incomplete", incomplete.ErrorCode);
        Assert.Null(incomplete.BundleJson);

        var secondPackage = await AddAsync("company-second");
        var selected = await world.Assembler().SelectCompanyPackagesAsync(licenseId, ct);
        Assert.Equal([original.Id, secondPackage], selected.OrderBy(id => id == secondPackage));
        var complete = await world.Assembler().AssembleAsync(Guid.NewGuid(), licenseId, selected.ToArray(), Corr(), ct);
        Assert.True(complete.Succeeded, complete.ErrorCode);
        Assert.Equal(2, complete.Bundle!.ProvisioningPackages.Count);
    }
}
