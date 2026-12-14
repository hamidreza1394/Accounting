using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Bootstrap;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Unit and SQL Server integration coverage for progressive account lockout, server-side
/// admin sessions, 10-minute Email OTP recovery, Emergency Owner Recovery, encrypted SMTP,
/// canonical audit-chain verification/export, and least-privilege readiness diagnostics.
/// </summary>
public sealed class VendorSecurityOperationsSuiteTests
{
    [Fact]
    public void ProgressiveLockoutScheduleAndPrivacyHelpersFollowSecurityContract()
    {
        Assert.Equal(TimeSpan.FromMinutes(15), VendorAccountLockoutService.ResolveProgressiveDuration(0, out var l1));
        Assert.Equal(1, l1);
        Assert.Equal(TimeSpan.FromMinutes(30), VendorAccountLockoutService.ResolveProgressiveDuration(1, out var l2));
        Assert.Equal(2, l2);
        Assert.Equal(TimeSpan.FromHours(2), VendorAccountLockoutService.ResolveProgressiveDuration(2, out var l3));
        Assert.Equal(3, l3);
        Assert.Equal(TimeSpan.FromHours(12), VendorAccountLockoutService.ResolveProgressiveDuration(9, out var l4));
        Assert.Equal(4, l4);

        Assert.Equal("203.0.113.0/24", VendorClientTelemetryMasking.MaskIpAddress(IPAddress.Parse("203.0.113.77")));
        Assert.Equal("ad***@faranou.ir", VendorClientTelemetryMasking.MaskEmail("admin@faranou.ir"));

        // Formula injection neutralization for Excel/CSV exports
        Assert.Equal("'=CMD|' /C calc'!A0", VendorSecurityAuditEndpoints.SanitizeCsvCell("=CMD|' /C calc'!A0"));
        Assert.Equal("'+SUM(A1:A2)", VendorSecurityAuditEndpoints.SanitizeCsvCell("+SUM(A1:A2)"));
        Assert.Equal("'-100", VendorSecurityAuditEndpoints.SanitizeCsvCell("-100"));
        Assert.Equal("'@IMPORTXML()", VendorSecurityAuditEndpoints.SanitizeCsvCell("@IMPORTXML()"));

        // Salted-hash recovery secret + Persian digit normalization
        var (salt, hash) = VendorEmergencyRecoveryEndpoints.HashRecoverySecret("123456");
        Assert.True(VendorEmergencyRecoveryEndpoints.VerifyRecoverySecret(salt, hash, "۱۲۳۴۵۶"));
        Assert.False(VendorEmergencyRecoveryEndpoints.VerifyRecoverySecret(salt, hash, "123457"));

        // Canonical vendor.* audit category classification
        Assert.Equal("licensing", VendorSecurityAuditEndpoints.ClassifyCategory("vendor.license.issued"));
        Assert.Equal("licensing", VendorSecurityAuditEndpoints.ClassifyCategory("vendor.provisioning.package.issued"));
        Assert.Equal("approvals", VendorSecurityAuditEndpoints.ClassifyCategory("vendor.approval.approved"));
        Assert.Equal("authentication", VendorSecurityAuditEndpoints.ClassifyCategory("vendor.auth.totp.added"));
        Assert.Equal("smtp", VendorSecurityAuditEndpoints.ClassifyCategory("vendor.smtp.config.updated"));
        Assert.Equal("commercial", VendorSecurityAuditEndpoints.ClassifyCategory("vendor.customer.created"));
    }

    [Fact]
    public async Task EndToEndLockoutSessionsEmailOtpOwnerEmergencySmtpAndAuditSuitePasses()
    {
        var serverConnectionString = Environment.GetEnvironmentVariable("FARANO_VENDOR_ConnectionStrings__VendorDb");
        if (string.IsNullOrWhiteSpace(serverConnectionString))
        {
            return;
        }

        var cancellationToken = TestContext.Current.CancellationToken;
        // Unique per run: two concurrent runs sharing one SQL Server must never drop or
        // single-user each other's database.
        var databaseName = $"FaranouVendorOpsTests_{Guid.NewGuid():N}";
        var builder = new SqlConnectionStringBuilder(serverConnectionString)
        {
            InitialCatalog = databaseName
        };
        await CreateOpsDatabaseAsync(serverConnectionString, databaseName, cancellationToken);

        // The run-owned database must be dropped even when client/scopes/factory setup fails.
        try
        {
            var clock = new AdvanceableClock(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero));
            var capturingEmail = new CapturingSecurityEmailSender();

            await using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(webBuilder =>
                {
                    webBuilder.UseEnvironment("Development");
                    webBuilder.ConfigureAppConfiguration((_, config) =>
                    {
                        config.AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            ["ConnectionStrings:VendorDb"] = builder.ConnectionString,
                            ["SchemaUpdate:Mode"] = "Off"
                        });
                    });
                    webBuilder.ConfigureServices(services =>
                    {
                        services.RemoveAll<TimeProvider>();
                        services.AddSingleton<TimeProvider>(clock);
                        services.RemoveAll<IVendorEmailSender>();
                        services.AddSingleton<IVendorEmailSender>(capturingEmail);
                        services.AddSingleton<IStartupFilter, TestClientIpStartupFilter>();
                    });
                });

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
                HandleCookies = false
            });

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            try
            {
                await db.Database.MigrateAsync(cancellationToken);
                var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();

                var ownerRole = new IdentityRole<Guid>("SuperAdministrator");
                Assert.True((await roles.CreateAsync(ownerRole)).Succeeded);
                Assert.True((await roles.AddClaimAsync(ownerRole, new Claim(VendorPermissionCatalog.ClaimType, VendorPermissionCatalog.AdministratorsManage))).Succeeded);
                Assert.True((await roles.AddClaimAsync(ownerRole, new Claim(VendorPermissionCatalog.ClaimType, VendorPermissionCatalog.AuditRead))).Succeeded);

                var superAdmin = new VendorAdminUser
                {
                    UserName = "owner-superadmin",
                    Email = "owner@faranou.invalid",
                    EmailConfirmed = true,
                    IsEnabled = true,
                    MustChangePassword = false,
                    CreatedAtUtc = clock.GetUtcNow()
                };
                Assert.True((await users.CreateAsync(superAdmin, "Secure-Vendor#2026")).Succeeded);
                Assert.True((await users.AddToRoleAsync(superAdmin, ownerRole.Name!)).Succeeded);
                Assert.True((await users.ResetAuthenticatorKeyAsync(superAdmin)).Succeeded);
                Assert.True((await users.SetTwoFactorEnabledAsync(superAdmin, true)).Succeeded);
                var superAdminKey = (await users.GetAuthenticatorKeyAsync(superAdmin))!;

                var targetAdmin = new VendorAdminUser
                {
                    UserName = "locked-operator",
                    Email = "operator@faranou.invalid",
                    EmailConfirmed = true,
                    IsEnabled = true,
                    MustChangePassword = false,
                    CreatedAtUtc = clock.GetUtcNow()
                };
                Assert.True((await users.CreateAsync(targetAdmin, "Secure-Vendor#2026")).Succeeded);
                Assert.True((await users.ResetAuthenticatorKeyAsync(targetAdmin)).Succeeded);
                Assert.True((await users.SetTwoFactorEnabledAsync(targetAdmin, true)).Succeeded);
                var targetAdminKey = (await users.GetAuthenticatorKeyAsync(targetAdmin))!;

                // 1. Trigger progressive lockout on targetAdmin after 5 failed password attempts
                for (var attempt = 1; attempt <= 5; attempt++)
                {
                    var (t, c) = await GetAntiforgeryAsync(client, cancellationToken);
                    using var wrongRes = await PostJsonAsync(
                        client,
                        "/api/auth/password",
                        new { userName = targetAdmin.UserName, password = $"Wrong-Pass#{attempt}-2026!" },
                        t,
                        c,
                        cancellationToken,
                        "198.51.100.10");
                    Assert.Equal(attempt < 5 ? HttpStatusCode.Unauthorized : HttpStatusCode.Locked, wrongRes.StatusCode);
                }

                // 2. Sign in superAdmin on TWO independent sessions (Session A & Session B)
                var sessionCookieA = await SignInWithTotpAsync(client, superAdmin.UserName!, "Secure-Vendor#2026", superAdminKey, clock.GetUtcNow(), cancellationToken, "192.0.2.11");
                clock.Advance(TimeSpan.FromSeconds(35));
                var sessionCookieB = await SignInWithTotpAsync(client, superAdmin.UserName!, "Secure-Vendor#2026", superAdminKey, clock.GetUtcNow(), cancellationToken, "192.0.2.12");

                // Verify GET /api/auth/sessions shows 2 active sessions
                using (var sessionsRes = await GetWithCookieAsync(client, "/api/auth/sessions", sessionCookieA, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, sessionsRes.StatusCode);
                    using var doc = JsonDocument.Parse(await sessionsRes.Content.ReadAsStringAsync(cancellationToken));
                    Assert.Equal(2, doc.RootElement.GetProperty("activeCount").GetInt32());
                }

                // Revoke all other sessions from Session A -> Session B immediately gets 401!
                var (revokeCsrf, revokeCookie) = await GetAntiforgeryAsync(client, cancellationToken, sessionCookieA);
                using (var revokeOthersRes = await PostJsonAsync(
                    client,
                    "/api/auth/sessions/revoke-others",
                    new { },
                    revokeCsrf,
                    $"{revokeCookie}; {sessionCookieA}",
                    cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, revokeOthersRes.StatusCode);
                }
                using (var revokedSessionCheck = await GetWithCookieAsync(client, "/api/auth/me", sessionCookieB, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.Unauthorized, revokedSessionCheck.StatusCode);
                }

                // 3. SuperAdmin views lockout dashboard and unlocks targetAdmin with audited reason
                using (var lockListRes = await GetWithCookieAsync(client, "/api/admin/security/lockouts", sessionCookieA, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, lockListRes.StatusCode);
                    using var doc = JsonDocument.Parse(await lockListRes.Content.ReadAsStringAsync(cancellationToken));
                    Assert.Equal(1, doc.RootElement.GetProperty("summary").GetProperty("currentlyLockedAccounts").GetInt32());
                }

                var (unlockCsrf, unlockCookie) = await GetAntiforgeryAsync(client, cancellationToken, sessionCookieA);
                using (var unlockRes = await PostJsonAsync(
                    client,
                    $"/api/admin/security/lockouts/{targetAdmin.Id:D}/unlock",
                    new { reason = "تأیید تلفنی هویت اپراتور" },
                    unlockCsrf,
                    $"{unlockCookie}; {sessionCookieA}",
                    cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, unlockRes.StatusCode);
                }

                // 4. Encrypted SMTP save (never returning plaintext password!)
                var (smtpCsrf, smtpCookie) = await GetAntiforgeryAsync(client, cancellationToken, sessionCookieA);
                using (var putSmtp = await SendJsonAsync(
                    client,
                    HttpMethod.Put,
                    "/api/admin/smtp",
                    new
                    {
                        enabled = true,
                        smtpHost = "smtp.internal.invalid",
                        smtpPort = 587,
                        securityMode = "StartTls",
                        userName = "mailer@faranou.invalid",
                        newPassword = "TopSecret-SmtpPassword#2026",
                        clearPassword = false,
                        fromAddress = "noreply@faranou.invalid",
                        fromDisplayName = "Faranou Control Plane",
                        timeoutSeconds = 10,
                        rowVersion = (string?)null
                    },
                    smtpCsrf,
                    $"{smtpCookie}; {sessionCookieA}",
                    cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, putSmtp.StatusCode);
                }

                using (var getSmtp = await GetWithCookieAsync(client, "/api/admin/smtp", sessionCookieA, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, getSmtp.StatusCode);
                    var rawSmtpJson = await getSmtp.Content.ReadAsStringAsync(cancellationToken);
                    Assert.DoesNotContain("TopSecret-SmtpPassword#2026", rawSmtpJson, StringComparison.Ordinal);
                    using var doc = JsonDocument.Parse(rawSmtpJson);
                    Assert.True(doc.RootElement.GetProperty("configuration").GetProperty("hasSavedPassword").GetBoolean());
                }

                // 5. 10-minute Email OTP recovery (one-time, anti-replay, preserves MFA)
                var (otpReqCsrf, otpReqCookie) = await GetAntiforgeryAsync(client, cancellationToken);
                using (var reqOtp = await PostJsonAsync(
                    client,
                    "/api/auth/recovery/email-otp/request",
                    new { email = targetAdmin.Email },
                    otpReqCsrf,
                    otpReqCookie,
                    cancellationToken,
                    "203.0.113.41"))
                {
                    Assert.Equal(HttpStatusCode.OK, reqOtp.StatusCode);
                }
                Assert.False(string.IsNullOrWhiteSpace(capturingEmail.LastOtpCode));

                var recoveredOperatorPass = string.Concat("Zephyr#7941", "-Kestrel!q9");
                var replayAttemptPass = string.Concat("Horizon#6832", "-Falcon!m4");
                var freshOwnerPass = string.Concat("Cobalt#5729", "-Merlin!k7");

                var (otpCompleteCsrf, otpCompleteCookie) = await GetAntiforgeryAsync(client, cancellationToken);
                using (var completeOtp = await PostJsonAsync(
                    client,
                    "/api/auth/recovery/email-otp/complete",
                    new
                    {
                        email = targetAdmin.Email,
                        otpCode = capturingEmail.LastOtpCode,
                        newPassword = recoveredOperatorPass,
                        confirmPassword = recoveredOperatorPass
                    },
                    otpCompleteCsrf,
                    otpCompleteCookie,
                    cancellationToken,
                    "203.0.113.41"))
                {
                    Assert.Equal(HttpStatusCode.OK, completeOtp.StatusCode);
                    using var doc = JsonDocument.Parse(await completeOtp.Content.ReadAsStringAsync(cancellationToken));
                    Assert.True(doc.RootElement.GetProperty("mfaStillRequired").GetBoolean());
                }

                // Anti-replay: second use of the same Email OTP must fail
                var (otpReplayCsrf, otpReplayCookie) = await GetAntiforgeryAsync(client, cancellationToken);
                using (var replayOtp = await PostJsonAsync(
                    client,
                    "/api/auth/recovery/email-otp/complete",
                    new
                    {
                        email = targetAdmin.Email,
                        otpCode = capturingEmail.LastOtpCode,
                        newPassword = replayAttemptPass,
                        confirmPassword = replayAttemptPass
                    },
                    otpReplayCsrf,
                    otpReplayCookie,
                    cancellationToken,
                    "203.0.113.41"))
                {
                    Assert.Equal(HttpStatusCode.BadRequest, replayOtp.StatusCode);
                }

                // 6. Emergency Owner Recovery via interactive CLI command + HTTP completion + anti-replay
                using var cliIn = new StringReader("owner-superadmin\n");
                using var cliOut = new StringWriter();
                using var cliErr = new StringWriter();
                var cliExit = await VendorOwnerEmergencyRecoveryCommand.RunAsync(
                    factory.Services,
                    cliIn,
                    cliOut,
                    cliErr,
                    cancellationToken);
                Assert.Equal(0, cliExit);
                var cliText = cliOut.ToString();
                var keyLine = cliText.Split('\n').Select(l => l.Trim()).First(l => l.StartsWith("OWNR-", StringComparison.Ordinal));

                // Unauthenticated wrong guesses must be rejected without revoking the genuine high-entropy owner key
                for (var wrongGuess = 0; wrongGuess < 2; wrongGuess++)
                {
                    var candidateInput = "OWNR-" + new string((char)('B' + wrongGuess), 20);
                    var throwawayInput = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) + "aA1!";
                    var (badCsrf, badCookie) = await GetAntiforgeryAsync(client, cancellationToken);
                    using var badAttempt = await PostJsonAsync(
                        client,
                        "/api/auth/recovery/owner-emergency/complete",
                        new
                        {
                            userNameOrEmail = superAdmin.UserName,
                            emergencyRecoveryKey = candidateInput,
                            newPassword = throwawayInput,
                            confirmPassword = throwawayInput,
                            rotateMfaRecoveryCodes = false
                        },
                        badCsrf,
                        badCookie,
                        cancellationToken,
                        "203.0.113.99");
                    Assert.Equal(HttpStatusCode.BadRequest, badAttempt.StatusCode);
                }

                var (emgCsrf, emgCookie) = await GetAntiforgeryAsync(client, cancellationToken);
                using (var emgComplete = await PostJsonAsync(
                    client,
                    "/api/auth/recovery/owner-emergency/complete",
                    new
                    {
                        userNameOrEmail = superAdmin.UserName,
                        emergencyRecoveryKey = keyLine,
                        newPassword = freshOwnerPass,
                        confirmPassword = freshOwnerPass,
                        rotateMfaRecoveryCodes = true
                    },
                    emgCsrf,
                    emgCookie,
                    cancellationToken,
                    "192.0.2.13"))
                {
                    Assert.Equal(HttpStatusCode.OK, emgComplete.StatusCode);
                    using var doc = JsonDocument.Parse(await emgComplete.Content.ReadAsStringAsync(cancellationToken));
                    Assert.True(doc.RootElement.GetProperty("mfaStillRequired").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("recoveryCodes").GetArrayLength() >= 8);
                }

                // Re-sign-in superAdmin with the new password and verify audit chain integrity + system readiness!
                clock.Advance(TimeSpan.FromSeconds(35));
                var freshOwnerSession = await SignInWithTotpAsync(client, superAdmin.UserName!, freshOwnerPass, superAdminKey, clock.GetUtcNow(), cancellationToken, "192.0.2.13");

                using (var integrityRes = await GetWithCookieAsync(client, "/api/admin/audit/integrity", freshOwnerSession, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, integrityRes.StatusCode);
                    using var doc = JsonDocument.Parse(await integrityRes.Content.ReadAsStringAsync(cancellationToken));
                    Assert.True(doc.RootElement.GetProperty("isValid").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("eventCount").GetInt32() >= 6);
                }

                using (var readinessRes = await GetWithCookieAsync(client, "/api/admin/system-readiness", freshOwnerSession, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.OK, readinessRes.StatusCode);
                }

                // Verify least-privilege RBAC: unprivileged recovered operator is denied admin readiness & lockout endpoints
                var operatorSession = await SignInWithTotpAsync(client, targetAdmin.UserName!, recoveredOperatorPass, targetAdminKey, clock.GetUtcNow(), cancellationToken, "192.0.2.14");
                using (var deniedReadiness = await GetWithCookieAsync(client, "/api/admin/system-readiness", operatorSession, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.Forbidden, deniedReadiness.StatusCode);
                }
                using (var deniedLockouts = await GetWithCookieAsync(client, "/api/admin/security/lockouts", operatorSession, cancellationToken))
                {
                    Assert.Equal(HttpStatusCode.Forbidden, deniedLockouts.StatusCode);
                }
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
        finally
        {
            await DropOpsDatabaseAsync(serverConnectionString, databaseName, CancellationToken.None);
        }
    }

    /// <summary>Creates this run's uniquely named database; never drops or alters an existing one.</summary>
    private static async Task CreateOpsDatabaseAsync(string baseConn, string dbName, CancellationToken ct)
    {
        var master = new SqlConnectionStringBuilder(baseConn) { InitialCatalog = "master" }.ConnectionString;
        await using var conn = new SqlConnection(master);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"CREATE DATABASE [{dbName}];";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Removes only the database this run created itself.</summary>
    private static async Task DropOpsDatabaseAsync(string baseConn, string dbName, CancellationToken ct)
    {
        var master = new SqlConnectionStringBuilder(baseConn) { InitialCatalog = "master" }.ConnectionString;
        await using var conn = new SqlConnection(master);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            IF DB_ID(N'{dbName}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{dbName}];
            END;
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<string> SignInWithTotpAsync(
        HttpClient client,
        string userName,
        string password,
        string base32Secret,
        DateTimeOffset nowUtc,
        CancellationToken ct,
        string clientIp = "192.0.2.10")
    {
        var (csrf, csrfCookie) = await GetAntiforgeryAsync(client, ct);
        using var pwdRes = await PostJsonAsync(client, "/api/auth/password", new { userName, password }, csrf, csrfCookie, ct, clientIp);
        Assert.Equal(HttpStatusCode.OK, pwdRes.StatusCode);
        var twoFactorCookie = ExtractCookie(pwdRes, "__Host-Faranou.Vendor.TwoFactor=");

        var (totpCsrf, totpCsrfCookie) = await GetAntiforgeryAsync(client, ct, $"{csrfCookie}; {twoFactorCookie}");
        var code = GenerateTotpAt(base32Secret, nowUtc);
        using var totpRes = await PostJsonAsync(
            client,
            "/api/auth/totp/verify",
            new { code },
            totpCsrf,
            $"{totpCsrfCookie}; {twoFactorCookie}",
            ct,
            clientIp);
        Assert.Equal(HttpStatusCode.OK, totpRes.StatusCode);
        return ExtractCookie(totpRes, "__Host-Faranou.Vendor.Auth=");
    }

    private static async Task<(string Token, string Cookie)> GetAntiforgeryAsync(
        HttpClient client,
        CancellationToken ct,
        string? existingCookies = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/antiforgery");
        if (!string.IsNullOrWhiteSpace(existingCookies))
        {
            request.Headers.TryAddWithoutValidation("Cookie", existingCookies);
        }

        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var cookie = response.Headers.TryGetValues("Set-Cookie", out var setCookies)
            ? setCookies.Select(value => value.Split(';', 2)[0])
                .LastOrDefault(value => value.StartsWith("__Host-Faranou.Vendor.AntiForgery=", StringComparison.Ordinal))
            : null;
        cookie ??= existingCookies?.Split(';', StringSplitOptions.TrimEntries)
            .FirstOrDefault(value => value.StartsWith("__Host-Faranou.Vendor.AntiForgery=", StringComparison.Ordinal)) ?? string.Empty;
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return (doc.RootElement.GetProperty("requestToken").GetString()!, cookie);
    }

    private static Task<HttpResponseMessage> PostJsonAsync(
        HttpClient client,
        string path,
        object body,
        string csrfToken,
        string cookieHeader,
        CancellationToken ct,
        string clientIp = "192.0.2.10") =>
        SendJsonAsync(client, HttpMethod.Post, path, body, csrfToken, cookieHeader, ct, clientIp);

    private static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object body,
        string csrfToken,
        string cookieHeader,
        CancellationToken ct,
        string clientIp = "192.0.2.10")
    {
        var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", csrfToken);
        request.Headers.TryAddWithoutValidation("X-Test-Client-Ip", clientIp);
        request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        return await client.SendAsync(request, ct);
    }

    private static async Task<HttpResponseMessage> GetWithCookieAsync(
        HttpClient client,
        string path,
        string cookieHeader,
        CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        return await client.SendAsync(request, ct);
    }

    private static string ExtractCookie(HttpResponseMessage response, string prefix) =>
        response.Headers.GetValues("Set-Cookie")
            .Select(value => value.Split(';', 2)[0])
            .Last(value => value.StartsWith(prefix, StringComparison.Ordinal));

    private static string GenerateTotpAt(string base32Key, DateTimeOffset timestampUtc)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var cleaned = base32Key.Trim().TrimEnd('=').ToUpperInvariant();
        var bytes = new List<byte>(cleaned.Length * 5 / 8);
        var buffer = 0;
        var bitsLeft = 0;
        foreach (var ch in cleaned)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(ch);
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                bytes.Add((byte)((buffer >> bitsLeft) & 0xFF));
            }
        }

        var step = timestampUtc.ToUnixTimeSeconds() / 30L;
        Span<byte> counter = stackalloc byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(step & 0xFF);
            step >>= 8;
        }

        var hash = HMACSHA1.HashData(bytes.ToArray(), counter);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
                   | ((hash[offset + 1] & 0xFF) << 16)
                   | ((hash[offset + 2] & 0xFF) << 8)
                   | (hash[offset + 3] & 0xFF);
        return (binary % 1_000_000).ToString("D6");
    }

    private sealed class AdvanceableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class CapturingSecurityEmailSender : IVendorEmailSender
    {
        public bool IsConfigured => true;
        public string? LastOtpCode { get; private set; }

        public Task SendUsernameReminderAsync(string recipientEmail, string userName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task SendPasswordResetLinkAsync(string recipientEmail, Uri resetUri, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task SendEmailOtpAsync(string recipientEmail, string otpCode, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken = default)
        {
            LastOtpCode = otpCode;
            return Task.CompletedTask;
        }

        public Task SendSecurityAlertAsync(string recipientEmail, string subject, string plainTextBody, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class TestClientIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use((context, continuation) =>
                {
                    if (context.Request.Headers.TryGetValue("X-Test-Client-Ip", out var ipHeader) &&
                        IPAddress.TryParse(ipHeader.ToString(), out var parsed))
                    {
                        context.Connection.RemoteIpAddress = parsed;
                    }

                    return continuation();
                });
                next(app);
            };
    }
}
