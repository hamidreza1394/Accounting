using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Host.Signing.Development;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Truthful, secret-free system operational readiness diagnostics for the Vendor control plane
/// (covering Signing #236 / D-107, Offline Revocation #214 / D-055, Audit Checkpoint Sink #107,
/// Provisioning v5 CompanyReference Gate #392, SMTP Delivery, and Schema Governance D-129).
/// Never reports hardware/ceremony prerequisites as Ready until actually provisioned on the host.
/// </summary>
public static class VendorSystemReadinessEndpoints
{
    public static IEndpointRouteBuilder MapVendorSystemReadinessEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/admin/system-readiness", async (
            HttpContext context,
            IHostEnvironment environment,
            ILicenseSigningProvider licenseSigner,
            IProvisioningSigningProvider provisioningSigner,
            IOfflineRevocationSigningProvider revocationSigner,
            IOperationalCommandSigningProvider operationalCommandSigner,
            OperationalCommandSigningTrustStore operationalCommandTrustStore,
            VendorProvisioningCompanyReferenceGate companyReferenceGate,
            VendorAuditCheckpointHealthState checkpointHealth,
            IVendorEmailSender emailSender,
            HealthCheckService healthCheckService,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var healthReport = await healthCheckService.CheckHealthAsync(_ => true, cancellationToken);

            var pkcs11Assurance = context.RequestServices.GetService<IOptions<Pkcs11SigningOptions>>()?.Value.AssuranceLevel;
            var licenseSignerMode = ResolveSignerMode(licenseSigner.GetType().Name, pkcs11Assurance);
            var provisioningSignerMode = ResolveSignerMode(provisioningSigner.GetType().Name, pkcs11Assurance);
            var revocationSignerMode = ResolveSignerMode(revocationSigner.GetType().Name, pkcs11Assurance);
            var operationalCommandSignerMode = ResolveSignerMode(operationalCommandSigner.GetType().Name, pkcs11Assurance);
            var operationalCommandTrustedKeys = operationalCommandTrustStore.ActiveTrustedKeyCount;

            var signingHealthy = healthReport.Entries.TryGetValue("vendor-signing-provider", out var signingEntry) &&
                                 signingEntry.Status == HealthStatus.Healthy;

            // Revocation readiness is verified INDEPENDENTLY of the core signing health: the core
            // probe only covers the license/provisioning/operational certificates, so a configured
            // revocation key with a missing, unusable or trust-unregistered certificate would
            // otherwise be reported as ready while bundle export and revocation issuance fail closed.
            // The CNG module may be unregistered (PKCS#11 deployments): then its specific probe is
            // simply unavailable and the core signer mode decides.
            var cngModule = context.RequestServices.GetService<IWindowsCngSigningModule>();
            var revocationKeyConfigured = context.RequestServices.GetService<IOptions<WindowsCngSigningOptions>>()?.Value.OfflineRevocationKey;
            var revocationKeyUsable = revocationKeyConfigured is not null && cngModule is not null &&
                await cngModule.IsKeyAvailableAsync(revocationKeyConfigured, cancellationToken);
            // Resolved by service lookup (not an inferred parameter) so a stripped diagnostic host
            // without the trust store answers truthfully (zero trusted keys) instead of failing.
            var revocationTrustStore = context.RequestServices.GetService<OfflineRevocationSigningTrustStore>();
            // Trust is verified for the CONFIGURED signing KeyId: issuance verifies exactly that key,
            // so any unrelated active trust entry must not make readiness report ready (CodeAnt).
            var revocationTrustPresent = revocationKeyConfigured is not null &&
                revocationTrustStore is not null &&
                revocationTrustStore.TryGetTrustedPublicKey(revocationKeyConfigured.KeyId, out _);
            var revocationCngReady = revocationKeyUsable && revocationTrustPresent;

            var checkpointSnapshot = checkpointHealth.Snapshot();
            var checkpointPathConfigured = context.RequestServices.GetService<IProductionVendorAuditCheckpointStore>() is not null;
            var checkpointHealthy = checkpointSnapshot.LastFailureType is null &&
                                    (checkpointSnapshot.LastSuccessUtc.HasValue || !environment.IsProduction());

            var subsystems = new object[]
            {
                new
                {
                    code = "license_signing",
                    title = "امضای دیجیتال مجوز و راه‌اندازی (#236 / D-107)",
                    status = licenseSignerMode == "Pkcs11Hardware" && signingHealthy
                        ? "Ready"
                        : licenseSignerMode is "WindowsCngSoftwareProtected" or "Pkcs11Software" && signingHealthy
                            ? "SoftwareProtectedReady"
                            : "OperationalPending",
                    mode = licenseSignerMode,
                    provisioningMode = provisioningSignerMode,
                    summary = licenseSignerMode switch
                    {
                        "Pkcs11Hardware" when signingHealthy =>
                            "ماژول PKCS#11 فعال و سلامت امضای سخت‌افزاری تأیید شده است.",
                        "WindowsCngSoftwareProtected" when signingHealthy =>
                            "امضای Windows CNG با کلید غیرقابل‌استخراج فعال است (مبتنی بر D-107؛ نیازمند Key Ceremony و Trust Store عملیاتی برای بهره‌برداری نهایی).",
                        "Pkcs11Software" when signingHealthy =>
                            "امضای PKCS#11 با Token نرم‌افزاری فعال و سالم است (فقط Development/Staging؛ برای Production باید HSM یا KMS واقعی استفاده شود).",
                        _ =>
                            "امضاکننده در حالت Fail-Closed غیرفعال است (OperationalPending تا زمان تأمین HSM یا اجرای Key Ceremony و گواهی ماشین هدف)."
                    }
                },
                new
                {
                    code = "offline_revocation_signing",
                    title = "امضای ابطال آفلاین مجوز (#214 / D-055؛ نرم‌افزاری طبق D-168)",
                    status = revocationSignerMode == "Pkcs11Hardware" && signingHealthy
                        ? "Ready"
                        : (revocationSignerMode == "Pkcs11Software" && signingHealthy && environment.IsDevelopment()) ||
                          (revocationSignerMode == "WindowsCngSoftwareProtected" && revocationCngReady)
                            ? "SoftwareProtectedReady"
                            : "OperationalPending",
                    mode = revocationSignerMode,
                    trustedKeyCount = revocationTrustStore?.ActiveTrustedKeyCount ?? 0,
                    summary = revocationSignerMode == "Pkcs11Hardware" && signingHealthy
                        ? "کلید مستقل PKCS#11 برای اسنپ‌شات ابطال آفلاین فعال است."
                        : revocationSignerMode == "Pkcs11Software" && signingHealthy && environment.IsDevelopment()
                            ? "کلید مستقل ابطال آفلاین روی Token نرم‌افزاری Development فعال است (فقط توسعه؛ برای HSM واقعی Provider مربوطه را پیکربندی کنید)."
                            : revocationSignerMode == "WindowsCngSoftwareProtected" && revocationCngReady
                                ? "امضای ابطال آفلاین با کلید مستقل Windows CNG Software KSP فعال است (D-168)؛ خود گواهی ابطال، کلید خصوصی و ثبت Trust بررسی شده‌اند. HSM همچنان گزینهٔ قوی‌تر اختیاری است."
                                : revocationSignerMode == "WindowsCngSoftwareProtected" && revocationKeyConfigured is not null && revocationKeyUsable && !revocationTrustPresent
                                    ? "گواهی ابطال قابل استفاده است اما کلید عمومی آن در OfflineRevocationSigningTrust:Keys ثبت نشده است؛ بدون ثبت Trust صدور ابطال Fail-Closed می‌ماند."
                                    : revocationSignerMode == "WindowsCngSoftwareProtected" && revocationKeyConfigured is not null
                                        ? "کلید ابطال پیکربندی شده اما گواهی یا کلید خصوصی آن قابل استفاده نیست (غایب، منقضی یا هم‌کلید با Purpose دیگر)؛ صدور ابطال Fail-Closed می‌ماند."
                                        : "امضای ابطال آفلاین در دسترس نیست (Fail-Closed): کلید اختصاصی OfflineRevocationKey یا Provider PKCS#11 پیکربندی نشده است؛ طبق D-168 گواهی نسخه‌دار را بسازید و OfflineRevocationSigningTrust:Keys را ثبت کنید."
                },
                new
                {
                    code = "operational_command_signing",
                    title = "امضای فرمان‌های عملیاتی مشتریان (D-131 / D-134)",
                    status = operationalCommandSignerMode == "Pkcs11Hardware" && signingHealthy && operationalCommandTrustedKeys > 0
                        ? "Ready"
                        : operationalCommandSignerMode == "WindowsCngSoftwareProtected" && signingHealthy && operationalCommandTrustedKeys > 0
                            ? "SoftwareProtectedReady"
                            : "OperationalPending",
                    mode = operationalCommandSignerMode,
                    trustedKeyCount = operationalCommandTrustedKeys,
                    summary = operationalCommandSignerMode switch
                    {
                        "Pkcs11Hardware" when signingHealthy && operationalCommandTrustedKeys > 0 =>
                            "کلید مستقل PKCS#11 و Trust Store عمومی فرمان‌های عملیاتی فعال است.",
                        "WindowsCngSoftwareProtected" when signingHealthy && operationalCommandTrustedKeys > 0 =>
                            "امضای Windows CNG با کلید مستقل فرمان‌های عملیاتی و Trust Store عمومی فعال است.",
                        _ =>
                            "امضای فرمان‌های عملیاتی در حالت Fail-Closed غیرفعال است (نیازمند کلید مستقل امضا و کلید عمومی در OperationalCommandSigningTrust:Keys)."
                    }
                },
                new
                {
                    code = "audit_checkpoint_sink",
                    title = "زنجیره هش Audit و مقصد مستقل Checkpoint (#107)",
                    status = checkpointPathConfigured && checkpointHealthy
                        ? "Ready"
                        : checkpointHealthy
                            ? "OperationalPending"
                            : "Degraded",
                    mode = checkpointPathConfigured ? "ExternalCheckpointConfigured" : "DatabaseChainOnly",
                    lastVerifiedAtUtc = checkpointSnapshot.LastSuccessUtc,
                    summary = checkpointPathConfigured && checkpointHealthy
                        ? "زنجیره هش Audit و ذخیره دوره‌ای Checkpoint مستقل فعال و سالم است."
                        : checkpointHealthy
                            ? "زنجیره هش داخل دیتابیس سالم است؛ مسیر ذخیره‌گاه مستقل Production Audit Checkpoint باید در سرور مقصد تنظیم شود (OperationalPending)."
                            : $"آخرین بررسی زنجیره/مقصد Checkpoint با خطا مواجه شد ({checkpointSnapshot.LastFailureType})."
                },
                new
                {
                    code = "provisioning_company_reference_gate",
                    title = "دروازه مرجع شرکت در بسته راه‌اندازی نسخه ۵ (#392)",
                    status = companyReferenceGate.IsEnabled ? "Ready" : "GateClosedByPolicy",
                    mode = companyReferenceGate.IsEnabled ? "Enabled" : "CustomerConsumerNotReady",
                    summary = companyReferenceGate.IsEnabled
                        ? "مصرف‌کننده سمت مشتری و دروازه نسخه ۵ فعال است."
                        : "دروازه CompanyReference (نسخه ۵) طبق سیاست امنیتی بسته است (CustomerConsumerReady=false) تا از صدور بسته غیرقابل‌مصرف جلوگیری شود."
                },
                new
                {
                    code = "smtp_notifications",
                    title = "تحویل ایمیل بازیابی و اعلان‌های امنیتی (SMTP)",
                    status = emailSender.IsConfigured ? "Ready" : "OperationalPending",
                    mode = emailSender.IsConfigured ? "Configured" : "Unconfigured",
                    summary = emailSender.IsConfigured
                        ? "کانال تحویل ایمیل امنیتی و بازیابی پیکربندی و آماده ارسال است."
                        : "تنظیمات SMTP هنوز فعال نشده است؛ بازیابی ایمیلی تا زمان پیکربندی سرور ایمیل غیرفعال می‌ماند."
                }
            };

            // Present only while the automatic Development signing infrastructure is active; contains no secret.
            var infrastructure = context.RequestServices.GetService<DevelopmentSigningStatus>()?.Snapshot();
            var subsystemsWithInfrastructure = infrastructure is { Active: true }
                ? subsystems.Append(DescribeSigningInfrastructure(infrastructure, signingHealthy)).ToArray()
                : subsystems;

            return Results.Ok(new
            {
                environmentName = environment.EnvironmentName,
                generatedAtUtc = timeProvider.GetUtcNow().ToUniversalTime(),
                overallHealth = healthReport.Status.ToString(),
                singleOperatorApprovalPolicy = "D-109",
                idleSessionTimeoutMinutes = (int)VendorSessionPolicy.IdleTimeout.TotalMinutes,
                subsystems = subsystemsWithInfrastructure
            });
        }).RequireAuthorization(VendorPermissionCatalog.PolicyFor(VendorPermissionCatalog.AuditRead));

        return endpoints;
    }

    private static object DescribeSigningInfrastructure(DevelopmentSigningSnapshot snapshot, bool signingHealthy) => new
    {
        code = "signing_infrastructure",
        title = "زیرساخت امضای خودکار Development (SoftHSM2 / PKCS#11)",
        status = snapshot.Phase == "Ready" && signingHealthy
            ? "SoftwareProtectedReady"
            : snapshot.Phase is "Installing" or "Starting" or "Recovering" ? "InProgress" : "Degraded",
        mode = "DevelopmentSoftHsm",
        phase = snapshot.Phase,
        toolInstalled = snapshot.ToolInstalled,
        tokenPresent = snapshot.TokenPresent,
        keysPresent = snapshot.KeysPresent,
        pkcs11Connected = snapshot.Pkcs11Connected,
        restartRequired = snapshot.RestartRequired,
        lastHealthCheckUtc = snapshot.LastHealthCheckUtc,
        lastErrorCode = snapshot.LastErrorCode,
        lastError = snapshot.LastErrorMessageFa,
        recoveryAttempts = snapshot.RecoveryAttempts,
        lastRecoveryUtc = snapshot.LastRecoveryUtc,
        publicKeys = snapshot.PublicKeys.Select(key => new
        {
            key.Purpose,
            key.KeyId,
            key.Active,
            key.Sha256Fingerprint,
            key.PublicKeySubjectPublicKeyInfoBase64
        }),
        summary = snapshot.Phase == "Ready" && signingHealthy
            ? snapshot.RestartRequired
                ? "امضا سالم است اما کلیدهای عمومی جدید هنوز در Trust Store منتشر نشده‌اند؛ Vendor را یک‌بار دوباره اجرا کنید."
                : "SoftHSM2، Token و سه کلید امضا آماده‌اند و سلامت اتصال PKCS#11 تأیید شده است (فقط Development)."
            : snapshot.LastErrorMessageFa ?? "زیرساخت امضا در حال راه‌اندازی یا بازیابی است."
    };

    private static string ResolveSignerMode(string implementationTypeName, string? pkcs11Assurance = null)
    {
        if (implementationTypeName.Contains("Pkcs11", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(pkcs11Assurance, "Software", StringComparison.Ordinal)
                ? "Pkcs11Software"
                : "Pkcs11Hardware";
        }

        if (implementationTypeName.Contains("WindowsCng", StringComparison.OrdinalIgnoreCase))
        {
            return "WindowsCngSoftwareProtected";
        }

        return "UnavailableFailClosed";
    }
}
