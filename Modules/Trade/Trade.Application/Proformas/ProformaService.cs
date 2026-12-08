using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.ImportCases;
using Faranou.Modules.Trade.Application.Licensing;
using Faranou.Modules.Trade.Application.Parties;
using Faranou.Modules.Trade.Application.Profiles;
using Faranou.Modules.Trade.Application.Products;
using Faranou.Modules.Trade.Application.ReferenceData;
using Faranou.Modules.Trade.Domain.Parties;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.Proformas;
using Faranou.Modules.Trade.Domain.Units;

namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>
/// Proforma use cases (S3-3; owner decisions A-1, A-2, A-3 and P-5). The tenant and company come only from the
/// server-validated <see cref="TradeCompanyAccessContext"/> passed by the caller, never from a request body; the
/// Proforma number, the seller, the lines and the payment plan are user input, but the ownership they act on is
/// always the resolved pair of the current context. The item cap, the Incoterm allow-list and the current-Proforma
/// cap come from the profile version recorded on the case — no default cap is invented here. The payment plan is
/// resolved server-side by <see cref="PaymentPlanCalculator"/> and the validity date is stored on the Revision
/// (A-1); a change after finalization always creates the next Revision and a Draft is edited in place (A-3).
/// </summary>
public sealed class ProformaService
{
    public const int MaxSearchLength = 100;
    public const int MaxPage = 100_000;
    public const int MaxPageSize = 100;
    public const int DefaultPageSize = 20;
    public const int RowVersionLength = 8;

    // The quantity snapshot is rebuilt from the product's own base unit: the product master data has no
    // trade-unit conversion table yet (D-080/S2 gap), so a line is expressed in the product's base unit with an
    // exact factor of one. No conversion factor is invented and no client-supplied factor is trusted.
    private const int BaseUnitRoundingDecimals = 6;

    private readonly IProformaStore store;
    private readonly IImportCaseStore caseStore;
    private readonly ITradeBusinessProfileStore profileStore;
    private readonly IPartyStore partyStore;
    private readonly IProductStore productStore;
    private readonly TimeProvider timeProvider;
    private readonly ITradeModuleEntitlement entitlement;

    public ProformaService(
        IProformaStore store,
        IImportCaseStore caseStore,
        ITradeBusinessProfileStore profileStore,
        IPartyStore partyStore,
        IProductStore productStore,
        TimeProvider timeProvider,
        ITradeModuleEntitlement entitlement)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.caseStore = caseStore ?? throw new ArgumentNullException(nameof(caseStore));
        this.profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        this.partyStore = partyStore ?? throw new ArgumentNullException(nameof(partyStore));
        this.productStore = productStore ?? throw new ArgumentNullException(nameof(productStore));
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        this.entitlement = entitlement ?? throw new ArgumentNullException(nameof(entitlement));
    }

    public async Task<ProformaResult<ProformaListResponse>> ListAsync(
        TradeCompanyAccessContext context,
        ProformaListQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: false, cancellationToken))
        {
            return new(ProformaOutcome.ModuleUnavailable);
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var search = query.Search?.Trim();
        if (search is { Length: > MaxSearchLength })
        {
            errors["search"] = ["عبارت جست‌وجو بیش از حد طولانی است."];
        }

        if (query.ImportCaseId is { } importCaseId && importCaseId == Guid.Empty)
        {
            errors["importCaseId"] = ["شناسهٔ پرونده معتبر نیست."];
        }

        var validity = ProformaValidityFilter.All;
        // TryParse alone also accepts any number and a comma-separated combination.
        if (query.Validity is not null &&
            (!Enum.TryParse(query.Validity, ignoreCase: false, out validity) || !Enum.IsDefined(validity)))
        {
            errors["validity"] = ["مقدار فیلتر اعتبار معتبر نیست."];
        }

        if (errors.Count > 0)
        {
            return new(ProformaOutcome.ValidationFailed, Errors: errors);
        }

        var page = Math.Clamp(query.Page, 1, MaxPage);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var today = TradeBusinessCalendar.GetBusinessDate(timeProvider.GetUtcNow().UtcDateTime);
        var result = await store.ListAsync(
            context.TenantId,
            context.CompanyId,
            new ProformaListFilter(
                string.IsNullOrEmpty(search) ? null : search,
                query.ImportCaseId is { } id && id != Guid.Empty ? id : null,
                validity,
                today,
                (page - 1) * pageSize,
                pageSize),
            cancellationToken);

        return new(
            ProformaOutcome.Success,
            new ProformaListResponse(result.Items, page, pageSize, result.TotalCount));
    }

    public async Task<ProformaResult<ProformaDetail>> GetAsync(
        TradeCompanyAccessContext context,
        Guid proformaId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: false, cancellationToken))
        {
            return new(ProformaOutcome.ModuleUnavailable);
        }

        var state = await store.FindWithRowVersionAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
        return state is null
            ? new(ProformaOutcome.NotFound)
            : new(
                ProformaOutcome.Success,
                ToDetail(state.Proforma, TradeBusinessCalendar.GetBusinessDate(timeProvider.GetUtcNow().UtcDateTime), ToBase64(state.RowVersion)));
    }

    public async Task<ProformaResult<ProformaRevisionListResponse>> ListRevisionsAsync(
        TradeCompanyAccessContext context,
        Guid proformaId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: false, cancellationToken))
        {
            return new(ProformaOutcome.ModuleUnavailable);
        }

        var proforma = await store.FindAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
        return proforma is null
            ? new(ProformaOutcome.NotFound)
            : new(
                ProformaOutcome.Success,
                new ProformaRevisionListResponse(proforma.Revisions.Select(ToSummary).ToList()));
    }

    public async Task<ProformaResult<ProformaRevisionDetail>> GetRevisionAsync(
        TradeCompanyAccessContext context,
        Guid proformaId,
        int revisionNumber,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (revisionNumber < 1)
        {
            return Validation<ProformaRevisionDetail>("revisionNumber", "شمارهٔ Revision باید عددی بزرگ‌تر از صفر باشد.");
        }

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: false, cancellationToken))
        {
            return new(ProformaOutcome.ModuleUnavailable);
        }

        var proforma = await store.FindAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
        var revision = proforma?.Revisions.FirstOrDefault(candidate => candidate.RevisionNumber == revisionNumber);
        return revision is null
            ? new(ProformaOutcome.NotFound)
            : new(ProformaOutcome.Success, new ProformaRevisionDetail(ToRevisionView(revision)));
    }

    public async Task<ProformaResult<ProformaComparison>> CompareRevisionsAsync(
        TradeCompanyAccessContext context,
        Guid proformaId,
        int fromRevisionNumber,
        int toRevisionNumber,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (fromRevisionNumber < 1 || toRevisionNumber < 1)
        {
            return Validation<ProformaComparison>("revisionNumber", "شمارهٔ Revision باید عددی بزرگ‌تر از صفر باشد.");
        }

        if (fromRevisionNumber == toRevisionNumber)
        {
            return Validation<ProformaComparison>("revisionNumber", "برای مقایسه دو Revision متفاوت را انتخاب کنید.");
        }

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: false, cancellationToken))
        {
            return new(ProformaOutcome.ModuleUnavailable);
        }

        var proforma = await store.FindAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
        var from = proforma?.Revisions.FirstOrDefault(candidate => candidate.RevisionNumber == fromRevisionNumber);
        var to = proforma?.Revisions.FirstOrDefault(candidate => candidate.RevisionNumber == toRevisionNumber);
        if (proforma is null || from is null || to is null)
        {
            return new(ProformaOutcome.NotFound);
        }

        return new(ProformaOutcome.Success, Compare(proforma.Id, from, to));
    }

    /// <summary>
    /// Creates a Proforma with Revision 1 in Draft. The case, the seller and every product are resolved through the
    /// company's own stores; a value the store does not return is refused, never fabricated. The current-Proforma
    /// cap of the case is checked before the Proforma is written (D-123 item 12, fail closed).
    /// </summary>
    public async Task<ProformaResult<ProformaDetail>> CreateAsync(
        TradeCompanyAccessContext context,
        CreateProformaRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: true, cancellationToken))
        {
            return new(ProformaOutcome.ModuleUnavailable);
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var importCaseId = request.ImportCaseId ?? Guid.Empty;
        if (importCaseId == Guid.Empty)
        {
            errors["importCaseId"] = ["پروندهٔ واردات الزامی است."];
        }

        var number = request.ProformaNumber?.Trim();
        if (string.IsNullOrEmpty(number))
        {
            errors["proformaNumber"] = ["شمارهٔ پیش‌فاکتور الزامی است."];
        }

        var sellerPartyId = request.SellerPartyId ?? Guid.Empty;
        if (sellerPartyId == Guid.Empty)
        {
            errors["sellerPartyId"] = ["فروشنده الزامی است."];
        }

        var validUntil = request.ValidUntil;
        if (validUntil is null)
        {
            errors["validUntil"] = ["تاریخ اعتبار الزامی است."];
        }

        if (errors.Count > 0)
        {
            return new(ProformaOutcome.ValidationFailed, Errors: errors);
        }

        var importCase = await caseStore.FindAsync(context.TenantId, context.CompanyId, importCaseId, cancellationToken);
        if (importCase is null)
        {
            return Validation<ProformaDetail>("importCaseId", "پروندهٔ واردات در این شرکت پیدا نشد.");
        }

        var profileVersion = await profileStore.FindVersionAsync(
            context.TenantId, context.CompanyId, importCase.ProfileVersion, cancellationToken);
        if (profileVersion is null)
        {
            return new(ProformaOutcome.ProfileUnavailable);
        }

        // Party and Product master data is keyed by the company id in the legacy TenantId column (as in
        // ImportCaseService); the core tenant id of this context would miss the company's own records.
        var party = await partyStore.FindAsync(context.CompanyId, sellerPartyId, cancellationToken);
        if (party is null || !party.Roles.Any(role => !role.IsDeleted && role.Role == PartyRole.Seller))
        {
            return Validation<ProformaDetail>("sellerPartyId", "فروشندهٔ انتخاب‌شده در این شرکت پیدا نشد.");
        }

        var terms = await BuildTermsAsync(
            context, request.CurrencyCode, request.IncotermCode, request.Lines, request.FinalAmount, request.Stages,
            profileVersion.Profile.MaxItemsPerProforma, profileVersion.AllowedIncoterms, errors, [], cancellationToken);
        if (terms is null)
        {
            return new(ProformaOutcome.ValidationFailed, Errors: errors);
        }

        // The seller's ownership pair is the resolved context pair: the Party store is read with the same tenant
        // column the Party rows use, and the Proforma's own server-validated pair is what the aggregate compares.
        var seller = ProformaSeller.TryCreate(party.Id, context.TenantId, context.CompanyId, out var sellerValue, out _)
            ? sellerValue
            : null;
        if (seller is null)
        {
            return Validation<ProformaDetail>("sellerPartyId", "فروشندهٔ انتخاب‌شده قابل قبول نیست.");
        }

        return await InCaseScopeAsync(
            context, importCase.Id,
            async () =>
            {
                // Read after the lock: the wait for it may cross midnight in the business calendar, and the audit
                // times of one case then follow the order its writers got the lock.
                var now = timeProvider.GetUtcNow().UtcDateTime;
                var today = TradeBusinessCalendar.GetBusinessDate(now);
                var createIssue = Proforma.TryCreate(
                    Guid.NewGuid(), context.TenantId, context.CompanyId, importCase, number, seller, Guid.NewGuid(), validUntil.Value,
                    terms, profileVersion.AllowedIncoterms, profileVersion.Profile.MaxItemsPerProforma, context.UserId, now,
                    out var proforma, out var issue);
                if (!createIssue || proforma is null)
                {
                    return MapDomainIssue(issue);
                }

                // A Proforma that is already expired does not use one of the case's current places (D-123).
                if (validUntil.Value >= today)
                {
                    var count = await store.CountCurrentByCaseAsync(
                        context.TenantId, context.CompanyId, importCase.Id, today, excludingProformaId: null, cancellationToken);
                    if (!ImportCaseCurrentProformaCap.TryAdmitOneMore(
                            profileVersion.Profile.MaxCurrentProformasPerCase, count, out var admitIssue))
                    {
                        return new(MapCapIssue(admitIssue));
                    }
                }

                var outcome = await store.AddAsync(proforma, cancellationToken);
                return outcome switch
                {
                    ProformaSaveOutcome.Saved => new(ProformaOutcome.Success, await DetailWithFreshRowVersionAsync(context, proforma, today, cancellationToken)),
                    ProformaSaveOutcome.DuplicateNumber => new(ProformaOutcome.DuplicateNumber),
                    _ => new(ProformaOutcome.ConcurrencyConflict),
                };
            },
            cancellationToken);
    }

    /// <summary>Edits the current Revision in place while the Proforma is a Draft (A-3).</summary>
    public async Task<ProformaResult<ProformaDetail>> UpdateDraftAsync(
        TradeCompanyAccessContext context,
        Guid proformaId,
        UpdateProformaDraftRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: true, cancellationToken))
        {
            return new(ProformaOutcome.ModuleUnavailable);
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var validUntil = request.ValidUntil;
        if (validUntil is null)
        {
            errors["validUntil"] = ["تاریخ اعتبار الزامی است."];
        }

        if (!TryParseRowVersion(request.RowVersion, out var token))
        {
            errors["rowVersion"] = ["نسخهٔ ردیف الزامی و باید معتبر باشد."];
        }

        if (request.ValidityChangeReason?.Trim().Length > Proforma.MaxReasonLength)
        {
            errors["validityChangeReason"] = ["دلیل تغییر تاریخ اعتبار بیش از حد مجاز است."];
        }

        // Only the case of the Proforma is taken from this read: it never changes and names the lock. Everything
        // else is read again after the lock, so a writer that lost the race is refused before it writes anything.
        var found = await store.FindAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
        if (found is null)
        {
            return new(ProformaOutcome.NotFound);
        }

        return await InCaseScopeAsync(
            context, found.ImportCaseId,
            async () =>
            {
                var state = await store.FindForUpdateAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
                if (state is null)
                {
                    return new(ProformaOutcome.NotFound);
                }

                if (IsStale(token, state))
                {
                    return new(ProformaOutcome.ConcurrencyConflict);
                }

                var importCase = await caseStore.FindAsync(context.TenantId, context.CompanyId, state.Proforma.ImportCaseId, cancellationToken);
                var profileVersion = importCase is null
                    ? null
                    : await profileStore.FindVersionAsync(context.TenantId, context.CompanyId, importCase.ProfileVersion, cancellationToken);
                if (profileVersion is null)
                {
                    return new(ProformaOutcome.ProfileUnavailable);
                }

                var terms = await BuildTermsAsync(
                    context, request.CurrencyCode, request.IncotermCode, request.Lines, request.FinalAmount, request.Stages,
                    state.Proforma.MaxItemsPerProforma, profileVersion.AllowedIncoterms, errors, state.Proforma.CurrentRevision.Terms.Lines, cancellationToken);
                if (terms is null)
                {
                    return new(ProformaOutcome.ValidationFailed, Errors: errors);
                }

                if (errors.Count > 0)
                {
                    return new(ProformaOutcome.ValidationFailed, Errors: errors);
                }

                // Read after the lock: the wait for it may cross midnight in the business calendar.
                var now = timeProvider.GetUtcNow().UtcDateTime;
                var today = TradeBusinessCalendar.GetBusinessDate(now);
                if (state.Proforma.Status == ProformaStatus.Draft &&
                    state.Proforma.CurrentValidUntil != validUntil.Value)
                {
                    var capOutcome = await CheckValidityCapAsync(
                        context, importCase!, state.Proforma.CurrentValidUntil, validUntil.Value, state.Proforma.Id, today, now, cancellationToken);
                    if (capOutcome != ProformaOutcome.Success)
                    {
                        return new(capOutcome);
                    }
                }

                var issue = state.Proforma.UpdateDraftRevision(
                    terms, validUntil.Value, profileVersion.AllowedIncoterms, context.UserId, now, request.ValidityChangeReason);
                if (issue != ProformaIssue.None)
                {
                    return MapDomainIssue(issue);
                }

                return await SaveAsync(context, state, now, cancellationToken);
            },
            cancellationToken);
    }

    /// <summary>Finalizes the current Revision: from now on it is immutable (A-3).</summary>
    public async Task<ProformaResult<ProformaDetail>> FinalizeAsync(
        TradeCompanyAccessContext context,
        Guid proformaId,
        FinalizeProformaRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: true, cancellationToken))
        {
            return new(ProformaOutcome.ModuleUnavailable);
        }

        if (!TryParseRowVersion(request.RowVersion, out var token))
        {
            return Validation<ProformaDetail>("rowVersion", "نسخهٔ ردیف الزامی و باید معتبر باشد.");
        }

        // Only the case of the Proforma is taken from this read: it never changes and names the lock. Everything
        // else is read again after the lock, so a writer that lost the race is refused before it writes anything.
        var found = await store.FindAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
        if (found is null)
        {
            return new(ProformaOutcome.NotFound);
        }

        return await InCaseScopeAsync(
            context, found.ImportCaseId,
            async () =>
            {
                var state = await store.FindForUpdateAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
                if (state is null)
                {
                    return new(ProformaOutcome.NotFound);
                }

                if (IsStale(token, state))
                {
                    return new(ProformaOutcome.ConcurrencyConflict);
                }

                var now = timeProvider.GetUtcNow().UtcDateTime;
                var issue = state.Proforma.FinalizeRevision(context.UserId, now);
                if (issue != ProformaIssue.None)
                {
                    return MapDomainIssue(issue);
                }

                return await SaveAsync(context, state, now, cancellationToken);
            },
            cancellationToken);
    }

    /// <summary>Creates the next Revision after the current one was finalized; the reason is mandatory (A-2/A-3).</summary>
    public async Task<ProformaResult<ProformaDetail>> CreateRevisionAsync(
        TradeCompanyAccessContext context,
        Guid proformaId,
        CreateProformaRevisionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: true, cancellationToken))
        {
            return new(ProformaOutcome.ModuleUnavailable);
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var validUntil = request.ValidUntil;
        if (validUntil is null)
        {
            errors["validUntil"] = ["تاریخ اعتبار الزامی است."];
        }

        if (string.IsNullOrWhiteSpace(request.ChangeReason))
        {
            errors["changeReason"] = ["دلیل تغییر الزامی است."];
        }

        if (!TryParseRowVersion(request.RowVersion, out var token))
        {
            errors["rowVersion"] = ["نسخهٔ ردیف الزامی و باید معتبر باشد."];
        }

        // Only the case of the Proforma is taken from this read: it never changes and names the lock. Everything
        // else is read again after the lock, so a writer that lost the race is refused before it writes anything.
        var found = await store.FindAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
        if (found is null)
        {
            return new(ProformaOutcome.NotFound);
        }

        return await InCaseScopeAsync(
            context, found.ImportCaseId,
            async () =>
            {
                var state = await store.FindForUpdateAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
                if (state is null)
                {
                    return new(ProformaOutcome.NotFound);
                }

                if (IsStale(token, state))
                {
                    return new(ProformaOutcome.ConcurrencyConflict);
                }

                var importCase = await caseStore.FindAsync(context.TenantId, context.CompanyId, state.Proforma.ImportCaseId, cancellationToken);
                var profileVersion = importCase is null
                    ? null
                    : await profileStore.FindVersionAsync(context.TenantId, context.CompanyId, importCase.ProfileVersion, cancellationToken);
                if (profileVersion is null)
                {
                    return new(ProformaOutcome.ProfileUnavailable);
                }

                var terms = await BuildTermsAsync(
                    context, request.CurrencyCode, request.IncotermCode, request.Lines, request.FinalAmount, request.Stages,
                    state.Proforma.MaxItemsPerProforma, profileVersion.AllowedIncoterms, errors, state.Proforma.CurrentRevision.Terms.Lines, cancellationToken);
                if (terms is null)
                {
                    return new(ProformaOutcome.ValidationFailed, Errors: errors);
                }

                if (errors.Count > 0)
                {
                    return new(ProformaOutcome.ValidationFailed, Errors: errors);
                }

                // Read after the lock: the wait for it may cross midnight in the business calendar.
                var now = timeProvider.GetUtcNow().UtcDateTime;
                var today = TradeBusinessCalendar.GetBusinessDate(now);
                var capOutcome = await CheckValidityCapAsync(
                    context, importCase!, state.Proforma.CurrentValidUntil, validUntil.Value, state.Proforma.Id, today, now, cancellationToken);
                if (capOutcome != ProformaOutcome.Success)
                {
                    return new(capOutcome);
                }

                var issue = state.Proforma.CreateRevision(
                    terms, validUntil.Value, profileVersion.AllowedIncoterms, request.ChangeReason, context.UserId, now);
                if (issue != ProformaIssue.None)
                {
                    return MapDomainIssue(issue);
                }

                return await SaveAsync(context, state, now, cancellationToken);
            },
            cancellationToken);
    }

    /// <summary>
    /// Changes only the validity date of a finalized Proforma. The change creates the next Revision with the same
    /// commercial terms and a mandatory reason (A-2); a Draft is edited through the Draft form instead.
    /// </summary>
    public async Task<ProformaResult<ProformaDetail>> ChangeValidityAsync(
        TradeCompanyAccessContext context,
        Guid proformaId,
        ChangeProformaValidityRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: true, cancellationToken))
        {
            return new(ProformaOutcome.ModuleUnavailable);
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var validUntil = request.ValidUntil;
        if (validUntil is null)
        {
            errors["validUntil"] = ["تاریخ اعتبار الزامی است."];
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            errors["reason"] = ["دلیل تغییر اعتبار الزامی است."];
        }

        if (!TryParseRowVersion(request.RowVersion, out var token))
        {
            errors["rowVersion"] = ["نسخهٔ ردیف الزامی و باید معتبر باشد."];
        }

        if (errors.Count > 0)
        {
            return new(ProformaOutcome.ValidationFailed, Errors: errors);
        }

        // Only the case of the Proforma is taken from this read: it never changes and names the lock. Everything
        // else is read again after the lock, so a writer that lost the race is refused before it writes anything.
        var found = await store.FindAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
        if (found is null)
        {
            return new(ProformaOutcome.NotFound);
        }

        return await InCaseScopeAsync(
            context, found.ImportCaseId,
            async () =>
            {
                var state = await store.FindForUpdateAsync(context.TenantId, context.CompanyId, proformaId, cancellationToken);
                if (state is null)
                {
                    return new(ProformaOutcome.NotFound);
                }

                if (IsStale(token, state))
                {
                    return new(ProformaOutcome.ConcurrencyConflict);
                }

                if (state.Proforma.Status != ProformaStatus.Finalized)
                {
                    return Validation<ProformaDetail>("status", "ابتدا Revision جاری را نهایی کنید؛ تغییر اعتبار پیش از نهایی‌شدن در همان Revision ثبت می‌شود.");
                }

                var importCase = await caseStore.FindAsync(context.TenantId, context.CompanyId, state.Proforma.ImportCaseId, cancellationToken);
                var profileVersion = importCase is null
                    ? null
                    : await profileStore.FindVersionAsync(context.TenantId, context.CompanyId, importCase.ProfileVersion, cancellationToken);
                if (profileVersion is null)
                {
                    return new(ProformaOutcome.ProfileUnavailable);
                }

                // Read after the lock: the wait for it may cross midnight in the business calendar.
                var now = timeProvider.GetUtcNow().UtcDateTime;
                var today = TradeBusinessCalendar.GetBusinessDate(now);
                var capOutcome = await CheckValidityCapAsync(
                    context, importCase!, state.Proforma.CurrentValidUntil, validUntil.Value, state.Proforma.Id, today, now, cancellationToken);
                if (capOutcome != ProformaOutcome.Success)
                {
                    return new(capOutcome);
                }

                var issue = state.Proforma.CreateRevision(
                    state.Proforma.CurrentRevision.Terms, validUntil.Value, profileVersion.AllowedIncoterms,
                    request.Reason, context.UserId, now);
                if (issue != ProformaIssue.None)
                {
                    return MapDomainIssue(issue);
                }

                return await SaveAsync(context, state, now, cancellationToken);
            },
            cancellationToken);
    }

    /// <summary>Every write of a Proforma runs here; a lock that was not granted in time changes nothing.</summary>
    private async Task<ProformaResult<ProformaDetail>> InCaseScopeAsync(
        TradeCompanyAccessContext context,
        Guid importCaseId,
        Func<Task<ProformaResult<ProformaDetail>>> work,
        CancellationToken cancellationToken)
    {
        try
        {
            return await store.ExecuteInCaseScopeAsync(context.TenantId, context.CompanyId, importCaseId, work, cancellationToken);
        }
        catch (ProformaCaseLockTimeoutException)
        {
            // The store has logged it. The cap cannot be checked without the lock, so the change is refused.
            return new(ProformaOutcome.CapUnavailable);
        }
    }

    private async Task<ProformaResult<ProformaDetail>> SaveAsync(
        TradeCompanyAccessContext context,
        ProformaUpdateState state,
        DateTime occurredAtUtc,
        CancellationToken cancellationToken)
    {
        var outcome = await store.SaveChangesAsync(
            context.TenantId, context.CompanyId, state.Proforma, context.UserId, occurredAtUtc, state.RowVersion, cancellationToken);
        var today = TradeBusinessCalendar.GetBusinessDate(occurredAtUtc);
        return outcome switch
        {
            ProformaSaveOutcome.Saved => new(ProformaOutcome.Success, await DetailWithFreshRowVersionAsync(context, state.Proforma, today, cancellationToken)),
            ProformaSaveOutcome.NotFound => new(ProformaOutcome.NotFound),
            ProformaSaveOutcome.ConcurrencyConflict => new(ProformaOutcome.ConcurrencyConflict),
            _ => throw new InvalidOperationException("Unexpected proforma save outcome."),
        };
    }

    private async Task<ProformaOutcome> CheckValidityCapAsync(
        TradeCompanyAccessContext context,
        ImportCase importCase,
        DateOnly previousValidUntil,
        DateOnly proposedValidUntil,
        Guid excludingProformaId,
        DateOnly today,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var profileVersion = await profileStore.FindVersionAsync(
            context.TenantId, context.CompanyId, importCase.ProfileVersion, cancellationToken);
        if (profileVersion is null)
        {
            return ProformaOutcome.ProfileUnavailable;
        }

        var count = await store.CountCurrentByCaseAsync(
            context.TenantId, context.CompanyId, importCase.Id, today, excludingProformaId, cancellationToken);
        var allowed = ImportCaseCurrentProformaCap.TryAllowValidityChange(
            previousValidUntil, proposedValidUntil, now, profileVersion.Profile.MaxCurrentProformasPerCase, count,
            out _, out var issue);
        return allowed ? ProformaOutcome.Success : MapCapIssue(issue);
    }

    private async Task<ProformaCommercialTerms?> BuildTermsAsync(
        TradeCompanyAccessContext context,
        string? currencyCode,
        string? incotermCode,
        IReadOnlyList<ProformaLineInput>? lines,
        decimal? finalAmount,
        IReadOnlyList<ProformaPaymentStageInput>? stages,
        int maxItems,
        CompanyIncotermPolicy policy,
        Dictionary<string, string[]> errors,
        IReadOnlyList<ProformaLineTerms> keptLines,
        CancellationToken cancellationToken)
    {
        if (!TradeReferenceData.TryFindCurrency(currencyCode, out var currency))
        {
            errors["currencyCode"] = ["ارز انتخاب‌شده معتبر نیست."];
            return null;
        }

        string? incoterm = null;
        if (incotermCode is not null)
        {
            if (!TradeReferenceData.TryFindIncoterm(incotermCode.Trim(), out var rule))
            {
                errors["incotermCode"] = ["Incoterm انتخاب‌شده معتبر نیست."];
                return null;
            }

            // The catalog's own spelling is stored, so another casing is never a commercial change.
            incoterm = rule.Code;
        }

        if (lines is null || lines.Count == 0)
        {
            errors["lines"] = ["دست‌کم یک ردیف کالا الزامی است."];
            return null;
        }

        if (lines.Count > maxItems)
        {
            errors["lines"] = [$"تعداد ردیف‌ها نمی‌تواند بیش از سقف مجاز ({maxItems}) باشد."];
            return null;
        }

        var lineTerms = new List<ProformaLineTerms>();
        var seenProducts = new HashSet<Guid>(GuidComparer.Instance);
        for (var i = 0; i < lines.Count; i++)
        {
            var prefix = $"lines[{i}]";
            var line = lines[i];
            if (line?.ProductId is not { } productId || productId == Guid.Empty)
            {
                errors[$"{prefix}.productId"] = ["کالای ردیف الزامی است."];
                return null;
            }

            if (!seenProducts.Add(productId))
            {
                errors[$"{prefix}.productId"] = ["هر کالا فقط یک بار می‌تواند در پیش‌فاکتور بیاید."];
                return null;
            }

            if (line.Quantity is not { } quantity || quantity <= 0 || !FitsColumn(quantity))
            {
                errors[$"{prefix}.quantity"] = ["مقدار ردیف باید عددی مثبت باشد."];
                return null;
            }

            if (line.UnitPrice is not { } unitPrice || unitPrice <= 0 || !FitsColumn(unitPrice))
            {
                errors[$"{prefix}.unitPrice"] = ["فیٔ ردیف باید عددی مثبت باشد."];
                return null;
            }

            var product = await productStore.FindAsync(context.CompanyId, productId, cancellationToken);
            if (product is null)
            {
                errors[$"{prefix}.productId"] = ["کالای ردیف در این شرکت پیدا نشد."];
                return null;
            }

            // A deactivated product cannot be picked anew, but one already on this Proforma stays editable with the
            // unit rules of its stored snapshot: later changes of its master data do not apply to it.
            var kept = product.IsActive ? null : keptLines.FirstOrDefault(candidate => candidate.ProductId == productId)?.Quantity;
            if (!product.IsActive && kept is null)
            {
                errors[$"{prefix}.productId"] = ["کالای غیرفعال را نمی‌توان به پیش‌فاکتور افزود."];
                return null;
            }

            var unitCode = line.UnitCode?.Trim();
            if (string.IsNullOrEmpty(unitCode))
            {
                errors[$"{prefix}.unitCode"] = ["واحد ردیف الزامی است."];
                return null;
            }

            if (!(kept?.TradeUnitCode ?? product.BaseUnitCode).Equals(unitCode, StringComparison.Ordinal))
            {
                errors[$"{prefix}.unitCode"] = ["واحد ردیف باید با واحد پایهٔ کالا یکی باشد."];
                return null;
            }

            if (!TradeUnitConversion.TryCreate(
                    kept?.TradeUnitCode ?? product.BaseUnitCode,
                    kept?.BaseUnitCode ?? product.BaseUnitCode,
                    kept?.ConversionFactor ?? 1m,
                    new TradeRoundingPolicy(kept?.RoundingDecimals ?? BaseUnitRoundingDecimals, kept?.RoundingMode ?? TradeRoundingMode.HalfUp),
                    out var conversion, out _))
            {
                errors[$"{prefix}.unitCode"] = ["واحد پایهٔ کالا معتبر نیست."];
                return null;
            }

            if (!conversion!.TryConvert(quantity, out var snapshot, out _))
            {
                errors[$"{prefix}.quantity"] = ["مقدار ردیف معتبر نیست."];
                return null;
            }

            lineTerms.Add(new ProformaLineTerms(product.HsCode, product.Name, snapshot!, unitPrice) { ProductId = productId });
        }

        if (finalAmount is not { } amount || amount <= 0 || !FitsColumn(amount))
        {
            errors["finalAmount"] = ["مبلغ نهایی الزامی و باید عددی مثبت باشد."];
            return null;
        }

        if (stages is null || stages.Count == 0)
        {
            errors["stages"] = ["دست‌کم یک مرحلهٔ پرداخت الزامی است."];
            return null;
        }

        if (stages.Any(stage => stage is null))
        {
            errors["stages"] = ["مرحلهٔ پرداخت خالی قابل قبول نیست."];
            return null;
        }

        if (stages.Any(stage => !FitsColumn(stage.Percent ?? 0m) || !FitsColumn(stage.Amount ?? 0m)))
        {
            errors["stages"] = ["درصد یا مبلغ مرحله بیش از ۱۰ رقم اعشار یا ۱۸ رقم صحیح دارد."];
            return null;
        }

        var stageInputs = stages
            .Select(stage => new PaymentPlanStageInput(stage.MethodCode, stage.Percent, stage.Amount))
            .ToList();
        if (!PaymentPlanCalculator.TryBuild(
                currency.Code, amount, stageInputs, allowedMethodCodes: null, out var plan, out var issues))
        {
            errors["stages"] = ["برنامهٔ پرداخت معتبر نیست."];
            return null;
        }

        return new ProformaCommercialTerms(currency.Code, incoterm, lineTerms, plan!);
    }

    // Every Proforma number is stored as decimal(28, 10); SQL Server would round anything finer without a word.
    private static bool FitsColumn(decimal value) =>
        Math.Abs(value) < 1_000_000_000_000_000_000m && decimal.Round(value, 10) == value;

    private static ProformaComparison Compare(Guid proformaId, ProformaRevision from, ProformaRevision to)
    {
        var changed = new List<string>();
        if (from.ValidUntil != to.ValidUntil)
        {
            changed.Add("validUntil");
        }

        if (!string.Equals(from.Terms.CurrencyCode, to.Terms.CurrencyCode, StringComparison.Ordinal))
        {
            changed.Add("currencyCode");
        }

        if (!string.Equals(from.Terms.IncotermCode, to.Terms.IncotermCode, StringComparison.Ordinal))
        {
            changed.Add("incotermCode");
        }

        if (from.Terms.PaymentPlan.FinalAmount != to.Terms.PaymentPlan.FinalAmount)
        {
            changed.Add("finalAmount");
        }

        if (!from.Terms.Lines.SequenceEqual(to.Terms.Lines))
        {
            changed.Add("lines");
        }

        if (!from.Terms.PaymentPlan.Stages.SequenceEqual(to.Terms.PaymentPlan.Stages))
        {
            changed.Add("paymentPlan");
        }

        return new ProformaComparison(
            proformaId,
            from.Id,
            from.RevisionNumber,
            to.Id,
            to.RevisionNumber,
            changed,
            ToRevisionView(from),
            ToRevisionView(to));
    }

    private static ProformaResult<ProformaDetail> MapDomainIssue(ProformaIssue issue) => issue switch
    {
        ProformaIssue.ValidityReasonMissing => Validation<ProformaDetail>("validityChangeReason", "دلیل تغییر تاریخ اعتبار الزامی است."),
        ProformaIssue.NoCommercialChange => Validation<ProformaDetail>("changeReason", "تغییری برای ثبت Revision جدید وجود ندارد."),
        ProformaIssue.RevisionNotFinalized => Validation<ProformaDetail>("status", "ابتدا Revision جاری را نهایی کنید."),
        ProformaIssue.RevisionAlreadyFinalized => Validation<ProformaDetail>("status", "این Revision پیش‌تر نهایی شده و تغییرناپذیر است."),
        ProformaIssue.ReasonMissing or ProformaIssue.ReasonTooLong => Validation<ProformaDetail>("changeReason", "دلیل تغییر الزامی و نباید بیش از حد مجاز باشد."),
        ProformaIssue.NumberMissing => Validation<ProformaDetail>("proformaNumber", "شمارهٔ پیش‌فاکتور الزامی است."),
        ProformaIssue.NumberTooLong => Validation<ProformaDetail>("proformaNumber", $"شمارهٔ پیش‌فاکتور نباید بیش از {TradeDocumentNumber.MaxLength} نویسه باشد."),
        ProformaIssue.NumberInvalid => Validation<ProformaDetail>("proformaNumber", "شمارهٔ پیش‌فاکتور شامل نویسهٔ مجاز نیست."),
        ProformaIssue.ImportCaseMissing or ProformaIssue.ImportCaseFromAnotherCompany => Validation<ProformaDetail>("importCaseId", "پروندهٔ واردات در این شرکت پیدا نشد."),
        ProformaIssue.SellerMissing or ProformaIssue.SellerFromAnotherCompany => Validation<ProformaDetail>("sellerPartyId", "فروشندهٔ انتخاب‌شده در این شرکت پیدا نشد."),
        ProformaIssue.IncotermNotAllowed => Validation<ProformaDetail>("incotermCode", "Incoterm انتخاب‌شده در فهرست مجاز این شرکت نیست."),
        ProformaIssue.IncotermPolicyMissing => new(ProformaOutcome.ProfileUnavailable),
        ProformaIssue.TooManyLines => Validation<ProformaDetail>("lines", "تعداد ردیف‌ها بیش از سقف مجاز است."),
        ProformaIssue.LinesMissing => Validation<ProformaDetail>("lines", "دست‌کم یک ردیف کالا الزامی است."),
        ProformaIssue.PaymentPlanCurrencyMismatch => Validation<ProformaDetail>("currencyCode", "ارز خطوط و برنامهٔ پرداخت یکی نیست."),
        ProformaIssue.ValidUntilInvalid => Validation<ProformaDetail>("validUntil", "تاریخ اعتبار معتبر نیست."),
        _ => Validation<ProformaDetail>("proforma", "تغییر ثبت نشد."),
    };

    private static ProformaOutcome MapCapIssue(CurrentProformaCapIssue issue) => issue switch
    {
        CurrentProformaCapIssue.CapReached => ProformaOutcome.CapReached,
        _ => ProformaOutcome.CapUnavailable,
    };

    private static ProformaResult<T> Validation<T>(string field, string message) =>
        new(ProformaOutcome.ValidationFailed, Errors: new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [field] = [message],
        });

    // The store only guards the interval between this request's read and its save; the version the user saw
    // must be compared here. A missing token is already a validation error of the operation.
    private static bool IsStale(byte[]? token, ProformaUpdateState state) =>
        token is not null && !token.AsSpan().SequenceEqual(state.RowVersion);

    private static bool TryParseRowVersion(string? value, out byte[]? token)
    {
        token = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var buffer = new byte[RowVersionLength + 4];
        if (!Convert.TryFromBase64String(value, buffer, out var written) || written != RowVersionLength)
        {
            return false;
        }

        token = buffer[..written];
        return true;
    }

    private async Task<bool> IsModuleEnabledAsync(
        Guid companyId,
        bool isWriteIntent,
        CancellationToken cancellationToken) =>
        companyId != Guid.Empty &&
        await entitlement.IsEnabledForCompanyAsync(companyId, isWriteIntent, cancellationToken);

    /// <summary>
    /// Reads the Proforma again to return the detail with the RowVersion of that read. A write response always carries
    /// the token the client needs for its next write, so the form never has to guess it.
    /// </summary>
    private async Task<ProformaDetail> DetailWithFreshRowVersionAsync(
        TradeCompanyAccessContext context, Proforma proforma, DateOnly today, CancellationToken cancellationToken)
    {
        var state = await store.FindWithRowVersionAsync(context.TenantId, context.CompanyId, proforma.Id, cancellationToken);
        // The save just succeeded, so the read must find it. Success is never reported without a concurrency token.
        return state is null
            ? throw new InvalidOperationException("The saved Proforma could not be read back.")
            : ToDetail(state.Proforma, today, ToBase64(state.RowVersion));
    }

    private static string ToBase64(byte[] token) => Convert.ToBase64String(token);

    private static ProformaDetail ToDetail(Proforma proforma, DateOnly today, string rowVersion) => new(
        proforma.Id,
        proforma.Number.Display,
        proforma.ImportCaseId,
        proforma.SellerPartyId,
        proforma.Status.ToString(),
        proforma.CurrentRevision.RevisionNumber,
        proforma.CurrentValidUntil,
        proforma.CurrentValidUntil < today,
        proforma.CreatedByUserId,
        DateTime.SpecifyKind(proforma.CreatedAtUtc, DateTimeKind.Utc),
        proforma.UpdatedByUserId,
        proforma.UpdatedAtUtc is null ? null : DateTime.SpecifyKind(proforma.UpdatedAtUtc.Value, DateTimeKind.Utc),
        proforma.Revisions.Select(ToSummary).ToList(),
        proforma.ValidityChanges.Select(change => new ProformaValidityChangeView(
            change.RevisionId, change.PreviousValidUntil, change.NewValidUntil, change.Reason, change.ChangedByUserId,
            DateTime.SpecifyKind(change.ChangedAtUtc, DateTimeKind.Utc))).ToList(),
        rowVersion);

    private static ProformaRevisionSummary ToSummary(ProformaRevision revision) => new(
        revision.Id,
        revision.RevisionNumber,
        revision.ValidUntil,
        revision.IsFinalized,
        revision.Reason,
        revision.CreatedByUserId,
        DateTime.SpecifyKind(revision.CreatedAtUtc, DateTimeKind.Utc),
        revision.FinalizedByUserId is null ? null : revision.FinalizedByUserId,
        revision.FinalizedAtUtc is null ? null : DateTime.SpecifyKind(revision.FinalizedAtUtc.Value, DateTimeKind.Utc));

    private static ProformaRevisionView ToRevisionView(ProformaRevision revision) => new(
        revision.Id,
        revision.RevisionNumber,
        revision.ValidUntil,
        revision.Terms.CurrencyCode,
        revision.Terms.IncotermCode,
        revision.Reason,
        revision.IsFinalized,
        revision.CreatedByUserId,
        DateTime.SpecifyKind(revision.CreatedAtUtc, DateTimeKind.Utc),
        revision.FinalizedByUserId,
        revision.FinalizedAtUtc is null ? null : DateTime.SpecifyKind(revision.FinalizedAtUtc.Value, DateTimeKind.Utc),
        revision.Terms.PaymentPlan.FinalAmount,
        revision.Terms.Lines.Select((line, index) => new ProformaLineView(
            index + 1,
            line.ProductId,
            line.HsCode,
            line.ProductName,
            line.Quantity.TradeUnitCode,
            line.Quantity.TradeQuantity,
            line.Quantity.BaseUnitCode,
            line.Quantity.BaseQuantity,
            line.UnitPrice)).ToList(),
        revision.Terms.PaymentPlan.Stages.Select(stage => new ProformaPaymentStageView(
            stage.Sequence,
            stage.MethodCode,
            stage.Percent,
            stage.Amount)).ToList());
}

/// <summary>Ordinal Guid comparer so a line list never reports a duplicate product with a different casing.</summary>
internal sealed class GuidComparer : IEqualityComparer<Guid>
{
    public static readonly GuidComparer Instance = new();

    public bool Equals(Guid x, Guid y) => x.Equals(y);

    public int GetHashCode(Guid obj) => obj.GetHashCode();
}
