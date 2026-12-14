using System.Text.Json;
using System.Text.Json.Serialization;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence.Domain;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>Immutable normalized v3 Amendment input stored with the request and replayed at issuance.</summary>
public sealed record VendorV3AmendmentSnapshot(
    string DeploymentModel,
    int MaxCompanies,
    DateTimeOffset? ValidUntilUtc,
    VendorCompanyDraft Draft);

public static class VendorV3AmendmentDraft
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool TryCreate(
        string deploymentModel,
        int maxCompanies,
        DateTimeOffset? validUntilUtc,
        IReadOnlyList<VendorSubjectDraftInput>? subjects,
        IReadOnlyList<VendorCompanyDraftInput>? companies,
        Guid customerId,
        IReadOnlyList<VendorLicenseSubject> knownSubjects,
        IReadOnlyList<string> knownCompanyReferences,
        DateTimeOffset validFromUtc,
        out string? json,
        out string? errorCode)
    {
        json = null;
        if (!VendorV3LicenseDraft.TryNormalize(subjects, companies, customerId, knownSubjects, deploymentModel,
                maxCompanies, validFromUtc, validUntilUtc, null, knownCompanyReferences,
                out var draftJson, out errorCode))
            return false;

        var snapshot = new VendorV3AmendmentSnapshot(deploymentModel, maxCompanies, validUntilUtc,
            JsonSerializer.Deserialize<VendorCompanyDraft>(draftJson, Json)!);
        json = JsonSerializer.Serialize(snapshot, Json);
        return System.Text.Encoding.UTF8.GetByteCount(json) <= VendorV3LicenseDraft.MaxJsonBytes;
    }

    public static bool TryParse(string? json, out VendorV3AmendmentSnapshot? snapshot)
    {
        snapshot = null;
        if (string.IsNullOrWhiteSpace(json) || System.Text.Encoding.UTF8.GetByteCount(json) > VendorV3LicenseDraft.MaxJsonBytes)
            return false;
        try
        {
            snapshot = JsonSerializer.Deserialize<VendorV3AmendmentSnapshot>(json, Json);
            return snapshot is not null && snapshot.Draft?.Companies is not null && snapshot.Draft.Subjects is not null &&
                snapshot.Draft.Scopes is null && // scopes in amendments must be opened deliberately by a later PR

                LicenseDeploymentModels.IsValid(snapshot.DeploymentModel) && snapshot.MaxCompanies >= 1;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
