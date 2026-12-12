using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Server.Infrastructure.Logging;

/// <summary>Writes customer-service events to a fixed Windows source and falls back to the protected data folder.</summary>
public sealed class CustomerServiceLogProvider : ILoggerProvider
{
    public const string EventSourceName = "FaranouCustomerServer";
    public const string EventLogName = "Application";

    private static readonly Regex SecretAssignment = new(
        "(?i)(password|pwd|user\\s*id|uid|data\\s*source|initial\\s*catalog|connection\\s*string|access[_ -]?token|refresh[_ -]?token|token|secret|private[_ -]?key)\\s*[:=]\\s*([^;\\r\\n,}]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex PemPrivateKey = new(
        "-----BEGIN [^-]*PRIVATE KEY-----.*?-----END [^-]*PRIVATE KEY-----",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private readonly string _fallbackPath;
    private readonly object _fileLock = new();
    private bool _disposed;

    public CustomerServiceLogProvider(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _fallbackPath = Path.Combine(Path.GetFullPath(dataDirectory), "customer-service.log");
    }

    public ILogger CreateLogger(string categoryName) => new CustomerServiceLogger(this, categoryName);

    public void Dispose() => _disposed = true;

    private void Write(string category, LogLevel level, EventId eventId, string message, Exception? exception)
    {
        if (_disposed || level == LogLevel.None) return;
        try
        {
            var entry = Sanitize($"{DateTimeOffset.UtcNow:O} [{level}] {category} EventId={eventId.Id} {message}" +
                (exception is null ? string.Empty : $"{Environment.NewLine}{exception}"));
            try
            {
                if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                if (!EventLog.SourceExists(EventSourceName) ||
                    !string.Equals(EventLog.LogNameFromSourceName(EventSourceName, "."), EventLogName, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("The customer Event Log source is missing or registered to an unexpected log.");
                }
                EventLog.WriteEntry(EventSourceName, entry, ToEntryType(level), eventId.Id);
            }
            catch
            {
                TryWriteFallback(entry);
            }
        }
        catch
        {
            // Logging must never bring down the customer host, including formatting and redaction failures.
        }
    }

    private void TryWriteFallback(string message)
    {
        try
        {
            lock (_fileLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_fallbackPath)!);
                using var stream = new FileStream(_fallbackPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.WriteThrough);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.WriteLine(message);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
        }
        catch
        {
            // Both destinations are best-effort. Never let a broken logging sink fail application work.
        }
    }

    private static string Sanitize(string message)
    {
        var redacted = SecretAssignment.Replace(message, "$1=[REDACTED]");
        return PemPrivateKey.Replace(redacted, "[PRIVATE KEY REDACTED]");
    }

    private static EventLogEntryType ToEntryType(LogLevel level) => level switch
    {
        LogLevel.Critical or LogLevel.Error => EventLogEntryType.Error,
        LogLevel.Warning => EventLogEntryType.Warning,
        _ => EventLogEntryType.Information,
    };

    private sealed class CustomerServiceLogger(CustomerServiceLogProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            try { provider.Write(category, logLevel, eventId, formatter(state, exception), exception); }
            catch { }
        }
    }

    private sealed class NullScope : IDisposable
    {
        public static NullScope Instance { get; } = new();
        public void Dispose() { }
    }
}
