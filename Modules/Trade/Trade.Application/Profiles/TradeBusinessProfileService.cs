using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.Licensing;
using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Profiles;

namespace Faranou.Modules.Trade.Application.Profiles;

/// <summary>Detail of one published profile version as served to the client (no tenant/company identifiers).</summary>
public sealed record TradeBusinessProfileDetail(
    int ProfileVersion,
    int MaxItemsPerCase,
    int MaxItemsPerProforma,
    int MaxCurrentProformasPerCase,
    bool AllowProformaSellerChange,
    int MaxCurrentOrderRegistrationsPerCase,
    IReadOnlyList<string> AllowedIncoterms,
    bool IsInitialVersion,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc);

/// <summary>The version history of one company, lowest version first.</summary>
public sealed record TradeBusinessProfileVersionsResponse(IReadOnlyList<TradeBusinessProfileVersionSummary> Versions);

/// <summary>Publish request. The version number is never client input: the service derives it from the active version.</summary>
public sealed record PublishTradeBusinessProfileRequest(
    int? MaxItemsPerCase,
    int? MaxItemsPerProforma,
    int? MaxCurrentProformasPerCase,
    bool? AllowProformaSellerChange,
    int? MaxCurrentOrderRegistrationsPerCase,
    IReadOnlyList<string?>? AllowedIncoterms);

public enum TradeBusinessProfileOutcome
{
    Success = 1,
    ValidationFailed = 2,
    NotFound = 3,
    DuplicateVersion = 4,
    ModuleUnavailable = 5,
}

public sealed record TradeBusinessProfileResult<T>(
    TradeBusinessProfileOutcome Outcome,
    T? Value = default,
    IReadOnlyDictionary<string, string[]>? Errors = null);

/// <summary>
/// Business profile use cases (S3-1). The tenant and company come only from the server-validated
/// <see cref="TradeCompanyAccessContext" /> passed by the caller, never from a request body. Published
/// versions are immutable: publishing always appends the next version, so there is no update or delete.
/// Validation messages never echo the submitted value.
/// </summary>
public sealed class TradeBusinessProfileService
{
    private readonly ITradeBusinessProfileStore store;
    private readonly TimeProvider timeProvider;
    private readonly ITradeModuleEntitlement entitlement;

    public TradeBusinessProfileService(
        ITradeBusinessProfileStore store,
        TimeProvider timeProvider,
        ITradeModuleEntitlement entitlement)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        this.entitlement = entitlement ?? throw new ArgumentNullException(nameof(entitlement));
    }

    public async Task<TradeBusinessProfileResult<TradeBusinessProfileDetail>> GetActiveAsync(
        TradeCompanyAccessContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: false, cancellationToken))
        {
            return new(TradeBusinessProfileOutcome.ModuleUnavailable);
        }

        var snapshot = await store.FindActiveAsync(context.TenantId, context.CompanyId, cancellationToken);
        return snapshot is null
            ? new(TradeBusinessProfileOutcome.NotFound)
            : new(TradeBusinessProfileOutcome.Success, ToDetail(snapshot));
    }

    public async Task<TradeBusinessProfileResult<TradeBusinessProfileVersionsResponse>> ListVersionsAsync(
        TradeCompanyAccessContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: false, cancellationToken))
        {
            return new(TradeBusinessProfileOutcome.ModuleUnavailable);
        }

        var versions = await store.ListVersionsAsync(context.TenantId, context.CompanyId, cancellationToken);
        // Versions are append-only, so an empty history means the company has never published a profile.
        // That is the same "no profile yet" state the active read answers with NotFound: serving an empty
        // 200 list would differ from the documented contract (404 until the first publish) and would blur
        // the difference between "no profile at all" and "a company that owns nothing here".
        return versions.Count == 0
            ? new(TradeBusinessProfileOutcome.NotFound)
            : new(TradeBusinessProfileOutcome.Success, new TradeBusinessProfileVersionsResponse(versions));
    }

    public async Task<TradeBusinessProfileResult<TradeBusinessProfileDetail>> GetVersionAsync(
        TradeCompanyAccessContext context,
        int profileVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (profileVersion < 1)
        {
            return Validation("profileVersion", "شمارهٔ نسخه باید عددی بزرگ‌تر از صفر باشد.");
        }

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: false, cancellationToken))
        {
            return new(TradeBusinessProfileOutcome.ModuleUnavailable);
        }

        var snapshot = await store.FindVersionAsync(context.TenantId, context.CompanyId, profileVersion, cancellationToken);
        return snapshot is null
            ? new(TradeBusinessProfileOutcome.NotFound)
            : new(TradeBusinessProfileOutcome.Success, ToDetail(snapshot));
    }

    /// <summary>
    /// Publishes the next profile version. The first publish of a company is version 1; every later publish is the
    /// active version plus one. A concurrent publish of the same version number loses the unique index and answers
    /// <see cref="TradeBusinessProfileOutcome.DuplicateVersion" /> (the caller re-reads the winner).
    /// </summary>
    public async Task<TradeBusinessProfileResult<TradeBusinessProfileDetail>> PublishAsync(
        TradeCompanyAccessContext context,
        PublishTradeBusinessProfileRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);

        if (!await IsModuleEnabledAsync(context.CompanyId, isWriteIntent: true, cancellationToken))
        {
            return new(TradeBusinessProfileOutcome.ModuleUnavailable);
        }

        var validated = Validate(request, out var errors);
        if (validated is null)
        {
            return new(TradeBusinessProfileOutcome.ValidationFailed, Errors: errors);
        }

        var active = await store.FindActiveAsync(context.TenantId, context.CompanyId, cancellationToken);
        TradeBusinessProfile? profile;
        TradeBusinessProfileIssue issue;
        if (active is null)
        {
            TradeBusinessProfile.TryCreate(
                context.TenantId,
                context.CompanyId,
                profileVersion: 1,
                validated.MaxItemsPerCase,
                validated.MaxItemsPerProforma,
                validated.MaxCurrentProformasPerCase,
                validated.AllowProformaSellerChange,
                validated.MaxCurrentOrderRegistrationsPerCase,
                out profile,
                out issue);
        }
        else
        {
            active.Profile.TryCreateNextVersion(
                validated.MaxItemsPerCase,
                validated.MaxItemsPerProforma,
                validated.MaxCurrentProformasPerCase,
                validated.AllowProformaSellerChange,
                validated.MaxCurrentOrderRegistrationsPerCase,
                out profile,
                out issue);
        }

        // The inputs were just validated against the same rules, so this is only a structural guard:
        // it never turns a domain refusal into a client-visible value.
        if (profile is null || issue != TradeBusinessProfileIssue.None)
        {
            return new(TradeBusinessProfileOutcome.ValidationFailed, Errors: new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["profile"] = ["مقادیر پروفایل قابل انتشار نیست."],
            });
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var outcome = await store.AddAsync(
            profile,
            validated.AllowedIncoterms,
            context.UserId,
            now,
            cancellationToken);
        if (outcome == TradeBusinessProfileSaveOutcome.DuplicateVersion)
        {
            return new(TradeBusinessProfileOutcome.DuplicateVersion);
        }

        return new(TradeBusinessProfileOutcome.Success, ToDetail(profile, validated.AllowedIncoterms, isInitial: active is null, context.UserId, now));
    }

    private static TradeBusinessProfileResult<TradeBusinessProfileDetail> Validation(string field, string message) =>
        new(TradeBusinessProfileOutcome.ValidationFailed, Errors: new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [field] = [message],
        });

    private async Task<bool> IsModuleEnabledAsync(
        Guid companyId,
        bool isWriteIntent,
        CancellationToken cancellationToken) =>
        companyId != Guid.Empty &&
        await entitlement.IsEnabledForCompanyAsync(companyId, isWriteIntent, cancellationToken);

    private sealed record ValidatedPublish(
        int MaxItemsPerCase,
        int MaxItemsPerProforma,
        int MaxCurrentProformasPerCase,
        bool AllowProformaSellerChange,
        int MaxCurrentOrderRegistrationsPerCase,
        CompanyIncotermPolicy AllowedIncoterms);

    private static ValidatedPublish? Validate(
        PublishTradeBusinessProfileRequest request,
        out Dictionary<string, string[]> errors)
    {
        errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        int maxItemsPerCase;
        if (request.MaxItemsPerCase is { } itemsPerCase && itemsPerCase >= 1)
        {
            maxItemsPerCase = itemsPerCase;
        }
        else
        {
            errors["maxItemsPerCase"] = ["سقف کالای هر پرونده الزامی و باید حداقل ۱ باشد."];
            maxItemsPerCase = 0;
        }

        int maxItemsPerProforma;
        if (request.MaxItemsPerProforma is { } itemsPerProforma && itemsPerProforma >= 1)
        {
            maxItemsPerProforma = itemsPerProforma;
        }
        else
        {
            errors["maxItemsPerProforma"] = ["سقف کالای هر پیش‌فاکتور الزامی و باید حداقل ۱ باشد."];
            maxItemsPerProforma = 0;
        }

        int maxCurrentProformas;
        if (request.MaxCurrentProformasPerCase is { } currentProformas && currentProformas >= 1)
        {
            maxCurrentProformas = currentProformas;
        }
        else
        {
            errors["maxCurrentProformasPerCase"] = ["سقف پیش‌فاکتورهای جاری هر پرونده الزامی و باید حداقل ۱ باشد."];
            maxCurrentProformas = 0;
        }

        int maxCurrentOrderRegistrations;
        if (request.MaxCurrentOrderRegistrationsPerCase is { } currentOrders && currentOrders >= 1)
        {
            maxCurrentOrderRegistrations = currentOrders;
        }
        else
        {
            errors["maxCurrentOrderRegistrationsPerCase"] = ["سقف ثبت‌سفارش‌های جاری هر پرونده الزامی و باید حداقل ۱ باشد."];
            maxCurrentOrderRegistrations = 0;
        }

        bool allowSellerChange = request.AllowProformaSellerChange ?? false;

        CompanyIncotermPolicy? policy = null;
        if (request.AllowedIncoterms is null || request.AllowedIncoterms.Count == 0)
        {
            errors["allowedIncoterms"] = ["فهرست اینکوترمز مجاز الزامی است؛ برای بدون محدودیت همهٔ قواعد کاتالوگ را بفرستید."];
        }
        else if (!CompanyIncotermPolicy.TryCreate(request.AllowedIncoterms, out policy, out var policyIssue))
        {
            errors["allowedIncoterms"] = [policyIssue switch
            {
                CompanyIncotermPolicyIssue.Empty => "فهرست اینکوترمز مجاز نمی‌تواند خالی باشد.",
                CompanyIncotermPolicyIssue.UnknownCode => "اینکوترمز باید از قواعد کاتالوگ Incoterms 2020 باشد.",
                _ => "هر قاعدهٔ اینکوترمز فقط یک بار می‌آید.",
            }];
        }

        return errors.Count > 0
            ? null
            : new ValidatedPublish(
                maxItemsPerCase, maxItemsPerProforma, maxCurrentProformas, allowSellerChange,
                maxCurrentOrderRegistrations, policy!);
    }

    private static TradeBusinessProfileDetail ToDetail(
        TradeBusinessProfileSnapshot snapshot) =>
        ToDetail(
            snapshot.Profile,
            snapshot.AllowedIncoterms,
            isInitial: snapshot.Profile.ProfileVersion == 1,
            snapshot.CreatedByUserId,
            snapshot.CreatedAtUtc);

    private static TradeBusinessProfileDetail ToDetail(
        TradeBusinessProfile profile,
        CompanyIncotermPolicy allowedIncoterms,
        bool isInitial,
        Guid createdByUserId,
        DateTime createdAtUtc) => new(
        profile.ProfileVersion,
        profile.MaxItemsPerCase,
        profile.MaxItemsPerProforma,
        profile.MaxCurrentProformasPerCase,
        profile.AllowProformaSellerChange,
        profile.MaxCurrentOrderRegistrationsPerCase,
        [.. allowedIncoterms.AllowedCodes],
        isInitial,
        createdByUserId,
        DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc));
}
