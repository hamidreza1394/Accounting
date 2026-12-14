using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.OrderRegistrations;
using Faranou.Modules.Trade.Domain.Proformas;
using Faranou.Modules.Trade.Domain.Units;
using Xunit;

namespace Template.Tests;

/// <summary>
/// The OrderRegistration aggregate (S3-4; D-086, D-104, D-123 item 3). Pure and schema-free. OD-010 approval thresholds,
/// amendable fields and the effect of a cancellation on the Proforma and the case lock are not decided and not tested as behaviour.
/// </summary>
public sealed class TradeOrderRegistrationTests
{
    private static readonly Guid Tenant = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Company = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid OtherTenant = new("99999999-9999-4999-8999-999999999999");
    private static readonly Guid OtherCompany = new("88888888-8888-4888-8888-888888888888");
    private static readonly Guid SellerParty = new("77777777-7777-4777-8777-777777777777");
    private static readonly Guid Requester = new("44444444-4444-4444-8444-444444444444");
    private static readonly Guid Approver = new("55555555-5555-4555-8555-555555555555");
    private static readonly Guid RegistrationId = new("66666666-6666-4666-8666-666666666666");
    private static readonly Guid RevisionId = new("cccccccc-cccc-4ccc-8ccc-cccccccccccc");

    // 2026-11-24 08:00 UTC = 11:30 Tehran, business date 2026-11-24.
    private static readonly DateTime Now = new(2026, 11, 24, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly ValidDate = new(2026, 12, 24);
    private static readonly DateOnly TodayDate = new(2026, 11, 24);
    private static readonly DateOnly ExpiredDate = new(2026, 11, 23);

    private sealed class Ledger : IOrderRegistrationLedger
    {
        public HashSet<Guid> RegisteredProformas { get; } = [];

        public HashSet<string> UsedNumbers { get; } = [];

        public bool HasRegistrationForProforma(Guid proformaId) => RegisteredProformas.Contains(proformaId);

        public bool IsNumberUsed(TradeDocumentNumber number) => UsedNumbers.Contains(number.Normalized);
    }

    private static ImportCase CaseOf(Guid tenant, Guid company)
    {
        Assert.True(ImportCase.TryCreate(
            new Guid("33333333-3333-4333-8333-333333333333"), tenant, company, "1405-021", 1, 5, null, Requester,
            new DateTime(2026, 11, 19, 6, 0, 0, DateTimeKind.Utc), out var importCase, out _));
        return importCase!;
    }

    private static Proforma ProformaOf(ImportCase importCase, Guid tenant, Guid company, Guid? id = null, DateOnly? validUntil = null, bool finalized = true)
    {
        Assert.True(ProformaSeller.TryCreate(SellerParty, tenant, company, out var seller, out _));
        Assert.True(TradeUnitConversion.TryCreate("TON", "KG", 1000m, new(3, TradeRoundingMode.HalfUp), out var conversion, out _));
        Assert.True(conversion.TryConvert(10m, out var quantity, out _));
        Assert.True(PaymentPlanCalculator.TryBuild(
            "USD", 5000m, [new PaymentPlanStageInput("TT", 30m, null), new PaymentPlanStageInput("LC", 70m, null)], null, out var plan, out _));
        var terms = new ProformaCommercialTerms("USD", "CFR", [new ProformaLineTerms("10059010", "ذرت دامی", quantity, 500m)], plan!);
        Assert.True(Proforma.TryCreate(
            id ?? new Guid("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"), tenant, company, importCase, "PI-7781", seller, RevisionId, validUntil ?? ValidDate, terms,
            CompanyIncotermPolicy.CatalogDefault, 3, Requester, new DateTime(2026, 11, 20, 6, 0, 0, DateTimeKind.Utc), out var proforma, out _));
        if (finalized)
        {
            Assert.Equal(ProformaIssue.None, proforma!.FinalizeRevision(Requester, new DateTime(2026, 11, 21, 6, 0, 0, DateTimeKind.Utc)));
        }

        return proforma!;
    }

    private static TradeSecondApproval Approval(Guid requester, Guid approver)
    {
        Assert.True(TradeSecondApproval.TryCreate(requester, approver, out var approval, out _));
        return approval!;
    }

    private static (OrderRegistration Registration, ImportCase Case, Proforma Proforma) Register(
        DateOnly? validUntil = null, TradeSecondApproval? approval = null, string? reason = null, string number = "OR-9001")
    {
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase, Tenant, Company, validUntil: validUntil);
        Assert.True(OrderRegistration.TryCreate(
            RegistrationId, Tenant, Company, importCase, proforma, number, new Ledger(), 1, [], approval, reason,
            Requester, Now, out var registration, out var issue));
        Assert.Equal(OrderRegistrationIssue.None, issue);
        return (registration!, importCase, proforma);
    }

    private static OrderRegistrationIssue Refused(
        Action<ImportCase, Proforma>? arrange = null,
        Guid? tenant = null, Guid? company = null, Guid? id = null,
        bool nullCase = false, bool nullProforma = false, bool nullLedger = false, Ledger? ledger = null,
        string? number = "OR-1", DateOnly? validUntil = null, TradeSecondApproval? approval = null, string? reason = null,
        Guid? actor = null, DateTime? at = null, ImportCase? caseOverride = null, Proforma? proformaOverride = null,
        int? cap = 1, IEnumerable<OrderRegistration>? registrations = null)
    {
        var importCase = caseOverride ?? CaseOf(Tenant, Company);
        var proforma = proformaOverride ?? ProformaOf(importCase, Tenant, Company, validUntil: validUntil);
        arrange?.Invoke(importCase, proforma);
        Assert.False(OrderRegistration.TryCreate(
            id ?? RegistrationId, tenant ?? Tenant, company ?? Company, nullCase ? null : importCase, nullProforma ? null : proforma,
            number, nullLedger ? null : ledger ?? new Ledger(), cap, registrations ?? [], approval, reason, actor ?? Requester, at ?? Now,
            out var registration, out var issue));
        Assert.Null(registration);
        return issue;
    }

    [Fact]
    public void ADraftRevisionIsRefused_BecauseTheLinkedBasisMustBeImmutable()
    {
        // D-139 A-3/P-5: a Draft Revision is still edited in place, so it cannot be the immutable basis of a registration.
        var importCase = CaseOf(Tenant, Company);
        var draft = ProformaOf(importCase, Tenant, Company, finalized: false);
        Assert.False(draft.CurrentRevision.IsFinalized);

        Assert.False(OrderRegistration.TryCreate(
            RegistrationId, Tenant, Company, importCase, draft, "OR-1", new Ledger(), 1, [], null, null,
            Requester, Now, out var registration, out var issue));

        Assert.Null(registration);
        Assert.Equal(OrderRegistrationIssue.ProformaRevisionNotFinalized, issue);
        Assert.False(importCase.AreItemsLocked);
    }

    [Fact]
    public void TheValidityDate_ComesFromTheLinkedRevision_NeverFromTheCaller()
    {
        // The current Revision is valid until ValidDate; two days later it is expired and there is no date to pass in.
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase, Tenant, Company);
        var later = new DateTime(2026, 12, 26, 8, 0, 0, DateTimeKind.Utc);

        Assert.False(OrderRegistration.TryCreate(
            RegistrationId, Tenant, Company, importCase, proforma, "OR-1", new Ledger(), 1, [], null, null,
            Requester, later, out _, out var issue));
        Assert.Equal(OrderRegistrationIssue.ExpiredProformaRequiresSecondApproval, issue);
    }

    [Fact]
    public void RegisteringRecordsTheIdentityTheLinksAndLocksTheCaseItems()
    {
        var (registration, importCase, proforma) = Register();

        Assert.Equal(Tenant, registration.TenantId);
        Assert.Equal(Company, registration.CompanyId);
        Assert.Equal(importCase.Id, registration.ImportCaseId);
        Assert.Equal(proforma.Id, registration.ProformaId);
        // P-5: the registration is linked to the exact Revision that was its basis, and the link is set once.
        Assert.Equal(proforma.CurrentRevision.Id, registration.BasedOnProformaRevisionId);
        Assert.Equal("OR-9001", registration.Number.Display);
        Assert.Equal(ProformaOrderRegistrationBasis.Valid, registration.Basis);
        Assert.Equal(OrderRegistrationStatus.Registered, registration.Status);
        Assert.Equal(Requester, registration.RegisteredByUserId);
        Assert.Equal(Now, registration.RegisteredAtUtc);
        Assert.Empty(registration.Amendments);
        Assert.True(importCase.AreItemsLocked);
        Assert.Equal(registration.Id, importCase.ItemsLockedByOrderRegistrationId);
        Assert.Equal(Now, importCase.ItemsLockedAtUtc);
    }

    [Fact]
    public void AProformaValidUntilTodayIsStillUsable()
    {
        var (registration, _, _) = Register(TodayDate);
        Assert.Equal(ProformaOrderRegistrationBasis.Valid, registration.Basis);
    }

    [Fact]
    public void ALockedCaseRefusesItemChangesAfterRegistration()
    {
        var (_, importCase, _) = Register();
        var issue = importCase.RemoveItem(1, "x", Requester, Now);
        Assert.Equal(ImportCaseIssue.ItemsLocked, issue);
    }

    // ---- one-to-one and numbers ----

    [Fact]
    public void AProformaWithAnExistingRegistrationIsRefused()
    {
        var ledger = new Ledger();
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase, Tenant, Company);
        ledger.RegisteredProformas.Add(proforma.Id);

        Assert.Equal(OrderRegistrationIssue.ProformaAlreadyRegistered, Refused(ledger: ledger, caseOverride: importCase, proformaOverride: proforma));
        Assert.False(importCase.AreItemsLocked);
    }

    [Fact]
    public void ACancelledOrActiveNumberOfTheCompanyIsNeverReused()
    {
        var ledger = new Ledger();
        ledger.UsedNumbers.Add("OR-1");

        Assert.Equal(OrderRegistrationIssue.NumberAlreadyUsed, Refused(ledger: ledger, number: "or-1"));
    }

    [Fact]
    public void ANumberWrittenWithPersianDigitsCountsAsTheSameUsedNumber()
    {
        Assert.True(TradeDocumentNumber.TryCreate("OR-۱۲", out var parsed, out _));
        var ledger = new Ledger();
        ledger.UsedNumbers.Add(parsed!.Normalized);

        Assert.Equal(OrderRegistrationIssue.NumberAlreadyUsed, Refused(ledger: ledger, number: "OR-12"));
    }

    [Fact]
    public void ACancelledRegistrationKeepsItsNumberAndTheProformaStaysTaken()
    {
        var (registration, _, proforma) = Register();
        Assert.Equal(OrderRegistrationIssue.None, registration.Cancel("خطای ثبت", Requester, Now));

        // The caller's ledger must keep reporting both facts; the aggregate still exposes them for it.
        Assert.Equal("OR-9001", registration.Number.Display);
        Assert.Equal(proforma.Id, registration.ProformaId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AMissingNumberIsRefused(string? number) =>
        Assert.Equal(OrderRegistrationIssue.NumberMissing, Refused(number: number));

    [Fact]
    public void ATooLongNumberIsRefused() =>
        Assert.Equal(OrderRegistrationIssue.NumberTooLong, Refused(number: new string('1', TradeDocumentNumber.MaxLength + 1)));

    [Fact]
    public void ANumberWithAControlCharacterIsRefused() =>
        Assert.Equal(OrderRegistrationIssue.NumberInvalid, Refused(number: "OR-\u0007"));

    [Fact]
    public void ANumberAtTheMaximumLengthIsAccepted()
    {
        var (registration, _, _) = Register(number: new string('1', TradeDocumentNumber.MaxLength));
        Assert.Equal(TradeDocumentNumber.MaxLength, registration.Number.Display.Length);
    }

    [Fact]
    public void AMissingLedgerFailsClosed() =>
        Assert.Equal(OrderRegistrationIssue.LedgerMissing, Refused(nullLedger: true));

    // ---- tenant and company ownership ----

    [Fact]
    public void AnImportCaseOfAnotherCompanyIsRefused()
    {
        var foreign = CaseOf(Tenant, OtherCompany);
        Assert.Equal(OrderRegistrationIssue.ImportCaseFromAnotherCompany, Refused(caseOverride: foreign, proformaOverride: ProformaOf(foreign, Tenant, OtherCompany)));
        Assert.False(foreign.AreItemsLocked);
    }

    [Fact]
    public void AnImportCaseOfAnotherTenantIsRefused()
    {
        var foreign = CaseOf(OtherTenant, Company);
        Assert.Equal(OrderRegistrationIssue.ImportCaseFromAnotherCompany, Refused(caseOverride: foreign, proformaOverride: ProformaOf(foreign, OtherTenant, Company)));
    }

    [Fact]
    public void AProformaOfAnotherCompanyIsRefused()
    {
        var importCase = CaseOf(Tenant, Company);
        var foreign = CaseOf(Tenant, OtherCompany);
        Assert.Equal(
            OrderRegistrationIssue.ProformaFromAnotherCompany,
            Refused(caseOverride: importCase, proformaOverride: ProformaOf(foreign, Tenant, OtherCompany)));
        Assert.False(importCase.AreItemsLocked);
    }

    [Fact]
    public void AProformaOfAnotherTenantIsRefused()
    {
        var importCase = CaseOf(Tenant, Company);
        var foreign = CaseOf(OtherTenant, Company);
        Assert.Equal(
            OrderRegistrationIssue.ProformaFromAnotherCompany,
            Refused(caseOverride: importCase, proformaOverride: ProformaOf(foreign, OtherTenant, Company)));
    }

    [Fact]
    public void AProformaOfAnotherCaseOfTheSameCompanyIsRefused()
    {
        var importCase = CaseOf(Tenant, Company);
        Assert.True(ImportCase.TryCreate(
            new Guid("33333333-3333-4333-8333-333333333399"), Tenant, Company, "1405-022", 1, 5, null, Requester,
            new DateTime(2026, 11, 19, 6, 0, 0, DateTimeKind.Utc), out var otherCase, out _));

        Assert.Equal(
            OrderRegistrationIssue.ProformaNotInImportCase,
            Refused(caseOverride: importCase, proformaOverride: ProformaOf(otherCase!, Tenant, Company)));
    }

    [Fact]
    public void TheRegistrationsOwnTenantAndCompanyMustMatchTheCase()
    {
        Assert.Equal(OrderRegistrationIssue.ImportCaseFromAnotherCompany, Refused(company: OtherCompany));
        Assert.Equal(OrderRegistrationIssue.ImportCaseFromAnotherCompany, Refused(tenant: OtherTenant));
    }

    [Fact]
    public void ATenantAndCompanyThatAreEmptyAreRefused()
    {
        Assert.Equal(OrderRegistrationIssue.TenantMissing, Refused(tenant: Guid.Empty));
        Assert.Equal(OrderRegistrationIssue.CompanyMissing, Refused(company: Guid.Empty));
    }

    [Fact]
    public void MissingIdCaseAndProformaAreRefused()
    {
        Assert.Equal(OrderRegistrationIssue.IdMissing, Refused(id: Guid.Empty));
        Assert.Equal(OrderRegistrationIssue.ImportCaseMissing, Refused(nullCase: true));
        Assert.Equal(OrderRegistrationIssue.ProformaMissing, Refused(nullProforma: true));
    }

    // ---- expired Proforma (D-123 item 3) ----

    [Fact]
    public void AnExpiredProformaWithoutSecondApprovalIsRefused() =>
        Assert.Equal(OrderRegistrationIssue.ExpiredProformaRequiresSecondApproval, Refused(validUntil: ExpiredDate, reason: "فروشنده تأیید کرد"));

    [Fact]
    public void AnExpiredProformaWithApprovalButNoReasonIsRefused()
    {
        var approval = Approval(Requester, Approver);
        Assert.Equal(OrderRegistrationIssue.ExpiredProformaReasonMissing, Refused(validUntil: ExpiredDate, approval: approval, reason: "  "));
        Assert.Equal(OrderRegistrationIssue.ExpiredProformaReasonMissing, Refused(validUntil: ExpiredDate, approval: approval, reason: null));
    }

    [Fact]
    public void AnApprovalForAnotherRequesterDoesNotCoverTheRegistration()
    {
        var approval = Approval(Guid.NewGuid(), Approver);
        Assert.Equal(OrderRegistrationIssue.ApprovalRequesterMismatch, Refused(validUntil: ExpiredDate, approval: approval, reason: "دلیل"));
    }

    [Fact]
    public void TheApproverCannotBeTheRequester()
    {
        Assert.False(TradeSecondApproval.TryCreate(Requester, Requester, out _, out _));
    }

    [Fact]
    public void AnExpiredProformaWithApprovalAndReasonIsRegisteredAndTheBasisIsRecorded()
    {
        var (registration, importCase, _) = Register(ExpiredDate, Approval(Requester, Approver), "  فروشنده مهلت را تأیید کرد  ");

        Assert.Equal(ProformaOrderRegistrationBasis.ExpiredWithSecondApproval, registration.Basis);
        Assert.Equal(Approver, registration.ExpiredProformaApprovedByUserId);
        Assert.Equal("فروشنده مهلت را تأیید کرد", registration.ExpiredProformaReason);
        Assert.True(importCase.AreItemsLocked);
    }

    [Fact]
    public void AValidProformaIgnoresAnApprovalAndReasonAndRecordsNone()
    {
        var (registration, _, _) = Register(ValidDate, Approval(Requester, Approver), "unused");

        Assert.Equal(ProformaOrderRegistrationBasis.Valid, registration.Basis);
        Assert.Null(registration.ExpiredProformaApprovedByUserId);
        Assert.Null(registration.ExpiredProformaReason);
    }

    [Fact]
    public void AnExpiredReasonLongerThanTheLimitIsRefused()
    {
        var approval = Approval(Requester, Approver);
        Assert.Equal(
            OrderRegistrationIssue.ExpiredProformaReasonTooLong,
            Refused(validUntil: ExpiredDate, approval: approval, reason: new string('x', OrderRegistration.MaxReasonLength + 1)));
    }

    [Fact]
    public void TheTehranMidnightBoundaryDecidesWhetherTheProformaIsExpired()
    {
        // 2026-11-23 20:29:59 UTC is still 23:59:59 on 2026-11-23 in Tehran; 20:30:00 UTC is already 2026-11-24.
        var lastSecond = new DateTime(2026, 11, 23, 20, 29, 59, DateTimeKind.Utc);
        var midnight = new DateTime(2026, 11, 23, 20, 30, 0, DateTimeKind.Utc);
        var date = new DateOnly(2026, 11, 23);

        Assert.Equal(OrderRegistrationIssue.ExpiredProformaRequiresSecondApproval, Refused(validUntil: date, at: midnight));
        var importCase = CaseOf(Tenant, Company);
        Assert.True(OrderRegistration.TryCreate(
            RegistrationId, Tenant, Company, importCase, ProformaOf(importCase, Tenant, Company, validUntil: date), "OR-5", new Ledger(), 1, [], null, null,
            Requester, lastSecond, out var registration, out _));
        Assert.Equal(ProformaOrderRegistrationBasis.Valid, registration!.Basis);
    }

    // ---- actor, time, failed attempts leave the case untouched ----

    [Fact]
    public void AMissingActorAndANonUtcTimeAreRefused()
    {
        Assert.Equal(OrderRegistrationIssue.ActorMissing, Refused(actor: Guid.Empty));
        Assert.Equal(OrderRegistrationIssue.TimeNotUtc, Refused(at: new DateTime(2026, 11, 24, 8, 0, 0, DateTimeKind.Local)));
        Assert.Equal(OrderRegistrationIssue.TimeNotUtc, Refused(at: new DateTime(2026, 11, 24, 8, 0, 0, DateTimeKind.Unspecified)));
    }

    [Fact]
    public void ARefusedRegistrationNeverLocksTheCaseItems()
    {
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase, Tenant, Company, validUntil: ExpiredDate);

        Refused(caseOverride: importCase, proformaOverride: proforma);

        Assert.False(importCase.AreItemsLocked);
        Assert.Null(importCase.ItemsLockedByOrderRegistrationId);
    }

    [Fact]
    public void ASecondRegistrationInACapOfOneIsRefusedAndTheFirstLockIsKept()
    {
        var (first, importCase, _) = Register();
        var second = ProformaOf(importCase, Tenant, Company, new Guid("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"));

        var issue = Refused(
            caseOverride: importCase, proformaOverride: second, id: new Guid("cccccccc-cccc-4ccc-8ccc-cccccccccccc"), number: "OR-2",
            registrations: [first]);

        Assert.Equal(OrderRegistrationIssue.CurrentRegistrationCapReached, issue);
        Assert.Equal(first.Id, importCase.ItemsLockedByOrderRegistrationId);
    }

    [Fact]
    public void AMissingCapOrMissingCaseRegistrationsFailClosedAndNeverLock()
    {
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase, Tenant, Company);

        Assert.Equal(OrderRegistrationIssue.CurrentRegistrationCapUnavailable, Refused(caseOverride: importCase, proformaOverride: proforma, cap: null));
        Assert.Equal(OrderRegistrationIssue.CurrentRegistrationCapUnavailable, Refused(caseOverride: importCase, proformaOverride: proforma, cap: -1));
        Assert.False(importCase.AreItemsLocked);
    }

    // ---- amendments ----

    [Fact]
    public void AnAmendmentKeepsTheNumberAndAppendsToTheHistoryInOrder()
    {
        var (registration, _, _) = Register();
        var later = Now.AddDays(1);

        Assert.Equal(OrderRegistrationIssue.None, registration.Amend("  تغییر تاریخ ثبت  ", "  اصلاح مطابق نامهٔ وزارتخانه ", Approver, later));
        Assert.Equal(OrderRegistrationIssue.None, registration.Amend("تغییر دوم", "دلیل دوم", Requester, later.AddHours(1)));

        Assert.Equal("OR-9001", registration.Number.Display);
        Assert.Equal(OrderRegistrationStatus.Registered, registration.Status);
        Assert.Collection(
            registration.Amendments,
            first =>
            {
                Assert.Equal(1, first.AmendmentNumber);
                Assert.Equal("تغییر تاریخ ثبت", first.Summary);
                Assert.Equal("اصلاح مطابق نامهٔ وزارتخانه", first.Reason);
                Assert.Equal(Approver, first.AmendedByUserId);
                Assert.Equal(later, first.AmendedAtUtc);
            },
            second => Assert.Equal(2, second.AmendmentNumber));
    }

    [Fact]
    public void AnAmendmentKeepsTheCaseLock()
    {
        var (registration, importCase, _) = Register();
        registration.Amend("x", "y", Requester, Now.AddDays(1));

        Assert.True(importCase.AreItemsLocked);
        Assert.Equal(registration.Id, importCase.ItemsLockedByOrderRegistrationId);
    }

    [Theory]
    [InlineData(null, "r", OrderRegistrationIssue.SummaryMissing)]
    [InlineData("  ", "r", OrderRegistrationIssue.SummaryMissing)]
    [InlineData("s", null, OrderRegistrationIssue.ReasonMissing)]
    [InlineData("s", "  ", OrderRegistrationIssue.ReasonMissing)]
    public void AnAmendmentNeedsASummaryAndAReason(string? summary, string? reason, OrderRegistrationIssue expected)
    {
        var (registration, _, _) = Register();

        Assert.Equal(expected, registration.Amend(summary, reason, Requester, Now.AddDays(1)));
        Assert.Empty(registration.Amendments);
    }

    [Fact]
    public void AnAmendmentAtTheLimitsIsAcceptedAndOverTheLimitsIsRefused()
    {
        var (registration, _, _) = Register();
        var later = Now.AddDays(1);

        Assert.Equal(
            OrderRegistrationIssue.None,
            registration.Amend(new string('s', OrderRegistration.MaxSummaryLength), new string('r', OrderRegistration.MaxReasonLength), Requester, later));
        Assert.Equal(OrderRegistrationIssue.SummaryTooLong, registration.Amend(new string('s', OrderRegistration.MaxSummaryLength + 1), "r", Requester, later));
        Assert.Equal(OrderRegistrationIssue.ReasonTooLong, registration.Amend("s", new string('r', OrderRegistration.MaxReasonLength + 1), Requester, later));
        Assert.Single(registration.Amendments);
    }

    [Fact]
    public void AnAmendmentNeedsAnActorAndAUtcTime()
    {
        var (registration, _, _) = Register();

        Assert.Equal(OrderRegistrationIssue.ActorMissing, registration.Amend("s", "r", Guid.Empty, Now));
        Assert.Equal(OrderRegistrationIssue.TimeNotUtc, registration.Amend("s", "r", Requester, DateTime.SpecifyKind(Now, DateTimeKind.Local)));
        Assert.Empty(registration.Amendments);
    }

    [Fact]
    public void ARefusedAmendmentLeavesTheEarlierHistoryUnchanged()
    {
        var (registration, _, _) = Register();
        registration.Amend("s", "r", Requester, Now.AddDays(1));
        var before = registration.Amendments.ToArray();

        registration.Amend(null, "r", Requester, Now.AddDays(2));

        Assert.Equal(before, registration.Amendments);
    }

    [Fact]
    public void TheNumberAndTheLinksCannotBeChangedThroughThePublicSurface()
    {
        var type = typeof(OrderRegistration);
        foreach (var name in new[] { "Number", "ProformaId", "ImportCaseId", "TenantId", "CompanyId", "Id" })
        {
            var property = type.GetProperty(name)!;
            Assert.True(property.SetMethod is null || !property.SetMethod.IsPublic, name);
        }

        Assert.DoesNotContain(type.GetMethods(), method => method.IsPublic && !method.IsSpecialName && method.Name.StartsWith("Set", StringComparison.Ordinal));
        Assert.All(typeof(OrderRegistrationAmendment).GetProperties(), property => Assert.True(property.SetMethod is null || !property.SetMethod.IsPublic));
        Assert.Empty(typeof(OrderRegistrationAmendment).GetConstructors());
    }

    // ---- cancellation ----

    [Fact]
    public void CancellingRecordsTheReasonTheActorAndTheTimeAndKeepsTheHistory()
    {
        var (registration, importCase, _) = Register();
        registration.Amend("s", "r", Requester, Now.AddDays(1));
        var at = Now.AddDays(2);

        Assert.Equal(OrderRegistrationIssue.None, registration.Cancel("  ثبت اشتباه  ", Approver, at));

        Assert.Equal(OrderRegistrationStatus.Cancelled, registration.Status);
        Assert.Equal("ثبت اشتباه", registration.CancellationReason);
        Assert.Equal(Approver, registration.CancelledByUserId);
        Assert.Equal(at, registration.CancelledAtUtc);
        Assert.Single(registration.Amendments);
        Assert.Equal("OR-9001", registration.Number.Display);
        // Whether a cancellation unlocks the items is not decided: the lock is untouched.
        Assert.True(importCase.AreItemsLocked);
    }

    [Fact]
    public void ACancelledRegistrationCannotBeAmendedOrCancelledAgain()
    {
        var (registration, _, _) = Register();
        registration.Cancel("r", Requester, Now.AddDays(1));

        Assert.Equal(OrderRegistrationIssue.RegistrationCancelled, registration.Amend("s", "r", Requester, Now.AddDays(2)));
        Assert.Equal(OrderRegistrationIssue.RegistrationCancelled, registration.Cancel("again", Approver, Now.AddDays(3)));
        Assert.Empty(registration.Amendments);
        Assert.Equal("r", registration.CancellationReason);
        Assert.Equal(Requester, registration.CancelledByUserId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void CancellingNeedsAReason(string? reason)
    {
        var (registration, _, _) = Register();

        Assert.Equal(OrderRegistrationIssue.ReasonMissing, registration.Cancel(reason, Requester, Now.AddDays(1)));
        Assert.Equal(OrderRegistrationStatus.Registered, registration.Status);
    }

    [Fact]
    public void CancellingChecksTheReasonLengthTheActorAndTheTime()
    {
        var (registration, _, _) = Register();

        Assert.Equal(OrderRegistrationIssue.ReasonTooLong, registration.Cancel(new string('r', OrderRegistration.MaxReasonLength + 1), Requester, Now));
        Assert.Equal(OrderRegistrationIssue.ActorMissing, registration.Cancel("r", Guid.Empty, Now));
        Assert.Equal(OrderRegistrationIssue.TimeNotUtc, registration.Cancel("r", Requester, DateTime.SpecifyKind(Now, DateTimeKind.Local)));
        Assert.Equal(OrderRegistrationStatus.Registered, registration.Status);
        Assert.Null(registration.CancelledAtUtc);
    }

    // ---- layering ----

    [Fact]
    public void TheDomainDoesNotReferenceTheApplicationLayer()
    {
        var referenced = typeof(OrderRegistration).Assembly.GetReferencedAssemblies().Select(name => name.Name);
        Assert.DoesNotContain(referenced, name => name!.Contains("Trade.Application", StringComparison.Ordinal) || name.Contains("EntityFramework", StringComparison.Ordinal));
    }
}
