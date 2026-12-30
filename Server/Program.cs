// **************************************************
using Infrastructure.Middlewares;
using Infrastructure.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Infrastructure.DatabaseSetup;
using Server.Api;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Infrastructure.Security;
using Infrastructure.Hosting;
using Faranou.Modules.Trade.Infrastructure.Persistence;
// **************************************************

const string windowsServiceNamePrefix = "--windows-service-name=";
const string startupDiagnosticsPrefix = "--startup-diagnostics-file=";
var windowsServiceNameArgs = args.Where(argument => argument.StartsWith(windowsServiceNamePrefix, StringComparison.OrdinalIgnoreCase)).ToArray();
var startupDiagnosticsArgs = args.Where(argument => argument.StartsWith(startupDiagnosticsPrefix, StringComparison.OrdinalIgnoreCase)).ToArray();
if (windowsServiceNameArgs.Length > 1 || startupDiagnosticsArgs.Length > 1)
    throw new InvalidOperationException("Duplicate Windows service startup option.");
var windowsServiceName = windowsServiceNameArgs.Length == 0 ? "FaranouCustomer" : windowsServiceNameArgs[0][windowsServiceNamePrefix.Length..];
if (windowsServiceName.Length is < 3 or > 64 ||
    !System.Text.RegularExpressions.Regex.IsMatch(windowsServiceName, "^[A-Za-z][A-Za-z0-9_-]{2,63}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
    throw new InvalidOperationException("The Windows service name is invalid.");
var startupDiagnosticsPath = startupDiagnosticsArgs.Length == 0 ? null : startupDiagnosticsArgs[0][startupDiagnosticsPrefix.Length..];
var hostArguments = args.Where(argument =>
    !argument.StartsWith(windowsServiceNamePrefix, StringComparison.OrdinalIgnoreCase) &&
    !argument.StartsWith(startupDiagnosticsPrefix, StringComparison.OrdinalIgnoreCase)).ToArray();
void RecordStartupDiagnostic(string eventName, Exception? exception = null)
{
    if (startupDiagnosticsPath is null) return;
    try
    {
        var safeMessage = exception is null ? string.Empty : System.Text.RegularExpressions.Regex.Replace(
            exception.Message,
            "(?i)(password|pwd|user\\s*id|uid|data\\s*source|server|initial\\s*catalog|connection\\s*string|access[_ -]?token|refresh[_ -]?token|token|secret|private[_ -]?key)\\s*[:=]\\s*[^;\\r\\n]+",
            "$1=[REDACTED]",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var exceptionChain = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            var safeInnerMessage = System.Text.RegularExpressions.Regex.Replace(
                current.Message,
                "(?i)(password|pwd|user\\s*id|uid|data\\s*source|server|initial\\s*catalog|connection\\s*string|token|secret|private\\s*key)\\s*[:=]\\s*[^;\\r\\n]+",
                "$1=[REDACTED]",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            exceptionChain.Add($"{current.GetType().FullName}:0x{current.HResult:X8}:{safeInnerMessage.Replace('\r', ' ').Replace('\n', ' ')}");
        }
        var inner = exceptionChain.Count > 1 ? string.Join(" --> ", exceptionChain.Skip(1)) : string.Empty;
        var line = $"{DateTimeOffset.UtcNow:O} {eventName} type={exception?.GetType().FullName ?? "none"} hresult=0x{exception?.HResult ?? 0:X8} message={safeMessage} inner={inner}{Environment.NewLine}";
        Directory.CreateDirectory(Path.GetDirectoryName(startupDiagnosticsPath)!);
        using var diagnosticsStream = new FileStream(startupDiagnosticsPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough);
        using var diagnosticsWriter = new StreamWriter(diagnosticsStream);
        diagnosticsWriter.Write(line);
        diagnosticsWriter.Flush();
        diagnosticsStream.Flush(flushToDisk: true);
    }
    catch
    {
        // Diagnostics are best-effort and must never change service startup or shutdown behavior.
    }
}

try
{
var startupStage = "process-entry";
AppDomain.CurrentDomain.ProcessExit += (_, _) => RecordStartupDiagnostic($"process-exit stage={startupStage} exit-code={Environment.ExitCode}");
var masterCredentialRequested = args.Any(arg => string.Equals(arg, Infrastructure.DatabaseSetup.MasterCredentialCommand.Argument, StringComparison.OrdinalIgnoreCase));
var serviceContext = Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService();
RecordStartupDiagnostic($"process-entry master-credential-command={masterCredentialRequested} windows-service-context={serviceContext} interactive={Environment.UserInteractive} cwd={Directory.GetCurrentDirectory()} app-base={AppContext.BaseDirectory} argument-count={args.Length}");
// Operator command: produce a new infrastructure (Master) credential and exit. It runs before
// the host is built, so it needs no database and starts no web server.
RecordStartupDiagnostic("master-command-check-complete");
if (masterCredentialRequested)
{
    Environment.ExitCode = Infrastructure.DatabaseSetup.MasterCredentialCommand.RunOnConsole();
    return;
}

// SCM launches services with the Windows system directory as the process working directory, so a service
// must anchor its content/config root to the installed executable directory. Interactive hosts keep
// the framework's own resolution (working directory, --contentRoot, ASPNETCORE_CONTENTROOT and the
// content-root manifest used by WebApplicationFactory); overriding it broke static assets and the
// Razor view compilation for every non-service host.
var builder = serviceContext
    ? WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = hostArguments,
        ContentRootPath = AppContext.BaseDirectory,
    })
    : WebApplication.CreateBuilder(new WebApplicationOptions { Args = hostArguments });
startupStage = "builder-created";
RecordStartupDiagnostic($"builder-created content-root={builder.Environment.ContentRootPath}");

// Explicit offline operator command: creates a non-exportable customer ACK key and emits only its public key.
if (Infrastructure.Provisioning.WindowsCngCustomerAcknowledgementKeyCommand.IsCommand(args))
{
    Environment.ExitCode = Infrastructure.Provisioning.WindowsCngCustomerAcknowledgementKeyCommand.RunOnConsole(
        args, builder.Configuration);
    return;
}

// Explicit, one-time customer license installation identity key ceremony. This command never
// runs during normal startup and never creates a replacement key automatically.
if (Infrastructure.Licensing.WindowsCngLicenseInstallationKeyCommand.IsCommand(args))
{
    Environment.ExitCode = Infrastructure.Licensing.WindowsCngLicenseInstallationKeyCommand.RunOnConsole(
        args, builder.Configuration);
    return;
}

// Run as a native Windows Service when launched by SCM; interactive development remains unchanged.
builder.Host.UseWindowsService(options => options.ServiceName = windowsServiceName);
if (serviceContext)
{
    // Use one resilient provider rather than the framework's implicit EventLog source (the
    // executable name "Server" can already be registered under a different Windows log).
    var serviceDataDirectory = startupDiagnosticsPath is not null
        ? Path.GetDirectoryName(Path.GetFullPath(startupDiagnosticsPath))!
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Faranou", "Customer");
    builder.Logging.ClearProviders();
    builder.Logging.AddProvider(new Faranou.Customer.Logging.CustomerServiceLogProvider(serviceDataDirectory));
}

builder.Services.AddHttpContextAccessor();
builder.Services.AddFaranouAiCore(builder.Configuration);

// Automatic local key-protection selection (TPM 2.0 → Windows DPAPI + CNG → ACL/service
// account): adds the real capability probe, the central selector and the startup diagnostics
// report. It never touches the runtime gate, the license validation or the trust configuration.
Infrastructure.Licensing.KeyProtection.KeyProtectionServiceCollectionExtensions.AddKeyProtection(
    builder.Services, builder.Configuration);

builder.Services.AddRouting(options =>
{
    options.LowercaseUrls = true;
    options.LowercaseQueryStrings = true;
});

builder.Services.AddRazorPages(options =>
{
    // Submissions of the sign-in form are limited per client address, in addition to the
    // per-username lockout of AuthenticationService.
    options.Conventions.AddPageRouteModelConvention("/Account/Login", model =>
    {
        foreach (var selector in model.Selectors)
        {
            selector.EndpointMetadata.Add(
                new Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute(
                    Infrastructure.Security.RateLimitingPolicies.LoginPolicy));
        }
    });
});

builder.Services.AddFaranouRateLimiting(builder.Configuration);
// Forwarding headers are honoured only from the proxies listed in ReverseProxy (none by default).
builder.Services.AddFaranouForwardedHeaders(builder.Configuration);
builder.Services.Configure<Infrastructure.Security.SecurityHeadersSettings>(
    builder.Configuration.GetSection(Infrastructure.Security.SecurityHeadersSettings.SectionName));

builder.Services.Configure<Infrastructure.Settings.ApplicationSettings>
    (builder.Configuration.GetSection(key: Infrastructure.Settings.ApplicationSettings.KeyName))
    .AddSingleton(implementationFactory: serviceType =>
        serviceType.GetRequiredService<Microsoft.Extensions.Options.IOptions<Infrastructure.Settings.ApplicationSettings>>().Value);

// Stateless security helpers are safe as singletons in every hosting mode, including first-run setup.
builder.Services.AddSingleton<Infrastructure.Security.PasswordHashService>();
builder.Services.AddSingleton<InfrastructureMasterBootstrap>();

builder.Services
    .AddAuthentication(defaultScheme: Infrastructure.Security.Utility.AuthenticationScheme)
    .AddCookie(
        authenticationScheme: Infrastructure.Security.Utility.AuthenticationScheme,
        configureOptions: options =>
        {
            options.Cookie.Name = ".Faranou.Authentication";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
            options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
                ? Microsoft.AspNetCore.Http.CookieSecurePolicy.SameAsRequest
                : Microsoft.AspNetCore.Http.CookieSecurePolicy.Always;
            options.SlidingExpiration = true;
            options.ExpireTimeSpan = TimeSpan.FromMinutes(30);

            // Explicit instead of relying on the framework defaults, so the sign-in flow
            // and the challenge of an anonymous request can never disagree.
            options.LoginPath = "/Account/Login";
            options.AccessDeniedPath = "/Account/AccessDenied";

            // Browser pages keep the redirect to the login page; /api requests receive
            // 401/403 so the React client can handle them.
            options.Events.OnRedirectToLogin = Server.Api.ApiCookieAuthenticationEvents.RedirectToLoginAsync;
            options.Events.OnRedirectToAccessDenied = Server.Api.ApiCookieAuthenticationEvents.RedirectToAccessDeniedAsync;

            // Every request re-checks the account (active, unchanged credential); a deactivated
            // account or a changed password ends existing sessions on their next request.
            options.Events.OnValidatePrincipal = Infrastructure.Security.SessionValidator.ValidatePrincipalAsync;
        });

// The React client sends the anti-forgery request token in this header; Razor forms keep
// sending it as a form field. Both are validated by the same antiforgery service.
builder.Services.AddAntiforgery(options => options.HeaderName = Server.Api.ApiEndpoints.AntiforgeryHeaderName);

// Public trust anchors packaged beside the application. Only keys that no configuration source defines yet are
// added, so configured trust keys win (VendorTrustFile).
var packagedTrustKeys = Infrastructure.Licensing.VendorTrustFile.Add(
    builder.Configuration, builder.Configuration, AppContext.BaseDirectory,
    builder.Environment.IsDevelopment() ? Faranou.Licensing.Contracts.VendorTrustLocation.DevelopmentPath : null);

// Standard configuration (User Secrets/environment/appsettings) always wins.
// Only use the protected local settings file when no connection string was configured.
var connectionString = builder.Configuration.GetConnectionString("ConnectionString");
var connectionLoadedFromLocalSettings = false;
DatabaseConnectionSettingsStore? settingsStore = null;
DatabaseSettingsLoadResult? settingsLoad = null;

if (string.IsNullOrWhiteSpace(connectionString))
{
    // Location: Farano:Settings:Directory (env Farano__Settings__Directory) or
    // LocalApplicationData/Farano/Settings. A legacy TarazAva file is only read, never changed.
    var settingsLocation = DatabaseSettingsLocation.Resolve(
        builder.Configuration,
        contentRootPath: builder.Environment.ContentRootPath,
        webRootPath: builder.Environment.WebRootPath);
    settingsStore = new DatabaseConnectionSettingsStore(settingsLocation.Root, settingsLocation.LegacyRoot);

    // Operator command (before the host starts): --settings status | migrate [...]
    if (SettingsCommand.IsSettingsCommand(args))
    {
        Environment.ExitCode = SettingsCommand.RunOnConsole(args, settingsStore, settingsLocation);
        return;
    }

    settingsLoad = settingsStore.Load();
    if (settingsLoad.HasConnectionString)
    {
        connectionString = settingsLoad.ConnectionString;
        connectionLoadedFromLocalSettings = true;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ConnectionString"] = connectionString
        });
    }
}
else if (SettingsCommand.IsSettingsCommand(args))
{
    Console.Error.WriteLine("A connection string is configured explicitly (ConnectionStrings:ConnectionString); the settings file is not used, so --settings has nothing to report.");
    Environment.ExitCode = 2;
    return;
}

// Setup mode: NotConfigured/Corrupt/Undecryptable/LegacyUnreadable (the page asks for a replace
// confirmation when a file exists). Blocked: AccessDenied/UnsupportedVersion (no form). A file that
// exists but cannot be read never shows the plain first-run screen.
var setupRequired = string.IsNullOrWhiteSpace(connectionString);
// The Windows activation broker also runs in first-run Database Setup mode, so it must be
// able to read the persisted installation identity even when no database services are registered.
builder.Services.Configure<Infrastructure.Provisioning.CustomerProvisioningSettings>(
    builder.Configuration.GetSection(Infrastructure.Provisioning.CustomerProvisioningSettings.SectionName));
// An identity adopted from the first activation file fills only what configuration leaves empty.
builder.Services.AddSingleton<Infrastructure.Licensing.InstallationBindingStore>();
builder.Services.AddSingleton<Microsoft.Extensions.Options.IPostConfigureOptions<Infrastructure.Provisioning.CustomerProvisioningSettings>,
    Infrastructure.Licensing.InstallationBindingOptionsSetup>();
builder.Services.AddSingleton<Microsoft.Extensions.Options.IPostConfigureOptions<Infrastructure.Provisioning.WindowsCngCustomerAcknowledgementSigningOptions>,
    Infrastructure.Licensing.InstallationBindingOptionsSetup>();
if (setupRequired)
{
    if (!settingsLoad!.IsBlocked && !settingsStore!.TryEnsureSetupToken())
    {
        settingsLoad = new DatabaseSettingsLoadResult
        {
            Status = DatabaseSettingsStatus.AccessDenied,
            SettingsDirectory = settingsStore.SettingsDirectory,
        };
        settingsStore.OverrideLastLoad(settingsLoad);
    }

    builder.Services.AddSingleton(settingsStore!);
    builder.Services.AddSingleton<DatabaseConnectionSetupService>();
}

if (!setupRequired)
{
    builder.Services.AddDbContext<Data.DatabaseContext>(options =>
        options.UseSqlServer(
            connectionString!,
            sqlServer => sqlServer.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName)));

    // DatabaseSchemaMigrator depends on DatabaseContext; register it only when the same
    // branch has registered and configured that context.
    builder.Services.AddScoped<Data.IDatabaseSchemaMigrator, Data.DatabaseSchemaMigrator>();

    // Trade uses the same physical database, with its own schema and migration history.
    // Register it only after the shared connection is configured; setup mode stays DB-free.
    builder.Services.AddTradePersistence(connectionString!);

    // Replaced by the real item store when item definition is built (D-155).
    builder.Services.AddScoped<Infrastructure.Inventory.IInventoryItemRegistry, Infrastructure.Inventory.NoInventoryItemRegistry>();
    builder.Services.AddScoped<Infrastructure.Inventory.IStorageUsageRegistry, Infrastructure.Inventory.NoStorageUsageRegistry>();

    // The single server-side decision point for company access. It reads the
    // memberships from the database on each request; it never trusts a client company id.
    builder.Services.Configure<Infrastructure.Tenancy.TenantResolutionSettings>(
        builder.Configuration.GetSection(Infrastructure.Tenancy.TenantResolutionSettings.SectionName));
    var configuredTenancySettings = builder.Configuration
        .GetSection(Infrastructure.Tenancy.TenantResolutionSettings.SectionName)
        .Get<Infrastructure.Tenancy.TenantResolutionSettings>() ?? new Infrastructure.Tenancy.TenantResolutionSettings();
    if (configuredTenancySettings.ConfiguredTenantId is not null && configuredTenancySettings.ResolveFromRequestHost)
    {
        throw new InvalidOperationException(
            "Tenancy:ConfiguredTenantId and Tenancy:ResolveFromRequestHost are mutually exclusive; configure only one Tenant resolution mode.");
    }
    if (configuredTenancySettings.ResolveFromRequestHost &&
        Infrastructure.Tenancy.TenantResolutionSettings.GetEffectiveAllowedHosts(configuredTenancySettings, builder.Configuration).Count == 0)
    {
        throw new InvalidOperationException(
            "Tenancy:ResolveFromRequestHost requires a concrete non-wildcard host allowlist in Tenancy:TrustedHosts or AllowedHosts.");
    }
    builder.Services.AddScoped<Infrastructure.Tenancy.TrustedTenantResolver>();
    builder.Services.AddScoped<Infrastructure.Tenancy.TenantManifestBackfillService>();
    builder.Services.AddScoped<Infrastructure.Tenancy.CompanyAccessService>();
    // The delegation ceiling (D-071) is recomputed from fresh rows on every operation.
    builder.Services.AddScoped<Infrastructure.Tenancy.DelegationCeilingService>();
    builder.Services.AddScoped<Infrastructure.Security.UserPasswordService>();
    builder.Services.AddScoped<Infrastructure.Security.UserSessionAuditService>();
    // Self-service session lifecycle (D-069): list active sessions, revoke one or all others.
    builder.Services.AddScoped<Infrastructure.Security.UserSessionService>();

    // The company and fiscal period a user chose for the current sign-in (D-031). The cookie
    // helper is stateless; the service validates every stored choice against the database.
    builder.Services.TryAddSingleton(TimeProvider.System);

    // Customer-side offline revocation is registered fail-closed. A real TPM provider is
    // selected only when the deployment explicitly supplies its TPM NV index configuration.
    var offlineRevocationTpmSection = builder.Configuration.GetSection("Licensing:OfflineRevocation:Tpm");
    builder.Services.Configure<Infrastructure.Licensing.TpmNvExtendOptions>(offlineRevocationTpmSection);
    if (offlineRevocationTpmSection.Exists())
    {
        builder.Services.AddSingleton<Faranou.Licensing.Contracts.IOfflineRevocationRollbackAnchor,
            Infrastructure.Licensing.Tpm2NvExtendRollbackAnchor>();
    }
    else
    {
        // Automatic fallback (Licensing:KeyProtection): without a configured TPM NV anchor, a
        // DPAPI-protected local rollback anchor (bound to the dedicated service account and the
        // installation identity) keeps the revocation chain fail-closed on machines without a
        // TPM. Non-Windows hosts, a missing installation identity and the explicit opt-out keep
        // the previous unavailable (fail-closed) anchor; nothing is weakened.
        var keyProtectionAnchorOptions = builder.Configuration
            .GetSection(Infrastructure.Licensing.KeyProtection.KeyProtectionOptions.SectionName)
            .Get<Infrastructure.Licensing.KeyProtection.KeyProtectionOptions>() ?? new();
        if (keyProtectionAnchorOptions.Enabled && keyProtectionAnchorOptions.AllowAutomaticRevocationAnchorFallback)
        {
            builder.Services.AddSingleton<Faranou.Licensing.Contracts.IOfflineRevocationRollbackAnchor>(serviceProvider =>
                new Infrastructure.Licensing.KeyProtection.DeferredDpapiRollbackAnchor(() =>
                    Infrastructure.Licensing.KeyProtection.DpapiProtectedRollbackAnchor.TryCreate(
                        serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings>>().Value.InstallationId ?? string.Empty,
                        serviceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Infrastructure.Licensing.KeyProtection.KeyProtectionOptions>>().Value,
                        defaultStorageDirectory: null)));
        }
        else
        {
            builder.Services.TryAddSingleton<Faranou.Licensing.Contracts.IOfflineRevocationRollbackAnchor,
                Infrastructure.Licensing.UnavailableOfflineRevocationRollbackAnchor>();
        }
    }

    builder.Services.TryAddSingleton<Faranou.Licensing.Contracts.IOfflineRevocationKeyResolver,
        Infrastructure.Licensing.ConfigurationOfflineRevocationKeyResolver>();
    builder.Services.AddScoped<Faranou.Licensing.Contracts.IOfflineRevocationStateStore,
        Data.TpmAnchoredOfflineRevocationStateStore>();

    // AccountingScope persistence (D-141 A2, owner-approved via the 2026-12-19 mission order): the
    // idempotent store behind the port contract and the reconciling provisioner; the import service
    // provisions individual scopes from the signature-validated payload after its commit.
    builder.Services.AddScoped<Domain.IAccountingScopeStore,
        Infrastructure.Licensing.AccountingScopeStore>();
    builder.Services.AddScoped<Infrastructure.Licensing.IAccountingScopeProvisioner,
        Infrastructure.Licensing.AccountingScopeProvisioner>();
    builder.Services.AddScoped<Faranou.Licensing.Contracts.OfflineRevocationConsumer>();

    // License signature and revocation checks are composed into one customer-side validator.
    // Missing trust keys or TPM configuration remain fail-closed; no unsigned fallback exists.
    builder.Services.TryAddSingleton<Faranou.Licensing.Contracts.ITrustedKeyResolver,
        Infrastructure.Licensing.ConfigurationLicenseTrustStore>();
    builder.Services.TryAddSingleton<Faranou.Licensing.Contracts.ILicenseSignatureVerifier,
        Faranou.Licensing.Contracts.EcdsaP256Sha256Verifier>();
    builder.Services.TryAddSingleton<Faranou.Licensing.Contracts.LicenseEvaluator>();
    // Expose only the revocation-aware customer validation contract through DI. The raw
    // signature/time validator remains an internal dependency of this pipeline, not a
    // service that runtime consumers can accidentally inject to bypass revocation checks.
    builder.Services.AddScoped<Faranou.Licensing.Contracts.ICustomerLicenseEnvelopeValidator>(serviceProvider =>
        new Faranou.Licensing.Contracts.RevocationAwareLicenseEnvelopeValidator(
            Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<
                Faranou.Licensing.Contracts.LicenseEnvelopeValidator>(serviceProvider),
            serviceProvider.GetRequiredService<Faranou.Licensing.Contracts.OfflineRevocationConsumer>()));
    builder.Services.Configure<Infrastructure.Licensing.WindowsCngLicenseInstallationKeyOptions>(
        builder.Configuration.GetSection(
            Infrastructure.Licensing.WindowsCngLicenseInstallationKeyOptions.SectionName));
    // Bound once so every consumer (identity enrollment consent pre-check, the deferred DPAPI
    // rollback anchor, the activation provisioner) reads the real configured values instead of
    // an unbound default that would silently disable automatic selection (D-168).
    builder.Services.Configure<Infrastructure.Licensing.KeyProtection.KeyProtectionOptions>(
        builder.Configuration.GetSection(
            Infrastructure.Licensing.KeyProtection.KeyProtectionOptions.SectionName));
    builder.Services.AddScoped<Infrastructure.Licensing.IInstallationIdentityProofVerifier,
        Infrastructure.Licensing.WindowsCngLicenseInstallationIdentityProofVerifier>();
    builder.Services.AddScoped<Infrastructure.Licensing.ILocalInstallationKeyMetadataProvider,
        Infrastructure.Licensing.WindowsCngLocalInstallationKeyMetadataProvider>();
    // Automatic installation-key provider selection: on Windows the central selector decides the
    // CNG provider (TPM 2.0 when really usable, otherwise DPAPI/CNG, otherwise ACL/service
    // account) without manual customer configuration. An already-enrolled identity keeps its
    // provider (controlled migration only). The later registration wins for single resolution.
    var keyProtectionProviderOptions = builder.Configuration
        .GetSection(Infrastructure.Licensing.KeyProtection.KeyProtectionOptions.SectionName)
        .Get<Infrastructure.Licensing.KeyProtection.KeyProtectionOptions>() ?? new();
    if (OperatingSystem.IsWindows() &&
        keyProtectionProviderOptions.Enabled &&
        keyProtectionProviderOptions.AutoSelectProvider)
    {
        builder.Services.AddScoped<Infrastructure.Licensing.ILocalInstallationKeyMetadataProvider,
            Infrastructure.Licensing.KeyProtection.AutoSelectingInstallationKeyMetadataProvider>();
    }
    builder.Services.AddScoped<Infrastructure.Licensing.CustomerLicenseImportService>();
    builder.Services.AddScoped<Infrastructure.Licensing.CustomerLicenseAmendmentAcknowledgementService>();
    Infrastructure.Licensing.CustomerLicenseRuntimeServiceCollectionExtensions.AddCustomerLicenseRuntimeEvaluator(
        builder.Services, builder.Configuration);
    builder.Services.AddScoped<Infrastructure.Access.CompanyModuleActivationService>();
    // Company seat (MaxUsers) enforcement — opt-in via Licensing:SeatEnforcement:Enabled, fail-closed
    // when enabled. Registered unconditionally so the endpoints never depend on configuration order.
    builder.Services.Configure<Infrastructure.Licensing.CompanySeatEnforcementOptions>(
        builder.Configuration.GetSection(Infrastructure.Licensing.CompanySeatEnforcementOptions.SectionName));
    builder.Services.AddScoped<Infrastructure.Licensing.ICompanySeatEnforcementService,
        Infrastructure.Licensing.CompanySeatEnforcementService>();
    builder.Services.AddScoped<Infrastructure.Access.CompanyModuleServiceGuard>();
    builder.Services.AddScoped<Infrastructure.Licensing.CustomerInstallationIdentityEnrollmentService>();
    // Offline-first installation registration (PR #991 contract implementation): the enrolled
    // installation key signs the canonical request file and the Vendor-signed response file is
    // verified against the trusted Vendor key. No HTTP transport is registered in this phase.
    // The feature is off until Licensing:InstallationRegistration:Enabled is true.
    builder.Services.Configure<Infrastructure.Licensing.InstallationRegistration.InstallationRegistrationOptions>(
        builder.Configuration.GetSection(
            Infrastructure.Licensing.InstallationRegistration.InstallationRegistrationOptions.SectionName));
    builder.Services.PostConfigure<Infrastructure.Licensing.InstallationRegistration.InstallationRegistrationOptions>(options =>
    {
        // Same fail-closed rule as first activation (M-1): a configured reverse proxy means a
        // forwarder exists and the loopback-only control cannot tell a same-host forwarder from a
        // local browser, so the anonymous registration surface stays OFF.
        var proxy = builder.Configuration.GetSection(Infrastructure.Hosting.ReverseProxySettings.SectionName)
            .Get<Infrastructure.Hosting.ReverseProxySettings>();
        if (options.Enabled && proxy is { IsConfigured: true })
        {
            options.Enabled = false;
            options.SuppressedByReverseProxy = true;
        }
    });
    builder.Services.AddSingleton<Infrastructure.Licensing.InstallationRegistration.IInstallationRegistrationSigner,
        Infrastructure.Licensing.InstallationRegistration.WindowsCngInstallationRegistrationSigner>();
    builder.Services.AddSingleton<Infrastructure.Licensing.InstallationRegistration.IInstallationServerInventoryCollector>(
        serviceImplementation => OperatingSystem.IsWindows()
            ? new Infrastructure.Licensing.InstallationRegistration.WindowsInstallationServerInventoryCollector()
            : Infrastructure.Licensing.InstallationRegistration.NonWindowsInstallationServerInventoryCollector.Instance);
    builder.Services.AddScoped<Infrastructure.Licensing.InstallationRegistration.CustomerInstallationRegistrationService>();
    // First activation (D-142; NeedsApproval): fail-closed. The revocation step delegates to the real, TPM-anchored
    // customer applier (#945); without a configured TPM anchor the applier answers "unavailable" and activation
    // stays closed. The feature itself is still off by default (Licensing:FirstActivation:Enabled).
    Infrastructure.Licensing.CustomerOfflineRevocationApplierServiceCollectionExtensions.AddCustomerOfflineRevocationApplier(builder.Services);
    builder.Services.AddScoped<Infrastructure.Licensing.IActivationRevocationStep,
        Infrastructure.Licensing.ApplierActivationRevocationStep>();
    builder.Services.AddSingleton<Infrastructure.Licensing.IActivationKeyProvisioner,
        Infrastructure.Licensing.WindowsCngActivationKeyProvisioner>();
    builder.Services.AddScoped<Infrastructure.Licensing.CustomerActivationService>();
    builder.Services.AddHostedService<Infrastructure.Licensing.InstallationIdentityRecoveryService>();
    builder.Services.TryAddSingleton<Infrastructure.Security.ActivationGlobalLimiter>();
    builder.Services.AddSingleton<Infrastructure.Provisioning.ICustomerProvisioningTrustStore,
        Infrastructure.Provisioning.ConfigurationCustomerProvisioningTrustStore>();
    builder.Services.AddSingleton<Infrastructure.Provisioning.ICustomerProvisioningAcknowledgementTrustStore,
        Infrastructure.Provisioning.ConfigurationCustomerProvisioningAcknowledgementTrustStore>();
    builder.Services.AddSingleton<Infrastructure.Provisioning.CustomerProvisioningPackageVerifier>();
    builder.Services.AddScoped<Infrastructure.Provisioning.CustomerProvisioningApplyService>();
    // Vendor operational command consumer (D-131/D-134). Opt-in via Provisioning:VendorCommands:Enabled;
    // registered unconditionally so the endpoint never depends on configuration order, and the
    // disabled consumer refuses every command before it reads anything.
    builder.Services.Configure<Infrastructure.VendorCommands.VendorOperationalCommandConsumerOptions>(
        builder.Configuration.GetSection(
            Infrastructure.VendorCommands.VendorOperationalCommandConsumerOptions.SectionName));
    builder.Services.AddSingleton<Infrastructure.VendorCommands.ICustomerVendorCommandTrustStore,
        Infrastructure.VendorCommands.ConfigurationCustomerVendorCommandTrustStore>();
    builder.Services.AddSingleton<Infrastructure.VendorCommands.CustomerVendorCommandVerifier>();
    builder.Services.AddScoped<Infrastructure.VendorCommands.ICustomerOperationalControlStateService,
        Infrastructure.VendorCommands.CustomerOperationalControlStateService>();
    builder.Services.AddSingleton<Infrastructure.VendorCommands.ICustomerVendorCommandAcknowledgementSigner,
        Infrastructure.VendorCommands.CustomerVendorCommandAcknowledgementSigner>();
    builder.Services.AddScoped<Infrastructure.VendorCommands.VendorOperationalCommandConsumer>();
    builder.Services.TryAddSingleton<
        Infrastructure.Provisioning.ICustomerProvisioningAcknowledgementSigningProvider,
        Infrastructure.Provisioning.UnavailableCustomerProvisioningAcknowledgementSigningProvider>();
    builder.Services.Configure<Infrastructure.Provisioning.WindowsCngCustomerAcknowledgementSigningOptions>(
        builder.Configuration.GetSection(
            Infrastructure.Provisioning.WindowsCngCustomerAcknowledgementSigningOptions.SectionName));
    // The Windows CNG signer is opt-in and uses only the explicitly configured KSP. A missing
    // TPM/OS key never falls back to another provider; non-Windows hosts keep the unavailable signer.
    // The signer itself refuses while its Enabled option is false.
    if (OperatingSystem.IsWindows())
    {
        builder.Services.AddSingleton<
            Infrastructure.Provisioning.ICustomerProvisioningAcknowledgementSigningProvider,
            Infrastructure.Provisioning.WindowsCngCustomerProvisioningAcknowledgementSigningProvider>();
    }
    builder.Services.AddSingleton<Infrastructure.Tenancy.WorkContextCookie>();
    builder.Services.AddScoped<Infrastructure.Tenancy.WorkContextService>();

    // Trade authorization composes the shared company-role permissions with the
    // validated company/fiscal-period work context (D-062).
    builder.Services.AddScoped<Faranou.Modules.Trade.Application.Authorization.ITradeAuthorization,
        Infrastructure.Trade.TradeAuthorizationAdapter>();
    builder.Services.AddScoped<Faranou.Modules.Trade.Application.Licensing.ITradeModuleEntitlement,
        Infrastructure.Trade.CompanyModuleTradeEntitlement>();
    builder.Services.AddScoped<Faranou.Modules.Trade.Application.Authorization.TradeAccessGate>();
    builder.Services.AddScoped<Faranou.Modules.Trade.Application.Parties.PartyService>();
    builder.Services.AddScoped<Faranou.Modules.Trade.Application.Products.ProductService>();
    builder.Services.AddScoped<Faranou.Modules.Trade.Application.Profiles.TradeBusinessProfileService>();
    builder.Services.AddScoped<Faranou.Modules.Trade.Application.ImportCases.ImportCaseService>();
    builder.Services.AddScoped<Faranou.Modules.Trade.Application.Proformas.ProformaService>();

    // Corporate groups, ownership and the scope of group report runs (D-033, D-034). Every
    // permission is decided by CompanyAccessService; a group membership grants no access.
    builder.Services.AddScoped<Infrastructure.CorporateGroups.CorporateGroupService>();

    // Scoped, because the sign-in service owns the scoped DatabaseContext. The page models
    // resolve it from the container instead of constructing it, so the dependency is created
    // and disposed exactly once per request.
    builder.Services.AddScoped<Infrastructure.Security.AuthenticationService>
        (implementationFactory: serviceProvider =>
            new Infrastructure.Security.AuthenticationService(
                databaseContext: serviceProvider.GetRequiredService<Data.DatabaseContext>(),
                logger: serviceProvider
                    .GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()
                    .CreateLogger<Infrastructure.Security.AuthenticationService>(),
                applicationSettings: serviceProvider
                    .GetRequiredService<Infrastructure.Settings.ApplicationSettings>(),
                passwordHashService: serviceProvider
                    .GetRequiredService<Infrastructure.Security.PasswordHashService>(),
                tenantResolver: serviceProvider.GetService<Infrastructure.Tenancy.TrustedTenantResolver>(),
                httpContextAccessor: serviceProvider.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>()));
}

// License-first runtime gate (Issue #396): mandatory in every host, independent of Environment
// and configuration source. A false/missing effective value fails startup. Database Setup remains
// the only pre-license surface: its earlier middleware redirects all other dynamic requests, the
// runtime gate allow-lists only /DatabaseSetup, and customer APIs are not mapped until setup ends.
Infrastructure.Licensing.LicenseRuntimeGateServiceCollectionExtensions.AddLicenseRuntimeGate(
    builder.Services,
    builder.Configuration,
    builder.Environment.IsDevelopment());

// Anonymous first activation (D-142): default OFF; never implied by the environment.
if (OperatingSystem.IsWindows())
{
    // The activation broker is an OS-local channel, not an HTTP/API bypass. It accepts only
    // impersonated local Administrators and is hosted by the existing Customer Service process.
    builder.Services.AddHostedService<Infrastructure.Licensing.LocalCustomerActivationBroker>();
}

builder.Services.AddOptions<Infrastructure.Licensing.FirstActivationOptions>()
    .Bind(builder.Configuration.GetSection(Infrastructure.Licensing.FirstActivationOptions.SectionName))
    .PostConfigure(options =>
    {
        // M-1: a configured reverse proxy means a forwarder exists; the loopback control cannot tell a
        // same-host forwarder from a local browser, so the anonymous surface stays OFF (fail-closed).
        var proxy = builder.Configuration.GetSection(Infrastructure.Hosting.ReverseProxySettings.SectionName)
            .Get<Infrastructure.Hosting.ReverseProxySettings>();
        if (options.Enabled && proxy is { IsConfigured: true })
        {
            options.Enabled = false;
            options.SuppressedByReverseProxy = true;
        }
    });

// D-173: one-time local bootstrap credential of the first-activation HTTP surface
// (Infrastructure.Licensing.FirstActivationBootstrapToken). Registered unconditionally; the token
// file is only created while the surface is enabled, and every first-activation call fails closed
// without presenting it — a same-host forwarder cannot read a local file, so the loopback check
// alone is no longer the only boundary. The local named-pipe broker keeps its own Administrator
// DACL and does not depend on this token.
builder.Services.AddSingleton<Infrastructure.Licensing.FirstActivationBootstrapToken>();

// Database topology routing registry (D-115; Issue #728): registered unconditionally with
// fail-fast configuration validation, but opt-in via DatabaseTopology:Enabled. While disabled
// the resolver fails closed and the operational DatabaseContext keeps its single connection
// string, so current behavior is untouched; switching the context to the resolver is a
// separate owner-approved change (D-115 implementation plan).
Infrastructure.DatabaseTopology.DatabaseTopologyServiceCollectionExtensions.AddDatabaseTopologyResolution(
    builder.Services,
    builder.Configuration);

// A database availability probe must not hold up Windows Service startup/SCM registration.
// Keep the existing environment and first-run conditions, but run the read-only check after
// ApplicationStarted through a hosted service.
var applyMigrationsOnStartup = Infrastructure.Hosting.DevelopmentStartupUpgrade.IsEnabled(builder.Configuration, builder.Environment);
if (!setupRequired)
{
    builder.Services.TryAddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<Infrastructure.Hosting.CustomerSchemaGate>();
    Infrastructure.Files.FileStorageServices.AddFaranouFileStorage(builder.Services);
    // Not during an operator command: the host never starts then.
    builder.Services.AddHostedService<Infrastructure.Files.FileMaintenanceService>();
    if (!applyMigrationsOnStartup)
    {
        builder.Services.AddHostedService<PendingDatabaseMigrationCheckService>();
    }
}

startupStage = "before-host-build";
RecordStartupDiagnostic("before-host-build");
var app = builder.Build();
startupStage = "host-built";
RecordStartupDiagnostic("host-built");

// Operator command (instead of the web host): --files migrate | check | restore-content
if (Infrastructure.Files.FilesCommand.IsCommand(args))
{
    if (setupRequired)
    {
        Console.Error.WriteLine("The database is not configured yet, so there are no files to work on.");
        Environment.ExitCode = 2;
        return;
    }

    Environment.ExitCode = await Infrastructure.Files.FilesCommand.RunAsync(args, app.Services, Console.Out, Console.Error);
    return;
}

if (settingsLoad is not null)
{
    // Status, folder and warning codes only; never the connection string.
    app.Logger.Log(
        settingsLoad.Status is DatabaseSettingsStatus.Loaded or DatabaseSettingsStatus.MigratedFromLegacy or DatabaseSettingsStatus.NotConfigured
            ? LogLevel.Information
            : LogLevel.Warning,
        "Database settings: Status={SettingsStatus}; Folder={SettingsFolder}; WarningCodes={WarningCodes}.",
        settingsLoad.Status,
        settingsLoad.SettingsDirectory,
        string.Join(",", settingsLoad.WarningCodes));
}

if (settingsStore is not null)
{
    foreach (var warningCode in settingsStore.DrainWarnings())
    {
        app.Logger.LogWarning("Database settings warning: {WarningCode}.", warningCode);
    }
}

if (setupRequired && settingsLoad!.IsBlocked)
{
    app.Logger.LogError(
        "Farano database settings cannot be used ({SettingsStatus}). /DatabaseSetup shows the folder and the remedy; the setup form is disabled until the problem is fixed. Folder: {SettingsFolder}",
        settingsLoad.Status,
        settingsLoad.SettingsDirectory);
}
else if (setupRequired)
{
    app.Logger.LogWarning(
        "Farano requires first-run database setup. Open /DatabaseSetup on the application host and read the one-time token from {SetupTokenFilePath}. The token and database credentials are never written to application logs.",
        settingsStore!.SetupTokenFilePath);
}

if (!setupRequired && Infrastructure.Tenancy.TenantBackfillCommand.IsCommand(args))
{
    using var scope = app.Services.CreateScope();
    var backfillService = scope.ServiceProvider.GetRequiredService<Infrastructure.Tenancy.TenantManifestBackfillService>();
    Environment.ExitCode = await Infrastructure.Tenancy.TenantBackfillCommand.RunAsync(
        args,
        backfillService,
        Console.Out,
        Console.Error);
    return;
}

// Without a configured connection a database command must fail, never fall through into a running web server.
if (setupRequired && Infrastructure.Hosting.CustomerDatabaseCommand.IsCommand(args))
{
    Infrastructure.Hosting.InstallerFailure.Report(
        Console.Error,
        "[migrate]",
        Infrastructure.Errors.ErrorCatalog.ConfigInvalid,
        logger: app.Logger,
        detail: "connection");
    Environment.ExitCode = (int)Infrastructure.Hosting.DatabaseMigrationOutcome.DatabaseUnavailable;
    return;
}

// The same commands serve shared and dedicated databases: migrations belong to the database.
if (!setupRequired && Infrastructure.Hosting.CustomerDatabaseCommand.IsCommand(args))
{
    var commandOutcome = await Infrastructure.Hosting.CustomerDatabaseCommand.RunAsync(
        args,
        connectionString!,
        app.Configuration.GetConnectionString(Infrastructure.Hosting.CustomerDatabaseCommand.MigrationConnectionName),
        Console.Out,
        CancellationToken.None,
        app.Logger);
    if (commandOutcome != Infrastructure.Hosting.DatabaseMigrationOutcome.Succeeded)
    {
        // Safe structured log only: the full detail is already in the console lines above; nothing here is exception text.
        app.Logger.LogWarning("Customer database command finished with {Outcome}.", commandOutcome);
    }
    Environment.ExitCode = (int)commandOutcome;
    return;
}

// Development only: bring the database to this version before serving, under the same database lock and the
// same refusals as the operator command. A failure leaves the schema gate closed and the reason in the output.
if (!setupRequired && applyMigrationsOnStartup)
{
    using var startupOutput = new StringWriter();
    var startupOutcome = await Infrastructure.Hosting.CustomerDatabaseCommand.RunAsync(
        Infrastructure.Hosting.DevelopmentStartupUpgrade.BuildArguments(app.Configuration, app.Environment),
        connectionString!,
        app.Configuration.GetConnectionString(Infrastructure.Hosting.CustomerDatabaseCommand.MigrationConnectionName),
        startupOutput);
    app.Logger.Log(
        startupOutcome == Infrastructure.Hosting.DatabaseMigrationOutcome.Succeeded ? LogLevel.Information : LogLevel.Error,
        "Development database upgrade finished with {Outcome}.{NewLine}{Report}",
        startupOutcome, Environment.NewLine, startupOutput.ToString());
}

{
    var firstActivation = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Infrastructure.Licensing.FirstActivationOptions>>().Value;
    if (firstActivation.SuppressedByReverseProxy)
    {
        app.Logger.LogWarning("Licensing:FirstActivation:Enabled was IGNORED because ReverseProxy is configured (a same-host forwarder defeats the loopback control). First activation stays disabled.");
    }
    else if (firstActivation.Enabled)
    {
        app.Logger.LogWarning("Licensing:FirstActivation is ENABLED (EnabledUntilUtc={Until}). No reverse proxy, port-forwarder or tunnel may run on this host while it is on; disable it after activation.", firstActivation.EnabledUntilUtc?.ToString("O") ?? "unset");
        // The one-time bootstrap credential must exist before the first activation call: the
        // operator on the server console reads its content (never logged) and the activation page
        // asks for it. A missing file keeps every first-activation call refused (fail-closed).
        var bootstrapToken = app.Services.GetRequiredService<Infrastructure.Licensing.FirstActivationBootstrapToken>();
        // The path is resolved ONCE and before the failure is logged: FilePath never throws (an
        // invalid configured directory yields NULL plus a resolution error), so a bad
        // BootstrapTokenDirectory disables the surface without stopping host startup.
        var tokenPath = bootstrapToken.FilePath;
        if (!bootstrapToken.TryEnsure())
            app.Logger.LogError(
                "The activation bootstrap token file could not be created at {Path} (directory error: {DirectoryError}); first activation stays refused until it can be written.",
                tokenPath ?? "(unresolved)", bootstrapToken.PathError ?? "none");
        else
            app.Logger.LogInformation("Activation bootstrap token file ready at {Path}; its content must be entered on the activation page.", tokenPath);
    }
}

foreach (var warning in Infrastructure.Hosting.DeploymentConfigurationChecks.GetWarnings(app.Configuration, app.Environment))
{
    app.Logger.LogWarning("Deployment configuration: {Warning}", warning);
}

// Startup trust diagnostics (key identifiers only — key material, digests and payload data are
// never logged): a fail-closed host whose trusted-key configuration silently missed the process
// environment is otherwise indistinguishable from a host whose installed envelope references an
// unknown key id, and the mandatory gate then blocks every sign-in with only "kid_unknown" as
// the observable cause.
{
    var trustedLicenseKeyIds = app.Configuration.GetSection("Licensing:TrustedLicenseKeys")
        .GetChildren()
        .Select(static entry => entry.Key)
        .Where(static key => !string.IsNullOrWhiteSpace(key))
        .ToArray();
    var offlineRevocationKeyIds = app.Configuration.GetSection("Licensing:OfflineRevocation:TrustedKeys")
        .GetChildren()
        .Select(static entry => entry.Key)
        .Where(static key => !string.IsNullOrWhiteSpace(key))
        .ToArray();
    // The effective identity (configuration, or the one adopted from the activation file).
    var installationIdConfigured = false;
    try
    {
        installationIdConfigured = !string.IsNullOrWhiteSpace(app.Services
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings>>()
            .Value.InstallationId);
    }
    catch (Infrastructure.Licensing.InstallationBindingUnavailableException)
    {
        app.Logger.LogCritical("The installation identity file cannot be read; licensing stays unavailable until it is restored.");
    }

    if (packagedTrustKeys.Count > 0)
        app.Logger.LogInformation("Packaged vendor trust file key ids=[{PackagedKeyIds}].", string.Join(", ", packagedTrustKeys));
    app.Logger.LogInformation(
        "Licensing trust configuration at startup: trusted license key ids=[{TrustedLicenseKeyIds}], offline revocation key ids=[{OfflineRevocationKeyIds}], installation id configured={InstallationIdConfigured}, TPM NV anchor configured={TpmAnchorConfigured}.",
        string.Join(", ", trustedLicenseKeyIds),
        string.Join(", ", offlineRevocationKeyIds),
        installationIdConfigured,
        app.Configuration.GetSection("Licensing:OfflineRevocation:Tpm").Exists());
}

// Handle request failures before other middleware so raw exception objects are never handed
// to the built-in developer/exception pages or the server's unhandled-exception logger.
app.UseMiddleware<Infrastructure.Middlewares.SafeRequestExceptionMiddleware>();

// The client address and scheme from a trusted proxy are needed by HSTS, HTTPS
// redirection, rate limiting and the audit trail. Without a configured proxy it does nothing.
app.UseForwardedHeaders();

// Every normal response carries security headers; the callback also applies them to errors.
app.UseMiddleware<Infrastructure.Security.SecurityHeadersMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

// Do not let application pages run without a configured database. The setup endpoint is the
// only dynamic page exposed until the operator completes setup and restarts the application.
app.Use(async (context, next) =>
{
    if (setupRequired)
    {
        if (context.Request.Path.StartsWithSegments("/DatabaseSetup"))
        {
            await next();
            return;
        }

        context.Response.Redirect("/DatabaseSetup");
        return;
    }

    if (context.Request.Path.StartsWithSegments("/DatabaseSetup"))
    {
        context.Response.Redirect("/");
        return;
    }

    await next();
});

// The database must match this version before any page or API (including the license gate, which reads it).
if (!setupRequired)
{
    app.UseMiddleware<Infrastructure.Hosting.CustomerSchemaGateMiddleware>();
}

// License-first gate (D-060 §1-6 / D-098): after first-run setup handling and before routing so
// normal pages and APIs cannot execute while the installation is Unlicensed/Invalid/Restricted.
app.UseMiddleware<Infrastructure.Licensing.LicenseRuntimeGateMiddleware>();

app.UseRouting();
app.UseAuthentication();
// Post-authentication company operational lock enforcement (D-026, D-098, D-131): runs after
// UseAuthentication so company-scoped locks check the authenticated user's target/member company.
if (!setupRequired)
{
    app.UseMiddleware<Infrastructure.Licensing.CompanyOperationalLockMiddleware>();
}
// After authentication (partitions per signed-in user) and before authorization, so that
// anonymous floods are limited too.
app.UseRateLimiter();
app.UseAuthorization();
if (!setupRequired)
{
    app.UseMiddleware<Infrastructure.Access.CompanyModuleGateMiddleware>();
}
app.UseCultureCookie();
app.MapRazorPages();

if (!setupRequired)
{
    // JSON API of the React client (same origin, cookie authentication, anti-forgery).
    app.MapFaranouApi();

    // CSP violation reports (answers 404 unless SecurityHeaders:CspReportingEnabled is true).
    app.MapCspReports();

    // The React client is built into wwwroot/app (see ClientApp/README.md). Client-side
    // routes under /app fall back to its index.html; the data itself is protected by the API.
    // index.html is revalidated on every visit so a new release is picked up immediately;
    // the hashed files under /app/assets can be cached by the browser.
    app.MapFallbackToFile("/app/{*path:nonfile}", "app/index.html", new StaticFileOptions
    {
        OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
    });
    app.MapFallbackToFile("/enroll", "app/index.html", new StaticFileOptions
    {
        OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
    });
    app.MapFallbackToFile("/provisioning/import", "app/index.html", new StaticFileOptions
    {
        OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
    });
    app.MapFallbackToFile("/licensing/activation", "app/index.html", new StaticFileOptions
    {
        OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
    });
    app.MapFallbackToFile("/licensing/operational-commands", "app/index.html", new StaticFileOptions
    {
        OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
    });
}

startupStage = "before-host-run";
RecordStartupDiagnostic("before-host-run");
app.Run();
startupStage = "host-run-returned";
RecordStartupDiagnostic("host-run-returned");
}
catch (Exception exception)
{
    RecordStartupDiagnostic("unhandled-startup-exception", exception);
    throw;
}

// Exposes the entry point to the HTTP integration tests (WebApplicationFactory<Program>).
public partial class Program
{
}
