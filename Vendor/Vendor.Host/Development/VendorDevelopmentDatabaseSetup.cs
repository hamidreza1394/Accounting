using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host;

internal static class VendorDevelopmentDatabaseSetup
{
    private const string CredentialTarget = "Faranou.Vendor.Development.VendorDb";
    private const string MigrationCredentialTarget = "Faranou.Vendor.Development.VendorMigrationDb";
    private const string HtmlResource = "Faranou.Vendor.Host.Development.StaticFiles.index.html";
    private const string CssResource = "Faranou.Vendor.Host.Development.StaticFiles.setup.css";
    private const string JsResource = "Faranou.Vendor.Host.Development.StaticFiles.setup.js";
    private const string SetupStateJsResource = "Faranou.Vendor.Host.Development.StaticFiles.setup-state.mjs";
    private static bool _loadedFromCredentialManager;
    private static bool _explicitConfiguration;

    public static void SetConfigurationSource(bool hasExplicitConfiguration) =>
        _explicitConfiguration = hasExplicitConfiguration;

    /// <summary>Persists the validated runtime connection for the next Host run (setup flow).</summary>
    internal static void WriteSavedConnection(string connectionString) =>
        WindowsCredential.Write(CredentialTarget, connectionString);

    /// <summary>Persists the verified, DDL-capable migration connection (separate from the runtime one).</summary>
    internal static void WriteSavedMigrationConnection(string connectionString) =>
        WindowsCredential.Write(MigrationCredentialTarget, connectionString);

    /// <summary>The saved migration connection of the current Windows user, or null (non-Windows, none saved).</summary>
    public static string? ReadSavedMigrationConnection() =>
        OperatingSystem.IsWindows() ? WindowsCredential.Read(MigrationCredentialTarget) : null;

    /// <summary>
    /// Existing Development installs saved only the least-privilege runtime connection. When such a database has pending
    /// migrations, the runtime login cannot apply them. Returns true so the host starts the local setup surface once, where
    /// the operator supplies the admin identity a single time and the migration identity is created and saved automatically.
    /// Any failure to read the state returns false: normal startup then reports the problem through the schema guard.
    /// </summary>
    internal static async Task<bool> RequiresMigrationAccessRepairAsync(string runtimeConnectionString, CancellationToken cancellationToken)
    {
        try
        {
            var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<Faranou.Vendor.Persistence.VendorDbContext>();
            options.UseSqlServer(
                new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(runtimeConnectionString) { Pooling = false, ConnectTimeout = 10 }.ConnectionString,
                sql => sql.MigrationsAssembly(typeof(Faranou.Vendor.Persistence.VendorDbContext).Assembly.FullName));
            await using var context = new Faranou.Vendor.Persistence.VendorDbContext(options.Options);
            return (await context.Database.GetPendingMigrationsAsync(cancellationToken)).Any();
        }
        catch (Exception exception) when (exception is Microsoft.Data.SqlClient.SqlException or InvalidOperationException or TimeoutException)
        {
            return false;
        }
    }

    public static string? ReadSavedConnection()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var value = WindowsCredential.Read(CredentialTarget);
        _loadedFromCredentialManager = !string.IsNullOrWhiteSpace(value);
        return value;
    }

    public static void Map(WebApplication app, bool setupOnly)
    {
        app.Use(async (context, next) =>
        {
            if (setupOnly || IsSetupRequest(context.Request.Path))
            {
                // Loopback peer and a loopback Host name: a public tunnel or DNS-rebinding
                // name reaching the local port is rejected before any setup endpoint runs.
                if (!IsLoopback(context) || !IsLoopbackHostName(context.Request.Host.Host))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["Pragma"] = "no-cache";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["X-Frame-Options"] = "DENY";
                context.Response.Headers["Content-Security-Policy"] =
                    "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
            }

            await next();
        });

        if (setupOnly)
        {
            app.UseRouting();
            app.UseRateLimiter();
        }

        if (setupOnly)
        {
            app.MapGet("/", () => Results.Redirect("/development/database-setup"));
        }

        // In setup-only mode no Vendor identity exists yet, so the local surface is anonymous.
        // Next to the full application every setup endpoint keeps the Vendor fallback policy
        // (MFA administrator), so a local non-browser process cannot repoint the database.
        TBuilder Access<TBuilder>(TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
            setupOnly ? endpoint.AllowAnonymous() : endpoint;

        Access(app.MapGet("/development/database-setup", () => EmbeddedFile(HtmlResource, "text/html; charset=utf-8")));
        Access(app.MapGet("/development/database-setup.css", () => EmbeddedFile(CssResource, "text/css; charset=utf-8")));
        Access(app.MapGet("/development/database-setup.js", () => EmbeddedFile(JsResource, "text/javascript; charset=utf-8")));
        // The module the page imports must be served under the specifier setup.js uses;
        // the old setup-state.mjs path stays as an alias so nothing bookmarked breaks.
        Access(app.MapGet("/development/database-setup-state.mjs", () => EmbeddedFile(SetupStateJsResource, "text/javascript; charset=utf-8")));
        Access(app.MapGet("/development/setup-state.mjs", () => EmbeddedFile(SetupStateJsResource, "text/javascript; charset=utf-8")));

        Access(app.MapGet("/api/development/database-setup/antiforgery",
            (IAntiforgery antiforgery, HttpContext context) =>
            {
                var tokens = antiforgery.GetAndStoreTokens(context);
                return Results.Json(new { requestToken = tokens.RequestToken });
            }));

        Access(app.MapGet("/api/development/database-setup/status", (
            IConfiguration configuration,
            VendorDevelopmentSetupChallenge challenge) =>
        {
            var source = GetSource(configuration);
            return Results.Json(new
            {
                source,
                canSave = source is "none" or "windowsCredentialManager",
                savedInWindowsCredentialManager = WindowsCredential.Exists(CredentialTarget),
                setupOnly,
                // Boolean only: whether this process currently holds an unexpired setup
                // challenge. The challenge value itself is never served over HTTP.
                challengeActive = challenge.IsActive()
            });
        }));

        Access(app.MapPost("/api/development/database-setup/test", async (
            HttpContext context,
            IAntiforgery antiforgery,
            IConfiguration configuration,
            ILoggerFactory loggerFactory,
            SetupRequest request) =>
        {
            if (!await IsAuthorizedMutationAsync(context, antiforgery, setupOnly))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (!VendorDevelopmentDatabaseSafety.VendorSqlServerTarget.IsAllowed(
                    request.Server, GetAllowedSqlHosts(configuration), out var targetError))
            {
                return Results.BadRequest(new { success = false, message = targetError, errorCode = "InvalidTarget" });
            }

            var result = await TestConnectionAsync(request, context.RequestAborted);
            if (result.Success)
            {
                return Results.Json(new
                {
                    success = true,
                    message = result.SafeMessage,
                    errorCode = (string?)null,
                    databaseExists = result.DatabaseExists,
                    trackingId = (string?)null
                });
            }

            var trackingId = NewTrackingId();
            CreateLogger(loggerFactory).LogWarning(
                "Vendor development setup connection test failed. TrackingId={TrackingId} ErrorCode={ErrorCode} Diagnostic={Diagnostic}",
                trackingId, result.ErrorCode, result.Diagnostic);
            return Results.BadRequest(new
            {
                success = false,
                message = result.SafeMessage,
                errorCode = result.ErrorCode,
                databaseExists = result.DatabaseExists,
                trackingId
            });
        }).RequireRateLimiting("vendor-development-setup"));

        Access(app.MapPost("/api/development/database-setup/save", async (
            HttpContext context,
            IAntiforgery antiforgery,
            IConfiguration configuration,
            ILoggerFactory loggerFactory,
            SetupRequest request) =>
        {
            if (!await IsAuthorizedMutationAsync(context, antiforgery, setupOnly))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (GetSource(configuration) is not ("none" or "windowsCredentialManager"))
            {
                return Results.Conflict(new { message = "تنظیم از پیکربندی محیط می‌آید؛ ابتدا همان منبع را تغییر دهید." });
            }

            if (!VendorDevelopmentDatabaseSafety.VendorSqlServerTarget.IsAllowed(
                    request.Server, GetAllowedSqlHosts(configuration), out var saveTargetError))
            {
                return Results.BadRequest(new { success = false, message = saveTargetError, errorCode = "InvalidTarget" });
            }

            var result = await TestConnectionAsync(request, context.RequestAborted);
            if (!result.Success)
            {
                var trackingId = NewTrackingId();
                CreateLogger(loggerFactory).LogWarning(
                    "Vendor development setup save test failed. TrackingId={TrackingId} ErrorCode={ErrorCode} Diagnostic={Diagnostic}",
                    trackingId, result.ErrorCode, result.Diagnostic);
                return Results.BadRequest(new
                {
                    success = false,
                    message = result.SafeMessage,
                    errorCode = result.ErrorCode,
                    trackingId
                });
            }

            // A connection to a database that does not exist yet must never be persisted as
            // the runtime connection: connectivity can be proven against the server while the
            // Vendor database still has to be created by the provisioning step.
            if (!result.DatabaseExists)
            {
                var trackingId = NewTrackingId();
                CreateLogger(loggerFactory).LogWarning(
                    "Vendor development setup save refused: target database is missing. TrackingId={TrackingId}",
                    trackingId);
                return Results.BadRequest(new
                {
                    success = false,
                    message = "اتصال به سرور برقرار است، اما دیتابیس Vendor هنوز وجود ندارد؛ ابتدا «راه‌اندازی کامل» را اجرا کنید.",
                    errorCode = "DatabaseMissing",
                    trackingId
                });
            }

            // The saved connection becomes the permanent runtime connection, so a
            // provisioning (administrative) identity must never be stored as-is: refuse
            // sysadmin / db_owner identities instead of silently persisting them.
            if (await IsPrivilegedIdentityAsync(result.ConnectionString!, request.Database.Trim(), context.RequestAborted))
            {
                var trackingId = NewTrackingId();
                CreateLogger(loggerFactory).LogWarning(
                    "Vendor development setup save refused a privileged identity. TrackingId={TrackingId}",
                    trackingId);
                return Results.BadRequest(new
                {
                    success = false,
                    message = "این هویت دسترسی مدیریتی (sysadmin یا db_owner) روی SQL Server دارد و نمی‌توان آن را به‌عنوان اتصال Runtime ذخیره کرد؛ ابتدا با «راه‌اندازی کامل» هویت کم‌اختیار Runtime را آماده کنید.",
                    errorCode = "AdminIdentityNotAllowed",
                    trackingId
                });
            }

            try
            {
                WindowsCredential.Write(CredentialTarget, result.ConnectionString!);
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                // The exception carries only the Win32 error; never log the connection string itself.
                CreateLogger(loggerFactory).LogError(exception, "Saving the Vendor development connection to Windows Credential Manager failed.");
                return Results.Problem(
                    statusCode: StatusCodes.Status500InternalServerError,
                    title: "ذخیره در Windows Credential Manager انجام نشد.");
            }

            return Results.Json(new
            {
                success = true,
                message = "اتصال تأیید و برای کاربر فعلی ذخیره شد. برای اعمال آن، Vendor را دوباره اجرا کنید."
            });
        }).RequireRateLimiting("vendor-development-setup"));

        Access(app.MapDelete("/api/development/database-setup/saved", async (
            HttpContext context,
            IAntiforgery antiforgery,
            IConfiguration configuration,
            ILoggerFactory loggerFactory) =>
        {
            if (!await IsAuthorizedMutationAsync(context, antiforgery, setupOnly))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (GetSource(configuration) is not ("none" or "windowsCredentialManager"))
            {
                return Results.Conflict(new { message = "تنظیم از پیکربندی محیط می‌آید و از این صفحه قابل حذف نیست." });
            }

            try
            {
                WindowsCredential.Delete(CredentialTarget);
                // The migration connection belongs to the saved runtime connection's database: remove both together.
                WindowsCredential.Delete(MigrationCredentialTarget);
            }
            catch (Win32Exception exception)
            {
                CreateLogger(loggerFactory).LogError(exception, "Deleting the saved Vendor development connection from Windows Credential Manager failed.");
                return Results.Problem(
                    statusCode: StatusCodes.Status500InternalServerError,
                    title: "حذف تنظیم ذخیره‌شده انجام نشد.");
            }

            return Results.Json(new { success = true, message = "تنظیم ذخیره‌شده حذف شد. برای اعمال، Vendor را دوباره اجرا کنید." });
        }).RequireRateLimiting("vendor-development-setup"));

        // One-time bootstrap token for the provisioning mutation. Issuing it grants nothing
        // by itself: the token is only consumed when the request ALSO carries the process
        // console challenge, the loopback/origin/antiforgery guards and the rate limit.
        Access(app.MapGet("/api/development/database-setup/provision-token", (HttpContext context) =>
        {
            var issued = context.RequestServices.GetRequiredService<VendorDevelopmentSetupBootstrapToken>()
                .Issue();
            context.Response.Cookies.Append(VendorDevelopmentSetupBootstrapToken.CookieName, issued.CookieValue, new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                IsEssential = true,
                MaxAge = TimeSpan.FromMinutes(15)
            });
            return Results.Json(new { token = issued.Token });
        }).RequireRateLimiting("vendor-development-setup"));

        // Read-only server/database inspection for the full provisioning flow (stages 1-3).
        Access(app.MapPost("/api/development/database-setup/inspect", async (
            HttpContext context,
            IAntiforgery antiforgery,
            IConfiguration configuration,
            ILoggerFactory loggerFactory,
            ProvisionRequest request) =>
        {
            if (!await IsAuthorizedMutationAsync(context, antiforgery, setupOnly))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var outcome = await VendorDevelopmentDatabaseProvisioning.InspectAsync(
                request,
                loggerFactory.CreateLogger("Faranou.Vendor.Host.DevelopmentDatabaseProvisioning"),
                GetAllowedSqlHosts(configuration),
                context.RequestAborted);
            var inspectTrackingId = outcome.Success ? null : NewTrackingId();
            if (inspectTrackingId is not null)
            {
                CreateLogger(loggerFactory).LogWarning(
                    "Vendor development setup inspection failed. TrackingId={TrackingId}",
                    inspectTrackingId);
            }

            return Results.Json(new
            {
                success = outcome.Success,
                stages = outcome.StageResults.Select(stage => new { key = stage.Key, state = stage.State, message = stage.Message }),
                serverVersion = outcome.ServerVersion,
                databaseExists = outcome.DatabaseExists,
                userTableCount = outcome.UserTableCount,
                historyTableExists = outcome.HistoryTableExists,
                ownershipMarkerValid = outcome.OwnershipMarkerValid,
                runtimeLoginExists = outcome.RuntimeLoginExists,
                appliedMigrationsCount = outcome.AppliedMigrationsCount,
                pendingMigrationsCount = outcome.PendingMigrationsCount,
                message = outcome.Message,
                trackingId = inspectTrackingId
            });
        }).RequireRateLimiting("vendor-development-setup"));

        // Full seven-stage provisioning: create, migrate, runtime identity, verify, save.
        // The bootstrap token is single-use and paired with its strict cookie; replays and
        // reuse fail closed, and neither it nor the console challenge alone is sufficient.
        Access(app.MapPost("/api/development/database-setup/provision", async (
            HttpContext context,
            IAntiforgery antiforgery,
            IConfiguration configuration,
            ILoggerFactory loggerFactory,
            ProvisionRequest request) =>
        {
            if (!await IsAuthorizedMutationAsync(context, antiforgery, setupOnly))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var bootstrapToken = context.Request.Headers[VendorDevelopmentSetupBootstrapToken.HeaderName].ToString();
            var bootstrapCookie = context.Request.Cookies[VendorDevelopmentSetupBootstrapToken.CookieName];
            if (!context.RequestServices.GetRequiredService<VendorDevelopmentSetupBootstrapToken>()
                .TryConsume(
                    string.IsNullOrWhiteSpace(bootstrapToken) ? null : bootstrapToken,
                    string.IsNullOrWhiteSpace(bootstrapCookie) ? null : bootstrapCookie))
            {
                return Results.Json(
                    new { success = false, message = "نشست راه‌اندازی معتبر نیست؛ صفحه را دوباره باز کنید و یک‌بار دیگر تلاش کنید." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            // Persisting the runtime connection stays under the same source guard as the
            // plain save endpoint; with an explicit environment/configuration source nothing
            // is saved and the operator is told so.
            var canSaveConnection = GetSource(configuration) is "none" or "windowsCredentialManager";
            var outcome = await VendorDevelopmentDatabaseProvisioning.RunAsync(
                request,
                loggerFactory.CreateLogger("Faranou.Vendor.Host.DevelopmentDatabaseProvisioning"),
                canSaveConnection,
                GetAllowedSqlHosts(configuration),
                context.RequestAborted,
                // With an explicit Environment/Configuration source nothing is persisted, so a generated migration
                // password would be lost: the operator then manages ConnectionStrings:VendorMigrationDb there.
                provisionMigrationIdentity: canSaveConnection);
            // A failed provisioning run must not look successful to HTTP clients. The
            // operation may have completed earlier stages, so callers should inspect the
            // returned stage details before deciding whether a retry is safe.
            var provisionTrackingId = outcome.Success ? null : NewTrackingId();
            if (provisionTrackingId is not null)
            {
                CreateLogger(loggerFactory).LogWarning(
                    "Vendor development setup provisioning failed. TrackingId={TrackingId}",
                    provisionTrackingId);
            }

            return Results.Json(new
            {
                success = outcome.Success,
                stages = outcome.StageResults.Select(stage => new { key = stage.Key, state = stage.State, message = stage.Message }),
                runtimeUsername = outcome.Success ? outcome.RuntimeUsername : null,
                generatedPassword = outcome.Success ? outcome.GeneratedPassword : null,
                savedToCredentialManager = outcome.Success && outcome.SavedToCredentialManager,
                message = outcome.Message,
                trackingId = provisionTrackingId
            }, statusCode: outcome.Success
                ? StatusCodes.Status200OK
                : StatusCodes.Status422UnprocessableEntity);
        }).RequireRateLimiting("vendor-development-setup-provision"));

        if (setupOnly)
        {
            app.MapFallback(() => Results.Redirect("/development/database-setup"));
        }
    }

    private static ILogger CreateLogger(ILoggerFactory loggerFactory) =>
        loggerFactory.CreateLogger("Faranou.Vendor.Host.DevelopmentDatabaseSetup");

    /// <summary>
    /// Owner-controlled extension of the local SQL target allow-list: FARANO_VENDOR_Development__Provisioning__AllowedSqlHosts
    /// (environment) or Faranou:Development:Provisioning:AllowedSqlHosts (configuration) lists
    /// additional host names the Development setup page may target, e.g. an approved remote
    /// staging host. Nothing is hardcoded for a specific machine; wildcard entries never match.
    /// </summary>
    private static string[] GetAllowedSqlHosts(IConfiguration configuration)
    {
        var raw = Environment.GetEnvironmentVariable("FARANO_VENDOR_Development__Provisioning__AllowedSqlHosts")
            ?? configuration["Faranou:Development:Provisioning:AllowedSqlHosts"];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static string GetSource(IConfiguration configuration)
    {
        if (_explicitConfiguration)
        {
            return Environment.GetEnvironmentVariable("FARANO_VENDOR_ConnectionStrings__VendorDb") is not null
                ? "environment"
                : "configuration";
        }

        return _loadedFromCredentialManager || WindowsCredential.Exists(CredentialTarget)
            ? "windowsCredentialManager"
            : "none";
    }

    private static IResult EmbeddedFile(string resourceName, string contentType)
    {
        var stream = typeof(VendorDevelopmentDatabaseSetup).Assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return Results.NotFound();
        }

        return Results.Stream(stream, contentType, enableRangeProcessing: false);
    }

    private static bool IsSetupRequest(PathString path) =>
        path.Value?.StartsWith("/development/database-setup", StringComparison.OrdinalIgnoreCase) == true ||
        path.StartsWithSegments("/api/development/database-setup");

    /// <summary>
    /// Setup-only operator binding: the Host process prints a per-process challenge code on
    /// its own console at startup; every mutating call must present it. In full-app mode the
    /// endpoints already sit behind the Vendor admin policy, so the challenge is skipped.
    /// </summary>
    private static bool IsOperatorChallengeValid(HttpContext context, bool setupOnly)
    {
        if (!setupOnly)
        {
            return true;
        }

        var challenge = context.RequestServices.GetRequiredService<VendorDevelopmentSetupChallenge>();
        return challenge.TryValidate(context.Request.Headers[VendorDevelopmentSetupChallenge.HeaderName].ToString());
    }

    private static bool IsLoopbackHostName(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    private static bool IsLoopback(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address);

    private static async Task<bool> IsAuthorizedMutationAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        bool setupOnly = false)
    {
        if (!IsOperatorChallengeValid(context, setupOnly) || !IsLoopback(context) ||
            !context.Request.Headers.TryGetValue("Origin", out var originValues) ||
            !Uri.TryCreate(originValues.ToString(), UriKind.Absolute, out var origin) ||
            !string.Equals(origin.Scheme, context.Request.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(origin.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Short correlation id for a failed setup operation. It is returned to the operator
    /// and written to the server log so a support report can be matched with the exact
    /// failure; it carries no user data and no secret.
    /// </summary>
    private static string NewTrackingId() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();

    /// <summary>
    /// Proves whether the tested identity carries administrative power (server sysadmin,
    /// or db_owner of the target database when it exists). Such an identity must never be
    /// persisted as the permanent runtime connection; provisioning creates a dedicated
    /// least-privilege runtime identity instead. Fail-closed: any check failure refuses.
    /// </summary>
    private static async Task<bool> IsPrivilegedIdentityAsync(
        string targetConnectionString,
        string database,
        CancellationToken cancellationToken)
    {
        try
        {
            var masterBuilder = new SqlConnectionStringBuilder(targetConnectionString)
            {
                InitialCatalog = "master"
            };
            await using var master = new SqlConnection(masterBuilder.ConnectionString);
            await master.OpenAsync(cancellationToken);

            await using (var sysadminCommand = master.CreateCommand())
            {
                sysadminCommand.CommandText = "SELECT IS_SRVROLEMEMBER('sysadmin')";
                if (IsMembershipTrue(await sysadminCommand.ExecuteScalarAsync(cancellationToken)))
                {
                    return true;
                }
            }

            await using (var databaseIdCommand = master.CreateCommand())
            {
                databaseIdCommand.CommandText = "SELECT DB_ID(@name)";
                databaseIdCommand.Parameters.Add(new SqlParameter("@name", System.Data.SqlDbType.NVarChar, 128) { Value = database });
                var databaseId = await databaseIdCommand.ExecuteScalarAsync(cancellationToken);
                if (databaseId is null or DBNull)
                {
                    // No target database yet: it cannot have an owner to check.
                    return false;
                }
            }

            var targetBuilder = new SqlConnectionStringBuilder(targetConnectionString)
            {
                InitialCatalog = database
            };
            await using var target = new SqlConnection(targetBuilder.ConnectionString);
            await target.OpenAsync(cancellationToken);
            await using var ownerCommand = target.CreateCommand();
            ownerCommand.CommandText = "SELECT IS_ROLEMEMBER('db_owner')";
            return IsMembershipTrue(await ownerCommand.ExecuteScalarAsync(cancellationToken));
        }
        catch (Exception exception) when (exception is SqlException or InvalidOperationException or TimeoutException)
        {
            // Cannot prove the identity is unprivileged: refuse the save.
            return true;
        }
    }

    private static bool IsMembershipTrue(object? membership) =>
        membership is 1 || string.Equals(membership as string, "1", StringComparison.Ordinal);

    /// <summary>
    /// Server-level connection string used by the connection test. It always targets the
    /// <c>master</c> catalog: a not-yet-created Vendor database must not make a valid
    /// server/login fail with error 4060. Parameters are assigned through
    /// <see cref="SqlConnectionStringBuilder"/>, never concatenated, so no input can inject
    /// connection-string keywords.
    /// </summary>
    internal static string BuildServerConnectionString(
        string server,
        string authentication,
        string? username,
        string? password,
        bool trustServerCertificate)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = server.Trim(),
            InitialCatalog = "master",
            IntegratedSecurity = string.Equals(authentication, "windows", StringComparison.Ordinal),
            Encrypt = true,
            TrustServerCertificate = trustServerCertificate,
            ConnectTimeout = 8,
            PersistSecurityInfo = false,
            ApplicationName = "Faranou Vendor Development Setup"
        };

        if (!builder.IntegratedSecurity)
        {
            builder.UserID = username?.Trim();
            builder.Password = password;
        }

        return builder.ConnectionString;
    }

    /// <summary>Pure outcome of the second connection-test phase.</summary>
    internal sealed record TargetProbeDecision(
        bool DatabaseExists,
        bool Success,
        string Message,
        string? ErrorCode,
        string? Diagnostic);

    /// <summary>
    /// Decides what the second phase reports from two facts: whether the target was visible in
    /// server metadata (<c>DB_ID</c>) and the SQL error number if opening it failed (null when it
    /// opened). Invisibility is common for the least-privilege Runtime identity, which
    /// provisioning grants <c>DENY VIEW ANY DATABASE</c>; it must never be confused with absence,
    /// otherwise /save would refuse the identity provisioning just created. Only a database that
    /// is both invisible and unopenable (4060 absent, 916 ownerless/inaccessible) is reported as
    /// not existing yet, which is the normal pre-provisioning state.
    /// </summary>
    internal static TargetProbeDecision DecideTargetProbe(bool visible, int? openErrorNumber)
    {
        if (openErrorNumber is null)
        {
            return new TargetProbeDecision(
                DatabaseExists: true,
                Success: true,
                Message: visible
                    ? "اتصال با موفقیت برقرار شد."
                    : "اتصال به دیتابیس برقرار شد (این هویت طبق اصل کم‌ترین دسترسی، دیتابیس را در فهرست سرور نمی‌بیند).",
                ErrorCode: null,
                Diagnostic: null);
        }

        if (!visible && openErrorNumber is 4060 or 916)
        {
            return new TargetProbeDecision(
                DatabaseExists: false,
                Success: true,
                Message: "اتصال به سرور و احراز هویت برقرار شد؛ دیتابیس هنوز وجود ندارد و با «راه‌اندازی کامل» ساخته می‌شود.",
                ErrorCode: null,
                Diagnostic: null);
        }

        var (code, message) = VendorDevelopmentDatabaseProvisioning.ClassifySqlError(openErrorNumber.Value);
        return new TargetProbeDecision(
            DatabaseExists: false,
            Success: false,
            Message: message,
            ErrorCode: code,
            Diagnostic: $"SqlException number={openErrorNumber} visible={visible}");
    }

    /// <summary>
    /// Maps a phase-2 decision to the connection-test result. Success decides pass/fail, not
    /// <see cref="TargetProbeDecision.DatabaseExists" />: a database that has not been created yet
    /// is a passing test with <c>DatabaseExists = false</c> (the normal pre-provisioning state).
    /// </summary>
    internal static ConnectionTestResult ToConnectionTestResult(TargetProbeDecision decision, string targetConnectionString) =>
        decision.Success
            ? ConnectionTestResult.Passed(targetConnectionString, decision.DatabaseExists, decision.Message)
            : ConnectionTestResult.Failed(decision.Message, decision.ErrorCode ?? "DatabaseNotAccessible", decision.Diagnostic);

    /// <summary>
    /// Connection test in two phases. Phase 1 connects to the server catalog (master) to
    /// prove the server is reachable and the credentials authenticate — connecting
    /// directly to the target database would fail with error 4060 on a fresh machine
    /// where the database does not exist yet, even with correct credentials. Phase 2
    /// reports whether the target database exists (and, when it does, that it can be
    /// opened). A missing database is a successful connectivity result, not a failure:
    /// provisioning creates it.
    /// </summary>
    private static async Task<ConnectionTestResult> TestConnectionAsync(
        SetupRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Authentication is not ("windows" or "sql") ||
            string.IsNullOrWhiteSpace(request.Server) ||
            request.Server.Length > 256 ||
            request.Username?.Length > 128 ||
            request.Password?.Length > 128)
        {
            return ConnectionTestResult.Failed("نام سرور، دیتابیس یا اطلاعات ورود معتبر نیست.", "InvalidInput");
        }

        if (!VendorDevelopmentDatabaseSafety.VendorDatabaseName.TryValidate(
                request.Database, out var database, out var databaseError))
        {
            return ConnectionTestResult.Failed(databaseError!, "InvalidInput");
        }

        if (!string.Equals(request.Authentication, "windows", StringComparison.Ordinal) &&
            (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrEmpty(request.Password)))
        {
            return ConnectionTestResult.Failed("برای ورود SQL نام کاربری و گذرواژه لازم است.", "InvalidInput");
        }

        var masterConnectionString = BuildServerConnectionString(
            request.Server,
            request.Authentication,
            request.Username,
            request.Password,
            request.TrustServerCertificate);
        var masterBuilder = new SqlConnectionStringBuilder(masterConnectionString);
        var targetConnectionString = new SqlConnectionStringBuilder(masterConnectionString)
        {
            InitialCatalog = database!
        }.ConnectionString;

        try
        {
            await using var connection = new SqlConnection(masterBuilder.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT DB_ID(@name)";
            command.Parameters.Add(new SqlParameter("@name", System.Data.SqlDbType.NVarChar, 128) { Value = database });
            var databaseId = await command.ExecuteScalarAsync(cancellationToken);
            var visible = databaseId is not null and not DBNull;

            // Opening the target is authoritative, not DB_ID: a least-privilege identity
            // (provisioning grants DENY VIEW ANY DATABASE) cannot see the database in server
            // metadata even when it can open it. The decision itself is a pure function so
            // every combination is unit-tested without a server.
            SqlException? openFailure = null;
            try
            {
                var targetBuilder = new SqlConnectionStringBuilder(masterBuilder.ConnectionString)
                {
                    InitialCatalog = database!
                };
                await using var target = new SqlConnection(targetBuilder.ConnectionString);
                await target.OpenAsync(cancellationToken);
                await using var nameCommand = target.CreateCommand();
                nameCommand.CommandText = "SELECT DB_NAME()";
                if (!string.Equals(
                        await nameCommand.ExecuteScalarAsync(cancellationToken) as string,
                        database,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return ConnectionTestResult.Failed(
                        "اتصال برقرار شد، اما دیتابیس انتخاب‌شده تأیید نشد.",
                        "DatabaseNotAccessible");
                }
            }
            catch (SqlException sqlException)
            {
                openFailure = sqlException;
            }

            return ToConnectionTestResult(DecideTargetProbe(visible, openFailure?.Number), targetConnectionString);
        }
        catch (Exception exception) when (exception is SqlException or TimeoutException or InvalidOperationException)
        {
            var (code, message) = VendorDevelopmentDatabaseProvisioning.ClassifySqlError(exception);
            return ConnectionTestResult.Failed(message, code, DescribeDiagnostic(exception));
        }
        catch (ArgumentException)
        {
            return ConnectionTestResult.Failed("اطلاعات اتصال معتبر نیست.", "InvalidInput");
        }
    }

    private sealed record SetupRequest(
        string Server,
        string Database,
        string Authentication,
        string? Username,
        string? Password,
        bool TrustServerCertificate);

    internal sealed record ConnectionTestResult(
        bool Success,
        string? ConnectionString,
        string SafeMessage,
        string? ErrorCode,
        bool DatabaseExists,
        string? Diagnostic)
    {
        public static ConnectionTestResult Passed(string connectionString, bool databaseExists, string message) =>
            new(true, connectionString, message, null, databaseExists, null);

        // Diagnostic is a fixed, non-sensitive shape (SQL error number/state or the
        // exception type name) so the server log can identify the real failure behind a
        // tracking id. Credentials, hosts, user names and the connection string never enter it.
        public static ConnectionTestResult Failed(string message, string errorCode, string? diagnostic = null) =>
            new(false, null, message, errorCode, false, diagnostic);
    }

    /// <summary>
    /// Non-sensitive shape of a failure for the operation log: the SQL error number and
    /// state (or the exception type) only. Exception messages can carry hosts, user names
    /// and connection details, so they are never included.
    /// </summary>
    private static string DescribeDiagnostic(Exception exception) => exception switch
    {
        SqlException sql => $"SqlException number={sql.Number} state={(sql.Errors.Count > 0 ? sql.Errors[0].State : 0)}",
        TimeoutException => "TimeoutException",
        _ => exception.GetType().Name
    };

    internal static class WindowsCredential
    {
        private const int ErrorNotFound = 1168;
        private const uint Generic = 1;
        private const uint LocalMachine = 2;
        private const uint MaximumBlobSize = 2560;

        public static bool Exists(string target)
        {
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }

            if (!CredRead(target, Generic, 0, out var credential))
            {
                return Marshal.GetLastWin32Error() != ErrorNotFound;
            }

            CredFree(credential);
            return true;
        }

        public static string? Read(string target)
        {
            if (!OperatingSystem.IsWindows() || !CredRead(target, Generic, 0, out var pointer))
            {
                return null;
            }

            try
            {
                var credential = Marshal.PtrToStructure<NativeCredential>(pointer);
                if (credential.CredentialBlobSize == 0 ||
                    credential.CredentialBlobSize > MaximumBlobSize ||
                    credential.CredentialBlob == IntPtr.Zero)
                {
                    return null;
                }

                return Marshal.PtrToStringUni(
                    credential.CredentialBlob,
                    checked((int)credential.CredentialBlobSize / sizeof(char)));
            }
            finally
            {
                CredFree(pointer);
            }
        }

        public static void Write(string target, string value)
        {
            var blob = Encoding.Unicode.GetBytes(value);
            if (blob.Length > MaximumBlobSize)
            {
                CryptographicOperations.ZeroMemory(blob);
                throw new InvalidOperationException("Credential data exceeds the Windows limit.");
            }

            var blobPointer = Marshal.AllocHGlobal(blob.Length);
            var targetPointer = Marshal.StringToHGlobalUni(target);
            var userPointer = Marshal.StringToHGlobalUni(Environment.UserName);
            try
            {
                Marshal.Copy(blob, 0, blobPointer, blob.Length);
                var credential = new NativeCredential
                {
                    Type = Generic,
                    TargetName = targetPointer,
                    CredentialBlobSize = (uint)blob.Length,
                    CredentialBlob = blobPointer,
                    Persist = LocalMachine,
                    UserName = userPointer
                };

                if (!CredWrite(ref credential, 0))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(blob);
                Marshal.FreeHGlobal(targetPointer);
                Marshal.FreeHGlobal(userPointer);
                for (var index = 0; index < blob.Length; index++)
                {
                    Marshal.WriteByte(blobPointer, index, 0);
                }

                Marshal.FreeHGlobal(blobPointer);
            }
        }

        public static void Delete(string target)
        {
            if (CredDelete(target, Generic, 0))
            {
                return;
            }

            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNotFound)
            {
                throw new Win32Exception(error);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NativeCredential
        {
            public uint Flags;
            public uint Type;
            public IntPtr TargetName;
            public IntPtr Comment;
            public long LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            public IntPtr TargetAlias;
            public IntPtr UserName;
        }

        [DllImport("Advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

        [DllImport("Advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CredWrite(ref NativeCredential credential, uint flags);

        [DllImport("Advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CredDelete(string target, uint type, uint flags);

        [DllImport("Advapi32.dll", SetLastError = false)]
        private static extern void CredFree(IntPtr buffer);
    }
}
