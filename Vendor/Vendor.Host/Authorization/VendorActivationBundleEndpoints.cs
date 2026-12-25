using System.Text;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Official export of the Customer Activation Bundle. It only composes already approved, signed and committed Vendor
/// artifacts (<see cref="VendorActivationBundleAssembler"/>); it signs nothing and issues nothing, so it opens no gate and
/// creates no parallel issuance path. Authorization reuses <c>vendor.licenses.issue</c> on the license plus read access
/// to its customer and installation; there is no new permission and no second approver (one authorized operator).
/// </summary>
public static class VendorActivationBundleEndpoints
{
    public sealed record ActivationBundleExportRequest(IReadOnlyList<Guid>? ProvisioningRequestIds);

    public static IEndpointRouteBuilder MapVendorActivationBundleEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/vendor/licenses");

        group.MapPost("/{licenseId:guid}/activation-bundle/export", async (
            Guid licenseId,
            ActivationBundleExportRequest? request,
            HttpContext context,
            IAntiforgery antiforgery,
            IAuthorizationService authorization,
            VendorDbContext db,
            UserManager<VendorAdminUser> users,
            IVendorAuditWriter audit,
            VendorActivationBundleAssembler assembler,
            CancellationToken ct) =>
        {
            var actor = await users.GetUserAsync(context.User);
            if (actor is null) return Results.Forbid();

            // A caller without access to the license/customer/installation learns nothing: 404, never 403.
            var license = await db.Licenses.AsNoTracking().SingleOrDefaultAsync(item => item.Id == licenseId, ct);
            if (license is null || license.InstallationId is not Guid installationId) return Results.NotFound();
            var issue = await authorization.AuthorizeAsync(context.User, new VendorResourceDescriptor("license", license.Id),
                VendorResourceCatalog.PolicyFor("license", VendorPermissionCatalog.LicensesIssue));
            var customer = await authorization.AuthorizeAsync(context.User, new VendorResourceDescriptor("customer", license.CustomerId),
                VendorResourceCatalog.PolicyFor("customer", VendorPermissionCatalog.CustomersRead));
            var installation = await authorization.AuthorizeAsync(context.User,
                new VendorResourceDescriptor("installation", installationId, license.CustomerId),
                VendorResourceCatalog.PolicyFor("installation", VendorPermissionCatalog.InstallationsRead));
            if (!issue.Succeeded || !customer.Succeeded || !installation.Succeeded) return Results.NotFound();

            // Anti-forgery is still enforced before any bundle is assembled or audited; it runs after the resource checks so a
            // user-supplied token never decides whether an authorization check is evaluated.
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.BadRequest(new { error = "invalid_antiforgery_token" });

            var correlationId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
            // Without ids the server itself picks the latest valid package of every licensed company.
            var ids = request?.ProvisioningRequestIds ?? await assembler.SelectCompanyPackagesAsync(license.Id, ct);
            var result = request?.ProvisioningRequestIds is null && ids.Count == 0
                ? VendorActivationBundleResult.Failure("activation_bundle_companies_incomplete")
                : await assembler.AssembleAsync(actor.Id, license.Id, ids.ToArray(), correlationId, ct);
            if (!result.Succeeded)
            {
                // Refusals are audited by identifier only; an audit failure here must not turn a refusal into a bundle.
                try
                {
                    await audit.AppendAsync(new VendorAuditWriteRequest(
                        actor.Id, "vendor.activation-bundle.refused", nameof(VendorLicense), license.Id.ToString("D"), correlationId), ct);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    context.RequestServices.GetRequiredService<ILoggerFactory>()
                        .CreateLogger("VendorActivationBundle")
                        .LogError("Could not audit a refused activation bundle export. ExceptionType={ExceptionType}.", exception.GetType().FullName);
                }

                var status = result.ErrorCode switch
                {
                    "activation_bundle_request_invalid" => StatusCodes.Status400BadRequest,
                    "activation_bundle_license_not_found" or "activation_bundle_package_not_found" => StatusCodes.Status404NotFound,
                    "activation_bundle_license_key_untrusted" or "activation_bundle_package_key_untrusted"
                        or "activation_bundle_revocation_key_untrusted" => StatusCodes.Status503ServiceUnavailable,
                    _ => StatusCodes.Status409Conflict
                };
                return Results.Json(new { error = result.ErrorCode }, statusCode: status);
            }

            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.Pragma = "no-cache";
            context.Response.Headers.Expires = "0";
            context.Response.Headers.ContentDisposition = "attachment; filename=\"activation-bundle.json\"";
            return Results.Text(result.BundleJson!, "application/json", Encoding.UTF8);
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesIssue));

        // Pre-check of the quick install: proves that this server can actually produce the activation file, so the operator
        // learns what is missing before the first record is created. It persists nothing and returns no configuration names,
        // key identifiers or error text; those details go to the server log only.
        endpoints.MapGet("/api/vendor/quick-install/readiness", async (
            HttpContext context,
            IServiceProvider services,
            VendorProvisioningCompanyReferenceGate companyReferenceGate,
            IOptions<VendorOfflineRevocationOptions> revocationOptions,
            ILoggerFactory loggers,
            CancellationToken ct) =>
        {
            var logger = loggers.CreateLogger("VendorQuickInstallReadiness");
            var problems = new List<string>();
            var temporary = false;

            async Task CheckAsync<TProvider>(
                VendorSigningPurpose purpose, string label,
                Func<TProvider, ReadOnlyMemory<byte>, CancellationToken, ValueTask<LicenseSigningResult>> sign,
                Func<VendorSigningReadinessProbe.TrustLookup> trust) where TProvider : class
            {
                VendorSigningProbeOutcome outcome;
                try
                {
                    var provider = services.GetRequiredService<TProvider>();
                    outcome = await VendorSigningReadinessProbe.ProbeAsync(
                        provider, (payload, token) => sign(provider, payload, token), trust(), logger, purpose, ct);
                }
                catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
                {
                    logger.LogWarning("Signing service could not be created. Purpose={Purpose} FailureType={FailureType}.",
                        purpose, exception.GetType().Name);
                    outcome = VendorSigningProbeOutcome.KeyUnavailable;
                }

                if (outcome == VendorSigningProbeOutcome.Ready) return;
                temporary |= outcome == VendorSigningProbeOutcome.TemporaryFailure;
                logger.LogWarning("Quick install is not ready. Purpose={Purpose} Outcome={Outcome}.", purpose, outcome);
                problems.Add(outcome switch
                {
                    VendorSigningProbeOutcome.SignatureRejected => $"کلید امضای {label} در فهرست کلیدهای مورد اعتماد ثبت نشده یا با آن هم‌خوان نیست.",
                    VendorSigningProbeOutcome.TemporaryFailure => $"سرویس امضای {label} پاسخ نداد؛ کمی بعد دوباره بررسی کنید.",
                    _ => $"کلید امضای {label} تنظیم نشده یا در دسترس نیست."
                });
            }

            await CheckAsync<ILicenseSigningProvider>(VendorSigningPurpose.License, "لایسنس",
                (provider, payload, token) => provider.SignAsync(payload, token),
                () => services.GetRequiredService<LicenseSigningTrustStore>().TryGetTrustedPublicKey);
            await CheckAsync<IProvisioningSigningProvider>(VendorSigningPurpose.Provisioning, "فایل راه‌اندازی شرکت",
                (provider, payload, token) => provider.SignAsync(payload, token),
                () => services.GetRequiredService<ProvisioningPackageSigningTrustStore>().TryGetTrustedPublicKey);
            await CheckAsync<IOfflineRevocationSigningProvider>(VendorSigningPurpose.OfflineRevocation, "فهرست ابطال",
                (provider, payload, token) => provider.SignAsync(payload, token),
                () => services.GetRequiredService<OfflineRevocationSigningTrustStore>().TryGetTrustedPublicKey);

            if (revocationOptions.Value.SnapshotValidityDays is < 1 or > OfflineRevocationListValidator.MaxValidityDays)
            {
                logger.LogWarning("Quick install is not ready: OfflineRevocation:SnapshotValidityDays must be 1 to 365.");
                problems.Add("مدت اعتبار فهرست ابطال روی سرور تنظیم نشده است.");
            }

            if (!companyReferenceGate.IsEnabled)
            {
                logger.LogWarning("Quick install is not ready: Provisioning:CompanyReferenceIssuance:Enabled is off.");
                problems.Add("صدور بستهٔ راه‌اندازی شرکت روی این سرور فعال نشده است.");
            }

            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { ready = problems.Count == 0, temporary, problems });
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.LicensesIssue));

        return endpoints;
    }
}
