using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using Faranou.Vendor.Host;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Host.Bootstrap;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Host.Signing.Development;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

var bootstrapCommandRequested = VendorBootstrapCommand.IsRequested(args);
var ownerRecoveryCommandRequested = VendorOwnerEmergencyRecoveryCommand.IsRequested(args);
var databaseCommandRequested = VendorDatabaseCommand.IsRequested(args);
var maintenanceCommandRequested = bootstrapCommandRequested || ownerRecoveryCommandRequested || databaseCommandRequested;
if (bootstrapCommandRequested && args.Length != 1)
{
    Console.Error.WriteLine("bootstrap-admin accepts no command-line arguments; enter all secrets interactively.");
    Environment.ExitCode = 2;
    return;
}

if (bootstrapCommandRequested && (Console.IsInputRedirected || Console.IsOutputRedirected))
{
    Console.Error.WriteLine("bootstrap-admin requires an interactive terminal; redirected input/output is refused.");
    Environment.ExitCode = 2;
    return;
}

if (ownerRecoveryCommandRequested && args.Length != 1)
{
    Console.Error.WriteLine("issue-owner-recovery accepts no command-line arguments; enter all inputs interactively.");
    Environment.ExitCode = 2;
    return;
}

if (ownerRecoveryCommandRequested && (Console.IsInputRedirected || Console.IsOutputRedirected))
{
    Console.Error.WriteLine("issue-owner-recovery requires an interactive terminal; redirected input/output is refused.");
    Environment.ExitCode = 2;
    return;
}

// Read-only public-key ceremony for the D-107 Windows CNG signer; bypasses the HTTP host and the
// Vendor database entirely and prints only public SubjectPublicKeyInfo for trust-store enrolment.
if (WindowsCngSigningCertificateCommand.IsRequested(args))
{
    var signingCommandBuilder = WebApplication.CreateBuilder(Array.Empty<string>());
    signingCommandBuilder.Configuration.AddEnvironmentVariables(prefix: "FARANO_VENDOR_");
    var signingCommandExitCode = await WindowsCngSigningCertificateCommand.RunAsync(
        args,
        signingCommandBuilder.Configuration,
        Console.Out,
        Console.Error);
    Environment.ExitCode = signingCommandExitCode;
    return;
}

// Development signing token maintenance (status / key rotation); prints only public keys.
if (DevelopmentSigningCommand.IsRequested(args))
{
    var signingDevelopmentBuilder = WebApplication.CreateBuilder(Array.Empty<string>());
    signingDevelopmentBuilder.Configuration.AddEnvironmentVariables(prefix: "FARANO_VENDOR_");
    Environment.ExitCode = await DevelopmentSigningCommand.RunAsync(
        args,
        signingDevelopmentBuilder.Configuration,
        signingDevelopmentBuilder.Environment.EnvironmentName,
        Console.Out,
        Console.Error,
        CancellationToken.None);
    return;
}

// A bare command name is not valid input for the default command-line configuration provider.
var builder = WebApplication.CreateBuilder(maintenanceCommandRequested ? Array.Empty<string>() : args);

// Vendor has its own configuration namespace and never falls back to customer settings.
builder.Configuration.AddEnvironmentVariables(prefix: "FARANO_VENDOR_");

// D-127 privacy: outside Development and Testing EF Core is stopped at the source from emitting SaveChangesFailed and
// CommandError, because a SQL Server unique-violation message quotes the duplicate key value (e.g. a national code).
// Unlike a logging filter, this cannot be re-enabled by a provider-specific logging rule. It covers both the normal
// host and the bootstrap command below.
VendorLoggingPrivacy.ConfigureSensitiveEfLogging(builder.Services, builder.Environment);

// This maintenance command intentionally bypasses the HTTP host and its web-only production
// prerequisites. It uses the Vendor database only and never accepts credentials in arguments.
if (maintenanceCommandRequested)
{
    // The local Development setup stores the least-privilege runtime connection per Windows
    // user. Reuse it for the one-time bootstrap command when no explicit configuration wins.
    // A database command outside Development never takes it: the operator's saved Development
    // database is not the installation being upgraded.
    var useRecoveryStoreTarget = VendorDatabaseCommand.UsesRecoveryStoreTarget(args);
    if (string.IsNullOrWhiteSpace(builder.Configuration["ConnectionStrings:VendorDb"])
        && !useRecoveryStoreTarget
        && (!databaseCommandRequested || builder.Environment.IsDevelopment()))
    {
        var savedConnection = VendorDevelopmentDatabaseSetup.ReadSavedConnection();
        if (!string.IsNullOrWhiteSpace(savedConnection))
        {
            builder.Configuration["ConnectionStrings:VendorDb"] = savedConnection;
            Program.LoadSavedMigrationConnection(builder.Configuration, builder.Configuration);
        }
    }

    if (databaseCommandRequested)
    {
        // Recovery handoff (Issue #1026): database-status (and upgrade-database) can read the saved
        // recovery target from the protected .dat store when VendorDb is blank (or keep an explicit
        // VendorDb that already points at the same target). No secret ever goes on the command line;
        // --expect-server/--expect-database confirm exact target non-interactively.
        if (useRecoveryStoreTarget)
        {
            // Explicit handoff option for read-only database-status: inspect the saved recovery Runtime target from .dat
            // even when an explicit VendorDb points elsewhere (this command process only; never touches files or OS env).
            bool loadedRecoveryTarget;
            try
            {
                loadedRecoveryTarget = await DatabaseRecoveryStartupConfiguration.ApplyRecoveryStoreTargetAsync(
                    builder.Configuration, CancellationToken.None, builder.Environment);
            }
            catch (Exception exception) when (exception is DatabaseRecoveryStoreException or IOException or UnauthorizedAccessException)
            {
                loadedRecoveryTarget = false;
            }

            if (!loadedRecoveryTarget)
            {
                Console.Error.WriteLine("Recovery store Runtime target was not readable, or DataProtection:KeysDirectory is not fully qualified in Production. Nothing was queried; check FARANO_VENDOR_DataProtection__KeysDirectory and the store path.");
                Environment.ExitCode = (int)VendorDatabaseCommandOutcome.DatabaseUnavailable;
                return;
            }
        }
        else
        {
            await DatabaseRecoveryStartupConfiguration.ApplyAsync(
                builder.Configuration, builder.Configuration, CancellationToken.None, builder.Environment);
        }
    }

    if (string.IsNullOrWhiteSpace(builder.Configuration["ConnectionStrings:VendorDb"]))
    {
        using var commandLoggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(logging =>
            logging.AddSimpleConsole());
        var commandLogger = commandLoggerFactory.CreateLogger("Faranou.Vendor.Host.Schema.VendorDatabaseCommand");
        VendorInstallerFailure.Report(
            Console.Error,
            "[upgrade]",
            Faranou.Vendor.Host.Errors.ErrorCatalog.ConfigInvalid,
            commandLogger,
            "connection");
        // The catalog text is generic; keep the concrete, secret-free next step for this case.
        Console.Error.WriteLine("Vendor database connection is not configured. Run the local database setup first or set FARANO_VENDOR_ConnectionStrings__VendorDb.");
        Environment.ExitCode = 2;
        return;
    }

    builder.Services.AddVendorPersistence(builder.Configuration);
    new IdentityBuilder(typeof(VendorAdminUser), builder.Services).AddDefaultTokenProviders();

    // Identity's default token-provider set also requires Data Protection services, even though
    // this command never issues an HTTP session. Production must use the same persistent key store.
    var commandKeyDirectory = builder.Configuration["DataProtection:KeysDirectory"];
    if (builder.Environment.IsProduction() &&
        (string.IsNullOrWhiteSpace(commandKeyDirectory) || !Path.IsPathFullyQualified(commandKeyDirectory)))
    {
        throw new InvalidOperationException(
            "Vendor Data Protection keys require a fully qualified persistent directory. Set FARANO_VENDOR_DataProtection__KeysDirectory.");
    }

    var commandDataProtection = builder.Services.AddDataProtection()
        .SetApplicationName("Faranou.Vendor.ControlPlane");
    if (!string.IsNullOrWhiteSpace(commandKeyDirectory))
    {
        var fullCommandKeyDirectory = Path.GetFullPath(commandKeyDirectory);
        Directory.CreateDirectory(fullCommandKeyDirectory);
        commandDataProtection.PersistKeysToFileSystem(new DirectoryInfo(fullCommandKeyDirectory));
    }

    if (databaseCommandRequested)
    {
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(new VendorSchemaUpdateOptions(VendorSchemaUpdateMode.Off));
        builder.Services.AddSingleton<VendorSchemaService>();
    }

    var commandApp = builder.Build();
    if (databaseCommandRequested)
    {
        var commandLogger = commandApp.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>().CreateLogger("Faranou.Vendor.Host.Schema.VendorDatabaseCommand");
        var commandOutcome = await VendorDatabaseCommand.RunAsync(
            commandApp.Services, builder.Configuration, args, Console.Out,
            CancellationToken.None, commandLogger);
        if (commandOutcome != VendorDatabaseCommandOutcome.Succeeded)
        {
            commandLogger.LogWarning("Vendor database command finished with {Outcome}.", commandOutcome);
        }
        await commandApp.DisposeAsync();
        Environment.ExitCode = (int)commandOutcome;
        return;
    }

    var exitCode = bootstrapCommandRequested
        ? await VendorBootstrapCommand.RunAsync(
            commandApp.Services,
            builder.Configuration,
            new ConsoleVendorBootstrapPrompt())
        : await VendorOwnerEmergencyRecoveryCommand.RunAsync(
            commandApp.Services,
            Console.In,
            Console.Out,
            Console.Error);
    await commandApp.DisposeAsync();
    Environment.ExitCode = exitCode;
    return;
}

// بازیابی اتصال دیتابیس (Issue #1026): اتصال‌های ذخیره‌شده با Data Protection فقط زمانی بارگذاری می‌شوند که
// ConnectionStrings:VendorDb خالی است (پیکربندی صریح اپراتور همیشه برنده است)؛ در میزبان وب و همچنین در دستورهای نگهداری database-status/upgrade-database.
// این بارگذاری پیش از بررسی حالت setup-only در Development و پیش از AddVendorPersistence انجام می‌شود.
await DatabaseRecoveryStartupConfiguration.ApplyAsync(builder.Configuration, builder.Configuration, environment: builder.Environment);

// Local Development setup is opt-in through the Vendor.Host launch profile. A saved
// per-user Windows Credential Manager value is loaded only when configuration did not provide one.
var configuredVendorConnection = builder.Configuration["ConnectionStrings:VendorDb"];
VendorDevelopmentDatabaseSetup.SetConfigurationSource(!string.IsNullOrWhiteSpace(configuredVendorConnection));
var developmentSetupEnabled =
    builder.Environment.IsDevelopment() &&
    builder.Configuration.GetValue<bool>("DevelopmentSetup:Enabled") &&
    OperatingSystem.IsWindows();

if (developmentSetupEnabled && string.IsNullOrWhiteSpace(configuredVendorConnection))
{
    var savedConnection = VendorDevelopmentDatabaseSetup.ReadSavedConnection();
    if (!string.IsNullOrWhiteSpace(savedConnection))
    {
        builder.Configuration["ConnectionStrings:VendorDb"] = savedConnection;
        Program.LoadSavedMigrationConnection(builder.Configuration, builder.Configuration);

        // An earlier Development setup saved only the runtime login. If this build brought migrations that login cannot
        // apply and no migration connection exists, open the local setup surface once instead of a dead-end sign-in error.
        if (string.IsNullOrWhiteSpace(builder.Configuration[VendorSchemaUpdateOptions.MigrationConnectionKey]) &&
            await VendorDevelopmentDatabaseSetup.RequiresMigrationAccessRepairAsync(savedConnection, CancellationToken.None))
        {
            builder.Configuration["ConnectionStrings:VendorDb"] = string.Empty;
        }
    }
}

// With no configured or saved connection, start only the local setup surface.
// No Vendor persistence, Identity, migrations, or audit startup services are registered.
if (developmentSetupEnabled &&
    string.IsNullOrWhiteSpace(builder.Configuration["ConnectionStrings:VendorDb"]))
{
    builder.Services.AddAntiforgery(options =>
    {
        options.HeaderName = "X-CSRF-TOKEN";
        options.Cookie.Name = "Vendor.DevelopmentSetup.AntiForgery";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
    });
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy("vendor-development-setup", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    AutoReplenishment = true,
                    PermitLimit = 10,
                    QueueLimit = 0,
                    Window = TimeSpan.FromMinutes(1)
                }));
        // Full provisioning mutates the server (create/migrate/identity): a stricter
        // per-address window so a stuck client cannot hammer the seven-stage pipeline.
        options.AddPolicy("vendor-development-setup-provision", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    AutoReplenishment = true,
                    PermitLimit = 3,
                    QueueLimit = 0,
                    Window = TimeSpan.FromMinutes(1)
                }));
    });
    builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
    builder.Services.AddSingleton<VendorDevelopmentSetupBootstrapToken>();
    builder.Services.AddSingleton<VendorDevelopmentSetupChallenge>();
    builder.WebHost.UseUrls("https://localhost:5001");
    var setupApp = builder.Build();
    VendorDevelopmentDatabaseSetup.Map(setupApp, setupOnly: true);
    // The console challenge binds the anonymous-but-local setup surface to the real local
    // operator: the code lives only in this process console and is never served over HTTP.
    var challengeCode = setupApp.Services.GetRequiredService<VendorDevelopmentSetupChallenge>().Issue();
    Console.WriteLine();
    Console.WriteLine(VendorDevelopmentSetupChallenge.ConsoleHeader);
    Console.WriteLine("Setup challenge (fallback only; the browser opens automatically):");
    Console.WriteLine($"    {challengeCode}");
    Console.WriteLine("This code is shown only in this console and changes when the process restarts.");
    Console.WriteLine();
    // Auto-delivery without copy/paste: the operator's browser is opened by this process
    // with the challenge in the URL fragment. The fragment is never sent to the server in
    // an HTTP request, never logged, and the page strips it from the address bar on load;
    // the server still validates the same console challenge header as before. If the
    // browser cannot be opened, the console code above remains the manual fallback.
    setupApp.Lifetime.ApplicationStarted.Register(() =>
    {
        try
        {
            var setupUrl = $"https://localhost:5001/development/database-setup#setup={Uri.EscapeDataString(challengeCode)}";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setupUrl) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            // Best-effort convenience only; startup must never depend on a browser launch.
            Console.WriteLine($"Browser auto-open failed ({exception.GetType().Name}); open https://localhost:5001/development/database-setup manually.");
            Console.WriteLine("Enter the setup challenge printed above in the manual challenge field.");
        }
    });
    await setupApp.RunAsync();
    return;
}

// Run as a native Windows Service when launched by SCM; operator CLI commands remain console-only.
builder.Host.UseWindowsService(options => options.ServiceName = "Farano Vendor");

// Development fail-fast diagnostics (Issue #768, phase 1): without a Vendor database
// connection the host cannot start. The setup-only surface above only exists on Windows
// with DevelopmentSetup:Enabled; every other Development start must fail with an
// actionable message instead of a generic persistence error. No connection material is
// printed. This check never runs outside Development and never affects Staging/Production.
if (builder.Environment.IsDevelopment() &&
    string.IsNullOrWhiteSpace(builder.Configuration["ConnectionStrings:VendorDb"]))
{
    Console.Error.WriteLine("Vendor database connection is not configured for Development.");
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("The Development database setup form requires Windows. On this host, set the environment variable FARANO_VENDOR_ConnectionStrings__VendorDb (or the User Secrets key ConnectionStrings:VendorDb), then restart.");
    }
    else if (!developmentSetupEnabled)
    {
        Console.Error.WriteLine("Set the environment variable FARANO_VENDOR_ConnectionStrings__VendorDb (or the User Secrets key ConnectionStrings:VendorDb), or start with the Visual Studio Vendor.Host profile (DevelopmentSetup:Enabled=true) to use the setup form.");
    }
}

builder.Services.AddHealthChecks();
builder.Services.AddSingleton<VendorAuditCheckpointHealthState>();
builder.Services.AddVendorPersistence(builder.Configuration);
// Signing remains unavailable by default until an explicitly configured provider passes its startup checks.
// D-107 permits Windows CNG SoftwareProtected for central License/Provisioning; offline-revocation signing stays separate.
builder.Services.TryAddSingleton<ILicenseSigningProvider, UnavailableLicenseSigningProvider>();
builder.Services.TryAddSingleton<IProvisioningSigningProvider, UnavailableProvisioningSigningProvider>();
builder.Services.TryAddSingleton<IOfflineRevocationSigningProvider, UnavailableOfflineRevocationSigningProvider>();
builder.Services.TryAddSingleton<IOperationalCommandSigningProvider, UnavailableOperationalCommandSigningProvider>();

var pkcs11SigningEnabled = builder.Configuration.GetValue<bool>("Signing:Pkcs11:Enabled");
var cngSigningEnabled = builder.Configuration.GetValue<bool>("Signing:CertificateStore:Enabled");
if (pkcs11SigningEnabled && cngSigningEnabled)
{
    throw new InvalidOperationException(
        "Only one Vendor signing provider configuration (Signing:Pkcs11 or Signing:CertificateStore) may be enabled at startup.");
}

// Automatic Development signing infrastructure (SoftHSM2 + PKCS#11). Opt-in per launch profile, Development
// only, and never when an operator configured a signing provider explicitly (explicit configuration wins).
var developmentSigningOptions = builder.Configuration
    .GetSection(DevelopmentSigningOptions.SectionName)
    .Get<DevelopmentSigningOptions>() ?? new DevelopmentSigningOptions();
var developmentSigningActive = builder.Environment.IsDevelopment() &&
                               developmentSigningOptions.Enabled &&
                               !pkcs11SigningEnabled &&
                               !cngSigningEnabled;
DevelopmentSigningStatus? developmentSigningStatus = null;
DevelopmentSigningBootstrap? developmentSigningBootstrap = null;
Pkcs11SigningOptions? developmentSigningLiveOptions = null;
var developmentTrustedKeys = new Dictionary<string, string>(StringComparer.Ordinal);
DevelopmentSigningResult? developmentSigningStartupResult = null;
if (developmentSigningActive)
{
    developmentSigningOptions.Validate();
    var developmentSigningPaths = DevelopmentSigningPaths.Resolve(developmentSigningOptions);
    developmentSigningStatus = new DevelopmentSigningStatus(TimeProvider.System);
    var developmentSigningLogs = LoggerFactory.Create(logging => logging.AddSimpleConsole());
    developmentSigningBootstrap = new DevelopmentSigningBootstrap(
        developmentSigningOptions,
        developmentSigningPaths,
        DevelopmentSigningSecretStores.Create(developmentSigningPaths),
        OperatingSystem.IsWindows()
            ? new WindowsMsiSoftHsmInstaller(
                developmentSigningPaths,
                developmentSigningLogs.CreateLogger<WindowsMsiSoftHsmInstaller>())
            : new NoSoftHsmInstaller(developmentSigningLogs.CreateLogger<NoSoftHsmInstaller>()),
        developmentSigningStatus,
        developmentSigningLogs.CreateLogger<DevelopmentSigningBootstrap>());

    // Runs before the host is built so the public trust sets are complete when the stores are created.
    var developmentSigningOutcome = await developmentSigningBootstrap.EnsureAsync(
        allowInstall: true,
        CancellationToken.None);
    developmentSigningStartupResult = developmentSigningOutcome;
    IReadOnlyDictionary<string, string?>? developmentTrustConfiguration = null;
    DevelopmentSigningFailure? developmentTrustFailure = null;
    if (developmentSigningOutcome.Succeeded && developmentSigningOutcome.Options is not null)
    {
        try
        {
            developmentTrustConfiguration = DevelopmentSigningBootstrap.BuildTrustConfiguration(
                developmentSigningOutcome.PublicKeys,
                builder.Configuration);
        }
        catch (DevelopmentSigningTrustConflictException conflict)
        {
            developmentTrustFailure = new DevelopmentSigningFailure(
                "trust_conflict",
                $"در پیکربندی Trust برای شناسهٔ {conflict.KeyId} کلید عمومی متفاوتی وجود دارد؛ امضا برای جلوگیری از ناسازگاری غیرفعال ماند.");
            developmentSigningStatus.RecordFailure(developmentTrustFailure);
        }
        catch (DevelopmentSigningTrustRevokedException revoked)
        {
            developmentTrustFailure = new DevelopmentSigningFailure(
                "trust_key_revoked",
                $"کلید فعال {revoked.KeyId} در پیکربندی Trust لغو (Revoked) شده است؛ امضا غیرفعال ماند. با دستور rotate کلید جدید بسازید یا پیکربندی Trust را اصلاح کنید.");
            developmentSigningStatus.RecordFailure(developmentTrustFailure);
        }
    }

    if (developmentTrustConfiguration is not null && developmentSigningOutcome.Options is not null)
    {
        developmentSigningLiveOptions = developmentSigningOutcome.Options;
        builder.Configuration.AddInMemoryCollection(developmentTrustConfiguration);
        foreach (var publicKey in developmentSigningOutcome.PublicKeys)
        {
            // A revoked key is never "trusted" for recovery, even though its record stays in the trust stores.
            if (!DevelopmentSigningBootstrap.IsRevokedInConfiguration(builder.Configuration, publicKey))
            {
                developmentTrustedKeys[publicKey.KeyId] = publicKey.Sha256Fingerprint;
            }
        }
    }
    else
    {
        Console.Error.WriteLine(
            $"[Vendor signing] {(developmentTrustFailure ?? developmentSigningOutcome.Failure)?.Code}: {(developmentTrustFailure ?? developmentSigningOutcome.Failure)?.MessageFa}");

        // Fail closed: no usable options until the supervisor's recovery succeeds. Signing stays unavailable.
        developmentSigningLiveOptions = new Pkcs11SigningOptions
        {
            AssuranceLevel = "Software",
            TokenLabel = developmentSigningOptions.TokenLabel,
            LicenseKey = new Pkcs11SigningKeyOptions { KeyId = DevelopmentSigningBootstrap.KeyId(DevelopmentSigningBootstrap.LicensePurpose, 1) },
            ProvisioningKey = new Pkcs11SigningKeyOptions { KeyId = DevelopmentSigningBootstrap.KeyId(DevelopmentSigningBootstrap.ProvisioningPurpose, 1) },
            OfflineRevocationKey = new Pkcs11SigningKeyOptions { KeyId = DevelopmentSigningBootstrap.KeyId(DevelopmentSigningBootstrap.OfflineRevocationPurpose, 1) }
        };
    }

    pkcs11SigningEnabled = true;
}

// Automatic CNG signing: no hardware and no manual key ceremony. Explicit provider configuration wins.
string? automaticSigningError = null;
if (!pkcs11SigningEnabled && !cngSigningEnabled &&
    builder.Configuration.GetValue<bool>($"{WindowsCngAutomaticSigning.SectionName}:Enabled"))
{
    var automatic = OperatingSystem.IsWindows()
        ? WindowsCngAutomaticSigning.Provision(builder.Configuration, builder.Environment.IsDevelopment())
        : new WindowsCngAutomaticSigning.Result(null, "امضای خودکار فقط روی Windows پشتیبانی می‌شود.");
    if (automatic.Configuration is not null)
    {
        builder.Configuration.AddInMemoryCollection(automatic.Configuration);
        cngSigningEnabled = true;
    }
    else
    {
        // Fail closed like every other signing problem: the panel stays usable, signing answers 503.
        automaticSigningError = automatic.Error;
    }
}

// PKCS#11 is opt-in and disabled by default. With no provisioned hardware HSM, Production
// remains on the unavailable providers and signing endpoints fail closed with HTTP 503.
if (pkcs11SigningEnabled)
{
    if (developmentSigningActive)
    {
        builder.Services.AddSingleton(developmentSigningOptions);
        builder.Services.AddSingleton(developmentSigningStatus!);
        builder.Services.AddSingleton(developmentSigningLiveOptions!);
        builder.Services.AddSingleton<IOptions<Pkcs11SigningOptions>>(Options.Create(developmentSigningLiveOptions!));
    }
    else
    {
        builder.Services.Configure<Pkcs11SigningOptions>(
            builder.Configuration.GetSection("Signing:Pkcs11"));
    }

    builder.Services.RemoveAll<ILicenseSigningProvider>();
    builder.Services.RemoveAll<IProvisioningSigningProvider>();
    builder.Services.RemoveAll<IOfflineRevocationSigningProvider>();
    builder.Services.AddSingleton<IPkcs11SigningModule, Pkcs11SigningModule>();
    builder.Services.AddScoped<ILicenseSigningProvider, Pkcs11LicenseSigningProvider>();
    builder.Services.AddScoped<IProvisioningSigningProvider, Pkcs11ProvisioningSigningProvider>();
    builder.Services.AddScoped<IOfflineRevocationSigningProvider, Pkcs11OfflineRevocationSigningProvider>();
    if (!string.IsNullOrWhiteSpace(builder.Configuration["Signing:Pkcs11:OperationalCommandKey:KeyId"]))
    {
        builder.Services.RemoveAll<IOperationalCommandSigningProvider>();
        builder.Services.AddScoped<IOperationalCommandSigningProvider, Pkcs11OperationalCommandSigningProvider>();
    }
    if (developmentSigningActive)
    {
        builder.Services.AddHostedService(provider => new DevelopmentSigningSupervisor(
            developmentSigningBootstrap!,
            provider.GetRequiredService<IPkcs11SigningModule>(),
            developmentSigningLiveOptions!,
            developmentSigningStatus!,
            developmentSigningOptions,
            developmentTrustedKeys,
            developmentSigningStartupResult,
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<ILogger<DevelopmentSigningSupervisor>>()));
    }
    else
    {
        builder.Services.AddHostedService<Pkcs11SigningAssuranceStartupService>();
    }

    builder.Services.AddHealthChecks().AddCheck<Pkcs11SigningHealthCheck>(
        "vendor-signing-provider",
        tags: new[] { "signing" });
}
else if (cngSigningEnabled)
{
    // D-107 SoftwareProtected signer: Windows CNG certificates with non-exportable MachineKey
    // private keys and purpose-separated license/provisioning credentials. Opt-in; configuration
    // on a non-Windows host fails fast at startup. D-168 (amending D-055 after documenting the
    // trade-off): when the optional dedicated OfflineRevocationKey is configured, offline-revocation
    // signing runs on the same software-backed path with its own certificate and its own independent
    // trust set; without it, revocation signing stays unavailable and fails closed as before.
    builder.Services.Configure<WindowsCngSigningOptions>(
        builder.Configuration.GetSection("Signing:CertificateStore"));
    builder.Services.RemoveAll<ILicenseSigningProvider>();
    builder.Services.RemoveAll<IProvisioningSigningProvider>();
    builder.Services.AddSingleton<IWindowsCngSigningModule, WindowsCngCertificateStoreSigningModule>();
    builder.Services.AddScoped<ILicenseSigningProvider, WindowsCngLicenseSigningProvider>();
    builder.Services.AddScoped<IProvisioningSigningProvider, WindowsCngProvisioningSigningProvider>();
    if (!string.IsNullOrWhiteSpace(builder.Configuration["Signing:CertificateStore:OperationalCommandKey:KeyId"]))
    {
        builder.Services.RemoveAll<IOperationalCommandSigningProvider>();
        builder.Services.AddScoped<IOperationalCommandSigningProvider, WindowsCngOperationalCommandSigningProvider>();
    }
    if (!string.IsNullOrWhiteSpace(builder.Configuration["Signing:CertificateStore:OfflineRevocationKey:KeyId"]))
    {
        builder.Services.RemoveAll<IOfflineRevocationSigningProvider>();
        builder.Services.AddScoped<IOfflineRevocationSigningProvider, WindowsCngOfflineRevocationSigningProvider>();
    }
    builder.Services.AddHostedService<WindowsCngSigningAssuranceStartupService>();
    builder.Services.AddHealthChecks().AddCheck<WindowsCngSigningHealthCheck>(
        "vendor-signing-provider",
        tags: new[] { "signing" });
}
else
{
    builder.Services.AddHealthChecks().AddCheck(
        "vendor-signing-provider",
        () => HealthCheckResult.Unhealthy(
            "Vendor signing provider is not configured; signing operations fail closed until a provider is enabled."),
        tags: new[] { "signing" });
}

// Customer acknowledgement trust is supplied independently by deployment configuration.
// An empty key set fails closed; malformed configured keys prevent host startup.
builder.Services.AddSingleton(sp =>
{
    var configuredKeys = sp.GetRequiredService<IConfiguration>()
        .GetSection("ProvisioningAcknowledgementTrust:Keys")
        .Get<ProvisioningAcknowledgementTrustedKeyOptions[]>() ?? [];
    return new ProvisioningAcknowledgementTrustStore(configuredKeys);
});
// Vendor package-signing public keys are independently configured and contain no private material.
// An empty trust set blocks issuance; malformed or duplicate entries prevent host startup.
builder.Services.AddSingleton(sp =>
{
    var configuredKeys = sp.GetRequiredService<IConfiguration>()
        .GetSection("ProvisioningSigningTrust:Keys")
        .Get<ProvisioningPackageSigningTrustedKeyOptions[]>() ?? [];
    return new ProvisioningPackageSigningTrustStore(configuredKeys);
});
// License signing public keys are configured independently from the private KMS/HSM signer.
builder.Services.AddSingleton<LicenseSigningTrustStore>();
// Offline revocation uses a distinct public trust set; an empty set deliberately blocks issuance.
builder.Services.AddSingleton(sp =>
{
    var configuredKeys = sp.GetRequiredService<IConfiguration>()
        .GetSection("OfflineRevocationSigningTrust:Keys")
        .Get<OfflineRevocationSigningTrustedKeyOptions[]>() ?? [];
    return new OfflineRevocationSigningTrustStore(configuredKeys);
});
// Operational commands (D-131 / D-134) use an independent public trust set; empty blocks issuance & export.
builder.Services.AddSingleton(sp =>
{
    var configuredKeys = sp.GetRequiredService<IConfiguration>()
        .GetSection("OperationalCommandSigningTrust:Keys")
        .Get<OperationalCommandSigningTrustedKeyOptions[]>() ?? [];
    return new OperationalCommandSigningTrustStore(configuredKeys);
});
builder.Services.Configure<VendorOfflineRevocationOptions>(
    builder.Configuration.GetSection("OfflineRevocation"));
// License plans (initial values + ceilings for maxCompanies/maxUsers) are configuration, never
// literals in the license API; section "Licensing" overrides the seeded defaults.
builder.Services.Configure<VendorLicensingOptions>(
    builder.Configuration.GetSection(VendorLicensingOptions.SectionName));
// Company-bound provisioning (schema v5) is prepared but disabled: the Customer cannot yet verify or
// apply it. The gate needs the (default-off) flag AND the code-level Customer-readiness interlock.
builder.Services.AddSingleton(VendorProvisioningCompanyReferenceGate.FromConfiguration(builder.Configuration));
builder.Services.AddScoped<VendorProvisioningLicenseResolver>();
builder.Services.AddScoped<VendorLicenseEnvelopeFactory>();
builder.Services.AddScoped<VendorLicenseIssuanceService>();
builder.Services.AddScoped<VendorPaymentVerificationService>();
builder.Services.AddScoped<VendorLicenseAmendmentIssuanceService>();
builder.Services.AddScoped<VendorLicenseAmendmentDeliveryService>();
builder.Services.AddScoped<VendorProvisioningIssuanceService>();
builder.Services.AddScoped<VendorOfflineRevocationSnapshotFactory>();
builder.Services.AddScoped<VendorActivationBundleAssembler>();
builder.Services.AddScoped<VendorOfflineRevocationIssuanceService>();
builder.Services.AddScoped<VendorOperationalCommandEnvelopeFactory>();
builder.Services.AddScoped<VendorOperationalCommandIssuanceService>();
builder.Services.AddScoped<VendorOperationalCommandAcknowledgementService>();
builder.Services.AddScoped<VendorInstallationRegistrationService>();
builder.Services.Configure<VendorEmailOptions>(builder.Configuration.GetSection("Email"));
builder.Services.AddSingleton<VendorSmtpManagementService>();
builder.Services.TryAddSingleton<IVendorEmailSender, DatabaseAwareVendorEmailSender>();
builder.Services.AddSingleton<VendorAccountLockoutMonitor>();
builder.Services.AddScoped<VendorAccountLockoutService>();
builder.Services.AddScoped<VendorAdminSessionService>();
builder.Services.AddScoped<VendorGraphicalBootstrapService>();
builder.Services.AddScoped<VendorTotpAuthenticatorService>();
// SignInManager belongs to the ASP.NET Core host layer, not the persistence class library.
// Sign-in manager and token providers are host-layer Identity services; register them on the same IdentityBuilder.
new IdentityBuilder(typeof(VendorAdminUser), builder.Services)
    .AddSignInManager()
    .AddDefaultTokenProviders()
    .AddTokenProvider<VendorMultiTotpTokenProvider>(TokenOptions.DefaultAuthenticatorProvider);
var keyDirectory = builder.Configuration["DataProtection:KeysDirectory"];
if (builder.Environment.IsProduction() &&
    (string.IsNullOrWhiteSpace(keyDirectory) || !Path.IsPathFullyQualified(keyDirectory)))
{
    throw new InvalidOperationException(
        "Vendor Data Protection keys require a fully qualified persistent directory. Set FARANO_VENDOR_DataProtection__KeysDirectory.");
}

if (builder.Environment.IsProduction())
{
    var allowedHosts = builder.Configuration["AllowedHosts"];
    if (string.IsNullOrWhiteSpace(allowedHosts) || allowedHosts.Split(';').Any(host => host.Trim() == "*"))
    {
        throw new InvalidOperationException(
            "Vendor Production requires an explicit AllowedHosts list; wildcard host filtering is not permitted.");
    }
}

var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("Faranou.Vendor.ControlPlane");
if (!string.IsNullOrWhiteSpace(keyDirectory))
{
    var fullKeyDirectory = Path.GetFullPath(keyDirectory);
    Directory.CreateDirectory(fullKeyDirectory);
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(fullKeyDirectory));
}

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 128 * 1024;
});

builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddIdentityCookies();

builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, options =>
{
    options.Cookie.Name = "__Host-Faranou.Vendor.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.Path = "/";
    // 30-minute idle timeout with sliding renewal on authenticated activity (D-069 parity).
    VendorSessionPolicy.ConfigureApplicationCookie(options);
    options.Events.OnRedirectToLogin = context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});

builder.Services.Configure<SecurityStampValidatorOptions>(VendorSessionPolicy.ConfigureSecurityStampValidator);

builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, options =>
{
    options.Cookie.Name = "__Host-Faranou.Vendor.TwoFactor";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.Path = "/";
    options.ExpireTimeSpan = TimeSpan.FromMinutes(5);
    options.SlidingExpiration = false;
});

builder.Services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorRememberMeScheme, options =>
{
    options.Cookie.Name = "__Host-Faranou.Vendor.RememberMfa";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.Path = "/";
    options.ExpireTimeSpan = TimeSpan.FromMinutes(15);
    options.SlidingExpiration = false;
});

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = "__Host-Faranou.Vendor.AntiForgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.Path = "/";
});

builder.Services.AddHealthChecks();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    if (developmentSetupEnabled)
    {
        options.AddPolicy("vendor-development-setup", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    AutoReplenishment = true,
                    PermitLimit = 10,
                    QueueLimit = 0,
                    Window = TimeSpan.FromMinutes(1)
                }));
        options.AddPolicy("vendor-development-setup-provision", context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    AutoReplenishment = true,
                    PermitLimit = 3,
                    QueueLimit = 0,
                    Window = TimeSpan.FromMinutes(1)
                }));
    }
    options.AddPolicy("vendor-auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 30,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.AddPolicy("vendor-auth-attempt", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 5,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.AddPolicy("vendor-password-change", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 5,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.AddPolicy("vendor-bootstrap-read", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 30,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.AddPolicy("vendor-bootstrap-mutate", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 15,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.AddPolicy("vendor-recovery-attempt", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 5,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.AddPolicy("provisioning-acknowledgement", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 30,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
    // بازیابی اتصال دیتابیس پیش از ورود (Issue #1026): ۱۰ خواندن/آزمون و ۳ تغییر در دقیقه برای هر آدرس IP.
    options.AddPolicy(DatabaseRecoveryEndpoints.ReadRatePolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 10,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
    options.AddPolicy(DatabaseRecoveryEndpoints.MutateRatePolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                AutoReplenishment = true,
                PermitLimit = 3,
                QueueLimit = 0,
                Window = TimeSpan.FromMinutes(1)
            }));
});

// Identity options, stores, sign-in manager and token providers are registered once by AddVendorPersistence.

var passkeyServerDomain = builder.Configuration["IdentityPasskeys:ServerDomain"];
if (builder.Environment.IsProduction())
{
    if (string.IsNullOrWhiteSpace(passkeyServerDomain))
    {
        throw new InvalidOperationException(
            "Passkey relying-party domain is not configured. Set FARANO_VENDOR_IdentityPasskeys__ServerDomain.");
    }

    var allowedHosts = builder.Configuration["AllowedHosts"] ?? string.Empty;
    if (!allowedHosts.Split(';').Any(host =>
            string.Equals(host.Trim(), passkeyServerDomain, StringComparison.OrdinalIgnoreCase)))
    {
        throw new InvalidOperationException(
            "Vendor AllowedHosts must explicitly include the configured passkey relying-party domain.");
    }
}

builder.Services.Configure<IdentityPasskeyOptions>(options =>
{
    options.ServerDomain = passkeyServerDomain;
    options.ResidentKeyRequirement = "required";
    options.UserVerificationRequirement = "required";
});

builder.Services.AddScoped<IAuthorizationHandler, VendorAdminAccessHandler>();
builder.Services.AddScoped<IAuthorizationHandler, VendorPermissionAuthorizationHandler>();
builder.Services.AddScoped<IAuthorizationHandler, VendorResourcePermissionAuthorizationHandler>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IAuthorizationPolicyProvider, VendorPermissionPolicyProvider>();
builder.Services.AddScoped<IVendorResourceAccessEvaluator, VendorResourceAccessEvaluator>();
builder.Services.AddAuthorization(VendorAuthorizationPolicies.Configure);

VendorAuditCheckpointStartupGuard.EnsureConfigured(builder.Environment.IsProduction(), builder.Services);
if (builder.Environment.IsProduction())
{
    // The production adapter is registered by the deployment-specific provider integration.
    // Resolve it through the shared contract and verify/read+append the checkpoint before readiness.
    // Do not let a generic/test store registration shadow the production marker adapter.
    builder.Services.RemoveAll<IVendorAuditCheckpointStore>();
    builder.Services.AddScoped<IVendorAuditCheckpointStore>(
        services => services.GetRequiredService<IProductionVendorAuditCheckpointStore>());
    builder.Services.AddScoped<VendorAuditCheckpointService>();
    builder.Services.Configure<VendorAuditCheckpointOptions>(
        builder.Configuration.GetSection("AuditCheckpoint"));
    builder.Services.AddHostedService<VendorAuditCheckpointBackgroundService>();
    builder.Services.AddHealthChecks().AddCheck<VendorAuditCheckpointHealthCheck>(
        "vendor-audit-checkpoint",
        tags: new[] { "audit-checkpoint", "ready" });
}

builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<VendorDevelopmentSetupBootstrapToken>();
builder.Services.AddSingleton<VendorDevelopmentSetupChallenge>();

// بازیابی اتصال دیتابیس (Issue #1026): وقتی دیتابیس در دسترس نیست checkpoint به تأخیر می‌افتد، اما تغییر تمامیت زنجیره fail-closed می‌ماند.
builder.Services.AddSingleton<DatabaseRecoveryAuditAdmissionState>();
builder.Services.AddHostedService<DatabaseRecoveryAuditCheckpointStartupService>();
if (builder.Environment.IsProduction())
{
    builder.Services.AddHostedService<DatabaseRecoveryAuditCheckpointRetryService>();
}

// D-129: schema-update policy (Development asks for confirmation, Production/Staging update automatically).
builder.Services.AddSingleton(serviceProvider => VendorSchemaUpdateOptions.Resolve(
    serviceProvider.GetRequiredService<IConfiguration>(),
    serviceProvider.GetRequiredService<IHostEnvironment>()));
builder.Services.AddSingleton<VendorSchemaService>();
// بازیابی اتصال دیتابیس (Issue #1026): Auto در دسترس بودن دیتابیس همان کار قبلی را می‌کند؛ در Unavailable فرایند متوقف نمی‌شود.
builder.Services.AddHostedService(provider => new DatabaseRecoverySchemaStartupService(
    provider.GetRequiredService<VendorSchemaService>(),
    provider.GetRequiredService<ILogger<DatabaseRecoverySchemaStartupService>>(),
    provider.GetRequiredService<DatabaseRecoveryAuditAdmissionState>()));

builder.Services.AddSingleton<VendorDatabaseRecoveryChallenge>();
builder.Services.AddSingleton<IDatabaseRecoveryStore>(serviceProvider => new DatabaseRecoveryStore(
    serviceProvider.GetRequiredService<IDataProtectionProvider>(),
    serviceProvider.GetRequiredService<IConfiguration>(),
    builder.Environment.WebRootPath,
    builder.Environment.ContentRootPath,
    serviceProvider.GetRequiredService<ILogger<DatabaseRecoveryStore>>()));
builder.Services.AddSingleton<IDatabaseRecoveryDiagnoser>(serviceProvider =>
    new DatabaseRecoveryDiagnoser(serviceProvider.GetRequiredService<IConfiguration>()));

var app = builder.Build();

// The customer software needs these public keys to accept what this panel signs. Only a real signing provider
// exports, so hosts with substituted providers (tests) never replace the file.
if (pkcs11SigningEnabled || cngSigningEnabled)
{
    Faranou.Vendor.Host.Signing.VendorTrustFileExport.Export(app.Configuration, app.Logger);
}

if (automaticSigningError is not null)
    app.Logger.LogError("automatic_signing_unavailable: {Reason}", automaticSigningError);

// کد بازیابی فقط یک‌بار و مستقیماً روی Console این فرایند چاپ می‌شود (نه در ILogger و نه در هیچ پاسخ HTTP).
app.Services.GetRequiredService<VendorDatabaseRecoveryChallenge>().PrintToConsoleOnce();

// The single unexpected-failure path: one correlation id per request, one stable contract body,
// one safe log line. Every other middleware and endpoint sits behind this boundary.
app.UseMiddleware<VendorSafeRequestExceptionMiddleware>();

if (developmentSetupEnabled)
{
    VendorDevelopmentDatabaseSetup.Map(app, setupOnly: false);
}


if (app.Environment.IsProduction())
{
    app.UseHsts();
}

app.UseRouting();

// The direct customer/installation status routes promise `Cache-Control: no-store` on EVERY
// response path, including the 401/403 answers the authentication and authorization middleware
// produces before any endpoint handler runs. Keyed to exactly these two POST routes so nothing
// else changes; the handlers re-assert the same value for their own response paths.
app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method))
    {
        // Endpoint routing treats a trailing slash as part of the same route
        // (`/status` == `/status/`), so the comparison runs on the trimmed path: otherwise a
        // pre-handler `401`/`403` for the trailing-slash variant would answer without the header.
        var statusPath = context.Request.Path.Value?.TrimEnd('/') ?? string.Empty;
        if ((statusPath.StartsWith("/api/vendor/customers/", StringComparison.OrdinalIgnoreCase) ||
             statusPath.StartsWith("/api/vendor/installations/", StringComparison.OrdinalIgnoreCase)) &&
            statusPath.EndsWith("/status", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Headers.CacheControl = "no-store";
        }
    }

    await next();
});

// The standalone Vendor UI is bundled into this Host at publish time. Serve only local
// assets; the login screen and compiled JS/CSS are intentionally public, while APIs remain
// protected by the endpoint authorization policy below.
app.UseDefaultFiles();
app.Use(async (context, next) =>
{
    // Vite emits content-hashed filenames under /assets; immutable caching avoids
    // repeat downloads while a new index.html immediately points to the latest bundle.
    if (context.Request.Path.StartsWithSegments("/assets") ||
        context.Request.Path.StartsWithSegments("/fonts"))
    {
        context.Response.Headers.CacheControl = "public,max-age=31536000,immutable";
    }
    else if (string.Equals(Path.GetFileName(context.Request.Path), "index.html", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.Headers.CacheControl = "no-store";
    }

    await next();
});
app.UseStaticFiles();
// بازیابی اتصال دیتابیس (Issue #1026): no-store روی همهٔ پاسخ‌ها (حتی ۴۲۹/۴۰۳) و جلوگیری از خواندن دیتابیس توسط اعتبارسنج کوکی نشست در مسیر پیش از ورود.
app.UseDatabaseRecoveryPreAuthenticationBoundary();
// Production audit-checkpoint admission gate runs BEFORE schema guard and cookie/session authentication so deferred or
// integrity-latched normal requests never touch business/Identity tables while recovery paths stay open.
app.UseDatabaseRecoveryAuditAdmission();
app.UseRateLimiter();
// D-129/D-135: answer with a clear 503 while the schema is behind the model, not a raw SQL exception. It comes
// before authentication because validating a session cookie already reads identity and session tables.
app.UseVendorSchemaGuard();
app.UseAuthentication();

// A newly bootstrapped administrator may establish an MFA session, but must not use
// management APIs until the initial password has been changed successfully.
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true &&
        context.Request.Path.StartsWithSegments("/api"))
    {
        var users = context.RequestServices.GetRequiredService<UserManager<VendorAdminUser>>();
        var user = await users.GetUserAsync(context.User);
        var path = context.Request.Path;
        var allowedDuringForcedPasswordChange =
            path.Equals("/api/auth/antiforgery", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/auth/me", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/auth/change-password", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/api/auth/logout", StringComparison.OrdinalIgnoreCase) ||
            (path.StartsWithSegments(DatabaseRecoveryEndpoints.BasePath, StringComparison.OrdinalIgnoreCase) &&
             !path.StartsWithSegments(DatabaseRecoveryEndpoints.BasePath + "/admin", StringComparison.OrdinalIgnoreCase));

        if (user is { IsEnabled: true, MustChangePassword: true } && !allowedDuringForcedPasswordChange)
        {
            var classification = ErrorCatalog.Resolve(ErrorCatalog.PasswordChangeRequired);
            var correlationId = ApiErrorResponses.GetOrCreateCorrelationId(context);
            await ApiErrorResponses.WriteProblemAsync(context, classification, correlationId);
            return;
        }
    }

    await next();
});
app.UseAuthorization();
app.UseAntiforgery();

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false
}).AllowAnonymous();
app.MapHealthChecks("/health/signing", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("signing"),
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var entries = report.Entries.ToDictionary(
            entry => entry.Key,
            entry => new
            {
                status = entry.Value.Status.ToString(),
                description = entry.Value.Description,
                data = entry.Value.Data
            });
        await JsonSerializer.SerializeAsync(
            context.Response.Body,
            new { status = report.Status.ToString(), entries },
            cancellationToken: context.RequestAborted);
    }
}).AllowAnonymous();
if (app.Environment.IsProduction())
{
    app.MapHealthChecks("/health/audit-checkpoint", new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("audit-checkpoint"),
        ResponseWriter = async (context, report) =>
        {
            context.Response.ContentType = "application/json; charset=utf-8";
            var entries = report.Entries.ToDictionary(
                entry => entry.Key,
                entry => new
                {
                    status = entry.Value.Status.ToString(),
                    description = entry.Value.Description
                });
            await JsonSerializer.SerializeAsync(
                context.Response.Body,
                new { status = report.Status.ToString(), entries },
                cancellationToken: context.RequestAborted);
        }
    }).AllowAnonymous();
}
app.MapVendorBootstrap();
app.MapVendorSchemaEndpoints();
app.MapDatabaseRecoveryEndpoints();
app.MapVendorAuthentication();
app.MapVendorTotpAuthenticators();
app.MapVendorPasskeyManagement();
app.MapVendorAdminSessionEndpoints();
app.MapVendorAccountRecovery();
app.MapVendorEmergencyRecoveryEndpoints();
app.MapVendorPasswordChange();
app.MapVendorAccountLockoutEndpoints();
app.MapVendorSmtpEndpoints();
app.MapVendorSecurityAuditEndpoints();
app.MapVendorSystemReadinessEndpoints();
app.MapVendorRoleManagement();
app.MapVendorBusinessEndpoints();
app.MapVendorLicenseSubsystemEndpoints();
app.MapVendorLifecycleReadinessEndpoints();
app.MapVendorCustomerSetupEndpoints();
app.MapVendorProvisioningEndpoints();
app.MapVendorApprovalEndpoints();
app.MapVendorSalesEndpoints();
app.MapVendorLicenseAmendmentEndpoints();
app.MapVendorOfflineRevocationEndpoints();
app.MapVendorActivationBundleEndpoints();
app.MapVendorOperationalCommandEndpoints();
app.MapVendorInstallationRegistrationEndpoints();
app.MapVendorMetricsEndpoints();
app.MapFallback(async context =>
{
    var path = context.Request.Path.Value ?? "/";
    if ((!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)) ||
        path.StartsWith("/api", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("/health", StringComparison.OrdinalIgnoreCase) ||
        Path.HasExtension(path))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    var webRoot = app.Environment.WebRootPath ??
        Path.Combine(app.Environment.ContentRootPath, "wwwroot");
    var indexPath = Path.Combine(webRoot, "index.html");
    if (!File.Exists(indexPath))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    context.Response.ContentType = "text/html; charset=utf-8";
    context.Response.Headers.CacheControl = "no-store";
    await context.Response.SendFileAsync(indexPath);
}).AllowAnonymous();

// Local F5 convenience: the Visual Studio launch profile (and only it) sets
// DevelopmentSetup:OpenBrowser, so a configured Development run opens the app root
// like the setup-only mode does. launchBrowser stays off in launchSettings.json so the
// setup-only mode is not opened without its console challenge. Tests, services and
// production never set this flag, and a failed launch never affects startup.
if (developmentSetupEnabled && app.Configuration.GetValue<bool>("DevelopmentSetup:OpenBrowser"))
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        const string appUrl = "https://localhost:5001/";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(appUrl) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            Console.WriteLine($"Browser auto-open failed ({exception.GetType().Name}); open {appUrl} manually.");
        }
    });
}

app.Run();

public partial class Program
{
    /// <summary>
    /// Development: the migration connection saved by the local setup (separate Credential Manager entry) fills
    /// <c>ConnectionStrings:VendorMigrationDb</c> unless configuration already defines it, so pending migrations are
    /// applied through the DDL-capable identity while runtime keeps its least-privilege login.
    /// </summary>
    /// <summary>
    /// A saved migration connection is only injected when it targets the very server and database of the runtime connection:
    /// after the runtime connection is replaced to point elsewhere, a stale migration connection must never be applied.
    /// </summary>
    internal static bool TargetsSameDatabase(string? runtimeConnection, string migrationConnection)
    {
        try
        {
            var runtime = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(runtimeConnection ?? string.Empty);
            var migration = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(migrationConnection);
            return !string.IsNullOrWhiteSpace(runtime.DataSource) &&
                   string.Equals(runtime.DataSource, migration.DataSource, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(runtime.InitialCatalog, migration.InitialCatalog, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void LoadSavedMigrationConnection(IConfigurationBuilder configuration, IConfiguration current)
    {
        if (!string.IsNullOrWhiteSpace(current[VendorSchemaUpdateOptions.MigrationConnectionKey]))
        {
            return;
        }

        var saved = VendorDevelopmentDatabaseSetup.ReadSavedMigrationConnection();
        if (!string.IsNullOrWhiteSpace(saved) && TargetsSameDatabase(current["ConnectionStrings:VendorDb"], saved))
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [VendorSchemaUpdateOptions.MigrationConnectionKey] = saved
            });
        }
    }
}
