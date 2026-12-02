namespace Faranou.Modules.Trade.Domain.PortOperations;

/// <summary>
/// Scope level of a manual tariff adjustment factor (§16.2 of <c>PORT_OPERATIONS_LOGISTICS_DESIGN.md</c>).
/// More specific levels replace broader levels and are never multiplied together.
/// </summary>
public enum PortTariffAdjustmentLevel
{
    /// <summary>General factor for a tariff schedule and its validity scope.</summary>
    TariffSchedule = 1,

    /// <summary>Factor scoped to a port, service, and tariff commodity group.</summary>
    ServiceCommodityGroup = 2,

    /// <summary>Exceptional factor scoped to a single operation/calculation line.</summary>
    OperationLine = 3,
}

/// <summary>
/// Distinguishes an official published regulatory tariff from a company-specific contractual tariff (§16, §16.2).
/// Manual adjustments never rewrite or masquerade as the official tariff rate.
/// </summary>
public enum PortTariffSourceKind
{
    OfficialTariff = 1,
    ContractualTariff = 2,
}

/// <summary>Lifecycle state of a manual tariff adjustment definition (§16.2).</summary>
public enum PortTariffAdjustmentStatus
{
    Draft = 1,
    Published = 2,
    Revoked = 3,
}

/// <summary>
/// Regulatory rule certainty for a tariff schedule line (§16.1).
/// Manual adjustment factors never activate or substitute an unconfirmed regulatory increase.
/// </summary>
public enum PortRegulatoryRuleState
{
    Confirmed = 0,
    UnconfirmedTwoHundredPercentIncrease = 1,
}

/// <summary>Finality status recorded on an immutable calculation snapshot (§16.1, §16.2).</summary>
public enum PortTariffCalculationStatus
{
    Completed = 1,
    IncompleteUnconfirmedRegulatoryIncrease = 2,
}

/// <summary>
/// Machine-readable validation, publication, selection, or calculation refusal code.
/// Never echoes raw caller values.
/// </summary>
public enum PortTariffAdjustmentIssue
{
    None = 0,
    TenantMissing,
    CompanyMissing,
    CreatorMissing,
    ApproverMissing,
    ApproverIsCreator,
    LevelInvalid,
    SourceKindInvalid,
    TariffScheduleMissing,
    TariffScheduleVersionInvalid,
    PortCodeInvalid,
    ServiceCodeInvalid,
    CommodityGroupRequiredForLevel,
    CommodityGroupForbiddenForLevel,
    OperationLineRequiredForLevel,
    OperationLineForbiddenForLevel,
    FactorZeroOrNegative,
    FactorOutOfRange,
    FactorPrecisionExceeded,
    ValidityRangeInvalid,
    ReasonRequired,
    AuthorityReferenceRequired,
    SupportingDocumentRequiredForOfficialTariff,
    RuleNotEditableInCurrentState,
    RuleNotPublishableInCurrentState,
    OverlappingActiveAdjustment,
    CrossCompanyOrTenantMismatch,
    CurrencyInvalid,
    CurrencyMismatch,
    BaseRateNegative,
    QuantityZeroOrNegative,
    RoundingPolicyInvalid,
}
