using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// A normal user without any Company or FiscalPeriod, exercised through the real pipeline: real login form
/// post, real cookie authentication, real <c>SessionValidator</c> on every request and the real database
/// (SQL Server when available, otherwise the in-memory fallback of <see cref="FaranouApplicationFactory"/>).
/// These tests prove that the server-side session is the only thing that keeps a cookie usable, and that a
/// failure while persisting the sign-in never leaves a usable cookie or a success record behind.
/// </summary>
public sealed class IndividualUserSessionHttpTests : IClassFixture<FaranouApplicationFactory>
{
	private const string AuthenticationCookieName = ".Faranou.Authentication";

	public IndividualUserSessionHttpTests(FaranouApplicationFactory factory)
	{
		Factory = factory;
	}

	private FaranouApplicationFactory Factory { get; }

	[Fact]
	public async Task UserWithoutCompany_GetsARealSession_AndRevokingItEndsTheNextRequest()
	{
		var user = await Factory.WithDatabaseAsync(database => TestData.AddUserAsync(database));
		using var client = Factory.CreateBrowser();

		await Browser.SignInAsync(client, user);

		var sessions = await Factory.WithDatabaseAsync(database =>
			database.UserSessions.AsNoTracking().Where(session => session.UserId == user.Id).ToListAsync());
		var session = Assert.Single(sessions);
		Assert.NotEqual(Guid.Empty, session.Id);
		Assert.Null(session.RevokedAtUtc);
		Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/context")).StatusCode);

		await Factory.WithDatabaseAsync(async database =>
		{
			var row = await database.UserSessions.SingleAsync(current => current.Id == session.Id);
			row.RevokedAtUtc = DateTime.UtcNow;
			row.RevocationReasonCode = "self_revoked";
			await database.SaveChangesAsync();
		});

		Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/context")).StatusCode);
	}

	[Fact]
	public async Task ASessionRowThatBelongsToAnotherUser_NeverValidatesTheCookie()
	{
		var user = await Factory.WithDatabaseAsync(database => TestData.AddUserAsync(database));
		var other = await Factory.WithDatabaseAsync(database => TestData.AddUserAsync(database));
		using var client = Factory.CreateBrowser();
		await Browser.SignInAsync(client, user);
		Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/context")).StatusCode);

		await Factory.WithDatabaseAsync(async database =>
		{
			var row = await database.UserSessions.SingleAsync(current => current.UserId == user.Id);
			row.UserId = other.Id;
			await database.SaveChangesAsync();
		});

		Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/context")).StatusCode);
	}

	[Fact]
	public async Task ASecondSignIn_GetsItsOwnSession_AndRevokingOneDoesNotEndTheOther()
	{
		var user = await Factory.WithDatabaseAsync(database => TestData.AddUserAsync(database));
		using var first = Factory.CreateBrowser();
		using var second = Factory.CreateBrowser();
		await Browser.SignInAsync(first, user);
		await Browser.SignInAsync(second, user);

		var sessions = await Factory.WithDatabaseAsync(database =>
			database.UserSessions.AsNoTracking().Where(session => session.UserId == user.Id).ToListAsync());
		Assert.Equal(2, sessions.Count);
		Assert.Equal(2, sessions.Select(session => session.Id).Distinct().Count());

		await Factory.WithDatabaseAsync(async database =>
		{
			var row = await database.UserSessions.OrderBy(current => current.CreatedAtUtc)
				.FirstAsync(current => current.UserId == user.Id);
			row.RevokedAtUtc = DateTime.UtcNow;
			row.RevocationReasonCode = "self_revoked";
			await database.SaveChangesAsync();
		});

		var statuses = new[]
		{
			(await first.GetAsync("/api/v1/context")).StatusCode,
			(await second.GetAsync("/api/v1/context")).StatusCode,
		};
		Assert.Contains(HttpStatusCode.Unauthorized, statuses);
		Assert.Contains(HttpStatusCode.OK, statuses);
	}

	[Fact]
	public async Task AUserWithoutCompany_CannotReachAnotherUsersCompanyByKnowingItsIdentifiers()
	{
		var user = await Factory.WithDatabaseAsync(database => TestData.AddUserAsync(database));
		var owner = await Factory.WithDatabaseAsync(database => TestData.AddUserAsync(database));
		var company = await Factory.WithDatabaseAsync(database => TestData.AddCompanyAsync(database, TestData.Unique("شرکت-")));
		await Factory.WithDatabaseAsync(database => TestData.AddMembershipAsync(database, owner, company));
		var periodId = await Factory.WithDatabaseAsync(database => TestData.AddFiscalPeriodAsync(
			database, company, "سال مالی ۱۴۰۵", new DateOnly(2026, 3, 21), new DateOnly(2027, 3, 20)));
		using var client = Factory.CreateBrowser();
		await Browser.SignInAsync(client, user);

		var token = await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<System.Text.Json.JsonElement>(
			client, "/api/v1/antiforgery/token");
		using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/context");
		request.Headers.Add(token.GetProperty("headerName").GetString()!, token.GetProperty("requestToken").GetString());
		request.Content = System.Net.Http.Json.JsonContent.Create(new { companyId = company.Id, fiscalPeriodId = periodId });

		Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(request)).StatusCode);
		var context = await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<System.Text.Json.JsonElement>(
			client, "/api/v1/context");
		Assert.Equal(System.Text.Json.JsonValueKind.Null, context.GetProperty("current").ValueKind);
	}

	/// <summary>Fails the save that persists a new user session while armed; everything else is untouched.</summary>
	internal sealed class FailOnSessionInsertInterceptor : SaveChangesInterceptor
	{
		public volatile bool Armed;

		public int Failures;

		public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
			DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
		{
			if (Armed && eventData.Context!.ChangeTracker.Entries<Domain.UserSession>()
				.Any(entry => entry.State == EntityState.Added))
			{
				Interlocked.Increment(ref Failures);
				throw new DbUpdateException("Simulated failure while persisting the user session.");
			}

			return base.SavingChangesAsync(eventData, result, cancellationToken);
		}
	}

	public sealed class SessionSaveFailureFactory : FaranouApplicationFactory
	{
		internal static readonly FailOnSessionInsertInterceptor Interceptor = new();

		protected override void ConfigureServices(IServiceCollection services)
		{
			services.ConfigureDbContext<Data.DatabaseContext>(options => options.AddInterceptors(Interceptor));
		}
	}

	public sealed class SessionSaveFailureTests : IClassFixture<SessionSaveFailureFactory>
	{
		public SessionSaveFailureTests(SessionSaveFailureFactory factory)
		{
			Factory = factory;
		}

		private SessionSaveFailureFactory Factory { get; }

		[Fact]
		public async Task AFailureWhilePersistingTheSession_LeavesNoUsableCookie_AndNoSuccessRecords()
		{
			var user = await Factory.WithDatabaseAsync(database => TestData.AddUserAsync(database));
			var before = await Factory.WithDatabaseAsync(database =>
				database.Users.AsNoTracking().SingleAsync(current => current.Id == user.Id));
			using var client = Factory.CreateBrowser();

			var failuresBefore = SessionSaveFailureFactory.Interceptor.Failures;
			SessionSaveFailureFactory.Interceptor.Armed = true;
			HttpResponseMessage response;
			try
			{
				response = await Browser.PostLoginAsync(client, user.Username, user.Password);
			}
			finally
			{
				SessionSaveFailureFactory.Interceptor.Armed = false;
			}

			// The failure injection really ran, and the user did not get a successful sign-in.
			Assert.True(SessionSaveFailureFactory.Interceptor.Failures > failuresBefore);
			Assert.Equal(HttpStatusCode.OK, response.StatusCode);

			// A cookie may have been issued before the save, but the same response must clear it.
			var setCookies = response.Headers.TryGetValues("Set-Cookie", out var values)
				? values.Where(value => value.StartsWith(AuthenticationCookieName + "=", StringComparison.Ordinal)).ToList()
				: new List<string>();
			Assert.NotEmpty(setCookies);
			Assert.Contains(setCookies, value =>
				value.StartsWith(AuthenticationCookieName + "=;", StringComparison.Ordinal) &&
				value.Contains("1970", StringComparison.Ordinal));

			// Whatever the browser kept, it is not an authenticated session.
			Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/context")).StatusCode);

			// No session row, no login log, no success audit, no password or last-login change.
			await Factory.WithDatabaseAsync(async database =>
			{
				Assert.Empty(await database.UserSessions.AsNoTracking().Where(s => s.UserId == user.Id).ToListAsync());
				Assert.Empty(await database.LoginLogs.AsNoTracking().Where(l => l.UserId == user.Id).ToListAsync());
				Assert.DoesNotContain(
					await database.SecurityAuditEvents.AsNoTracking().Where(e => e.UserId == user.Id).ToListAsync(),
					item => item.EventType == "LoginSucceeded");
				var after = await database.Users.AsNoTracking().SingleAsync(current => current.Id == user.Id);
				Assert.Equal(before.Password, after.Password);
				Assert.Equal(before.LastLoginDateTime, after.LastLoginDateTime);
			});

			// The failure is not sticky: with the fault removed the same user signs in normally.
			using var again = Factory.CreateBrowser();
			await Browser.SignInAsync(again, user);
		}

		[Fact]
		public async Task AFailedSessionSave_LeavesNothingPendingInTheScopedContext_ForALaterSave()
		{
			var user = await Factory.WithDatabaseAsync(database => TestData.AddUserAsync(database));
			using var scope = Factory.Services.CreateScope();
			var service = scope.ServiceProvider.GetRequiredService<Infrastructure.Security.AuthenticationService>();
			var database = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();

			SessionSaveFailureFactory.Interceptor.Armed = true;
			try
			{
				await Assert.ThrowsAsync<DbUpdateException>(() =>
					service.AuthenticateAsync(user.Username, user.Password, "0.0.0.0", resolvedTenantId: null));
			}
			finally
			{
				SessionSaveFailureFactory.Interceptor.Armed = false;
			}

			Assert.Empty(database.ChangeTracker.Entries<Domain.UserSession>());
			Assert.Empty(database.ChangeTracker.Entries<Domain.LoginLog>());

			// A later save in the same scope must not persist the aborted sign-in.
			await database.SaveChangesAsync();
			await Factory.WithDatabaseAsync(async other =>
			{
				Assert.Empty(await other.UserSessions.AsNoTracking().Where(s => s.UserId == user.Id).ToListAsync());
				Assert.Empty(await other.LoginLogs.AsNoTracking().Where(l => l.UserId == user.Id).ToListAsync());
				Assert.DoesNotContain(
					await other.SecurityAuditEvents.AsNoTracking().Where(e => e.UserId == user.Id).ToListAsync(),
					item => item.EventType == "LoginSucceeded");
			});
		}
	}
}
