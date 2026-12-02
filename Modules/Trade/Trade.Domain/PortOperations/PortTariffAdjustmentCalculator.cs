using Faranou.Modules.Trade.Domain.Units;

namespace Faranou.Modules.Trade.Domain.PortOperations;

/// <summary>
/// Server-validated calculation input for one port-operations tariff line (§16, §16.1, §16.2).
/// <c>TenantId</c> and <c>CompanyId</c> must come from the verified server-side work context.
/// </summary>
public sealed record PortTariffLineCalculationInput(
    Guid TenantId,
    Guid CompanyId,
    Guid OperationLineId,
    DateOnly OperationDate,
    Guid TariffScheduleId,
    int TariffScheduleVersion,
    PortTariffSourceKind TariffSourceKind,
    string PortCode,
    string ServiceCode,
    string? CommodityGroupCode,
    string TariffCurrencyCode,
    string ExpectedOperationCurrencyCode,
    decimal OfficialOrContractualBaseRate,
    decimal Quantity,
    TradeRoundingPolicy RoundingPolicy,
    PortRegulatoryRuleState RegulatoryRuleState = PortRegulatoryRuleState.Confirmed);

/// <summary>
/// Immutable calculation snapshot (§16.2). Preserves the exact base tariff rate, source kind,
/// selected manual factor &amp; level, reason/authority reference, pre-adjustment amount, adjustment
/// delta, post-adjustment amount, currency, and rounding policy at calculation time.
/// Later edits, expiry, or revocation of a <see cref="PortTariffAdjustmentRule"/> never mutate an
/// existing snapshot; revising a finalized line produces a new snapshot linked via <see cref="PreviousSnapshotId"/>.
/// </summary>
public sealed record PortTariffCalculationSnapshot(
    Guid SnapshotId,
    Guid? PreviousSnapshotId,
    Guid TenantId,
    Guid CompanyId,
    Guid OperationLineId,
    DateOnly OperationDate,
    Guid TariffScheduleId,
    int TariffScheduleVersion,
    PortTariffSourceKind TariffSourceKind,
    string PortCode,
    string ServiceCode,
    string? CommodityGroupCode,
    string CurrencyCode,
    decimal BaseUnitRate,
    decimal Quantity,
    decimal UnroundedBaseAmount,
    decimal BaseAmount,
    Guid? SelectedAdjustmentRuleId,
    int? SelectedAdjustmentVersion,
    PortTariffAdjustmentLevel? SelectedAdjustmentLevel,
    decimal EffectiveFactor,
    string? AdjustmentReason,
    string? AuthorityReference,
    decimal UnroundedAdjustedAmount,
    decimal AdjustedAmount,
    decimal AdjustmentDeltaAmount,
    TradeRoundingPolicy RoundingPolicy,
    PortTariffCalculationStatus Status,
    DateTime CalculatedAtUtc)
{
    /// <summary>
    /// True only when a company/operation manual adjustment was applied on top of the base tariff;
    /// the adjusted figure must never be presented as the official tariff rate itself (§16.2).
    /// </summary>
    public bool HasManualAdjustment => SelectedAdjustmentRuleId is not null;
}

/// <summary>
/// Pure deterministic selector and decimal calculation engine for port-operations manual tariff adjustments (§16.2).
/// </summary>
public static class PortTariffAdjustmentCalculator
{
    public const string RialCurrencyCode = "IRR";
    public const string TomanCurrencyCode = "IRT";

    public static bool TryCalculateLine(
        PortTariffLineCalculationInput input,
        IReadOnlyCollection<PortTariffAdjustmentRule> candidateRules,
        DateTime calculatedAtUtc,
        out PortTariffCalculationSnapshot? snapshot,
        out PortTariffAdjustmentIssue issue,
        Guid? previousSnapshotId = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(candidateRules);
        snapshot = null;

        issue = ValidateInput(input, out var normalizedCurrency, out var normalizedPort, out var normalizedService, out var normalizedGroup);
        if (issue != PortTariffAdjustmentIssue.None)
        {
            return false;
        }

        if (!TrySelectEffectiveRule(
                input.TenantId,
                input.CompanyId,
                input.TariffScheduleId,
                normalizedPort!,
                normalizedService!,
                normalizedGroup,
                input.OperationLineId,
                input.OperationDate,
                candidateRules,
                out var winningRule,
                out issue,
                input.TariffSourceKind))
        {
            return false;
        }

        // §16.1 item 1: Ambiguous 200% regulatory increase is NEVER activated or substituted by a manual factor.
        // Only the independent base rate is computed, and the snapshot stays IncompleteUnconfirmedRegulatoryIncrease.
        var unroundedBase = input.OfficialOrContractualBaseRate * input.Quantity;
        var roundedBase = Round(unroundedBase, input.RoundingPolicy);

        if (input.RegulatoryRuleState == PortRegulatoryRuleState.UnconfirmedTwoHundredPercentIncrease)
        {
            snapshot = new PortTariffCalculationSnapshot(
                Guid.NewGuid(),
                previousSnapshotId,
                input.TenantId,
                input.CompanyId,
                input.OperationLineId,
                input.OperationDate,
                input.TariffScheduleId,
                input.TariffScheduleVersion,
                input.TariffSourceKind,
                normalizedPort!,
                normalizedService!,
                normalizedGroup,
                normalizedCurrency!,
                input.OfficialOrContractualBaseRate,
                input.Quantity,
                unroundedBase,
                roundedBase,
                SelectedAdjustmentRuleId: null,
                SelectedAdjustmentVersion: null,
                SelectedAdjustmentLevel: null,
                EffectiveFactor: PortTariffAdjustmentRule.DefaultFactor,
                AdjustmentReason: null,
                AuthorityReference: null,
                UnroundedAdjustedAmount: unroundedBase,
                AdjustedAmount: roundedBase,
                AdjustmentDeltaAmount: 0m,
                input.RoundingPolicy,
                PortTariffCalculationStatus.IncompleteUnconfirmedRegulatoryIncrease,
                DateTime.SpecifyKind(calculatedAtUtc, DateTimeKind.Utc));
            return true;
        }

        var effectiveFactor = winningRule?.Factor ?? PortTariffAdjustmentRule.DefaultFactor;
        var unroundedAdjusted = unroundedBase * effectiveFactor;
        var roundedAdjusted = Round(unroundedAdjusted, input.RoundingPolicy);
        var delta = roundedAdjusted - roundedBase;

        snapshot = new PortTariffCalculationSnapshot(
            Guid.NewGuid(),
            previousSnapshotId,
            input.TenantId,
            input.CompanyId,
            input.OperationLineId,
            input.OperationDate,
            input.TariffScheduleId,
            input.TariffScheduleVersion,
            input.TariffSourceKind,
            normalizedPort!,
            normalizedService!,
            normalizedGroup,
            normalizedCurrency!,
            input.OfficialOrContractualBaseRate,
            input.Quantity,
            unroundedBase,
            roundedBase,
            winningRule?.Id,
            winningRule?.Version,
            winningRule?.Level,
            effectiveFactor,
            winningRule?.Reason,
            winningRule?.AuthorityReference,
            unroundedAdjusted,
            roundedAdjusted,
            delta,
            input.RoundingPolicy,
            PortTariffCalculationStatus.Completed,
            DateTime.SpecifyKind(calculatedAtUtc, DateTimeKind.Utc));
        return true;
    }

    /// <summary>
    /// Selects at most one published adjustment rule using strict precedence
    /// (<c>OperationLine &gt; ServiceCommodityGroup &gt; TariffSchedule</c>) without multiplying factors across levels.
    /// Rejects any cross-company or cross-tenant rule in the candidate set fail-closed.
    /// </summary>
    public static bool TrySelectEffectiveRule(
        Guid tenantId,
        Guid companyId,
        Guid tariffScheduleId,
        string portCode,
        string serviceCode,
        string? commodityGroupCode,
        Guid operationLineId,
        DateOnly operationDate,
        IReadOnlyCollection<PortTariffAdjustmentRule> candidateRules,
        out PortTariffAdjustmentRule? selectedRule,
        out PortTariffAdjustmentIssue issue,
        PortTariffSourceKind tariffSourceKind)
    {
        selectedRule = null;
        issue = PortTariffAdjustmentIssue.None;

        if (!Enum.IsDefined(tariffSourceKind))
        {
            issue = PortTariffAdjustmentIssue.SourceKindInvalid;
            return false;
        }

        PortTariffAdjustmentRule? lineMatch = null;
        PortTariffAdjustmentRule? groupMatch = null;
        PortTariffAdjustmentRule? scheduleMatch = null;

        foreach (var rule in candidateRules)
        {
            if (rule.TenantId != tenantId || rule.CompanyId != companyId)
            {
                issue = PortTariffAdjustmentIssue.CrossCompanyOrTenantMismatch;
                return false;
            }

            if (!rule.IsActiveOn(operationDate) ||
                rule.TargetTariffSourceKind != tariffSourceKind ||
                rule.TariffScheduleId != tariffScheduleId ||
                !string.Equals(rule.PortCode, portCode, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(rule.ServiceCode, serviceCode, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            switch (rule.Level)
            {
                case PortTariffAdjustmentLevel.OperationLine when rule.OperationLineId == operationLineId:
                    if (lineMatch is not null)
                    {
                        issue = PortTariffAdjustmentIssue.OverlappingActiveAdjustment;
                        return false;
                    }

                    lineMatch = rule;
                    break;

                case PortTariffAdjustmentLevel.ServiceCommodityGroup
                    when commodityGroupCode is not null &&
                         string.Equals(rule.CommodityGroupCode, commodityGroupCode, StringComparison.OrdinalIgnoreCase):
                    if (groupMatch is not null)
                    {
                        issue = PortTariffAdjustmentIssue.OverlappingActiveAdjustment;
                        return false;
                    }

                    groupMatch = rule;
                    break;

                case PortTariffAdjustmentLevel.TariffSchedule:
                    if (scheduleMatch is not null)
                    {
                        issue = PortTariffAdjustmentIssue.OverlappingActiveAdjustment;
                        return false;
                    }

                    scheduleMatch = rule;
                    break;
            }
        }

        selectedRule = lineMatch ?? groupMatch ?? scheduleMatch;
        return true;
    }

    public static decimal Round(decimal value, TradeRoundingPolicy policy) => policy.Mode switch
    {
        TradeRoundingMode.HalfUp => decimal.Round(value, policy.Decimals, MidpointRounding.AwayFromZero),
        TradeRoundingMode.HalfEven => decimal.Round(value, policy.Decimals, MidpointRounding.ToEven),
        TradeRoundingMode.Truncate => TruncateDecimals(value, policy.Decimals),
        _ => throw new ArgumentOutOfRangeException(nameof(policy)),
    };

    private static decimal TruncateDecimals(decimal value, int decimals)
    {
        var scale = 1m;
        for (var i = 0; i < decimals; i++)
        {
            scale *= 10m;
        }

        return decimal.Truncate(value * scale) / scale;
    }

    private static PortTariffAdjustmentIssue ValidateInput(
        PortTariffLineCalculationInput input,
        out string? normalizedCurrency,
        out string? normalizedPort,
        out string? normalizedService,
        out string? normalizedGroup)
    {
        normalizedCurrency = NormalizeCurrency(input.TariffCurrencyCode);
        var expectedCurrency = NormalizeCurrency(input.ExpectedOperationCurrencyCode);
        normalizedPort = string.IsNullOrWhiteSpace(input.PortCode) ? null : input.PortCode.Trim().ToUpperInvariant();
        normalizedService = string.IsNullOrWhiteSpace(input.ServiceCode) ? null : input.ServiceCode.Trim().ToUpperInvariant();
        normalizedGroup = string.IsNullOrWhiteSpace(input.CommodityGroupCode) ? null : input.CommodityGroupCode.Trim().ToUpperInvariant();

        if (input.TenantId == Guid.Empty)
            return PortTariffAdjustmentIssue.TenantMissing;
        if (input.CompanyId == Guid.Empty)
            return PortTariffAdjustmentIssue.CompanyMissing;
        if (input.OperationLineId == Guid.Empty)
            return PortTariffAdjustmentIssue.OperationLineRequiredForLevel;
        if (input.TariffScheduleId == Guid.Empty)
            return PortTariffAdjustmentIssue.TariffScheduleMissing;
        if (input.TariffScheduleVersion < 1)
            return PortTariffAdjustmentIssue.TariffScheduleVersionInvalid;
        if (!Enum.IsDefined(input.TariffSourceKind))
            return PortTariffAdjustmentIssue.SourceKindInvalid;
        if (normalizedPort is null)
            return PortTariffAdjustmentIssue.PortCodeInvalid;
        if (normalizedService is null)
            return PortTariffAdjustmentIssue.ServiceCodeInvalid;
        if (normalizedCurrency is null || expectedCurrency is null)
            return PortTariffAdjustmentIssue.CurrencyInvalid;

        // §16: IRR (Rial) and IRT (Toman) are distinct currencies and must never be implicitly converted or mixed.
        if (!string.Equals(normalizedCurrency, expectedCurrency, StringComparison.Ordinal))
            return PortTariffAdjustmentIssue.CurrencyMismatch;

        if (input.OfficialOrContractualBaseRate < 0m)
            return PortTariffAdjustmentIssue.BaseRateNegative;
        if (input.Quantity <= 0m)
            return PortTariffAdjustmentIssue.QuantityZeroOrNegative;
        if (!input.RoundingPolicy.IsValid)
            return PortTariffAdjustmentIssue.RoundingPolicyInvalid;

        return PortTariffAdjustmentIssue.None;
    }

    private static string? NormalizeCurrency(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;
        var trimmed = code.Trim().ToUpperInvariant();
        return trimmed.Length == 3 && trimmed.All(char.IsAsciiLetter) ? trimmed : null;
    }
}
