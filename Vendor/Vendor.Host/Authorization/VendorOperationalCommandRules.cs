using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence.Domain;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>Request payload to issue a new signed Vendor operational command (Phase 1).</summary>
public sealed record CreateVendorOperationalCommandRequest(
    Guid CustomerId,
    Guid InstallationId,
    string? Action,
    string? ReasonCode,
    string? ReasonNote = null,
    string? ReferenceDocument = null,
    int? LifetimeHours = null,
    string? CompanyReference = null,
    Guid? LicenseId = null,
    bool SupersedeOpenCommands = false);

/// <summary>Request payload to mark an issued command as delivered to the customer channel.</summary>
public sealed record MarkOperationalCommandDeliveredRequest(
    string? RowVersion,
    string? Note = null);

/// <summary>Request payload to supersede/retire an open unapplied command on the Vendor side.</summary>
public sealed record SupersedeOperationalCommandRequest(
    string? RowVersion,
    string? Note = null);

/// <summary>
/// Pure domain rules and state-machine guards for Phase 1 Vendor operational commands (D-131 / D-134).
/// Never allows transitioning to customer-side outcomes (<c>Applied</c>, <c>Acknowledged</c>, <c>Rejected</c>)
/// without a Phase 2 verified customer acknowledgement.
/// </summary>
public static class VendorOperationalCommandRules
{
    public const int DefaultLifetimeHours = 24;
    public const int MinLifetimeHours = 1;
    public const int MaxLifetimeHours = VendorOperationalCommandValidator.MaxCommandLifetimeHours; // 72h
    public const int MaxTransitionNoteChars = 500;

    private static readonly Regex ReasonCodePattern = new(
        "^[A-Za-z0-9._-]{1,64}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SafeFileSegmentPattern = new(
        "[^A-Za-z0-9._-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> TargetEligibleStatuses =
        new(StringComparer.Ordinal) { "Active", "Suspended" };

    /// <summary>Recommended structured reason codes surfaced in the UI; custom valid codes are also accepted.</summary>
    public static readonly IReadOnlyList<string> StandardReasonCodes =
    [
        "non_payment",
        "contract_breach",
        "security_incident",
        "customer_request",
        "manual_maintenance",
        "payment_settled",
        "compliance_cleared",
        "incident_resolved"
    ];

    public static bool IsTargetStatusEligible(string? status) =>
        !string.IsNullOrWhiteSpace(status) && TargetEligibleStatuses.Contains(status);

    public static bool IsValidAction(string? action) =>
        string.Equals(action, VendorOperationalCommandValidator.ActionLock, StringComparison.Ordinal) ||
        string.Equals(action, VendorOperationalCommandValidator.ActionUnlock, StringComparison.Ordinal);

    public static string? CleanOptionalText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        return value.Trim();
    }

    public static string? ValidateCreate(
        CreateVendorOperationalCommandRequest request,
        out NormalizedOperationalCommandInput? normalized)
    {
        ArgumentNullException.ThrowIfNull(request);
        normalized = null;

        if (request.CustomerId == Guid.Empty || request.InstallationId == Guid.Empty)
            return "invalid_command_target";

        var action = request.Action?.Trim();
        if (!IsValidAction(action))
            return "invalid_command_action";

        var reasonCode = request.ReasonCode?.Trim();
        if (string.IsNullOrWhiteSpace(reasonCode) || !ReasonCodePattern.IsMatch(reasonCode))
            return "invalid_command_reason_code";

        var reasonNote = CleanOptionalText(request.ReasonNote);
        if (reasonNote is not null &&
            (reasonNote.Length > VendorOperationalCommandValidator.MaxReasonNoteChars || reasonNote.Any(char.IsControl)))
            return "invalid_command_reason_note";

        var referenceDocument = CleanOptionalText(request.ReferenceDocument);
        if (referenceDocument is not null &&
            (referenceDocument.Length > VendorOperationalCommandValidator.MaxReferenceDocumentChars || referenceDocument.Any(char.IsControl)))
            return "invalid_command_reference_document";

        var lifetimeHours = request.LifetimeHours ?? DefaultLifetimeHours;
        if (lifetimeHours < MinLifetimeHours || lifetimeHours > MaxLifetimeHours)
            return "invalid_command_lifetime";

        var companyReference = CleanOptionalText(request.CompanyReference);
        if (companyReference is not null && !StructuralValidation.IsValidCompanyReference(companyReference))
            return "invalid_command_company_reference";

        if (request.LicenseId.HasValue && request.LicenseId.Value == Guid.Empty)
            return "invalid_command_license_id";

        normalized = new NormalizedOperationalCommandInput(
            request.CustomerId,
            request.InstallationId,
            action!,
            reasonCode,
            reasonNote,
            referenceDocument,
            lifetimeHours,
            companyReference,
            request.LicenseId,
            request.SupersedeOpenCommands);
        return null;
    }

    public static string? ValidateTransitionNote(string? note, out string? cleaned)
    {
        cleaned = CleanOptionalText(note);
        if (cleaned is not null && (cleaned.Length > MaxTransitionNoteChars || cleaned.Any(char.IsControl)))
            return "invalid_command_note";
        return null;
    }

    /// <summary>
    /// Computes the truthful effective status at <paramref name="nowUtc"/> without mutating the database.
    /// Open commands (<c>Issued</c> or <c>Delivered</c>) whose <c>ExpiresAtUtc</c> has elapsed are always
    /// reported as <c>Expired</c>.
    /// </summary>
    public static string ComputeEffectiveStatus(
        string persistedStatus,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset nowUtc)
    {
        if (IsOpenPersistedStatus(persistedStatus) && expiresAtUtc <= nowUtc)
            return VendorOperationalCommandStatuses.Expired;

        return persistedStatus;
    }

    public static bool IsOpenPersistedStatus(string? status) =>
        string.Equals(status, VendorOperationalCommandStatuses.Issued, StringComparison.Ordinal) ||
        string.Equals(status, VendorOperationalCommandStatuses.Delivered, StringComparison.Ordinal);

    public static bool CanExport(string effectiveStatus) =>
        string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Issued, StringComparison.Ordinal) ||
        string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Delivered, StringComparison.Ordinal);

    public static bool CanMarkDelivered(string effectiveStatus) =>
        string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Issued, StringComparison.Ordinal);

    public static bool CanSupersede(string effectiveStatus) =>
        string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Issued, StringComparison.Ordinal) ||
        string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Delivered, StringComparison.Ordinal);

    public static bool CanImportAcknowledgement(string persistedStatus) =>
        string.Equals(persistedStatus, VendorOperationalCommandStatuses.Issued, StringComparison.Ordinal) ||
        string.Equals(persistedStatus, VendorOperationalCommandStatuses.Delivered, StringComparison.Ordinal) ||
        string.Equals(persistedStatus, VendorOperationalCommandStatuses.Failed, StringComparison.Ordinal) ||
        string.Equals(persistedStatus, VendorOperationalCommandStatuses.Expired, StringComparison.Ordinal);

    /// <summary>
    /// Determines whether two command scopes on the same installation overlap.
    /// <c>null</c> means installation-wide and overlaps with every scope (installation-wide or any company);
    /// two non-null scopes overlap only when they identify the exact same company (ordinal match).
    /// </summary>
    public static bool ScopesOverlap(string? firstCompanyReference, string? secondCompanyReference) =>
        firstCompanyReference is null ||
        secondCompanyReference is null ||
        string.Equals(firstCompanyReference, secondCompanyReference, StringComparison.Ordinal);

    /// <summary>
    /// Classifies an open-command overlap conflict: returns <c>operational_command_open_duplicate</c>
    /// only when an overlapping command shares both the same scope and action; otherwise returns
    /// <c>operational_command_open_conflict</c> (including installation-wide vs company-specific overlap).
    /// </summary>
    public static string ClassifyOverlapError(
        IEnumerable<(string? CompanyReference, string Action)> overlappingOpenCommands,
        string? requestedCompanyReference,
        string requestedAction)
    {
        var hasExactDuplicate = overlappingOpenCommands.Any(item =>
            string.Equals(item.CompanyReference, requestedCompanyReference, StringComparison.Ordinal) &&
            string.Equals(item.Action, requestedAction, StringComparison.Ordinal));
        return hasExactDuplicate ? "operational_command_open_duplicate" : "operational_command_open_conflict";
    }

    /// <summary>Phase 1 strictly rejects any manual transition to Customer-side application outcomes.</summary>
    public static bool IsForbiddenPhase1ManualStatus(string? targetStatus) =>
        string.Equals(targetStatus, VendorMessageDeliveryState.Applied.ToString(), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(targetStatus, VendorMessageDeliveryState.Acknowledged.ToString(), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(targetStatus, VendorMessageDeliveryState.Imported.ToString(), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(targetStatus, VendorMessageDeliveryState.Validated.ToString(), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(targetStatus, VendorMessageDeliveryState.Rejected.ToString(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Generates a 256-bit cryptographically random URL-safe nonce (43 ASCII chars).</summary>
    public static string GenerateNonce()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    /// <summary>Builds a deterministic, ASCII-safe download filename for an offline signed command file.</summary>
    public static string BuildDownloadFileName(string installationCode, int sequence, string commandId)
    {
        var safeInstall = SafeFileSegmentPattern.Replace(installationCode ?? "installation", "-").Trim('-');
        if (string.IsNullOrEmpty(safeInstall)) safeInstall = "installation";
        if (safeInstall.Length > 40) safeInstall = safeInstall[..40];

        var shortId = !string.IsNullOrWhiteSpace(commandId) && commandId.Length >= 8
            ? commandId[..8]
            : "command";
        shortId = SafeFileSegmentPattern.Replace(shortId, "");
        if (string.IsNullOrEmpty(shortId)) shortId = "command";

        return $"faranou-command-{safeInstall}-seq{sequence}-{shortId}.json";
    }
}

public sealed record NormalizedOperationalCommandInput(
    Guid CustomerId,
    Guid InstallationId,
    string Action,
    string ReasonCode,
    string? ReasonNote,
    string? ReferenceDocument,
    int LifetimeHours,
    string? CompanyReference,
    Guid? LicenseId,
    bool SupersedeOpenCommands);
