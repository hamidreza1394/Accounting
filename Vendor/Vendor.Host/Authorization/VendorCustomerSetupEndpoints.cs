using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Customer setup wizard progress and customer summary (D-127, docs/VENDOR_CUSTOMER_SETUP.md).
/// The wizard stores only the current step and links to existing records; it never issues,
/// activates or deactivates anything. Every "verified" step and status is recomputed from
/// persisted evidence on each response. Mutations require anti-forgery, RowVersion and audit.
/// </summary>
public static class VendorCustomerSetupEndpoints
{
    private const string LoggerCategory = "Faranou.Vendor.Host.Authorization.VendorCustomerSetupEndpoints";

    // Hyphenated per the contract (docs/VENDOR_CUSTOMER_SETUP.md): the audit chain only accepts
    // ^[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*$ (VendorAuditWriter), so underscores are not allowed.
    public const string AuditCreated = "vendor.customer-setup.created";
    public const string AuditUpdated = "vendor.customer-setup.updated";
    public const string AuditCompleted = "vendor.customer-setup.completed";
    public const string AuditCancelled = "vendor.customer-setup.cancelled";

    private static readonly JsonSerializerOptions EnvelopeJsonOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    // Only the license id is logged; envelope/payload content is never written to logs.
    private static readonly Action<ILogger, Guid, Exception?> LogUnreadableEnvelope = LoggerMessage.Define<Guid>(
        LogLevel.Warning, new EventId(4127, "VendorCustomerSummaryEnvelopeUnreadable"),
        "Stored license envelope for license {LicenseId} could not be read for support status; treated as None.");

    public static IEndpointRouteBuilder MapVendorCustomerSetupEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var reads = endpoints.MapGroup("/api/vendor/customer-setups")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersRead));

        reads.MapGet("/", async (
            Guid? customerId, string? status, int? page, int? pageSize, HttpContext context,
            IAuthorizationService authorization, VendorDbContext db, CancellationToken ct) =>
        {
            if (status is not null && status is not (VendorCustomerSetup.StatusInProgress or
                    VendorCustomerSetup.StatusCompleted or VendorCustomerSetup.StatusCancelled))
                return Results.BadRequest(new { error = "invalid_setup_status" });
            if (customerId.HasValue)
            {
                var access = await authorization.AuthorizeAsync(context.User,
                    new VendorResourceDescriptor("customer", customerId.Value),
                    VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
                if (!access.Succeeded) return Results.Forbid();
            }

            var pagination = VendorPageRequest.Normalize(page, pageSize);
            IQueryable<VendorCustomerSetup> query = db.CustomerSetups.AsNoTracking();
            if (customerId.HasValue) query = query.Where(item => item.CustomerId == customerId.Value);
            if (status is not null) query = query.Where(item => item.Status == status);
            var totalCount = await query.CountAsync(ct);
            var setups = await query.OrderByDescending(item => item.CreatedAtUtc).ThenBy(item => item.Id)
                .Skip(pagination.Skip).Take(pagination.PageSize).ToListAsync(ct);
            var items = await BuildResponsesAsync(db, setups, ct);
            return Results.Ok(new VendorPageResponse<CustomerSetupResponse>(items, pagination.Page, pagination.PageSize, totalCount));
        });

        reads.MapGet("/{id:guid}", async (
            Guid id, HttpContext context, IAuthorizationService authorization, VendorDbContext db, CancellationToken ct) =>
        {
            var setup = await db.CustomerSetups.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, ct);
            if (setup is null) return Results.NotFound();
            var access = await authorization.AuthorizeAsync(context.User,
                new VendorResourceDescriptor("customer", setup.CustomerId),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
            if (!access.Succeeded) return Results.Forbid();
            return Results.Ok((await BuildResponsesAsync(db, [setup], ct))[0]);
        });

        var mutations = endpoints.MapGroup("/api/vendor/customer-setups")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersManage));

        mutations.MapPost("/", async (
            CreateCustomerSetupRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (request.CustomerId == Guid.Empty ||
                !await db.Customers.AnyAsync(item => item.Id == request.CustomerId, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            var access = await authorization.AuthorizeAsync(context.User,
                new VendorResourceDescriptor("customer", request.CustomerId),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
            if (!access.Succeeded) return Results.Forbid();
            var openSetupId = await FindOpenSetupIdAsync(db, request.CustomerId, ct);
            if (openSetupId is not null)
                return Results.Conflict(new { error = "setup_in_progress", setupId = openSetupId.Value });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Customer deletion holds this lock while it removes everything the customer owns.
            await VendorRowLocks.CustomerAsync(db, request.CustomerId, ct);
            if (!await db.Customers.AnyAsync(value => value.Id == request.CustomerId, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var setup = new VendorCustomerSetup
            {
                Id = Guid.NewGuid(), CustomerId = request.CustomerId,
                Status = VendorCustomerSetup.StatusInProgress, CurrentStep = VendorCustomerSetupRules.FirstStep,
                CreatedByUserId = actor.Id, CreatedAtUtc = now, UpdatedAtUtc = now
            };
            db.CustomerSetups.Add(setup);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                VendorBusinessEndpoints.LogUniqueConflict(context, exception);
                // A concurrent request opened a setup first; the filtered unique index arbitrated the race.
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                var winner = await FindOpenSetupIdAsync(db, request.CustomerId, ct);
                return Results.Conflict(new { error = "setup_in_progress", setupId = winner });
            }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, AuditCreated,
                nameof(VendorCustomerSetup), setup.Id.ToString("D"), CorrelationId()), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/vendor/customer-setups/{setup.Id:D}",
                (await BuildResponsesAsync(db, [setup], ct))[0]);
        });

        mutations.MapPut("/{id:guid}", async (
            Guid id, UpdateCustomerSetupRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            var (setup, expectedVersion, failure) = await LoadForMutationAsync(
                id, request.RowVersion, context, authorization, db, ct);
            if (failure is not null) return failure;

            if (request.CurrentStep is not { } targetStep || !VendorCustomerSetupRules.IsValidStep(targetStep))
                return Results.BadRequest(new { error = "invalid_setup_step" });
            var linkError = await ValidateLinksAsync(db, setup!.CustomerId, request, ct);
            if (linkError is not null) return Results.BadRequest(new { error = linkError });

            var candidate = new VendorCustomerSetup
            {
                Id = setup.Id, CustomerId = setup.CustomerId, Status = setup.Status,
                ContractSkipped = request.ContractSkipped, ContractId = request.ContractId,
                LicenseId = request.LicenseId, InstallationId = request.InstallationId,
                ProvisioningRequestId = request.ProvisioningRequestId
            };
            var verified = (await LoadEvidenceAsync(db, [candidate], ct))[candidate.Id];
            if (!VendorCustomerSetupRules.CanEnterStep(targetStep, VendorCustomerSetupRules.ComputeVerifiedSteps(verified)))
                return Results.Conflict(new { error = "setup_step_not_satisfied" });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Entry(setup).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            setup.CurrentStep = targetStep;
            setup.ContractSkipped = request.ContractSkipped;
            setup.ContractId = request.ContractId;
            setup.LicenseId = request.LicenseId;
            setup.InstallationId = request.InstallationId;
            setup.ProvisioningRequestId = request.ProvisioningRequestId;
            setup.UpdatedAtUtc = timeProvider.GetUtcNow().ToUniversalTime();
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "stale_row_version" }); }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, AuditUpdated,
                nameof(VendorCustomerSetup), setup.Id.ToString("D"), CorrelationId()), ct);
            await tx.CommitAsync(ct);
            return Results.Ok((await BuildResponsesAsync(db, [setup], ct))[0]);
        });

        mutations.MapPost("/{id:guid}/complete", async (
            Guid id, CustomerSetupTransitionRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            var (setup, expectedVersion, failure) = await LoadForMutationAsync(
                id, request.RowVersion, context, authorization, db, ct);
            if (failure is not null) return failure;

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            // The final evidence check runs INSIDE the transaction. Under Serializable the reads below keep
            // key-range locks on every evidence row (customer, contract, license, installation, provisioning)
            // until commit, so a concurrent revocation/status change of that evidence either committed before
            // this read (and is seen, rejecting completion) or is blocked until this completion commits. The setup
            // RowVersion alone cannot do this: it does not change when the evidence rows change.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var evidence = (await LoadEvidenceAsync(db, [setup!], ct))[setup!.Id];
            if (!VendorCustomerSetupRules.CanComplete(VendorCustomerSetupRules.ComputeVerifiedSteps(evidence)))
                return Results.Conflict(new { error = "setup_step_not_satisfied" });

            db.Entry(setup).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            setup.Status = VendorCustomerSetup.StatusCompleted;
            setup.CurrentStep = VendorCustomerSetupRules.LastStep;
            setup.CompletedAtUtc = now;
            setup.UpdatedAtUtc = now;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "stale_row_version" }); }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, AuditCompleted,
                nameof(VendorCustomerSetup), setup.Id.ToString("D"), CorrelationId()), ct);
            await tx.CommitAsync(ct);
            return Results.Ok((await BuildResponsesAsync(db, [setup], ct))[0]);
        });

        mutations.MapPost("/{id:guid}/cancel", async (
            Guid id, CustomerSetupTransitionRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            var (setup, expectedVersion, failure) = await LoadForMutationAsync(
                id, request.RowVersion, context, authorization, db, ct);
            if (failure is not null) return failure;

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Entry(setup!).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            // Cancelling only closes the wizard; linked contracts, licenses, installations and
            // provisioning requests are intentionally left untouched.
            setup!.Status = VendorCustomerSetup.StatusCancelled;
            setup.UpdatedAtUtc = timeProvider.GetUtcNow().ToUniversalTime();
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "stale_row_version" }); }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, AuditCancelled,
                nameof(VendorCustomerSetup), setup.Id.ToString("D"), CorrelationId()), ct);
            await tx.CommitAsync(ct);
            return Results.Ok((await BuildResponsesAsync(db, [setup], ct))[0]);
        });

        endpoints.MapGet("/api/vendor/customers/{customerId:guid}/summary", async (
            Guid customerId, HttpContext context, IAuthorizationService authorization, VendorDbContext db,
            TimeProvider timeProvider, ILoggerFactory loggerFactory, CancellationToken ct) =>
        {
            var access = await authorization.AuthorizeAsync(context.User,
                new VendorResourceDescriptor("customer", customerId),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
            if (!access.Succeeded) return Results.Forbid();
            var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(item => item.Id == customerId, ct);
            if (customer is null) return Results.NotFound();

            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var completeness = VendorCustomerProfileRules.EvaluateCompleteness(new VendorCustomerProfileRules.CompletenessFacts(
                customer.CustomerType, customer.NationalId is not null, customer.EconomicCode is not null,
                customer.NationalCode is not null, customer.ContactName is not null,
                customer.Phone is not null || customer.Mobile is not null, customer.Email is not null,
                customer.Province is not null, customer.City is not null, customer.Address is not null,
                customer.PostalCode is not null));

            var contractCount = await db.Contracts.CountAsync(item => item.CustomerId == customerId, ct);
            var licenseCount = await db.Licenses.CountAsync(item => item.CustomerId == customerId, ct);
            var installationCount = await db.Installations.CountAsync(item => item.CustomerId == customerId, ct);
            var provisioningCount = await db.ProvisioningRequests.CountAsync(item => item.CustomerId == customerId, ct);
            var issuedTermExpiries = await db.Licenses.AsNoTracking()
                .Where(item => item.CustomerId == customerId && item.Status == "Issued" &&
                    item.LicenseKind == LicensePayload.KindTerm && item.ValidUntilUtc != null)
                .Select(item => item.ValidUntilUtc!.Value)
                .ToListAsync(ct);
            var supportValues = await LoadSupportUntilValuesAsync(
                db, customerId, loggerFactory.CreateLogger(LoggerCategory), ct);
            var supportStatus = VendorCustomerSetupRules.ResolveSupportStatus(supportValues, now);
            var softwareStatus = (await LoadSoftwareStatusesAsync(db, [customerId], ct))[customerId];
            var activeSetupId = await FindOpenSetupIdAsync(db, customerId, ct);

            return Results.Ok(new CustomerSummaryResponse(
                customerId, softwareStatus, completeness.Completeness, completeness.MissingFields,
                contractCount, licenseCount, installationCount, provisioningCount,
                VendorCustomerSetupRules.NearestLicenseExpiry(issuedTermExpiries, now), supportStatus,
                VendorCustomerSetupRules.ResolveWarnings(supportStatus, issuedTermExpiries, contractCount,
                    completeness.Completeness, now),
                activeSetupId));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersRead));

        return endpoints;
    }

    /// <summary>Common mutation preamble: RowVersion, existence, resource authorization, staleness, status.</summary>
    private static async Task<(VendorCustomerSetup? Setup, byte[] ExpectedVersion, IResult? Failure)> LoadForMutationAsync(
        Guid id, string? rowVersion, HttpContext context, IAuthorizationService authorization,
        VendorDbContext db, CancellationToken ct)
    {
        if (!VendorBusinessMutationRules.TryDecodeRowVersion(rowVersion, out var expectedVersion))
            return (null, [], Results.BadRequest(new { error = "invalid_row_version" }));
        var setup = await db.CustomerSetups.SingleOrDefaultAsync(item => item.Id == id, ct);
        if (setup is null) return (null, [], Results.NotFound());
        var access = await authorization.AuthorizeAsync(context.User,
            new VendorResourceDescriptor("customer", setup.CustomerId),
            VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
        if (!access.Succeeded) return (null, [], Results.Forbid());
        // Reject stale tokens even for no-op changes (EF may skip the UPDATE and its rowversion check).
        if (!setup.RowVersion.AsSpan().SequenceEqual(expectedVersion))
            return (null, [], Results.Conflict(new { error = "stale_row_version" }));
        if (!string.Equals(setup.Status, VendorCustomerSetup.StatusInProgress, StringComparison.Ordinal))
            return (null, [], Results.Conflict(new { error = "setup_not_in_progress" }));
        return (setup, expectedVersion, null);
    }

    /// <summary>
    /// Every link must exist and belong to the setup's customer (<c>setup_link_customer_mismatch</c>;
    /// a missing row and a foreign row are indistinguishable). A provisioning request of the same customer
    /// that targets a different installation (or no installation is linked) is
    /// <c>setup_provisioning_installation_mismatch</c>; one whose signed payload binds a different license than the
    /// linked license (or binds none, or cannot be read) is <c>setup_provisioning_license_mismatch</c>.
    /// </summary>
    private static async Task<string?> ValidateLinksAsync(
        VendorDbContext db, Guid customerId, UpdateCustomerSetupRequest request, CancellationToken ct)
    {
        const string customerMismatch = "setup_link_customer_mismatch";
        if (request.ContractId is { } contractId && !await db.Contracts.AnyAsync(item =>
                item.Id == contractId && item.CustomerId == customerId, ct))
            return customerMismatch;
        if (request.LicenseId is { } licenseId && !await db.Licenses.AnyAsync(item =>
                item.Id == licenseId && item.CustomerId == customerId, ct))
            return customerMismatch;
        if (request.InstallationId is { } installationId && !await db.Installations.AnyAsync(item =>
                item.Id == installationId && item.CustomerId == customerId, ct))
            return customerMismatch;
        if (request.ProvisioningRequestId is { } provisioningId)
        {
            var provisioning = await db.ProvisioningRequests.AsNoTracking()
                .Where(item => item.Id == provisioningId && item.CustomerId == customerId)
                .Select(item => new { item.InstallationId, item.PayloadJson })
                .SingleOrDefaultAsync(ct);
            if (provisioning is null) return customerMismatch;
            if (request.InstallationId != provisioning.InstallationId) return "setup_provisioning_installation_mismatch";
            // The evidence must belong to the license this setup links, not merely to the same customer/installation.
            var payloadLicenseId = ReadProvisioningLicenseId(provisioning.PayloadJson);
            if (request.LicenseId is null || payloadLicenseId != request.LicenseId) return "setup_provisioning_license_mismatch";
        }

        return null;
    }

    /// <summary>
    /// Reads the license id the signed provisioning payload is bound to (schema v4+ <c>licenseId</c>, canonical
    /// "D" format). Returns null for legacy payloads without a binding and for anything unreadable, so callers fail
    /// closed: a provisioning row whose binding cannot be proven never counts as evidence for a license.
    /// </summary>
    internal static Guid? ReadProvisioningLicenseId(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson)) return null;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("licenseId", out var value) &&
                value.ValueKind == JsonValueKind.String &&
                Guid.TryParseExact(value.GetString(), "D", out var licenseId)
                    ? licenseId
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<Guid?> FindOpenSetupIdAsync(VendorDbContext db, Guid customerId, CancellationToken ct) =>
        await db.CustomerSetups.AsNoTracking()
            .Where(item => item.CustomerId == customerId && item.Status == VendorCustomerSetup.StatusInProgress)
            .Select(item => (Guid?)item.Id)
            .FirstOrDefaultAsync(ct);

    internal static async Task<IReadOnlyDictionary<Guid, CustomerListSetupSummaryResponse>> BuildCustomerListSummariesAsync(
        VendorDbContext db, IReadOnlyCollection<Guid> customerIds, CancellationToken ct)
    {
        if (customerIds.Count == 0) return new Dictionary<Guid, CustomerListSetupSummaryResponse>();

        // One current setup (when present), otherwise the customer's most recent completed/cancelled
        // setup. The page is already bounded to at most 100 customers; this keeps the related reads
        // set-based and avoids one HTTP request or EF query per table row.
        var ids = customerIds.Distinct().ToArray();
        var setups = await db.CustomerSetups.AsNoTracking()
            .Where(item => ids.Contains(item.CustomerId))
            .GroupBy(item => item.CustomerId)
            .Select(group => group
                .OrderByDescending(item => item.Status == VendorCustomerSetup.StatusInProgress)
                .ThenByDescending(item => item.CreatedAtUtc)
                .ThenByDescending(item => item.Id)
                .First())
            .ToListAsync(ct);

        var software = await LoadSoftwareStatusesAsync(db, ids, ct);
        var responses = await BuildResponsesAsync(db, setups, software, ct);
        var responseByCustomer = responses.ToDictionary(item => item.CustomerId);
        return ids.ToDictionary(customerId => customerId, customerId =>
        {
            if (responseByCustomer.TryGetValue(customerId, out var setup))
                return new CustomerListSetupSummaryResponse(
                    setup.Status, setup.CurrentStep, setup.VerifiedSteps, software[customerId], setup.UpdatedAtUtc);
            return new CustomerListSetupSummaryResponse(null, null, [], software[customerId], null);
        });
    }

    private static async Task<IReadOnlyList<CustomerSetupResponse>> BuildResponsesAsync(
        VendorDbContext db, List<VendorCustomerSetup> setups, CancellationToken ct)
    {
        if (setups.Count == 0) return [];
        var software = await LoadSoftwareStatusesAsync(db, setups.Select(item => item.CustomerId).Distinct().ToArray(), ct);
        return await BuildResponsesAsync(db, setups, software, ct);
    }

    private static async Task<IReadOnlyList<CustomerSetupResponse>> BuildResponsesAsync(
        VendorDbContext db, List<VendorCustomerSetup> setups,
        IReadOnlyDictionary<Guid, string> software, CancellationToken ct)
    {
        if (setups.Count == 0) return [];
        var evidence = await LoadEvidenceAsync(db, setups, ct);
        return setups.Select(setup => new CustomerSetupResponse(
            setup.Id, setup.CustomerId, setup.Status, setup.CurrentStep, setup.ContractSkipped,
            VendorCustomerSetupRules.ComputeVerifiedSteps(evidence[setup.Id]),
            setup.ContractId, setup.LicenseId, setup.InstallationId, setup.ProvisioningRequestId,
            software[setup.CustomerId], setup.CreatedAtUtc, setup.UpdatedAtUtc, setup.CompletedAtUtc,
            Convert.ToBase64String(setup.RowVersion))).ToArray();
    }

    /// <summary>
    /// Loads evidence for many setups with one bounded query per linked table. A link counts only when
    /// the row exists and belongs to the setup's customer (provisioning: also the linked installation and, via its
    /// signed payload, the linked license).
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, VendorCustomerSetupRules.SetupEvidence>> LoadEvidenceAsync(
        VendorDbContext db, List<VendorCustomerSetup> setups, CancellationToken ct)
    {
        var customerIds = setups.Select(item => item.CustomerId).Distinct().ToArray();
        var contractIds = setups.Where(item => item.ContractId.HasValue).Select(item => item.ContractId!.Value).Distinct().ToArray();
        var licenseIds = setups.Where(item => item.LicenseId.HasValue).Select(item => item.LicenseId!.Value).Distinct().ToArray();
        var installationIds = setups.Where(item => item.InstallationId.HasValue).Select(item => item.InstallationId!.Value).Distinct().ToArray();
        var provisioningIds = setups.Where(item => item.ProvisioningRequestId.HasValue).Select(item => item.ProvisioningRequestId!.Value).Distinct().ToArray();

        var customers = (await db.Customers.AsNoTracking().Where(item => customerIds.Contains(item.Id))
            .Select(item => item.Id).ToListAsync(ct)).ToHashSet();
        var contracts = contractIds.Length == 0 ? [] : await db.Contracts.AsNoTracking()
            .Where(item => contractIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.CustomerId, ct);
        var licenses = licenseIds.Length == 0 ? [] : await db.Licenses.AsNoTracking()
            .Where(item => licenseIds.Contains(item.Id))
            .Select(item => new { item.Id, item.CustomerId, item.Status, item.LastIssuedSequence, item.InstallationId })
            .ToDictionaryAsync(item => item.Id, ct);
        var installations = installationIds.Length == 0 ? [] : await db.Installations.AsNoTracking()
            .Where(item => installationIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => item.CustomerId, ct);
        var provisioning = provisioningIds.Length == 0 ? [] : await db.ProvisioningRequests.AsNoTracking()
            .Where(item => provisioningIds.Contains(item.Id))
            .Select(item => new
            {
                item.Id, item.CustomerId, item.InstallationId, item.SignedAtUtc, item.Status, item.ConfirmedAtUtc,
                item.AcknowledgedAtUtc, item.AcknowledgementSha256, item.AcknowledgementResult, item.FailureCode,
                item.PayloadJson
            })
            .ToDictionaryAsync(item => item.Id, ct);

        var result = new Dictionary<Guid, VendorCustomerSetupRules.SetupEvidence>(setups.Count);
        foreach (var setup in setups)
        {
            var contractLinked = setup.ContractId is { } contractId &&
                contracts.TryGetValue(contractId, out var contractCustomer) && contractCustomer == setup.CustomerId;
            var license = setup.LicenseId is { } licenseId && licenses.TryGetValue(licenseId, out var licenseRow) &&
                licenseRow.CustomerId == setup.CustomerId ? licenseRow : null;
            var installationLinked = setup.InstallationId is { } installationId &&
                installations.TryGetValue(installationId, out var installationCustomer) &&
                installationCustomer == setup.CustomerId;
            var request = installationLinked && setup.ProvisioningRequestId is { } provisioningId &&
                provisioning.TryGetValue(provisioningId, out var provisioningRow) &&
                provisioningRow.CustomerId == setup.CustomerId &&
                provisioningRow.InstallationId == setup.InstallationId &&
                license is not null && ReadProvisioningLicenseId(provisioningRow.PayloadJson) == license.Id
                ? provisioningRow : null;
            result[setup.Id] = new VendorCustomerSetupRules.SetupEvidence(
                customers.Contains(setup.CustomerId), contractLinked, setup.ContractSkipped,
                license is not null, license?.Status, license?.LastIssuedSequence ?? 0,
                license is not null && license.InstallationId is not null && license.InstallationId == setup.InstallationId,
                installationLinked, request is not null, request?.SignedAtUtc,
                request is null ? null : new VendorCustomerSetupRules.ProvisioningOutcome(
                    request.Status, request.ConfirmedAtUtc, request.AcknowledgedAtUtc,
                    request.AcknowledgementSha256, request.AcknowledgementResult, request.FailureCode));
        }

        return result;
    }

    private static async Task<IReadOnlyDictionary<Guid, string>> LoadSoftwareStatusesAsync(
        VendorDbContext db, IReadOnlyCollection<Guid> customerIds, CancellationToken ct)
    {
        var ids = customerIds.ToArray();
        var licenseFacts = await db.Licenses.AsNoTracking().Where(item => ids.Contains(item.CustomerId))
            .GroupBy(item => item.CustomerId)
            .Select(group => new { CustomerId = group.Key, Issued = group.Count(item => item.Status == "Issued") })
            .ToDictionaryAsync(item => item.CustomerId, item => item.Issued, ct);
        var withOpenSetup = (await db.CustomerSetups.AsNoTracking()
            .Where(item => ids.Contains(item.CustomerId) && item.Status == VendorCustomerSetup.StatusInProgress)
            .Select(item => item.CustomerId).ToListAsync(ct)).ToHashSet();
        var provisioning = await db.ProvisioningRequests.AsNoTracking().Where(item => ids.Contains(item.CustomerId))
            .Select(item => new
            {
                item.CustomerId, item.Status, item.ConfirmedAtUtc, item.AcknowledgedAtUtc, item.AcknowledgementSha256,
                item.AcknowledgementResult, item.FailureCode, item.UpdatedAtUtc, item.CreatedAtUtc, item.Id
            })
            .ToListAsync(ct);

        var result = new Dictionary<Guid, string>(ids.Length);
        foreach (var customerId in ids)
        {
            var outcomes = provisioning.Where(item => item.CustomerId == customerId)
                .OrderByDescending(item => item.UpdatedAtUtc).ThenByDescending(item => item.CreatedAtUtc)
                .ThenBy(item => item.Id)
                .Select(item => new VendorCustomerSetupRules.ProvisioningOutcome(item.Status, item.ConfirmedAtUtc,
                    item.AcknowledgedAtUtc, item.AcknowledgementSha256, item.AcknowledgementResult, item.FailureCode))
                .ToArray();
            var issued = licenseFacts.GetValueOrDefault(customerId);
            result[customerId] = VendorCustomerSetupRules.ResolveSoftwareStatus(new VendorCustomerSetupRules.SoftwareFacts(
                withOpenSetup.Contains(customerId),
                issued > 0,
                outcomes.Any(VendorCustomerSetupRules.IsSuccessfullyAcknowledged),
                outcomes.FirstOrDefault()));
        }

        return result;
    }

    /// <summary>
    /// Reads <c>SupportUntilUtc</c> from the latest stored signed envelope of each issued PERPETUAL license
    /// (contract §3: support is a perpetual-license concept; term licenses expire on their own). The stored
    /// payload digest must match; an unreadable envelope contributes NULL (status None) and is logged without
    /// any payload content. This is informational only and never gates any operation (D-097).
    /// </summary>
    private static async Task<IReadOnlyList<DateTimeOffset?>> LoadSupportUntilValuesAsync(
        VendorDbContext db, Guid customerId, ILogger logger, CancellationToken ct)
    {
        var envelopes = await (
                from envelope in db.SignedLicenseEnvelopes.AsNoTracking()
                join license in db.Licenses.AsNoTracking() on envelope.LicenseId equals license.Id
                where license.CustomerId == customerId && license.Status == "Issued" &&
                    license.LicenseKind == LicensePayload.KindPerpetual &&
                    envelope.Sequence == license.LastIssuedSequence
                select new { envelope.LicenseId, envelope.EnvelopeJson, envelope.PayloadSha256 })
            .ToListAsync(ct);

        var values = new List<DateTimeOffset?>(envelopes.Count);
        foreach (var stored in envelopes)
        {
            DateTimeOffset? supportUntil = null;
            try
            {
                var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(stored.EnvelopeJson, EnvelopeJsonOptions);
                if (envelope is not null && !string.IsNullOrEmpty(envelope.PayloadJson) &&
                    string.Equals(
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant(),
                        stored.PayloadSha256, StringComparison.Ordinal) &&
                    CanonicalJson.TryParsePayload(envelope.PayloadJson, out var payload, out _))
                    supportUntil = payload!.SupportUntilUtc;
                else
                    LogUnreadableEnvelope(logger, stored.LicenseId, null);
            }
            catch (JsonException)
            {
                // The exception message may quote payload fragments, so it is not attached to the log entry.
                LogUnreadableEnvelope(logger, stored.LicenseId, null);
            }

            values.Add(supportUntil);
        }

        return values;
    }

    private static string CorrelationId() =>
        System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 };
}

public sealed record CreateCustomerSetupRequest(Guid CustomerId);

public sealed record UpdateCustomerSetupRequest(
    int? CurrentStep, bool ContractSkipped, Guid? ContractId, Guid? LicenseId, Guid? InstallationId,
    Guid? ProvisioningRequestId, string? RowVersion);

public sealed record CustomerSetupTransitionRequest(string? RowVersion);

public sealed record CustomerSetupResponse(
    Guid Id, Guid CustomerId, string Status, int CurrentStep, bool ContractSkipped, IReadOnlyList<int> VerifiedSteps,
    Guid? ContractId, Guid? LicenseId, Guid? InstallationId, Guid? ProvisioningRequestId, string SoftwareStatus,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, DateTimeOffset? CompletedAtUtc, string RowVersion);

public sealed record CustomerSummaryResponse(
    Guid CustomerId, string SoftwareStatus, string ProfileCompleteness, IReadOnlyList<string> MissingProfileFields,
    int ContractCount, int LicenseCount, int InstallationCount, int ProvisioningRequestCount,
    DateTimeOffset? NearestLicenseExpiryUtc, string SupportStatus, IReadOnlyList<string> Warnings, Guid? ActiveSetupId);
