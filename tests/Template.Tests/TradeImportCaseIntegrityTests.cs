using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.OrderRegistrations;
using Faranou.Modules.Trade.Domain.Proformas;
using Xunit;
using static Template.Tests.TradeDomainTestData;

namespace Template.Tests;

/// <summary>
/// The read-only consistency check of one ImportCase with its Proformas and order registrations. Pure and schema-free: it
/// exists for the moment the future store loads the three together. Case status rules (OD-001..OD-004) and the current-Proforma
/// cap (A-1) are not part of it.
/// </summary>
public sealed class TradeImportCaseIntegrityTests
{
    private static readonly Guid SharedCaseId = new("33333333-3333-4333-8333-333333333333");

    private static IReadOnlyList<ImportCaseIntegrityIssue> Verify(ImportCase? importCase, IEnumerable<Proforma>? proformas, IEnumerable<OrderRegistration>? registrations) =>
        ImportCaseIntegrity.Verify(importCase, proformas, registrations);

    // ---- consistent states ----

    [Fact]
    public void AnEmptyCaseIsConsistent() =>
        Assert.Empty(Verify(CaseOf(Tenant, Company), [], []));

    [Fact]
    public void AProformaWithoutARegistrationLeavesTheCaseUnlockedAndConsistent()
    {
        var importCase = CaseOf(Tenant, Company);
        Assert.Empty(Verify(importCase, [ProformaOf(importCase)], []));
    }

    [Fact]
    public void ARegisteredCaseWithItsLockIsConsistent()
    {
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase);
        var registration = RegistrationOf(importCase, proforma);

        Assert.Empty(Verify(importCase, [proforma], [registration]));
    }

    [Fact]
    public void ACancelledRegistrationKeepsTheCaseConsistentBecauseTheLockStays()
    {
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase);
        var registration = RegistrationOf(importCase, proforma);
        Assert.Equal(OrderRegistrationIssue.None, registration.Cancel("ثبت اشتباه", Actor, Now.AddDays(1)));

        Assert.Empty(Verify(importCase, [proforma], [registration]));
    }

    [Fact]
    public void ACaseAboveItsCapIsNotCorruptBecauseALoweredProfileMayCauseIt()
    {
        var importCase = CaseOf(Tenant, Company);
        var first = ProformaOf(importCase);
        var second = ProformaOf(importCase);

        Assert.Empty(Verify(importCase, [first, second], [RegistrationOf(importCase, first), RegistrationOf(importCase, second, at: Now.AddHours(1))]));
    }

    [Fact]
    public void AReplacementCaseIsCheckedOnItsOwnAndStaysConsistent()
    {
        var oldCase = CaseOf(Tenant, Company);
        var oldProforma = ProformaOf(oldCase);
        var cancelled = RegistrationOf(oldCase, oldProforma);
        cancelled.Cancel("ثبت اشتباه", Actor, Now.AddDays(1));
        Assert.True(ImportCase.TryCreateReplacement(
            oldCase, "ابطال", "نامه ۱", NextId(1), Tenant, Company, "1405-022", 1, 5, null, Actor, Now.AddDays(2), out var newCase, out _));
        var newProforma = ProformaOf(newCase!);
        var replacement = RegistrationOf(newCase!, newProforma, at: Now.AddDays(3));

        Assert.Empty(Verify(oldCase, [oldProforma], [cancelled]));
        Assert.Empty(Verify(newCase, [newProforma], [replacement]));
    }

    // ---- missing inputs fail closed ----

    [Fact]
    public void MissingInputsAreReportedAndNothingIsVouchedFor()
    {
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase);
        var expected = new[] { ImportCaseIntegrityIssue.InputsMissing };

        Assert.Equal(expected, Verify(null, [], []));
        Assert.Equal(expected, Verify(importCase, null, []));
        Assert.Equal(expected, Verify(importCase, [], null));
        Assert.Equal(expected, Verify(importCase, [proforma, null!], []));
        Assert.Equal(expected, Verify(importCase, [proforma], [null!]));
    }

    // ---- tenant and company ----

    [Fact]
    public void AProformaOfAnotherCompanyOrTenantIsReported()
    {
        var importCase = CaseOf(Tenant, Company);
        var foreignCompanyCase = CaseOf(Tenant, OtherCompany);
        var foreignTenantCase = CaseOf(OtherTenant, Company);

        Assert.Contains(ImportCaseIntegrityIssue.ProformaFromAnotherCompany, Verify(importCase, [ProformaOf(foreignCompanyCase)], []));
        Assert.Contains(ImportCaseIntegrityIssue.ProformaFromAnotherCompany, Verify(importCase, [ProformaOf(foreignTenantCase)], []));
    }

    [Fact]
    public void ARegistrationOfAnotherCompanyOrTenantIsReported()
    {
        var importCase = CaseOf(Tenant, Company);
        var foreignCompanyCase = CaseOf(Tenant, OtherCompany);
        var foreignTenantCase = CaseOf(OtherTenant, Company);
        var foreignCompany = RegistrationOf(foreignCompanyCase, ProformaOf(foreignCompanyCase));
        var foreignTenant = RegistrationOf(foreignTenantCase, ProformaOf(foreignTenantCase));

        Assert.Contains(ImportCaseIntegrityIssue.RegistrationFromAnotherCompany, Verify(importCase, [], [foreignCompany]));
        Assert.Contains(ImportCaseIntegrityIssue.RegistrationFromAnotherCompany, Verify(importCase, [], [foreignTenant]));
    }

    [Fact]
    public void AProformaAndARegistrationOfAnotherCaseOfTheSameCompanyAreReported()
    {
        var importCase = CaseOf(Tenant, Company, "1405-021");
        var other = CaseOf(Tenant, Company, "1405-022");
        var otherProforma = ProformaOf(other);
        var otherRegistration = RegistrationOf(other, otherProforma);

        var issues = Verify(importCase, [otherProforma], [otherRegistration]);

        Assert.Contains(ImportCaseIntegrityIssue.ProformaOfAnotherCase, issues);
        Assert.Contains(ImportCaseIntegrityIssue.RegistrationOfAnotherCase, issues);
        Assert.DoesNotContain(ImportCaseIntegrityIssue.ProformaFromAnotherCompany, issues);
    }

    // ---- one-to-one and numbers ----

    [Fact]
    public void ARegistrationWhoseProformaIsNotAmongTheCaseProformasIsReported()
    {
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase);
        var registration = RegistrationOf(importCase, proforma);

        Assert.Contains(ImportCaseIntegrityIssue.RegistrationProformaNotInCase, Verify(importCase, [], [registration]));
    }

    [Fact]
    public void ATwoRegistrationsForOneProformaAreReportedEvenWhenOneIsCancelled()
    {
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase);
        var first = RegistrationOf(importCase, proforma, "OR-1");
        var second = RegistrationOf(importCase, proforma, "OR-2", Now.AddHours(1));
        first.Cancel("خطا", Actor, Now.AddDays(1));

        Assert.Contains(ImportCaseIntegrityIssue.ProformaHasMoreThanOneRegistration, Verify(importCase, [proforma], [first, second]));
    }

    [Fact]
    public void TwoRegistrationsWithTheSameNumberAreReportedInNormalizedForm()
    {
        var importCase = CaseOf(Tenant, Company);
        var first = ProformaOf(importCase);
        var second = ProformaOf(importCase);
        var a = RegistrationOf(importCase, first, "OR-۱۲");
        var b = RegistrationOf(importCase, second, "or-12", Now.AddHours(1));

        Assert.Contains(ImportCaseIntegrityIssue.DuplicateRegistrationNumber, Verify(importCase, [first, second], [a, b]));
    }

    [Fact]
    public void AListedTwiceIsReportedAsADuplicate()
    {
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase);
        var registration = RegistrationOf(importCase, proforma);

        var issues = Verify(importCase, [proforma, proforma], [registration, registration]);

        Assert.Contains(ImportCaseIntegrityIssue.DuplicateProforma, issues);
        Assert.Contains(ImportCaseIntegrityIssue.DuplicateRegistration, issues);
    }

    // ---- lock ----

    [Fact]
    public void ALockWithoutAnyRegistrationIsReported()
    {
        var importCase = CaseOf(Tenant, Company);
        RegistrationOf(importCase, ProformaOf(importCase));

        Assert.Contains(ImportCaseIntegrityIssue.LockedWithoutRegistration, Verify(importCase, [], []));
    }

    [Fact]
    public void ARegistrationWithoutALockIsReported()
    {
        var locked = CaseOf(Tenant, Company, id: SharedCaseId);
        var proforma = ProformaOf(locked);
        var registration = RegistrationOf(locked, proforma);
        var sameCaseNotLocked = CaseOf(Tenant, Company, id: SharedCaseId);

        Assert.Equal([ImportCaseIntegrityIssue.RegistrationWithoutLock], Verify(sameCaseNotLocked, [proforma], [registration]));
    }

    [Fact]
    public void ALockHeldByARegistrationOutsideTheListIsReported()
    {
        var importCase = CaseOf(Tenant, Company, id: SharedCaseId);
        var first = ProformaOf(importCase);
        RegistrationOf(importCase, first);
        var other = CaseOf(Tenant, Company, id: SharedCaseId);
        var second = ProformaOf(other);
        var unrelatedRegistration = RegistrationOf(other, second, at: Now.AddHours(1));

        Assert.Contains(ImportCaseIntegrityIssue.LockedByUnknownRegistration, Verify(importCase, [first, second], [unrelatedRegistration]));
    }

    [Fact]
    public void ALockWhoseTimeDiffersFromItsHolderIsReported()
    {
        var registrationId = new Guid("55555555-5555-4555-8555-555555555555");
        var locked = CaseOf(Tenant, Company, id: SharedCaseId);
        RegistrationOf(locked, ProformaOf(locked), at: Now, id: registrationId);
        var other = CaseOf(Tenant, Company, id: SharedCaseId);
        var proforma = ProformaOf(other);
        var sameIdLaterTime = RegistrationOf(other, proforma, at: Now.AddHours(1), id: registrationId);

        Assert.Equal([ImportCaseIntegrityIssue.LockNotHeldByFirstRegistration], Verify(locked, [proforma], [sameIdLaterTime]));
    }

    [Fact]
    public void ALaterRegistrationWithAnEarlierTimeDoesNotMoveTheLockAndIsConsistent()
    {
        var importCase = CaseOf(Tenant, Company);
        var first = ProformaOf(importCase);
        var second = ProformaOf(importCase);
        var holder = RegistrationOf(importCase, first, at: Now);
        var backdated = RegistrationOf(importCase, second, at: Now.AddHours(-1));

        Assert.Equal(holder.Id, importCase.ItemsLockedByOrderRegistrationId);
        Assert.Empty(Verify(importCase, [first, second], [holder, backdated]));
    }

    // ---- shape of the result ----

    [Fact]
    public void EveryViolationIsReportedOnceInAStableOrder()
    {
        var importCase = CaseOf(Tenant, Company);
        var foreignCase = CaseOf(Tenant, OtherCompany);
        var foreignProforma = ProformaOf(foreignCase);
        var foreignRegistrations = new[] { RegistrationOf(foreignCase, foreignProforma, "OR-9"), RegistrationOf(foreignCase, foreignProforma, "OR-9", Now.AddHours(1)) };

        var issues = Verify(importCase, [foreignProforma], foreignRegistrations);

        Assert.Equal(issues.Distinct().Count(), issues.Count);
        Assert.Equal(issues.Order().ToList(), issues.ToList());
        Assert.Contains(ImportCaseIntegrityIssue.RegistrationFromAnotherCompany, issues);
        Assert.Contains(ImportCaseIntegrityIssue.ProformaHasMoreThanOneRegistration, issues);
        Assert.Contains(ImportCaseIntegrityIssue.DuplicateRegistrationNumber, issues);
    }

    [Fact]
    public void TheCheckNeverChangesTheCaseOrItsRegistrations()
    {
        var importCase = CaseOf(Tenant, Company);
        var proforma = ProformaOf(importCase);
        var registration = RegistrationOf(importCase, proforma);
        var lockedBy = importCase.ItemsLockedByOrderRegistrationId;
        var status = registration.Status;

        Verify(importCase, [proforma], [registration]);

        Assert.Equal(lockedBy, importCase.ItemsLockedByOrderRegistrationId);
        Assert.Equal(status, registration.Status);
        Assert.Empty(registration.Amendments);
    }
}
