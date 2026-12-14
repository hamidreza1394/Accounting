using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Infrastructure.VendorCommands;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Failure handling of the stored-delivery lookup that answers a retry of an expired command
/// (D-134 items 3 and 4). The context uses the SQL Server provider, but a connection interceptor
/// fails every open before any network traffic, so the failure of that read is deterministic and
/// no server or schema is needed. A real engine lock timeout is covered by the SQL Server tests.
/// </summary>
public sealed class VendorOperationalCommandLookupFailureTests
{
    private const string VendorKeyId = "vendor-command-key-1";
    private const string InstallationId = "installation-command-lookup";
    private const string CustomerReference = "customer-command-lookup";
    private const string SensitiveMessage = "sensitive-engine-message";

    [Theory]
    [InlineData(1205)]
    [InlineData(1222)]
    public async Task ARetryableFailureOfTheExpiredReplayLookupIsReportedAsBusy(int sqlErrorNumber)
    {
        var logger = new CapturingLogger<VendorOperationalCommandConsumer>();

        var result = await ConsumeExpiredCommandAsync(
            CreateSqlException(sqlErrorNumber), logger, CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.Replayed);
        Assert.Equal(VendorCommandCodes.ConsumerBusy, result.ErrorCode);
        // The captured text includes any exception object handed to the logger, so this also proves
        // that neither the engine message nor the exception itself is logged.
        var entry = Assert.Single(logger.Messages);
        Assert.DoesNotContain(SensitiveMessage, entry, StringComparison.Ordinal);
        Assert.DoesNotContain(" EX:", entry, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANonRetryableFailureOfTheExpiredReplayLookupStillPropagates()
    {
        var failure = CreateSqlException(208);

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => ConsumeExpiredCommandAsync(
            failure, new CapturingLogger<VendorOperationalCommandConsumer>(), CancellationToken.None));

        Assert.Same(failure, thrown.GetBaseException());
    }

    [Fact]
    public async Task CancellationDuringTheExpiredReplayLookupIsNotTurnedIntoAResult()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConsumeExpiredCommandAsync(
            CreateSqlException(1222), new CapturingLogger<VendorOperationalCommandConsumer>(), cancellation.Token));
    }

    private static async Task<CustomerVendorCommandResult> ConsumeExpiredCommandAsync(
        SqlException failure,
        CapturingLogger<VendorOperationalCommandConsumer> logger,
        CancellationToken cancellationToken)
    {
        using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + VendorKeyId] =
                    Convert.ToBase64String(vendorKey.ExportSubjectPublicKeyInfo()),
            })
            .Build();
        var settings = new CustomerProvisioningSettings
        {
            CustomerReference = CustomerReference,
            InstallationId = InstallationId,
            CustomerBoundaryId = Guid.NewGuid(),
        };
        await using var database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseSqlServer("Server=unused.invalid;Database=unused;Integrated Security=true")
            .AddInterceptors(new FailingConnectionInterceptor(failure))
            .Options);
        var consumer = new VendorOperationalCommandConsumer(
            database,
            new CustomerVendorCommandVerifier(
                new ConfigurationCustomerVendorCommandTrustStore(configuration),
                Options.Create(settings),
                TimeProvider.System),
            Options.Create(new VendorOperationalCommandConsumerOptions { Enabled = true }),
            TimeProvider.System,
            logger);

        var now = DateTimeOffset.UtcNow;
        var payloadJson = VendorOperationalCommandValidator.Serialize(new VendorOperationalCommandPayload(
            VendorOperationalCommandValidator.CurrentSchemaVersion,
            Guid.NewGuid().ToString("D"),
            1,
            CustomerReference,
            InstallationId,
            "lock",
            "payment_overdue",
            "lookup failure test",
            null,
            now.AddHours(-2),
            now.AddHours(-1),
            Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")));
        var envelope = new VendorOperationalCommandEnvelope(
            VendorOperationalCommandValidator.CurrentFormatVersion,
            VendorKeyId,
            LicenseAlgorithms.EcdsaP256Sha256,
            payloadJson,
            Convert.ToBase64String(vendorKey.SignData(
                Encoding.UTF8.GetBytes(payloadJson),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));

        return await consumer.ConsumeAsync(envelope, cancellationToken);
    }

    /// <summary>
    /// SqlClient exposes no public way to build an engine error, so the internal constructors are
    /// used. A package upgrade that changes them fails here loudly instead of skipping the test.
    /// </summary>
    private static SqlException CreateSqlException(int number)
    {
        const BindingFlags Internal = BindingFlags.NonPublic | BindingFlags.Instance;
        var errorConstructor = typeof(SqlError).GetConstructors(Internal)
            .OrderByDescending(constructor => constructor.GetParameters().Length)
            .First();
        var arguments = errorConstructor.GetParameters()
            .Select(parameter => parameter.Name == "infoNumber" ? number :
                parameter.ParameterType == typeof(string) ? SensitiveMessage :
                parameter.ParameterType == typeof(byte) ? (object?)(byte)0 :
                parameter.ParameterType == typeof(int) ? 0 :
                parameter.ParameterType == typeof(uint) ? 0u : null)
            .ToArray();
        var error = errorConstructor.Invoke(arguments);
        var errors = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true)!;
        typeof(SqlErrorCollection).GetMethod("Add", Internal)!.Invoke(errors, new[] { error });
        var create = typeof(SqlException).GetMethod(
            "CreateException",
            BindingFlags.NonPublic | BindingFlags.Static,
            new[] { typeof(SqlErrorCollection), typeof(string) })!;
        return (SqlException)create.Invoke(null, new object[] { errors, "16.0.0" })!;
    }

    private sealed class FailingConnectionInterceptor(SqlException failure) : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection,
            ConnectionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw failure;
        }
    }
}
