using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Target-bound <see cref="IVendorAuditWriter"/> for recovery: writes ONLY through a standalone
/// <see cref="VendorDbContext"/> (<see cref="RecoveryDbContextOptions"/> with NullLoggerFactory, no host DI,
/// explicit CommandTimeout) built from the proven recovery/migration connection string, and verifies
/// DB_NAME() of the open session matches the connection's InitialCatalog before appending. If the target
/// refuses (offline, missing VendorAuditEvents, insufficient INSERT permission), it throws so callers report
/// auditRecorded=false and fall back honestly to the local owner-only .audit file. Never uses host DI
/// IVendorAuditWriter (which writes to the host's configured VendorDbContext, possibly a different DB).
/// </summary>
internal sealed class TargetBoundAuditWriter(string connectionString, TimeProvider timeProvider) : IVendorAuditWriter, IAsyncDisposable
{
    private readonly string _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private VendorDbContext? _context;
    private VendorAuditWriter? _writer;
    private bool _verifiedTarget;

    public async Task<VendorAuditWriteResult> AppendAsync(
        VendorAuditWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        _context ??= new VendorDbContext(RecoveryDbContextOptions.Create(_connectionString, commandTimeoutSeconds: 30));
        if (!_verifiedTarget)
        {
            if (!await VerifyTargetCatalogAsync(_context, _connectionString, cancellationToken))
            {
                throw new InvalidOperationException("Recovery audit target database identity did not match.");
            }

            _verifiedTarget = true;
        }

        _writer ??= new VendorAuditWriter(_context, _timeProvider);
        return await _writer.AppendAsync(request, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_context is not null)
        {
            await _context.DisposeAsync();
            _context = null;
            _writer = null;
        }
    }

    internal static async Task<bool> VerifyTargetCatalogAsync(
        VendorDbContext db,
        string connectionString,
        CancellationToken cancellationToken)
    {
        var expectedCatalog = new SqlConnectionStringBuilder(connectionString).InitialCatalog.Trim();
        if (expectedCatalog.Length == 0)
        {
            return false;
        }

        if (db.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
        {
            await db.Database.OpenConnectionAsync(cancellationToken);
        }

        var connection = db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 15;
        command.CommandText = "SELECT CONVERT(nvarchar(128), DB_NAME())";
        var actual = (await command.ExecuteScalarAsync(cancellationToken)) as string;
        return !string.IsNullOrWhiteSpace(actual) &&
               string.Equals(actual.Trim(), expectedCatalog, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Scope factory wrapper given to <see cref="Faranou.Vendor.Host.Schema.VendorSchemaService"/> ONLY from
/// <see cref="RecoveryVendorSchemaService"/>. In the base class's ApplyAsync flow every overridden method
/// (ReadStatusAsync / OpenMigrationTargetAsync / ReadRuntimeIdentityAsync) uses its own standalone explicit
/// contexts; the sole remaining user of scopeFactory in VendorSchemaService.ApplyAsync is the private
/// TryAuditAsync, which resolves IVendorAuditWriter. This wrapper supplies a TargetBoundAuditWriter over the
/// proven target connection (migration CS, or runtime CS when no separate migration connection is given)
/// and delegates any other service type to the underlying scope. Disposes its writer on both Dispose paths.
/// </summary>
internal sealed class TargetAuditScopeFactory(
    IServiceScopeFactory innerFactory,
    string auditConnectionString,
    TimeProvider timeProvider) : IServiceScopeFactory
{
    private readonly IServiceScopeFactory _innerFactory = innerFactory ?? throw new ArgumentNullException(nameof(innerFactory));
    private readonly string _auditConnectionString = auditConnectionString ?? throw new ArgumentNullException(nameof(auditConnectionString));
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    public IServiceScope CreateScope() => new TargetAuditScope(_innerFactory.CreateScope(), _auditConnectionString, _timeProvider);

    // Bounded budget for writer teardown alone so a stuck connection/context DisposeAsync cannot hang cleanup forever
    // while inner DI scope disposal stays guaranteed in try/finally (#37 preserved).
    private static readonly TimeSpan WriterDisposeBudget = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Disposes writer within a bounded budget via try/finally so the inner DI scope is always disposed even if writer
    /// disposal throws or times out. Non-timeout writer exceptions (e.g. InvalidOperationException) still propagate
    /// unchanged after inner disposal; TimeoutException is swallowed so cleanup never hangs past the budget.
    /// </summary>
    internal static void DisposeSyncSafely(IAsyncDisposable writer, Action disposeInner)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(disposeInner);
        try
        {
            try
            {
                writer.DisposeAsync().AsTask().WaitAsync(WriterDisposeBudget).GetAwaiter().GetResult();
            }
            catch (TimeoutException)
            {
                // Bounded cleanup: writer teardown exceeded budget; inner scope is disposed in finally.
            }
        }
        finally
        {
            disposeInner();
        }
    }

    /// <summary>Async counterpart of <see cref="DisposeSyncSafely"/> (inner DI scope disposal guaranteed in finally).</summary>
    internal static async ValueTask DisposeAsyncSafelyAsync(IAsyncDisposable writer, Func<ValueTask> disposeInnerAsync)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(disposeInnerAsync);
        try
        {
            try
            {
                await writer.DisposeAsync().AsTask().WaitAsync(WriterDisposeBudget).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Bounded cleanup: writer teardown exceeded budget; inner scope is disposed in finally.
            }
        }
        finally
        {
            await disposeInnerAsync().ConfigureAwait(false);
        }
    }

    private sealed class TargetAuditScope : IServiceScope, IAsyncDisposable
    {
        private readonly IServiceScope _innerScope;
        private readonly TargetBoundAuditWriter _auditWriter;
        private readonly IServiceProvider _serviceProvider;
        private bool _disposed;

        public TargetAuditScope(IServiceScope innerScope, string auditConnectionString, TimeProvider timeProvider)
        {
            _innerScope = innerScope;
            _auditWriter = new TargetBoundAuditWriter(auditConnectionString, timeProvider);
            _serviceProvider = new TargetAuditServiceProvider(_innerScope.ServiceProvider, _auditWriter);
        }

        public IServiceProvider ServiceProvider => _serviceProvider;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            TargetAuditScopeFactory.DisposeSyncSafely(_auditWriter, () => _innerScope.Dispose());
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            await TargetAuditScopeFactory.DisposeAsyncSafelyAsync(_auditWriter, DisposeInnerScopeAsync);
        }

        private async ValueTask DisposeInnerScopeAsync()
        {
            if (_innerScope is IAsyncDisposable asyncDisposable)
            {
                await asyncDisposable.DisposeAsync();
            }
            else
            {
                _innerScope.Dispose();
            }
        }
    }

    private sealed class TargetAuditServiceProvider(
        IServiceProvider innerProvider,
        IVendorAuditWriter targetAuditWriter) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            ArgumentNullException.ThrowIfNull(serviceType);
            if (serviceType == typeof(IVendorAuditWriter))
            {
                return targetAuditWriter;
            }

            return innerProvider.GetService(serviceType);
        }
    }
}
