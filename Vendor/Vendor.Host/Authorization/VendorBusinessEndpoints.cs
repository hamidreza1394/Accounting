using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>Initial Vendor business APIs. Mutations are audited; resource checks always resolve persisted ownership.</summary>
public static class VendorBusinessEndpoints
{
    private static readonly JsonSerializerOptions EnvelopeJsonOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    public static IEndpointRouteBuilder MapVendorBusinessEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var customers = endpoints.MapGroup("/api/vendor/customers");
        customers.MapGet("/", async (
            int? page, int? pageSize, HttpContext context, IAuthorizationService authorization,
            VendorDbContext db, CancellationToken ct) =>
        {
            var pagination = VendorPageRequest.Normalize(page, pageSize);
            var includeProfileDetails = (await authorization.AuthorizeAsync(context.User,
                VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersManage))).Succeeded;
            // D-173: archived customers left the active customer list. Their records and detail
            // remain reachable by id (history and audit), but the normal list no longer shows them.
            var query = db.Customers.AsNoTracking()
                .Where(item => item.Status != VendorCustomerArchive.ArchivedStatus)
                .OrderBy(item => item.CustomerNumber).ThenBy(item => item.Id);
            var totalCount = await query.CountAsync(ct);
            var customersPage = await query.Skip(pagination.Skip).Take(pagination.PageSize).ToListAsync(ct);
            var setupSummaries = await VendorCustomerSetupEndpoints.BuildCustomerListSummariesAsync(
                db, customersPage.Select(item => item.Id).ToArray(), ct);
            var items = customersPage.Select(item => CustomerResponse.From(item, includeProfileDetails) with
            {
                SetupSummary = setupSummaries.GetValueOrDefault(item.Id)
            }).ToArray();
            return Results.Ok(new VendorPageResponse<CustomerResponse>(items, pagination.Page, pagination.PageSize, totalCount));
        })
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersRead));

        customers.MapGet("/{id:guid}", async (
            Guid id, HttpContext context, IAuthorizationService authorization, VendorDbContext db, CancellationToken ct) =>
        {
            var access = await authorization.AuthorizeAsync(context.User,
                new VendorResourceDescriptor("customer", id),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
            if (!access.Succeeded) return Results.Forbid();
            var item = await db.Customers.AsNoTracking().SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();
            var profileAccess = await authorization.AuthorizeAsync(context.User,
                new VendorResourceDescriptor("customer", id),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
            // D-173: the profile view needs to know whether the «تأیید نصب قفل» action may exist at
            // all: it is offered only with validated evidence (an accepted registration baseline).
            var installationCodes = await db.Installations.AsNoTracking().Where(value => value.CustomerId == id)
                .Select(value => value.InstallationCode).ToListAsync(ct);
            var evidencePresent = await VendorLockInstallationConfirmation.LatestEvidenceAsync(
                db, item.CustomerNumber, installationCodes, ct) is not null;
            return Results.Ok(CustomerResponse.From(item, profileAccess.Succeeded, evidencePresent));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersRead));

        customers.MapPost("/", async (
            CreateCustomerRequest request, HttpContext context, IAntiforgery antiforgery,
            VendorDbContext db, UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            // D-127: CustomerNumber is optional (server-generated CUS-0001 when blank); CustomerType is
            // required for new customers; DisplayName defaults to LegalName.
            var requestedNumber = VendorCustomerProfileRules.Clean(request.CustomerNumber);
            var legalName = VendorCustomerProfileRules.Clean(request.LegalName);
            var displayName = VendorCustomerProfileRules.Clean(request.DisplayName) ?? legalName;
            var customerType = VendorCustomerProfileRules.Clean(request.CustomerType);
            if (requestedNumber is { Length: > 32 } ||
                legalName is null || legalName.Length > 200 ||
                displayName is null || displayName.Length > 200)
                return Results.BadRequest(new { error = "invalid_customer" });
            if (VendorBusinessNumbering.IsReservedExplicitNumber(VendorBusinessNumbering.CustomerPrefix, requestedNumber))
                return InvalidCustomer(new VendorProfileValidationError("customerNumber", ReservedNumberReason));
            if (!VendorCustomerProfileRules.IsSupportedCustomerType(customerType))
                return InvalidCustomer(new VendorProfileValidationError("customerType",
                    customerType is null ? VendorCustomerProfileRules.ReasonRequired : VendorCustomerProfileRules.ReasonInvalid));
            if (!VendorCustomerProfileRules.TryNormalize(request.ToProfileInput(), customerType, out var profile, out var profileError))
                return InvalidCustomer(profileError!);
            if (requestedNumber is not null && await db.Customers.AnyAsync(item => item.CustomerNumber == requestedNumber, ct))
                return Results.Conflict(new { error = "customer_number_exists" });
            var identifierConflict = await FindCustomerIdentifierConflictAsync(db, profile!, excludedCustomerId: null, ct);
            if (identifierConflict is not null) return Results.Conflict(new { error = identifierConflict });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var item = new VendorCustomer
            {
                Id = Guid.NewGuid(), CustomerNumber = requestedNumber ?? string.Empty, LegalName = legalName,
                DisplayName = displayName, Status = "Active",
                CreatedAtUtc = now, UpdatedAtUtc = now
            };
            ApplyCustomerProfile(item, profile!);
            db.Customers.Add(item);
            for (var attempt = 0; ; attempt++)
            {
                if (requestedNumber is null)
                {
                    var generated = await VendorBusinessNumbering.NextAsync(
                            db.Customers.AsNoTracking().Select(value => value.CustomerNumber),
                            VendorBusinessNumbering.CustomerPrefix, attempt, ct);
                    if (generated is null) return SequenceExhausted();
                    item.CustomerNumber = generated;
                }
                try
                {
                    await db.SaveChangesAsync(ct);
                    break;
                }
                catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
                {
                    LogUniqueConflict(context, exception);
                    var conflict = ClassifyCustomerUniqueViolation(exception);
                    // Retry only server-generated numbers; explicit numbers and identifiers are real conflicts.
                    if (conflict == "customer_number_exists" && requestedNumber is null &&
                        attempt + 1 < VendorBusinessNumbering.MaxGenerationAttempts)
                        continue;
                    return Results.Conflict(new { error = conflict });
                }
            }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.customer.created",
                nameof(VendorCustomer), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/vendor/customers/{item.Id:D}", CustomerResponse.From(item, includeProfileDetails: true));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersManage));

        var licenseSubjects = endpoints.MapGroup("/api/vendor/license-subjects");
        licenseSubjects.MapGet("/", async (
            int? page, int? pageSize, Guid? customerId, VendorDbContext db, CancellationToken ct) =>
        {
            var pagination = VendorPageRequest.Normalize(page, pageSize);
            IQueryable<VendorLicenseSubject> query = db.LicenseSubjects.AsNoTracking();
            if (customerId.HasValue) query = query.Where(item => item.CustomerId == customerId.Value);
            var totalCount = await query.CountAsync(ct);
            var rows = await query.OrderBy(item => item.CreatedAtUtc).ThenBy(item => item.Id)
                .Skip(pagination.Skip).Take(pagination.PageSize).ToListAsync(ct);
            var items = rows.Select(VendorSubjectResponse.From).ToList();
            return Results.Ok(new VendorPageResponse<VendorSubjectResponse>(items, pagination.Page, pagination.PageSize, totalCount));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesRead));

        licenseSubjects.MapPost("/", async (
            CreateVendorLicenseSubjectRequest request, HttpContext context, IAntiforgery antiforgery,
            VendorDbContext db, UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            var kind = request.SubjectKind?.Trim();
            var descriptor = request.Descriptor?.Trim();
            if (request.CustomerId == Guid.Empty ||
                kind is not (LicenseSubjectKinds.Individual or LicenseSubjectKinds.Legal) ||
                string.IsNullOrWhiteSpace(descriptor) || descriptor.Length > 200 ||
                descriptor.Any(character => char.IsControl(character) ||
                    char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.Format && character != '\u200C'))
                return Results.BadRequest(new { error = "invalid_license_subject" });
            var customer = await db.Customers.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == request.CustomerId, ct);
            if (customer is null) return Results.BadRequest(new { error = "customer_not_found" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Customer deletion holds this lock while it removes everything the customer owns.
            await VendorRowLocks.CustomerAsync(db, customer.Id, ct);
            if (!await db.Customers.AnyAsync(value => value.Id == customer.Id, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var item = new VendorLicenseSubject
            {
                Id = Guid.NewGuid(), CustomerId = customer.Id,
                SubjectReference = Guid.NewGuid().ToString("D"), SubjectKind = kind,
                Descriptor = descriptor, Status = "Active", CreatedAtUtc = now
            };
            db.LicenseSubjects.Add(item);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.license-subject.created",
                nameof(VendorLicenseSubject), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/vendor/license-subjects/{item.Id:D}", VendorSubjectResponse.From(item));
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage));

        // The collection supports only GET and POST. Keep method rejection explicit (405 + Allow)
        // instead of letting an unsupported method fall through to a non-disclosing 404.
        licenseSubjects.MapMethods("/", new[] { HttpMethods.Put, HttpMethods.Delete }, (HttpContext context) =>
        {
            context.Response.Headers.Allow = "GET, POST";
            return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage));

        MapReadOnlyResource<InstallationResponse>(endpoints, "/api/vendor/installations", "installation",
            VendorPermissionCatalog.InstallationsRead,
            (db, customerId) =>
            {
                IQueryable<VendorInstallation> query = db.Installations.AsNoTracking();
                if (customerId.HasValue) query = query.Where(item => item.CustomerId == customerId.Value);
                return query.OrderBy(item => item.InstallationCode).ThenBy(item => item.Id)
                    .Select(item => InstallationResponse.From(item));
            },
            async (db, id, ct) => await db.Installations.AsNoTracking().Where(item => item.Id == id)
                .Select(item => InstallationResponse.From(item)).SingleOrDefaultAsync(ct));

        MapReadOnlyResource<ContractResponse>(endpoints, "/api/vendor/contracts", "contract",
            VendorPermissionCatalog.ContractsRead,
            (db, customerId) =>
            {
                IQueryable<VendorContract> query = db.Contracts.AsNoTracking();
                if (customerId.HasValue) query = query.Where(item => item.CustomerId == customerId.Value);
                return query.OrderBy(item => item.ContractNumber).ThenBy(item => item.Id)
                    .Select(item => ContractResponse.From(item));
            },
            async (db, id, ct) => await db.Contracts.AsNoTracking().Where(item => item.Id == id)
                .Select(item => ContractResponse.From(item)).SingleOrDefaultAsync(ct));

        MapReadOnlyResource<LicenseResponse>(endpoints, "/api/vendor/licenses", "license",
            VendorPermissionCatalog.LicensesRead,
            (db, customerId) =>
            {
                IQueryable<VendorLicense> query = db.Licenses.AsNoTracking();
                if (customerId.HasValue) query = query.Where(item => item.CustomerId == customerId.Value);
                return from item in query
                    from installation in db.Installations.AsNoTracking().Where(value => value.Id == item.InstallationId).DefaultIfEmpty()
                    orderby item.LicenseNumber, item.Id
                    select ToLicenseResponse(item, installation == null ? null : installation.DeploymentType);
            },
            async (db, id, ct) => await (from item in db.Licenses.AsNoTracking().Where(value => value.Id == id)
                    from installation in db.Installations.AsNoTracking().Where(value => value.Id == item.InstallationId).DefaultIfEmpty()
                    select ToLicenseResponse(item, installation == null ? null : installation.DeploymentType))
                .SingleOrDefaultAsync(ct));

        var installations = endpoints.MapGroup("/api/vendor/installations")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.InstallationsManage));
        installations.MapPost("/", async (
            CreateInstallationRequest request, HttpContext context, IAntiforgery antiforgery,
            VendorDbContext db, UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            // D-127: InstallationCode is optional (server-generated INS-0001 when blank; explicit codes
            // stay accepted for back-compat); DeploymentType is required; Environment defaults to Production.
            var requestedCode = VendorCustomerProfileRules.Clean(request.InstallationCode);
            var name = VendorCustomerProfileRules.Clean(request.Name);
            var environment = VendorCustomerProfileRules.Clean(request.Environment) ?? "Production";
            var deploymentType = VendorCustomerProfileRules.Clean(request.DeploymentType);
            if (request.CustomerId == Guid.Empty || requestedCode is { Length: > 64 } ||
                name is null || name.Length > 200 ||
                !VendorBusinessMutationRules.IsSupportedEnvironment(environment) ||
                !VendorBusinessDetailRules.IsSupportedDeploymentType(deploymentType) ||
                !VendorBusinessDetailRules.TryNormalizeInstallationDetails(request.Domain, request.Hostname,
                    request.OperatingSystem, request.ProductVersion, request.Edition, request.Notes, out var details))
                return Results.BadRequest(new { error = "invalid_installation" });
            // The code is signed into the license, whose contract accepts only this shape.
            if (requestedCode is not null && !VendorBusinessMutationRules.IsLicensableInstallationCode(requestedCode))
                return Results.BadRequest(new { error = "invalid_installation", field = "installationCode", reason = "invalid" });
            if (VendorBusinessNumbering.IsReservedExplicitNumber(VendorBusinessNumbering.InstallationPrefix, requestedCode))
                return Results.BadRequest(new { error = "invalid_installation", field = "installationCode", reason = ReservedNumberReason });
            if (!await db.Customers.AnyAsync(item => item.Id == request.CustomerId, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            if (requestedCode is not null && await db.Installations.AnyAsync(item => item.InstallationCode == requestedCode, ct))
                return Results.Conflict(new { error = "installation_code_exists" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Customer archival holds this lock while it removes the customer from the active list.
            await VendorRowLocks.CustomerAsync(db, request.CustomerId, ct);
            if (!await db.Customers.AnyAsync(value => value.Id == request.CustomerId, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            // An archived customer cannot receive new installations (D-173). The fresh read under the
            // lock decides: a committed archive is always seen here, a concurrent archive is refused
            // by its own rowversion when it commits after this create.
            if (await VendorLockInstallationConfirmation.ArchivedCustomerRefusalAsync(db, request.CustomerId, ct)
                is { } archiveRefusal)
                return Results.Conflict(new { error = archiveRefusal });
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var item = new VendorInstallation { Id = Guid.NewGuid(), CustomerId = request.CustomerId,
                InstallationCode = requestedCode ?? string.Empty, Name = name, Environment = environment,
                Status = "Active", CreatedAtUtc = now, DeploymentType = deploymentType };
            ApplyInstallationDetails(item, details!);
            db.Installations.Add(item);
            for (var attempt = 0; ; attempt++)
            {
                if (requestedCode is null)
                {
                    var generated = await VendorBusinessNumbering.NextAsync(
                            db.Installations.AsNoTracking().Select(value => value.InstallationCode),
                            VendorBusinessNumbering.InstallationPrefix, attempt, ct);
                    if (generated is null) return SequenceExhausted();
                    item.InstallationCode = VendorBusinessNumbering.WithRandomSuffix(generated);
                }
                try
                {
                    await db.SaveChangesAsync(ct);
                    break;
                }
                catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
                {
                    LogUniqueConflict(context, exception);
                    if (requestedCode is null && attempt + 1 < VendorBusinessNumbering.MaxGenerationAttempts)
                        continue;
                    return Results.Conflict(new { error = "installation_code_exists" });
                }
            }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.installation.created",
                nameof(VendorInstallation), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/vendor/installations/{item.Id:D}", InstallationResponse.From(item));
        });

        var contracts = endpoints.MapGroup("/api/vendor/contracts")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.ContractsManage));
        contracts.MapPost("/", async (
            CreateContractRequest request, HttpContext context, IAntiforgery antiforgery,
            VendorDbContext db, UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            var number = request.ContractNumber?.Trim();
            var currency = request.CurrencyCode?.Trim().ToUpperInvariant();
            if (request.CustomerId == Guid.Empty || string.IsNullOrWhiteSpace(number) || number.Length > 64 ||
                request.EndsAtUtc.HasValue && request.EndsAtUtc.Value < request.StartsAtUtc ||
                currency is null || currency.Length != 3 || !currency.All(char.IsAsciiLetter) ||
                !VendorBusinessDetailRules.TryNormalizeContractDetails(request.Title, request.ContractType,
                    request.SignedAtUtc, request.Amount, request.Notes, request.EndsAtUtc, out var details))
                return Results.BadRequest(new { error = "invalid_contract" });
            if (!await db.Customers.AnyAsync(item => item.Id == request.CustomerId, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            if (await db.Contracts.AnyAsync(item => item.CustomerId == request.CustomerId && item.ContractNumber == number, ct))
                return Results.Conflict(new { error = "contract_number_exists" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Customer deletion holds this lock while it removes everything the customer owns.
            await VendorRowLocks.CustomerAsync(db, request.CustomerId, ct);
            if (!await db.Customers.AnyAsync(value => value.Id == request.CustomerId, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var item = new VendorContract { Id = Guid.NewGuid(), CustomerId = request.CustomerId,
                ContractNumber = number, Status = "Draft", StartsAtUtc = request.StartsAtUtc,
                EndsAtUtc = request.EndsAtUtc, CurrencyCode = currency, CreatedAtUtc = now };
            ApplyContractDetails(item, details!);
            db.Contracts.Add(item);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                LogUniqueConflict(context, exception);
                return Results.Conflict(new { error = "contract_number_exists" });
            }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.contract.created",
                nameof(VendorContract), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/vendor/contracts/{item.Id:D}", ContractResponse.From(item));
        });

        var licenses = endpoints.MapGroup("/api/vendor/licenses")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage));
        licenses.MapPost("/", async (
            CreateLicenseRequest request, HttpContext context, IAntiforgery antiforgery,
            VendorDbContext db, UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            IOptions<VendorLicensingOptions> licensingOptions, TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            // Idempotent create: a replayed submission returns the license the key already produced
            // (200); a key reused with a divergent payload conflicts (409) — never a second row.
            // The replay is decided by an immutable creation fingerprint (see ComputeCreateFingerprint),
            // compared after the incoming payload is normalized, so later edits to the license cannot
            // poison a legitimate replay and a divergent payload is detected in full.
            var idempotencyKey = request.IdempotencyKey?.Trim();
            if (idempotencyKey is { Length: > 0 } && !IsValidIdempotencyKey(idempotencyKey))
                return Results.BadRequest(new { error = "invalid_license", field = "idempotencyKey" });
            // A blank/whitespace key must never be stored: "" is not NULL, so it would collide on
            // IX_VendorLicenses_IdempotencyKey and turn later creates into false conflicts.
            if (idempotencyKey is { Length: 0 }) idempotencyKey = null;
            // D-127: LicenseNumber is optional (server-generated LIC-0001 when blank); MaxCompanies (>= 1)
            // is required for new licenses even though the column stays nullable for legacy rows.
            var requestedNumber = VendorCustomerProfileRules.Clean(request.LicenseNumber);
            var product = request.ProductCode?.Trim();
            if (request.CustomerId == Guid.Empty || requestedNumber is { Length: > 64 } ||
                string.IsNullOrWhiteSpace(product) || product.Length > 64 ||
                request.MaxCompanies is null or < 1)
                return Results.BadRequest(new { error = "invalid_license" });
            // Products are server-owned: only catalog codes may be stored, never a fabricated code.
            if (!VendorProductCatalog.IsKnown(product))
                return Results.BadRequest(new { error = "invalid_product", field = "productCode" });
            // The plan owns the initial value and the ceiling (options-driven, not literals here).
            // A missing planCode follows the same default rule as GET and PUT — the configured
            // default, else the first configured plan; an explicit unknown code stays invalid.
            var plan = request.PlanCode is null
                ? licensingOptions.Value.DefaultPlan()
                : licensingOptions.Value.FindPlan(request.PlanCode);
            if (plan is null)
                return Results.BadRequest(new { error = "invalid_plan", field = "planCode" });
            if (request.MaxCompanies > plan.MaxCompaniesCeiling)
                return Results.BadRequest(new
                {
                    error = "limit_above_plan_ceiling",
                    field = "maxCompanies",
                    reason = $"maxCompanies must be <= {plan.MaxCompaniesCeiling} for plan {plan.Code}"
                });
            // The plan owns the per-company user ceiling too (v2 company grants).
            if (VendorV3LicenseDraft.ExceedsMaxUsersCeiling(
                    request.Companies, request.Scopes, request.Subjects, plan.MaxUsersCeiling))
                return Results.BadRequest(new
                {
                    error = "limit_above_plan_ceiling",
                    field = "maxUsers",
                    reason = $"maxUsers must be <= {plan.MaxUsersCeiling} for plan {plan.Code}"
                });
            if (VendorBusinessNumbering.IsReservedExplicitNumber(VendorBusinessNumbering.LicensePrefix, requestedNumber))
                return Results.BadRequest(new { error = "invalid_license", field = "licenseNumber", reason = ReservedNumberReason });
            var resolution = await ResolveLicenseEntitlementsAsync(request.LicenseKind, request.MaxCompanies,
                request.Subsystems, request.GraceDays, request.ValidFromUtc, request.ValidUntilUtc,
                request.Companies, existingDraftJson: null, request.FormatVersion, request.Subjects,
                request.CustomerId, request.InstallationId, db, ct, request.Scopes);
            if (resolution.Error is not null) return resolution.Error;
            var entitlements = resolution.Entitlements!;
            var draftJson = resolution.DraftJson;
            if (!await db.Customers.AnyAsync(item => item.Id == request.CustomerId, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            if (request.ContractId.HasValue && !await db.Contracts.AnyAsync(item =>
                    item.Id == request.ContractId.Value && item.CustomerId == request.CustomerId, ct))
                return Results.BadRequest(new { error = "contract_customer_mismatch" });
            if (request.InstallationId.HasValue && !await db.Installations.AnyAsync(item =>
                    item.Id == request.InstallationId.Value && item.CustomerId == request.CustomerId, ct))
                return Results.BadRequest(new { error = "installation_customer_mismatch" });
            // Replay decision: same normalized create inputs → the license the key already produced;
            // anything else →409. Compared before the number-uniqueness pre-check so a replay of an
            // explicit number does not collide with its own row.
            string? fingerprint = null;
            if (idempotencyKey is not null)
            {
                fingerprint = ComputeCreateFingerprint(
                    request, requestedNumber, product, plan, entitlements!);
                var replayed = await db.Licenses.AsNoTracking().FirstOrDefaultAsync(
                    value => value.IdempotencyKey == idempotencyKey, ct);
                if (replayed is not null) return LicenseReplayResult(replayed, fingerprint);
            }
            if (requestedNumber is not null && await db.Licenses.AnyAsync(item => item.LicenseNumber == requestedNumber, ct))
            {
                // A concurrent keyed create may have claimed this explicit number after our key
                // lookup missed it: recover the recorded license on a matching fingerprint and
                // keep the number conflict only when a different submission owns the number.
                if (idempotencyKey is not null)
                {
                    var racedByKey = await db.Licenses.AsNoTracking()
                        .FirstOrDefaultAsync(value => value.IdempotencyKey == idempotencyKey, ct);
                    if (racedByKey is not null) return LicenseReplayResult(racedByKey, fingerprint!);
                }
                return Results.Conflict(new { error = "license_number_exists" });
            }
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Customer archival holds this lock while it removes the customer from the active list.
            await VendorRowLocks.CustomerAsync(db, request.CustomerId, ct);
            if (!await db.Customers.AnyAsync(value => value.Id == request.CustomerId, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            // An archived customer cannot receive new licenses (D-173): issuance itself stays
            // fail-closed for non-active owners, and a new draft is refused here under the lock.
            if (await VendorLockInstallationConfirmation.ArchivedCustomerRefusalAsync(db, request.CustomerId, ct)
                is { } archiveRefusal)
                return Results.Conflict(new { error = archiveRefusal });
            // One installation carries one live license; changes go through an amendment. The row lock makes
            // concurrent creates and moves for the same installation take turns.
            if (request.InstallationId.HasValue)
            {
                await VendorRowLocks.InstallationAsync(db, request.InstallationId.Value, ct);
                if (await db.Licenses.AnyAsync(value =>
                        value.InstallationId == request.InstallationId.Value && value.Status != "Revoked", ct))
                {
                    // The twin of this same keyed request may have won the lock: replay its license.
                    if (idempotencyKey is not null)
                    {
                        var twin = await db.Licenses.AsNoTracking().FirstOrDefaultAsync(
                            value => value.IdempotencyKey == idempotencyKey, ct);
                        if (twin is not null) return LicenseReplayResult(twin, fingerprint!);
                    }
                    return Results.Conflict(new { error = "installation_license_exists" });
                }
                // Read under the lock: a suspended installation takes no new license.
                var targetStatus = await db.Installations.AsNoTracking()
                    .Where(value => value.Id == request.InstallationId.Value && value.CustomerId == request.CustomerId)
                    .Select(value => value.Status).SingleOrDefaultAsync(ct);
                if (targetStatus is null)
                    return Results.BadRequest(new { error = "installation_customer_mismatch" });
                if (targetStatus != "Active")
                    return Results.Conflict(new { error = "installation_inactive" });
            }
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var item = new VendorLicense { Id = Guid.NewGuid(), CustomerId = request.CustomerId,
                ContractId = request.ContractId, InstallationId = request.InstallationId,
                LicenseNumber = requestedNumber ?? string.Empty, ProductCode = product,
                IdempotencyKey = idempotencyKey, IdempotencyFingerprint = fingerprint,
                PlanCode = plan.Code, Status = "Draft",
                LicenseKind = entitlements!.LicenseKind, MaxCompanies = entitlements.MaxCompanies,
                SubsystemsJson = entitlements.SubsystemsJson, GraceDays = entitlements.GraceDays, LastIssuedSequence = 0,
                CompanyEntitlementsDraftJson = draftJson,
                ValidFromUtc = request.ValidFromUtc, ValidUntilUtc = request.ValidUntilUtc, CreatedAtUtc = now };
            db.Licenses.Add(item);
            for (var attempt = 0; ; attempt++)
            {
                if (requestedNumber is null)
                {
                    var generated = await VendorBusinessNumbering.NextAsync(
                            db.Licenses.AsNoTracking().Select(value => value.LicenseNumber),
                            VendorBusinessNumbering.LicensePrefix, attempt, ct);
                    if (generated is null) return SequenceExhausted();
                    item.LicenseNumber = generated;
                }
                try
                {
                    await db.SaveChangesAsync(ct);
                    break;
                }
                catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
                {
                    LogUniqueConflict(context, exception);
                    if (requestedNumber is null && attempt + 1 < VendorBusinessNumbering.MaxGenerationAttempts)
                        continue;
                    // Concurrent replay of the same idempotency key: its license already exists.
                    if (idempotencyKey is not null)
                    {
                        var raced = await db.Licenses.AsNoTracking().FirstOrDefaultAsync(
                            value => value.IdempotencyKey == idempotencyKey, ct);
                        if (raced is not null) return LicenseReplayResult(raced, fingerprint!);
                    }
                    return Results.Conflict(new { error = "license_number_exists" });
                }
            }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.license.created",
                nameof(VendorLicense), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N"),
                // Plan default (initial) and the submitted (final) company limit, side by side.
                BuildLicenseLimitsMetadata("maxCompanies", plan.DefaultMaxCompanies,
                    entitlements!.MaxCompanies, plan.Code, reason: null)), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/vendor/licenses/{item.Id:D}", ToLicenseResponse(item));
        });


        // Updates are allow-listed and concurrency-protected by the SQL Server rowversion returned in read DTOs.
        var customerMutations = endpoints.MapGroup("/api/vendor/customers")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.CustomersManage));
        customerMutations.MapPut("/{id:guid}", async (
            Guid id, UpdateCustomerRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedVersion))
                return Results.BadRequest(new { error = "invalid_row_version" });
            var access = await authorization.AuthorizeAsync(context.User, new VendorResourceDescriptor("customer", id),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
            if (!access.Succeeded) return Results.Forbid();
            var item = await db.Customers.SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();
            // Reject stale tokens even when submitted values match current values.
            // EF Core may skip UPDATE for no-op changes, bypassing SQL rowversion concurrency checks.
            if (!item.RowVersion.AsSpan().SequenceEqual(expectedVersion))
                return Results.Conflict(new { error = "stale_row_version" });
            // D-127: CustomerNumber is bound into signed provisioning payloads and trust stores, so it is
            // immutable after creation (blank or the same value is accepted).
            var number = VendorCustomerProfileRules.Clean(request.CustomerNumber);
            if (number is not null && !string.Equals(number, item.CustomerNumber, StringComparison.Ordinal))
                return Results.BadRequest(new { error = "customer_number_immutable" });
            var legalName = VendorCustomerProfileRules.Clean(request.LegalName);
            var displayName = VendorCustomerProfileRules.Clean(request.DisplayName) ?? legalName;
            if (legalName is null || legalName.Length > 200 ||
                displayName is null || displayName.Length > 200)
                return Results.BadRequest(new { error = "invalid_customer" });
            var requestedType = VendorCustomerProfileRules.Clean(request.CustomerType);
            if (requestedType is not null && !VendorCustomerProfileRules.IsSupportedCustomerType(requestedType))
                return InvalidCustomer(new VendorProfileValidationError("customerType", VendorCustomerProfileRules.ReasonInvalid));
            if (!VendorCustomerProfileRules.TryNormalize(request.ToProfileInput(), requestedType ?? item.CustomerType,
                    out var profile, out var profileError))
                return InvalidCustomer(profileError!);
            var identifierConflict = await FindCustomerIdentifierConflictAsync(db, profile!, excludedCustomerId: id, ct);
            if (identifierConflict is not null) return Results.Conflict(new { error = identifierConflict });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Entry(item).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            item.LegalName = legalName;
            item.DisplayName = displayName;
            ApplyCustomerProfile(item, profile!);
            item.UpdatedAtUtc = timeProvider.GetUtcNow().ToUniversalTime();
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { error = "stale_row_version" });
            }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                LogUniqueConflict(context, exception);
                return Results.Conflict(new { error = ClassifyCustomerUniqueViolation(exception) });
            }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.customer.updated",
                nameof(VendorCustomer), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(CustomerResponse.From(item, includeProfileDetails: true));
        });

        // One authorized Vendor operator performs a status change directly (D-109 follow-up). The
        // operation keeps every control the approval decision used — resource-scoped permission, the
        // operational transition allow-list, a mandatory RowVersion and one audited transaction — and
        // no longer needs a request/decision round trip or a second person.
        customerMutations.MapPost("/{id:guid}/status", async (
            Guid id, SetVendorResourceStatusRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, TimeProvider timeProvider, CancellationToken ct) =>
        {
            // Every response path of this handler is no-store (docs/SECURITY.md policy): the header is
            // set before any validation or database work so successes, rejections and problem
            // responses all carry it.
            context.Response.Headers.CacheControl = "no-store";
            // Antiforgery is enforced by exception, never by a boolean guard: the token material is
            // caller-supplied, so a validity flag derived from it (IsRequestValidAsync) is
            // user-controlled data, and an if-guard on that flag would place a caller-controlled
            // condition between the request and the authorization call below (CWE-807,
            // cs/user-controlled-bypass). ValidateRequestAsync runs the identical fail-closed
            // validation and throws before any authorization, read or mutation can happen.
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }
            // Authorization runs before the payload is even decoded: an unknown or unauthorized id
            // always answers 403 here, independent of the body shape, and nothing about the request
            // body is evaluated for a caller the resource policy would refuse.
            var access = await authorization.AuthorizeAsync(context.User, new VendorResourceDescriptor("customer", id),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
            if (!access.Succeeded) return Results.Forbid();
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedVersion))
                return Results.BadRequest(new { error = "invalid_row_version" });
            var item = await db.Customers.SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();
            if (!item.RowVersion.AsSpan().SequenceEqual(expectedVersion))
                return Results.Conflict(new { error = "stale_row_version" });
            if (!VendorBusinessMutationRules.IsOperationalStatusTransitionAllowed(item.Status, request.TargetStatus))
                return Results.Conflict(new { error = "invalid_status_transition" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Entry(item).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            item.Status = request.TargetStatus!;
            item.UpdatedAtUtc = now;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "stale_row_version" }); }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.customer.status-changed",
                nameof(VendorCustomer), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new VendorResourceStatusResponse(item.Id, item.Status, Convert.ToBase64String(item.RowVersion)));
        });

        // D-173: the removal action archives the customer — it leaves the active customer list while
        // every record (licenses, signed envelopes, revocations, provisioning, registrations,
        // commands, payments, audit) stays for revocation authority, reconciliation and history (see
        // VendorCustomerArchive). Only a confirmed installation blocks it; an issued lock never does.
        customerMutations.MapPost("/{id:guid}/delete", async (
            Guid id, DeleteCustomerRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, TimeProvider timeProvider, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // Enforced by exception, not by a caller-derived flag (CWE-807); see the customer status change.
            try { await antiforgery.ValidateRequestAsync(context); }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }
            var access = await authorization.AuthorizeAsync(context.User, new VendorResourceDescriptor("customer", id),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersManage));
            if (!access.Succeeded) return Results.Forbid();
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedVersion))
                return Results.BadRequest(new { error = "invalid_row_version" });
            var item = await db.Customers.SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();
            if (!item.RowVersion.AsSpan().SequenceEqual(expectedVersion))
                return Results.Conflict(new { error = "stale_row_version" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Refusal decided under the row locks, so a confirmation committing first is always seen
            // (see VendorCustomerArchive); the customer rowversion is the second line of defense.
            db.Entry(item).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            var refusal = await VendorCustomerArchive.StageAsync(db, id, ct);
            if (refusal is not null) return Results.Conflict(new { error = refusal });
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            item.Status = VendorCustomerArchive.ArchivedStatus;
            item.UpdatedAtUtc = now;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "stale_row_version" }); }
            var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.customer.archived",
                nameof(VendorCustomer), id.ToString("D"),
                correlationId,
                // Archived customers leave the normal list, so the number (never the name) is what
                // identifies them in the audit trail later.
                VendorAuditMetadata.TryNormalize(System.Text.Json.JsonSerializer.Serialize(
                    new { field = "customerNumber", from = item.CustomerNumber }), out var metadata) ? metadata : null), ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        });

        // D-173: the explicit Vendor-side installation confirmation. An authorized operator records,
        // once and idempotently, that the customer software was installed and activated, based on
        // validated installation evidence (an accepted installation-registration baseline). There is
        // no maker-checker stage: the operator's confirmation IS the final Vendor-side fact, and it
        // is what later forbids archiving the customer. No evidence, no confirmation.
        customers.MapPost("/{id:guid}/confirm-lock-installation", async (
            Guid id, ConfirmLockInstallationRequest request, HttpContext context, IAntiforgery antiforgery,
            VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, TimeProvider timeProvider, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // Enforced by exception, not by a caller-derived flag (CWE-807); see the customer status change.
            try { await antiforgery.ValidateRequestAsync(context); }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }
            // The installation operator's existing permission (vendor.installations.manage) decides
            // (D-173 §2 Step C); it is enforced by the endpoint metadata below, the same way the
            // installation-registration endpoints enforce it. The evidence itself binds the fact to
            // this customer's number or installation codes.
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedVersion))
                return Results.BadRequest(new { error = "invalid_row_version" });
            var item = await db.Customers.SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();
            // The rowversion is deliberately NOT compared here: the confirmation itself changes it,
            // so an identical retry of an answer that was lost would be refused as stale before it
            // could return the stored fact. The comparison happens under the customer lock below,
            // after the already-confirmed answer, and only decides a request that would create a
            // confirmation (D-173 §4).
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // The same customer lock the archive takes: confirmation and archival take turns, so a
            // confirmed installation can never be archived away and an archive can never commit
            // after a committed confirmation (D-173 §4).
            await VendorRowLocks.CustomerAsync(db, id, ct);
            // Fresh state under the lock: the entity above was read before the transaction began.
            var current = await db.Customers.AsNoTracking()
                .Where(value => value.Id == id)
                .Select(value => new
                {
                    value.Status,
                    value.LockInstallationConfirmedAtUtc,
                    value.LockInstallationConfirmedInstallationId,
                    value.LockInstallationConfirmedRegistrationId,
                    value.RowVersion
                })
                .SingleOrDefaultAsync(ct);
            if (current is null) return Results.NotFound();
            if (current.LockInstallationConfirmedAtUtc is not null)
                // Idempotent: the recorded fact is returned unchanged; no second record, no audit
                // duplicate, and the original evidence is never touched again.
                return Results.Ok(new
                {
                    confirmed = true,
                    alreadyConfirmed = true,
                    confirmedAtUtc = current.LockInstallationConfirmedAtUtc,
                    installationId = current.LockInstallationConfirmedInstallationId,
                    registrationId = current.LockInstallationConfirmedRegistrationId,
                    rowVersion = Convert.ToBase64String(current.RowVersion)
                });
            if (string.Equals(current.Status, VendorCustomerArchive.ArchivedStatus, StringComparison.Ordinal))
                return Results.Conflict(new { error = VendorLockInstallationConfirmation.CustomerArchived });
            // Only a request that would create a new confirmation is subject to the optimistic check.
            if (!current.RowVersion.AsSpan().SequenceEqual(expectedVersion))
                return Results.Conflict(new { error = "stale_row_version" });
            var installationCodes = await db.Installations.AsNoTracking().Where(value => value.CustomerId == id)
                .Select(value => value.InstallationCode).ToListAsync(ct);
            // Validated evidence decides: without an accepted installation-registration baseline the
            // operator cannot confirm anything (409, nothing written).
            var evidence = await VendorLockInstallationConfirmation.LatestEvidenceAsync(
                db, item.CustomerNumber, installationCodes, ct);
            if (evidence is null)
                return Results.Conflict(new { error = VendorLockInstallationConfirmation.EvidenceMissing });
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            db.Entry(item).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            item.LockInstallationConfirmedAtUtc = now;
            item.LockInstallationConfirmedInstallationId = evidence.InstallationId;
            item.LockInstallationConfirmedRegistrationId = evidence.Id;
            item.UpdatedAtUtc = now;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "stale_row_version" }); }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id,
                VendorLockInstallationConfirmation.AuditConfirmed,
                nameof(VendorCustomer), id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N"),
                // The evidence reference lives on the customer row AND in the audit context, so the
                // recorded fact is traceable even if the row is later superseded: the installation
                // id and the accepted registration (evidence) id are allow-listed metadata keys.
                VendorAuditMetadata.TryNormalize(System.Text.Json.JsonSerializer.Serialize(new
                {
                    field = "lockInstallation",
                    from = "Unconfirmed",
                    to = "Confirmed",
                    installationId = evidence.InstallationId,
                    registrationId = evidence.Id.ToString("D")
                }), out var confirmationMetadata) ? confirmationMetadata : null), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new
            {
                confirmed = true,
                alreadyConfirmed = false,
                confirmedAtUtc = item.LockInstallationConfirmedAtUtc,
                installationId = item.LockInstallationConfirmedInstallationId,
                registrationId = item.LockInstallationConfirmedRegistrationId,
                rowVersion = Convert.ToBase64String(item.RowVersion)
            });
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.InstallationsManage));

        var installationMutations = endpoints.MapGroup("/api/vendor/installations")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.InstallationsManage));
        installationMutations.MapPut("/{id:guid}", async (
            Guid id, UpdateInstallationRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedVersion))
                return Results.BadRequest(new { error = "invalid_row_version" });
            var access = await authorization.AuthorizeAsync(context.User, new VendorResourceDescriptor("installation", id),
                VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsManage));
            if (!access.Succeeded) return Results.Forbid();
            var item = await db.Installations.SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();
            // Reject stale tokens even when submitted values match current values.
            // EF Core may skip UPDATE for no-op changes, bypassing SQL rowversion concurrency checks.
            if (!item.RowVersion.AsSpan().SequenceEqual(expectedVersion))
                return Results.Conflict(new { error = "stale_row_version" });
            // D-127: InstallationCode is bound into signed provisioning payloads, so it is immutable
            // (blank or the same value is accepted). Blank Environment/DeploymentType keep the stored value.
            var code = VendorCustomerProfileRules.Clean(request.InstallationCode);
            if (code is not null && !string.Equals(code, item.InstallationCode, StringComparison.Ordinal))
                return Results.BadRequest(new { error = "installation_code_immutable" });
            var name = VendorCustomerProfileRules.Clean(request.Name);
            var environment = VendorCustomerProfileRules.Clean(request.Environment) ?? item.Environment;
            var deploymentType = VendorCustomerProfileRules.Clean(request.DeploymentType) ?? item.DeploymentType;
            if (name is null || name.Length > 200 ||
                !VendorBusinessMutationRules.IsSupportedEnvironment(environment) ||
                deploymentType is not null && !VendorBusinessDetailRules.IsSupportedDeploymentType(deploymentType) ||
                !VendorBusinessDetailRules.TryNormalizeInstallationDetails(request.Domain, request.Hostname,
                    request.OperatingSystem, request.ProductVersion, request.Edition, request.Notes, out var details))
                return Results.BadRequest(new { error = "invalid_installation" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Entry(item).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            item.Name = name;
            item.Environment = environment;
            item.DeploymentType = deploymentType;
            ApplyInstallationDetails(item, details!);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "stale_row_version" }); }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                LogUniqueConflict(context, exception); return Results.Conflict(new { error = "installation_code_exists" }); }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.installation.updated",
                nameof(VendorInstallation), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(InstallationResponse.From(item));
        });

        // Same direct contract as the customer status change, with the installation's own permission.
        installationMutations.MapPost("/{id:guid}/status", async (
            Guid id, SetVendorResourceStatusRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, CancellationToken ct) =>
        {
            // Same no-store contract as the customer status change above.
            context.Response.Headers.CacheControl = "no-store";
            // Same exception-based antiforgery enforcement as the customer status change above:
            // the caller-supplied token material must never become a user-controlled boolean guard
            // between the request and the authorization call (CWE-807, cs/user-controlled-bypass).
            // ValidateRequestAsync fails closed with the identical 400 contract.
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            }
            // Authorization before payload decoding, exactly like the customer route above.
            var access = await authorization.AuthorizeAsync(context.User, new VendorResourceDescriptor("installation", id),
                VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsManage));
            if (!access.Succeeded) return Results.Forbid();
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedVersion))
                return Results.BadRequest(new { error = "invalid_row_version" });
            var item = await db.Installations.SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();
            if (!item.RowVersion.AsSpan().SequenceEqual(expectedVersion))
                return Results.Conflict(new { error = "stale_row_version" });
            if (!VendorBusinessMutationRules.IsOperationalStatusTransitionAllowed(item.Status, request.TargetStatus))
                return Results.Conflict(new { error = "invalid_status_transition" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Entry(item).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            item.Status = request.TargetStatus!;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "stale_row_version" }); }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.installation.status-changed",
                nameof(VendorInstallation), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new VendorResourceStatusResponse(item.Id, item.Status, Convert.ToBase64String(item.RowVersion)));
        });

        var contractMutations = endpoints.MapGroup("/api/vendor/contracts")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.ContractsManage));
        contractMutations.MapPut("/{id:guid}", async (
            Guid id, UpdateContractRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedVersion))
                return Results.BadRequest(new { error = "invalid_row_version" });
            var access = await authorization.AuthorizeAsync(context.User, new VendorResourceDescriptor("contract", id),
                VendorResourceCatalog.PolicyFor("contract", VendorPermissionCatalog.ContractsManage));
            if (!access.Succeeded) return Results.Forbid();
            var item = await db.Contracts.SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();
            // Reject stale tokens even when submitted values match current values.
            // EF Core may skip UPDATE for no-op changes, bypassing SQL rowversion concurrency checks.
            if (!item.RowVersion.AsSpan().SequenceEqual(expectedVersion))
                return Results.Conflict(new { error = "stale_row_version" });
            if (!VendorBusinessMutationRules.IsDraft(item.Status))
                return Results.Conflict(new { error = "contract_not_editable_after_draft" });
            var number = request.ContractNumber?.Trim();
            var currency = request.CurrencyCode?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(number) || number.Length > 64 ||
                request.EndsAtUtc.HasValue && request.EndsAtUtc.Value < request.StartsAtUtc ||
                currency is null || currency.Length != 3 || !currency.All(char.IsAsciiLetter) ||
                !VendorBusinessDetailRules.TryNormalizeContractDetails(request.Title, request.ContractType,
                    request.SignedAtUtc, request.Amount, request.Notes, request.EndsAtUtc, out var details))
                return Results.BadRequest(new { error = "invalid_contract" });
            if (await db.Contracts.AnyAsync(value => value.Id != id && value.CustomerId == item.CustomerId && value.ContractNumber == number, ct))
                return Results.Conflict(new { error = "contract_number_exists" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Entry(item).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            item.ContractNumber = number;
            item.StartsAtUtc = request.StartsAtUtc;
            item.EndsAtUtc = request.EndsAtUtc;
            item.CurrencyCode = currency;
            ApplyContractDetails(item, details!);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "stale_row_version" }); }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                LogUniqueConflict(context, exception); return Results.Conflict(new { error = "contract_number_exists" }); }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.contract.updated",
                nameof(VendorContract), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(ContractResponse.From(item));
        });

        // License form bootstrap: the server-owned product catalog, plan defaults/ceilings and the
        // product resolved from real contract/customer history (never from client input).
        // Manage, not read: this endpoint exists to power the create/edit license forms, which are
        // themselves gated on LicensesManage — a manage-only operator (no read claim) must not be
        // blocked client-side from creating a license, and read-only viewers never open the form.
        endpoints.MapGet("/api/vendor/license-defaults", async (
            Guid? customerId, Guid? contractId, VendorDbContext db,
            IOptions<VendorLicensingOptions> licensingOptions, CancellationToken ct) =>
        {
            var options = licensingOptions.Value;
            string? resolvedProductCode = null;
            string? resolutionSource = null;
            if (contractId.HasValue)
            {
                resolvedProductCode = await db.Licenses.AsNoTracking()
                    .Where(item => item.ContractId == contractId.Value)
                    .OrderByDescending(item => item.CreatedAtUtc)
                    .Select(item => item.ProductCode)
                    .FirstOrDefaultAsync(ct);
                if (resolvedProductCode is not null) resolutionSource = "contract";
            }
            if (resolvedProductCode is null && customerId.HasValue)
            {
                resolvedProductCode = await db.Licenses.AsNoTracking()
                    .Where(item => item.CustomerId == customerId.Value)
                    .OrderByDescending(item => item.CreatedAtUtc)
                    .Select(item => item.ProductCode)
                    .FirstOrDefaultAsync(ct);
                if (resolvedProductCode is not null) resolutionSource = "customer";
            }
            // History may hold legacy codes; anything outside the catalog falls back to the default.
            if (!VendorProductCatalog.IsKnown(resolvedProductCode))
            {
                resolvedProductCode = VendorProductCatalog.Default()?.Code;
                resolutionSource = resolvedProductCode is null ? null : "catalog-default";
            }
            var plan = options.DefaultPlan();
            return Results.Ok(new
            {
                products = VendorProductCatalog.Products
                    .Select(item => new { code = item.Code, name = item.Name }).ToArray(),
                resolvedProductCode,
                resolutionSource,
                plan = new
                {
                    code = plan.Code,
                    label = plan.Label,
                    defaultMaxCompanies = plan.DefaultMaxCompanies,
                    maxCompaniesCeiling = plan.MaxCompaniesCeiling,
                    defaultMaxUsers = plan.DefaultMaxUsers,
                    maxUsersCeiling = plan.MaxUsersCeiling,
                },
                plans = options.EffectivePlans.Select(item => new
                {
                    code = item.Code,
                    label = item.Label,
                    defaultMaxCompanies = item.DefaultMaxCompanies,
                    maxCompaniesCeiling = item.MaxCompaniesCeiling,
                    defaultMaxUsers = item.DefaultMaxUsers,
                    maxUsersCeiling = item.MaxUsersCeiling,
                }).ToArray(),
            });
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage));

        var licenseMutations = endpoints.MapGroup("/api/vendor/licenses")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage));
        licenseMutations.MapPut("/{id:guid}", async (
            Guid id, UpdateLicenseRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, IOptions<VendorLicensingOptions> licensingOptions, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            if (!VendorBusinessMutationRules.TryDecodeRowVersion(request.RowVersion, out var expectedVersion))
                return Results.BadRequest(new { error = "invalid_row_version" });
            var access = await authorization.AuthorizeAsync(context.User, new VendorResourceDescriptor("license", id),
                VendorResourceCatalog.PolicyFor("license", VendorPermissionCatalog.LicensesManage));
            if (!access.Succeeded) return Results.Forbid();
            var item = await db.Licenses.SingleOrDefaultAsync(value => value.Id == id, ct);
            if (item is null) return Results.NotFound();
            // Reject stale tokens even when submitted values match current values.
            // EF Core may skip UPDATE for no-op changes, bypassing SQL rowversion concurrency checks.
            if (!item.RowVersion.AsSpan().SequenceEqual(expectedVersion))
                return Results.Conflict(new { error = "stale_row_version" });
            if (!VendorBusinessMutationRules.IsDraft(item.Status))
                return Results.Conflict(new { error = "license_not_editable_after_draft" });
            var number = request.LicenseNumber?.Trim();
            var product = request.ProductCode?.Trim();
            if (string.IsNullOrWhiteSpace(number) || number.Length > 64 ||
                string.IsNullOrWhiteSpace(product) || product.Length > 64)
                return Results.BadRequest(new { error = "invalid_license" });
            // Server-owned license numbers: the client's copy is validated exactly as before (a
            // reserved pattern is still rejected on a changed value) but PUT never rewrites the
            // stored number — it stays fixed through every later stage of the lifecycle.
            if (!string.Equals(number, item.LicenseNumber, StringComparison.Ordinal) &&
                VendorBusinessNumbering.IsReservedExplicitNumber(VendorBusinessNumbering.LicensePrefix, number))
                return Results.BadRequest(new { error = "invalid_license", field = "licenseNumber", reason = ReservedNumberReason });
            // Products are server-owned: only catalog codes may be stored, never a fabricated code.
            if (!VendorProductCatalog.IsKnown(product))
                return Results.BadRequest(new { error = "invalid_product", field = "productCode" });
            var resolution = await ResolveLicenseEntitlementsAsync(request.LicenseKind, request.MaxCompanies,
                request.Subsystems, request.GraceDays, request.ValidFromUtc, request.ValidUntilUtc,
                request.Companies, item.CompanyEntitlementsDraftJson, request.FormatVersion, request.Subjects,
                item.CustomerId, request.InstallationId, db, ct, request.Scopes);
            if (resolution.Error is not null) return resolution.Error;
            var entitlements = resolution.Entitlements!;
            var draftJson = resolution.DraftJson;
            if (await db.Licenses.AnyAsync(value => value.Id != id && value.LicenseNumber == number, ct))
                return Results.Conflict(new { error = "license_number_exists" });
            if (request.ContractId.HasValue && !await db.Contracts.AnyAsync(value =>
                    value.Id == request.ContractId.Value && value.CustomerId == item.CustomerId, ct))
                return Results.BadRequest(new { error = "contract_customer_mismatch" });
            if (request.InstallationId.HasValue && !await db.Installations.AnyAsync(value =>
                    value.Id == request.InstallationId.Value && value.CustomerId == item.CustomerId, ct))
                return Results.BadRequest(new { error = "installation_customer_mismatch" });
            // Limits are governed by the license's stored plan: the plan ceiling is enforced on
            // edits too, and any change of maxCompanies or of a surviving company's maxUsers needs
            // a mandatory reason (adding/removing Draft companies stays structural).
            // A legacy NULL plan code resolves to the configured default; a non-null code whose
            // plan was removed from configuration must not fall back to (possibly wider) default
            // ceilings — such an edit is rejected and the stored code is left untouched.
            var plan = item.PlanCode is null
                ? licensingOptions.Value.DefaultPlan()
                : licensingOptions.Value.FindPlan(item.PlanCode);
            if (plan is null)
                return Results.BadRequest(new { error = "invalid_plan", field = "planCode" });
            if (entitlements!.MaxCompanies > plan.MaxCompaniesCeiling)
                return Results.BadRequest(new
                {
                    error = "limit_above_plan_ceiling",
                    field = "maxCompanies",
                    reason = $"maxCompanies must be <= {plan.MaxCompaniesCeiling} for plan {plan.Code}"
                });
            if (VendorV3LicenseDraft.ExceedsMaxUsersCeiling(
                    request.Companies, request.Scopes, request.Subjects, plan.MaxUsersCeiling))
                return Results.BadRequest(new
                {
                    error = "limit_above_plan_ceiling",
                    field = "maxUsers",
                    reason = $"maxUsers must be <= {plan.MaxUsersCeiling} for plan {plan.Code}"
                });
            var maxCompaniesChanged = entitlements.MaxCompanies != item.MaxCompanies;
            // Reference-keyed transitions: one card per surviving company whose maxUsers actually
            // changed, keyed by the stable server-assigned CompanyReference. A positional snapshot
            // would let a reorder+change request record a misleading (or identical) from/to and
            // could never identify WHICH company moved.
            var currentEntries = VendorLicenseCompanyDraft.ToResponse(item.CompanyEntitlementsDraftJson)
                ?? Array.Empty<VendorCompanyDraftEntry>();
            var nextByReference = (VendorLicenseCompanyDraft.ToResponse(draftJson)
                ?? Array.Empty<VendorCompanyDraftEntry>())
                .ToDictionary(value => value.CompanyReference, StringComparer.Ordinal);
            var changedCompanyLimits = currentEntries
                .Where(value => nextByReference.TryGetValue(value.CompanyReference, out var kept) &&
                    (value.MaxUsers ?? 0) != (kept.MaxUsers ?? 0))
                .Select(value => new
                {
                    value.CompanyReference,
                    From = value.MaxUsers ?? 0,
                    To = nextByReference[value.CompanyReference].MaxUsers ?? 0
                })
                .ToArray();
            // Individual scopes follow the same rule, keyed by the server-assigned ScopeReference.
            var nextScopesByReference = (VendorLicenseCompanyDraft.ScopesToResponse(draftJson)
                ?? Array.Empty<VendorScopeDraftEntry>())
                .ToDictionary(value => value.ScopeReference, StringComparer.Ordinal);
            var changedScopeLimits = (VendorLicenseCompanyDraft.ScopesToResponse(item.CompanyEntitlementsDraftJson)
                    ?? Array.Empty<VendorScopeDraftEntry>())
                .Where(value => nextScopesByReference.TryGetValue(value.ScopeReference, out var kept) &&
                    (value.MaxUsers ?? 0) != (kept.MaxUsers ?? 0))
                .Select(value => new
                {
                    value.ScopeReference,
                    From = value.MaxUsers ?? 0,
                    To = nextScopesByReference[value.ScopeReference].MaxUsers ?? 0
                })
                .ToArray();
            var limitsChanged = maxCompaniesChanged || changedCompanyLimits.Length > 0 || changedScopeLimits.Length > 0;
            var limitChangeReason = request.LimitChangeReason?.Trim();
            if (limitChangeReason is { Length: > 200 })
                return Results.BadRequest(new { error = "invalid_license", field = "limitChangeReason" });
            if (limitsChanged && string.IsNullOrEmpty(limitChangeReason))
                return Results.BadRequest(new { error = "limit_change_reason_required", field = "limitChangeReason" });
            // One metadata card per changed limit, captured while the row still holds the previous
            // values (before any assignment below). A change whose context cannot be normalized
            // (control characters, over-long encoded reason) is rejected here — the commit must
            // never lose the mandatory reason or from/to silently.
            var maxCompaniesMetadata = maxCompaniesChanged
                ? BuildLicenseLimitsMetadata("maxCompanies", item.MaxCompanies, entitlements.MaxCompanies,
                    plan.Code, limitChangeReason)
                : null;
            var companyUsersMetadata = changedCompanyLimits
                .Select(change => BuildLicenseLimitsMetadata("companyMaxUsers",
                    $"{change.CompanyReference}:{change.From}",
                    $"{change.CompanyReference}:{change.To}",
                    plan.Code, limitChangeReason))
                .ToArray();
            var scopeUsersMetadata = changedScopeLimits
                .Select(change => BuildLicenseLimitsMetadata("scopeMaxUsers",
                    $"{change.ScopeReference}:{change.From}",
                    $"{change.ScopeReference}:{change.To}",
                    plan.Code, limitChangeReason))
                .ToArray();
            if (maxCompaniesChanged && maxCompaniesMetadata is null ||
                companyUsersMetadata.Any(card => card is null) || scopeUsersMetadata.Any(card => card is null))
                return Results.BadRequest(new { error = "invalid_license", field = "limitChangeReason" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await VendorRowLocks.LicenseAsync(db, id, ct);
            if (request.InstallationId.HasValue && request.InstallationId != item.InstallationId)
            {
                await VendorRowLocks.InstallationAsync(db, request.InstallationId.Value, ct);
                if (await db.Licenses.AnyAsync(other => other.Id != item.Id &&
                        other.InstallationId == request.InstallationId.Value && other.Status != "Revoked", ct))
                    return Results.Conflict(new { error = "installation_license_exists" });
                // Re-read under the lock: it may have been removed or deactivated since the check above.
                var targetStatus = await db.Installations.AsNoTracking()
                    .Where(value => value.Id == request.InstallationId.Value && value.CustomerId == item.CustomerId)
                    .Select(value => value.Status).SingleOrDefaultAsync(ct);
                if (targetStatus is null)
                    return Results.BadRequest(new { error = "installation_customer_mismatch" });
                if (targetStatus != "Active")
                    return Results.Conflict(new { error = "installation_inactive" });
            }
            // A binding sent from the setup wizard must still be what that setup selects.
            if (request.SetupId is { } setupId &&
                !await VendorRowLocks.SetupStillSelectsAsync(db, setupId, id, request.InstallationId, ct))
                return Results.Conflict(new { error = "setup_selection_changed" });
            db.Entry(item).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            item.ContractId = request.ContractId;
            item.InstallationId = request.InstallationId;
            // item.LicenseNumber intentionally untouched: server-owned, immutable after creation.
            item.ProductCode = product;
            item.LicenseKind = entitlements!.LicenseKind;
            item.MaxCompanies = entitlements.MaxCompanies;
            // Legacy SubsystemsJson is untouched for company-scoped licenses (never reinterpreted for v2).
            if (draftJson is null) item.SubsystemsJson = entitlements.SubsystemsJson;
            item.CompanyEntitlementsDraftJson = draftJson;
            item.GraceDays = entitlements.GraceDays;
            item.ValidFromUtc = request.ValidFromUtc;
            item.ValidUntilUtc = request.ValidUntilUtc;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "stale_row_version" }); }
            catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
            {
                LogUniqueConflict(context, exception); return Results.Conflict(new { error = "license_number_exists" }); }
            var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
            if (!limitsChanged)
            {
                await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.license.metadata-updated",
                    nameof(VendorLicense), item.Id.ToString("D"), correlationId), ct);
            }
            else
            {
                // Each changed limit records its own from/to transition in the same request.
                if (maxCompaniesMetadata is not null)
                    await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.license.limits-updated",
                        nameof(VendorLicense), item.Id.ToString("D"), correlationId, maxCompaniesMetadata), ct);
                foreach (var card in companyUsersMetadata.Concat(scopeUsersMetadata))
                {
                    if (card is not null)
                        await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.license.limits-updated",
                            nameof(VendorLicense), item.Id.ToString("D"), correlationId, card), ct);
                }
            }
            await tx.CommitAsync(ct);
            return Results.Ok(ToLicenseResponse(item));
        });

        // Signed-envelope delivery for the offline license exchange (#394): returns the exact stored
        // envelope JSON of the latest signed revision after re-verifying stored integrity, trust and
        // signature. Export never mutates license state; delivery/ACK lifecycle tracking stays in the
        // separate provisioning/amendment flows (#228/#393) and is not claimed here.
        endpoints.MapGet("/api/vendor/licenses/{licenseId:guid}/envelope/export", async (
            Guid licenseId, HttpContext context, IAuthorizationService authorization,
            VendorDbContext db, UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            LicenseSigningTrustStore licenseTrustStore, TimeProvider timeProvider, CancellationToken ct) =>
        {
            var access = await authorization.AuthorizeAsync(context.User,
                new VendorResourceDescriptor("license", licenseId),
                VendorResourceCatalog.PolicyFor("license", VendorPermissionCatalog.LicensesRead));
            if (!access.Succeeded) return Results.Forbid();

            var license = await db.Licenses.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == licenseId, ct);
            if (license is null) return Results.NotFound();

            if (!string.Equals(license.Status, "Issued", StringComparison.Ordinal) ||
                license.InstallationId is null)
                return Results.Conflict(new { error = "license_envelope_not_ready" });

            var storedEnvelope = await db.SignedLicenseEnvelopes.AsNoTracking()
                .Where(item => item.LicenseId == licenseId)
                .OrderByDescending(item => item.Sequence)
                .FirstOrDefaultAsync(ct);
            if (storedEnvelope is null || storedEnvelope.Sequence < 1 ||
                string.IsNullOrWhiteSpace(storedEnvelope.EnvelopeJson))
                return Results.Conflict(new { error = "license_envelope_missing" });

            LicenseEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize<LicenseEnvelope>(storedEnvelope.EnvelopeJson, EnvelopeJsonOptions);
            }
            catch (JsonException)
            {
                return Results.Conflict(new { error = "license_envelope_invalid" });
            }

            if (envelope is null ||
                envelope.FormatVersion != LicenseAlgorithms.CurrentFormatVersion ||
                !string.Equals(envelope.Kid, storedEnvelope.KeyId, StringComparison.Ordinal) ||
                !string.Equals(envelope.Algorithm, storedEnvelope.Algorithm, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(envelope.PayloadJson) ||
                !string.Equals(
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant(),
                    storedEnvelope.PayloadSha256,
                    StringComparison.Ordinal))
                return Results.Conflict(new { error = "license_envelope_invalid" });

            if (!licenseTrustStore.TryGetTrustedPublicKey(envelope.Kid, out var publicKey))
                return Results.Json(
                    new { error = "license_envelope_signing_key_untrusted" },
                    statusCode: StatusCodes.Status503ServiceUnavailable);

            // Delivery keeps the signed bytes authoritative: signature and installation binding are
            // re-verified, but the payload is exported exactly as stored — including a currently
            // Restricted state — because that signed state is what the customer must persist (D-059).
            var inspector = new VendorLicenseEnvelopeInspector(timeProvider);
            // One installation identifier everywhere: the signed payloads carry the installation code.
            var installationCode = await db.Installations.AsNoTracking()
                .Where(item => item.Id == license.InstallationId.Value)
                .Select(item => item.InstallationCode)
                .SingleOrDefaultAsync(ct);
            var validation = inspector.Validate(envelope, installationCode ?? string.Empty, publicKey.ToArray());
            if (!validation.Success || validation.Payload is null)
                return Results.Conflict(new
                {
                    error = string.Equals(validation.ErrorCode, "evaluation_invalid", StringComparison.Ordinal)
                        ? "license_envelope_not_currently_valid"
                        : "license_envelope_signature_invalid"
                });

            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await audit.AppendAsync(new VendorAuditWriteRequest(
                actor.Id, "vendor.license.envelope-exported", nameof(VendorLicense),
                license.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);

            context.Response.Headers["Cache-Control"] = "no-store";
            context.Response.Headers["Pragma"] = "no-cache";
            // Exactly the stored envelope JSON: the customer import deserializes the same
            // LicenseEnvelope contract and re-verifies the signature over the same payload bytes.
            return Results.Text(storedEnvelope.EnvelopeJson, "application/json");
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesRead));

        return endpoints;
    }

    /// <summary>
    /// Chooses legacy v1/v2 or explicit v3 metadata. A v3 draft always binds to persisted Subject
    /// identities and the installation's signed deployment model; client input can never invent a
    /// SubjectReference or CompanyReference.
    /// </summary>
    private static async Task<LicenseEntitlementResolution> ResolveLicenseEntitlementsAsync(
        string? licenseKind, int? maxCompanies, IReadOnlyList<string>? subsystems, int? graceDays,
        DateTimeOffset validFromUtc, DateTimeOffset? validUntilUtc,
        IReadOnlyList<VendorCompanyDraftInput>? companies, string? existingDraftJson,
        int? formatVersion, IReadOnlyList<VendorSubjectDraftInput>? subjects,
        Guid customerId, Guid? installationId, VendorDbContext db, CancellationToken ct,
        IReadOnlyList<VendorScopeDraftInput>? scopes = null)
    {
        static LicenseEntitlementResolution Fail(IResult error) => new(error, null, null);
        if (formatVersion is not null && formatVersion != VendorV3LicenseDraft.FormatVersion)
            return Fail(Results.BadRequest(new { error = "invalid_license", field = "formatVersion" }));

        var isV3 = formatVersion == VendorV3LicenseDraft.FormatVersion || subjects is not null ||
            VendorLicenseCompanyDraft.IsV3(existingDraftJson);
        if (!isV3)
        {
            // Scope allocation exists only in v3 drafts; never drop it silently.
            if (scopes is { Count: > 0 })
                return Fail(Results.BadRequest(new { error = "invalid_v3_scope_allocation", field = "scopes" }));
            if (companies is null)
            {
                if (existingDraftJson is not null)
                    return Fail(Results.BadRequest(new { error = "company_entitlements_required" }));
                if (subsystems is not null && subsystems.Any(code =>
                        string.Equals(code?.Trim(), LicenseSubsystemCodes.TradeImport, StringComparison.OrdinalIgnoreCase)))
                    return Fail(Results.BadRequest(new
                    {
                        error = "trade_requires_company_scope",
                        field = "subsystems",
                        reason = "trade_import is a company-level entitlement (D-059 and the v2/v3 license contracts): grant it to a purchasing company in companies[].modules (v2) or by subject purchase with explicit company allocation (v3), never as an installation-level subsystem"
                    }));
                return VendorLicenseEntitlementRules.TryNormalize(licenseKind, maxCompanies, subsystems,
                    graceDays, validFromUtc, validUntilUtc, out var normalized)
                    ? new LicenseEntitlementResolution(null, normalized, null)
                    : Fail(Results.BadRequest(new { error = "invalid_license" }));
            }

            if (subsystems is { Count: > 0 })
                return Fail(Results.BadRequest(new { error = "subsystems_not_allowed_for_company_license" }));
            if (!VendorLicenseEntitlementRules.TryNormalizeCompanyScoped(licenseKind, maxCompanies, graceDays,
                    validFromUtc, validUntilUtc, out var companyNormalized))
                return Fail(Results.BadRequest(new { error = "invalid_license" }));
            if (!VendorLicenseCompanyDraft.TryNormalize(companies, existingDraftJson, companyNormalized.MaxCompanies,
                    out var companyDraftJson, out var draftError))
                return Fail(Results.BadRequest(new { error = VendorLicenseCompanyDraft.ToApiErrorCode(draftError!) }));
            return new LicenseEntitlementResolution(null, companyNormalized, companyDraftJson);
        }

        if (formatVersion != VendorV3LicenseDraft.FormatVersion || subjects is null || companies is null ||
            subsystems is { Count: > 0 } || graceDays is not null and not 0)
            return Fail(Results.BadRequest(new { error = "invalid_v3_license_draft" }));
        if (installationId is not { } v3InstallationId)
            return Fail(Results.BadRequest(new { error = "installation_required", field = "installationId" }));
        var installation = await db.Installations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == v3InstallationId && item.CustomerId == customerId, ct);
        if (installation is null)
            return Fail(Results.BadRequest(new { error = "installation_customer_mismatch" }));
        var deployment = installation.DeploymentType switch
        {
            "Dedicated" => LicenseDeploymentModels.Dedicated,
            "Cloud" => LicenseDeploymentModels.Cloud,
            _ => null
        };
        if (deployment is null)
            return Fail(Results.BadRequest(new { error = "installation_deployment_type_required" }));
        if (!VendorLicenseEntitlementRules.TryNormalizeV3(deployment, licenseKind, maxCompanies,
                validFromUtc, validUntilUtc, out var v3Normalized))
            return Fail(Results.BadRequest(new { error = "invalid_license" }));

        var knownSubjects = await db.LicenseSubjects.AsNoTracking()
            .Where(item => item.CustomerId == customerId)
            .ToListAsync(ct);
        if (!VendorV3LicenseDraft.TryNormalize(subjects, companies, customerId, knownSubjects, deployment,
                v3Normalized.MaxCompanies, validFromUtc, validUntilUtc, existingDraftJson, null,
                out var v3DraftJson, out var v3Error, scopes, scopesEnabled: true))
            return Fail(Results.BadRequest(new { error = VendorLicenseCompanyDraft.ToApiErrorCode(v3Error!) }));
        return new LicenseEntitlementResolution(null, v3Normalized, v3DraftJson);
    }

    private sealed record LicenseEntitlementResolution(
        IResult? Error, NormalizedVendorLicenseEntitlements? Entitlements, string? DraftJson);

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 };

    /// <summary>Idempotency keys are opaque client tokens: 1-64 chars, URL/JSON-safe charset only.</summary>
    private static bool IsValidIdempotencyKey(string key) =>
        key.Length is >= 1 and <= 64 &&
        key.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or ':' or '-');

    /// <summary>
    /// Replay response for a create that already happened under the same idempotency key: a
    /// matching fingerprint returns the stored license (200), a divergent payload conflicts (409).
    /// The fingerprint is the immutable creation record — the mutable license row is never consulted,
    /// so a later limit update cannot poison the original create's replay.
    /// </summary>
    private static IResult LicenseReplayResult(VendorLicense existing, string fingerprint)
    {
        if (!string.Equals(existing.IdempotencyFingerprint, fingerprint, StringComparison.Ordinal))
            return Results.Conflict(new { error = "idempotency_key_mismatch" });
        return Results.Ok(ToLicenseResponse(existing));
    }

    /// <summary>
    /// SHA-256 over the canonical, server-normalized create inputs (identity, references, requested
    /// number, product/plan, entitlements exactly as stored, and the exact validity instants).
    /// Computed only for keyed creates and stored next to the key as the immutable replay record.
    /// </summary>
    internal static string ComputeCreateFingerprint(
        CreateLicenseRequest request, string? requestedNumber, string product,
        VendorLicensePlan plan, NormalizedVendorLicenseEntitlements entitlements)
    {
        if (request.FormatVersion == VendorV3LicenseDraft.FormatVersion)
        {
            // v3 uses structured JSON instead of delimiter-joined fields: descriptors and enum
            // values may legitimately contain '|', ';', ',' or '~'. Array order is insignificant
            // for grants/terms, so sort their normalized JSON rows before hashing.
            var structuredCanonical = request.Scopes is { Count: > 0 } ? JsonSerializer.Serialize(new
            {
                CustomerId = request.CustomerId.ToString("D"),
                ContractId = request.ContractId?.ToString("D"),
                InstallationId = request.InstallationId?.ToString("D"),
                LicenseNumber = requestedNumber,
                ProductCode = product,
                PlanCode = plan.Code,
                LicenseKind = entitlements.LicenseKind,
                MaxCompanies = entitlements.MaxCompanies,
                GraceDays = entitlements.GraceDays,
                FormatVersion = request.FormatVersion,
                Companies = CompaniesFingerprintRows(request.Companies),
                Subjects = SubjectsFingerprintRows(request.Subjects),
                Scopes = ScopesFingerprintRows(request.Scopes),
                ValidFromUtc = request.ValidFromUtc.ToUniversalTime(),
                ValidUntilUtc = request.ValidUntilUtc?.ToUniversalTime()
            }) : JsonSerializer.Serialize(new
            {
                CustomerId = request.CustomerId.ToString("D"),
                ContractId = request.ContractId?.ToString("D"),
                InstallationId = request.InstallationId?.ToString("D"),
                LicenseNumber = requestedNumber,
                ProductCode = product,
                PlanCode = plan.Code,
                LicenseKind = entitlements.LicenseKind,
                MaxCompanies = entitlements.MaxCompanies,
                GraceDays = entitlements.GraceDays,
                FormatVersion = request.FormatVersion,
            Companies = CompaniesFingerprintRows(request.Companies),
            Subjects = SubjectsFingerprintRows(request.Subjects),
                ValidFromUtc = request.ValidFromUtc.ToUniversalTime(),
                ValidUntilUtc = request.ValidUntilUtc?.ToUniversalTime()
            });
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(structuredCanonical)));
        }

        // Preserve the exact pre-v3 baseline: existing v1/v2 keys must still replay after upgrade.
        static string? GuidPart(Guid? value) => value?.ToString("D");
        var legacyCanonical = string.Join('|',
            request.CustomerId.ToString("D"),
            GuidPart(request.ContractId),
            GuidPart(request.InstallationId),
            requestedNumber ?? string.Empty,
            product,
            plan.Code,
            entitlements.LicenseKind,
            entitlements.MaxCompanies?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            entitlements.GraceDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            entitlements.SubsystemsJson,
            CompaniesFingerprintPart(request.Companies),
            request.ValidFromUtc.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            request.ValidUntilUtc?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(legacyCanonical)));
    }

    /// <summary>
    /// Deterministic company component of the create fingerprint: the submitted companies normalized
    /// exactly like the stored draft (trimmed descriptor, ordinal-sorted modules and features).
    /// Server-generated references are never part of it — POST rejects any client-supplied reference,
    /// so every create reference is a fresh GUID and hashing the stored draft would make every
    /// replay of a company-scoped keyed create diverge on its own generated GUIDs.
    /// </summary>
    private static string CompaniesFingerprintPart(IReadOnlyList<VendorCompanyDraftInput>? companies)
    {
        if (companies is null) return string.Empty;
        static string Invariant(int? value) =>
            value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        return string.Join(';', companies.Select(company =>
        {
            var modules = (company.Modules ?? Array.Empty<string>())
                .Where(code => code is not null)
                .Select(code => code!.Trim())
                .OrderBy<string, string>(item => item, StringComparer.Ordinal);
            var features = (company.Features ?? Array.Empty<LicenseFeatureEntitlement?>())
                .Where(feature => feature is not null)
                .Select(feature => string.Join(',',
                    feature!.Code?.Trim() ?? string.Empty,
                    feature.Type?.Trim() ?? string.Empty,
                    feature.Enabled is null ? string.Empty : feature.Enabled.Value ? "1" : "0",
                    Invariant(feature.MaxCount),
                    feature.EnumValue ?? string.Empty))
                .OrderBy<string, string>(item => item, StringComparer.Ordinal);
            return string.Join('|',
                company.CompanyReference?.Trim() ?? string.Empty,
                company.SubjectReference?.Trim() ?? string.Empty,
                company.Descriptor?.Trim() ?? string.Empty,
                string.Join(',', modules),
                Invariant(company.MaxUsers),
                string.Join(',', features));
        }));
    }

    private static IEnumerable<object> CompaniesFingerprintRows(IReadOnlyList<VendorCompanyDraftInput>? companies)
    {
        if (companies is null) yield break;
        var rows = companies.Where(company => company is not null).Select(company => (object)new
        {
            CompanyReference = company!.CompanyReference?.Trim() ?? string.Empty,
            SubjectReference = company.SubjectReference?.Trim() ?? string.Empty,
            Descriptor = company.Descriptor?.Trim() ?? string.Empty,
            Modules = (company.Modules ?? Array.Empty<string>())
                .Where(code => code is not null).Select(code => code!.Trim()).Order(StringComparer.Ordinal).ToArray(),
            MaxUsers = company.MaxUsers,
            Features = FeatureFingerprintRows(company.Features)
                .OrderBy(row => JsonSerializer.Serialize(row), StringComparer.Ordinal).ToArray()
        });
        foreach (var row in rows.OrderBy(row => JsonSerializer.Serialize(row), StringComparer.Ordinal)) yield return row;
    }

    private static IEnumerable<object> ScopesFingerprintRows(IReadOnlyList<VendorScopeDraftInput>? scopes)
    {
        if (scopes is null) yield break;
        var rows = scopes.Where(scope => scope is not null).Select(scope => (object)new
        {
            ScopeReference = scope!.ScopeReference?.Trim() ?? string.Empty,
            SubjectReference = scope.SubjectReference?.Trim() ?? string.Empty,
            Descriptor = scope.Descriptor?.Trim() ?? string.Empty,
            Modules = (scope.Modules ?? Array.Empty<string>())
                .Where(code => code is not null).Select(code => code!.Trim()).Order(StringComparer.Ordinal).ToArray(),
            MaxUsers = scope.MaxUsers,
            Features = FeatureFingerprintRows(scope.Features)
                .OrderBy(row => JsonSerializer.Serialize(row), StringComparer.Ordinal).ToArray()
        });
        foreach (var row in rows.OrderBy(row => JsonSerializer.Serialize(row), StringComparer.Ordinal)) yield return row;
    }

    private static IEnumerable<object> SubjectsFingerprintRows(IReadOnlyList<VendorSubjectDraftInput>? subjects)
    {
        if (subjects is null) yield break;
        static string Date(DateTimeOffset? value) =>
            value?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        var rows = subjects.Where(subject => subject is not null).Select(subject => subject!.ScopeMaxUsers is null
            ? (object)SubjectFingerprintRow(subject)
            : new { Subject = SubjectFingerprintRow(subject), subject.ScopeMaxUsers });
        foreach (var row in rows.OrderBy(row => JsonSerializer.Serialize(row), StringComparer.Ordinal)) yield return row;
    }

    private static object SubjectFingerprintRow(VendorSubjectDraftInput subject)
    {
        static string Date(DateTimeOffset? value) =>
            value?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        return new
        {
            SubjectReference = subject.SubjectReference?.Trim() ?? string.Empty,
            SubjectKind = subject.SubjectKind?.Trim() ?? string.Empty,
            Descriptor = subject.Descriptor?.Trim() ?? string.Empty,
            Modules = (subject.Modules ?? Array.Empty<string>())
                .Where(code => code is not null).Select(code => code!.Trim()).Order(StringComparer.Ordinal).ToArray(),
            Terms = (subject.ModuleTerms ?? Array.Empty<VendorModuleTermInput>())
                .Where(term => term is not null).Select(term => (object)new
                {
                    Code = term!.Code?.Trim() ?? string.Empty,
                    AccessUntilSpecified = term.AccessUntilSpecified,
                    AccessUntilUtc = Date(term.AccessUntilUtc),
                    SupportUntilSpecified = term.SupportUntilSpecified,
                    SupportUntilUtc = Date(term.SupportUntilUtc),
                    UpdatesUntilSpecified = term.UpdatesUntilSpecified,
                    UpdatesUntilUtc = Date(term.UpdatesUntilUtc)
                }).OrderBy(row => JsonSerializer.Serialize(row), StringComparer.Ordinal).ToArray(),
            Features = FeatureFingerprintRows(subject.Features)
                .OrderBy(row => JsonSerializer.Serialize(row), StringComparer.Ordinal).ToArray()
        };
    }

    private static IEnumerable<object> FeatureFingerprintRows(IReadOnlyList<LicenseFeatureEntitlement?>? features)
    {
        if (features is null) yield break;
        foreach (var feature in features.Where(feature => feature is not null))
            yield return new
            {
                Code = feature!.Code?.Trim() ?? string.Empty,
                Type = feature.Type?.Trim() ?? string.Empty,
                Enabled = feature.Enabled,
                MaxCount = feature.MaxCount,
                EnumValue = feature.EnumValue ?? string.Empty
            };
    }

    /// <summary>Shared license API projection (list, get, create, update, idempotent replay).</summary>
    private static LicenseResponse ToLicenseResponse(VendorLicense item, string? deploymentModel = null) => new(
        item.Id, item.CustomerId, item.ContractId, item.InstallationId, item.LicenseNumber, item.ProductCode,
        item.Status, item.LicenseKind, item.MaxCompanies,
        VendorLicenseCompanyDraft.EffectiveSubsystems(item.CompanyEntitlementsDraftJson, item.SubsystemsJson),
        item.GraceDays, item.LastIssuedSequence, item.ValidFromUtc, item.ValidUntilUtc, item.CreatedAtUtc,
        Convert.ToBase64String(item.RowVersion), VendorLicenseCompanyDraft.ToResponse(item.CompanyEntitlementsDraftJson),
        item.PlanCode,
        VendorLicenseCompanyDraft.IsV3(item.CompanyEntitlementsDraftJson) ? VendorV3LicenseDraft.FormatVersion :
            item.CompanyEntitlementsDraftJson is null ? LicensePayload.LegacyFormatVersion : LicensePayload.CurrentFormatVersion,
        VendorLicenseCompanyDraft.SubjectsToResponse(item.CompanyEntitlementsDraftJson),
        VendorLicenseCompanyDraft.IsV3(item.CompanyEntitlementsDraftJson)
            ? deploymentModel?.ToLowerInvariant() : null,
        VendorLicenseCompanyDraft.ScopesToResponse(item.CompanyEntitlementsDraftJson));

    /// <summary>
    /// Compact, allow-listed audit card for license-limit changes: which limit moved, the from/to
    /// values, the plan and the mandatory operator reason. There is no reason-only fallback: a card
    /// that cannot normalize returns NULL and the caller fails the request closed, so a committed
    /// limit change always carries its from/to context.
    /// </summary>
    private static string? BuildLicenseLimitsMetadata(string field, object? from, object? to, string plan, string? reason)
    {
        var card = new Dictionary<string, object?> { ["field"] = field, ["plan"] = plan };
        if (from is not null) card["from"] = from;
        if (to is not null) card["to"] = to;
        if (!string.IsNullOrWhiteSpace(reason)) card["reason"] = reason;
        return VendorAuditMetadata.TryNormalize(JsonSerializer.Serialize(card), out var normalized)
            ? normalized
            : null;
    }

    /// <summary>
    /// Maps a unique-index violation on VendorCustomers to a stable error code using only the index name.
    /// The SQL Server message also contains the duplicate key value (possibly a national code), so the
    /// message itself is never logged or returned.
    /// </summary>
    private static string ClassifyCustomerUniqueViolation(DbUpdateException exception)
    {
        var message = exception.GetBaseException().Message;
        if (message.Contains("IX_VendorCustomers_NationalId", StringComparison.Ordinal)) return "customer_national_id_exists";
        if (message.Contains("IX_VendorCustomers_NationalCode", StringComparison.Ordinal)) return "customer_national_code_exists";
        return "customer_number_exists";
    }

    private const string ReservedNumberReason = "reserved_number_pattern";

    private static IResult SequenceExhausted() =>
        Results.Conflict(new { error = "number_sequence_exhausted" });

    /// <summary>Structured log for a handled unique conflict: event, table and index name only (no exception text).</summary>
    internal static void LogUniqueConflict(HttpContext context, DbUpdateException exception) =>
        VendorUniqueConflictLog.Log(context, "Faranou.Vendor.Host.Authorization.VendorBusinessEndpoints", exception);

    private static IResult InvalidCustomer(VendorProfileValidationError error) =>
        Results.BadRequest(new { error = "invalid_customer", field = error.Field, reason = error.Reason });

    private static async Task<string?> FindCustomerIdentifierConflictAsync(
        VendorDbContext db, VendorCustomerProfile profile, Guid? excludedCustomerId, CancellationToken ct)
    {
        if (profile.NationalId is { } nationalId && await db.Customers.AnyAsync(item =>
                item.NationalId == nationalId && (!excludedCustomerId.HasValue || item.Id != excludedCustomerId.Value), ct))
            return "customer_national_id_exists";
        if (profile.NationalCode is { } nationalCode && await db.Customers.AnyAsync(item =>
                item.NationalCode == nationalCode && (!excludedCustomerId.HasValue || item.Id != excludedCustomerId.Value), ct))
            return "customer_national_code_exists";
        return null;
    }

    private static void ApplyCustomerProfile(VendorCustomer item, VendorCustomerProfile profile)
    {
        item.CustomerType = profile.CustomerType;
        item.NationalId = profile.NationalId;
        item.RegistrationNumber = profile.RegistrationNumber;
        item.EconomicCode = profile.EconomicCode;
        item.NationalCode = profile.NationalCode;
        item.ContactName = profile.ContactName;
        item.ContactTitle = profile.ContactTitle;
        item.Phone = profile.Phone;
        item.Mobile = profile.Mobile;
        item.Email = profile.Email;
        item.FinanceEmail = profile.FinanceEmail;
        item.SupportEmail = profile.SupportEmail;
        item.Country = profile.Country;
        item.Province = profile.Province;
        item.City = profile.City;
        item.Address = profile.Address;
        item.PostalCode = profile.PostalCode;
        item.SitePhone = profile.SitePhone;
        item.Notes = profile.Notes;
        item.ReferralSource = profile.ReferralSource;
    }

    private static void ApplyInstallationDetails(VendorInstallation item, VendorInstallationDetails details)
    {
        item.Domain = details.Domain;
        item.Hostname = details.Hostname;
        item.OperatingSystem = details.OperatingSystem;
        item.ProductVersion = details.ProductVersion;
        item.Edition = details.Edition;
        item.Notes = details.Notes;
    }

    private static void ApplyContractDetails(VendorContract item, VendorContractDetails details)
    {
        item.Title = details.Title;
        item.ContractType = details.ContractType;
        item.SignedAtUtc = details.SignedAtUtc;
        item.Amount = details.Amount;
        item.Notes = details.Notes;
    }

    private static void MapReadOnlyResource<T>(
        IEndpointRouteBuilder endpoints, string route, string resourceType, string permission,
        Func<VendorDbContext, Guid?, IQueryable<T>> query,
        Func<VendorDbContext, Guid, CancellationToken, Task<T?>> get)
    {
        var group = endpoints.MapGroup(route).RequireAuthorization(VendorPermissionCatalog.PolicyFor(permission));
        group.MapGet("/", async (int? page, int? pageSize, Guid? customerId, VendorDbContext db, CancellationToken ct) =>
        {
            var pagination = VendorPageRequest.Normalize(page, pageSize);
            var orderedQuery = query(db, customerId);
            var totalCount = await orderedQuery.CountAsync(ct);
            var items = await orderedQuery.Skip(pagination.Skip).Take(pagination.PageSize).ToListAsync(ct);
            return Results.Ok(new VendorPageResponse<T>(items, pagination.Page, pagination.PageSize, totalCount));
        });
        group.MapGet("/{id:guid}", async (
            Guid id, HttpContext context, IAuthorizationService authorization, VendorDbContext db, CancellationToken ct) =>
        {
            var access = await authorization.AuthorizeAsync(context.User,
                new VendorResourceDescriptor(resourceType, id),
                VendorResourceCatalog.PolicyFor(resourceType, permission));
            if (!access.Succeeded) return Results.Forbid();
            var item = await get(db, id, ct);
            return item is null ? Results.NotFound() : Results.Ok(item);
        });
    }
}

// D-127: profile fields default to null for JSON binding compatibility; CustomerType is still required by server validation for new customers.
public sealed record CreateCustomerRequest(string? CustomerNumber, string? LegalName, string? DisplayName,
    string? CustomerType = null, string? NationalId = null, string? RegistrationNumber = null, string? EconomicCode = null,
    string? NationalCode = null, string? ContactName = null, string? ContactTitle = null, string? Phone = null,
    string? Mobile = null, string? Email = null, string? FinanceEmail = null, string? SupportEmail = null,
    string? Country = null, string? Province = null, string? City = null, string? Address = null,
    string? PostalCode = null, string? SitePhone = null, string? Notes = null, string? ReferralSource = null)
{
    public VendorCustomerProfileInput ToProfileInput() => new(CustomerType, NationalId, RegistrationNumber, EconomicCode,
        NationalCode, ContactName, ContactTitle, Phone, Mobile, Email, FinanceEmail, SupportEmail, Country, Province,
        City, Address, PostalCode, SitePhone, Notes, ReferralSource);
}

/// <summary>
/// Full replacement of editable profile fields (PUT). <c>CustomerNumber</c> is immutable (blank or the same
/// value is accepted); a NULL <c>CustomerType</c> keeps the stored type.
/// </summary>
/// <summary>
/// A direct operational status change: the caller already holds the manage permission on the resource,
/// so only the transition and the expected version are needed. No approval request is created.
/// </summary>
public sealed record SetVendorResourceStatusRequest(string? TargetStatus, string? RowVersion);

/// <summary>Fresh state after a direct status change, so the caller can refresh its row without a second read.</summary>
public sealed record VendorResourceStatusResponse(Guid Id, string Status, string RowVersion);

public sealed record UpdateCustomerRequest(string? CustomerNumber, string? LegalName, string? DisplayName, string? RowVersion,
    string? CustomerType = null, string? NationalId = null, string? RegistrationNumber = null, string? EconomicCode = null,
    string? NationalCode = null, string? ContactName = null, string? ContactTitle = null, string? Phone = null,
    string? Mobile = null, string? Email = null, string? FinanceEmail = null, string? SupportEmail = null,
    string? Country = null, string? Province = null, string? City = null, string? Address = null,
    string? PostalCode = null, string? SitePhone = null, string? Notes = null, string? ReferralSource = null)
{
    public VendorCustomerProfileInput ToProfileInput() => new(CustomerType, NationalId, RegistrationNumber, EconomicCode,
        NationalCode, ContactName, ContactTitle, Phone, Mobile, Email, FinanceEmail, SupportEmail, Country, Province,
        City, Address, PostalCode, SitePhone, Notes, ReferralSource);
}

public sealed record ChangeOperationalStatusRequest(string? Status, string? RowVersion);
public sealed record UpdateInstallationRequest(string? InstallationCode, string? Name, string? Environment, string? RowVersion,
    string? DeploymentType = null, string? Domain = null, string? Hostname = null, string? OperatingSystem = null,
    string? ProductVersion = null, string? Edition = null, string? Notes = null);
public sealed record UpdateContractRequest(string? ContractNumber, DateTimeOffset StartsAtUtc, DateTimeOffset? EndsAtUtc, string? CurrencyCode, string? RowVersion,
    string? Title = null, string? ContractType = null, DateTimeOffset? SignedAtUtc = null, [property: JsonConverter(typeof(VendorExactDecimalJsonConverter))] decimal? Amount = null, string? Notes = null);
public sealed record UpdateLicenseRequest(Guid? ContractId, Guid? InstallationId, string? LicenseNumber, string? ProductCode, DateTimeOffset ValidFromUtc, DateTimeOffset? ValidUntilUtc, string? RowVersion, string? LicenseKind = null, int? MaxCompanies = null, IReadOnlyList<string>? Subsystems = null, int? GraceDays = null, IReadOnlyList<VendorCompanyDraftInput>? Companies = null, string? LimitChangeReason = null, int? FormatVersion = null, IReadOnlyList<VendorSubjectDraftInput>? Subjects = null, IReadOnlyList<VendorScopeDraftInput>? Scopes = null, Guid? SetupId = null);
/// <summary>Non-sensitive setup status included in the paged customer list for status/progress display.</summary>
public sealed record CustomerListSetupSummaryResponse(
    string? Status, int? CurrentStep, IReadOnlyList<int> VerifiedSteps, string SoftwareStatus, DateTimeOffset? UpdatedAtUtc);

public sealed record CustomerResponse(Guid Id, string CustomerNumber, string LegalName, string DisplayName, string Status, VendorTenantView TenantView, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, string RowVersion,
    string? CustomerType = null, string? NationalId = null, string? RegistrationNumber = null, string? EconomicCode = null,
    string? NationalCode = null, string? ContactName = null, string? ContactTitle = null, string? Phone = null,
    string? Mobile = null, string? Email = null, string? FinanceEmail = null, string? SupportEmail = null,
    string? Country = null, string? Province = null, string? City = null, string? Address = null,
    string? PostalCode = null, string? SitePhone = null, string? Notes = null, string? ReferralSource = null,
    CustomerListSetupSummaryResponse? SetupSummary = null,
    string LockInstallationStatus = "Unconfirmed", bool? LockInstallationEvidencePresent = null)
{
    /// <summary>
    /// D-173: the two UI values of «وضعیت نصب قفل». Only the persisted confirmation on the customer
    /// row decides; issuance, delivery and pending registration reviews never imply it.
    /// </summary>
    public const string LockInstallationConfirmedValue = "Confirmed";
    public const string LockInstallationUnconfirmedValue = "Unconfirmed";

    public static CustomerResponse From(VendorCustomer item, bool includeProfileDetails = false,
        bool? lockInstallationEvidencePresent = null)
    {
        var lockInstallationStatus = item.LockInstallationConfirmedAtUtc is not null
            ? LockInstallationConfirmedValue
            : LockInstallationUnconfirmedValue;
        return new(item.Id, item.CustomerNumber, item.LegalName,
            item.DisplayName, item.Status, VendorTenantView.From(item.CustomerNumber, item.Status), item.CreatedAtUtc,
            item.UpdatedAtUtc, Convert.ToBase64String(item.RowVersion), item.CustomerType,
            includeProfileDetails ? item.NationalId : null,
            includeProfileDetails ? item.RegistrationNumber : null,
            includeProfileDetails ? item.EconomicCode : null,
            includeProfileDetails ? item.NationalCode : null,
            includeProfileDetails ? item.ContactName : null,
            includeProfileDetails ? item.ContactTitle : null,
            includeProfileDetails ? item.Phone : null,
            includeProfileDetails ? item.Mobile : null,
            includeProfileDetails ? item.Email : null,
            includeProfileDetails ? item.FinanceEmail : null,
            includeProfileDetails ? item.SupportEmail : null,
            includeProfileDetails ? item.Country : null,
            includeProfileDetails ? item.Province : null,
            includeProfileDetails ? item.City : null,
            includeProfileDetails ? item.Address : null,
            includeProfileDetails ? item.PostalCode : null,
            includeProfileDetails ? item.SitePhone : null,
            includeProfileDetails ? item.Notes : null,
            includeProfileDetails ? item.ReferralSource : null,
            SetupSummary: null,
            LockInstallationStatus: lockInstallationStatus,
            LockInstallationEvidencePresent: lockInstallationEvidencePresent);
    }
}

public sealed record VendorSubjectResponse(Guid Id, Guid CustomerId, string SubjectReference, string SubjectKind, string? Descriptor, string Status, DateTimeOffset CreatedAtUtc, string RowVersion)
{
    public static VendorSubjectResponse From(VendorLicenseSubject item) => new(
        item.Id, item.CustomerId, item.SubjectReference, item.SubjectKind, item.Descriptor,
        item.Status, item.CreatedAtUtc, Convert.ToBase64String(item.RowVersion));
}

public sealed record CreateVendorLicenseSubjectRequest(Guid CustomerId, string? SubjectKind, string? Descriptor);

public sealed record InstallationResponse(Guid Id, Guid CustomerId, string InstallationCode, string Name, string Environment, string Status, DateTimeOffset CreatedAtUtc, DateTimeOffset? LastSeenAtUtc, string RowVersion,
    string? DeploymentType = null, string? Domain = null, string? Hostname = null, string? OperatingSystem = null,
    string? ProductVersion = null, string? Edition = null, string? Notes = null)
{
    public static InstallationResponse From(VendorInstallation item) => new(item.Id, item.CustomerId,
        item.InstallationCode, item.Name, item.Environment, item.Status, item.CreatedAtUtc, item.LastSeenAtUtc,
        Convert.ToBase64String(item.RowVersion), item.DeploymentType, item.Domain, item.Hostname,
        item.OperatingSystem, item.ProductVersion, item.Edition, item.Notes);
}

public sealed record ContractResponse(Guid Id, Guid CustomerId, string ContractNumber, string Status, DateTimeOffset StartsAtUtc, DateTimeOffset? EndsAtUtc, string CurrencyCode, DateTimeOffset CreatedAtUtc, string RowVersion,
    string? Title = null, string? ContractType = null, DateTimeOffset? SignedAtUtc = null, [property: JsonConverter(typeof(VendorExactDecimalJsonConverter))] decimal? Amount = null, string? Notes = null)
{
    public static ContractResponse From(VendorContract item) => new(item.Id, item.CustomerId, item.ContractNumber,
        item.Status, item.StartsAtUtc, item.EndsAtUtc, item.CurrencyCode, item.CreatedAtUtc,
        Convert.ToBase64String(item.RowVersion), item.Title, item.ContractType, item.SignedAtUtc, item.Amount, item.Notes);
}
public sealed record LicenseResponse(Guid Id, Guid CustomerId, Guid? ContractId, Guid? InstallationId, string LicenseNumber, string ProductCode, string Status, string LicenseKind, int? MaxCompanies, IReadOnlyList<string> Subsystems, int GraceDays, int LastIssuedSequence, DateTimeOffset ValidFromUtc, DateTimeOffset? ValidUntilUtc, DateTimeOffset CreatedAtUtc, string RowVersion, IReadOnlyList<VendorCompanyDraftEntry>? Companies = null, string? PlanCode = null, int FormatVersion = 1, IReadOnlyList<VendorSubjectDraftEntry>? Subjects = null, string? DeploymentModel = null, IReadOnlyList<VendorScopeDraftEntry>? Scopes = null);

public sealed record CreateInstallationRequest(Guid CustomerId, string? InstallationCode, string? Name, string? Environment,
    string? DeploymentType = null, string? Domain = null, string? Hostname = null, string? OperatingSystem = null,
    string? ProductVersion = null, string? Edition = null, string? Notes = null);
public sealed record CreateContractRequest(Guid CustomerId, string? ContractNumber, DateTimeOffset StartsAtUtc, DateTimeOffset? EndsAtUtc, string? CurrencyCode,
    string? Title = null, string? ContractType = null, DateTimeOffset? SignedAtUtc = null, [property: JsonConverter(typeof(VendorExactDecimalJsonConverter))] decimal? Amount = null, string? Notes = null);
public sealed record CreateLicenseRequest(Guid CustomerId, Guid? ContractId, Guid? InstallationId, string? LicenseNumber, string? ProductCode, DateTimeOffset ValidFromUtc, DateTimeOffset? ValidUntilUtc, string? LicenseKind = null, int? MaxCompanies = null, IReadOnlyList<string>? Subsystems = null, int? GraceDays = null, IReadOnlyList<VendorCompanyDraftInput>? Companies = null, string? IdempotencyKey = null, string? PlanCode = null, int? FormatVersion = null, IReadOnlyList<VendorSubjectDraftInput>? Subjects = null, IReadOnlyList<VendorScopeDraftInput>? Scopes = null);


/// <summary>Normalizes list paging to bounded, deterministic values.</summary>
public readonly record struct VendorPageRequest(int Page, int PageSize)
{
    public const int DefaultPageSize = 25;
    public const int MaximumPageSize = 100;

    public int Skip => checked((Page - 1) * PageSize);

    public static VendorPageRequest Normalize(int? page, int? pageSize)
    {
        var normalizedPage = page.GetValueOrDefault(1);
        var normalizedSize = pageSize.GetValueOrDefault(DefaultPageSize);
        if (normalizedPage < 1) normalizedPage = 1;
        if (normalizedSize < 1) normalizedSize = DefaultPageSize;
        if (normalizedSize > MaximumPageSize) normalizedSize = MaximumPageSize;

        // EF Core Skip accepts Int32. Cap page so the offset stays representable;
        // clamping Skip alone makes different large page numbers return the same rows.
        var maximumPage = (int)Math.Min((long)int.MaxValue, (long)int.MaxValue / normalizedSize + 1);
        if (normalizedPage > maximumPage) normalizedPage = maximumPage;
        return new VendorPageRequest(normalizedPage, normalizedSize);
    }
}

public sealed record VendorPageResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => TotalCount == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
    public bool HasPreviousPage => Page > 1;
    public bool HasNextPage => Page < TotalPages;
}

public sealed record DeleteCustomerRequest(string? RowVersion);

/// <summary>D-173: the operator's explicit installation confirmation; the customer rowversion serializes it with archival.</summary>
public sealed record ConfirmLockInstallationRequest(string? RowVersion);
