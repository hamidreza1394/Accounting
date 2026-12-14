using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Faranou.Vendor.Host.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Phase 6 unit coverage for the Vendor error pipeline: the stable catalog, the exception-type-only
/// classifier, SQL-number mapping, the HTTP response contract and the log/response correlation.
/// These tests never touch a database or a network; everything is driven through plain C# objects.
/// </summary>
public sealed class VendorErrorHandlingTests
{
    // ---- Catalog ------------------------------------------------------------------------------

    [Theory]
    [InlineData(ErrorCatalog.NetworkUnavailable, 503, true)]
    [InlineData(ErrorCatalog.NetworkTimeout, 503, true)]
    [InlineData(ErrorCatalog.NetworkTlsUntrusted, 500, false)]
    [InlineData(ErrorCatalog.DatabaseUnavailable, 503, true)]
    [InlineData(ErrorCatalog.DatabaseTimeout, 503, true)]
    [InlineData(ErrorCatalog.DatabaseConnectionClosed, 503, true)]
    [InlineData(ErrorCatalog.DatabaseAuthenticationFailed, 500, false)]
    [InlineData(ErrorCatalog.DatabaseAccessDenied, 500, false)]
    [InlineData(ErrorCatalog.DatabaseInstanceNotFound, 503, false)]
    [InlineData(ErrorCatalog.DatabasePermissionDenied, 500, false)]
    [InlineData(ErrorCatalog.ConfigInvalid, 500, false)]
    [InlineData(ErrorCatalog.WindowsPermissionDenied, 500, false)]
    [InlineData(ErrorCatalog.FileSystemError, 500, false)]
    [InlineData(ErrorCatalog.AccessDenied, 403, false)]
    [InlineData(ErrorCatalog.AuthenticationFailed, 500, false)]
    [InlineData(ErrorCatalog.PasswordChangeRequired, 403, false)]
    [InlineData(ErrorCatalog.ConcurrencyConflict, 409, true)]
    [InlineData(ErrorCatalog.UniqueConstraintConflict, 409, false)]
    [InlineData(ErrorCatalog.LicensingActivationFailed, 500, false)]
    [InlineData(ErrorCatalog.SchemaUpdateRequired, 503, false)]
    [InlineData(ErrorCatalog.SchemaUpdateInProgress, 503, true)]
    [InlineData(ErrorCatalog.SchemaReviewRequired, 503, false)]
    [InlineData(ErrorCatalog.SchemaStateUnsafe, 503, false)]
    [InlineData(ErrorCatalog.SchemaUpdateFailed, 503, false)]
    [InlineData(ErrorCatalog.DdlPermissionDenied, 503, false)]
    [InlineData(ErrorCatalog.CryptoSigningFailed, 500, false)]
    [InlineData(ErrorCatalog.HardwareSecurityUnavailable, 503, false)]
    [InlineData(ErrorCatalog.BusinessValidationFailed, 400, false)]
    [InlineData(ErrorCatalog.EmailDeliveryFailed, 503, true)]
    public void Catalog_EveryCodeResolvesToOneConsistentClassification(string code, int status, bool retryable)
    {
        var classification = ErrorCatalog.Resolve(code);

        Assert.Equal(code, classification.Code);
        Assert.Equal(status, classification.Status);
        Assert.Equal(retryable, classification.IsRetryable);
        Assert.False(string.IsNullOrWhiteSpace(classification.UserMessage));
        Assert.False(string.IsNullOrWhiteSpace(classification.SuggestedAction));
        Assert.Equal("Vendor", classification.Source);
    }

    [Fact]
    public void BadRequest_KeepsFrameworkOwnedStatus()
    {
        Assert.Equal(413, ErrorCatalog.Resolve(ErrorCatalog.BadRequest, 413).Status);
        Assert.Equal(413, ErrorCatalog.Resolve(ErrorCatalog.BadRequest, 413).Status);
        Assert.Equal(400, ErrorCatalog.Resolve(ErrorCatalog.BadRequest).Status);
    }

    [Fact]
    public void UnknownCode_IsRejected_NeverGuessed()
    {
        Assert.Throws<KeyNotFoundException>(() => ErrorCatalog.Resolve("no_such_code"));
    }

    [Fact]
    public void DatabasePermissionGuidance_DoesNotGrantTheRuntimeAnElevatedRole()
    {
        var classification = ErrorCatalog.Resolve(ErrorCatalog.DatabasePermissionDenied);

        // The Runtime identity keeps least-privilege access; only the independent Setup/Migration
        // identity creates or extends the database. The guidance must name that split and must not
        // recommend elevating the Runtime identity to the forbidden roles.
        Assert.Contains("db_owner", classification.SuggestedAction, StringComparison.Ordinal);
        Assert.Contains("Migration", classification.SuggestedAction, StringComparison.Ordinal);
        Assert.Contains("Runtime", classification.SuggestedAction, StringComparison.Ordinal);
        Assert.Contains("نباید", classification.SuggestedAction, StringComparison.Ordinal);
    }

    // ---- Classifier: type-only, never message text -------------------------------------------

    [Fact]
    public void UnauthorizedAccessException_ClassifiesAsWindowsPermissionDenied()
    {
        var classification = ErrorClassifier.Classify(new UnauthorizedAccessException("raw probe text"));

        Assert.Equal(ErrorCatalog.WindowsPermissionDenied, classification.Code);
        Assert.Equal(ErrorCategory.WindowsPermissions, classification.Category);
    }

    [Fact]
    public void CryptographicException_ClassifiesAsCryptoSigningFailed()
    {
        var classification = ErrorClassifier.Classify(new CryptographicException("raw probe text"));

        Assert.Equal(ErrorCatalog.CryptoSigningFailed, classification.Code);
        Assert.Equal(ErrorCategory.CryptoSigning, classification.Category);
    }

    [Fact]
    public void PlatformNotSupported_FallsBackToInternalError_NeverGuessed()
    {
        // A platform-unsupported exception is not guaranteed to be a hardware-security failure:
        // unrelated features throw it too. It must degrade to the generic internal error.
        var classification = ErrorClassifier.Classify(new PlatformNotSupportedException("raw probe text"));

        Assert.Equal(ErrorCatalog.InternalError, classification.Code);
        Assert.Equal(ErrorCategory.UnexpectedInternal, classification.Category);
    }

    [Fact]
    public void UnknownException_NeverClassifiedFromMessageText()
    {
        // The message looks exactly like a timeout, a database failure or a TLS problem; it must
        // be irrelevant — classification is a function of the exception type only.
        var classification = ErrorClassifier.Classify(new InvalidOperationException(
            "timeout of 30s exceeded: SELECT TOP 1 ...; TLS handshake failed; SQL Server instance not found"));

        Assert.Equal(ErrorCatalog.InternalError, classification.Code);
    }

    [Fact]
    public void TimeoutException_IsNotGuessed_UnlikeSocketTimeout()
    {
        // A bare TimeoutException carries no evidence about what timed out (network, database,
        // internal operation), so it must not be reported as a network error.
        var bare = ErrorClassifier.Classify(new TimeoutException("raw probe text"));
        Assert.Equal(ErrorCatalog.InternalError, bare.Code);

        // A timed-out socket operation is a structured signal and is classified as a timeout.
        var network = ErrorClassifier.Classify(new SocketException((int)SocketError.TimedOut));
        Assert.Equal(ErrorCatalog.NetworkTimeout, network.Code);
        Assert.Equal(ErrorCategory.Network, network.Category);
    }

    [Fact]
    public void HttpTransportFailures_ClassifyStructurally()
    {
        var tls = ErrorClassifier.Classify(new HttpRequestException(HttpRequestError.SecureConnectionError, "msg"));
        Assert.Equal(ErrorCatalog.NetworkTlsUntrusted, tls.Code);

        var auth = ErrorClassifier.Classify(new HttpRequestException(HttpRequestError.UserAuthenticationError, "msg"));
        Assert.Equal(ErrorCatalog.AuthenticationFailed, auth.Code);

        var connect = ErrorClassifier.Classify(new HttpRequestException(HttpRequestError.ConnectionError, "msg"));
        Assert.Equal(ErrorCatalog.NetworkUnavailable, connect.Code);
        Assert.True(connect.IsRetryable);
    }

    [Fact]
    public void InnerExceptionChain_PicksTheMostSpecificSignal()
    {
        // Outer exception unclassified; the structured signal lives in the inner exception.
        var chained = new InvalidOperationException("outer", new UnauthorizedAccessException("inner"));

        Assert.Equal(ErrorCatalog.WindowsPermissionDenied, ErrorClassifier.Classify(chained).Code);
    }

    [Fact]
    public void BadHttpRequest_KeepsFrameworkStatusAndNeverEscapesClassification()
    {
        var classification = ErrorClassifier.Classify(new BadHttpRequestException("raw probe text", 413));

        Assert.Equal(ErrorCatalog.BadRequest, classification.Code);
        Assert.Equal(413, classification.Status);
    }

    // ---- SQL error numbers: pure mapping -----------------------------------------------------

    [Theory]
    [InlineData(18456, 8, ErrorCatalog.DatabaseAuthenticationFailed)]
    [InlineData(53, 20, ErrorCatalog.DatabaseUnavailable)]
    [InlineData(10060, 11, ErrorCatalog.DatabaseUnavailable)]
    [InlineData(26, 20, ErrorCatalog.DatabaseInstanceNotFound)]
    [InlineData(40, 16, ErrorCatalog.DatabaseInstanceNotFound)]
    [InlineData(-2, 20, ErrorCatalog.DatabaseTimeout)]
    [InlineData(233, 20, ErrorCatalog.DatabaseConnectionClosed)]
    [InlineData(10054, 20, ErrorCatalog.DatabaseConnectionClosed)]
    [InlineData(4060, 6, ErrorCatalog.DatabaseAccessDenied)]
    [InlineData(262, 16, ErrorCatalog.DatabasePermissionDenied)]
    [InlineData(229, 16, ErrorCatalog.DatabasePermissionDenied)]
    [InlineData(5170, 16, ErrorCatalog.DatabaseFileError)]
    [InlineData(1105, 16, ErrorCatalog.DatabaseDiskFull)]
    [InlineData(1205, 13, ErrorCatalog.ConcurrencyConflict)]
    [InlineData(2601, 14, ErrorCatalog.UniqueConstraintConflict)]
    [InlineData(2627, 14, ErrorCatalog.UniqueConstraintConflict)]
    public void SqlErrorNumbers_MapPurely(int number, int sqlClass, string expected)
    {
        Assert.Equal(expected, SqlErrorClassifier.MapNumber(number, sqlClass));
    }

    [Fact]
    public void SqlErrorNumbers_LinuxNetworkError_ClassifiesAsUnavailable()
    {
        Assert.Equal(
            ErrorCatalog.DatabaseUnavailable,
            SqlErrorClassifier.MapNumber(0, 20));
    }

    [Fact]
    public void SqlErrorNumbers_UnmappedNumber_ReturnsNull()
    {
        Assert.Null(SqlErrorClassifier.MapNumber(99999, 15));
        // A low-severity 0 is a key-not-found, not a network fault.
        Assert.Null(SqlErrorClassifier.MapNumber(0, 15));
    }

    // ---- Correlation id ----------------------------------------------------------------------

    [Fact]
    public void CorrelationId_IsServerGenerated_NeverCallerControlled()
    {
        var context = CreateBufferedContext();

        var first = ApiErrorResponses.GetOrCreateCorrelationId(context);
        var second = ApiErrorResponses.GetOrCreateCorrelationId(context);

        Assert.Equal(first, second);
        Assert.Equal(32, first.Length);
        Assert.Matches("^[0-9a-f]{32}$", first);
    }

    [Fact]
    public void CorrelationId_RejectsJunkPreExistingId_AndGeneratesFresh()
    {
        var context = CreateBufferedContext();
        // A caller-controlled value must never survive as the correlation id.
        context.Items[ApiErrorResponses.CorrelationIdItemKey] = "not-a-hex-32-char-id";

        var id = ApiErrorResponses.GetOrCreateCorrelationId(context);

        Assert.NotEqual("not-a-hex-32-char-id", id);
        Assert.Equal(32, id.Length);
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    [Fact]
    public void CorrelationId_PreservesAValidPreExistingId()
    {
        var context = new DefaultHttpContext();
        context.Items[ApiErrorResponses.CorrelationIdItemKey] = new string('a', 32);

        Assert.Equal(new string('a', 32), ApiErrorResponses.GetOrCreateCorrelationId(context));
    }

    // ---- Response contract -------------------------------------------------------------------

    [Fact]
    public void BuildBody_IsStableAndSafe()
    {
        var classification = ErrorCatalog.Resolve(ErrorCatalog.DatabaseUnavailable);
        var body = ApiErrorResponses.BuildBody(classification, new string('b', 32));

        Assert.Equal("database_unavailable", body["errorCode"]);
        Assert.Equal("database_unavailable", body["detail"]);
        Assert.Equal("database", body["category"]);
        Assert.Equal("high", body["severity"]);
        Assert.Equal("Vendor", body["source"]);
        Assert.Equal(classification.UserMessage, body["title"]);
        Assert.Equal(classification.UserMessage, body["userMessage"]);
        Assert.Equal(classification.SuggestedAction, body["suggestedAction"]);
        Assert.Equal(new string('b', 32), body["correlationId"]);
        Assert.True((bool)body["isRetryable"]!);
        Assert.Equal(503, body["status"]);
        Assert.False(string.IsNullOrWhiteSpace((string)body["timestamp"]!));

        // The body exposes exactly the safe, stable fields and nothing else.
        var keys = body.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        Assert.Equal(
            new[]
            {
                "category", "correlationId", "detail", "errorCode", "isRetryable",
                "severity", "source", "status", "suggestedAction", "timestamp", "title", "userMessage",
            },
            keys);
    }

    [Fact]
    public async Task WriteProblemAsync_WritesContractWithSafetyHeaders_AndRetryAfterOnlyWhenRetryable()
    {
        // Retryable, server-status failure: Retry-After is set.
        var retryable = CreateBufferedContext();
        await ApiErrorResponses.WriteProblemAsync(retryable, ErrorCatalog.Resolve(ErrorCatalog.NetworkUnavailable), new string('c', 32));

        Assert.Equal(503, retryable.Response.StatusCode);
        Assert.Equal("application/problem+json", retryable.Response.ContentType);
        Assert.Equal(new string('c', 32), retryable.Response.Headers["X-Correlation-Id"].ToString());
        Assert.Contains("no-store", retryable.Response.Headers.CacheControl.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("30", retryable.Response.Headers.RetryAfter.ToString());
        var retryableBody = await ReadBody(retryable);
        using (var json = JsonDocument.Parse(retryableBody))
        {
            Assert.Equal("network_unreachable", json.RootElement.GetProperty("errorCode").GetString());
            Assert.Equal(new string('c', 32), json.RootElement.GetProperty("correlationId").GetString());
        }

        // Non-retryable 5xx: no Retry-After header.
        var notRetryable = new DefaultHttpContext();
        await ApiErrorResponses.WriteProblemAsync(notRetryable, ErrorCatalog.Resolve(ErrorCatalog.InternalError), new string('d', 32));

        Assert.Equal(500, notRetryable.Response.StatusCode);
        Assert.True(string.IsNullOrEmpty(notRetryable.Response.Headers.RetryAfter.ToString()));

        // Retryable but not a 5xx status: still no Retry-After.
        var clientRetryable = new DefaultHttpContext();
        await ApiErrorResponses.WriteProblemAsync(clientRetryable, ErrorCatalog.Resolve(ErrorCatalog.ConcurrencyConflict), new string('e', 32));

        Assert.Equal(409, clientRetryable.Response.StatusCode);
        Assert.True(string.IsNullOrEmpty(clientRetryable.Response.Headers.RetryAfter.ToString()));
    }

    [Fact]
    public async Task WriteProblemAsync_MessageOverride_ReplacesOnlyTheMessage()
    {
        const string overrideMessage = "پیام وضعیت برای این حالت.";
        var context = new DefaultHttpContext();

        await ApiErrorResponses.WriteProblemAsync(
            context,
            ErrorCatalog.Resolve(ErrorCatalog.SchemaUpdateRequired),
            new string('f', 32),
            overrideMessage);

        var body = await ReadBody(context);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(overrideMessage, json.RootElement.GetProperty("userMessage").GetString());
        Assert.Equal(overrideMessage, json.RootElement.GetProperty("title").GetString());
        Assert.Equal("schema_update_required", json.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal("503", json.RootElement.GetProperty("status").ToString());
    }

    [Fact]
    public async Task WritePlainErrorAsync_WritesPlainGenericBody()
    {
        var context = new DefaultHttpContext();
        var id = new string('9', 32);

        await ApiErrorResponses.WritePlainErrorAsync(context, id);

        Assert.Equal("text/plain; charset=utf-8", context.Response.ContentType);
        Assert.Equal(id, context.Response.Headers["X-Correlation-Id"].ToString());
        Assert.Contains("no-store", context.Response.Headers.CacheControl.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.True(string.IsNullOrEmpty(context.Response.Headers.RetryAfter.ToString()));
        var body = await ReadBody(context);
        Assert.Equal($"An unexpected error occurred. Reference: {id}.", body);
    }

    // ---- Log/response correlation ------------------------------------------------------------

    [Fact]
    public void LogRequestFailure_LogsOnlySafeFields_AndTheSameCorrelationId()
    {
        var secret = "secret-token-12345";
        var logger = new CapturingLogger();
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";

        SafeExceptionLogging.LogRequestFailure(logger, context, new InvalidOperationException(secret));

        Assert.Single(logger.Entries);
        var log = logger.Entries[0];
        Assert.Equal(LogLevel.Error, log.Level);
        var id = ApiErrorResponses.GetOrCreateCorrelationId(context);
        Assert.Contains($"FailureId={id}", log.Message, StringComparison.Ordinal);
        Assert.Contains("Method=POST", log.Message, StringComparison.Ordinal);
        // The technical type is logged as fixed metadata; the message text is never logged.
        Assert.Contains("InvalidOperationException", log.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, log.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("boom", log.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LogRequestFailure_MethodNormalization_NeverLeaksCallerData()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "WHATEVER-METHOD-IS";

        var logger = new CapturingLogger();
        SafeExceptionLogging.LogRequestFailure(logger, context, new InvalidOperationException("boom"));

        Assert.Single(logger.Entries);
        Assert.Contains("Method=OTHER", logger.Entries[0].Message, StringComparison.Ordinal);
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    private static DefaultHttpContext CreateBufferedContext()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task<string> ReadBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        return await reader.ReadToEndAsync();
    }
}
