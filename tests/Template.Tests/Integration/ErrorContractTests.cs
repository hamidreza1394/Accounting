using System.Collections.Concurrent;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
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
            new TimeoutException("timeout"));
        await ApiEndpoints.WriteUnexpectedErrorAsync(context);

        Assert.Equal(503, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        using var json = System.Text.Json.JsonDocument.Parse(body);
        Assert.Equal("network_timeout", json.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal("network", json.RootElement.GetProperty("category").GetString());
        Assert.True(json.RootElement.GetProperty("isRetryable").GetBoolean());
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
