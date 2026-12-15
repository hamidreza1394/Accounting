using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Infrastructure.Errors;
using Infrastructure.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Contract of the official install/upgrade failure reporting (--upgrade / --migrate / --schema-status):
/// stable codes, Persian messages, server-generated correlation IDs, safe logs and no leakage of
/// exception text or credentials. The exception itself is never constructed here — the helper never
/// receives one, so it cannot accidentally print it.
/// </summary>
public sealed class InstallerFailureTests
{
    private sealed class FakeLogger : ILogger
    {
        private readonly StringBuilder _log;

        public FakeLogger(StringBuilder log) => _log = log;

        public IDisposable? BeginScope<TState>(TState state) => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _log.Append($"{logLevel}: {formatter(state, exception)}");
    }

    // ---- correlation IDs ---------------------------------------------------------------------

    [Fact]
    public void NewCorrelationId_Is32LowerHexCharacters()
    {
        var id = InstallerFailure.NewCorrelationId();
        Assert.Equal(32, id.Length);
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    [Fact]
    public void NewCorrelationId_IsUniquePerCall()
    {
        var ids = Enumerable.Range(0, 50).Select(_ => InstallerFailure.NewCorrelationId()).Distinct().ToList();
        Assert.Equal(50, ids.Count);
    }

    // ---- output contract ----------------------------------------------------------------------

    [Theory]
    [InlineData(ErrorCatalog.MigrationLocked, "migration_locked")]
    [InlineData(ErrorCatalog.SchemaStateUnsafe, "schema_state_unsafe")]
    [InlineData(ErrorCatalog.MigrationTargetMismatch, "migration_target_mismatch")]
    [InlineData(ErrorCatalog.MigrationTargetRejected, "migration_target_rejected")]
    [InlineData(ErrorCatalog.BackupRequired, "backup_required")]
    [InlineData(ErrorCatalog.BackupFailed, "backup_failed")]
    [InlineData(ErrorCatalog.SchemaUpdateRequired, "schema_update_required")]
    [InlineData(ErrorCatalog.TradeHistoryMissing, "trade_history_missing")]
    [InlineData(ErrorCatalog.SchemaMigrationFailed, "schema_migration_failed")]
    [InlineData(ErrorCatalog.DatabaseUnavailable, "database_unavailable")]
    public void Report_UsesTheStableCodeFromTheCatalog(string code, string expectedCode)
    {
        var output = new StringWriter();
        InstallerFailure.Report(output, "[migrate]", code);

        var text = output.ToString();
        Assert.Contains($"[{expectedCode}]", text);
        Assert.Contains(ErrorCatalog.Resolve(code).UserMessage, text);
        Assert.Contains(ErrorCatalog.Resolve(code).SuggestedAction, text);
        Assert.Contains("TrackingId:", text);
    }

    [Fact]
    public void Report_NeverPrintsExceptionText_SecretsOrConnectionStrings()
    {
        var output = new StringWriter();
        InstallerFailure.Report(output, "[migrate]", ErrorCatalog.SchemaMigrationFailed, detail: "Core");

        var text = output.ToString();
        Assert.DoesNotContain("S3cret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Initial Catalog", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-PASSWORD", text, StringComparison.OrdinalIgnoreCase);
        // The only structured tokens allowed are the tag, the stable code, the Persian payload and the tracking id.
        var trackingId = Regex.Match(text, @"TrackingId: ([0-9a-f]{32})").Groups[1].Value;
        Assert.NotEmpty(trackingId);
    }

    [Fact]
    public void Report_ReturnsTheCorrelationIdPrintedInTheOutput()
    {
        var output = new StringWriter();
        var id = InstallerFailure.Report(output, "[migrate]", ErrorCatalog.SchemaMigrationFailed);

        var printed = Regex.Match(output.ToString(), @"TrackingId: ([0-9a-f]{32})").Groups[1].Value;
        Assert.Equal(id, printed);
    }

    [Fact]
    public void Report_LogsASafeLineWithFailureIdAndCode_NeverAnException()
    {
        var log = new StringBuilder();
        var output = new StringWriter();
        InstallerFailure.Report(output, "[migrate]", ErrorCatalog.MigrationLocked, new FakeLogger(log), "Core");

        var line = log.ToString();
        Assert.Contains("FailureId=", line, StringComparison.Ordinal);
        Assert.Contains("Code=migration_locked", line, StringComparison.Ordinal);
        Assert.Contains("Step=Core", line, StringComparison.Ordinal);
        // No exception type, no message: the log is a fixed-shape line.
        Assert.DoesNotContain("Exception", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("S3cret", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Report_NullLoggerIsSafe()
    {
        var output = new StringWriter();
        // The Process-running path (e.g. maintenance commands) has no logger: this must never throw.
        var id = InstallerFailure.Report(output, "[migrate]", ErrorCatalog.BackupFailed, logger: null);
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    // ---- catalog guards for the installer codes -----------------------------------------------

    [Theory]
    [InlineData(ErrorCatalog.MigrationLocked, "migration_locked")]
    [InlineData(ErrorCatalog.SchemaStateUnsafe, "schema_state_unsafe")]
    [InlineData(ErrorCatalog.MigrationTargetMismatch, "migration_target_mismatch")]
    [InlineData(ErrorCatalog.MigrationTargetRejected, "migration_target_rejected")]
    [InlineData(ErrorCatalog.BackupRequired, "backup_required")]
    [InlineData(ErrorCatalog.BackupFailed, "backup_failed")]
    [InlineData(ErrorCatalog.SchemaUpdateRequired, "schema_update_required")]
    [InlineData(ErrorCatalog.TradeHistoryMissing, "trade_history_missing")]
    public void InstallerCodes_ResolveAndKeepAContractShape(string code, string expectedCode)
    {
        var classification = ErrorCatalog.Resolve(code);

        Assert.Equal(expectedCode, classification.Code);
        Assert.Equal(ErrorCategory.SchemaMigration, classification.Category);
        Assert.False(string.IsNullOrWhiteSpace(classification.UserMessage));
        Assert.False(string.IsNullOrWhiteSpace(classification.SuggestedAction));
        Assert.Equal("Server", classification.Source);
        // A retryable migration code is never silently retryable for a permanent cause.
        if (code != ErrorCatalog.MigrationLocked)
        {
            Assert.False(classification.IsRetryable);
        }
    }

    [Theory]
    [InlineData(ErrorCatalog.MigrationLocked)]
    [InlineData(ErrorCatalog.SchemaStateUnsafe)]
    [InlineData(ErrorCatalog.MigrationTargetMismatch)]
    [InlineData(ErrorCatalog.MigrationTargetRejected)]
    [InlineData(ErrorCatalog.BackupRequired)]
    [InlineData(ErrorCatalog.BackupFailed)]
    [InlineData(ErrorCatalog.SchemaUpdateRequired)]
    [InlineData(ErrorCatalog.TradeHistoryMissing)]
    public void InstallerCodes_NeverRecommendAnElevatedRoleForRuntime(string code)
    {
        // The installer must never suggest promoting the Runtime identity to db_owner/db_ddladmin
        // or any unrelated elevated role. The Setup/Migration identity stays separate.
        var classification = ErrorCatalog.Resolve(code);
        Assert.DoesNotContain("db_owner", classification.SuggestedAction, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("db_ddladmin", classification.SuggestedAction, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("db_owner", classification.UserMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("db_ddladmin", classification.UserMessage, StringComparison.OrdinalIgnoreCase);
    }

    // ---- TLS evidence predicate ----------------------------------------------------------------

    [Theory]
    [InlineData("The certificate chain was issued by an authority that is not trusted.")]
    [InlineData("A remote certificate was rejected.")]
    [InlineData("The handshake failed due to an unexpected packet format.")]
    [InlineData("ssl handshake failure.")]
    [InlineData("tls handshake failure.")]
    [InlineData("The ssl provider could not establish a connection.")]
    [InlineData("A trust relationship for the SSL/TLS connection was not established.")]
    [InlineData("The certificate is not trusted.")]
    public void TlsEvidence_StrictPhrasesAreClassifiedAsCertificateFailures(string message)
    {
        Assert.True(Infrastructure.DatabaseSetup.DatabaseSetupErrorCatalog.IsTlsFailureForTests(
            new InvalidOperationException(message)));
    }

    [Theory]
    [InlineData("Cannot open database \"my_certificate\" requested by the login.")]
    [InlineData("The database Vendor_ssl is in single-user mode.")]
    [InlineData("the certificate expired and the renewal failed")]
    [InlineData("generic database failure")]
    public void TlsEvidence_BareCertificateWordIsNotClassifiedAsACertificateFailure(string message)
    {
        // A bare "certificate" word (e.g. a database name) must NOT be a TLS failure: that would
        // send the operator down the wrong path.
        Assert.False(Infrastructure.DatabaseSetup.DatabaseSetupErrorCatalog.IsTlsFailureForTests(
            new InvalidOperationException(message)));
    }

    [Fact]
    public void GetDatabaseSetupError_CertificateWordInMessage_IsNotATlsFailure()
    {
        var code = Infrastructure.DatabaseSetup.DatabaseSetupErrorCatalog.Classify(
            Infrastructure.DatabaseSetup.DatabaseSetupStage.TestingConnection, 4060,
            new InvalidOperationException("The database my_certificate is unavailable"));
        Assert.NotEqual(Infrastructure.DatabaseSetup.DatabaseSetupErrorCode.CertificateNotTrusted, code);
    }
}
