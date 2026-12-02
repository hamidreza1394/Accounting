using Faranou.Modules.Trade.Domain.Proformas;

namespace Faranou.Modules.Trade.Domain.PortOperations;

/// <summary>
/// Pure, schema-free domain rule for a manual port-operations tariff adjustment factor (§16.2).
/// Scoped strictly to <c>(TenantId, CompanyId)</c>; immutable across transitions so that edits,
/// publication, validity termination, or revocation never mutate earlier calculation snapshots.
/// </summary>
public sealed record PortTariffAdjustmentRule
{
    public const decimal DefaultFactor = 1.00m;
    public const decimal MaxFactor = 10.00m;
    public const int MaxFactorDecimals = 4;
    public const int MaxCodeLength = 64;
    public const int MaxTextLength = 500;

    private PortTariffAdjustmentRule(
        Guid id,
        Guid tenantId,
        Guid companyId,
        int version,
        Guid? previousVersionId,
        PortTariffAdjustmentLevel level,
        PortTariffSourceKind targetTariffSourceKind,
        Guid tariffScheduleId,
        string portCode,
        string serviceCode,
        string? commodityGroupCode,
        Guid? operationLineId,
        decimal factor,
        DateOnly validFrom,
        DateOnly? validTo,
        string? reason,
        string? authorityReference,
        Guid? supportingDocumentId,
        PortTariffAdjustmentStatus status,
        Guid createdByUserId,
        DateTime createdAtUtc,
        Guid? approvedByUserId,
        DateTime? publishedAtUtc,
        DateTime? revokedAtUtc)
    {
        Id = id;
        TenantId = tenantId;
        CompanyId = companyId;
        Version = version;
        PreviousVersionId = previousVersionId;
        Level = level;
        TargetTariffSourceKind = targetTariffSourceKind;
        TariffScheduleId = tariffScheduleId;
        PortCode = portCode;
        ServiceCode = serviceCode;
        CommodityGroupCode = commodityGroupCode;
        OperationLineId = operationLineId;
        Factor = factor;
        ValidFrom = validFrom;
        ValidTo = validTo;
        Reason = reason;
        AuthorityReference = authorityReference;
        SupportingDocumentId = supportingDocumentId;
        Status = status;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = createdAtUtc;
        ApprovedByUserId = approvedByUserId;
        PublishedAtUtc = publishedAtUtc;
        RevokedAtUtc = revokedAtUtc;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid CompanyId { get; }
    public int Version { get; }
    public Guid? PreviousVersionId { get; }
    public PortTariffAdjustmentLevel Level { get; }
    public PortTariffSourceKind TargetTariffSourceKind { get; }
    public Guid TariffScheduleId { get; }
    public string PortCode { get; }
    public string ServiceCode { get; }
    public string? CommodityGroupCode { get; }
    public Guid? OperationLineId { get; }
    public decimal Factor { get; }
    public DateOnly ValidFrom { get; }
    public DateOnly? ValidTo { get; }
    public string? Reason { get; }
    public string? AuthorityReference { get; }
    public Guid? SupportingDocumentId { get; }
    public PortTariffAdjustmentStatus Status { get; }
    public Guid CreatedByUserId { get; }
    public DateTime CreatedAtUtc { get; }
    public Guid? ApprovedByUserId { get; }
    public DateTime? PublishedAtUtc { get; }
    public DateTime? RevokedAtUtc { get; }

    public static bool TryCreateDraft(
        Guid tenantId,
        Guid companyId,
        PortTariffAdjustmentLevel level,
        PortTariffSourceKind targetTariffSourceKind,
        Guid tariffScheduleId,
        string? portCode,
        string? serviceCode,
        string? commodityGroupCode,
        Guid? operationLineId,
        decimal factor,
        DateOnly validFrom,
        DateOnly? validTo,
        string? reason,
        string? authorityReference,
        Guid? supportingDocumentId,
        Guid createdByUserId,
        DateTime createdAtUtc,
        out PortTariffAdjustmentRule? draft,
        out PortTariffAdjustmentIssue issue,
        int version = 1,
        Guid? previousVersionId = null)
    {
        draft = null;
        issue = ValidateCommon(
            tenantId,
            companyId,
            level,
            targetTariffSourceKind,
            tariffScheduleId,
            portCode,
            serviceCode,
            commodityGroupCode,
            operationLineId,
            factor,
            validFrom,
            validTo,
            createdByUserId,
            out var normalizedPort,
            out var normalizedService,
            out var normalizedGroup);
        if (issue != PortTariffAdjustmentIssue.None)
        {
            return false;
        }

        var normalizedReason = NormalizeOptionalText(reason);
        var normalizedAuthority = NormalizeOptionalText(authorityReference);
        if (reason is not null && normalizedReason is null && !string.IsNullOrWhiteSpace(reason))
        {
            issue = PortTariffAdjustmentIssue.ReasonRequired;
            return false;
        }

        if (authorityReference is not null && normalizedAuthority is null && !string.IsNullOrWhiteSpace(authorityReference))
        {
            issue = PortTariffAdjustmentIssue.AuthorityReferenceRequired;
            return false;
        }

        draft = new PortTariffAdjustmentRule(
            Guid.NewGuid(),
            tenantId,
            companyId,
            version < 1 ? 1 : version,
            previousVersionId,
            level,
            targetTariffSourceKind,
            tariffScheduleId,
            normalizedPort!,
            normalizedService!,
            normalizedGroup,
            operationLineId,
            factor,
            validFrom,
            validTo,
            normalizedReason,
            normalizedAuthority,
            supportingDocumentId == Guid.Empty ? null : supportingDocumentId,
            PortTariffAdjustmentStatus.Draft,
            createdByUserId,
            DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc),
            approvedByUserId: null,
            publishedAtUtc: null,
            revokedAtUtc: null);
        return true;
    }

    public bool TryUpdateDraft(
        decimal factor,
        DateOnly validFrom,
        DateOnly? validTo,
        string? reason,
        string? authorityReference,
        Guid? supportingDocumentId,
        out PortTariffAdjustmentRule? updated,
        out PortTariffAdjustmentIssue issue)
    {
        updated = null;
        if (Status != PortTariffAdjustmentStatus.Draft)
        {
            issue = PortTariffAdjustmentIssue.RuleNotEditableInCurrentState;
            return false;
        }

        issue = ValidateFactorAndDates(factor, validFrom, validTo);
        if (issue != PortTariffAdjustmentIssue.None)
        {
            return false;
        }

        var normalizedReason = NormalizeOptionalText(reason);
        var normalizedAuthority = NormalizeOptionalText(authorityReference);
        if (reason is not null && normalizedReason is null && !string.IsNullOrWhiteSpace(reason))
        {
            issue = PortTariffAdjustmentIssue.ReasonRequired;
            return false;
        }

        if (authorityReference is not null && normalizedAuthority is null && !string.IsNullOrWhiteSpace(authorityReference))
        {
            issue = PortTariffAdjustmentIssue.AuthorityReferenceRequired;
            return false;
        }

        updated = new PortTariffAdjustmentRule(
            Id,
            TenantId,
            CompanyId,
            Version,
            PreviousVersionId,
            Level,
            TargetTariffSourceKind,
            TariffScheduleId,
            PortCode,
            ServiceCode,
            CommodityGroupCode,
            OperationLineId,
            factor,
            validFrom,
            validTo,
            normalizedReason,
            normalizedAuthority,
            supportingDocumentId == Guid.Empty ? null : supportingDocumentId,
            PortTariffAdjustmentStatus.Draft,
            CreatedByUserId,
            CreatedAtUtc,
            approvedByUserId: null,
            publishedAtUtc: null,
            revokedAtUtc: null);
        return true;
    }

    /// <summary>
    /// Publishes/activates this draft rule after verifying Maker/Checker separation, mandatory reason &amp;
    /// contractual/legal authority reference, supporting document on official tariffs, and non-overlapping
    /// validity windows within the same <c>(TenantId, CompanyId, Level, Scope)</c>.
    /// </summary>
    public bool TryPublish(
        Guid approvedByUserId,
        DateTime publishedAtUtc,
        IReadOnlyCollection<PortTariffAdjustmentRule> existingCompanyRules,
        out PortTariffAdjustmentRule? published,
        out PortTariffAdjustmentIssue issue)
    {
        ArgumentNullException.ThrowIfNull(existingCompanyRules);
        published = null;

        if (Status != PortTariffAdjustmentStatus.Draft)
        {
            issue = PortTariffAdjustmentIssue.RuleNotPublishableInCurrentState;
            return false;
        }

        if (!TradeSecondApproval.TryCreate(CreatedByUserId, approvedByUserId, out _, out var approvalIssue))
        {
            issue = approvalIssue switch
            {
                TradeSecondApprovalIssue.ApproverMissing => PortTariffAdjustmentIssue.ApproverMissing,
                TradeSecondApprovalIssue.ApproverIsRequester => PortTariffAdjustmentIssue.ApproverIsCreator,
                _ => PortTariffAdjustmentIssue.CreatorMissing,
            };
            return false;
        }

        if (string.IsNullOrWhiteSpace(Reason))
        {
            issue = PortTariffAdjustmentIssue.ReasonRequired;
            return false;
        }

        if (string.IsNullOrWhiteSpace(AuthorityReference))
        {
            issue = PortTariffAdjustmentIssue.AuthorityReferenceRequired;
            return false;
        }

        if (TargetTariffSourceKind == PortTariffSourceKind.OfficialTariff && SupportingDocumentId is null)
        {
            issue = PortTariffAdjustmentIssue.SupportingDocumentRequiredForOfficialTariff;
            return false;
        }

        foreach (var other in existingCompanyRules)
        {
            if (other.TenantId != TenantId || other.CompanyId != CompanyId)
            {
                issue = PortTariffAdjustmentIssue.CrossCompanyOrTenantMismatch;
                return false;
            }

            if (other.Id == Id || other.Status != PortTariffAdjustmentStatus.Published)
            {
                continue;
            }

            if (HasSameScopeAndLevel(other) && WindowsOverlap(ValidFrom, ValidTo, other.ValidFrom, other.ValidTo))
            {
                issue = PortTariffAdjustmentIssue.OverlappingActiveAdjustment;
                return false;
            }
        }

        issue = PortTariffAdjustmentIssue.None;
        published = new PortTariffAdjustmentRule(
            Id,
            TenantId,
            CompanyId,
            Version,
            PreviousVersionId,
            Level,
            TargetTariffSourceKind,
            TariffScheduleId,
            PortCode,
            ServiceCode,
            CommodityGroupCode,
            OperationLineId,
            Factor,
            ValidFrom,
            ValidTo,
            Reason,
            AuthorityReference,
            SupportingDocumentId,
            PortTariffAdjustmentStatus.Published,
            CreatedByUserId,
            CreatedAtUtc,
            approvedByUserId,
            DateTime.SpecifyKind(publishedAtUtc, DateTimeKind.Utc),
            revokedAtUtc: null);
        return true;
    }

    public PortTariffAdjustmentRule Revoke(DateTime revokedAtUtc) =>
        new(
            Id,
            TenantId,
            CompanyId,
            Version,
            PreviousVersionId,
            Level,
            TargetTariffSourceKind,
            TariffScheduleId,
            PortCode,
            ServiceCode,
            CommodityGroupCode,
            OperationLineId,
            Factor,
            ValidFrom,
            ValidTo,
            Reason,
            AuthorityReference,
            SupportingDocumentId,
            PortTariffAdjustmentStatus.Revoked,
            CreatedByUserId,
            CreatedAtUtc,
            ApprovedByUserId,
            PublishedAtUtc,
            DateTime.SpecifyKind(revokedAtUtc, DateTimeKind.Utc));

    public bool IsActiveOn(DateOnly operationDate) =>
        Status == PortTariffAdjustmentStatus.Published &&
        operationDate >= ValidFrom &&
        (ValidTo is null || operationDate <= ValidTo.Value);

    internal bool HasSameScopeAndLevel(PortTariffAdjustmentRule other) =>
        Level == other.Level &&
        TargetTariffSourceKind == other.TargetTariffSourceKind &&
        TariffScheduleId == other.TariffScheduleId &&
        string.Equals(PortCode, other.PortCode, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(ServiceCode, other.ServiceCode, StringComparison.OrdinalIgnoreCase) &&
        (Level != PortTariffAdjustmentLevel.ServiceCommodityGroup ||
         string.Equals(CommodityGroupCode, other.CommodityGroupCode, StringComparison.OrdinalIgnoreCase)) &&
        (Level != PortTariffAdjustmentLevel.OperationLine ||
         OperationLineId == other.OperationLineId);

    internal static bool WindowsOverlap(DateOnly startA, DateOnly? endA, DateOnly startB, DateOnly? endB)
    {
        var effectiveEndA = endA ?? DateOnly.MaxValue;
        var effectiveEndB = endB ?? DateOnly.MaxValue;
        return startA <= effectiveEndB && startB <= effectiveEndA;
    }

    private static PortTariffAdjustmentIssue ValidateCommon(
        Guid tenantId,
        Guid companyId,
        PortTariffAdjustmentLevel level,
        PortTariffSourceKind sourceKind,
        Guid tariffScheduleId,
        string? portCode,
        string? serviceCode,
        string? commodityGroupCode,
        Guid? operationLineId,
        decimal factor,
        DateOnly validFrom,
        DateOnly? validTo,
        Guid createdByUserId,
        out string? normalizedPort,
        out string? normalizedService,
        out string? normalizedGroup)
    {
        normalizedPort = NormalizeCode(portCode);
        normalizedService = NormalizeCode(serviceCode);
        normalizedGroup = NormalizeCode(commodityGroupCode);

        if (tenantId == Guid.Empty)
            return PortTariffAdjustmentIssue.TenantMissing;
        if (companyId == Guid.Empty)
            return PortTariffAdjustmentIssue.CompanyMissing;
        if (createdByUserId == Guid.Empty)
            return PortTariffAdjustmentIssue.CreatorMissing;
        if (!Enum.IsDefined(level))
            return PortTariffAdjustmentIssue.LevelInvalid;
        if (!Enum.IsDefined(sourceKind))
            return PortTariffAdjustmentIssue.SourceKindInvalid;
        if (tariffScheduleId == Guid.Empty)
            return PortTariffAdjustmentIssue.TariffScheduleMissing;
        if (normalizedPort is null)
            return PortTariffAdjustmentIssue.PortCodeInvalid;
        if (normalizedService is null)
            return PortTariffAdjustmentIssue.ServiceCodeInvalid;

        switch (level)
        {
            case PortTariffAdjustmentLevel.TariffSchedule:
                if (normalizedGroup is not null)
                    return PortTariffAdjustmentIssue.CommodityGroupForbiddenForLevel;
                if (operationLineId is not null)
                    return PortTariffAdjustmentIssue.OperationLineForbiddenForLevel;
                break;

            case PortTariffAdjustmentLevel.ServiceCommodityGroup:
                if (normalizedGroup is null)
                    return PortTariffAdjustmentIssue.CommodityGroupRequiredForLevel;
                if (operationLineId is not null)
                    return PortTariffAdjustmentIssue.OperationLineForbiddenForLevel;
                break;

            case PortTariffAdjustmentLevel.OperationLine:
                if (operationLineId is null || operationLineId == Guid.Empty)
                    return PortTariffAdjustmentIssue.OperationLineRequiredForLevel;
                break;
        }

        return ValidateFactorAndDates(factor, validFrom, validTo);
    }

    private static PortTariffAdjustmentIssue ValidateFactorAndDates(
        decimal factor,
        DateOnly validFrom,
        DateOnly? validTo)
    {
        if (factor <= 0m)
            return PortTariffAdjustmentIssue.FactorZeroOrNegative;
        if (factor > MaxFactor)
            return PortTariffAdjustmentIssue.FactorOutOfRange;
        if (GetScale(factor) > MaxFactorDecimals)
            return PortTariffAdjustmentIssue.FactorPrecisionExceeded;
        if (validTo is not null && validTo.Value < validFrom)
            return PortTariffAdjustmentIssue.ValidityRangeInvalid;
        return PortTariffAdjustmentIssue.None;
    }

    private static int GetScale(decimal value) => (decimal.GetBits(value)[3] >> 16) & 0xFF;

    private static string? NormalizeCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim().ToUpperInvariant();
        return trimmed.Length <= MaxCodeLength && !trimmed.Any(char.IsControl) ? trimmed : null;
    }

    private static string? NormalizeOptionalText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        return trimmed.Length <= MaxTextLength && !trimmed.Any(char.IsControl) ? trimmed : null;
    }
}
