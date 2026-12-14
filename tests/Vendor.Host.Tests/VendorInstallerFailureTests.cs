using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Faranou.Vendor.Host.Errors;
using Faranou.Vendor.Host.Schema;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Contract of the official Vendor install/upgrade failure reporting (database-status / upgrade-database):
/// stable codes, Persian messages, server-generated correlation IDs, safe logs and no leakage of
/// exception text or credentials.
/// </summary>
public sealed class VendorInstallerFailureTests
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
        var id = VendorInstallerFailure.NewCorrelationId();
        Assert.Equal(32, id.Length);
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    [Fact]
    public void MigrationTargetMismatchGuidance_CoversRuntimeAndExpectedTarget()
    {
        var classification = ErrorCatalog.Resolve(ErrorCatalog.MigrationTargetMismatch);

        Assert.Contains("VendorDb", classification.SuggestedAction, StringComparison.Ordinal);
        Assert.Contains("Migration", classification.SuggestedAction, StringComparison.Ordinal);
        Assert.Contains("Runtime", classification.SuggestedAction, StringComparison.Ordinal);
        Assert.Contains("مورد انتظار", classification.UserMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void NewCorrelationId_IsUniquePerCall()
    {
        var ids = Enumerable.Range(0, 50).Select(_ => VendorInstallerFailure.NewCorrelationId()).Distinct().ToList();
        Assert.Equal(50, ids.Count);
    }

    // ---- output contract ----------------------------------------------------------------------

    [Theory]
    [InlineData(ErrorCatalog.MigrationTargetMismatch, "migration_target_mismatch")]
    [InlineData(ErrorCatalog.MigrationTargetRejected, "migration_target_rejected")]
    [InlineData(ErrorCatalog.MigrationTargetUnavailable, "migration_target_unavailable")]
    [InlineData(ErrorCatalog.MigrationTargetUnproven, "migration_target_unproven")]
    [InlineData(ErrorCatalog.MigrationVerificationFailed, "migration_verification_failed")]
    [InlineData(ErrorCatalog.MigrationRuntimeNotUpdated, "migration_runtime_not_updated")]
    [InlineData(ErrorCatalog.MigrationFailed, "migration_failed")]
    [InlineData(ErrorCatalog.DatabaseNotProvenVendor, "database_not_proven_vendor")]
    [InlineData(ErrorCatalog.DestructiveMigrationRequiresReview, "destructive_migration_requires_review")]
    [InlineData(ErrorCatalog.SchemaStateUnavailable, "schema_state_unavailable")]
    [InlineData(ErrorCatalog.BackupRequired, "backup_required")]
    [InlineData(ErrorCatalog.BackupFailed, "backup_failed")]
    [InlineData(ErrorCatalog.SchemaNotInitialized, "schema_not_initialized")]
    [InlineData(ErrorCatalog.SchemaReviewRequired, "schema_review_required")]
    [InlineData(ErrorCatalog.SchemaStateUnsafe, "schema_state_unsafe")]
    [InlineData(ErrorCatalog.SchemaUpdateRequired, "schema_update_required")]
    [InlineData(ErrorCatalog.SchemaMigrationFailed, "schema_migration_failed")]
    public void Report_UsesTheStableCodeFromTheCatalog(string code, string expectedCode)
    {
        var output = new StringWriter();
        VendorInstallerFailure.Report(output, "[upgrade]", code);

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
        VendorInstallerFailure.Report(output, "[upgrade]", ErrorCatalog.MigrationFailed, detail: "apply");

        var text = output.ToString();
        Assert.DoesNotContain("S3cret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Initial Catalog", text, StringComparison.Ordinal);
        var trackingId = Regex.Match(text, @"TrackingId: ([0-9a-f]{32})").Groups[1].Value;
        Assert.NotEmpty(trackingId);
    }

    [Fact]
    public void Report_ReturnsTheCorrelationIdPrintedInTheOutput()
    {
        var output = new StringWriter();
        var id = VendorInstallerFailure.Report(output, "[upgrade]", ErrorCatalog.MigrationFailed);

        var printed = Regex.Match(output.ToString(), @"TrackingId: ([0-9a-f]{32})").Groups[1].Value;
        Assert.Equal(id, printed);
    }

    [Fact]
    public void Report_LogsASafeLineWithFailureIdAndCode_NeverAnException()
    {
        var log = new StringBuilder();
        var output = new StringWriter();
        VendorInstallerFailure.Report(output, "[upgrade]", ErrorCatalog.BackupFailed, new FakeLogger(log), "apply");

        var line = log.ToString();
        Assert.Contains("FailureId=", line, StringComparison.Ordinal);
        Assert.Contains("Code=backup_failed", line, StringComparison.Ordinal);
        Assert.Contains("Step=apply", line, StringComparison.Ordinal);
        // No exception type, no message: the log is a fixed-shape line.
        Assert.DoesNotContain("Exception", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("S3cret", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Report_NullLoggerIsSafe()
    {
        var output = new StringWriter();
        // The maintenance/process path has no logger: this must never throw.
        var id = VendorInstallerFailure.Report(output, "[upgrade]", ErrorCatalog.SchemaNotInitialized, logger: null);
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    // ---- catalog guards for the installer codes ----------------------------------------------

    [Theory]
    [InlineData(ErrorCatalog.MigrationTargetMismatch, "migration_target_mismatch")]
    [InlineData(ErrorCatalog.MigrationTargetRejected, "migration_target_rejected")]
    [InlineData(ErrorCatalog.MigrationTargetUnavailable, "migration_target_unavailable")]
    [InlineData(ErrorCatalog.MigrationTargetUnproven, "migration_target_unproven")]
    [InlineData(ErrorCatalog.MigrationVerificationFailed, "migration_verification_failed")]
    [InlineData(ErrorCatalog.MigrationRuntimeNotUpdated, "migration_runtime_not_updated")]
    [InlineData(ErrorCatalog.MigrationFailed, "migration_failed")]
    [InlineData(ErrorCatalog.DatabaseNotProvenVendor, "database_not_proven_vendor")]
    [InlineData(ErrorCatalog.DestructiveMigrationRequiresReview, "destructive_migration_requires_review")]
    [InlineData(ErrorCatalog.SchemaStateUnavailable, "schema_state_unavailable")]
    [InlineData(ErrorCatalog.BackupRequired, "backup_required")]
    [InlineData(ErrorCatalog.BackupFailed, "backup_failed")]
    [InlineData(ErrorCatalog.SchemaNotInitialized, "schema_not_initialized")]
    public void InstallerCodes_ResolveAndKeepAContractShape(string code, string expectedCode)
    {
        var classification = ErrorCatalog.Resolve(code);

        Assert.Equal(expectedCode, classification.Code);
        Assert.Equal(ErrorCategory.SchemaMigration, classification.Category);
        Assert.False(string.IsNullOrWhiteSpace(classification.UserMessage));
        Assert.False(string.IsNullOrWhiteSpace(classification.SuggestedAction));
        Assert.Equal("Vendor", classification.Source);
        // A migration failure is never silently retryable.
        Assert.False(classification.IsRetryable);
    }

    [Theory]
    [InlineData(ErrorCatalog.MigrationTargetMismatch)]
    [InlineData(ErrorCatalog.MigrationTargetRejected)]
    [InlineData(ErrorCatalog.MigrationTargetUnavailable)]
    [InlineData(ErrorCatalog.MigrationTargetUnproven)]
    [InlineData(ErrorCatalog.MigrationVerificationFailed)]
    [InlineData(ErrorCatalog.MigrationRuntimeNotUpdated)]
    [InlineData(ErrorCatalog.MigrationFailed)]
    [InlineData(ErrorCatalog.DatabaseNotProvenVendor)]
    [InlineData(ErrorCatalog.DestructiveMigrationRequiresReview)]
    [InlineData(ErrorCatalog.SchemaStateUnavailable)]
    [InlineData(ErrorCatalog.BackupRequired)]
    [InlineData(ErrorCatalog.BackupFailed)]
    [InlineData(ErrorCatalog.SchemaNotInitialized)]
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
}
