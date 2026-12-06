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
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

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
            var query = db.Customers.AsNoTracking().OrderBy(item => item.CustomerNumber).ThenBy(item => item.Id);
            var totalCount = await query.CountAsync(ct);
            var customersPage = await query.Skip(pagination.Skip).Take(pagination.PageSize).ToListAsync(ct);
            var items = customersPage.Select(item => CustomerResponse.From(item, includeProfileDetails)).ToArray();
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
            return Results.Ok(CustomerResponse.From(item, profileAccess.Succeeded));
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
                return query.OrderBy(item => item.LicenseNumber).ThenBy(item => item.Id)
                    .Select(item => new LicenseResponse(item.Id, item.CustomerId, item.ContractId, item.InstallationId, item.LicenseNumber, item.ProductCode, item.Status, item.LicenseKind, item.MaxCompanies,
                    VendorLicenseCompanyDraft.EffectiveSubsystems(item.CompanyEntitlementsDraftJson, item.SubsystemsJson), item.GraceDays, item.LastIssuedSequence,
                    item.ValidFromUtc, item.ValidUntilUtc, item.CreatedAtUtc, Convert.ToBase64String(item.RowVersion), VendorLicenseCompanyDraft.ToResponse(item.CompanyEntitlementsDraftJson), item.MaxUsers, item.InternalNotes));
            },
            async (db, id, ct) => await db.Licenses.AsNoTracking().Where(item => item.Id == id)
                .Select(item => new LicenseResponse(item.Id, item.CustomerId, item.ContractId, item.InstallationId, item.LicenseNumber, item.ProductCode, item.Status, item.LicenseKind, item.MaxCompanies,
                    VendorLicenseCompanyDraft.EffectiveSubsystems(item.CompanyEntitlementsDraftJson, item.SubsystemsJson), item.GraceDays, item.LastIssuedSequence,
                    item.ValidFromUtc, item.ValidUntilUtc, item.CreatedAtUtc, Convert.ToBase64String(item.RowVersion), VendorLicenseCompanyDraft.ToResponse(item.CompanyEntitlementsDraftJson), item.MaxUsers, item.InternalNotes)).SingleOrDefaultAsync(ct));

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
            if (VendorBusinessNumbering.IsReservedExplicitNumber(VendorBusinessNumbering.InstallationPrefix, requestedCode))
                return Results.BadRequest(new { error = "invalid_installation", field = "installationCode", reason = ReservedNumberReason });
            if (!await db.Customers.AnyAsync(item => item.Id == request.CustomerId, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            if (requestedCode is not null && await db.Installations.AnyAsync(item => item.InstallationCode == requestedCode, ct))
                return Results.Conflict(new { error = "installation_code_exists" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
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
                    item.InstallationCode = generated;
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

        // Read-only product catalog + plan policy for the license form. The UI never invents a product
        // code: it picks from this server-owned list, and the backend re-validates every submission.
        endpoints.MapGet("/api/vendor/licenses/product-catalog", () => Results.Ok(new
        {
            products = VendorProductCatalog.All.Select(item => new
            {
                item.Code,
                item.Title,
                item.IncludedSubsystems,
                item.DefaultMaxCompanies,
                item.MaxCompaniesCeiling,
                item.DefaultMaxUsers,
                item.MaxUsersCeiling,
                item.IsDefault,
                item.CompanyModuleCode,
            })
        })).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesRead));

        licenses.MapPost("/", async (
            CreateLicenseRequest request, HttpContext context, IAntiforgery antiforgery,
            VendorDbContext db, UserManager<VendorAdminUser> users, IVendorAuditWriter audit,
            TimeProvider timeProvider, CancellationToken ct) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });
            // D-127: LicenseNumber is optional (server-generated LIC-0001 when blank); MaxCompanies (>= 1)
            // is required for new licenses even though the column stays nullable for legacy rows.
            var requestedNumber = VendorCustomerProfileRules.Clean(request.LicenseNumber);
            var product = request.ProductCode?.Trim();
            if (request.CustomerId == Guid.Empty || requestedNumber is { Length: > 64 } ||
                string.IsNullOrWhiteSpace(product) || product.Length > 64 ||
                request.MaxCompanies is null or < 1)
                return Results.BadRequest(new { error = "invalid_license" });
            // The product code must reference a real catalog product (never a client-invented code), and
            // the requested plan limits stay inside that product's policy ceilings (D-127 phase 2).
            var catalogProduct = VendorProductCatalog.Find(product);
            if (catalogProduct is null)
                return Results.BadRequest(new { error = "product_code_unknown" });
            var planLimitError = ValidatePlanLimits(catalogProduct, request.MaxCompanies, request.MaxUsers);
            if (planLimitError is not null) return planLimitError;
            if (VendorBusinessNumbering.IsReservedExplicitNumber(VendorBusinessNumbering.LicensePrefix, requestedNumber))
                return Results.BadRequest(new { error = "invalid_license", field = "licenseNumber", reason = ReservedNumberReason });
            var entitlementError = ResolveLicenseEntitlements(request.LicenseKind, request.MaxCompanies,
                request.Subsystems, request.GraceDays, request.ValidFromUtc, request.ValidUntilUtc,
                request.Companies, existingDraftJson: null, out var entitlements, out var draftJson);
            if (entitlementError is not null) return entitlementError;
            if (!await db.Customers.AnyAsync(item => item.Id == request.CustomerId, ct))
                return Results.BadRequest(new { error = "customer_not_found" });
            if (request.ContractId.HasValue && !await db.Contracts.AnyAsync(item =>
                    item.Id == request.ContractId.Value && item.CustomerId == request.CustomerId, ct))
                return Results.BadRequest(new { error = "contract_customer_mismatch" });
            if (request.InstallationId.HasValue && !await db.Installations.AnyAsync(item =>
                    item.Id == request.InstallationId.Value && item.CustomerId == request.CustomerId, ct))
                return Results.BadRequest(new { error = "installation_customer_mismatch" });
            if (requestedNumber is not null && await db.Licenses.AnyAsync(item => item.LicenseNumber == requestedNumber, ct))
                return Results.Conflict(new { error = "license_number_exists" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var now = timeProvider.GetUtcNow().ToUniversalTime();
            var item = new VendorLicense { Id = Guid.NewGuid(), CustomerId = request.CustomerId,
                ContractId = request.ContractId, InstallationId = request.InstallationId,
                LicenseNumber = requestedNumber ?? string.Empty, ProductCode = product, Status = "Draft",
                LicenseKind = entitlements!.LicenseKind, MaxCompanies = entitlements.MaxCompanies,
                MaxUsers = request.MaxUsers,
                InternalNotes = VendorCustomerProfileRules.Clean(request.InternalNotes),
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
                    return Results.Conflict(new { error = "license_number_exists" });
                }
            }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.license.created",
                nameof(VendorLicense), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/vendor/licenses/{item.Id:D}",
                new LicenseResponse(item.Id, item.CustomerId, item.ContractId, item.InstallationId, item.LicenseNumber, item.ProductCode, item.Status, item.LicenseKind, item.MaxCompanies,
                    VendorLicenseCompanyDraft.EffectiveSubsystems(item.CompanyEntitlementsDraftJson, item.SubsystemsJson), item.GraceDays, item.LastIssuedSequence,
                    item.ValidFromUtc, item.ValidUntilUtc, item.CreatedAtUtc, Convert.ToBase64String(item.RowVersion), VendorLicenseCompanyDraft.ToResponse(item.CompanyEntitlementsDraftJson), item.MaxUsers, item.InternalNotes));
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

        // Legacy direct status changes are intentionally blocked. Use the Maker-Checker approval API.
        customerMutations.MapPost("/{id:guid}/status", () =>
            Results.Conflict(new { error = "approval_required" }));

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

        // Legacy direct status changes are intentionally blocked. Use the Maker-Checker approval API.
        installationMutations.MapPost("/{id:guid}/status", () =>
            Results.Conflict(new { error = "approval_required" }));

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

        var licenseMutations = endpoints.MapGroup("/api/vendor/licenses")
            .RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesManage));
        licenseMutations.MapPut("/{id:guid}", async (
            Guid id, UpdateLicenseRequest request, HttpContext context, IAntiforgery antiforgery,
            IAuthorizationService authorization, VendorDbContext db, UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit, CancellationToken ct) =>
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
            // A changed product code must reference a real catalog product; the stored legacy value of an
            // unchanged draft keeps working (no silent rewrite of existing rows).
            var productChanged = !string.Equals(product, item.ProductCode, StringComparison.Ordinal);
            var catalogProduct = VendorProductCatalog.Find(product);
            if (productChanged && catalogProduct is null)
                return Results.BadRequest(new { error = "product_code_unknown" });

            // Plan-limit changes (company capacity / user limit) are a separate protected operation:
            // a dedicated permission, a mandatory change reason and the product's plan ceilings are all
            // enforced here — the UI is presentation only (D-127 phase 2).
            var maxCompaniesChanged = request.MaxCompanies.HasValue && request.MaxCompanies != item.MaxCompanies;
            var maxUsersChanged = request.MaxUsers.HasValue && request.MaxUsers != item.MaxUsers;
            if (maxCompaniesChanged || maxUsersChanged)
            {
                var limitsProduct = VendorProductCatalog.Find(product);
                if (limitsProduct is null)
                    return Results.BadRequest(new { error = "product_code_unknown" });
                var limitChangeError = ValidatePlanLimits(limitsProduct,
                    maxCompaniesChanged ? request.MaxCompanies : item.MaxCompanies,
                    maxUsersChanged ? request.MaxUsers : item.MaxUsers);
                if (limitChangeError is not null) return limitChangeError;
                var limitsAccess = await authorization.AuthorizeAsync(context.User,
                    new VendorResourceDescriptor("license", id),
                    VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesLimitsManage));
                if (!limitsAccess.Succeeded) return Results.Forbid();
                var reason = VendorCustomerProfileRules.Clean(request.LimitsChangeReason);
                if (reason is null)
                    return Results.BadRequest(new { error = "limits_change_reason_required" });
                if (reason.Length > 200)
                    return Results.BadRequest(new { error = "limits_change_reason_too_long" });
            }
            // Same reservation as create; an unchanged legacy value is still accepted.
            if (!string.Equals(number, item.LicenseNumber, StringComparison.Ordinal) &&
                VendorBusinessNumbering.IsReservedExplicitNumber(VendorBusinessNumbering.LicensePrefix, number))
                return Results.BadRequest(new { error = "invalid_license", field = "licenseNumber", reason = ReservedNumberReason });
            var entitlementError = ResolveLicenseEntitlements(request.LicenseKind, request.MaxCompanies,
                request.Subsystems, request.GraceDays, request.ValidFromUtc, request.ValidUntilUtc,
                request.Companies, item.CompanyEntitlementsDraftJson, out var entitlements, out var draftJson);
            if (entitlementError is not null) return entitlementError;
            if (await db.Licenses.AnyAsync(value => value.Id != id && value.LicenseNumber == number, ct))
                return Results.Conflict(new { error = "license_number_exists" });
            if (request.ContractId.HasValue && !await db.Contracts.AnyAsync(value =>
                    value.Id == request.ContractId.Value && value.CustomerId == item.CustomerId, ct))
                return Results.BadRequest(new { error = "contract_customer_mismatch" });
            if (request.InstallationId.HasValue && !await db.Installations.AnyAsync(value =>
                    value.Id == request.InstallationId.Value && value.CustomerId == item.CustomerId, ct))
                return Results.BadRequest(new { error = "installation_customer_mismatch" });
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            db.Entry(item).Property(value => value.RowVersion).OriginalValue = expectedVersion;
            item.ContractId = request.ContractId;
            item.InstallationId = request.InstallationId;
            item.LicenseNumber = number;
            item.ProductCode = product;
            item.LicenseKind = entitlements!.LicenseKind;
            item.MaxCompanies = request.MaxCompanies.HasValue ? request.MaxCompanies : item.MaxCompanies;
            // Same protection as the company capacity: an omitted limit keeps the stored value, so a
            // limit can never be silently wiped without the dedicated permission and a reason.
            item.MaxUsers = request.MaxUsers.HasValue ? request.MaxUsers : item.MaxUsers;
            item.InternalNotes = VendorCustomerProfileRules.Clean(request.InternalNotes);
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
            var traceId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
            if (maxCompaniesChanged)
            {
                await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.license.max-companies-updated",
                    nameof(VendorLicense), item.Id.ToString("D"), traceId), ct);
            }
            if (maxUsersChanged)
            {
                await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.license.max-users-updated",
                    nameof(VendorLicense), item.Id.ToString("D"), traceId), ct);
            }
            await audit.AppendAsync(new VendorAuditWriteRequest(actor.Id, "vendor.license.metadata-updated",
                nameof(VendorLicense), item.Id.ToString("D"),
                System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N")), ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new LicenseResponse(item.Id, item.CustomerId, item.ContractId, item.InstallationId,
                item.LicenseNumber, item.ProductCode, item.Status, item.LicenseKind, item.MaxCompanies,
                VendorLicenseCompanyDraft.EffectiveSubsystems(item.CompanyEntitlementsDraftJson, item.SubsystemsJson), item.GraceDays, item.LastIssuedSequence,
                item.ValidFromUtc, item.ValidUntilUtc, item.CreatedAtUtc, Convert.ToBase64String(item.RowVersion), VendorLicenseCompanyDraft.ToResponse(item.CompanyEntitlementsDraftJson)));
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
            var validator = new LicenseEnvelopeValidator(
                new StaticTrustedKeyResolver([
                    new TrustedPublicKey(envelope.Kid, envelope.Algorithm, publicKey.ToArray())
                ]),
                new EcdsaP256Sha256Verifier(),
                new LicenseEvaluator(timeProvider));
            var validation = validator.Validate(envelope, license.InstallationId.Value.ToString("D"));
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
    /// Chooses the v1 (installation subsystems, <c>Companies == null</c>) or v2 (company-scoped) metadata path.
    /// A license that already has a company draft can never silently fall back to v1.
    /// </summary>
    private static IResult? ResolveLicenseEntitlements(
        string? licenseKind, int? maxCompanies, IReadOnlyList<string>? subsystems, int? graceDays,
        DateTimeOffset validFromUtc, DateTimeOffset? validUntilUtc,
        IReadOnlyList<VendorCompanyDraftInput>? companies, string? existingDraftJson,
        out NormalizedVendorLicenseEntitlements? entitlements, out string? draftJson)
    {
        entitlements = null;
        draftJson = null;
        if (companies is null)
        {
            if (existingDraftJson is not null)
                return Results.BadRequest(new { error = "company_entitlements_required" });
            return VendorLicenseEntitlementRules.TryNormalize(licenseKind, maxCompanies, subsystems,
                graceDays, validFromUtc, validUntilUtc, out entitlements)
                ? null
                : Results.BadRequest(new { error = "invalid_license" });
        }

        if (subsystems is { Count: > 0 })
            return Results.BadRequest(new { error = "subsystems_not_allowed_for_company_license" });
        if (!VendorLicenseEntitlementRules.TryNormalizeCompanyScoped(licenseKind, maxCompanies, graceDays,
                validFromUtc, validUntilUtc, out entitlements))
            return Results.BadRequest(new { error = "invalid_license" });
        if (!VendorLicenseCompanyDraft.TryNormalize(companies, existingDraftJson, entitlements!.MaxCompanies,
                out draftJson, out var draftError))
            return Results.BadRequest(new { error = VendorLicenseCompanyDraft.ToApiErrorCode(draftError!) });
        return null;
    }

    /// <summary>Plan-policy ceilings for a license's company capacity and user limit; zero/negative never pass.</summary>
    private static IResult? ValidatePlanLimits(VendorProductCatalogEntry product, int? maxCompanies, int? maxUsers)
    {
        if (maxCompanies is { } companiesValue && (companiesValue < 1 || companiesValue > product.MaxCompaniesCeiling))
            return Results.BadRequest(new { error = "plan_limit_exceeded", field = "maxCompanies", ceiling = product.MaxCompaniesCeiling });
        if (maxUsers is { } usersValue && (usersValue < 1 || usersValue > product.MaxUsersCeiling))
            return Results.BadRequest(new { error = "plan_limit_exceeded", field = "maxUsers", ceiling = product.MaxUsersCeiling });
        return null;
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.GetBaseException() is SqlException { Number: 2601 or 2627 };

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
public sealed record UpdateLicenseRequest(Guid? ContractId, Guid? InstallationId, string? LicenseNumber, string? ProductCode, DateTimeOffset ValidFromUtc, DateTimeOffset? ValidUntilUtc, string? RowVersion, string? LicenseKind = null, int? MaxCompanies = null, IReadOnlyList<string>? Subsystems = null, int? GraceDays = null, IReadOnlyList<VendorCompanyDraftInput>? Companies = null, int? MaxUsers = null, string? InternalNotes = null, string? LimitsChangeReason = null);
public sealed record CustomerResponse(Guid Id, string CustomerNumber, string LegalName, string DisplayName, string Status, VendorTenantView TenantView, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, string RowVersion,
    string? CustomerType = null, string? NationalId = null, string? RegistrationNumber = null, string? EconomicCode = null,
    string? NationalCode = null, string? ContactName = null, string? ContactTitle = null, string? Phone = null,
    string? Mobile = null, string? Email = null, string? FinanceEmail = null, string? SupportEmail = null,
    string? Country = null, string? Province = null, string? City = null, string? Address = null,
    string? PostalCode = null, string? SitePhone = null, string? Notes = null, string? ReferralSource = null)
{
    public static CustomerResponse From(VendorCustomer item, bool includeProfileDetails = false) => new(item.Id, item.CustomerNumber, item.LegalName,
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
        includeProfileDetails ? item.ReferralSource : null);
}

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
public sealed record LicenseResponse(Guid Id, Guid CustomerId, Guid? ContractId, Guid? InstallationId, string LicenseNumber, string ProductCode, string Status, string LicenseKind, int? MaxCompanies, IReadOnlyList<string> Subsystems, int GraceDays, int LastIssuedSequence, DateTimeOffset ValidFromUtc, DateTimeOffset? ValidUntilUtc, DateTimeOffset CreatedAtUtc, string RowVersion, IReadOnlyList<VendorCompanyDraftEntry>? Companies = null, int? MaxUsers = null, string? InternalNotes = null);

public sealed record CreateInstallationRequest(Guid CustomerId, string? InstallationCode, string? Name, string? Environment,
    string? DeploymentType = null, string? Domain = null, string? Hostname = null, string? OperatingSystem = null,
    string? ProductVersion = null, string? Edition = null, string? Notes = null);
public sealed record CreateContractRequest(Guid CustomerId, string? ContractNumber, DateTimeOffset StartsAtUtc, DateTimeOffset? EndsAtUtc, string? CurrencyCode,
    string? Title = null, string? ContractType = null, DateTimeOffset? SignedAtUtc = null, [property: JsonConverter(typeof(VendorExactDecimalJsonConverter))] decimal? Amount = null, string? Notes = null);
public sealed record CreateLicenseRequest(Guid CustomerId, Guid? ContractId, Guid? InstallationId, string? LicenseNumber, string? ProductCode, DateTimeOffset ValidFromUtc, DateTimeOffset? ValidUntilUtc, string? LicenseKind = null, int? MaxCompanies = null, IReadOnlyList<string>? Subsystems = null, int? GraceDays = null, IReadOnlyList<VendorCompanyDraftInput>? Companies = null, int? MaxUsers = null, string? InternalNotes = null);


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
