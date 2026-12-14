using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace Infrastructure.Licensing;

/// <summary>
/// Windows-only local activation transport. The pipe DACL admits only the local Administrators
/// group and the service identity; the native PIPE_REJECT_REMOTE_CLIENTS flag rejects SMB clients.
/// The impersonated client token is independently checked before activation is invoked.
/// </summary>
public sealed class LocalCustomerActivationBroker(
    IServiceScopeFactory scopeFactory,
    IOptions<CustomerProvisioningSettings> provisioningSettings,
    ILogger<LocalCustomerActivationBroker> logger) : BackgroundService
{
    public const string PipeName = "Faranou.Customer.Activation.v1";
    public const int MaximumRequestBytes = 1_048_576;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { MaxDepth = 8 };
    private readonly ActivationChallengeRegistry challenges = new();

    private sealed record BrokerRequest(string? Operation, Guid RequestId, string? BundleJson,
        string? ChallengeToken, bool ConfirmSoftwareProviderRisk);
    private sealed record BrokerResponse(bool Success, string? ErrorCode, bool AlreadyActivated,
        string? LicenseStatus, IReadOnlyList<ActivatedCompany>? Companies,
        Guid? RequestId = null, string? ChallengeToken = null, DateTimeOffset? ExpiresAtUtc = null);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            logger.LogInformation("Local activation Named Pipe broker is Windows-only and is not started on this host.");
            return;
        }
        using (var processIdentity = WindowsIdentity.GetCurrent())
        {
            if (processIdentity.User?.Value.StartsWith("S-1-5-80-", StringComparison.Ordinal) != true)
            {
                logger.LogWarning("Local activation Named Pipe broker is disabled because the host is not running as its NT SERVICE virtual account.");
                return;
            }
        }

        // A transient failure (the previous instance's pipe handle not yet released after a crash or
        // fast restart, a policy refresh, an ACL problem) must not turn into a hot loop that floods
        // the event log, and it must not silently stop the broker either: the activation surface has
        // to come back on its own. Failures therefore back off up to a bound and then continue.
        var consecutiveFailures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = CreateRestrictedPipe();
                await pipe.WaitForConnectionAsync(stoppingToken);
                using var connectionTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                connectionTimeout.CancelAfter(TimeSpan.FromMinutes(2));
                await ProcessConnectionAsync(pipe, connectionTimeout.Token);
                // Success resets the back-off only here, after a connection is fully processed:
                // resetting at pipe creation would keep a repeated early-close loop (a client that
                // connects and disconnects before sending a frame) pinned at the first retry level.
                consecutiveFailures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                logger.LogWarning("Activation pipe connection timed out or was canceled by its local client.");
            }
            catch (Exception exception) when (exception is IOException or Win32Exception or UnauthorizedAccessException or InvalidOperationException)
            {
                consecutiveFailures++;
                // Stable, non-secret diagnostic: the exception type and whether the loop can recover.
                logger.LogWarning(
                    "Local activation pipe is unavailable. ExceptionType={ExceptionType} ConsecutiveFailures={Failures} RetryDelayMilliseconds={RetryDelayMilliseconds}.",
                    exception.GetType().Name,
                    consecutiveFailures,
                    GetRetryDelay(consecutiveFailures).TotalMilliseconds);
                try
                {
                    await Task.Delay(GetRetryDelay(consecutiveFailures), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Bounded exponential back-off (0.5s → 30s) so a permanently broken activation channel keeps
    /// reporting without saturating the log, and a transient one recovers quickly.
    /// </summary>
    private static TimeSpan GetRetryDelay(int consecutiveFailures)
    {
        var exponent = Math.Clamp(consecutiveFailures - 1, 0, 6);
        var milliseconds = Math.Min(500 * Math.Pow(2, exponent), 30_000);
        return TimeSpan.FromMilliseconds(milliseconds);
    }

    private static NamedPipeServerStream CreateRestrictedPipe()
    {
        var identity = WindowsIdentity.GetCurrent();
        var serviceSid = identity.User?.Value;
        if (string.IsNullOrWhiteSpace(serviceSid) || !serviceSid.StartsWith("S-1-5-80-", StringComparison.Ordinal))
            throw new InvalidOperationException("Activation broker must run under its NT SERVICE virtual account.");

        var sddl = $"D:P(A;;GA;;;BA)(A;;GA;;;{serviceSid})";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out var descriptor, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the activation pipe security descriptor.");

        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor,
                InheritHandle = false
            };
            // Per the CreateNamedPipeW documentation, the remote-client modes
            // (PIPE_REJECT_REMOTE_CLIENTS = 0x00000008) are one of the dwPipeMode flags — the third
            // argument — while dwOpenMode carries only the access modes and FILE_FLAG_*. Moving the
            // flag into dwOpenMode makes the call fail and the broker never listens, so the exact
            // placement is asserted by the Windows contract test.
            var handle = CreateNamedPipe(
                $"\\\\.\\pipe\\{PipeName}",
                PipeAccessDuplex | FileFlagOverlapped,
                PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients,
                1,
                MaximumRequestBytes + sizeof(int),
                MaximumRequestBytes + sizeof(int),
                0,
                ref attributes);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error, "Could not create the restricted local activation pipe.");
            }
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            _ = LocalFree(descriptor);
        }
    }

    private async Task ProcessConnectionAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        // Read the first client bytes before impersonation so Windows has the connected client's
        // write context associated with this pipe operation. Do not read the untrusted body yet.
        var frameLength = new byte[sizeof(int)];
        await pipe.ReadExactlyAsync(frameLength, cancellationToken);
        var length = BinaryPrimitives.ReadInt32LittleEndian(frameLength);
        if (length is < 1 or > MaximumRequestBytes)
        {
            await WriteResponseAsync(pipe, new BrokerResponse(false, "activation_payload_too_large", false, null, null), cancellationToken);
            return;
        }

        string? callerSid = null;
        var isAdministrator = false;
        pipe.RunAsClient(() =>
        {
            using var caller = WindowsIdentity.GetCurrent();
            callerSid = caller.User?.Value;
            isAdministrator = callerSid is not null && new WindowsPrincipal(caller).IsInRole(WindowsBuiltInRole.Administrator);
        });
        if (!isAdministrator)
        {
            logger.LogWarning("Activation pipe rejected a caller outside the local Administrators group. CallerSid={CallerSid}.", callerSid);
            await WriteResponseAsync(pipe, new BrokerResponse(false, "activation_pipe_forbidden", false, null, null), cancellationToken);
            return;
        }

        var body = new byte[length];
        await pipe.ReadExactlyAsync(body, cancellationToken);
        BrokerRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<BrokerRequest>(body, JsonOptions);
        }
        catch (JsonException)
        {
            request = null;
        }
        if (request is null || request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.BundleJson) ||
            !CustomerActivationBundle.TryParse(request.BundleJson, out _))
        {
            await WriteResponseAsync(pipe, new BrokerResponse(false, "activation_bundle_invalid", false, null, null), cancellationToken);
            return;
        }

        if (string.Equals(request.Operation, "challenge", StringComparison.Ordinal))
        {
            var challenge = IssueChallenge(request, callerSid!);
            await WriteResponseAsync(pipe, challenge, cancellationToken);
            return;
        }

        if (!string.Equals(request.Operation, "activate", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(request.ChallengeToken) ||
            !ConsumeChallenge(request, callerSid!))
        {
            await WriteResponseAsync(pipe, new BrokerResponse(false, "activation_challenge_invalid", false, null, null), cancellationToken);
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var activation = scope.ServiceProvider.GetRequiredService<CustomerActivationService>();
            var result = await activation.ActivateAsync(
                request.BundleJson,
                request.ConfirmSoftwareProviderRisk,
                "named-pipe-local",
                cancellationToken);
            // Trust-store diagnostics are server-internal: never expose or persist the detailed
            // signer-key failure through the local client protocol or structured logs.
            var brokerErrorCode = string.Equals(result.ErrorCode,
                "provisioning_acknowledgement_signer_key_untrusted", StringComparison.Ordinal)
                ? "activation_unavailable"
                : result.ErrorCode;
            var response = new BrokerResponse(result.Success, brokerErrorCode, result.AlreadyActivated,
                result.LicenseStatus, result.Companies);
            await WriteResponseAsync(pipe, response, cancellationToken);
            logger.LogInformation("Local activation broker completed. CallerSid={CallerSid} RequestId={RequestId} Success={Success}.",
                callerSid, request.RequestId, result.Success);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError("Local activation broker operation failed. CallerSid={CallerSid} RequestId={RequestId} ExceptionType={ExceptionType}.",
                callerSid, request.RequestId, exception.GetType().Name);
            await WriteResponseAsync(pipe, new BrokerResponse(false, "activation_unavailable", false, null, null), cancellationToken);
        }
    }

    private BrokerResponse IssueChallenge(BrokerRequest request, string callerSid)
    {
        var installationId = provisioningSettings.Value.InstallationId;
        if (string.IsNullOrWhiteSpace(installationId) || installationId.Length > 128)
            return new BrokerResponse(false, "installation_not_configured", false, null, null);
        return challenges.TryIssue(request.RequestId, installationId, request.BundleJson!, callerSid,
                DateTimeOffset.UtcNow, out var issued) && issued is not null
            ? new BrokerResponse(true, null, false, null, null, request.RequestId, issued.Token, issued.ExpiresAtUtc)
            : new BrokerResponse(false, "activation_challenge_busy", false, null, null);
    }

    private bool ConsumeChallenge(BrokerRequest request, string callerSid) =>
        challenges.TryConsume(request.RequestId, provisioningSettings.Value.InstallationId,
            request.BundleJson!, callerSid, request.ChallengeToken, DateTimeOffset.UtcNow);

    private static async Task WriteResponseAsync(Stream stream, BrokerResponse response, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(response, JsonOptions);
        var prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, bytes.Length);
        await stream.WriteAsync(prefix, cancellationToken);
        await stream.WriteAsync(bytes, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private const uint PipeAccessDuplex = 0x00000003;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint PipeTypeByte = 0;
    private const uint PipeReadModeByte = 0;
    private const uint PipeWait = 0;
    private const uint PipeRejectRemoteClients = 0x00000008;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
    }

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
        string stringSecurityDescriptor, uint stringSdRevision, out IntPtr securityDescriptor, out uint securityDescriptorSize);

    [DllImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipe(
        string name, uint openMode, uint pipeMode, uint maxInstances, uint outBufferSize, uint inBufferSize,
        uint defaultTimeout, ref SecurityAttributes securityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
