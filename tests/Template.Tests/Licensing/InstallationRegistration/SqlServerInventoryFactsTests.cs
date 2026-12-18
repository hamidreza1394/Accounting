using System.Collections;
using System.Data;
using System.Data.Common;
using Infrastructure.Licensing.InstallationRegistration;
using Xunit;

namespace Template.Tests.Licensing.InstallationRegistration;

public sealed class SqlServerInventoryFactsTests
{
    [Fact]
    public async Task ClosedConnection_IsOpenedReadAndClosedAgain()
    {
        var connection = new FakeDbConnection(ConnectionState.Closed, ["16.0.1000.6"], ["Standard Edition (64-bit)"]);

        var (version, edition) = await WindowsInstallationServerInventoryCollector.TryReadSqlServerFactsAsync(connection);

        Assert.Equal("16.0.1000.6", version);
        Assert.Equal("Standard Edition (64-bit)", edition);
        Assert.Equal(1, connection.OpenCount);
        Assert.Equal(1, connection.CloseCount);
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public async Task AlreadyOpenConnection_IsNotClosed()
    {
        var connection = new FakeDbConnection(ConnectionState.Open, ["16.0.1000.6"], ["Enterprise Edition (64-bit)"]);

        var (version, edition) = await WindowsInstallationServerInventoryCollector.TryReadSqlServerFactsAsync(connection);

        Assert.Equal("16.0.1000.6", version);
        Assert.Equal("Enterprise Edition (64-bit)", edition);
        Assert.Equal(0, connection.OpenCount);
        Assert.Equal(0, connection.CloseCount);
        Assert.Equal(ConnectionState.Open, connection.State);
    }

    [Fact]
    public async Task SqlReadFailure_ReturnsEmptyFactsAndClosesAnOwnedConnection()
    {
        var connection = new FakeDbConnection(ConnectionState.Closed, ["16.0.1000.6"], ["Standard Edition (64-bit)"])
        {
            ThrowOnExecute = true
        };

        var (version, edition) = await WindowsInstallationServerInventoryCollector.TryReadSqlServerFactsAsync(connection);

        Assert.Null(version);
        Assert.Null(edition);
        Assert.Equal(1, connection.OpenCount);
        Assert.Equal(1, connection.CloseCount);
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public async Task ConnectionOpenFailure_ReturnsEmptyFacts()
    {
        var connection = new FakeDbConnection(ConnectionState.Closed, [null], [null])
        {
            ThrowOnOpen = true
        };

        var (version, edition) = await WindowsInstallationServerInventoryCollector.TryReadSqlServerFactsAsync(connection);

        Assert.Null(version);
        Assert.Null(edition);
        Assert.Equal(0, connection.CloseCount);
    }

    [Fact]
    public async Task BrokenConnection_IsLeftUntouched()
    {
        var connection = new FakeDbConnection(ConnectionState.Broken, ["16.0"], ["Standard"]);

        var (version, edition) = await WindowsInstallationServerInventoryCollector.TryReadSqlServerFactsAsync(connection);

        Assert.Null(version);
        Assert.Null(edition);
        Assert.Equal(0, connection.OpenCount);
        Assert.Equal(0, connection.CloseCount);
    }

    [Fact]
    public void WithSqlServerFacts_OnlyReplacesSqlFields()
    {
        var facts = InstallationRegistrationTestSupport.DefaultFacts with
        {
            SqlServerProductVersion = null,
            SqlServerEdition = null
        };

        var updated = WindowsInstallationServerInventoryCollector.WithSqlServerFacts(facts, "16.0.1000.6", "Standard");

        Assert.Equal("16.0.1000.6", updated.SqlServerProductVersion);
        Assert.Equal("Standard", updated.SqlServerEdition);
        Assert.Equal(facts.CpuModel, updated.CpuModel);
        Assert.Equal(facts.PhysicalMemoryBytes, updated.PhysicalMemoryBytes);
        Assert.Equal(facts.OperatingSystemBuild, updated.OperatingSystemBuild);
    }

    private sealed class FakeDbConnection : DbConnection
    {
        private ConnectionState _state;
        private readonly object?[] _row;

        public FakeDbConnection(ConnectionState state, object?[] first, object?[]? second = null)
        {
            _state = state;
            _row = second is null ? first : first.Concat(second).ToArray();
        }

        public int OpenCount { get; private set; }
        public int CloseCount { get; private set; }
        public bool ThrowOnOpen { get; init; }
        public bool ThrowOnExecute { get; init; }

        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "16.0";
        public override ConnectionState State => _state;

        public override void ChangeDatabase(string databaseName) { }
        public override void Close()
        {
            CloseCount++;
            _state = ConnectionState.Closed;
        }

        public override Task CloseAsync()
        {
            Close();
            return Task.CompletedTask;
        }

        public override void Open()
        {
            OpenCount++;
            if (ThrowOnOpen) throw new InvalidOperationException("simulated open failure");
            _state = ConnectionState.Open;
        }

        public override Task OpenAsync(CancellationToken cancellationToken)
        {
            Open();
            return Task.CompletedTask;
        }

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
            throw new NotSupportedException();

        protected override DbCommand CreateDbCommand() =>
            new FakeDbCommand(this, _row, ThrowOnExecute);
    }

    private sealed class FakeDbCommand : DbCommand
    {
        private readonly FakeDbConnection _connection;
        private readonly object?[] _row;
        private readonly bool _throwOnExecute;

        public FakeDbCommand(FakeDbConnection connection, object?[] row, bool throwOnExecute)
        {
            _connection = connection;
            _row = row;
            _throwOnExecute = throwOnExecute;
        }

        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; } = CommandType.Text;
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = null;
        protected override DbParameterCollection DbParameterCollection => throw new NotSupportedException();
        protected override DbTransaction? DbTransaction { get; set; }

        public override void Cancel() { }
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object? ExecuteScalar() => throw new NotSupportedException();
        public override void Prepare() { }

        protected override DbParameter CreateDbParameter() => throw new NotSupportedException();

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            if (_throwOnExecute) throw new InvalidOperationException("simulated SQL read failure");
            return new FakeDbDataReader(_row);
        }

        protected override Task<DbDataReader> ExecuteDbDataReaderAsync(
            CommandBehavior behavior, CancellationToken cancellationToken) =>
            Task.FromResult<DbDataReader>(ExecuteDbDataReader(behavior));
    }

    private sealed class FakeDbDataReader : DbDataReader
    {
        private readonly object?[] _row;
        private bool _read;

        public FakeDbDataReader(object?[] row) => _row = row;

        public override int Depth => 0;
        public override int FieldCount => _row.Length;
        public override bool HasRows => true;
        public override bool IsClosed => false;
        public override int RecordsAffected => 0;
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => throw new NotSupportedException();

        public override bool Read()
        {
            if (_read) return false;
            _read = true;
            return true;
        }

        public override Task<bool> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Read());
        public override bool NextResult() => false;
        public override bool IsDBNull(int ordinal) => _row[ordinal] is null;
        public override string GetString(int ordinal) => (string)_row[ordinal]!;
        public override object GetValue(int ordinal) => _row[ordinal]!;
        public override int GetValues(object[] values) => throw new NotSupportedException();
        public override string GetName(int ordinal) => $"col{ordinal}";
        public override int GetOrdinal(string name) => throw new NotSupportedException();
        public override Type GetFieldType(int ordinal) => typeof(string);
        public override string GetDataTypeName(int ordinal) => "nvarchar";
        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
        public override byte GetByte(int ordinal) => throw new NotSupportedException();
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) =>
            throw new NotSupportedException();
        public override char GetChar(int ordinal) => throw new NotSupportedException();
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) =>
            throw new NotSupportedException();
        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
        public override double GetDouble(int ordinal) => throw new NotSupportedException();
        public override float GetFloat(int ordinal) => throw new NotSupportedException();
        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
        public override short GetInt16(int ordinal) => throw new NotSupportedException();
        public override int GetInt32(int ordinal) => throw new NotSupportedException();
        public override long GetInt64(int ordinal) => throw new NotSupportedException();
        public override IEnumerator GetEnumerator() => throw new NotSupportedException();
    }
}
