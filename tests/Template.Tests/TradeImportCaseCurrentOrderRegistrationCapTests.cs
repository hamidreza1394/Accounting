using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.OrderRegistrations;
using Faranou.Modules.Trade.Domain.Proformas;
using Faranou.Modules.Trade.Domain.Units;
using Xunit;

namespace Template.Tests;

/// <summary>
/// The cap on current order registrations of one ImportCase (D-086 items 1 and 4.1, D-123 item 11). Pure and schema-free:
/// reading the cap from the case's profile version and loading the registrations of the case belong to the future Persistence
/// (NotRun until then). How expired or closed registrations count, and re-registration after a cancellation, are not decided.
/// </summary>
public sealed class TradeImportCaseCurrentOrderRegistrationCapTests
{
    private static readonly Guid Tenant = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Company = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid OtherTenant = new("99999999-9999-4999-8999-999999999999");
    private static readonly Guid OtherCompany = new("88888888-8888-4888-8888-888888888888");
    private static readonly Guid Actor = new("44444444-4444-4444-8444-444444444444");
    private static readonly DateTime Now = new(2026, 11, 24, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly ValidDate = new(2026, 12, 24);
    private static int sequence;

    private sealed class Ledger : IOrderRegistrationLedger
    {
        public HashSet<Guid> Proformas { get; } = [];

        public HashSet<string> Numbers { get; } = [];

        public bool HasRegistrationForProforma(Guid proformaId) => Proformas.Contains(proformaId);

        public bool IsNumberUsed(TradeDocumentNumber number) => Numbers.Contains(number.Normalized);
    }

    private static Guid NextId(int block) => new($"{block:x8}-0000-4000-8000-{Interlocked.Increment(ref sequence):x12}");

    private static ImportCase CaseOf(Guid tenant, Guid company, string number = "1405-021")
    {
        Assert.True(ImportCase.TryCreate(NextId(1), tenant, company, number, 1, 5, null, Actor, Now.AddDays(-5), out var importCase, out _));
        return importCase!;
    }

    private static Proforma ProformaOf(ImportCase importCase)
    {
        Assert.True(ProformaSeller.TryCreate(NextId(2), importCase.TenantId, importCase.CompanyId, out var seller, out _));
        Assert.True(TradeUnitConversion.TryCreate("TON", "KG", 1000m, new(3, TradeRoundingMode.HalfUp), out var conversion, out _));
        Assert.True(conversion.TryConvert(10m, out var quantity, out _));
        Assert.True(PaymentPlanCalculator.TryBuild(
            "USD", 5000m, [new PaymentPlanStageInput("TT", 30m, null), new PaymentPlanStageInput("LC", 70m, null)], null, out var plan, out _));
        var terms = new ProformaCommercialTerms("USD", "CFR", [new ProformaLineTerms("10059010", "ذرت دامی", quantity, 500m)], plan!);
        Assert.True(Proforma.TryCreate(
            NextId(3), importCase.TenantId, importCase.CompanyId, importCase, $"PI-{Interlocked.Increment(ref sequence)}", seller, NextId(9), ValidDate, terms,
            CompanyIncotermPolicy.CatalogDefault, 3, Actor, Now.AddDays(-4), out var proforma, out _));
        Assert.Equal(ProformaIssue.None, proforma!.FinalizeRevision(Actor, Now.AddDays(-3)));
        return proforma!;
    }

    /// <summary>A registration of <paramref name="importCase" /> made through the aggregate; <paramref name="cancelled" /> cancels it.</summary>
    private static OrderRegistration RegistrationOf(ImportCase importCase, bool cancelled = false)
    {
        Assert.True(OrderRegistration.TryCreate(
            NextId(4), importCase.TenantId, importCase.CompanyId, importCase, ProformaOf(importCase),
            $"OR-{Interlocked.Increment(ref sequence)}", new Ledger(), 99, [], null, null, Actor, Now, out var registration, out var issue));
        Assert.Equal(OrderRegistrationIssue.None, issue);
        if (cancelled)
        {
            Assert.Equal(OrderRegistrationIssue.None, registration!.Cancel("ثبت اشتباه", Actor, Now.AddDays(1)));
        }

        return registration!;
    }

    private static CurrentOrderRegistrationCapIssue Admit(ImportCase? importCase, int? cap, IEnumerable<OrderRegistration>? registrations)
    {
        var admitted = ImportCaseCurrentOrderRegistrationCap.TryAdmitOneMore(importCase, cap, registrations, out var issue);
        Assert.Equal(issue == CurrentOrderRegistrationCapIssue.None, admitted);
        return issue;
    }

    // ---- a cap of one: the current activity ----

    [Fact]
    public void ACapOfOneAdmitsTheFirstRegistration() =>
        Assert.Equal(CurrentOrderRegistrationCapIssue.None, Admit(CaseOf(Tenant, Company), 1, []));

    [Fact]
    public void ACapOfOneRefusesASecondCurrentRegistration()
    {
        var importCase = CaseOf(Tenant, Company);
        Assert.Equal(CurrentOrderRegistrationCapIssue.CapReached, Admit(importCase, 1, [RegistrationOf(importCase)]));
    }

    [Fact]
    public void ACancelledRegistrationIsNotCurrentSoItDoesNotFillTheCap()
    {
        var importCase = CaseOf(Tenant, Company);
        var cancelled = RegistrationOf(importCase, cancelled: true);

        Assert.False(ImportCaseCurrentOrderRegistrationCap.IsCurrent(cancelled));
        Assert.Equal(CurrentOrderRegistrationCapIssue.None, Admit(importCase, 1, [cancelled]));
    }

    [Fact]
    public void OnlyTheNonCancelledRegistrationsAreCounted()
    {
        var importCase = CaseOf(Tenant, Company);
        var registrations = new[] { RegistrationOf(importCase, cancelled: true), RegistrationOf(importCase), RegistrationOf(importCase, cancelled: true) };

        Assert.Equal(CurrentOrderRegistrationCapIssue.CapReached, Admit(importCase, 1, registrations));
        Assert.Equal(CurrentOrderRegistrationCapIssue.None, Admit(importCase, 2, registrations));
    }

    // ---- a cap above one: other activities (D-086 item 4.1) ----

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(5, 4)]
    public void ACapAboveOneAdmitsUntilTheCountReachesIt(int cap, int current)
    {
        var importCase = CaseOf(Tenant, Company);
        var registrations = Enumerable.Range(0, current).Select(_ => RegistrationOf(importCase)).ToList();

        Assert.Equal(CurrentOrderRegistrationCapIssue.None, Admit(importCase, cap, registrations));
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(2, 4)] // a lowered profile left the case above the cap: never admit more
    public void ReachingOrExceedingTheCapIsRefused(int cap, int current)
    {
        var importCase = CaseOf(Tenant, Company);
        var registrations = Enumerable.Range(0, current).Select(_ => RegistrationOf(importCase)).ToList();

        Assert.Equal(CurrentOrderRegistrationCapIssue.CapReached, Admit(importCase, cap, registrations));
    }

    [Fact]
    public void ACapOfZeroAdmitsNothing()
    {
        Assert.Equal(CurrentOrderRegistrationCapIssue.CapReached, Admit(CaseOf(Tenant, Company), 0, []));
    }

    [Fact]
    public void ThePolicyHasNoUpperBoundSoAHugeCapIsJustAnotherCap()
    {
        Assert.Equal(CurrentOrderRegistrationCapIssue.None, Admit(CaseOf(Tenant, Company), int.MaxValue, []));
    }

    // ---- fail closed ----

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void AnUnknownCapFailsClosedAndNoDefaultIsGuessed(int? cap) =>
        Assert.Equal(CurrentOrderRegistrationCapIssue.CapUnavailable, Admit(CaseOf(Tenant, Company), cap, []));

    [Fact]
    public void AnUnknownCapIsReportedBeforeMissingRegistrations() =>
        Assert.Equal(CurrentOrderRegistrationCapIssue.CapUnavailable, Admit(CaseOf(Tenant, Company), null, null));

    [Fact]
    public void MissingRegistrationsFailClosedEvenWithAGenerousCap() =>
        Assert.Equal(CurrentOrderRegistrationCapIssue.RegistrationsUnavailable, Admit(CaseOf(Tenant, Company), 10, null));

    [Fact]
    public void AMissingEntryInTheListFailsClosedInsteadOfBeingSkipped()
    {
        var importCase = CaseOf(Tenant, Company);
        Assert.Equal(CurrentOrderRegistrationCapIssue.RegistrationsUnavailable, Admit(importCase, 10, [RegistrationOf(importCase), null!]));
    }

    [Fact]
    public void AMissingImportCaseIsRefused() =>
        Assert.Equal(CurrentOrderRegistrationCapIssue.ImportCaseMissing, Admit(null, 1, []));

    // ---- tenant and company ----

    [Fact]
    public void ARegistrationOfAnotherCompanyIsRefusedNotCounted()
    {
        var importCase = CaseOf(Tenant, Company);
        var foreign = RegistrationOf(CaseOf(Tenant, OtherCompany));

        Assert.Equal(CurrentOrderRegistrationCapIssue.RegistrationFromAnotherCompany, Admit(importCase, 5, [foreign]));
    }

    [Fact]
    public void ARegistrationOfAnotherTenantIsRefusedNotCounted()
    {
        var importCase = CaseOf(Tenant, Company);
        var foreign = RegistrationOf(CaseOf(OtherTenant, Company));

        Assert.Equal(CurrentOrderRegistrationCapIssue.RegistrationFromAnotherCompany, Admit(importCase, 5, [foreign]));
    }

    [Fact]
    public void ACancelledRegistrationOfAnotherCompanyIsStillRefusedNotSilentlySkipped()
    {
        var importCase = CaseOf(Tenant, Company);
        var foreign = RegistrationOf(CaseOf(Tenant, OtherCompany), cancelled: true);

        Assert.Equal(CurrentOrderRegistrationCapIssue.RegistrationFromAnotherCompany, Admit(importCase, 5, [foreign]));
    }

    [Fact]
    public void ARegistrationOfAnotherCaseOfTheSameCompanyIsRefused()
    {
        var importCase = CaseOf(Tenant, Company, "1405-021");
        var other = RegistrationOf(CaseOf(Tenant, Company, "1405-022"));

        Assert.Equal(CurrentOrderRegistrationCapIssue.RegistrationOfAnotherCase, Admit(importCase, 5, [other]));
    }

    [Fact]
    public void AForeignRegistrationCannotHideBehindAFullCapOfTheCase()
    {
        var importCase = CaseOf(Tenant, Company);
        var own = RegistrationOf(importCase);
        var foreign = RegistrationOf(CaseOf(Tenant, OtherCompany));

        // The mix is reported as a store fault, not as "cap reached" and not as admitted.
        Assert.Equal(CurrentOrderRegistrationCapIssue.RegistrationFromAnotherCompany, Admit(importCase, 1, [own, foreign]));
        Assert.Equal(CurrentOrderRegistrationCapIssue.RegistrationFromAnotherCompany, Admit(importCase, 5, [own, foreign]));
    }

    [Fact]
    public void TwoCompaniesWithTheSameRegistrationCountHaveIndependentCaps()
    {
        var caseA = CaseOf(Tenant, Company);
        var caseB = CaseOf(Tenant, OtherCompany);
        var inA = RegistrationOf(caseA);

        Assert.Equal(CurrentOrderRegistrationCapIssue.CapReached, Admit(caseA, 1, [inA]));
        Assert.Equal(CurrentOrderRegistrationCapIssue.None, Admit(caseB, 1, []));
    }

    // ---- through the aggregate ----

    [Fact]
    public void TheAggregateRefusesASecondRegistrationInACapOfOneAndKeepsTheFirstLock()
    {
        var importCase = CaseOf(Tenant, Company);
        var first = RegistrationOf(importCase);
        var lockedAt = importCase.ItemsLockedAtUtc;

        Assert.False(OrderRegistration.TryCreate(
            NextId(5), Tenant, Company, importCase, ProformaOf(importCase), "OR-NEW", new Ledger(), 1, [first], null, null, Actor,
            Now.AddHours(1), out var second, out var issue));

        Assert.Null(second);
        Assert.Equal(OrderRegistrationIssue.CurrentRegistrationCapReached, issue);
        Assert.Equal(first.Id, importCase.ItemsLockedByOrderRegistrationId);
        Assert.Equal(lockedAt, importCase.ItemsLockedAtUtc);
    }

    [Fact]
    public void TheAggregateAdmitsASecondRegistrationInACapOfTwoAndTheFirstLockStays()
    {
        var importCase = CaseOf(Tenant, Company);
        var first = RegistrationOf(importCase);

        Assert.True(OrderRegistration.TryCreate(
            NextId(5), Tenant, Company, importCase, ProformaOf(importCase), "OR-SECOND", new Ledger(), 2, [first], null, null, Actor,
            Now.AddHours(1), out var second, out var issue));

        Assert.Equal(OrderRegistrationIssue.None, issue);
        Assert.NotEqual(first.Id, second!.Id);
        Assert.Equal(first.Id, importCase.ItemsLockedByOrderRegistrationId);
    }

    [Fact]
    public void TheAggregateMapsEveryFailClosedCapIssueAndNeverLocks()
    {
        var importCase = CaseOf(Tenant, Company);
        var foreign = RegistrationOf(CaseOf(Tenant, OtherCompany));
        var otherCase = RegistrationOf(CaseOf(Tenant, Company, "1405-099"));

        OrderRegistrationIssue Create(int? cap, IEnumerable<OrderRegistration>? registrations)
        {
            Assert.False(OrderRegistration.TryCreate(
                NextId(5), Tenant, Company, importCase, ProformaOf(importCase), "OR-X", new Ledger(), cap, registrations, null, null, Actor,
                Now, out _, out var issue));
            return issue;
        }

        Assert.Equal(OrderRegistrationIssue.CurrentRegistrationCapUnavailable, Create(null, []));
        Assert.Equal(OrderRegistrationIssue.CaseRegistrationsUnavailable, Create(1, null));
        Assert.Equal(OrderRegistrationIssue.CaseRegistrationFromAnotherCompany, Create(1, [foreign]));
        Assert.Equal(OrderRegistrationIssue.CaseRegistrationOfAnotherCase, Create(1, [otherCase]));
        Assert.False(importCase.AreItemsLocked);
    }

    // ---- cancelled numbers are never reused ----

    // D-080 P-1 (Accepted): after a cancellation the re-registration goes to a NEW ImportCase. The cap alone would admit one
    // (a cancelled registration is not current), so the aggregate refuses it for the case that holds the cancelled one.
    [Fact]
    public void ACaseWithACancelledRegistrationRefusesAnOrdinaryRegistrationEvenThoughTheCapHasRoom()
    {
        var importCase = CaseOf(Tenant, Company);
        var cancelled = RegistrationOf(importCase, cancelled: true);
        Assert.Equal(CurrentOrderRegistrationCapIssue.None, Admit(importCase, 1, [cancelled]));

        Assert.False(OrderRegistration.TryCreate(
            NextId(5), Tenant, Company, importCase, ProformaOf(importCase), "OR-FRESH", new Ledger(), 1, [cancelled], null, null, Actor,
            Now.AddHours(1), out var registration, out var issue));

        Assert.Null(registration);
        Assert.Equal(OrderRegistrationIssue.CaseHasCancelledRegistration, issue);
    }

    [Fact]
    public void TheCancelledRegistrationRuleAlsoHoldsForACapAboveOneUntilTheOwnerDecides()
    {
        var importCase = CaseOf(Tenant, Company);
        var live = RegistrationOf(importCase);
        var cancelled = RegistrationOf(importCase, cancelled: true);

        Assert.False(OrderRegistration.TryCreate(
            NextId(5), Tenant, Company, importCase, ProformaOf(importCase), "OR-NEXT", new Ledger(), 5, [live, cancelled], null, null, Actor,
            Now.AddHours(1), out _, out var issue));

        Assert.Equal(OrderRegistrationIssue.CaseHasCancelledRegistration, issue);
    }

    [Fact]
    public void ANumberOfACancelledRegistrationStaysReservedByTheLedger()
    {
        var importCase = CaseOf(Tenant, Company);
        var cancelled = RegistrationOf(importCase, cancelled: true);
        var otherCase = CaseOf(Tenant, Company, "1405-077");
        var ledger = new Ledger();
        ledger.Numbers.Add(cancelled.Number.Normalized);

        Assert.False(OrderRegistration.TryCreate(
            NextId(5), Tenant, Company, otherCase, ProformaOf(otherCase), cancelled.Number.Display, ledger, 1, [], null, null, Actor,
            Now.AddHours(1), out _, out var issue));
        Assert.Equal(OrderRegistrationIssue.NumberAlreadyUsed, issue);
    }

    // ---- shared rule and structure ----

    [Fact]
    public void BothCapsShareOneRuleAndAgreeOnEveryCombination()
    {
        int?[] caps = [null, -1, 0, 1, 2, 5];
        int?[] counts = [null, -1, 0, 1, 2, 5, 6];
        foreach (var cap in caps)
        {
            foreach (var count in counts)
            {
                var shared = CurrentCountCap.EvaluateOneMore(cap, count);
                ImportCaseCurrentProformaCap.TryAdmitOneMore(cap, count, out var proformaIssue);
                Assert.Equal(shared.ToString(), proformaIssue is CurrentProformaCapIssue.None ? nameof(CurrentCountCapDecision.Admitted) : proformaIssue.ToString());
            }
        }
    }

    [Fact]
    public void ThePolicyIsAStaticPureTypeAndItsNullGuardIsExplicit()
    {
        var type = typeof(ImportCaseCurrentOrderRegistrationCap);
        Assert.True(type.IsAbstract && type.IsSealed);
        Assert.Empty(type.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public));
        Assert.Throws<ArgumentNullException>(() => ImportCaseCurrentOrderRegistrationCap.IsCurrent(null!));
    }
}
