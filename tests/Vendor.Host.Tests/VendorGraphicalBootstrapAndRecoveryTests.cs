using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Vendor.Host.Authentication;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Bootstrap;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class VendorGraphicalBootstrapAndRecoveryTests
{
	[Fact]
	public void CredentialsPolicyEnforcesStrongUnpredictablePasswordsAndUsernames()
	{
		Assert.True(VendorSecurityCredentialsPolicy.ValidateUserName("central.admin").IsValid);
		Assert.False(VendorSecurityCredentialsPolicy.ValidateUserName("ab").IsValid);
		Assert.False(VendorSecurityCredentialsPolicy.ValidateUserName("root").IsValid);
		Assert.False(VendorSecurityCredentialsPolicy.ValidateUserName("admin..bad").IsValid);

		Assert.Equal(
			"sara.mohammadi",
			VendorSecurityCredentialsPolicy.SuggestUserName("سارا محمدی", "Sara.Mohammadi@faranou.example"));
		Assert.Equal(
			"central.admin",
			VendorSecurityCredentialsPolicy.SuggestUserName("مدیر مرکزی", null));

		Assert.True(VendorSecurityCredentialsPolicy.EvaluatePassword(
			"Secure-Vendor#2026",
			"central.admin",
			"ops@faranou.example").IsValid);
		Assert.False(VendorSecurityCredentialsPolicy.EvaluatePassword(
			"Short#2026",
			"central.admin",
			"ops@faranou.example").IsValid);
		Assert.False(VendorSecurityCredentialsPolicy.EvaluatePassword(
			"Password-Vendor#2026",
			"central.admin",
			"ops@faranou.example").IsValid);
		Assert.False(VendorSecurityCredentialsPolicy.EvaluatePassword(
			"Central.Admin#2026!X",
			"central.admin",
			"ops@faranou.example").IsValid);
		Assert.False(VendorSecurityCredentialsPolicy.EvaluatePassword(
			"AAAAA-Vendor#2026",
			"central.admin",
			"ops@faranou.example").IsValid);
	}

	[Fact]
	public void RecoveryCodesAndPasswordResetChallengesAreHashedSingleUseAndExpiring()
	{
		var (codes, hashesJson) = VendorSecurityCredentialsPolicy.GenerateRecoveryCodes();
		Assert.Equal(8, codes.Length);
		foreach (var code in codes)
		{
			Assert.DoesNotContain(code, hashesJson, StringComparison.OrdinalIgnoreCase);
		}

		var stored = VendorSecurityCredentialsPolicy.ParseRecoveryCodeHashes(hashesJson);
		Assert.True(VendorSecurityCredentialsPolicy.TryConsumeRecoveryCodeHash(stored, codes[0], out var afterFirstUse));
		Assert.Equal(7, afterFirstUse.Length);
		Assert.False(VendorSecurityCredentialsPolicy.TryConsumeRecoveryCodeHash(afterFirstUse, codes[0], out _));

		var clock = new AdjustableTimeProvider(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
		var (rawToken, challengeJson, _) = VendorSecurityCredentialsPolicy.CreatePasswordRecoveryChallenge(
			clock,
			TimeSpan.FromMinutes(15));
		Assert.DoesNotContain(rawToken, challengeJson, StringComparison.Ordinal);
		Assert.True(VendorSecurityCredentialsPolicy.VerifyPasswordRecoveryChallenge(
			challengeJson,
			rawToken,
			clock.GetUtcNow()));

		clock.Advance(TimeSpan.FromMinutes(16));
		Assert.False(VendorSecurityCredentialsPolicy.VerifyPasswordRecoveryChallenge(
			challengeJson,
			rawToken,
			clock.GetUtcNow()));
	}

	[Fact]
	public async Task GraphicalBootstrapRecoveryMfaAndRateLimitsEnforceEndToEndSecurityContract()
	{
		var cancellationToken = TestContext.Current.CancellationToken;
		var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
		if (string.IsNullOrWhiteSpace(baseConnection))
		{
			if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
			{
				Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for graphical bootstrap integration tests.");
			}

			Assert.Skip("A disposable SQL Server connection is required for graphical bootstrap integration tests.");
			return;
		}

		var databaseName = "FaranouVendorWebBootstrap_" + Guid.NewGuid().ToString("N");
		var testConnection = new SqlConnectionStringBuilder(baseConnection)
		{
			InitialCatalog = databaseName
		}.ConnectionString;

		var clock = new AdjustableTimeProvider(DateTimeOffset.UtcNow);
		var capturedLogs = new CapturingLoggerProvider();
		var spyEmailSender = new SpyVendorEmailSender { IsConfigured = false };

		await CreateDatabaseAsync(baseConnection, databaseName, cancellationToken);
		try
		{
			await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
			{
				webHost.UseSetting("ENVIRONMENT", "Development");
				webHost.ConfigureAppConfiguration((_, config) =>
					config.AddInMemoryCollection(new Dictionary<string, string?>
					{
						["ConnectionStrings:VendorDb"] = testConnection,
						["Bootstrap:Secret"] = null
					}));
				webHost.ConfigureTestServices(services =>
				{
					services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter>(new TestClientIpStartupFilter()));
					services.AddLogging(builder => builder.AddProvider(capturedLogs));
					services.RemoveAll<TimeProvider>();
					services.AddSingleton<TimeProvider>(clock);
					services.RemoveAll<IVendorEmailSender>();
					services.AddSingleton<IVendorEmailSender>(spyEmailSender);
				});
			});

			await using (var migrateScope = factory.Services.CreateAsyncScope())
			{
				var db = migrateScope.ServiceProvider.GetRequiredService<VendorDbContext>();
				await db.Database.MigrateAsync(cancellationToken);
			}

			using var clientA = CreateCookieClient(factory, "127.0.0.10");
			using var clientB = CreateCookieClient(factory, "127.0.0.11");

			// 1. Initial status reports unbootstrapped and email provider unconfigured honestly.
			using (var initialStatus = await clientA.GetAsync("/api/bootstrap/status", cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, initialStatus.StatusCode);
				using var doc = JsonDocument.Parse(await initialStatus.Content.ReadAsStringAsync(cancellationToken));
				Assert.True(doc.RootElement.GetProperty("requiresBootstrap").GetBoolean());
				Assert.True(doc.RootElement.GetProperty("canBootstrap").GetBoolean());
				Assert.False(doc.RootElement.GetProperty("emailProviderConfigured").GetBoolean());
			}

			// 2. Non-loopback host without operator secret fails closed (D-047 boundary preserved).
			using (var remoteClient = factory.CreateClient(new WebApplicationFactoryClientOptions
			{
				BaseAddress = new Uri("https://vendor-public.example.invalid"),
				HandleCookies = true
			}))
			{
				using var remoteStatus = await remoteClient.GetAsync("/api/bootstrap/status", cancellationToken);
				Assert.Equal(HttpStatusCode.OK, remoteStatus.StatusCode);
				using var remoteDoc = JsonDocument.Parse(await remoteStatus.Content.ReadAsStringAsync(cancellationToken));
				Assert.True(remoteDoc.RootElement.GetProperty("requiresBootstrap").GetBoolean());
				Assert.False(remoteDoc.RootElement.GetProperty("canBootstrap").GetBoolean());
				Assert.Equal("operator-secret-missing", remoteDoc.RootElement.GetProperty("deploymentPosture").GetString());
			}

			// 3. Unconfigured Email Provider honestly returns 503 and never fakes dispatch.
			var csrfA = await FetchCsrfAsync(clientA, cancellationToken);
			using (var unconfiguredRecovery = await PostJsonWithCsrfAsync(
				clientA,
				"/api/auth/recovery/password/request",
				new { email = "founder@faranou.example" },
				csrfA,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.ServiceUnavailable, unconfiguredRecovery.StatusCode);
				Assert.Empty(spyEmailSender.ResetLinks);
			}

			// 4. Weak password is rejected without creating an enabled account.
			using (var weakAttempt = await PostJsonWithCsrfAsync(
				clientA,
				"/api/bootstrap/account",
				new
				{
					fullName = "مدیر مرکزی فرانو",
					userName = "central.founder",
					email = "founder@faranou.example",
					password = "Password123456!",
					confirmPassword = "Password123456!"
				},
				csrfA,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.BadRequest, weakAttempt.StatusCode);
			}

			// 5. Concurrent Step 1 attempts across two independent sessions: only one wins the reservation.
			var csrfB = await FetchCsrfAsync(clientB, cancellationToken);
			const string initialStrongPassword = "Kaveh-Vault#2026!Strong";
			var concurrentAccountResponses = await Task.WhenAll(
				PostJsonWithCsrfAsync(
					clientA,
					"/api/bootstrap/account",
					new
					{
						fullName = "مدیر مرکزی فرانو",
						userName = "central.founder",
						email = "founder@faranou.example",
						password = initialStrongPassword,
						confirmPassword = initialStrongPassword
					},
					csrfA,
					cancellationToken),
				PostJsonWithCsrfAsync(
					clientB,
					"/api/bootstrap/account",
					new
					{
						fullName = "رقیب هم‌زمان",
						userName = "competing.founder",
						email = "competing@faranou.example",
						password = initialStrongPassword,
						confirmPassword = initialStrongPassword
					},
					csrfB,
					cancellationToken));

			Assert.Single(concurrentAccountResponses, response => response.StatusCode == HttpStatusCode.OK);
			Assert.Single(concurrentAccountResponses, response => response.StatusCode == HttpStatusCode.Conflict);

			var winningIndex = concurrentAccountResponses[0].StatusCode == HttpStatusCode.OK ? 0 : 1;
			var winningClient = winningIndex == 0 ? clientA : clientB;
			var winningAccountPayload = await concurrentAccountResponses[winningIndex].Content.ReadAsStringAsync(cancellationToken);
			foreach (var item in concurrentAccountResponses)
			{
				item.Dispose();
			}

			string sharedKey;
			string[] recoveryCodes;
			string winningUserName;
			string winningEmail;
			using (var setupDoc = JsonDocument.Parse(winningAccountPayload))
			{
				winningUserName = setupDoc.RootElement.GetProperty("userName").GetString()!;
				winningEmail = setupDoc.RootElement.GetProperty("email").GetString()!;
				sharedKey = setupDoc.RootElement.GetProperty("sharedKey").GetString()!.Replace(" ", string.Empty, StringComparison.Ordinal);
				recoveryCodes = setupDoc.RootElement.GetProperty("recoveryCodes")
					.EnumerateArray()
					.Select(entry => entry.GetString()!)
					.ToArray();
			}

			Assert.Equal(8, recoveryCodes.Length);

			// 6. Wrong TOTP code is rejected and leaves zero enabled admins; completion before MFA verify is forbidden.
			var winningCsrf = await FetchCsrfAsync(winningClient, cancellationToken);
			using (var prematureComplete = await PostJsonWithCsrfAsync(
				winningClient,
				"/api/bootstrap/complete",
				new { },
				winningCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.Forbidden, prematureComplete.StatusCode);
			}

			var validTotp = VendorAuthenticationSecurityTests.GenerateTotpCode(sharedKey);
			var wrongTotp = string.Equals(validTotp, "000000", StringComparison.Ordinal) ? "111111" : "000000";
			using (var invalidTotp = await PostJsonWithCsrfAsync(
				winningClient,
				"/api/bootstrap/verify-mfa",
				new { code = wrongTotp },
				winningCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.BadRequest, invalidTotp.StatusCode);
			}

			await using (var checkScope = factory.Services.CreateAsyncScope())
			{
				var db = checkScope.ServiceProvider.GetRequiredService<VendorDbContext>();
				Assert.False(await db.Users.AsNoTracking().AnyAsync(u => u.IsEnabled, cancellationToken));
			}

			// 7. Valid TOTP verification + completion atomically activates SuperAdmin and establishes MFA session.
			using (var verifyMfa = await PostJsonWithCsrfAsync(
				winningClient,
				"/api/bootstrap/verify-mfa",
				new { code = validTotp },
				winningCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, verifyMfa.StatusCode);
			}

			using (var completeResponse = await PostJsonWithCsrfAsync(
				winningClient,
				"/api/bootstrap/complete",
				new { },
				winningCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, completeResponse.StatusCode);
				using var completeDoc = JsonDocument.Parse(await completeResponse.Content.ReadAsStringAsync(cancellationToken));
				Assert.True(completeDoc.RootElement.GetProperty("completed").GetBoolean());
				Assert.Equal(4, completeDoc.RootElement.GetProperty("stages").GetArrayLength());
			}

			using (var meAfterBootstrap = await winningClient.GetAsync("/api/auth/me", cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, meAfterBootstrap.StatusCode);
				using var meDoc = JsonDocument.Parse(await meAfterBootstrap.Content.ReadAsStringAsync(cancellationToken));
				Assert.Equal(winningUserName, meDoc.RootElement.GetProperty("userName").GetString());
				Assert.True(meDoc.RootElement.GetProperty("totpEnabled").GetBoolean());
				Assert.False(meDoc.RootElement.GetProperty("mustChangePassword").GetBoolean());
				Assert.Equal(8, meDoc.RootElement.GetProperty("recoveryCodesLeft").GetInt32());
				Assert.Equal(
					VendorPermissionCatalog.All.Count,
					meDoc.RootElement.GetProperty("permissions").GetArrayLength());
			}

			// 8. Bootstrap surface is permanently disabled once initial admin exists.
			using (var postBootstrapStatus = await clientA.GetAsync("/api/bootstrap/status", cancellationToken))
			{
				using var statusDoc = JsonDocument.Parse(await postBootstrapStatus.Content.ReadAsStringAsync(cancellationToken));
				Assert.False(statusDoc.RootElement.GetProperty("requiresBootstrap").GetBoolean());
				Assert.False(statusDoc.RootElement.GetProperty("canBootstrap").GetBoolean());
			}

			var freshClient = CreateCookieClient(factory, "127.0.0.12");
			var freshCsrf = await FetchCsrfAsync(freshClient, cancellationToken);
			using (var duplicateBootstrap = await PostJsonWithCsrfAsync(
				freshClient,
				"/api/bootstrap/account",
				new
				{
					fullName = "مهاجم تکراری",
					userName = "second.attacker",
					email = "attacker@faranou.example",
					password = initialStrongPassword,
					confirmPassword = initialStrongPassword
				},
				freshCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.Conflict, duplicateBootstrap.StatusCode);
			}

			// 9. Username & Password recovery with real Email Provider: non-enumerating, expiring, single-use, MFA preserved.
			spyEmailSender.IsConfigured = true;
			using (var nonExistentEmailResponse = await PostJsonWithCsrfAsync(
				freshClient,
				"/api/auth/recovery/password/request",
				new { email = "nobody@faranou.example" },
				freshCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, nonExistentEmailResponse.StatusCode);
				Assert.Empty(spyEmailSender.ResetLinks);
			}

			using (var usernameReminder = await PostJsonWithCsrfAsync(
				freshClient,
				"/api/auth/recovery/username",
				new { email = winningEmail },
				freshCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, usernameReminder.StatusCode);
				Assert.Single(spyEmailSender.UsernameReminders);
				Assert.Equal(winningUserName, spyEmailSender.UsernameReminders.Single().UserName);
			}

			// Issue first reset token and verify expiry after 16 minutes.
			using (var expiredResetReq = await PostJsonWithCsrfAsync(
				freshClient,
				"/api/auth/recovery/password/request",
				new { email = winningEmail },
				freshCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, expiredResetReq.StatusCode);
			}

			var (expiredUserId, expiredToken) = ParseResetFragment(spyEmailSender.ResetLinks.Last().Uri);
			clock.Advance(TimeSpan.FromMinutes(16));

			const string recoveredPassword = "Recovered-Vault#2026!Safe";
			using (var expiredConfirm = await PostJsonWithCsrfAsync(
				freshClient,
				"/api/auth/recovery/password/confirm",
				new
				{
					userId = expiredUserId,
					token = expiredToken,
					newPassword = recoveredPassword,
					confirmPassword = recoveredPassword
				},
				freshCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.BadRequest, expiredConfirm.StatusCode);
			}

			// Issue fresh reset token on clean client to avoid per-IP recovery window exhaustion, confirm once, and verify replay is rejected.
			using var recoveryClient2 = CreateCookieClient(factory, "127.0.0.2");
			var csrfR2 = await FetchCsrfAsync(recoveryClient2, cancellationToken);
			using (var validResetReq = await PostJsonWithCsrfAsync(
				recoveryClient2,
				"/api/auth/recovery/password/request",
				new { email = winningEmail },
				csrfR2,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, validResetReq.StatusCode);
			}

			var (validUserId, validToken) = ParseResetFragment(spyEmailSender.ResetLinks.Last().Uri);
			using (var validConfirm = await PostJsonWithCsrfAsync(
				recoveryClient2,
				"/api/auth/recovery/password/confirm",
				new
				{
					userId = validUserId,
					token = validToken,
					newPassword = recoveredPassword,
					confirmPassword = recoveredPassword
				},
				csrfR2,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, validConfirm.StatusCode);
			}

			using (var replayConfirm = await PostJsonWithCsrfAsync(
				recoveryClient2,
				"/api/auth/recovery/password/confirm",
				new
				{
					userId = validUserId,
					token = validToken,
					newPassword = "Another-Vault#2026!Safe",
					confirmPassword = "Another-Vault#2026!Safe"
				},
				csrfR2,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.BadRequest, replayConfirm.StatusCode);
			}

			// 10. Sign in with new password + single-use MFA Recovery Code, verify replay fails, and verify rate limit + zero secret leakage.
			using var mfaRecoveryClient = CreateCookieClient(factory, "127.0.0.3");
			var mfaCsrf = await FetchCsrfAsync(mfaRecoveryClient, cancellationToken);
			using (var pwStep = await PostJsonWithCsrfAsync(
				mfaRecoveryClient,
				"/api/auth/password",
				new { userName = winningUserName, password = recoveredPassword },
				mfaCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, pwStep.StatusCode);
				using var pwDoc = JsonDocument.Parse(await pwStep.Content.ReadAsStringAsync(cancellationToken));
				Assert.True(pwDoc.RootElement.GetProperty("requiresSecondFactor").GetBoolean());
			}

			var twoFactorCsrf = await FetchCsrfAsync(mfaRecoveryClient, cancellationToken);
			using (var redeemCode = await PostJsonWithCsrfAsync(
				mfaRecoveryClient,
				"/api/auth/recovery-code/verify",
				new { recoveryCode = recoveryCodes[0] },
				twoFactorCsrf,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, redeemCode.StatusCode);
				using var redeemDoc = JsonDocument.Parse(await redeemCode.Content.ReadAsStringAsync(cancellationToken));
				Assert.Equal(7, redeemDoc.RootElement.GetProperty("remainingRecoveryCodes").GetInt32());
			}

			using (var meViaRecoveryCode = await mfaRecoveryClient.GetAsync("/api/auth/me", cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, meViaRecoveryCode.StatusCode);
			}

			// Replay of consumed recovery code must fail on a new login challenge.
			using var replayMfaClient = CreateCookieClient(factory, "127.0.0.4");
			var replayCsrf1 = await FetchCsrfAsync(replayMfaClient, cancellationToken);
			using (var pwStep2 = await PostJsonWithCsrfAsync(
				replayMfaClient,
				"/api/auth/password",
				new { userName = winningUserName, password = recoveredPassword },
				replayCsrf1,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.OK, pwStep2.StatusCode);
			}

			var replayCsrf2 = await FetchCsrfAsync(replayMfaClient, cancellationToken);
			using (var replayRedeem = await PostJsonWithCsrfAsync(
				replayMfaClient,
				"/api/auth/recovery-code/verify",
				new { recoveryCode = recoveryCodes[0] },
				replayCsrf2,
				cancellationToken))
			{
				Assert.Equal(HttpStatusCode.Unauthorized, replayRedeem.StatusCode);
			}

			// Rate limiting on recovery endpoint triggers 429 on 6th attempt within 1 minute.
			using var burstClient = CreateCookieClient(factory, "127.0.0.5");
			var burstStatuses = new List<HttpStatusCode>();
			for (var i = 0; i < 6; i++)
			{
				using var burstResp = await burstClient.PostAsJsonAsync(
					"/api/auth/recovery/username",
					new { email = "burst@faranou.example" },
					cancellationToken);
				burstStatuses.Add(burstResp.StatusCode);
			}

			Assert.Equal(HttpStatusCode.TooManyRequests, burstStatuses[^1]);

			// Verify audit hash chain integrity and zero secret leakage in logs or audit rows.
			await using (var auditScope = factory.Services.CreateAsyncScope())
			{
				var db = auditScope.ServiceProvider.GetRequiredService<VendorDbContext>();
				var chain = await VendorAuditChainVerifier.VerifyAsync(db, cancellationToken);
				Assert.True(chain.IsValid, chain.FailureCode);

				var serializedAudit = JsonSerializer.Serialize(await db.AuditEvents.AsNoTracking().ToListAsync(cancellationToken));
				var combinedLogs = string.Join("\n", capturedLogs.Messages);
				foreach (var secretValue in new[] { initialStrongPassword, recoveredPassword, sharedKey, validToken, recoveryCodes[0] })
				{
					Assert.DoesNotContain(secretValue, serializedAudit, StringComparison.OrdinalIgnoreCase);
					Assert.DoesNotContain(secretValue, combinedLogs, StringComparison.OrdinalIgnoreCase);
				}
			}

			freshClient.Dispose();
		}
		finally
		{
			await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
		}
	}

	private static HttpClient CreateCookieClient(WebApplicationFactory<Program> factory, string? loopbackIp = null)
	{
		var client = factory.CreateClient(new WebApplicationFactoryClientOptions
		{
			BaseAddress = new Uri("https://localhost"),
			HandleCookies = true
		});
		if (!string.IsNullOrWhiteSpace(loopbackIp))
		{
			client.DefaultRequestHeaders.Add("X-Test-Client-Ip", loopbackIp);
		}

		return client;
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

	private static async Task<string> FetchCsrfAsync(HttpClient client, CancellationToken cancellationToken)
	{
		using var response = await client.GetAsync("/api/auth/antiforgery", cancellationToken);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
		return doc.RootElement.GetProperty("requestToken").GetString()!;
	}

	private static Task<HttpResponseMessage> PostJsonWithCsrfAsync(
		HttpClient client,
		string path,
		object payload,
		string csrfToken,
		CancellationToken cancellationToken)
	{
		var message = new HttpRequestMessage(HttpMethod.Post, path)
		{
			Content = JsonContent.Create(payload)
		};
		message.Headers.Add("X-CSRF-TOKEN", csrfToken);
		return client.SendAsync(message, cancellationToken);
	}

	private static (string UserId, string Token) ParseResetFragment(Uri resetUri)
	{
		var fragment = resetUri.Fragment.TrimStart('#');
		var pairs = fragment.Split('&', StringSplitOptions.RemoveEmptyEntries)
			.Select(part => part.Split('=', 2))
			.ToDictionary(parts => parts[0], parts => Uri.UnescapeDataString(parts[1]), StringComparer.Ordinal);
		return (pairs["uid"], pairs["token"]);
	}

	private static async Task CreateDatabaseAsync(
		string baseConnection,
		string databaseName,
		CancellationToken cancellationToken)
	{
		var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" }.ConnectionString;
		await using var connection = new SqlConnection(master);
		await connection.OpenAsync(cancellationToken);
		await using var command = connection.CreateCommand();
		command.CommandText = $"CREATE DATABASE [{databaseName}];";
		await command.ExecuteNonQueryAsync(cancellationToken);
	}

	private static async Task DropDatabaseAsync(
		string baseConnection,
		string databaseName,
		CancellationToken cancellationToken)
	{
		var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" }.ConnectionString;
		await using var connection = new SqlConnection(master);
		await connection.OpenAsync(cancellationToken);
		await using var command = connection.CreateCommand();
		command.CommandText = $"""
			IF DB_ID(N'{databaseName}') IS NOT NULL
			BEGIN
				ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
				DROP DATABASE [{databaseName}];
			END
			""";
		await command.ExecuteNonQueryAsync(cancellationToken);
	}

	private sealed class AdjustableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
	{
		private long _utcTicks = initialUtc.UtcDateTime.Ticks;

		public override DateTimeOffset GetUtcNow() =>
			new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

		public void Advance(TimeSpan delta) =>
			Interlocked.Add(ref _utcTicks, delta.Ticks);
	}

	private sealed class SpyVendorEmailSender : IVendorEmailSender
	{
		public bool IsConfigured { get; set; }

		public ConcurrentQueue<(string Email, string UserName)> UsernameReminders { get; } = new();

		public ConcurrentQueue<(string Email, Uri Uri, DateTimeOffset ExpiresAtUtc)> ResetLinks { get; } = new();

		public Task SendUsernameReminderAsync(
			string recipientEmail,
			string userName,
			CancellationToken cancellationToken = default)
		{
			UsernameReminders.Enqueue((recipientEmail, userName));
			return Task.CompletedTask;
		}

		public Task SendPasswordResetLinkAsync(
			string recipientEmail,
			Uri resetUri,
			DateTimeOffset expiresAtUtc,
			CancellationToken cancellationToken = default)
		{
			ResetLinks.Enqueue((recipientEmail, resetUri, expiresAtUtc));
			return Task.CompletedTask;
		}
	}

	private sealed class CapturingLoggerProvider : ILoggerProvider
	{
		public ConcurrentQueue<string> Messages { get; } = new();

		public ILogger CreateLogger(string categoryName) => new EntryLogger(Messages);

		public void Dispose() { }

		private sealed class EntryLogger(ConcurrentQueue<string> sink) : ILogger
		{
			public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

			public bool IsEnabled(LogLevel logLevel) => true;

			public void Log<TState>(
				LogLevel logLevel,
				EventId eventId,
				TState state,
				Exception? exception,
				Func<TState, Exception?, string> formatter) =>
				sink.Enqueue(formatter(state, exception));
		}
	}
}
