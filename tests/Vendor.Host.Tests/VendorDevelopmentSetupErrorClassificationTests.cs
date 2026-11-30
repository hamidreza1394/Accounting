using System.Security.Authentication;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Contract of the classified setup failures: every SQL Server failure maps to a stable
/// machine-readable code plus a fixed Persian message, the exception text (which may carry
/// hosts, user names and connection details) is never copied into the answer, and the setup
/// page receives separate "server unreachable" and "database not created yet" outcomes.
/// </summary>
public sealed class VendorDevelopmentSetupErrorClassificationTests
{
    [Theory]
    [InlineData(18456, "AuthenticationFailed")]
    [InlineData(18470, "AccountDisabledOrExpired")]
    [InlineData(18487, "AccountDisabledOrExpired")]
    [InlineData(18488, "AccountDisabledOrExpired")]
    [InlineData(18452, "WindowsAuthRejected")]
    [InlineData(4060, "DatabaseNotAccessible")]
    [InlineData(916, "DatabaseNotAccessible")]
    [InlineData(262, "InsufficientPermission")]
    [InlineData(229, "InsufficientPermission")]
    [InlineData(15247, "InsufficientPermission")]
    [InlineData(5170, "DatabaseFileError")]
    [InlineData(5133, "DatabaseFileError")]
    [InlineData(5120, "DatabaseFileError")]
    [InlineData(1802, "DatabaseFileError")]
    [InlineData(1105, "DiskFull")]
    [InlineData(9002, "DiskFull")]
    [InlineData(-2, "Timeout")]
    [InlineData(53, "ServerUnreachable")]
    [InlineData(2, "ServerUnreachable")]
    [InlineData(10060, "ServerUnreachable")]
    [InlineData(11001, "ServerUnreachable")]
    [InlineData(26, "InstanceNotFound")]
    [InlineData(40, "InstanceNotFound")]
    [InlineData(99999, "Unknown")]
    public void EverySqlErrorNumberMapsToAStableCode(int number, string expectedCode)
    {
        var (code, message) = VendorDevelopmentDatabaseProvisioning.ClassifySqlError(number);
        Assert.Equal(expectedCode, code);
        Assert.False(string.IsNullOrWhiteSpace(message));
    }

    [Fact]
    public void EveryClassificationCodeIsDistinctAndStablePerNumber()
    {
        // The same number must always produce the same code so a UI branch cannot drift.
        var first = VendorDevelopmentDatabaseProvisioning.ClassifySqlError(18456);
        var second = VendorDevelopmentDatabaseProvisioning.ClassifySqlError(18456);
        Assert.Equal(first.Code, second.Code);
        Assert.Equal(first.Message, second.Message);
    }

    [Fact]
    public void TimeoutExceptionClassifiesAsTimeout()
    {
        var (code, message) = VendorDevelopmentDatabaseProvisioning.ClassifySqlError(new TimeoutException("secret-host"));
        Assert.Equal("Timeout", code);
        Assert.DoesNotContain("secret-host", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Cannot open database \"Vendor_ssl\" requested by the login.")]
    [InlineData("The database my_certificate is in single-user mode.")]
    public void A_database_name_containing_ssl_or_certificate_is_not_a_tls_failure(string message)
    {
        // SQL error 924 (single-user contention) echoes the database name. A bare word match
        // would send the operator down a certificate path for a completely different problem.
        Assert.False(VendorDevelopmentDatabaseProvisioning.IsTlsFailureForTests(
            new InvalidOperationException(message)));
    }

    [Theory]
    [InlineData("The certificate chain was issued by an authority that is not trusted.")]
    [InlineData("A connection was successfully established with the server, but then an error occurred during the login process. (provider: SSL Provider, error: 0 - The certificate chain was issued by an authority that is not trusted.)")]
    [InlineData("The handshake failed due to an unexpected packet format.")]
    public void Real_tls_phrases_are_still_classified(string message)
    {
        Assert.True(VendorDevelopmentDatabaseProvisioning.IsTlsFailureForTests(
            new InvalidOperationException(message)));
    }

    [Fact]
    public void TlsHandshakeFailureClassifiesAsCertificateFailure()
    {
        var (code, message) = VendorDevelopmentDatabaseProvisioning.ClassifySqlError(
            new AuthenticationException("The remote certificate is invalid according to the validation procedure."));
        Assert.Equal("TlsCertificate", code);
        Assert.Contains("گواهی", message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownSqlFailureReturnsAFixedMessageWithoutTheErrorNumber()
    {
        // The answer never echoes the raw error number or any exception text; the operator
        // gets a fixed message plus the tracking id from the failing endpoint.
        var (code, message) = VendorDevelopmentDatabaseProvisioning.ClassifySqlError(31337);
        Assert.Equal("Unknown", code);
        Assert.DoesNotContain("31337", message, StringComparison.Ordinal);
        Assert.Equal(message, VendorDevelopmentDatabaseProvisioning.DescribeSqlError(31337));
    }

    [Theory]
    [InlineData("VendorDb2")]
    [InlineData("VendorDb")]
    [InlineData("Vendor_Db-01")]
    public void ValidVendorDatabaseNamesAreAccepted(string database)
    {
        Assert.True(
            VendorDevelopmentDatabaseSafety.VendorDatabaseName.TryValidate(database, out var normalized, out var error),
            error);
        Assert.Equal(database, normalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("master")]
    [InlineData("tempdb")]
    [InlineData("model")]
    [InlineData("VendorDb;DROP DATABASE VendorDb")]
    [InlineData("VendorDb'")]
    [InlineData("VendorDb]")]
    [InlineData(" VendorDb")]
    [InlineData("VendorDb ")]
    [InlineData(".VendorDb")]
    [InlineData("VendorDb.")]
    [InlineData("Vendor..Db")]
    [InlineData(@"Vendor\Db")]
    public void UnsafeDatabaseNamesAreRejected(string database)
    {
        Assert.False(VendorDevelopmentDatabaseSafety.VendorDatabaseName.TryValidate(database, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void NamesThatSurviveSqlServerButCarryInjectionShapeAreStillBracketQuotedWhenUsed()
    {
        // An inner space is allowed by the shared database-name rule (documented in
        // VendorDevelopmentDatabaseSafety) and is harmless because every use of the name
        // goes through bracket quoting with ']' escaped; assert that mitigation directly
        // instead of weakening the shared rule.
        Assert.True(VendorDevelopmentDatabaseSafety.VendorDatabaseName.TryValidate(
            "Vendor Db", out var validated, out var error), error);
        Assert.Equal("Vendor Db", validated);
        Assert.Equal("[Vendor Db]", VendorDevelopmentDatabaseSafety.VendorSqlIdentifier.Quote(validated!));
        Assert.Equal("[Vendor]]Db]", VendorDevelopmentDatabaseSafety.VendorSqlIdentifier.Quote("Vendor]Db"));
    }
}

/// <summary>
/// Root-cause regression tests for the setup connection test. The original bug connected
/// straight to the target database, so a fresh machine (target database not created yet)
/// failed with error 4060 — reported as "database unavailable" even though the server and
/// credentials were fine. The test connection now proves server reachability against the
/// server catalog and treats a missing database as a normal, pre-provisioning state.
/// </summary>
public sealed class VendorDevelopmentSetupConnectionStringTests
{
    [Theory]
    [InlineData("sql")]
    [InlineData("windows")]
    public void ConnectionTestAlwaysTargetsTheServerCatalog(string authentication)
    {
        var connectionString = VendorDevelopmentDatabaseSetup.BuildServerConnectionString(
            "localhost", authentication, "provisioner", "P@ssw0rd!", trustServerCertificate: false);
        var builder = new SqlConnectionStringBuilder(connectionString);
        Assert.Equal("master", builder.InitialCatalog);
    }

    [Fact]
    public void WindowsAuthenticationCarriesNoSqlCredentials()
    {
        var builder = new SqlConnectionStringBuilder(VendorDevelopmentDatabaseSetup.BuildServerConnectionString(
            "localhost", "windows", "ignored-user", "ignored-password", trustServerCertificate: false));
        Assert.True(builder.IntegratedSecurity);
        Assert.True(string.IsNullOrEmpty(builder.UserID));
        Assert.True(string.IsNullOrEmpty(builder.Password));
    }

    [Fact]
    public void SqlAuthenticationUsesTheSuppliedIdentityAndNeverPersistsSecurityInfo()
    {
        var builder = new SqlConnectionStringBuilder(VendorDevelopmentDatabaseSetup.BuildServerConnectionString(
            "localhost", "sql", " provisioner ", "P@ssw0rd!", trustServerCertificate: false));
        Assert.False(builder.IntegratedSecurity);
        Assert.Equal("provisioner", builder.UserID);
        Assert.Equal("P@ssw0rd!", builder.Password);
        Assert.False(builder.PersistSecurityInfo);
        Assert.True(builder.Encrypt);
        Assert.False(builder.TrustServerCertificate);
    }

    [Fact]
    public void TrustServerCertificateIsOnlyAppliedWhenExplicitlyRequested()
    {
        var trusted = new SqlConnectionStringBuilder(VendorDevelopmentDatabaseSetup.BuildServerConnectionString(
            "localhost", "windows", null, null, trustServerCertificate: true));
        Assert.True(trusted.TrustServerCertificate);
    }

    [Fact]
    public void InjectedConnectionStringKeywordsCannotEscapeTheirValues()
    {
        // A hostile server/database/user value must stay a single value, never a keyword.
        var builder = new SqlConnectionStringBuilder(VendorDevelopmentDatabaseSetup.BuildServerConnectionString(
            "localhost;Integrated Security=true;Encrypt=false", "sql", "sa;Password=known", "p';DROP DATABASE VendorDb--",
            trustServerCertificate: false));
        Assert.Equal("localhost;Integrated Security=true;Encrypt=false", builder.DataSource);
        Assert.Equal("sa;Password=known", builder.UserID);
        Assert.Equal("p';DROP DATABASE VendorDb--", builder.Password);
        Assert.False(builder.IntegratedSecurity);
        Assert.True(builder.Encrypt);
    }
}

/// <summary>
/// Unit coverage of the second connection-test phase decision. Opening the target is
/// authoritative: a database the identity can open exists even when it is invisible in server
/// metadata (provisioning grants the Runtime login DENY VIEW ANY DATABASE). Confusing the two
/// made /save refuse the Runtime identity provisioning had just created.
/// </summary>
public sealed class VendorDevelopmentSetupTargetProbeTests
{
    [Fact]
    public void VisibleAndOpenableDatabaseIsASuccess()
    {
        var decision = VendorDevelopmentDatabaseSetup.DecideTargetProbe(visible: true, openErrorNumber: null);
        Assert.True(decision.DatabaseExists);
        Assert.True(decision.Success);
        Assert.Null(decision.ErrorCode);
    }

    [Fact]
    public void InvisibleButOpenableDatabaseStillExists()
    {
        // The least-privilege runtime identity: DB_ID() is NULL yet it opens the database.
        var decision = VendorDevelopmentDatabaseSetup.DecideTargetProbe(visible: false, openErrorNumber: null);
        Assert.True(decision.DatabaseExists);
        Assert.True(decision.Success);
        Assert.Contains("نمی‌بیند", decision.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4060)]
    [InlineData(916)]
    public void InvisibleAndUnopenableDatabaseIsTheNormalPreProvisioningState(int number)
    {
        var decision = VendorDevelopmentDatabaseSetup.DecideTargetProbe(visible: false, openErrorNumber: number);
        Assert.False(decision.DatabaseExists);
        Assert.True(decision.Success);
        Assert.Null(decision.ErrorCode);
        Assert.Contains("ساخته می‌شود", decision.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4060, "DatabaseNotAccessible")]
    [InlineData(916, "DatabaseNotAccessible")]
    [InlineData(18456, "AuthenticationFailed")]
    [InlineData(229, "InsufficientPermission")]
    public void AVisibleButUnopenableDatabaseIsAFailureWithAClassifiedCode(int number, string code)
    {
        // The database exists and this identity cannot open it: a real access problem, so it
        // must be reported, never silently treated as "not created yet".
        var decision = VendorDevelopmentDatabaseSetup.DecideTargetProbe(visible: true, openErrorNumber: number);
        Assert.False(decision.Success);
        Assert.Equal(code, decision.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(decision.Diagnostic));
        Assert.Contains("visible=True", decision.Diagnostic!, StringComparison.Ordinal);
    }

    [Fact]
    public void ADecisionNeverCarriesExceptionTextOrTheDatabaseName()
    {
        var decision = VendorDevelopmentDatabaseSetup.DecideTargetProbe(visible: true, openErrorNumber: 18456);
        Assert.DoesNotContain("Database=", decision.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password", decision.Message, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("SqlException number=18456", decision.Diagnostic!, StringComparison.Ordinal);
    }
}

/// <summary>
/// The mapping from the phase-2 decision to the connection-test result. A database that has not
/// been created yet must be a passing test with DatabaseExists=false; mapping on DatabaseExists
/// instead of Success turned that normal pre-provisioning state into a failure with no error code.
/// </summary>
public sealed class VendorDevelopmentSetupTargetProbeResultTests
{
    private const string Target = "Server=.;Database=FaranouVendor;Integrated Security=true";

    [Fact]
    public void ANotYetCreatedDatabaseIsAPassingTestThatReportsItAsMissing()
    {
        var result = VendorDevelopmentDatabaseSetup.ToConnectionTestResult(
            VendorDevelopmentDatabaseSetup.DecideTargetProbe(visible: false, openErrorNumber: 4060), Target);

        Assert.True(result.Success);
        Assert.False(result.DatabaseExists);
        Assert.Null(result.ErrorCode);
        Assert.Equal(Target, result.ConnectionString);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnOpenableDatabaseIsAPassingTestThatReportsItAsExisting(bool visible)
    {
        var result = VendorDevelopmentDatabaseSetup.ToConnectionTestResult(
            VendorDevelopmentDatabaseSetup.DecideTargetProbe(visible, openErrorNumber: null), Target);

        Assert.True(result.Success);
        Assert.True(result.DatabaseExists);
    }

    [Fact]
    public void AnUnopenableVisibleDatabaseIsAFailureWithItsCodeAndNoConnectionString()
    {
        var result = VendorDevelopmentDatabaseSetup.ToConnectionTestResult(
            VendorDevelopmentDatabaseSetup.DecideTargetProbe(visible: true, openErrorNumber: 18456), Target);

        Assert.False(result.Success);
        Assert.False(result.DatabaseExists);
        Assert.Equal("AuthenticationFailed", result.ErrorCode);
        Assert.Null(result.ConnectionString);
    }
}
