using System.Buffers.Binary;
using System.Security.Cryptography;
using Faranou.Licensing.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Tpm2Lib;

namespace Infrastructure.Licensing;

public sealed class TpmNvExtendOptions
{
    public uint NvIndexOffset { get; set; }
    public string? NvIndexAuthValueBase64 { get; set; }
    public string LinuxDevicePath { get; set; } = "/dev/tpmrm0";
}

/// <summary>
/// Point-in-time snapshot of the TPM 2.0 dictionary-attack (DA) protection state. Every value
/// comes from unauthenticated TPM2_GetCapability reads (TPM 2.0 Part 2, PT_VAR properties), so
/// observing the state never costs an authorization attempt.
/// </summary>
public readonly record struct TpmDaState(
    bool InLockout,
    uint LockoutCounter,
    uint MaxAuthFail,
    uint LockoutIntervalSeconds)
{
    /// <summary>
    /// True when one more authorized attempt could deepen (or re-enter) the dictionary-attack
    /// lockout: a failed authorization increments <c>lockoutCounter</c>, and once it reaches
    /// <c>maxAuthFail</c> the TPM sets <c>inLockout</c> and refuses every DA-protected command.
    /// </summary>
    /// <remarks>
    /// Per the TPM 2.0 reference implementation, <c>inLockout</c> is exactly
    /// <c>lockoutCounter &gt;= maxAuthFail</c>, and while locked out a failed authorization returns
    /// <c>TPM_RC_LOCKOUT</c> without incrementing the counter. The policy therefore needs exactly
    /// three non-redundant terms:
    /// <list type="bullet">
    /// <item><c>InLockout</c> — the counter is already at the threshold; sending would only fail.</item>
    /// <item><c>MaxAuthFail == 0</c> — invalid/unknown DA configuration (a compliant TPM always reports
    /// a nonzero threshold and a zero threshold means permanent lockout), so the state cannot be trusted:
    /// refuse fail-closed.</item>
    /// <item><c>LockoutCounter &gt; 0</c> — one authorization already failed recently; another failure
    /// moves the counter toward <c>maxAuthFail</c>. The counter decays by itself (one count per
    /// <c>lockoutInterval</c> seconds), so the refusal is temporary. The previously considered
    /// fourth term <c>maxAuthFail &gt; 0 &amp;&amp; lockoutCounter &gt;= maxAuthFail</c> is intentionally NOT a
    /// separate term: it is fully subsumed by <c>InLockout</c> (per the reference-implementation equality)
    /// and by <c>LockoutCounter &gt; 0</c>.</item>
    /// </list>
    /// Near-threshold counters are refused like any nonzero counter because the guard exists to stop the
    /// store/applier retry storm from climbing the counter; refusing at any nonzero count caps the damage
    /// at exactly ONE burned authorization per decay window.
    /// </remarks>
    public bool AuthorizationAttemptIsRisky =>
        InLockout
        || MaxAuthFail == 0
        || LockoutCounter > 0;
}

/// <summary>
/// Raised instead of an authorized TPM command when the dictionary-attack state is risky. It is
/// delivered as the typed inner exception of
/// <see cref="OfflineRevocationRollbackAnchorUnavailableException"/>, so the store, applier and
/// CI logs can name the refusal without any secret ever being involved.
/// </summary>
public sealed class TpmDictionaryAttackGuardRefusalException : Exception
{
    public TpmDictionaryAttackGuardRefusalException(string operation, TpmDaState? state)
        : base(BuildMessage(operation, state))
    {
        Operation = operation;
        State = state;
    }

    public string Operation { get; }

    /// <summary>Null when the DA state itself could not be read (fail-closed refusal).</summary>
    public TpmDaState? State { get; }

    private static string BuildMessage(string operation, TpmDaState? state) => state.HasValue
        ? "The TPM dictionary-attack guard refused the authorized " + operation + " before sending it: inLockout=" +
          state.Value.InLockout + ", lockoutCounter=" + state.Value.LockoutCounter + ", maxAuthFail=" +
          state.Value.MaxAuthFail + "."
        : "The TPM dictionary-attack state could not be read, so the authorized " + operation + " was refused fail-closed.";
}

/// <summary>
/// Non-secret TPM failure diagnostics: response codes and DA counters only. These helpers never
/// touch key material, authorization values or payload data.
/// </summary>
public static class TpmFailureDiagnostics
{
    /// <summary>
    /// TPMA_PERMANENT.inLockout — bit 9 (0x00000200) of TPM_PT_PERMANENT. Per the TPM 2.0 Part 2
    /// TPMA_PERMANENT definition (as generated in TSS.MSR: ownerAuthSet=0x1, endorsementAuthSet=0x2,
    /// lockoutAuthSet=0x4, disableClear=0x100, inLockout=0x200, tpmGeneratedEPS=0x400), bits 7:3 are
    /// reserved/unassigned.
    /// </summary>
    public const uint InLockoutBit = 0x00000200;

    /// <summary>
    /// Walks the exception chain and returns the raw TPM response code of the first
    /// <see cref="TpmException"/>, or null when no TPM response produced the failure.
    /// </summary>
    public static uint? TryGetTpmResponseCode(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is TpmException tpmException)
            {
                return (uint)tpmException.RawResponse;
            }
        }

        return null;
    }

    public static string FormatResponseCode(uint responseCode) => $"0x{responseCode:X4}";
}

/// <summary>
/// TPM 2.0 NV Extend adapter using Microsoft TSS.MSR.
/// Windows uses TBS; Linux uses a strict local device adapter that never falls back to a simulator.
/// The NV index must be provisioned out-of-band by the approved TPM ceremony.
/// <para>
/// Dictionary-attack safety (two layers): every command that carries the index authorization is preceded by an
/// unauthenticated DA-state read, and the command is refused BEFORE it is sent while the state is
/// risky; additionally, after an authorization failure the anchor pauses further TPM commands for
/// <see cref="AuthorizationFailureCooldown"/>. One failed authorization can therefore never escalate
/// into the lockout through the automatic recovery retries of the store and applier. The complete
/// check-and-authorized-command sequence is serialized process-wide and its gate acquisition is
/// cancellable: a cancelled caller abandons the wait and never enters TPM execution.
/// </para>
/// </summary>
public sealed class Tpm2NvExtendRollbackAnchor : IOfflineRevocationRollbackAnchor
{
    private const uint NvTypeExtend = 0x00000040;
    private const uint NvAuthWrite = 0x00000004;
    private const uint NvAuthRead = 0x00040000;
    private const uint NvPlatformCreate = 0x40000000;
    private const uint NvWritten = 0x20000000;

    // Exact allow-list of TPMA_NV bits (TPM 2.0 Part 2): TPM_NT=EXTEND, AUTHWRITE, AUTHREAD, PLATFORMCREATE.
    // Only the status bit WRITTEN (set by the TPM after the first extend) may differ. Every other bit is rejected,
    // including CLEAR_STCLEAR (0x08000000) and ORDERLY (0x04000000) which can reset an extend index to zero
    // after a TPM reset (rollback), WRITELOCKED/READLOCKED/READ_STCLEAR, NO_DA, POLICY_*, PPWRITE/PPREAD etc.
    // and reserved bits.
    private const uint NvExpectedAttributes = NvTypeExtend | NvAuthWrite | NvAuthRead | NvPlatformCreate;
    // TPM_RC_AUTH_FAIL / TPM_RC_BAD_AUTH / TPM_RC_LOCKOUT (TPM 2.0 Part 2, Table 16/17). The format-one error
    // number is the low six bits plus bit 7; bits 8..11 only say which handle/parameter/session was at fault.
    private const uint FormatOneBit = 0x80;
    private const uint FormatOneCodeMask = 0xBF;
    private const uint RcAuthFail = 0x8E;
    private const uint RcBadAuth = 0xA2;
    private const uint RcLockout = 0x921;

    /// <summary>
    /// After an authorization failure the anchor sends no further TPM command for this long. Every repeated
    /// authorized command with a wrong value raises the TPM dictionary-attack counter, and the counter locks the
    /// index out after MAX_AUTH_FAIL failures (3 on the CI TPM), which then fails every later start. Fail-closed
    /// behavior is unchanged: during the pause the anchor reports itself unavailable.
    /// </summary>
    internal static readonly TimeSpan AuthorizationFailureCooldown = TimeSpan.FromMinutes(5);

    private readonly TpmNvExtendOptions _options;
    private readonly Func<Tpm2Device>? _deviceFactory;
    private readonly ILogger<Tpm2NvExtendRollbackAnchor> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly string _installationId;

    // The dictionary-attack state is global to the physical TPM, and the pause below only protects the
    // installation when every adapter instance in this process observes the same serialization: scoped DI
    // creates one instance per request, so a per-instance gate would let two requests both observe a clear
    // counter and then race their authorizations. The gate is therefore process-wide and its acquisition is
    // asynchronous and cancellable — a cancelled caller abandons the wait and NEVER enters TPM execution
    // (open PR #1015 review finding; regression-tested against the swtpm simulator).
    private static readonly SemaphoreSlim ProcessTpmCommandGate = new(1, 1);

    // Monotonic start of the pause (TimeProvider.GetTimestamp), so a wall-clock correction cannot shorten or
    // lengthen it. Guarded by ProcessTpmCommandGate.
    private bool _authorizationPaused;
    private long _authorizationPausedAtTimestamp;

    public Tpm2NvExtendRollbackAnchor(
        IOptions<TpmNvExtendOptions> options,
        ILogger<Tpm2NvExtendRollbackAnchor>? logger = null,
        IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings>? provisioningSettings = null)
        : this(options, null, logger, null, provisioningSettings)
    {
    }

    /// <summary>
    /// Test seam only: lets tests supply a TPM transport (e.g. a swtpm socket). Production wiring uses the
    /// public constructor via the DI factory in Program.cs, which keeps the Windows TBS / strict Linux
    /// device-node path, the real host logger, the non-confidential installation id and no fallback.
    /// </summary>
    internal Tpm2NvExtendRollbackAnchor(
        IOptions<TpmNvExtendOptions> options,
        Func<Tpm2Device>? deviceFactory,
        ILogger<Tpm2NvExtendRollbackAnchor>? logger = null,
        TimeProvider? timeProvider = null,
        IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings>? provisioningSettings = null)
    {
        _deviceFactory = deviceFactory;
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        if (_options.NvIndexOffset < 0x1000 || _options.NvIndexOffset > 0x00FFFFFF)
        {
            throw new InvalidOperationException("The TPM NV index offset is not configured.");
        }

        if (string.IsNullOrWhiteSpace(_options.NvIndexAuthValueBase64))
        {
            throw new InvalidOperationException("The TPM NV index authorization is not configured.");
        }

        byte[] configuredAuth;
        try
        {
            configuredAuth = System.Convert.FromBase64String(_options.NvIndexAuthValueBase64);
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException("The TPM NV index authorization encoding is invalid.", exception);
        }

        try
        {
            if (configuredAuth.Length is < 1 or > 32)
            {
                throw new InvalidOperationException("The TPM NV index authorization length is invalid.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(configuredAuth);
        }

        _logger = logger ?? NullLogger<Tpm2NvExtendRollbackAnchor>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        var installationId = provisioningSettings?.Value.InstallationId;
        _installationId = string.IsNullOrWhiteSpace(installationId) ? "<unset>" : installationId!;

        if (deviceFactory is null && !OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("TPM 2.0 NV Extend is supported only on Windows and Linux.");
        }

        if (deviceFactory is null &&
            OperatingSystem.IsLinux() &&
            _options.LinuxDevicePath is not ("/dev/tpmrm0" or "/dev/tpm0"))
        {
            throw new InvalidOperationException("Only the local Linux TPM device nodes are supported.");
        }
    }

    public Task<string> ReadDigestAsync(CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await ExecuteTpmAsync(ReadDigest, "nv_read_digest", cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    public Task<string> ExtendAsync(
        string expectedCurrentDigest,
        ReadOnlyMemory<byte> extensionData,
        string expectedResultDigest,
        CancellationToken cancellationToken = default)
    {
        if (!IsDigest(expectedCurrentDigest) ||
            !IsDigest(expectedResultDigest) ||
            extensionData.IsEmpty ||
            extensionData.Length > 1024)
        {
            throw new OfflineRevocationRollbackAnchorUnavailableException();
        }

        var data = extensionData.ToArray();
        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await ExecuteTpmAsync(tpm =>
            {
                var index = CreateAuthorizedIndexHandle();
                try
                {
                    var current = ReadDigest(tpm, index);
                    if (!string.Equals(current, expectedCurrentDigest, StringComparison.Ordinal))
                    {
                        throw new OfflineRevocationRollbackAnchorUnavailableException();
                    }

                    // The extend carries the index authorization: a failed attempt deepens the
                    // dictionary-attack lockout, so the guard refuses to send it while the DA
                    // state is risky (one failure must never escalate through retries).
                    EnsureDictionaryAttackSafe(tpm, "nv_extend");
                    tpm.NvExtend(index, index, data);
                    var actual = ReadDigest(tpm, index);
                    if (!string.Equals(actual, expectedResultDigest, StringComparison.Ordinal))
                    {
                        throw new OfflineRevocationRollbackAnchorUnavailableException();
                    }

                    return actual;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(index.Auth);
                }
            }, "nv_extend", cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    private string ReadDigest(Tpm2 tpm)
    {
        var index = CreateAuthorizedIndexHandle();
        try
        {
            return ReadDigest(tpm, index);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(index.Auth);
        }
    }

    private string ReadDigest(Tpm2 tpm, TpmHandle index)
    {
        var publicArea = tpm.NvReadPublic(index, out _);
        var attributes = (uint)publicArea.attributes;
        if (publicArea.nameAlg != TpmAlgId.Sha256 ||
            publicArea.dataSize != 32 ||
            (attributes & ~NvWritten) != NvExpectedAttributes)
        {
            throw new OfflineRevocationRollbackAnchorUnavailableException();
        }

        // TPM 2.0: reading an Extend-type NV index that was never extended returns TPM_RC_NV_UNINITIALIZED.
        // A correctly provisioned but not-yet-written index is the fresh-install state (initial digest).
        // This path is unauthenticated, so it stays reachable even under a risky DA state.
        if ((attributes & NvWritten) == 0)
        {
            return Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest;
        }

        // The read carries the index authorization: refuse it while the DA state is risky.
        EnsureDictionaryAttackSafe(tpm, "nv_read");
        var value = tpm.NvRead(index, index, 32, 0);
        if (value.Length != 32)
        {
            throw new OfflineRevocationRollbackAnchorUnavailableException();
        }

        return System.Convert.ToHexString(value).ToLowerInvariant();
    }

    private TpmHandle CreateAuthorizedIndexHandle()
    {
        byte[] auth;
        try
        {
            auth = System.Convert.FromBase64String(_options.NvIndexAuthValueBase64!);
        }
        catch (FormatException exception)
        {
            throw new OfflineRevocationRollbackAnchorUnavailableException(exception);
        }

        if (auth.Length is < 1 or > 32)
        {
            CryptographicOperations.ZeroMemory(auth);
            throw new OfflineRevocationRollbackAnchorUnavailableException();
        }

        var handle = TpmHandle.NV(_options.NvIndexOffset);
        var authValue = new AuthValue(auth);
        handle.SetAuth(authValue);
        CryptographicOperations.ZeroMemory(authValue.AuthVal);
        CryptographicOperations.ZeroMemory(auth);
        return handle;
    }

    // DA properties are read through TSS.MSR's own Pt enum helpers (Pt.Permanent = PT_VAR + 0 =
    // 0x200, Pt.LockoutCounter = 0x20E, Pt.MaxAuthFail = 0x20F, Pt.LockoutInterval = 0x210 per the
    // TPM 2.0 Part 2 PT_GROUP = 0x100 numbering; the counter decays by one per LockoutInterval seconds, while
    // LockoutRecovery only paces lockoutAuth), so the request never depends on hand-rolled ids.
    private static TpmDaState ReadDaState(Tpm2 tpm) =>
        new(
            (Tpm2.GetProperty(tpm, Pt.Permanent) & TpmFailureDiagnostics.InLockoutBit) != 0,
            Tpm2.GetProperty(tpm, Pt.LockoutCounter),
            Tpm2.GetProperty(tpm, Pt.MaxAuthFail),
            Tpm2.GetProperty(tpm, Pt.LockoutInterval));

    private void EnsureDictionaryAttackSafe(Tpm2 tpm, string operation)
    {
        TpmDaState? state;
        try
        {
            state = ReadDaState(tpm);
        }
        catch (Exception exception)
        {
            // The capability read is unauthenticated and fundamental: failing to read it means the
            // transport is broken, so the authorized attempt is refused fail-closed instead of being
            // sent against an unmeasured dictionary-attack state.
            _logger.LogWarning(
                "TPM dictionary-attack state could not be read; the authorized NV operation is refused fail-closed. Operation={Operation} ExceptionType={ExceptionType} Device={Device} InstallationId={InstallationId}.",
                operation,
                exception.GetType().Name,
                DescribeDevice(),
                _installationId);
            throw new TpmDictionaryAttackGuardRefusalException(operation, null);
        }

        if (!state.Value.AuthorizationAttemptIsRisky)
        {
            return;
        }

        // Never send an authorization while it could deepen the lockout: one failed authorization
        // used to be followed by automatic recovery retries (applier re-read, every gate evaluation)
        // until the counter reached maxAuthFail and the whole installation failed closed. Refusing
        // here keeps ONE failing operation from escalating; the TPM decays the counter by itself
        // (lockoutInterval seconds per count), after which the next read may attempt again.
        _logger.LogWarning(
            "TPM dictionary-attack guard refused the authorized NV operation before sending it. Operation={Operation} InLockout={InLockout} LockoutCounter={LockoutCounter} MaxAuthFail={MaxAuthFail} LockoutIntervalSeconds={LockoutIntervalSeconds} Device={Device} InstallationId={InstallationId}.",
            operation,
            state.Value.InLockout,
            state.Value.LockoutCounter,
            state.Value.MaxAuthFail,
            state.Value.LockoutIntervalSeconds,
            DescribeDevice(),
            _installationId);
        throw new TpmDictionaryAttackGuardRefusalException(operation, state);
    }

    private void LogTpmRejection(string operation, TpmException exception, Tpm2? tpm)
    {
        var responseCode = (uint)exception.RawResponse;
        var daDescription = "<unavailable>";
        if (tpm is not null)
        {
            try
            {
                var state = ReadDaState(tpm);
                daDescription = $"inLockout={state.InLockout} lockoutCounter={state.LockoutCounter} maxAuthFail={state.MaxAuthFail} lockoutIntervalSeconds={state.LockoutIntervalSeconds}";
            }
            catch
            {
                // Best-effort only; the response code below is the primary diagnostic.
            }
        }

        _logger.LogWarning(
            "TPM command failed. Operation={Operation} ResponseCode=0x{ResponseCode:X8} ResponseCodeName={ResponseCodeName} Device={Device} InstallationId={InstallationId} RetryPolicy=no-retry DaState={DaState}.",
            operation,
            responseCode,
            Enum.GetName(typeof(TpmRc), (TpmRc)BaseResponseCode(responseCode)) ?? "Unknown",
            DescribeDevice(),
            _installationId,
            daDescription);
    }

    private string DescribeDevice() => _deviceFactory is not null
        ? "test-transport"
        : OperatingSystem.IsWindows()
            ? "windows-tbs"
            : $"linux:{_options.LinuxDevicePath}";

    private async Task<TResult> ExecuteTpmAsync<TResult>(Func<Tpm2, TResult> operation, string operationName, CancellationToken cancellationToken)
    {
        // One TPM conversation at a time, process-wide: callers that arrive while a failing command is in flight
        // wait and then see the pause below instead of repeating the same failing authorization. The acquisition
        // is asynchronous and honours cancellation, so a cancelled waiter abandons the gate instead of running
        // after it opens; the explicit check below guarantees a caller whose token fires while it was being
        // scheduled still never reaches the device.
        await ProcessTpmCommandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_authorizationPaused &&
                _timeProvider.GetElapsedTime(_authorizationPausedAtTimestamp) < AuthorizationFailureCooldown)
            {
                var blocked = new OfflineRevocationRollbackAnchorUnavailableException();
                blocked.Data[OfflineRevocationRollbackAnchorUnavailableException.FailureDetailDataKey] =
                    "paused_after_tpm_authorization_failure";
                throw blocked;
            }

            _authorizationPaused = false;

            Tpm2Device? device = null;
            Tpm2? tpm = null;
            try
            {
                device = _deviceFactory is not null
                    ? _deviceFactory()
                    : OperatingSystem.IsWindows()
                        ? new TbsDevice()
                        : new StrictLinuxTpmDevice(_options.LinuxDevicePath);
                device.Connect();
                tpm = new Tpm2(device);
                return operation(tpm);
            }
            catch (OfflineRevocationRollbackAnchorUnavailableException)
            {
                throw;
            }
            catch (TpmDictionaryAttackGuardRefusalException exception)
            {
                // Already logged with the full DA state where it was raised; keep the typed inner so
                // store/applier logs can name the refusal. The refusal sent no authorization, so it
                // must NOT start the authorization-failure pause. No exception text is ever logged.
                var refused = new OfflineRevocationRollbackAnchorUnavailableException(exception);
                refused.Data[OfflineRevocationRollbackAnchorUnavailableException.FailureDetailDataKey] =
                    "refused_by_dictionary_attack_guard";
                throw refused;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (TpmException exception)
            {
                if (IsAuthorizationFailure(exception))
                {
                    // The pause starts when the failure is observed, not when the call began.
                    _authorizationPaused = true;
                    _authorizationPausedAtTimestamp = _timeProvider.GetTimestamp();
                }

                // TPM response codes and DA counters are safe diagnostic metadata; never log exception text,
                // authorization values, command buffers, NV contents, or key material.
                LogTpmRejection(operationName, exception, tpm);

                var failure = new OfflineRevocationRollbackAnchorUnavailableException(exception);
                failure.Data[OfflineRevocationRollbackAnchorUnavailableException.FailureDetailDataKey] =
                    DescribeFailure(exception);
                throw failure;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(
                    "TPM transport or adapter operation failed. Operation={Operation} ExceptionType={ExceptionType} Device={Device} InstallationId={InstallationId}.",
                    operationName,
                    exception.GetType().Name,
                    DescribeDevice(),
                    _installationId);

                var failure = new OfflineRevocationRollbackAnchorUnavailableException(exception);
                failure.Data[OfflineRevocationRollbackAnchorUnavailableException.FailureDetailDataKey] =
                    DescribeFailure(exception);
                throw failure;
            }
            finally
            {
                try
                {
                    tpm?.Dispose();
                }
                finally
                {
                    device?.Dispose();
                }
            }
        }
        finally
        {
            ProcessTpmCommandGate.Release();
        }
    }

    private static uint BaseResponseCode(uint raw) => (raw & FormatOneBit) != 0 ? raw & FormatOneCodeMask : raw;

    private static bool IsAuthorizationFailure(Exception exception)
    {
        if (exception is not TpmException tpm)
        {
            return false;
        }

        var code = BaseResponseCode((uint)tpm.RawResponse);
        return code is RcAuthFail or RcBadAuth or RcLockout;
    }

    /// <summary>
    /// Secret-free description of a failed TPM call: the raw response code, its TPM_RC name and the command
    /// type for a TPM error, otherwise the exception type and HRESULT. Never includes authorization or digests.
    /// </summary>
    internal static string DescribeFailure(Exception exception)
    {
        if (exception is TpmException tpm)
        {
            var raw = (uint)tpm.RawResponse;
            var name = Enum.GetName(typeof(TpmRc), (TpmRc)BaseResponseCode(raw)) ?? "Unknown";
            var command = tpm.CmdParms?.GetType().Name ?? "<unknown>";
            return $"tpm_rc=0x{raw:X8} code={name} command={command}";
        }

        return $"exception={exception.GetType().Name} hresult=0x{(uint)exception.HResult:X8}";
    }

    private static bool IsDigest(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 64)
            return false;

        try
        {
            return System.Convert.FromHexString(value).Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Direct Linux TPM character-device transport. Deliberately does not use TSS.MSR's
    /// LinuxTpmDevice because that implementation may fall back to a localhost simulator.
    /// </summary>
    private sealed class StrictLinuxTpmDevice(string path) : Tpm2Device
    {
        private FileStream? _stream;

        public override void Connect()
        {
            if (path is not ("/dev/tpmrm0" or "/dev/tpm0"))
                throw new PlatformNotSupportedException("Only local Linux TPM device nodes are supported.");

            _stream ??= new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            _HasRM = path == "/dev/tpmrm0";
        }

        public override void DispatchCommand(CommandModifier modifier, byte[] command, out byte[] response)
        {
            var stream = _stream ?? throw new IOException("The Linux TPM device is not connected.");
            stream.Write(command, 0, command.Length);
            stream.Flush();

            var buffer = new byte[8192];
            var bytesRead = stream.Read(buffer, 0, buffer.Length);
            if (bytesRead < 10)
                throw new IOException("The Linux TPM returned an incomplete response.");

            var responseSize = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(2, sizeof(uint)));
            if (responseSize < 10 || responseSize != bytesRead)
                throw new IOException("The Linux TPM response size is invalid.");

            response = buffer.AsSpan(0, bytesRead).ToArray();
        }

        public override void Close()
        {
            _stream?.Dispose();
            _stream = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Close();
        }

        public override bool UsesTbs() => false;
        public override bool HasRM() => _HasRM;
    }
}
