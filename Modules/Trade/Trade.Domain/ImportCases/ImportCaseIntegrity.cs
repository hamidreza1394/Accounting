using Faranou.Modules.Trade.Domain.OrderRegistrations;
using Faranou.Modules.Trade.Domain.Proformas;

namespace Faranou.Modules.Trade.Domain.ImportCases;

/// <summary>A consistency violation found among one ImportCase, its Proformas and its order registrations. Never carries data.</summary>
public enum ImportCaseIntegrityIssue
{
    /// <summary>The case or a list (or a list entry) is missing, so nothing can be vouched for: fail closed.</summary>
    InputsMissing = 1,

    /// <summary>A Proforma belongs to another tenant or company than the case (D-087, D-119).</summary>
    ProformaFromAnotherCompany,

    /// <summary>A Proforma belongs to another ImportCase.</summary>
    ProformaOfAnotherCase,

    DuplicateProforma,

    /// <summary>A registration belongs to another tenant or company than the case (D-087, D-119).</summary>
    RegistrationFromAnotherCompany,

    /// <summary>A registration belongs to another ImportCase.</summary>
    RegistrationOfAnotherCase,

    DuplicateRegistration,

    /// <summary>A registration points to a Proforma that is not among the case's Proformas (D-104).</summary>
    RegistrationProformaNotInCase,

    /// <summary>A Proforma has more than one registration, cancelled included (D-104: one-to-one).</summary>
    ProformaHasMoreThanOneRegistration,

    /// <summary>Two registrations of the case share a number (compared in normalized form).</summary>
    DuplicateRegistrationNumber,

    /// <summary>The items are locked although the case has no registration (D-086 item 4.6).</summary>
    LockedWithoutRegistration,

    /// <summary>The case has a registration but its items are not locked (D-086 item 4.6).</summary>
    RegistrationWithoutLock,

    /// <summary>The lock names a registration that is not among the case's registrations.</summary>
    LockedByUnknownRegistration,

    /// <summary>
    /// The lock time differs from the registered time of the registration that holds it. The holder is the first registration
    /// by call order (<see cref="ImportCase.LockItemsForOrderRegistration" />: the first lock is kept), which stored data cannot
    /// show, so a later registration with an earlier <c>RegisteredAtUtc</c> is not a violation.
    /// </summary>
    LockNotHeldByFirstRegistration,
}

/// <summary>
/// Pure read-only check that an ImportCase, the Proformas of that case and the order registrations of that case agree with
/// each other, for use when they are loaded together from the future store. It reports every violation and never repairs
/// anything. It holds only Accepted rules: tenant and company ownership (D-087, D-119), the case link (D-086), one registration
/// per Proforma (D-104), unique numbers inside the case, and the lock rule (D-086 item 4.6, first lock kept).
/// <para>
/// It deliberately does not check that the number of current registrations is within the cap: a lowered profile may leave a
/// case above its cap, and that case is not a corrupt one (the cap policy simply admits nothing more). It does not check the
/// current-Proforma cap either, because where <c>ValidUntil</c> is stored is not decided (A-1). Case status rules are open (OD-001..OD-004).
/// </para>
/// </summary>
public static class ImportCaseIntegrity
{
    public static IReadOnlyList<ImportCaseIntegrityIssue> Verify(
        ImportCase? importCase, IEnumerable<Proforma>? proformasOfCase, IEnumerable<OrderRegistration>? registrationsOfCase)
    {
        var proformas = proformasOfCase?.ToList();
        var registrations = registrationsOfCase?.ToList();
        if (importCase is null || proformas is null || registrations is null || proformas.Contains(null!) || registrations.Contains(null!))
        {
            return [ImportCaseIntegrityIssue.InputsMissing];
        }

        var found = new HashSet<ImportCaseIntegrityIssue>();
        CheckProformas(importCase, proformas, found);
        CheckRegistrations(importCase, proformas, registrations, found);
        CheckLock(importCase, registrations, found);
        return [.. found.Order()];
    }

    private static void CheckProformas(ImportCase importCase, List<Proforma> proformas, HashSet<ImportCaseIntegrityIssue> found)
    {
        foreach (var proforma in proformas)
        {
            if (proforma.TenantId != importCase.TenantId || proforma.CompanyId != importCase.CompanyId)
            {
                found.Add(ImportCaseIntegrityIssue.ProformaFromAnotherCompany);
            }

            if (proforma.ImportCaseId != importCase.Id)
            {
                found.Add(ImportCaseIntegrityIssue.ProformaOfAnotherCase);
            }
        }

        if (proformas.Select(proforma => proforma.Id).Distinct().Count() != proformas.Count)
        {
            found.Add(ImportCaseIntegrityIssue.DuplicateProforma);
        }
    }

    private static void CheckRegistrations(
        ImportCase importCase, List<Proforma> proformas, List<OrderRegistration> registrations, HashSet<ImportCaseIntegrityIssue> found)
    {
        var proformaIds = proformas.Select(proforma => proforma.Id).ToHashSet();
        foreach (var registration in registrations)
        {
            if (registration.TenantId != importCase.TenantId || registration.CompanyId != importCase.CompanyId)
            {
                found.Add(ImportCaseIntegrityIssue.RegistrationFromAnotherCompany);
            }

            if (registration.ImportCaseId != importCase.Id)
            {
                found.Add(ImportCaseIntegrityIssue.RegistrationOfAnotherCase);
            }

            if (!proformaIds.Contains(registration.ProformaId))
            {
                found.Add(ImportCaseIntegrityIssue.RegistrationProformaNotInCase);
            }
        }

        if (registrations.Select(registration => registration.Id).Distinct().Count() != registrations.Count)
        {
            found.Add(ImportCaseIntegrityIssue.DuplicateRegistration);
        }

        if (registrations.GroupBy(registration => registration.ProformaId).Any(group => group.Count() > 1))
        {
            found.Add(ImportCaseIntegrityIssue.ProformaHasMoreThanOneRegistration);
        }

        if (registrations.Select(registration => registration.Number.Normalized).Distinct(StringComparer.Ordinal).Count() != registrations.Count)
        {
            found.Add(ImportCaseIntegrityIssue.DuplicateRegistrationNumber);
        }
    }

    private static void CheckLock(ImportCase importCase, List<OrderRegistration> registrations, HashSet<ImportCaseIntegrityIssue> found)
    {
        if (registrations.Count == 0)
        {
            if (importCase.AreItemsLocked)
            {
                found.Add(ImportCaseIntegrityIssue.LockedWithoutRegistration);
            }

            return;
        }

        if (!importCase.AreItemsLocked)
        {
            found.Add(ImportCaseIntegrityIssue.RegistrationWithoutLock);
            return;
        }

        var holder = registrations.FirstOrDefault(registration => registration.Id == importCase.ItemsLockedByOrderRegistrationId);
        if (holder is null)
        {
            found.Add(ImportCaseIntegrityIssue.LockedByUnknownRegistration);
            return;
        }

        if (holder.RegisteredAtUtc != importCase.ItemsLockedAtUtc)
        {
            found.Add(ImportCaseIntegrityIssue.LockNotHeldByFirstRegistration);
        }
    }
}
