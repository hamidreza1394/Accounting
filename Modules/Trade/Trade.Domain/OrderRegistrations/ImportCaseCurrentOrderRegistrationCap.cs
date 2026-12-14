using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;

namespace Faranou.Modules.Trade.Domain.OrderRegistrations;

/// <summary>Machine-readable reason the current-order-registration cap refused a registration. Never reflects caller input.</summary>
public enum CurrentOrderRegistrationCapIssue
{
    None = 0,
    ImportCaseMissing,

    /// <summary>The cap (from the case's recorded profile version) is unknown or negative: fail closed, no default is guessed.</summary>
    CapUnavailable,

    /// <summary>The registrations of the case were not supplied, or a list entry is missing: fail closed.</summary>
    RegistrationsUnavailable,

    /// <summary>A supplied registration belongs to another tenant or company than the case: the count never crosses companies (D-087, D-119).</summary>
    RegistrationFromAnotherCompany,

    /// <summary>A supplied registration belongs to another ImportCase of the same company: the cap is per case.</summary>
    RegistrationOfAnotherCase,

    /// <summary>The case already has as many current registrations as the cap allows.</summary>
    CapReached,
}

/// <summary>
/// The cap on current order registrations of one ImportCase (D-086 items 1 and 4.1, D-123 item 11; the company profile
/// setting "maximum current order registrations per case"). Pure and schema-free; it reuses <see cref="CurrentCountCap" />,
/// the same rule as the current-Proforma cap.
/// <list type="bullet">
/// <item>The cap comes from the case's recorded profile version. The current activity's value is 1, but that is profile data,
/// not a default of this code: a missing cap refuses the registration (fail closed).</item>
/// <item>A registration is current while it is not cancelled (D-080 item 7: "non-Cancelled"). A cancelled registration never
/// counts, and its number stays reserved by the ledger of <see cref="OrderRegistration" />. How other statuses (expired,
/// closed, amended) count is not decided and is not modelled: the only statuses are Registered and Cancelled.</item>
/// <item>The registrations passed in must all belong to the case; one from another company or case is refused, not skipped,
/// so a faulty store query can never hide a registration or count another company's.</item>
/// </list>
/// Re-registration after a cancellation goes to a new ImportCase (D-080 P-1) and is not decided here.
/// </summary>
public static class ImportCaseCurrentOrderRegistrationCap
{
    /// <summary>True while the registration counts toward the cap.</summary>
    public static bool IsCurrent(OrderRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        return registration.Status != OrderRegistrationStatus.Cancelled;
    }

    /// <param name="importCase">The case the new registration is for.</param>
    /// <param name="maxCurrentOrderRegistrationsPerCase">The cap from the case's recorded profile version; <see langword="null" /> when unknown.</param>
    /// <param name="registrationsOfCase">Every registration of the case, cancelled included, read from the validated store.</param>
    public static bool TryAdmitOneMore(
        ImportCase? importCase,
        int? maxCurrentOrderRegistrationsPerCase,
        IEnumerable<OrderRegistration>? registrationsOfCase,
        out CurrentOrderRegistrationCapIssue issue)
    {
        issue = Evaluate(importCase, maxCurrentOrderRegistrationsPerCase, registrationsOfCase);
        return issue == CurrentOrderRegistrationCapIssue.None;
    }

    private static CurrentOrderRegistrationCapIssue Evaluate(ImportCase? importCase, int? cap, IEnumerable<OrderRegistration>? registrations)
    {
        if (importCase is null)
        {
            return CurrentOrderRegistrationCapIssue.ImportCaseMissing;
        }

        if (cap is not { } maximum || maximum < 0)
        {
            return CurrentOrderRegistrationCapIssue.CapUnavailable;
        }

        if (registrations is null)
        {
            return CurrentOrderRegistrationCapIssue.RegistrationsUnavailable;
        }

        var current = 0;
        foreach (var registration in registrations)
        {
            if (registration is null)
            {
                return CurrentOrderRegistrationCapIssue.RegistrationsUnavailable;
            }

            if (registration.TenantId != importCase.TenantId || registration.CompanyId != importCase.CompanyId)
            {
                return CurrentOrderRegistrationCapIssue.RegistrationFromAnotherCompany;
            }

            if (registration.ImportCaseId != importCase.Id)
            {
                return CurrentOrderRegistrationCapIssue.RegistrationOfAnotherCase;
            }

            if (IsCurrent(registration))
            {
                current++;
            }
        }

        return CurrentCountCap.EvaluateOneMore(maximum, current) switch
        {
            CurrentCountCapDecision.CapReached => CurrentOrderRegistrationCapIssue.CapReached,
            CurrentCountCapDecision.Admitted => CurrentOrderRegistrationCapIssue.None,
            _ => CurrentOrderRegistrationCapIssue.CapUnavailable,
        };
    }
}
