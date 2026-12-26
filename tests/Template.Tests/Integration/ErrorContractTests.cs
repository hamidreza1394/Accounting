using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Infrastructure.Errors;
using Infrastructure.Middlewares;
using Server.Api;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Contract tests for the Phase 1 customer error handling: one correlation id across the response,
/// the log line and the body; an RFC 9457-style body with the stable extra fields; SQL numbers
/// mapped to stable codes; Windows-permission and network failures never reported as database or
/// configuration failures; unknown errors never exposing internals; retryability limited to the
/// truly transient failures; and client-cancel/499 behavior preserved.
/// </summary>
public sealed class ErrorContractTests
{
    private const string Secret = "SYNTHETIC_SECRET_TOKEN_521";

    [Fact]
    public async Task ApiBranch_ResponseBodyAndHeader_CarryTheSameCorrelationId_AsTheLogLine()
    {
        var logs = new CaptureProvider();
        using var server = new TestServer(new WebHostBuilder()
            .ConfigureLogging(builder => builder.ClearProviders().AddFilter("Microsoft.AspNetCore", LogLevel.Warning).AddProvider(logs))
            .Configure(app =>
            {
                app.UseMiddleware<SafeRequestExceptionMiddleware>();
                app.Run(_ => throw new InvalidOperationException("Password=" + Secret));
            }));
        using var client = server.CreateClient();
        using var response = await client.GetAsync("/api/v1/session");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(500, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        Assert.DoesNotContain(Secret, body, StringComparison.Ordinal);

        using var json = System.Text.Json.JsonDocument.Parse(body);
        var root = json.RootElement;
        var correlationId = response.Headers.GetValues(ApiErrorResponses.CorrelationIdHeader).Single();
        Assert.Equal(32, correlationId.Length);
        Assert.Equal(correlationId, root.GetProperty("correlationId").GetString());
        Assert.Equal("internal_error", root.GetProperty("errorCode").GetString());
        Assert.Equal("unexpected_internal", root.GetProperty("category").GetString());
        Assert.Equal("high", root.GetProperty("severity").GetString());
        Assert.Equal(500, root.GetProperty("status").GetInt32());
        Assert.False(root.GetProperty("isRetryable").GetBoolean());
        Assert.Equal("Server", root.GetProperty("source").GetString());
        Assert.NotEqual(string.Empty, root.GetProperty("title").GetString());
        Assert.NotEqual(string.Empty, root.GetProperty("suggestedAction").GetString());
        Assert.True(root.GetProperty("timestamp").GetString()!.EndsWith("Z"));
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.Ordinal);

        Assert.Contains(logs.Entries, entry => entry.Message.Contains("FailureId=" + correlationId));
        Assert.All(logs.Entries, entry =>
        {
            Assert.DoesNotContain(Secret, entry.Message, StringComparison.Ordinal);
            Assert.Null(entry.Exception);
        });
    }

    [Fact]
    public async Task ProblemBody_ContainsTheFullStableContractShape()
    {
        var logProvider = new CaptureProvider();
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logProvider));
        using var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(loggerFactory)
            .BuildServiceProvider();
        var context = CreateContext(services, new InvalidOperationException(Secret));

        await ApiEndpoints.WriteUnexpectedErrorAsync(context);

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();

        using var json = System.Text.Json.JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal(500, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        Assert.True(root.GetProperty("title").GetString()!.Length > 0);
        Assert.Equal("internal_error", root.GetProperty("errorCode").GetString());
        Assert.Equal("unexpected_internal", root.GetProperty("category").GetString());
        Assert.Equal("high", root.GetProperty("severity").GetString());
        Assert.False(root.GetProperty("isRetryable").GetBoolean());
        Assert.Equal("Server", root.GetProperty("source").GetString());
        Assert.Equal(ApiErrorResponses.GetOrCreateCorrelationId(context), root.GetProperty("correlationId").GetString());
        Assert.True(root.GetProperty("timestamp").GetString()!.EndsWith("Z"));
        Assert.DoesNotContain(Secret, body, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.Ordinal);
        Assert.Contains(logProvider.Entries, entry => entry.Message.Contains("FailureId=" + ApiErrorResponses.GetOrCreateCorrelationId(context)));
    }

    [Fact]
    public async Task ClientError_PreservesFrameworkStatus_WithoutLoggingOrLeakingDetails()
    {
        const string parserDetail = "sensitive request-body parser detail";
        var exception = new BadHttpRequestException(parserDetail, StatusCodes.Status413PayloadTooLarge);
        var logProvider = new CaptureProvider();
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logProvider));
        using var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(loggerFactory)
            .BuildServiceProvider();
        var context = CreateContext(services, exception);

        await ApiEndpoints.WriteUnexpectedErrorAsync(context);

        Assert.Equal(413, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();

        Assert.Contains("درخواست نامعتبر است", body, StringComparison.Ordinal);
        Assert.DoesNotContain(parserDetail, body, StringComparison.Ordinal);
        Assert.DoesNotContain(logProvider.Entries, entry => entry.Message.Contains("Unexpected request failure"));
    }

    [Fact]
    public async Task WindowsPermissionDenial_NeverClassifiesAsADatabaseError()
    {
        var classification = ErrorClassifier.Classify(new UnauthorizedAccessException("access denied to C:\\secrets"));

        Assert.Equal(ErrorCatalog.WindowsPermissionDenied, classification.Code);
        Assert.Equal("windows_permissions", ErrorCategoryNames.Code(classification.Category));
        Assert.NotEqual(ErrorCatalog.DatabaseError, classification.Code);
        Assert.False(classification.IsRetryable);

        var context = CreateContext(new ServiceCollection().BuildServiceProvider(),
            new UnauthorizedAccessException("access denied"));
        await ApiEndpoints.WriteUnexpectedErrorAsync(context);

        Assert.Equal(500, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        using var json = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal("windows_permission_denied", json.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task NetworkFailure_NeverClassifiesAsConfigurationOrDatabase()
    {
        var classification = ErrorClassifier.Classify(new HttpRequestException("connection refused"));

        Assert.Equal(ErrorCatalog.NetworkUnavailable, classification.Code);
        Assert.NotEqual(ErrorCatalog.ConfigInvalid, classification.Code);
        Assert.NotEqual(ErrorCatalog.DatabaseError, classification.Code);
        Assert.True(classification.IsRetryable);

        var context = CreateContext(new ServiceCollection().BuildServiceProvider(),
            new HttpRequestException("connection refused"));
        await ApiEndpoints.WriteUnexpectedErrorAsync(context);

        Assert.Equal(503, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        using var json = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal("network_unreachable", json.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal("network", json.RootElement.GetProperty("category").GetString());
        Assert.True(json.RootElement.GetProperty("isRetryable").GetBoolean());
        Assert.Equal("30", context.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public void ABareTimeoutException_IsNotANetworkTimeout()
    {
        // No structural evidence about what timed out (network, database, file system, internal
        // operation): the honest answer is the unknown error, never a guessed network timeout.
        var classification = ErrorClassifier.Classify(new TimeoutException("timeout"));

        Assert.Equal(ErrorCatalog.InternalError, classification.Code);
        Assert.NotEqual(ErrorCatalog.NetworkTimeout, classification.Code);
        Assert.False(classification.IsRetryable);
    }

    [Fact]
    public void ASocketExceptionWithTimedOutCode_IsANetworkTimeout()
    {
        var classification = ErrorClassifier.Classify(new SocketException((int)SocketError.TimedOut));

        Assert.Equal(ErrorCatalog.NetworkTimeout, classification.Code);
        Assert.True(classification.IsRetryable);
    }

    [Fact]
    public void ASocketExceptionWithAnotherError_IsNetworkUnavailable()
    {
        var classification = ErrorClassifier.Classify(new SocketException((int)SocketError.ConnectionRefused));

        Assert.Equal(ErrorCatalog.NetworkUnavailable, classification.Code);
        Assert.True(classification.IsRetryable);
    }

    [Fact]
    public void ATimeoutExceptionWrappingATimedOutSocket_IsANetworkTimeout()
    {
        var classification = ErrorClassifier.Classify(new TimeoutException("timeout",
            new SocketException((int)SocketError.TimedOut)));

        Assert.Equal(ErrorCatalog.NetworkTimeout, classification.Code);
        Assert.True(classification.IsRetryable);
    }

    [Fact]
    public async Task BareTimeoutException_ReportsInternalError_WithoutLeakingTheMessage()
    {
        var context = CreateContext(new ServiceCollection().BuildServiceProvider(),
            new TimeoutException("secret-timeout-" + Secret));
        await ApiEndpoints.WriteUnexpectedErrorAsync(context);

        Assert.Equal(500, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        using var json = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal("internal_error", json.RootElement.GetProperty("errorCode").GetString());
        Assert.DoesNotContain(Secret, body, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigurationError_PreservesItsOwnCategoryAndIsNotADatabaseFailure()
    {
        var classification = ErrorClassifier.Classify(new OptionsValidationException("options", typeof(object), new[] { "bad configuration" }));
        Assert.Equal(ErrorCatalog.ConfigInvalid, classification.Code);
        Assert.NotEqual(ErrorCatalog.DatabaseError, classification.Code);
        Assert.False(classification.IsRetryable);
    }

    [Fact]
    public void UnknownError_ExposesNoInternals()
    {
        var classification = ErrorClassifier.Classify(new InvalidOperationException("secret token " + Secret));
        Assert.Equal(ErrorCatalog.InternalError, classification.Code);
        Assert.Equal(ErrorCategory.UnexpectedInternal, classification.Category);
        Assert.False(classification.IsRetryable);
        Assert.DoesNotContain(Secret, classification.UserMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, classification.SuggestedAction, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(53, ErrorCatalog.DatabaseUnavailable)]
    [InlineData(26, ErrorCatalog.DatabaseInstanceNotFound)]
    [InlineData(18456, ErrorCatalog.DatabaseAuthenticationFailed)]
    [InlineData(-2, ErrorCatalog.DatabaseTimeout)]
    [InlineData(233, ErrorCatalog.DatabaseConnectionClosed)]
    [InlineData(4060, ErrorCatalog.DatabaseAccessDenied)]
    [InlineData(262, ErrorCatalog.DatabasePermissionDenied)]
    [InlineData(1105, ErrorCatalog.DatabaseDiskFull)]
    [InlineData(2601, ErrorCatalog.UniqueConstraintConflict)]
    [InlineData(1205, ErrorCatalog.ConcurrencyConflict)]
    [InlineData(2627, ErrorCatalog.UniqueConstraintConflict)]
    // 51401: this code base's own "busy" signal for a transaction that could not take its application lock;
    // 51402: the same lock lost to a deadlock, the transient failure class of SQL Server's own 1205.
    [InlineData(51401, ErrorCatalog.DatabaseBusy)]
    [InlineData(51402, ErrorCatalog.ConcurrencyConflict)]
    public void SqlErrorNumbers_MapToStableCatalogCodes(int number, string expected)
    {
        Assert.Equal(expected, SqlErrorClassifier.MapNumber(number, 1));
    }

    [Fact]
    public void NetworkRelatedSnIZeroError_MapsToUnavailableOnlyAtSeverity20()
    {
        Assert.Equal(ErrorCatalog.DatabaseUnavailable, SqlErrorClassifier.MapNumber(0, 20));
        Assert.Null(SqlErrorClassifier.MapNumber(0, 19));
    }

    [Theory]
    [InlineData(ErrorCatalog.NetworkUnavailable, true)]
    [InlineData(ErrorCatalog.NetworkTimeout, true)]
    [InlineData(ErrorCatalog.DatabaseUnavailable, true)]
    [InlineData(ErrorCatalog.DatabaseTimeout, true)]
    [InlineData(ErrorCatalog.DatabaseBusy, true)]
    [InlineData(ErrorCatalog.DatabaseConnectionClosed, true)]
    [InlineData(ErrorCatalog.ConcurrencyConflict, true)]
    [InlineData(ErrorCatalog.UniqueConstraintConflict, false)]
    [InlineData(ErrorCatalog.InternalError, false)]
    [InlineData(ErrorCatalog.WindowsPermissionDenied, false)]
    [InlineData(ErrorCatalog.FileSystemError, false)]
    [InlineData(ErrorCatalog.DatabaseAuthenticationFailed, false)]
    [InlineData(ErrorCatalog.DatabaseDiskFull, false)]
    [InlineData(ErrorCatalog.DatabaseInstanceNotFound, false)]
    [InlineData(ErrorCatalog.AccessDenied, false)]
    [InlineData(ErrorCatalog.BadRequest, false)]
    [InlineData(ErrorCatalog.ConfigInvalid, false)]
    [InlineData(ErrorCatalog.AuthenticationFailed, false)]
    public void IsRetryable_OnlyForGenuinelyTransientFailures(string code, bool expected)
    {
        Assert.Equal(expected, ErrorCatalog.Resolve(code).IsRetryable);
    }


    [Fact]
    public void TlsFailures_ComeFromStructuredTransportEvidence_NotFromMessageText()
    {
        var tls = ErrorClassifier.Classify(new HttpRequestException(HttpRequestError.SecureConnectionError, "handshake failed"));
        Assert.Equal(ErrorCatalog.NetworkTlsUntrusted, tls.Code);
        Assert.False(tls.IsRetryable);
        Assert.Equal(500, tls.Status);

        // The same words inside a bare AuthenticationException are never enough evidence of TLS.
        var messageOnly = ErrorClassifier.Classify(new AuthenticationException("The remote certificate is invalid; certificate trust failed"));
        Assert.Equal(ErrorCatalog.AuthenticationFailed, messageOnly.Code);
        Assert.False(messageOnly.IsRetryable);
    }

    [Fact]
    public void TlsClassification_NeverLeaksCertificateDetails()
    {
        const string secret = "CN=acme-prod.example;Issuer=CN=AcmeRoot;Server=sth.internal;token=" + Secret;
        var classification = ErrorClassifier.Classify(new HttpRequestException(HttpRequestError.SecureConnectionError, secret));

        Assert.Equal(ErrorCatalog.NetworkTlsUntrusted, classification.Code);
        Assert.DoesNotContain("acme-prod", classification.UserMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("Issuer", classification.UserMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("sth.internal", classification.UserMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("token", classification.UserMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("Issuer", classification.SuggestedAction, StringComparison.Ordinal);
    }

    [Fact]
    public void DnsAndConnectionFailures_AreNetworkUnavailable_NotTlsOrDatabase()
    {
        var dns = ErrorClassifier.Classify(new HttpRequestException(HttpRequestError.NameResolutionError, "host not found"));
        Assert.Equal(ErrorCatalog.NetworkUnavailable, dns.Code);
        Assert.True(dns.IsRetryable);

        var connection = ErrorClassifier.Classify(new HttpRequestException(HttpRequestError.ConnectionError, "connection refused"));
        Assert.Equal(ErrorCatalog.NetworkUnavailable, connection.Code);
        Assert.True(connection.IsRetryable);

        var refusedSocket = ErrorClassifier.Classify(new SocketException((int)SocketError.ConnectionRefused));
        Assert.Equal(ErrorCatalog.NetworkUnavailable, refusedSocket.Code);
        Assert.True(refusedSocket.IsRetryable);
    }

    [Fact]
    public void UserAuthenticationRejection_IsNotATlsOrNetworkError()
    {
        var classification = ErrorClassifier.Classify(new HttpRequestException(HttpRequestError.UserAuthenticationError, "401"));

        Assert.Equal(ErrorCatalog.AuthenticationFailed, classification.Code);
        Assert.False(classification.IsRetryable);
    }

    [Fact]
    public void DatabasePermissionDenied_SuggestionIsRuntimeSafe_AndSetupOnly()
    {
        // Regression: CodeRabbit review (PR #969) — no runtime error message may tell the
        // operator to grant db_owner (or CREATE DATABASE) to the Runtime account.
        // db_datareader/db_datawriter stay the Runtime contract; creation is setup-only.
        var classification = ErrorCatalog.Resolve(ErrorCatalog.DatabasePermissionDenied);
        var action = classification.SuggestedAction;

        Assert.DoesNotContain("db_owner", action, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE DATABASE", action, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("db_datareader", action, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("db_datawriter", action, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Setup", action, StringComparison.OrdinalIgnoreCase);
        Assert.False(classification.IsRetryable);
    }

    [Fact]
    public async Task WriteBody_OnAStartedResponse_IsANoop()
    {
        var memoryStream = new MemoryStream();
        var context = new DefaultHttpContext();
        context.Response.Body = memoryStream;
        var started = new StartedResponse();
        context.Features.Set<IHttpResponseFeature>(started);
        context.Request.Method = "GET";
        context.Request.Path = "/api/v1/session";

        await ApiErrorResponses.WritePlainErrorAsync(context, "0123456789abcdef0123456789abcdef01234567");
        await ApiErrorResponses.WriteProblemAsync(context, ErrorCatalog.Resolve(ErrorCatalog.InternalError), "0123456789abcdef0123456789abcdef01234567");

        // Nothing was written: a started response cannot safely be replaced.
        Assert.Equal(0L, memoryStream.Length);
        Assert.Equal(0, started.Headers[ApiErrorResponses.CorrelationIdHeader].Count);
        Assert.Equal(0, started.Headers["Retry-After"].Count);
    }

    [Fact]
    public async Task Filter_OnStartedResponse_PropagatesWithoutWritingASecondBody()
    {
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(new CaptureProvider()));
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpResponseFeature>(new StartedResponse());
        context.Request.Method = "GET";
        context.Request.Path = "/api/v1/session";
        context.SetEndpoint(CreateEndpoint());
        var filter = new ApiResponseFilter(factory.CreateLogger<ApiResponseFilter>());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => filter.InvokeAsync(EndpointFilterInvocationContext.Create(context),
                _ => throw new InvalidOperationException(Secret)).AsTask());
    }

    [Fact]
    public async Task ErrorResponses_RemoveStaleHeadersAndNeverKeepRetryAfter()
    {
        var context = CreateContext(new ServiceCollection().BuildServiceProvider(),
            new UnauthorizedAccessException("access denied"));
        context.Response.Headers.CacheControl = "public, max-age=120";
        context.Response.Headers["Retry-After"] = "30";

        await ApiEndpoints.WriteUnexpectedErrorAsync(context);

        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal(0, context.Response.Headers["Retry-After"].Count);
    }

    [Fact]
    public async Task RetryableError_KeepsRetryAfter()
    {
        var context = CreateContext(new ServiceCollection().BuildServiceProvider(),
            new HttpRequestException(HttpRequestError.ConnectionError, "refused"));

        await ApiEndpoints.WriteUnexpectedErrorAsync(context);

        Assert.Equal("30", context.Response.Headers.RetryAfter.ToString());
    }


    [Fact]
    public async Task NonRetryableError_DoesNotKeepRetryAfter_EvenFromStaleHeaders()
    {
        var context = CreateContext(new ServiceCollection().BuildServiceProvider(),
            new InvalidOperationException("boom"));
        context.Response.Headers["Retry-After"] = "60";

        await ApiEndpoints.WriteUnexpectedErrorAsync(context);

        Assert.Equal(0, context.Response.Headers["Retry-After"].Count);
    }

    private static Endpoint CreateEndpoint() => new RouteEndpointBuilder(
        _ => Task.CompletedTask, RoutePatternFactory.Parse("/api/items/{id}"), 0).Build();

    private sealed class StartedResponse : IHttpResponseFeature
    {
        public int StatusCode { get; set; } = 200;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => true;
        public void OnStarting(Func<object, Task> callback, object state) { }
        public void OnCompleted(Func<object, Task> callback, object state) { }
    }

    [Fact]
    public async Task ClientAbort_Preserves499AndSkipsLogging()
    {
        var logProvider = new CaptureProvider();
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logProvider));
        var context = new DefaultHttpContext
        {
            RequestAborted = new CancellationToken(true),
        };
        context.Request.Method = "GET";
        context.Request.Path = "/api/v1/session";
        var middleware = new SafeRequestExceptionMiddleware(
            _ => throw new OperationCanceledException("client went away"),
            loggerFactory.CreateLogger<SafeRequestExceptionMiddleware>());

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status499ClientClosedRequest, context.Response.StatusCode);
        Assert.Empty(logProvider.Entries);
    }

    [Fact]
    public async Task PageBranch_DoesNotEchoInternals_AndKeepsPlainTextBody()
    {
        var logProvider = new CaptureProvider();
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logProvider));
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton<ILoggerFactory>(loggerFactory).BuildServiceProvider(),
        };
        context.Request.Method = "GET";
        context.Request.Path = "/pages/error";
        context.Response.Body = new MemoryStream();
        var middleware = new SafeRequestExceptionMiddleware(
            _ => throw new InvalidOperationException("secret token " + Secret),
            loggerFactory.CreateLogger<SafeRequestExceptionMiddleware>());

        await middleware.InvokeAsync(context);

        Assert.Equal(500, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        Assert.Contains("Reference: ", body, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, body, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.Ordinal);
        Assert.Contains(logProvider.Entries, entry => entry.Message.Contains("Unexpected request failure"));
    }

    private static DefaultHttpContext CreateContext(IServiceProvider services, Exception exception)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/v1/provisioning/apply";
        context.Response.Body = new MemoryStream();
        context.Features.Set<IExceptionHandlerFeature>(new TestExceptionHandlerFeature(exception));
        return context;
    }

    private sealed class TestExceptionHandlerFeature(Exception error) : IExceptionHandlerFeature
    {
        public Exception Error { get; } = error;
    }

    private sealed class CaptureProvider : ILoggerProvider
    {
        public ConcurrentQueue<Entry> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(Entries);
        public void Dispose() { }

        public sealed record Entry(string Message, Exception? Exception);
    }

    private sealed class CaptureLogger(ConcurrentQueue<CaptureProvider.Entry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => entries.Enqueue(new CaptureProvider.Entry(formatter(state, exception), exception));
    }
}
