using Faranou.Modules.Trade.Domain.PortOperations;
using Faranou.Modules.Trade.Domain.Units;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Pure domain tests for Port Operations Manual Tariff Adjustment (§16, §16.1, §16.2 of
/// <c>docs/PORT_OPERATIONS_LOGISTICS_DESIGN.md</c>, Issue #856).
/// </summary>
public sealed class PortOperationsTariffAdjustmentTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CompanyA1 = Guid.Parse("aaaaaaaa-1111-1111-1111-111111111111");
    private static readonly Guid CompanyA2 = Guid.Parse("aaaaaaaa-2222-2222-2222-222222222222");
    private static readonly Guid MakerId = Guid.Parse("bbbbbbbb-1111-1111-1111-111111111111");
    private static readonly Guid CheckerId = Guid.Parse("cccccccc-2222-2222-2222-222222222222");
    private static readonly Guid ScheduleId = Guid.Parse("dddddddd-3333-3333-3333-333333333333");
    private static readonly Guid OperationLineId = Guid.Parse("eeeeeeee-4444-4444-4444-444444444444");
    private static readonly Guid SupportingDocId = Guid.Parse("ffffffff-5555-5555-5555-555555555555");
    private static readonly DateTime NowUtc = new(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);

    private static PortTariffLineCalculationInput CreateInput(
        decimal baseRate = 1_000_000m,
        decimal quantity = 10m,
        string tariffCurrency = "IRR",
        string expectedCurrency = "IRR",
        TradeRoundingPolicy? rounding = null,
        PortRegulatoryRuleState regulatoryState = PortRegulatoryRuleState.Confirmed) =>
        new(
            TenantA,
            CompanyA1,
            OperationLineId,
            new DateOnly(2026, 12, 2),
            ScheduleId,
            TariffScheduleVersion: 3,
            PortTariffSourceKind.OfficialTariff,
            PortCode: "IRBND",
            ServiceCode: "WAREHOUSING",
            CommodityGroupCode: "GRP-STEEL",
            tariffCurrency,
            expectedCurrency,
            baseRate,
            quantity,
            rounding ?? new TradeRoundingPolicy(0, TradeRoundingMode.HalfUp),
            regulatoryState);

    private static PortTariffAdjustmentRule CreatePublishedRule(
        PortTariffAdjustmentLevel level,
        decimal factor,
        string? commodityGroup = null,
        Guid? lineId = null,
        DateOnly? validFrom = null,
        DateOnly? validTo = null,
        Guid? companyId = null)
    {
        Assert.True(PortTariffAdjustmentRule.TryCreateDraft(
            TenantA,
            companyId ?? CompanyA1,
            level,
            PortTariffSourceKind.OfficialTariff,
            ScheduleId,
            "irbnd",
            "warehousing",
            commodityGroup,
            lineId,
            factor,
            validFrom ?? new DateOnly(2026, 3, 21),
            validTo ?? new DateOnly(2027, 3, 20),
            "Special contractual tariff adjustment",
            "CONTRACT-1405-88",
            SupportingDocId,
            MakerId,
            NowUtc,
            out var draft,
            out var createIssue), createIssue.ToString());

        Assert.True(draft!.TryPublish(
            CheckerId,
            NowUtc.AddMinutes(5),
            [],
            out var published,
            out var publishIssue), publishIssue.ToString());

        return published!;
    }

    [Fact]
    public void DefaultFactorIsOnePointZero_WhenNoMatchingRuleExists()
    {
        var ok = PortTariffAdjustmentCalculator.TryCalculateLine(
            CreateInput(baseRate: 250_000m, quantity: 4m),
            candidateRules: [],
            NowUtc,
            out var snapshot,
            out var issue);

        Assert.True(ok);
        Assert.Equal(PortTariffAdjustmentIssue.None, issue);
        Assert.NotNull(snapshot);
        Assert.False(snapshot!.HasManualAdjustment);
        Assert.Null(snapshot.SelectedAdjustmentRuleId);
        Assert.Null(snapshot.SelectedAdjustmentLevel);
        Assert.Equal(1.00m, snapshot.EffectiveFactor);
        Assert.Equal(1_000_000m, snapshot.BaseAmount);
        Assert.Equal(1_000_000m, snapshot.AdjustedAmount);
        Assert.Equal(0m, snapshot.AdjustmentDeltaAmount);
        Assert.Equal(PortTariffCalculationStatus.Completed, snapshot.Status);
    }

    [Fact]
    public void Precedence_SelectsOperationLineOverServiceGroupOverSchedule_WithoutCrossLevelMultiplication()
    {
        var scheduleRule = CreatePublishedRule(PortTariffAdjustmentLevel.TariffSchedule, 1.10m);
        var groupRule = CreatePublishedRule(PortTariffAdjustmentLevel.ServiceCommodityGroup, 1.20m, commodityGroup: "GRP-STEEL");
        var lineRule = CreatePublishedRule(PortTariffAdjustmentLevel.OperationLine, 0.90m, commodityGroup: "GRP-STEEL", lineId: OperationLineId);

        // All three present -> OperationLine (0.90) wins; NEVER 1.10 * 1.20 * 0.90 = 1.188!
        Assert.True(PortTariffAdjustmentCalculator.TryCalculateLine(
            CreateInput(baseRate: 1_000_000m, quantity: 1m),
            [scheduleRule, groupRule, lineRule],
            NowUtc,
            out var withLine,
            out _));
        Assert.Equal(PortTariffAdjustmentLevel.OperationLine, withLine!.SelectedAdjustmentLevel);
        Assert.Equal(lineRule.Id, withLine.SelectedAdjustmentRuleId);
        Assert.Equal(0.90m, withLine.EffectiveFactor);
        Assert.Equal(1_000_000m, withLine.BaseAmount);
        Assert.Equal(900_000m, withLine.AdjustedAmount);
        Assert.Equal(-100_000m, withLine.AdjustmentDeltaAmount);

        // Schedule + ServiceCommodityGroup -> ServiceCommodityGroup (1.20) wins; NEVER 1.10 * 1.20 = 1.32!
        Assert.True(PortTariffAdjustmentCalculator.TryCalculateLine(
            CreateInput(baseRate: 1_000_000m, quantity: 1m),
            [scheduleRule, groupRule],
            NowUtc,
            out var withGroup,
            out _));
        Assert.Equal(PortTariffAdjustmentLevel.ServiceCommodityGroup, withGroup!.SelectedAdjustmentLevel);
        Assert.Equal(1.20m, withGroup.EffectiveFactor);
        Assert.Equal(1_200_000m, withGroup.AdjustedAmount);
        Assert.Equal(200_000m, withGroup.AdjustmentDeltaAmount);
        Assert.Equal(PortTariffSourceKind.OfficialTariff, withGroup.TariffSourceKind);
        Assert.Equal(1_000_000m, withGroup.BaseUnitRate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-0.01)]
    [InlineData(-1.20)]
    public void ZeroAndNegativeFactors_AreRejected(decimal invalidFactor)
    {
        var ok = PortTariffAdjustmentRule.TryCreateDraft(
            TenantA, CompanyA1, PortTariffAdjustmentLevel.TariffSchedule, PortTariffSourceKind.ContractualTariff,
            ScheduleId, "IRBND", "WAREHOUSING", null, null, invalidFactor,
            new DateOnly(2026, 3, 21), new DateOnly(2027, 3, 20),
            "Reason", "REF-1", null, MakerId, NowUtc, out var draft, out var issue);

        Assert.False(ok);
        Assert.Null(draft);
        Assert.Equal(PortTariffAdjustmentIssue.FactorZeroOrNegative, issue);
    }

    [Fact]
    public void BoundsScaleDatesAndOverlap_AreStrictlyValidated()
    {
        // Out of range (> MaxFactor 10.00m)
        Assert.False(PortTariffAdjustmentRule.TryCreateDraft(
            TenantA, CompanyA1, PortTariffAdjustmentLevel.TariffSchedule, PortTariffSourceKind.ContractualTariff,
            ScheduleId, "IRBND", "WAREHOUSING", null, null, 10.01m,
            new DateOnly(2026, 3, 21), null, "Reason", "REF-1", null, MakerId, NowUtc, out _, out var rangeIssue));
        Assert.Equal(PortTariffAdjustmentIssue.FactorOutOfRange, rangeIssue);

        // Excess decimal places (> 4)
        Assert.False(PortTariffAdjustmentRule.TryCreateDraft(
            TenantA, CompanyA1, PortTariffAdjustmentLevel.TariffSchedule, PortTariffSourceKind.ContractualTariff,
            ScheduleId, "IRBND", "WAREHOUSING", null, null, 1.12345m,
            new DateOnly(2026, 3, 21), null, "Reason", "REF-1", null, MakerId, NowUtc, out _, out var scaleIssue));
        Assert.Equal(PortTariffAdjustmentIssue.FactorPrecisionExceeded, scaleIssue);

        // Invalid validity window (ValidTo < ValidFrom)
        Assert.False(PortTariffAdjustmentRule.TryCreateDraft(
            TenantA, CompanyA1, PortTariffAdjustmentLevel.TariffSchedule, PortTariffSourceKind.ContractualTariff,
            ScheduleId, "IRBND", "WAREHOUSING", null, null, 1.15m,
            new DateOnly(2026, 6, 1), new DateOnly(2026, 5, 31), "Reason", "REF-1", null, MakerId, NowUtc, out _, out var dateIssue));
        Assert.Equal(PortTariffAdjustmentIssue.ValidityRangeInvalid, dateIssue);

        // Overlapping published rule in the same (CompanyId, Level, Scope) is refused on Publish.
        var existing = CreatePublishedRule(
            PortTariffAdjustmentLevel.ServiceCommodityGroup,
            1.15m,
            commodityGroup: "GRP-STEEL",
            validFrom: new DateOnly(2026, 4, 1),
            validTo: new DateOnly(2026, 9, 30));

        Assert.True(PortTariffAdjustmentRule.TryCreateDraft(
            TenantA, CompanyA1, PortTariffAdjustmentLevel.ServiceCommodityGroup, PortTariffSourceKind.OfficialTariff,
            ScheduleId, "IRBND", "WAREHOUSING", "GRP-STEEL", null, 1.25m,
            new DateOnly(2026, 9, 1), new DateOnly(2026, 12, 30),
            "Overlapping update", "CONTRACT-2", SupportingDocId, MakerId, NowUtc, out var conflictingDraft, out _));

        Assert.False(conflictingDraft!.TryPublish(CheckerId, NowUtc, [existing], out _, out var overlapIssue));
        Assert.Equal(PortTariffAdjustmentIssue.OverlappingActiveAdjustment, overlapIssue);
    }

    [Fact]
    public void MakerCheckerAndMandatoryReferences_AreEnforcedOnPublish()
    {
        // Missing reason / authority / supporting doc for official tariff
        Assert.True(PortTariffAdjustmentRule.TryCreateDraft(
            TenantA, CompanyA1, PortTariffAdjustmentLevel.TariffSchedule, PortTariffSourceKind.OfficialTariff,
            ScheduleId, "IRBND", "WAREHOUSING", null, null, 1.20m,
            new DateOnly(2026, 3, 21), null,
            reason: null, authorityReference: "CONTRACT-1", supportingDocumentId: SupportingDocId,
            MakerId, NowUtc, out var noReason, out _));
        Assert.False(noReason!.TryPublish(CheckerId, NowUtc, [], out _, out var reasonIssue));
        Assert.Equal(PortTariffAdjustmentIssue.ReasonRequired, reasonIssue);

        Assert.True(noReason.TryUpdateDraft(
            1.20m, new DateOnly(2026, 3, 21), null,
            reason: "Approved surcharge", authorityReference: null, supportingDocumentId: SupportingDocId,
            out var noAuthority, out _));
        Assert.False(noAuthority!.TryPublish(CheckerId, NowUtc, [], out _, out var authIssue));
        Assert.Equal(PortTariffAdjustmentIssue.AuthorityReferenceRequired, authIssue);

        Assert.True(noAuthority.TryUpdateDraft(
            1.20m, new DateOnly(2026, 3, 21), null,
            reason: "Approved surcharge", authorityReference: "CONTRACT-1", supportingDocumentId: null,
            out var noDoc, out _));
        Assert.False(noDoc!.TryPublish(CheckerId, NowUtc, [], out _, out var docIssue));
        Assert.Equal(PortTariffAdjustmentIssue.SupportingDocumentRequiredForOfficialTariff, docIssue);

        // Maker == Checker is rejected
        Assert.True(noDoc.TryUpdateDraft(
            1.20m, new DateOnly(2026, 3, 21), null,
            reason: "Approved surcharge", authorityReference: "CONTRACT-1", supportingDocumentId: SupportingDocId,
            out var completeDraft, out _));
        Assert.False(completeDraft!.TryPublish(MakerId, NowUtc, [], out _, out var selfApproveIssue));
        Assert.Equal(PortTariffAdjustmentIssue.ApproverIsCreator, selfApproveIssue);
    }

    [Fact]
    public void CrossCompanyRuleWithinSameTenant_IsRejectedFailClosed()
    {
        var foreignCompanyRule = CreatePublishedRule(
            PortTariffAdjustmentLevel.TariffSchedule, 0.80m, companyId: CompanyA2);

        var ok = PortTariffAdjustmentCalculator.TryCalculateLine(
            CreateInput(),
            [foreignCompanyRule],
            NowUtc,
            out var snapshot,
            out var issue);

        Assert.False(ok);
        Assert.Null(snapshot);
        Assert.Equal(PortTariffAdjustmentIssue.CrossCompanyOrTenantMismatch, issue);
    }

    [Fact]
    public void SnapshotRemainsImmutable_AfterRuleRevocation_AndSupportsAuditableRevisionChain()
    {
        var rule = CreatePublishedRule(PortTariffAdjustmentLevel.TariffSchedule, 1.20m);
        Assert.True(PortTariffAdjustmentCalculator.TryCalculateLine(
            CreateInput(baseRate: 500_000m, quantity: 2m),
            [rule],
            NowUtc,
            out var initialSnapshot,
            out _));

        Assert.Equal(1_000_000m, initialSnapshot!.BaseAmount);
        Assert.Equal(1_200_000m, initialSnapshot.AdjustedAmount);
        Assert.Equal(200_000m, initialSnapshot.AdjustmentDeltaAmount);

        // Revoking the rule later never alters the already-captured snapshot!
        var revoked = rule.Revoke(NowUtc.AddDays(1));
        Assert.Equal(PortTariffAdjustmentStatus.Revoked, revoked.Status);
        Assert.Equal(1_200_000m, initialSnapshot.AdjustedAmount);
        Assert.Equal(1.20m, initialSnapshot.EffectiveFactor);

        // Revising a finalized line produces a new snapshot linked via PreviousSnapshotId while keeping initialSnapshot intact.
        var replacementRule = CreatePublishedRule(
            PortTariffAdjustmentLevel.OperationLine, 0.90m, commodityGroup: "GRP-STEEL", lineId: OperationLineId);
        Assert.True(PortTariffAdjustmentCalculator.TryCalculateLine(
            CreateInput(baseRate: 500_000m, quantity: 2m),
            [revoked, replacementRule],
            NowUtc.AddDays(2),
            out var revisedSnapshot,
            out _,
            previousSnapshotId: initialSnapshot.SnapshotId));

        Assert.Equal(initialSnapshot.SnapshotId, revisedSnapshot!.PreviousSnapshotId);
        Assert.Equal(900_000m, revisedSnapshot.AdjustedAmount);
        Assert.Equal(1_200_000m, initialSnapshot.AdjustedAmount);
    }

    [Fact]
    public void RialAndTomanAreNeverMixed_AndUnconfirmed200PercentRuleRemainsInactiveEvenWithManualFactor()
    {
        var rule = CreatePublishedRule(PortTariffAdjustmentLevel.TariffSchedule, 1.20m);

        // §16: IRR != IRT — implicit 10x conversion is strictly forbidden.
        Assert.False(PortTariffAdjustmentCalculator.TryCalculateLine(
            CreateInput(tariffCurrency: "IRR", expectedCurrency: "IRT"),
            [rule],
            NowUtc,
            out _,
            out var currencyIssue));
        Assert.Equal(PortTariffAdjustmentIssue.CurrencyMismatch, currencyIssue);

        // §16.1 item 1: Unconfirmed 200% regulatory increase stays inactive and marks calculation incomplete.
        Assert.True(PortTariffAdjustmentCalculator.TryCalculateLine(
            CreateInput(
                baseRate: 1_000_000m,
                quantity: 3m,
                regulatoryState: PortRegulatoryRuleState.UnconfirmedTwoHundredPercentIncrease),
            [rule],
            NowUtc,
            out var incompleteSnapshot,
            out var regIssue));

        Assert.Equal(PortTariffAdjustmentIssue.None, regIssue);
        Assert.Equal(PortTariffCalculationStatus.IncompleteUnconfirmedRegulatoryIncrease, incompleteSnapshot!.Status);
        Assert.False(incompleteSnapshot.HasManualAdjustment);
        Assert.Equal(1.00m, incompleteSnapshot.EffectiveFactor);
        Assert.Equal(3_000_000m, incompleteSnapshot.BaseAmount);
        Assert.Equal(3_000_000m, incompleteSnapshot.AdjustedAmount);
    }

    [Fact]
    public void SourceKindIsolation_UnroundedPrecision_AndOperationLineScopeSymmetry_HoldFailClosed()
    {
        // 1. ContractualTariff rule (which needs no supporting document) never adjusts an OfficialTariff line.
        Assert.True(PortTariffAdjustmentRule.TryCreateDraft(
            TenantA,
            CompanyA1,
            PortTariffAdjustmentLevel.TariffSchedule,
            PortTariffSourceKind.ContractualTariff,
            ScheduleId,
            "IRBND",
            "WAREHOUSING",
            null,
            null,
            0.80m,
            new DateOnly(2026, 3, 21),
            new DateOnly(2027, 3, 20),
            "Contractual discount",
            "CTR-1405-12",
            supportingDocumentId: null,
            MakerId,
            NowUtc,
            out var contractualDraft,
            out _));
        Assert.True(contractualDraft!.TryPublish(CheckerId, NowUtc.AddMinutes(1), [], out var contractualRule, out _));

        Assert.True(PortTariffAdjustmentCalculator.TryCalculateLine(
            CreateInput(baseRate: 1.49m, quantity: 1m),
            [contractualRule!],
            NowUtc,
            out var officialUntouched,
            out _));
        Assert.False(officialUntouched!.HasManualAdjustment);
        Assert.Equal(1.00m, officialUntouched.EffectiveFactor);

        // 2. Factor applies to unrounded base before final rounding: 1.49 * 1.20 = 1.788 -> rounds HalfUp(0) to 2 (not round(1.49)=1 * 1.20 = 1).
        var officialRule = CreatePublishedRule(PortTariffAdjustmentLevel.TariffSchedule, 1.20m);
        Assert.True(PortTariffAdjustmentCalculator.TryCalculateLine(
            CreateInput(baseRate: 1.49m, quantity: 1m, rounding: new TradeRoundingPolicy(0, TradeRoundingMode.HalfUp)),
            [officialRule, contractualRule!],
            NowUtc,
            out var precisionSnapshot,
            out _));
        Assert.Equal(1m, precisionSnapshot!.BaseAmount);
        Assert.Equal(1.788m, precisionSnapshot.UnroundedAdjustedAmount);
        Assert.Equal(2m, precisionSnapshot.AdjustedAmount);

        // 3. OperationLine overlap check matches calculator scope even when one draft omits CommodityGroupCode.
        var linePublished = CreatePublishedRule(
            PortTariffAdjustmentLevel.OperationLine,
            0.90m,
            commodityGroup: "GRP-STEEL",
            lineId: OperationLineId);
        Assert.True(PortTariffAdjustmentRule.TryCreateDraft(
            TenantA,
            CompanyA1,
            PortTariffAdjustmentLevel.OperationLine,
            PortTariffSourceKind.OfficialTariff,
            ScheduleId,
            "IRBND",
            "WAREHOUSING",
            commodityGroupCode: null,
            OperationLineId,
            0.85m,
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 9, 1),
            "Conflicting line adjustment",
            "AUTH-99",
            SupportingDocId,
            MakerId,
            NowUtc,
            out var conflictingLineDraft,
            out _));
        Assert.False(conflictingLineDraft!.TryPublish(
            CheckerId,
            NowUtc.AddMinutes(2),
            [linePublished],
            out _,
            out var lineOverlapIssue));
        Assert.Equal(PortTariffAdjustmentIssue.OverlappingActiveAdjustment, lineOverlapIssue);

        // 4. TryUpdateDraft fails closed on overlong/control-character reason or authority instead of wiping fields to null.
        Assert.True(PortTariffAdjustmentRule.TryCreateDraft(
            TenantA,
            CompanyA1,
            PortTariffAdjustmentLevel.TariffSchedule,
            PortTariffSourceKind.ContractualTariff,
            ScheduleId,
            "IRBND",
            "WAREHOUSING",
            commodityGroupCode: null,
            operationLineId: null,
            1.05m,
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 9, 1),
            "Initial valid reason",
            "CONTRACT-77",
            supportingDocumentId: null,
            MakerId,
            NowUtc,
            out var editableDraft,
            out _));
        Assert.False(editableDraft!.TryUpdateDraft(
            1.05m,
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 9, 1),
            new string('R', PortTariffAdjustmentRule.MaxTextLength + 1),
            "CONTRACT-77",
            supportingDocumentId: null,
            out _,
            out var badReasonIssue));
        Assert.Equal(PortTariffAdjustmentIssue.ReasonRequired, badReasonIssue);

        Assert.False(editableDraft.TryUpdateDraft(
            1.05m,
            new DateOnly(2026, 6, 1),
            new DateOnly(2026, 9, 1),
            "Initial valid reason",
            "BAD\u0007AUTHORITY",
            supportingDocumentId: null,
            out _,
            out var badAuthorityIssue));
        Assert.Equal(PortTariffAdjustmentIssue.AuthorityReferenceRequired, badAuthorityIssue);

        // 5. TrySelectEffectiveRule rejects undefined PortTariffSourceKind fail-closed.
        Assert.False(PortTariffAdjustmentCalculator.TrySelectEffectiveRule(
            TenantA,
            CompanyA1,
            ScheduleId,
            "IRBND",
            "WAREHOUSING",
            commodityGroupCode: null,
            OperationLineId,
            new DateOnly(2026, 7, 1),
            [officialRule],
            out _,
            out var invalidSourceIssue,
            (PortTariffSourceKind)999));
        Assert.Equal(PortTariffAdjustmentIssue.SourceKindInvalid, invalidSourceIssue);
    }
}
