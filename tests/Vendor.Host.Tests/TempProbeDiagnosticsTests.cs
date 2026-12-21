using System.Net;
using System.Text;
using System.Text.Json;
using Faranou.Vendor.Host.DatabaseRecovery;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

// TEMPORARY DIAGNOSTIC TESTS — will be removed immediately after reading CI TRX output.
public sealed class TempProbeDiagnosticsTests
{
    private const string BaselineMigration = "20261206000000_VendorLicenseConfiguration";
    private const string Challenge = "sql-integration-challenge-1026-xyz";
    private const string AntiforgeryHeader = "X-CSRF-TOKEN";
    private const string ChallengeHeader = "X-Faranou-Setup-Challenge";

    [Fact]
    public async Task Diag1_DirectInspect_SaRtDdl()
    {
        if (!TryBase(out var baseConn)) return;
        var ct = TestContext.Current.CancellationToken;
        var sb = new StringBuilder();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var db = "FaranouTD1" + suffix;
        var rt = "FaranouTR1" + suffix;
        var ddl = "FaranouTDdl" + suffix;
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var ddlPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var dir = NewTempDir("diag1");

        try
        {
            await CreateDbAsync(baseConn, db, ct);
            await MigrateBaselineAsync(CsFor(baseConn, db), ct);
            await CreateLoginAsync(baseConn, rt, rtPw, ct);
            await AddUserRolesAsync(CsFor(baseConn, db), rt, new[] { "db_datareader", "db_datawriter" }, ct);
            await CreateLoginAsync(baseConn, ddl, ddlPw, ct);
            await AddUserRolesAsync(CsFor(baseConn, db), ddl, new[] { "db_ddladmin" }, ct);

            sb.AppendLine(await TryInspectAsync("sa/db", CsFor(baseConn, db), ct));
            sb.AppendLine(await TryInspectAsync("rt/db", SqlLoginCs(CsFor(baseConn, db), rt, rtPw), ct));
            sb.AppendLine(await TryInspectAsync("ddl/db", SqlLoginCs(CsFor(baseConn, db), ddl, ddlPw), ct));
            sb.AppendLine(await TryInspectAsync("rt/db second", SqlLoginCs(CsFor(baseConn, db), rt, rtPw), ct));
        }
        catch (Exception ex)
        {
            sb.AppendLine("SETUP EX: " + ex.GetType().FullName + " " + Safe(ex.Message, 600));
        }
        finally
        {
            await DropDbAsync(baseConn, db);
            await DropLoginAsync(baseConn, rt);
            await DropLoginAsync(baseConn, ddl);
            TryDel(dir);
        }

        throw new InvalidOperationException(Cap(sb.ToString(), 5000));
    }

    [Fact]
    public async Task Diag2_HttpSave_HostOnMigratedDb_SaDdlRt()
    {
        if (!TryBase(out var baseConn)) return;
        var ct = TestContext.Current.CancellationToken;
        var sb = new StringBuilder();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var db = "FaranouTD2" + suffix;
        var rt = "FaranouTR2" + suffix;
        var ddl = "FaranouTDdl" + suffix;
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var ddlPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var dir = NewTempDir("diag2");
        SqlHttpHost? host = null;

        try
        {
            await CreateDbAsync(baseConn, db, ct);
            await MigrateBaselineAsync(CsFor(baseConn, db), ct);
            await CreateLoginAsync(baseConn, rt, rtPw, ct);
            await AddUserRolesAsync(CsFor(baseConn, db), rt, new[] { "db_datareader", "db_datawriter" }, ct);
            await CreateLoginAsync(baseConn, ddl, ddlPw, ct);
            await AddUserRolesAsync(CsFor(baseConn, db), ddl, new[] { "db_ddladmin" }, ct);

            var saB = new SqlConnectionStringBuilder(baseConn);
            host = CreateHost(dir, CsFor(baseConn, db));
            using var client = host.Factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            var (token, cookies) = await TokensAsync(client);

            sb.AppendLine("sa/http: " + await SaveAsync(client, saB.DataSource, db, saB.UserID, saB.Password, token, cookies, ct));
            sb.AppendLine("ddl/http: " + await SaveAsync(client, saB.DataSource, db, ddl, ddlPw, token, cookies, ct));
            sb.AppendLine("rt/http: " + await SaveAsync(client, saB.DataSource, db, rt, rtPw, token, cookies, ct));
            sb.AppendLine("rt/http 2: " + await SaveAsync(client, saB.DataSource, db, rt, rtPw, token, cookies, ct));
        }
        catch (Exception ex)
        {
            sb.AppendLine("SETUP/HTTP EX: " + ex.GetType().FullName + " " + Safe(ex.Message, 500));
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            await DropDbAsync(baseConn, db);
            await DropLoginAsync(baseConn, rt);
            await DropLoginAsync(baseConn, ddl);
            TryDel(dir);
        }

        throw new InvalidOperationException(Cap(sb.ToString(), 5000));
    }

    [Fact]
    public async Task Diag3_HttpSave_HostOnEmptyDb_Rt()
    {
        if (!TryBase(out var baseConn)) return;
        var ct = TestContext.Current.CancellationToken;
        var sb = new StringBuilder();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var db = "FaranouTD3" + suffix;
        var emptyDb = "FaranouTE3" + suffix;
        var rt = "FaranouTR3" + suffix;
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var dir = NewTempDir("diag3");
        SqlHttpHost? host = null;

        try
        {
            await CreateDbAsync(baseConn, db, ct);
            await MigrateBaselineAsync(CsFor(baseConn, db), ct);
            await CreateDbAsync(baseConn, emptyDb, ct);
            await CreateLoginAsync(baseConn, rt, rtPw, ct);
            await AddUserRolesAsync(CsFor(baseConn, db), rt, new[] { "db_datareader", "db_datawriter" }, ct);

            var saB = new SqlConnectionStringBuilder(baseConn);
            host = CreateHost(dir, CsFor(baseConn, emptyDb), VendorSchemaUpdateMode.Confirm.ToString());
            using var client = host.Factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            var (token, cookies) = await TokensAsync(client);

            sb.AppendLine("rt/http(emptyDb host): " + await SaveAsync(client, saB.DataSource, db, rt, rtPw, token, cookies, ct));
            sb.AppendLine(await TryInspectAsync("rt direct right after", SqlLoginCs(CsFor(baseConn, db), rt, rtPw), ct));
        }
        catch (Exception ex)
        {
            sb.AppendLine("SETUP/HTTP EX: " + ex.GetType().FullName + " " + Safe(ex.Message, 500));
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            await DropDbAsync(baseConn, db);
            await DropDbAsync(baseConn, emptyDb);
            await DropLoginAsync(baseConn, rt);
            TryDel(dir);
        }

        throw new InvalidOperationException(Cap(sb.ToString(), 5000));
    }

    [Fact]
    public async Task Diag4_ProbeParts_AsRtAndDdl()
    {
        if (!TryBase(out var baseConn)) return;
        var ct = TestContext.Current.CancellationToken;
        var sb = new StringBuilder();
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var db = "FaranouTD4" + suffix;
        var rt = "FaranouTR4" + suffix;
        var ddl = "FaranouTDdl4" + suffix;
        var rtPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var ddlPw = VendorDevelopmentDatabaseProvisioning.VendorRuntimePassword.Generate();
        var dir = NewTempDir("diag4");

        try
        {
            await CreateDbAsync(baseConn, db, ct);
            await MigrateBaselineAsync(CsFor(baseConn, db), ct);
            await CreateLoginAsync(baseConn, rt, rtPw, ct);
            await AddUserRolesAsync(CsFor(baseConn, db), rt, new[] { "db_datareader", "db_datawriter" }, ct);
            await CreateLoginAsync(baseConn, ddl, ddlPw, ct);
            await AddUserRolesAsync(CsFor(baseConn, db), ddl, new[] { "db_ddladmin" }, ct);

            foreach (var (label, cs) in new[]
            {
                ("rt", SqlLoginCs(CsFor(baseConn, db), rt, rtPw)),
                ("ddl", SqlLoginCs(CsFor(baseConn, db), ddl, ddlPw))
            })
            {
                await RunStepAsync(sb, $"{label} scalars", cs, "SELECT IS_SRVROLEMEMBER('sysadmin'), IS_MEMBER('db_owner'), IS_MEMBER('db_datareader'), IS_MEMBER('db_datawriter'), DATABASE_PRINCIPAL_ID(), DB_NAME(), USER_NAME();", ct);
                await RunStepAsync(sb, $"{label} VALUES IS_MEMBER", cs, "SELECT v.role_name FROM (VALUES (N'db_owner'), (N'db_ddladmin')) AS v(role_name) WHERE IS_MEMBER(v.role_name) = 1", ct);
                await RunStepAsync(sb, $"{label} VALUES IS_SRVROLEMEMBER", cs, "SELECT v.role_name FROM (VALUES (N'sysadmin')) AS v(role_name) WHERE IS_SRVROLEMEMBER(v.role_name) = 1", ct);
                await RunStepAsync(sb, $"{label} fn DB", cs, "SELECT permission_name FROM sys.fn_my_permissions(NULL, N'DATABASE')", ct);
                await RunStepAsync(sb, $"{label} fn SRV", cs, "SELECT permission_name FROM sys.fn_my_permissions(NULL, N'SERVER')", ct);
                await RunStepAsync(sb, $"{label} db_perms union col1", cs, "SELECT N'p_db_role' AS kind, v.role_name AS name FROM (VALUES (N'db_owner')) AS v(role_name) UNION ALL SELECT DISTINCT N'db_perm', CONVERT(nvarchar(128), dp.permission_name) FROM sys.database_permissions AS dp INNER JOIN sys.database_principals AS g ON g.principal_id = dp.grantee_principal_id WHERE dp.class IN (3, 1)", ct);
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("SETUP EX: " + ex.GetType().FullName + " " + Safe(ex.Message, 500));
        }
        finally
        {
            await DropDbAsync(baseConn, db);
            await DropLoginAsync(baseConn, rt);
            await DropLoginAsync(baseConn, ddl);
            TryDel(dir);
        }

        throw new InvalidOperationException(Cap(sb.ToString(), 5000));
    }

    private static async Task RunStepAsync(StringBuilder sb, string label, string cs, string sql, CancellationToken ct)
    {
        try
        {
            await using var conn = new SqlConnection(cs);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 20;
            cmd.CommandText = sql;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var n = 0;
            while (await reader.ReadAsync(ct)) n++;
            sb.AppendLine(label + " -> OK rows=" + n);
        }
        catch (Exception ex)
        {
            sb.AppendLine(label + " -> " + FormatEx(ex));
        }
    }

    private static async Task<string> TryInspectAsync(string label, string cs, CancellationToken ct)
    {
        try
        {
            await using var conn = new SqlConnection(cs);
            await conn.OpenAsync(ct);
            var p = await RecoveryRuntimePrivilegePolicy.InspectAsync(conn, ct);
            var ev = RecoveryRuntimePrivilegePolicy.Evaluate(p);
            return label + " -> INSPECT OK; Allowed=" + ev.Allowed +
                   "; dbRoles=[" + string.Join(",", p.PrivilegedDatabaseRoles) + "]" +
                   "; srvRoles=[" + string.Join(",", p.PrivilegedServerRoles) + "]" +
                   "; dbPerms(" + p.DatabasePermissions.Count + ")=[" + string.Join(",", p.DatabasePermissions.Take(15)) + "]" +
                   "; srvPermsCount=" + p.ServerPermissions.Count +
                   "; r=" + p.IsDbDataReader + ",w=" + p.IsDbDataWriter;
        }
        catch (Exception ex)
        {
            return label + " -> " + FormatEx(ex);
        }
    }

    private static string FormatEx(Exception ex)
    {
        var s = new StringBuilder(ex.GetType().Name).Append(": ").Append(Safe(ex.Message, 350));
        if (ex is SqlException sqlEx)
        {
            s.Append(" [Number=").Append(sqlEx.Number).Append(",Class=").Append(sqlEx.Class).Append("]");
            var count = 0;
            foreach (SqlError e in sqlEx.Errors)
            {
                if (count++ >= 3) break;
                s.Append(" | Err#").Append(e.Number).Append(" cls=").Append(e.Class).Append(" st=").Append(e.State)
                 .Append(" line=").Append(e.LineNumber).Append(" src=").Append(e.Source).Append(": ").Append(Safe(e.Message, 260));
            }
        }
        if (ex.InnerException is not null)
        {
            s.Append(" || inner ").Append(ex.InnerException.GetType().Name).Append(": ").Append(Safe(ex.InnerException.Message, 250));
        }
        return s.ToString();
    }

    private static string Safe(string text, int max)
    {
        var clean = (text ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
        return clean.Length > max ? clean[..max] : clean;
    }

    private static string Cap(string text, int max) => text.Length > max ? text[..max] : text;

    private static bool TryBase(out string baseConn)
    {
        baseConn = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER") ?? string.Empty;
        return !string.IsNullOrWhiteSpace(baseConn);
    }

    private static string CsFor(string baseConn, string db)
        => new SqlConnectionStringBuilder(baseConn) { InitialCatalog = db, Pooling = false }.ConnectionString;

    private static string MasterCs(string baseConn) => CsFor(baseConn, "master");

    private static string SqlLoginCs(string dbCs, string user, string pw)
        => new SqlConnectionStringBuilder(dbCs) { IntegratedSecurity = false, UserID = user, Password = pw, Pooling = false }.ConnectionString;

    private static async Task MigrateBaselineAsync(string cs, CancellationToken ct)
    {
        await using var db = new VendorDbContext(RecoveryDbContextOptions.Create(cs, 600));
        var migrator = ((IInfrastructure<IServiceProvider>)db.Database).Instance.GetRequiredService<IMigrator>();
        await migrator.MigrateAsync(BaselineMigration, ct);
    }

    private static async Task CreateDbAsync(string baseConn, string name, CancellationToken ct)
    {
        await using var conn = new SqlConnection(MasterCs(baseConn));
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DECLARE @sql nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@db); EXEC sys.sp_executesql @sql;";
        cmd.Parameters.Add("@db", System.Data.SqlDbType.NVarChar, 128).Value = name;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task CreateLoginAsync(string baseConn, string login, string password, CancellationToken ct)
    {
        await using var conn = new SqlConnection(MasterCs(baseConn));
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DECLARE @sql nvarchar(max) = N'CREATE LOGIN ' + QUOTENAME(@login) + N' WITH PASS' + N'WORD = N' + QUOTENAME(@pw, ''''); EXEC sys.sp_executesql @sql;";
        cmd.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = login;
        cmd.Parameters.Add("@pw", System.Data.SqlDbType.NVarChar, 256).Value = password;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task AddUserRolesAsync(string dbConn, string login, string[] roles, CancellationToken ct)
    {
        await using var conn = new SqlConnection(dbConn);
        await conn.OpenAsync(ct);
        await using (var createUser = conn.CreateCommand())
        {
            createUser.CommandText = "DECLARE @sql nvarchar(max) = N'CREATE USER ' + QUOTENAME(@login) + N' FOR LOGIN ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql;";
            createUser.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = login;
            await createUser.ExecuteNonQueryAsync(ct);
        }
        foreach (var role in roles)
        {
            await using var addRole = conn.CreateCommand();
            addRole.CommandText = "EXEC sys.sp_addrolemember @rolename = @role, @membername = @login;";
            addRole.Parameters.Add("@role", System.Data.SqlDbType.NVarChar, 128).Value = role;
            addRole.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = login;
            await addRole.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task DropDbAsync(string baseConn, string name)
    {
        try
        {
            await using var conn = new SqlConnection(MasterCs(baseConn));
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 60;
            var q = name.Replace("]", "]]", StringComparison.Ordinal);
            cmd.CommandText = $"ALTER DATABASE [{q}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{q}]";
            await cmd.ExecuteNonQueryAsync();
        }
        catch { /* best effort */ }
    }

    private static async Task DropLoginAsync(string baseConn, string login)
    {
        try
        {
            await using var conn = new SqlConnection(MasterCs(baseConn));
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DECLARE @sql nvarchar(max) = N'DROP LOGIN ' + QUOTENAME(@login); EXEC sys.sp_executesql @sql;";
            cmd.Parameters.Add("@login", System.Data.SqlDbType.NVarChar, 128).Value = login;
            await cmd.ExecuteNonQueryAsync();
        }
        catch { /* best effort */ }
    }

    private static string NewTempDir(string prefix)
    {
        var p = Path.Combine(Path.GetTempPath(), $"faranou-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(p);
        return p;
    }

    private static void TryDel(string p)
    {
        try { if (Directory.Exists(p)) Directory.Delete(p, true); } catch { /* best effort */ }
    }

    private static SqlHttpHost CreateHost(string storeRoot, string hostDbConn, string schemaMode = "Confirm")
    {
        var storeDir = Path.Combine(storeRoot, "store");
        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = hostDbConn,
                        ["SchemaUpdate:Mode"] = schemaMode,
                        [DatabaseRecoveryStore.StoreDirectoryConfigKey] = storeDir,
                        ["DataProtection:KeysDirectory"] = Path.Combine(storeRoot, "dp-keys")
                    }));
                webHost.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IHostedService>();
                    services.RemoveAll<IVendorAuditWriter>();
                    services.AddScoped<IVendorAuditWriter, DiagUnavailableAuditWriter>();
                    services.RemoveAll<VendorDatabaseRecoveryChallenge>();
                    services.AddSingleton(new VendorDatabaseRecoveryChallenge(Challenge));
                    services.AddSingleton<IStartupFilter, DiagLoopbackStartupFilter>();
                });
            });
        return new SqlHttpHost(factory);
    }

    private static async Task<(string Token, List<string> Cookies)> TokensAsync(HttpClient client)
    {
        using var response = await client.GetAsync(DatabaseRecoveryEndpoints.AntiforgeryPath);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = doc.RootElement.GetProperty("requestToken").GetString()!;
        var cookies = new List<string>();
        foreach (var header in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : Enumerable.Empty<string>())
        {
            cookies.Add(header.Split(';')[0].Trim());
        }
        return (token, cookies);
    }

    private static async Task<string> SaveAsync(HttpClient client, string server, string db, string user, string pw, string token, List<string> cookies, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, DatabaseRecoveryEndpoints.SaveConnectionPath)
        {
            Content = new StringContent(JsonSerializer.Serialize(new SaveRuntimeConnectionRequest(server, db, "sql", user, pw, true), new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json")
        };
        req.Headers.TryAddWithoutValidation(ChallengeHeader, Challenge);
        req.Headers.TryAddWithoutValidation(AntiforgeryHeader, token);
        req.Headers.TryAddWithoutValidation("Origin", "https://localhost");
        req.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        using var resp = await client.SendAsync(req, ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        string extra = "";
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                string Prop(string n) => doc.RootElement.TryGetProperty(n, out var v) ? (v.GetString() ?? "") : "";
                extra = " errCode=" + Prop("errorCode") + " detail=" + Prop("detail") + " title=" + Prop("title");
            }
        }
        catch { /* ignore */ }
        return ((int)resp.StatusCode).ToString() + " cc=" + (resp.Headers.CacheControl?.ToString() ?? "none") + Safe(extra, 300) + " rawHead=" + Safe(raw, 220);
    }

    private sealed class DiagUnavailableAuditWriter : IVendorAuditWriter
    {
        public Task<VendorAuditWriteResult> AppendAsync(VendorAuditWriteRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Diag unavailable audit");
    }

    private sealed class SqlHttpHost(WebApplicationFactory<Program> factory) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;
        public async ValueTask DisposeAsync() => await Factory.DisposeAsync();
    }

    private sealed class DiagLoopbackStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    context.Connection.RemoteIpAddress ??= IPAddress.Loopback;
                    context.Connection.LocalIpAddress ??= IPAddress.Loopback;
                    await nextMiddleware(context);
                });
                next(app);
            };
    }
}
