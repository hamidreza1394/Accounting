using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.Licensing;
using Faranou.Modules.Trade.Application.Profiles;
using Faranou.Modules.Trade.Application.Products;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;

namespace Faranou.Modules.Trade.Application.ImportCases;

/// <summary>
/// ImportCase use cases (S3-2). The tenant and company come only from the server-validated
/// <see cref="TradeCompanyAccessContext" /> passed by the caller, never from a request body; a case number,
/// a product identifier or a replaced-case identifier are values the user supplies, but the ownership they act
/// on is always the resolved pair of the current context. The item cap and profile version of a new case come
/// from the company's active profile version — no default cap is invented here (D-123 item 11, D-124 item 2).
/// Every goods change after creation goes through the domain methods, so it carries a reason and lands in the
/// append-only history, and a locked case never changes its lines. Validation messages never echo a submitted value.
/// </summary>
/// <remarks>
/// Product ownership note (documented gap, not a workaround): the product master data is still tenant-scoped
/// (the D-119/D-120 legacy rename lives in its own approved slice), so the snapshot's <c>CompanyId</c> is the
/// case's own server-resolved company — a case can only carry goods onto itself, and the store keeps every
/// case, line and history row bound to the resolved pair. No client-supplied company identifier is trusted.
/// </remarks>
public sealed class ImportCaseService
{
    public const int MaxSearchLength = 100;
    public const int MaxPage = 100_000;
    public const int MaxPageSize = 100;
    public const int DefaultPageSize = 20;

    private readonly IImportCaseStore store;
    private readonly ITradeBusinessProfileStore profileStore;
    private readonly IProductStore productStore;
    private readonly TimeProvider timeProvider;
    private readonly ITradeModuleEntitlement entitlement;

    public ImportCaseService(
        IImportCaseStore store,
        ITradeBusinessProfileStore profileStore,
        IProductStore productStore,
        TimeProvider timeProvider,
        ITradeModuleEntitlement entitlement)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
        this.productStore = productStore ?? throw new ArgumentNullException(nameof(productStore));
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        this.entitlement = entitlement ?? throw new ArgumentNullException(nameof(entitlement));
    }

    public async Task<ImportCaseResult<ImportCaseListResponse>> ListAsync(
        TradeCompanyAccessContext context,
        ImportCaseListQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: false, cancellationToken))
        {
            return new(ImportCaseOutcome.ModuleUnavailable);
        }

        var search = query.Search?.Trim();
        if (search is { Length: > MaxSearchLength })
        {
            return new ImportCaseResult<ImportCaseListResponse>(
                ImportCaseOutcome.ValidationFailed,
                Errors: new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["search"] = ["عبارت جست‌وجو بیش از حد طولانی است."],
                });
        }

        var page = Math.Clamp(query.Page, 1, MaxPage);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var result = await store.ListAsync(
            context.TenantId,
            context.CompanyId,
            new ImportCaseListFilter(string.IsNullOrEmpty(search) ? null : search, (page - 1) * pageSize, pageSize),
            cancellationToken);

        return new(ImportCaseOutcome.Success, new ImportCaseListResponse(result.Items, page, pageSize, result.TotalCount));
    }

    public async Task<ImportCaseResult<ImportCaseDetail>> GetAsync(
        TradeCompanyAccessContext context,
        Guid importCaseId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: false, cancellationToken))
        {
            return new(ImportCaseOutcome.ModuleUnavailable);
        }

        var importCase = await store.FindAsync(context.TenantId, context.CompanyId, importCaseId, cancellationToken);
        return importCase is null
            ? new(ImportCaseOutcome.NotFound)
            : new(ImportCaseOutcome.Success, ToDetail(importCase));
    }

    /// <summary>
    /// Creates a case of the resolved company. The item cap and profile version are read from the company's
    /// active profile version; without one the creation answers <see cref="ImportCaseOutcome.ProfileUnavailable" />
    /// (the caller maps it to 409 <c>trade_profile_unavailable</c>). Each product is resolved through the
    /// product store of the tenant; a product the store does not return is refused, never fabricated. A
    /// concurrent case with the same normalized number loses the unique index and answers
    /// <see cref="ImportCaseOutcome.DuplicateCaseNumber" />.
    /// </summary>
    public async Task<ImportCaseResult<ImportCaseDetail>> CreateAsync(
        TradeCompanyAccessContext context,
        CreateImportCaseRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: true, cancellationToken))
        {
            return new(ImportCaseOutcome.ModuleUnavailable);
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var caseNumber = request.CaseNumber?.Trim();
        if (string.IsNullOrEmpty(caseNumber))
        {
            errors["caseNumber"] = ["شمارهٔ پرونده الزامی است."];
        }

        var replacementReason = request.ReplacementReason?.Trim();
        var replacementEvidence = request.ReplacementEvidenceReference?.Trim();
        if (request.ReplacesImportCaseId is { } replacementRequest && replacementRequest == Guid.Empty)
        {
            errors["replacesImportCaseId"] = ["شناسهٔ پروندهٔ جایگزین‌شونده معتبر نیست."];
        }

        if (request.ReplacesImportCaseId is not null && replacementReason is null)
        {
            errors["replacementReason"] = ["دلیل جایگزینی پرونده الزامی است."];
        }

        if (request.ReplacesImportCaseId is not null && replacementEvidence is null)
        {
            errors["replacementEvidenceReference"] = ["مدرک قابل ردیابی برای جایگزینی پرونده الزامی است."];
        }

        if (replacementReason is { Length: > ImportCase.MaxReasonLength })
        {
            errors["replacementReason"] = [$"دلیل جایگزینی نباید بیش از {ImportCase.MaxReasonLength} نویسه باشد."];
        }

        if (replacementEvidence is { Length: > ImportCase.MaxEvidenceReferenceLength })
        {
            errors["replacementEvidenceReference"] = [$"مدرک جایگزینی نباید بیش از {ImportCase.MaxEvidenceReferenceLength} نویسه باشد."];
        }

        if (request.ProductIds is null)
        {
            errors["productIds"] = ["فهرست کالاهای پرونده باید ارسال شود (خالی هم مجاز است)."];
        }

        if (errors.Count > 0)
        {
            return new(ImportCaseOutcome.ValidationFailed, Errors: errors);
        }

        var activeProfile = await profileStore.FindActiveAsync(context.TenantId, context.CompanyId, cancellationToken);
        if (activeProfile is null)
        {
            return new(ImportCaseOutcome.ProfileUnavailable);
        }

        // Cheap pre-check before any product resolution: the domain would refuse an over-cap case anyway,
        // but resolving hundreds of repeated identifiers first would waste a lookup per identifier.
        if (request.ProductIds!.Count > activeProfile.Profile.MaxItemsPerCase)
        {
            return Validation("productIds", $"تعداد کالاهای پرونده نمی‌تواند بیش از سقف مجاز ({activeProfile.Profile.MaxItemsPerCase}) باشد.");
        }

        ImportCase? replaced = null;
        if (request.ReplacesImportCaseId is { } replacedId && replacedId != Guid.Empty)
        {
            replaced = await store.FindAsync(context.TenantId, context.CompanyId, replacedId, cancellationToken);
            if (replaced is null)
            {
                return Validation("replacesImportCaseId", "پروندهٔ جایگزین‌شونده در این شرکت پیدا نشد.");
            }
        }

        var initialProducts = new List<ImportCaseProduct>();
        foreach (var productId in request.ProductIds!)
        {
            if (productId is not { } id || id == Guid.Empty)
            {
                return Validation("productIds", "شناسهٔ کالای انتخاب‌شده معتبر نیست.");
            }

            // Products are written through the period-bound context, whose TenantId carries the company
            // identifier (D-059/D-060, pre-backfill D-092); the product rows are therefore keyed by the
            // company. This company-scoped context carries the real core tenant in TenantId, so the
            // lookup must use CompanyId — a dedicated tenant would otherwise miss its own products.
            var product = await productStore.FindAsync(context.CompanyId, id, cancellationToken);
            if (product is null)
            {
                return Validation("productIds", "یکی از کالاهای انتخاب‌شده در این شرکت پیدا نشد؛ انتخاب را دوباره انجام دهید.");
            }

            if (!ImportCaseProduct.TryCreate(product.Id, context.CompanyId, product.Code, product.Name, product.HsCode, out var snapshot, out _))
            {
                // Lengths of Product and of the snapshot are identical, so this is a structural guard only.
                return Validation("productIds", "مشخصات کالای انتخاب‌شده قابل ثبت روی پرونده نیست.");
            }

            initialProducts.Add(snapshot!);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var newCaseId = Guid.NewGuid();
        ImportCase? importCase;
        ImportCaseIssue issue;
        bool created;
        if (replaced is null)
        {
            created = ImportCase.TryCreate(
                newCaseId, context.TenantId, context.CompanyId, caseNumber,
                activeProfile.Profile.ProfileVersion, activeProfile.Profile.MaxItemsPerCase,
                initialProducts, context.UserId, now, out importCase, out issue);
        }
        else
        {
            created = ImportCase.TryCreateReplacement(
                replaced, replacementReason, replacementEvidence,
                newCaseId, context.TenantId, context.CompanyId, caseNumber,
                activeProfile.Profile.ProfileVersion, activeProfile.Profile.MaxItemsPerCase,
                initialProducts, context.UserId, now, out importCase, out issue);
        }

        // The inputs were just validated against the same rules; this maps a domain refusal to its
        // field without ever echoing the rejected value.
        if (!created || importCase is null)
        {
            return MapCreationIssue(issue);
        }

        if (await store.CaseNumberExistsAsync(context.TenantId, context.CompanyId, importCase.CaseNumber.Normalized, null, cancellationToken))
        {
            return new(ImportCaseOutcome.DuplicateCaseNumber);
        }

        var outcome = await store.AddAsync(importCase, cancellationToken);
        return outcome == ImportCaseSaveOutcome.DuplicateCaseNumber
            ? new(ImportCaseOutcome.DuplicateCaseNumber)
            : new(ImportCaseOutcome.Success, ToDetail(importCase));
    }

    public async Task<ImportCaseResult<ImportCaseDetail>> AddItemAsync(
        TradeCompanyAccessContext context,
        Guid importCaseId,
        AddImportCaseItemRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: true, cancellationToken))
        {
            return new(ImportCaseOutcome.ModuleUnavailable);
        }

        if (ValidateReason(request.Reason, "reason", out var errors))
        {
            return new(ImportCaseOutcome.ValidationFailed, Errors: errors);
        }

        if (request.ProductId is not { } productId || productId == Guid.Empty)
        {
            return Validation("productId", "کالای ردیف جدید الزامی است.");
        }

        var state = await store.FindForUpdateAsync(context.TenantId, context.CompanyId, importCaseId, cancellationToken);
        if (state is null)
        {
            return new(ImportCaseOutcome.NotFound);
        }

        if (state.ImportCase.AreItemsLocked)
        {
            return new(ImportCaseOutcome.ItemsLocked);
        }

        var product = await ResolveProductSnapshotAsync(context, productId, cancellationToken);
        if (product is null)
        {
            return Validation("productId", "کالای انتخاب‌شده در این شرکت پیدا نشد؛ انتخاب را دوباره انجام دهید.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var issue = state.ImportCase.AddItem(product, request.Reason, context.UserId, now);
        if (issue != ImportCaseIssue.None)
        {
            return MapMutationIssue(issue, "productId");
        }

        return await SaveAsync(context, state, now, cancellationToken);
    }

    public async Task<ImportCaseResult<ImportCaseDetail>> ReplaceItemAsync(
        TradeCompanyAccessContext context,
        Guid importCaseId,
        int lineNumber,
        ReplaceImportCaseItemRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: true, cancellationToken))
        {
            return new(ImportCaseOutcome.ModuleUnavailable);
        }

        if (ValidateReason(request.Reason, "reason", out var errors))
        {
            return new(ImportCaseOutcome.ValidationFailed, Errors: errors);
        }

        if (request.ProductId is not { } productId || productId == Guid.Empty)
        {
            return Validation("productId", "کالای جدید ردیف الزامی است.");
        }

        var state = await store.FindForUpdateAsync(context.TenantId, context.CompanyId, importCaseId, cancellationToken);
        if (state is null)
        {
            return new(ImportCaseOutcome.NotFound);
        }

        if (state.ImportCase.AreItemsLocked)
        {
            return new(ImportCaseOutcome.ItemsLocked);
        }

        var product = await ResolveProductSnapshotAsync(context, productId, cancellationToken);
        if (product is null)
        {
            return Validation("productId", "کالای انتخاب‌شده در این شرکت پیدا نشد؛ انتخاب را دوباره انجام دهید.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var issue = state.ImportCase.ReplaceItem(lineNumber, product, request.Reason, context.UserId, now);
        if (issue != ImportCaseIssue.None)
        {
            return MapMutationIssue(issue, "productId");
        }

        return await SaveAsync(context, state, now, cancellationToken);
    }

    public async Task<ImportCaseResult<ImportCaseDetail>> RemoveItemAsync(
        TradeCompanyAccessContext context,
        Guid importCaseId,
        int lineNumber,
        RemoveImportCaseItemRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: true, cancellationToken))
        {
            return new(ImportCaseOutcome.ModuleUnavailable);
        }

        if (ValidateReason(request.Reason, "reason", out var errors))
        {
            return new(ImportCaseOutcome.ValidationFailed, Errors: errors);
        }

        var state = await store.FindForUpdateAsync(context.TenantId, context.CompanyId, importCaseId, cancellationToken);
        if (state is null)
        {
            return new(ImportCaseOutcome.NotFound);
        }

        if (state.ImportCase.AreItemsLocked)
        {
            return new(ImportCaseOutcome.ItemsLocked);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var issue = state.ImportCase.RemoveItem(lineNumber, request.Reason, context.UserId, now);
        if (issue != ImportCaseIssue.None)
        {
            return MapMutationIssue(issue, fieldKey: null);
        }

        return await SaveAsync(context, state, now, cancellationToken);
    }

    private async Task<ImportCaseResult<ImportCaseDetail>> SaveAsync(
        TradeCompanyAccessContext context,
        ImportCaseUpdateState state,
        DateTime occurredAtUtc,
        CancellationToken cancellationToken)
    {
        var outcome = await store.SaveChangesAsync(
            context.TenantId, context.CompanyId, state.ImportCase, context.UserId, occurredAtUtc, state.RowVersion, cancellationToken);
        return outcome switch
        {
            ImportCaseSaveOutcome.Saved => new(ImportCaseOutcome.Success, ToDetail(state.ImportCase)),
            ImportCaseSaveOutcome.NotFound => new(ImportCaseOutcome.NotFound),
            ImportCaseSaveOutcome.ConcurrencyConflict => new(ImportCaseOutcome.ConcurrencyConflict),
            // The case number never changes on an item save; a duplicate answer here would be a store contract break.
            _ => throw new InvalidOperationException("Unexpected import case save outcome for an item change."),
        };
    }

    private async Task<ImportCaseProduct?> ResolveProductSnapshotAsync(
        TradeCompanyAccessContext context,
        Guid productId,
        CancellationToken cancellationToken)
    {
        // Products are keyed by the company identifier in the tenant column (see CreateAsync); the
        // company-scoped TenantId is the real core tenant and would miss them on dedicated tenants.
        var product = await productStore.FindAsync(context.CompanyId, productId, cancellationToken);
        if (product is null ||
            !ImportCaseProduct.TryCreate(product.Id, context.CompanyId, product.Code, product.Name, product.HsCode, out var snapshot, out _) ||
            snapshot is null)
        {
            return null;
        }

        return snapshot;
    }

    private static ImportCaseResult<ImportCaseDetail> MapCreationIssue(ImportCaseIssue issue) => issue switch
    {
        ImportCaseIssue.CaseNumberMissing => Validation("caseNumber", "شمارهٔ پرونده الزامی است."),
        ImportCaseIssue.CaseNumberTooLong => Validation("caseNumber", $"شمارهٔ پرونده نباید بیش از {TradeDocumentNumber.MaxLength} نویسه باشد."),
        ImportCaseIssue.CaseNumberInvalid => Validation("caseNumber", "شمارهٔ پرونده شامل نویسهٔ مجاز نیست."),
        ImportCaseIssue.ProductAlreadyOnCase => Validation("productIds", "هر کالا فقط یک بار می‌تواند روی پرونده بیاید."),
        ImportCaseIssue.TooManyItems => Validation("productIds", "تعداد کالاهای پرونده بیش از سقف نسخهٔ فعال پروفایل است."),
        ImportCaseIssue.ReplacedCaseMissing or ImportCaseIssue.ReplacedCaseFromAnotherCompany =>
            Validation("replacesImportCaseId", "پروندهٔ جایگزین‌شونده در این شرکت پیدا نشد."),
        ImportCaseIssue.ReasonMissing or ImportCaseIssue.ReasonTooLong =>
            Validation("replacementReason", "دلیل جایگزینی پرونده الزامی است و نباید بیش از حد مجاز باشد."),
        ImportCaseIssue.EvidenceMissing or ImportCaseIssue.EvidenceTooLong =>
            Validation("replacementEvidenceReference", "مدرک قابل ردیابی جایگزینی الزامی است و نباید بیش از حد مجاز باشد."),
        ImportCaseIssue.ReplacesItself => Validation("replacesImportCaseId", "پرونده نمی‌تواند خودش را جایگزین کند."),
        _ => Validation("caseNumber", "مشخصات پرونده قابل ثبت نیست."),
    };

    private static ImportCaseResult<ImportCaseDetail> MapMutationIssue(ImportCaseIssue issue, string? fieldKey) => issue switch
    {
        ImportCaseIssue.ItemsLocked => new(ImportCaseOutcome.ItemsLocked),
        ImportCaseIssue.LineNotFound => new(ImportCaseOutcome.NotFound),
        ImportCaseIssue.ReasonMissing or ImportCaseIssue.ReasonTooLong =>
            Validation("reason", "دلیل تغییر الزامی است و نباید بیش از حد مجاز باشد."),
        ImportCaseIssue.ProductAlreadyOnCase => Validation(fieldKey ?? "productId", "هر کالا فقط یک بار می‌تواند روی پرونده بیاید."),
        ImportCaseIssue.SameProduct => Validation(fieldKey ?? "productId", "کالای جدید ردیف باید با کالای فعلی آن متفاوت باشد."),
        ImportCaseIssue.TooManyItems => Validation(fieldKey ?? "productId", "تعداد کالاهای پرونده بیش از سقف نسخهٔ ثبت‌شدهٔ پرونده است."),
        _ => Validation(fieldKey ?? "productId", "تغییر ردیف قابل ثبت نیست."),
    };

    private static bool ValidateReason(string? reason, string fieldKey, out Dictionary<string, string[]> errors)
    {
        var trimmed = reason?.Trim();
        errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(trimmed))
        {
            errors[fieldKey] = ["دلیل این تغییر الزامی است."];
            return true;
        }

        if (trimmed.Length > ImportCase.MaxReasonLength)
        {
            errors[fieldKey] = [$"دلیل تغییر نباید بیش از {ImportCase.MaxReasonLength} نویسه باشد."];
            return true;
        }

        return false;
    }

    private static ImportCaseResult<ImportCaseDetail> Validation(string field, string message) =>
        new(ImportCaseOutcome.ValidationFailed, Errors: new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [field] = [message],
        });

    private async Task<bool> IsModuleEnabledAsync(
        Guid companyId,
        bool isWriteIntent,
        CancellationToken cancellationToken) =>
        companyId != Guid.Empty &&
        await entitlement.IsEnabledForCompanyAsync(companyId, isWriteIntent, cancellationToken);

    private static ImportCaseProductView ToProductView(ImportCaseProduct product) =>
        new(product.ProductId, product.Code, product.Name, product.HsCode);

    private static ImportCaseDetail ToDetail(ImportCase importCase) => new(
        importCase.Id,
        importCase.CaseNumber.Display,
        importCase.ProfileVersion,
        importCase.MaxItemsPerCase,
        importCase.CreatedByUserId,
        DateTime.SpecifyKind(importCase.CreatedAtUtc, DateTimeKind.Utc),
        importCase.ReplacesImportCaseId,
        importCase.ReplacementReason,
        importCase.ReplacementEvidenceReference,
        importCase.ItemsLockedByOrderRegistrationId,
        importCase.ItemsLockedAtUtc is { } lockedAt ? DateTime.SpecifyKind(lockedAt, DateTimeKind.Utc) : null,
        importCase.AreItemsLocked,
        [.. importCase.Items.Select(item => new ImportCaseItemView(item.LineNumber, ToProductView(item.Product)))],
        [.. importCase.ItemHistory.Select(change => new ImportCaseHistoryEntryView(
            change.Sequence,
            change.Kind.ToString(),
            change.LineNumber,
            change.PreviousProduct is null ? null : ToProductView(change.PreviousProduct),
            change.NewProduct is null ? null : ToProductView(change.NewProduct),
            change.Reason,
            change.ActorUserId,
            DateTime.SpecifyKind(change.OccurredAtUtc, DateTimeKind.Utc)))]);
}
