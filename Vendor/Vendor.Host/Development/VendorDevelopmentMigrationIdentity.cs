using System.Data;
using Microsoft.Data.SqlClient;

namespace Faranou.Vendor.Host;

/// <summary>
/// Dedicated, DDL-capable "migration" identity of the local Development setup. The runtime login stays
/// least-privilege (<c>db_datareader</c> + <c>db_datawriter</c>); schema updates that arrive with a newer
/// build run through this separate identity (<c>ConnectionStrings:VendorMigrationDb</c>) so nobody has to
/// configure User Secrets, environment variables or SQL accounts by hand after every update.
/// The identity is scoped to the one Vendor database: <c>db_ddladmin</c> + reader + writer, no server role,
/// no server permission, never <c>sysadmin</c>/<c>db_owner</c>. The setup (admin) credentials are never stored.
/// </summary>
internal static class VendorDevelopmentMigrationIdentity
{
    internal const string DefaultLoginName = "FaranouVendorMigrator";

    /// <summary>
    /// Deterministic (never random) login name dedicated to one target database, used by database recovery when the
    /// operator leaves MigrationUserName blank. Each database/installation gets its own login instead of sharing
    /// <see cref="DefaultLoginName"/> server-wide; reruns for the same database produce the exact same name.
    /// Never changes <see cref="TryResolveLoginName"/>'s compatibility default, and never relies on sharing with
    /// another installation's database. Format is ASCII letters/digits/underscore (starts with a letter,
    /// &lt;128 chars) and always passes <c>VendorRuntimeLoginName.TryValidate</c>.
    /// </summary>
    internal static string DeriveDatabaseScopedLoginName(string database)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        const string prefix = "FaranouVendorMigrator_";
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(database.Trim().ToLowerInvariant())))[..16].ToLowerInvariant();

        var stem = new System.Text.StringBuilder();
        foreach (var ch in database.Trim())
        {
            if (stem.Length >= 24) break;
            if (char.IsAsciiLetterOrDigit(ch)) stem.Append(ch);
        }

        if (stem.Length == 0) stem.Append("Db");
        return prefix + stem + "_" + hash;
    }

    // db_ddladmin lets the identity create/alter/drop objects in the database; the data roles let it
    // read and write __EFMigrationsHistory and perform data-fix steps that migrations contain.
    internal static readonly string[] DatabaseRoles = ["db_ddladmin", "db_datareader", "db_datawriter"];

    // Windows/permission failures that mean "this setup identity may not create logins".
    private const int PermissionDeniedError = 15247;
    private const int ObjectPermissionDeniedError = 229;

    internal sealed record Result(
        string ConnectionString,
        string Username,
        bool CreatedFreshLogin,
        bool UsesIntegratedSecurity,
        string Message);

    /// <summary>The operator-supplied or default login name, validated like the runtime login name.</summary>
    internal static bool TryResolveLoginName(
        string? requested,
        string runtimeUsername,
        out string loginName,
        out string? error)
    {
        loginName = string.IsNullOrWhiteSpace(requested) ? DefaultLoginName : requested.Trim();
        if (!VendorDevelopmentDatabaseSafety.VendorRuntimeLoginName.TryValidate(loginName, out error))
        {
            error = error?.Replace("Runtime", "Migration", StringComparison.Ordinal);
            return false;
        }

        if (string.Equals(loginName, runtimeUsername, StringComparison.OrdinalIgnoreCase))
        {
            error = "هویت Migration باید با هویت Runtime متفاوت باشد؛ Runtime نباید مجوز تغییر ساختار بگیرد.";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Ensures the migration identity and returns a verified connection string for it.
    /// A fresh login gets a generated password (or the supplied one); an existing login is reused only
    /// after a real connection proof with the supplied password, and its password is never changed.
    /// </summary>
    internal static async Task<Result> EnsureAsync(
        SqlConnectionStringBuilder setupBuilder,
        string database,
        string loginName,
        string? suppliedPassword,
        CancellationToken cancellationToken,
        string? savedConnectionString = null,
        string? explicitMigrationConnectionString = null)
    {
        var target = new SqlConnectionStringBuilder(setupBuilder.ConnectionString) { InitialCatalog = database, Pooling = false };
        // When an external explicit ConnectionStrings:VendorMigrationDb uses this SQL login on the SAME setup DataSource,
        // its configured password in this process cannot be updated by writing to the recovery store (explicit wins on restart).
        // Rotation of that login is still protected by UserID, while reuse of the explicit password (and fresh-login assignment
        // of that password) is bound to matching DataSource so an explicit credential is never sent to another SQL endpoint (#48).
        var (explicitLoginNeedsProtection, explicitLoginPassword) =
            ReadExplicitMigrationLoginProtection(explicitMigrationConnectionString, loginName, setupBuilder.DataSource);

        var loginExists = await ScalarAsync<int>(setupBuilder, cancellationToken, command =>
        {
            command.CommandText = "SELECT CAST(COUNT(*) AS int) FROM sys.server_principals WHERE name = @login AND type = 'S'";
            command.Parameters.Add(Param("@login", loginName));
        }) > 0;

        // This setup flow scopes its users/grants to the target Vendor database; the only cross-database check is a read-only
        // SID count over sys.database_principals of online user databases to prove exclusivity before a password rotation.

        var createdFresh = false;
        var rotatedExistingPassword = false;
        string? password = suppliedPassword;
        if (!loginExists)
        {
            if (explicitLoginNeedsProtection)
            {
                if (string.IsNullOrEmpty(explicitLoginPassword) ||
                    (!string.IsNullOrEmpty(password) && !string.Equals(password, explicitLoginPassword, StringComparison.Ordinal)))
                {
                    throw new VendorMigrationIdentityException(
                        $"ساخت Login تازه «{loginName}» با گذرواژه‌ای متفاوت از گذرواژهٔ ثبت‌شده در اتصال صریح VendorMigrationDb روی همین سرور سازگار نیست؛ پس از Restart اتصال صریح همچنان رمز خودش را انتخاب می‌کند و خراب می‌شود. ابتدا گذرواژهٔ VendorMigrationDb صریح و گذرواژهٔ این مرحله را یکسان و هم‌تراز کنید؛ پیش از ساخت Login متوقف شد و هیچ تغییری در SQL ایجاد نشد.");
                }

                password = explicitLoginPassword;
            }
            else
            {
                password = string.IsNullOrEmpty(password)
                    ? VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate()
                    : password;
            }

            try
            {
                await NonQueryAsync(
                    setupBuilder,
                    cancellationToken,
                    command =>
                    {
                        command.CommandText = """
                            DECLARE @sql nvarchar(max) = N'CREATE LOGIN ' + QUOTENAME(@login)
                                + N' WITH PASSWORD = N' + QUOTENAME(@password, '''')
                                + N', CHECK_POLICY = ON, DEFAULT_DATABASE = ' + QUOTENAME(@database);
                            EXEC sys.sp_executesql @sql;
                            """;
                        command.Parameters.Add(Param("@login", loginName));
                        command.Parameters.Add(Param("@password", password));
                        command.Parameters.Add(Param("@database", database));
                    });
                // The login now exists and belongs to this run: every later step is inside the rollback scope.
                createdFresh = true;
                try
                {
                    await AfterStageAsync("login-created");
                    await NonQueryAsync(setupBuilder, cancellationToken, command =>
                    {
                        command.CommandText = "DECLARE @sql nvarchar(max) = N'DENY VIEW ANY DATABASE TO ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql;";
                        command.Parameters.Add(Param("@login", loginName));
                    });
                    await AfterStageAsync("deny-applied");
                    await WriteOwnershipMarkerAsync(setupBuilder, loginName, cancellationToken);
                    await AfterStageAsync("marker-written");
                }
                catch
                {
                    await RollBackAsync(setupBuilder, target, loginName);
                    throw;
                }
            }
            catch (SqlException exception) when (
                (exception.Number is PermissionDeniedError or ObjectPermissionDeniedError) &&
                setupBuilder.IntegratedSecurity)
            {
                // A Windows identity that may manage this database but not create logins: fall back to that very
                // identity, with no stored secret, after proving it can run DDL in the target database.
                await ProbeDdlAsync(target, cancellationToken);
                var integrated = new SqlConnectionStringBuilder(target.ConnectionString)
                {
                    Pooling = true,
                    ApplicationName = "Faranou Vendor Development Migration",
                    PersistSecurityInfo = false
                };
                return new Result(
                    integrated.ConnectionString,
                    loginName,
                    CreatedFreshLogin: false,
                    UsesIntegratedSecurity: true,
                    "هویت ویندوزی تنظیم، مجوز ساخت Login ندارد؛ برای Migration از همان هویت ویندوزی (بدون ذخیرهٔ رمز) استفاده می‌شود. اگر Vendor با حساب ویندوز دیگری اجرا شود و مجوز DDL نداشته باشد، به‌روزرسانی با پیام روشن متوقف می‌شود.");
            }
        }
        else
        {
            if (await ScalarAsync<int>(setupBuilder, cancellationToken, command =>
                {
                    command.CommandText = "SELECT CAST(IS_SRVROLEMEMBER('sysadmin', @login) AS int)";
                    command.Parameters.Add(Param("@login", loginName));
                }) == 1)
            {
                throw new VendorMigrationIdentityException($"Login «{loginName}» عضو sysadmin است و به‌عنوان هویت Migration ذخیره نمی‌شود؛ حساب اختصاصی بدون نقش سطح سرور انتخاب کنید.");
            }

            await EnsureNotOverPrivilegedAsync(setupBuilder, loginName, cancellationToken);
            await EnsureTargetUserNotOverPrivilegedAsync(target, loginName, cancellationToken);

            if (!string.IsNullOrEmpty(password))
            {
                // Ownership proof BEFORE any grant: a real login attempt with the supplied credentials.
                if (!await CanConnectAsync(BuildConnection(target, loginName, password, catalog: "master"), cancellationToken))
                {
                    throw new VendorMigrationIdentityException($"اتصال با گذرواژهٔ ارائه‌شده برای «{loginName}» تأیید نشد؛ مالکیت Login موجود اثبات نشد.");
                }
            }
            else if (TryReadSavedPassword(savedConnectionString, target, loginName) is { } savedPassword &&
                     await CanConnectAsync(BuildConnection(target, loginName, savedPassword, catalog: "master"), cancellationToken))
            {
                // Restart or re-run: the credential saved by an earlier setup still works, so it is reused.
                password = savedPassword;
            }
            else if (!string.IsNullOrEmpty(explicitLoginPassword) &&
                     await CanConnectAsync(BuildConnection(target, loginName, explicitLoginPassword, catalog: "master"), cancellationToken))
            {
                // Explicit VendorMigrationDb for this server login holds the working SQL password: reuse it verbatim and
                // persist it to store so BOTH explicit configuration and store stay valid without rotating the login.
                password = explicitLoginPassword;
            }
            else if (await IsOwnedByThisProductAsync(setupBuilder, loginName, cancellationToken))
            {
                if (explicitLoginNeedsProtection)
                {
                    throw new VendorMigrationIdentityException(
                        $"اتصال صریح VendorMigrationDb در این سرویس روی همین سرور SQL از Login «{loginName}» استفاده می‌کند و گذرواژهٔ ثبت‌شده در آن (یا در مخزن بازیابی) با SQL تأیید نشد. چرخش گذرواژه با ALTER LOGIN انجام نشد تا اعتبارنامهٔ صریح برنده پس از Restart خراب نشود؛ گذرواژهٔ فعلی صحیح Login را در migrationPassword بدهید تا پس از اثبات اتصال بدون تغییر گذرواژه استفاده شود، یا تنظیم صریح را با DBA هماهنگ کنید. پیش از هر تغییر گذرواژه در SQL متوقف شد.");
                }

                // The login was created by this product (ownership marker bound to its SID) and its saved credential is
                // gone or stale: rotate ONLY when exclusivity to THIS target database is proven. The master-scoped marker
                // is login-bound (not database-bound), so another installation sharing this marker/login on the same SQL
                // instance must never have its saved password broken by our rotation. A login this flow did not create is
                // never password-reset.
                if (!await IsLoginExclusiveToTargetDatabaseAsync(setupBuilder, database, loginName, cancellationToken))
                {
                    throw new VendorMigrationIdentityException(
                        $"انحصار Login «{loginName}» به دیتابیس هدف «{database}» اثبات نشد: این Login ساخت همین محصول است ولی کاربری برای همین Login در دیتابیس آنلاین دیگری روی همین نمونه SQL دیده می‌شود (یا مشاهدهٔ کامل دیتابیس‌ها برای اثبات انحصار ممکن نشد). چرخش گذرواژه انجام نشد تا اعتبارنامهٔ ذخیره‌شدهٔ نصب یا دیتابیس دیگری خراب نشود. برای این دیتابیس نام Login اختصاصی دیگری بدهید (در بازیابی، نام خالی به‌طور خودکار Login اختصاصی همین دیتابیس را می‌سازد) یا گذرواژهٔ فعلی این Login را وارد کنید تا پس از اثبات واقعی اتصال، بدون تغییر گذرواژه استفاده شود.");
                }

                password = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
                await NonQueryAsync(setupBuilder, cancellationToken, command =>
                {
                    command.CommandText = """
                        DECLARE @sql nvarchar(max) = N'ALTER LOGIN ' + QUOTENAME(@login) + N' WITH PASSWORD = N' + QUOTENAME(@password, '''');
                        EXEC sys.sp_executesql @sql;
                        """;
                    command.Parameters.Add(Param("@login", loginName));
                    command.Parameters.Add(Param("@password", password));
                });
                rotatedExistingPassword = true;
            }
            else
            {
                throw new VendorMigrationIdentityException($"Login «{loginName}» از قبل وجود دارد و ساخت‌ِ همین برنامه نیست و گذرواژهٔ آن اثبات نشد؛ گذرواژهٔ حساب Migration را وارد کنید یا نام دیگری انتخاب کنید. گذرواژهٔ Login موجود تغییر نمی‌کند.");
            }
        }

        try
        {
            await EnsureDatabaseUserAndRolesAsync(target, loginName, cancellationToken);
            await AfterStageAsync("user-and-roles");
            var connectionString = BuildConnection(target, loginName, password!);
            await ProbeDdlAsync(new SqlConnectionStringBuilder(connectionString) { Pooling = false }, cancellationToken);
            return new Result(
                connectionString,
                loginName,
                createdFresh,
                UsesIntegratedSecurity: false,
                createdFresh
                    ? $"هویت Migration «{loginName}» ساخته شد؛ مجوز آن فقط روی همین دیتابیس (db_ddladmin + خواندن/نوشتن) است و هیچ نقش یا مجوز سطح سرور ندارد."
                    : $"از حساب Migration موجود «{loginName}» پس از اثبات گذرواژه استفاده شد؛ مجوز آن روی همین دیتابیس تضمین شد.");
        }
        catch (Exception exception)
        {
            if (createdFresh)
            {
                await RollBackAsync(setupBuilder, target, loginName);
            }
            else if (rotatedExistingPassword && exception is VendorMigrationIdentityException identityFailure)
            {
                throw new VendorMigrationIdentityException(
                    identityFailure.Message + " (توجه برای هماهنگی: گذرواژهٔ این Login انحصاریِ همین دیتابیس در SQL پیش از این شکست چرخانده شده و در مخزن اتصال ثبت نشده است؛ گذرواژهٔ قبلی دیگر اعتبار ندارد و باید همین نام Login و همین مقصد مجدداً هماهنگ شوند.)");
            }
            else if (rotatedExistingPassword && exception is SqlException or InvalidOperationException or TimeoutException)
            {
                // Never disguise a post-rotation failure as generic auth/network while the old password is already dead:
                // report curated Persian reconciliation text (no exception text, no secret) and record exception type only.
                Console.Error.WriteLine($"Migration login post-rotation verification failed ({exception.GetType().Name}); reconciliation required.");
                throw new VendorMigrationIdentityException(
                    $"پس از چرخش گذرواژهٔ Login انحصاری «{loginName}» مرحلهٔ آماده‌سازی یا سنجش دسترسی در دیتابیس «{database}» به علت خطای فنی ناموفق ماند؛ گذرواژهٔ تازه در مخزن اتصال ثبت نشد و گذرواژهٔ قبلی دیگر معتبر نیست. گذرواژه‌ها یا متن خطای خام در پیام آورده نشده است؛ برای هماهنگی این Login را با نام همین Login و همین دیتابیس مجدداً هماهنگ کنید یا از طریق DBA رمز تازه را تعیین و وارد کنید.");
            }

            throw;
        }
    }

    /// <summary>
    /// Test seam (async-local, so parallel tests never see each other's hook): invoked with a stage name after each
    /// creation stage so tests can prove that a failure at that exact stage is rolled back completely.
    /// </summary>
    internal static readonly AsyncLocal<Func<string, Task>?> StageHookForTests = new();

    private static Task AfterStageAsync(string stage) => StageHookForTests.Value?.Invoke(stage) ?? Task.CompletedTask;


    /// <summary>
    /// Real SELECT and INSERT attempts on the EF migrations history table in a transaction that is always rolled back.
    /// Any effective DENY (table, schema or database level) is reported with the exact missing permission; it is never
    /// removed or bypassed. A database without the table yet has nothing to probe.
    /// </summary>
    internal static async Task ProbeHistoryAccessAsync(SqlConnectionStringBuilder connectionBuilder, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionBuilder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var exists = connection.CreateCommand();
        exists.CommandText = "SELECT CASE WHEN OBJECT_ID(N'dbo.__EFMigrationsHistory', N'U') IS NULL THEN 0 ELSE 1 END";
        if (await exists.ExecuteScalarAsync(cancellationToken) is not 1)
        {
            return;
        }

        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            foreach (var (permission, sql) in new[]
            {
                ("SELECT", "SELECT TOP (1) MigrationId FROM dbo.__EFMigrationsHistory"),
                ("INSERT", "INSERT INTO dbo.__EFMigrationsHistory (MigrationId, ProductVersion) VALUES (N'__faranou_access_probe__', N'0')")
            })
            {
                try
                {
                    await using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = sql;
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }
                catch (SqlException exception) when (exception.Number is ObjectPermissionDeniedError or PermissionDeniedError or 230 or 300)
                {
                    throw new VendorMigrationIdentityException($"اتصال Migration مجوز {permission} روی dbo.__EFMigrationsHistory ندارد (احتمالاً DENY صریح)؛ Migration نمی‌تواند تاریخچه را بخواند یا ثبت کند. DENY اپراتور تغییر نکرد؛ آن را بردارید و دوباره تلاش کنید.");
                }
            }
        }
        finally
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// An existing login is accepted only when it has no server role or server permission beyond CONNECT SQL.
    /// No unrelated database is enumerated or inspected; target-database privileges are checked separately.
    /// </summary>
    private static async Task EnsureNotOverPrivilegedAsync(
        SqlConnectionStringBuilder setupBuilder,
        string loginName,
        CancellationToken cancellationToken)
    {
        // Inspect only server-level privileges of this exact login. Do not enumerate, connect to,
        // or inspect any other database: unrelated products on the same SQL Server are out of scope.
        var serverRole = await ScalarAsync<string>(setupBuilder, cancellationToken, command =>
        {
            command.CommandText = """
                SELECT TOP (1) r.name
                FROM sys.server_role_members m
                JOIN sys.server_principals r ON r.principal_id = m.role_principal_id
                JOIN sys.server_principals l ON l.principal_id = m.member_principal_id
                WHERE l.name = @login
                """;
            command.Parameters.Add(Param("@login", loginName));
        });
        if (serverRole is not null)
        {
            throw new VendorMigrationIdentityException($"Login «{loginName}» عضو نقش سطح سرور {serverRole} است؛ هویت Migration فقط به مجوز تغییر ساختار همین دیتابیس نیاز دارد و حساب بیش‌اختیار پذیرفته و ذخیره نمی‌شود. حساب اختصاصی بدون نقش سرور انتخاب کنید یا اجازه دهید فرم Login جدید بسازد.");
        }

        var serverPermission = await ScalarAsync<string>(setupBuilder, cancellationToken, command =>
        {
            command.CommandText = """
                SELECT TOP (1) p.permission_name
                FROM sys.server_permissions p
                JOIN sys.server_principals l ON l.principal_id = p.grantee_principal_id
                WHERE l.name = @login AND p.state IN ('G', 'W') AND p.permission_name <> N'CONNECT SQL'
                """;
            command.Parameters.Add(Param("@login", loginName));
        });
        if (serverPermission is not null)
        {
            throw new VendorMigrationIdentityException($"Login «{loginName}» مجوز سطح سرور {serverPermission} دارد (مثل CONTROL SERVER یا ALTER ANY DATABASE)؛ حساب بیش‌اختیار به‌عنوان هویت Migration پذیرفته و ذخیره نمی‌شود و مجوزهای آن تغییر نمی‌کند.");
        }
    }

    /// <summary>
    /// Refuses, before any password rotation, proof or grant, an existing database user that belongs to another login
    /// or that already carries management roles in the target database.
    /// </summary>
    private static async Task EnsureTargetUserNotOverPrivilegedAsync(
        SqlConnectionStringBuilder target,
        string loginName,
        CancellationToken cancellationToken)
    {
        var sameSid = await ScalarAsync<int>(target, cancellationToken, command =>
        {
            command.CommandText = """
                SELECT CASE
                    WHEN NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = @login AND type IN ('S','U')) THEN -1
                    WHEN EXISTS (SELECT 1 FROM sys.database_principals dp
                                 WHERE dp.name = @login AND dp.type IN ('S','U')
                                   AND dp.sid = (SELECT sp.sid FROM sys.server_principals sp WHERE sp.name = @login AND sp.type = 'S')) THEN 1
                    ELSE 0 END
                """;
            command.Parameters.Add(Param("@login", loginName));
        });
        if (sameSid == 0)
        {
            throw new VendorMigrationIdentityException($"کاربر هم‌نام «{loginName}» در دیتابیس هدف به Login دیگری تعلق دارد؛ نام دیگری برای حساب Migration انتخاب کنید.");
        }

        if (sameSid == 1)
        {
            var excessRole = await FindExcessDatabaseRoleAsync(target, loginName, cancellationToken);
            if (excessRole is not null)
            {
                throw new VendorMigrationIdentityException($"کاربر «{loginName}» در دیتابیس هدف عضو {excessRole} است؛ هویت Migration فقط به مجوز تغییر ساختار همین دیتابیس نیاز دارد و دسترسی مدیریتی پذیرفته نمی‌شود.");
            }
        }
    }

    /// <summary>First management role (db_owner, db_securityadmin, db_accessadmin) the login's database user holds, directly or through nested roles.</summary>
    private static Task<string?> FindExcessDatabaseRoleAsync(SqlConnectionStringBuilder target, string loginName, CancellationToken cancellationToken) =>
        ScalarAsync<string>(target, cancellationToken, command =>
        {
            command.CommandText = """
                ;WITH EffectiveRoles AS
                (
                    SELECT drm.role_principal_id
                    FROM sys.database_role_members drm
                    JOIN sys.database_principals member ON member.principal_id = drm.member_principal_id
                    WHERE member.name = @login

                    UNION ALL

                    SELECT drm.role_principal_id
                    FROM sys.database_role_members drm
                    JOIN EffectiveRoles inherited ON drm.member_principal_id = inherited.role_principal_id
                )
                SELECT TOP (1) rolePrincipal.name
                FROM EffectiveRoles effective
                JOIN sys.database_principals rolePrincipal ON rolePrincipal.principal_id = effective.role_principal_id
                WHERE rolePrincipal.name IN (N'db_owner', N'db_securityadmin', N'db_accessadmin')
                OPTION (MAXRECURSION 100);
                """;
            command.Parameters.Add(Param("@login", loginName));
        });

    /// <summary>
    /// Best-effort removal of what this very run created after a later-stage failure: the database user (only when its
    /// SID is the fresh login's SID, never a same-name user of something else), the ownership marker (only when it
    /// stores that SID) and finally the login. Each cleanup is independent so one failure never strands the login.
    /// </summary>
    internal static async Task RollBackAsync(
        SqlConnectionStringBuilder setupBuilder,
        SqlConnectionStringBuilder target,
        string loginName)
    {
        async Task Step(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception exception) when (exception is SqlException or InvalidOperationException or TimeoutException)
            {
                // Rollback is best effort and must never mask the original failure; no secret is involved.
                Console.Error.WriteLine($"Vendor development could not fully roll back the migration login ({exception.GetType().Name}).");
            }
        }

        await Step(async () =>
        {
            var userName = await ScalarAsync<string>(target, CancellationToken.None, command =>
            {
                command.CommandText = """
                    SELECT dp.name FROM sys.database_principals dp
                    WHERE dp.name = @login AND dp.type = 'S'
                      AND dp.sid = (SELECT sp.sid FROM sys.server_principals sp WHERE sp.name = @login AND sp.type = 'S')
                    """;
                command.Parameters.Add(Param("@login", loginName));
            });
            if (userName is not null)
            {
                await NonQueryAsync(target, CancellationToken.None, command =>
                {
                    command.CommandText = "DECLARE @sql nvarchar(max) = N'DROP USER ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql;";
                    command.Parameters.Add(Param("@login", loginName));
                });
            }
        });

        await Step(async () =>
        {
            if (await IsOwnedByThisProductAsync(setupBuilder, loginName, CancellationToken.None))
            {
                await NonQueryAsync(setupBuilder, CancellationToken.None, command =>
                {
                    command.CommandText = "EXEC sys.sp_dropextendedproperty @name = @name;";
                    command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 128) { Value = MarkerName(loginName) });
                });
            }
        });

        await Step(() => NonQueryAsync(setupBuilder, CancellationToken.None, command =>
        {
            command.CommandText = "DECLARE @sql nvarchar(max) = N'DROP LOGIN ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql;";
            command.Parameters.Add(Param("@login", loginName));
        }));
    }

    private static async Task EnsureDatabaseUserAndRolesAsync(
        SqlConnectionStringBuilder target,
        string loginName,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(target.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        // The user must belong to THIS login (same SID); a same-name user of another login is refused.
        await using (var exists = connection.CreateCommand())
        {
            exists.CommandText = "SELECT CAST(COUNT(*) AS int) FROM sys.database_principals WHERE name = @login AND type IN ('S','U')";
            exists.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
            var present = (int)(await exists.ExecuteScalarAsync(cancellationToken) ?? 0) > 0;
            if (present)
            {
                // A migration identity needs DDL on this database only: management-level membership is refused.
                if (await FindExcessDatabaseRoleAsync(target, loginName, cancellationToken) is string excessRole)
                {
                    throw new VendorMigrationIdentityException($"کاربر «{loginName}» در دیتابیس هدف عضو {excessRole} است؛ هویت Migration فقط به مجوز تغییر ساختار همین دیتابیس نیاز دارد و دسترسی مدیریتی پذیرفته نمی‌شود.");
                }

                await using var sid = connection.CreateCommand();
                sid.CommandText = """
                    SELECT CAST(COUNT(*) AS int) FROM sys.database_principals dp
                    WHERE dp.name = @login AND dp.type IN ('S','U')
                      AND dp.sid = (SELECT sp.sid FROM sys.server_principals sp WHERE sp.name = @login AND sp.type = 'S')
                    """;
                sid.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
                if ((int)(await sid.ExecuteScalarAsync(cancellationToken) ?? 0) == 0)
                {
                    throw new VendorMigrationIdentityException($"کاربر هم‌نام «{loginName}» در دیتابیس هدف به Login دیگری تعلق دارد؛ نام دیگری برای حساب Migration انتخاب کنید.");
                }
            }
            else
            {
                await using var create = connection.CreateCommand();
                create.CommandText = "DECLARE @sql nvarchar(max) = N'CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql;";
                create.Parameters.Add(Param("@login", loginName));
                await create.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        foreach (var role in DatabaseRoles)
        {
            await using var member = connection.CreateCommand();
            member.CommandText = "SELECT IS_ROLEMEMBER(@role, @login)";
            member.Parameters.Add(new SqlParameter("@role", SqlDbType.NVarChar, 128) { Value = role });
            member.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
            if (await member.ExecuteScalarAsync(cancellationToken) is not 1)
            {
                await using var add = connection.CreateCommand();
                add.CommandText = "EXEC sys.sp_addrolemember @rolename = @role, @membername = @member";
                add.Parameters.Add(new SqlParameter("@role", SqlDbType.NVarChar, 128) { Value = role });
                add.Parameters.Add(new SqlParameter("@member", SqlDbType.NVarChar, 128) { Value = loginName });
                await add.ExecuteNonQueryAsync(cancellationToken);
            }
        }
    }

    /// <summary>
    /// Real DDL probe: creates and drops a throwaway table inside a transaction that is always rolled back,
    /// so a permission gap is found at Setup time and nothing is left behind.
    /// </summary>
    internal static async Task ProbeDdlAsync(SqlConnectionStringBuilder connectionBuilder, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionBuilder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "CREATE TABLE dbo.__VendorMigrationDdlProbe (Id int NOT NULL); ALTER TABLE dbo.__VendorMigrationDdlProbe ADD Note nvarchar(10) NULL; DROP TABLE dbo.__VendorMigrationDdlProbe;";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (SqlException exception) when (exception.Number is PermissionDeniedError or ObjectPermissionDeniedError or 262 or 2760)
        {
            throw new VendorMigrationIdentityException("اتصال Migration مجوز تغییر ساختار (DDL) روی دیتابیس Vendor ندارد؛ مجوز db_ddladmin یا معادل آن روی همین دیتابیس لازم است.");
        }
        finally
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }

        await ProbeHistoryAccessAsync(connectionBuilder, cancellationToken);
    }

    private const string MarkerPrefix = "FaranouVendorMig_";

    private static string MarkerName(string loginName) =>
        MarkerPrefix + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(loginName.ToLowerInvariant())))[..32];

    /// <summary>Records, in master, that this product created the login: the value is the login's SID.</summary>
    private static async Task WriteOwnershipMarkerAsync(SqlConnectionStringBuilder setupBuilder, string loginName, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(setupBuilder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DECLARE @sid nvarchar(200) = CONVERT(nvarchar(200), (SELECT sid FROM sys.server_principals WHERE name = @login AND type = 'S'), 1);
            IF EXISTS (SELECT 1 FROM sys.extended_properties WHERE class = 0 AND major_id = 0 AND minor_id = 0 AND name = @name)
                EXEC sys.sp_updateextendedproperty @name = @name, @value = @sid;
            ELSE
                EXEC sys.sp_addextendedproperty @name = @name, @value = @sid;
            """;
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
        command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 128) { Value = MarkerName(loginName) });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> IsOwnedByThisProductAsync(SqlConnectionStringBuilder setupBuilder, string loginName, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(setupBuilder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CAST(COUNT(*) AS int)
            FROM sys.extended_properties ep
            WHERE ep.class = 0 AND ep.major_id = 0 AND ep.minor_id = 0 AND ep.name = @name
              AND CONVERT(nvarchar(200), ep.value) = CONVERT(nvarchar(200), (SELECT sid FROM sys.server_principals WHERE name = @login AND type = 'S'), 1)
            """;
        command.Parameters.Add(new SqlParameter("@login", SqlDbType.NVarChar, 128) { Value = loginName });
        command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 128) { Value = MarkerName(loginName) });
        return await command.ExecuteScalarAsync(cancellationToken) is int count && count > 0;
    }

    private static (bool ExplicitLoginNeedsProtection, string? Password) ReadExplicitMigrationLoginProtection(
        string? explicitMigrationConnectionString,
        string loginName,
        string setupDataSource)
    {
        if (string.IsNullOrWhiteSpace(explicitMigrationConnectionString))
        {
            return (false, null);
        }

        try
        {
            var configured = new SqlConnectionStringBuilder(explicitMigrationConnectionString);
            var userMatches = !configured.IntegratedSecurity &&
                              string.Equals(configured.UserID, loginName, StringComparison.OrdinalIgnoreCase);
            if (!userMatches)
            {
                return (false, null);
            }

            // Rotation of this login is still protected (ExplicitLoginNeedsProtection = true) even when DataSource strings
            // differ, so ALTER LOGIN never breaks a config-bound login name. But its password is ONLY returned/reused
            // (for fresh-login password assignment or login-probe reuse) when configured.DataSource matches setupBuilder.DataSource
            // (OrdinalIgnoreCase); otherwise a second SQL endpoint sharing the login name would receive this credential (#48).
            var sameDataSource = string.Equals(configured.DataSource, setupDataSource, StringComparison.OrdinalIgnoreCase);
            return (true, sameDataSource && !string.IsNullOrEmpty(configured.Password) ? configured.Password : null);
        }
        catch (ArgumentException)
        {
            return (false, null);
        }
    }

    /// <summary>
    /// Read-only check used by Development pipeline BEFORE applying migrations: returns true ONLY when calling EnsureAsync
    /// without suppliedPassword and with this savedConnectionString on an existing login would reach its product-owned
    /// password-rotation branch (where exclusivity/visibility must be proven). Never rotates or modifies SQL state.
    /// </summary>
    internal static async Task<bool> WouldRequirePasswordRotationAsync(
        SqlConnectionStringBuilder setupBuilder,
        string database,
        string loginName,
        string? suppliedPassword,
        string? savedConnectionString,
        CancellationToken cancellationToken)
    {
        var target = new SqlConnectionStringBuilder(setupBuilder.ConnectionString) { InitialCatalog = database, Pooling = false };
        var loginExists = await ScalarAsync<int>(setupBuilder, cancellationToken, command =>
        {
            command.CommandText = "SELECT CAST(COUNT(*) AS int) FROM sys.server_principals WHERE name = @login AND type = 'S'";
            command.Parameters.Add(Param("@login", loginName));
        }) > 0;

        if (!loginExists || !string.IsNullOrEmpty(suppliedPassword))
        {
            return false;
        }

        if (TryReadSavedPassword(savedConnectionString, target, loginName) is { } savedPassword &&
            await CanConnectAsync(BuildConnection(target, loginName, savedPassword, catalog: "master"), cancellationToken))
        {
            return false;
        }

        return await IsOwnedByThisProductAsync(setupBuilder, loginName, cancellationToken);
    }

    private static string? TryReadSavedPassword(string? savedConnectionString, SqlConnectionStringBuilder target, string loginName)
    {
        if (string.IsNullOrWhiteSpace(savedConnectionString))
        {
            return null;
        }

        try
        {
            var saved = new SqlConnectionStringBuilder(savedConnectionString);
            return !saved.IntegratedSecurity &&
                   string.Equals(saved.UserID, loginName, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(saved.DataSource, target.DataSource, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(saved.InitialCatalog, target.InitialCatalog, StringComparison.OrdinalIgnoreCase) &&
                   !string.IsNullOrEmpty(saved.Password)
                ? saved.Password
                : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Proves that a marker-owned login has NO database user (any user name mapped to its SID) in any OTHER online user
    /// database on this SQL Server instance before its server-wide password is rotated. Zero rows in
    /// <c>sys.database_principals</c> are accepted as proof ONLY when complete visibility of other users' principals
    /// is proven: the candidate list requires <c>sysadmin</c> or server <c>VIEW ANY DATABASE</c>, and inside EVERY candidate
    /// online non-target database (excluded by <c>database_id</c> via <c>DB_ID(@targetDb)</c>, never by name collation)
    /// <c>USE</c> must succeed and the setup identity must be <c>sysadmin</c> or hold database-level <c>ALTER ANY USER</c>.
    /// Otherwise rows in <c>sys.database_principals</c> are silently filtered out rather than raising an error (or
    /// three-part <c>USE</c> fails with error 916 when <c>guest</c> has no access), so a filtered zero is NOT proof of exclusivity.
    /// Returns <c>false</c> (ambiguous -> refuse rotation) on missing visibility, <c>DB_ID</c>/<c>sid</c> not resolvable,
    /// <c>USE</c> failure, or query error. OFFLINE/non-user databases are ignored (state = 0, database_id &gt; 4).
    /// Checked by login SID, not user display name. This method NEVER grants <c>ALTER ANY USER</c> or any permission —
    /// it only checks visibility already held by the DBA-supplied setup identity. SQL text is a fixed literal and
    /// identifiers are quoted server-side with QUOTENAME; values travel only as parameters.
    /// </summary>
    internal static async Task<bool> IsLoginExclusiveToTargetDatabaseAsync(
        SqlConnectionStringBuilder setupBuilder,
        string targetDatabase,
        string loginName,
        CancellationToken cancellationToken)
    {
        try
        {
            var master = new SqlConnectionStringBuilder(setupBuilder.ConnectionString)
            {
                InitialCatalog = "master",
                Pooling = false
            };
            await using var connection = new SqlConnection(master.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 30;
            command.CommandText = """
                SET NOCOUNT ON;
                IF ISNULL(IS_SRVROLEMEMBER('sysadmin'), 0) <> 1 AND ISNULL(HAS_PERMS_BY_NAME(NULL, NULL, 'VIEW ANY DATABASE'), 0) <> 1
                BEGIN
                    SELECT CONVERT(bigint, -1);
                    RETURN;
                END;

                DECLARE @targetDbId int = DB_ID(@targetDb);
                IF @targetDbId IS NULL
                BEGIN
                    SELECT CONVERT(bigint, -1);
                    RETURN;
                END;

                DECLARE @sid varbinary(85) = (SELECT sid FROM sys.server_principals WHERE name = @login AND type = 'S');
                IF @sid IS NULL
                BEGIN
                    SELECT CONVERT(bigint, -1);
                    RETURN;
                END;

                DECLARE @mapped bigint = 0;
                DECLARE @part bigint = 0;
                DECLARE @failed bit = 0;
                DECLARE @db sysname;
                DECLARE @sql nvarchar(max);
                DECLARE migExclusivityCur CURSOR LOCAL FAST_FORWARD FOR
                    SELECT d.name FROM sys.databases d
                    WHERE d.database_id > 4 AND d.state = 0 AND d.database_id <> @targetDbId
                    ORDER BY d.database_id;
                OPEN migExclusivityCur;
                FETCH NEXT FROM migExclusivityCur INTO @db;
                WHILE @@FETCH_STATUS = 0
                BEGIN
                    IF @failed = 0
                    BEGIN
                        SET @part = -1;
                        SET @sql = N'USE ' + QUOTENAME(@db) + N'; IF ISNULL(IS_SRVROLEMEMBER(''sysadmin''), 0) <> 1 AND ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), ''DATABASE'', ''ALTER ANY USER''), 0) <> 1 BEGIN SELECT @cntOut = CONVERT(bigint, -1); END ELSE BEGIN SELECT @cntOut = COUNT_BIG(*) FROM sys.database_principals WHERE sid = @sidFilter; END';
                        BEGIN TRY
                            EXEC sys.sp_executesql @sql, N'@cntOut bigint OUTPUT, @sidFilter varbinary(85)', @cntOut = @part OUTPUT, @sidFilter = @sid;
                            IF @part IS NULL OR @part < 0 SET @failed = 1;
                            ELSE SET @mapped = @mapped + @part;
                        END TRY
                        BEGIN CATCH
                            SET @failed = 1;
                        END CATCH;
                    END
                    FETCH NEXT FROM migExclusivityCur INTO @db;
                END;
                CLOSE migExclusivityCur;
                DEALLOCATE migExclusivityCur;
                IF @failed = 1 SELECT CONVERT(bigint, -1); ELSE SELECT @mapped;
                """;
            command.Parameters.Add(Param("@login", loginName));
            command.Parameters.Add(Param("@targetDb", targetDatabase));
            var result = await command.ExecuteScalarAsync(cancellationToken);
            return result is not null and not DBNull &&
                   Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture) == 0L;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Exclusivity/visibility could not be verified -> ambiguous -> never rotate.
            Console.Error.WriteLine($"Migration login exclusivity check could not complete ({exception.GetType().Name}); password rotation skipped.");
            return false;
        }
    }

    private static string BuildConnection(SqlConnectionStringBuilder target, string loginName, string password, string? catalog = null) =>
        new SqlConnectionStringBuilder
        {
            DataSource = target.DataSource,
            InitialCatalog = catalog ?? target.InitialCatalog,
            IntegratedSecurity = false,
            UserID = loginName,
            Password = password,
            Encrypt = true,
            TrustServerCertificate = target.TrustServerCertificate,
            ConnectTimeout = 15,
            PersistSecurityInfo = false,
            ApplicationName = "Faranou Vendor Development Migration"
        }.ConnectionString;

    private static async Task<bool> CanConnectAsync(string connectionString, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            return true;
        }
        catch (SqlException)
        {
            return false;
        }
    }

    private static SqlParameter Param(string name, string value) =>
        new(name, SqlDbType.NVarChar, 128) { Value = value };

    // The SQL text is always a literal at the call site (set inside the lambda); values travel only as parameters and
    // identifiers are quoted server-side with QUOTENAME inside sp_executesql, so nothing is assembled from input in C#.
    private static async Task<T> ScalarAsync<T>(
        SqlConnectionStringBuilder builder,
        CancellationToken cancellationToken,
        Action<SqlCommand> configure)
    {
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        configure(command);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is null or DBNull ? default! : (T)Convert.ChangeType(result, typeof(T));
    }

    private static async Task NonQueryAsync(
        SqlConnectionStringBuilder builder,
        CancellationToken cancellationToken,
        params Action<SqlCommand>[] configures)
    {
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        foreach (var configure in configures)
        {
            await using var command = connection.CreateCommand();
            configure(command);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}

/// <summary>A refusal with an operator-facing Persian message and no secret in it.</summary>
internal sealed class VendorMigrationIdentityException(string message) : Exception(message);
