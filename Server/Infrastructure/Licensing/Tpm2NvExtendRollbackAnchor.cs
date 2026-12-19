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
/// TPM 2.0 NV Extend adapter using Microsoft TSS.MSR.
/// Windows uses TBS; Linux uses a strict local device adapter that never falls back to a simulator.
/// The NV index must be provisioned out-of-band by the approved TPM ceremony.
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
    // after a TPM reset (rollback), WRITELOCKED/READLOCKED/READ_STCLEAR, NO_DA, POLICY_*, PPWRITE/OWNERWRITE etc.
    // and reserved bits.
    private const uint NvExpectedAttributes = NvTypeExtend | NvAuthWrite | NvAuthRead | NvPlatformCreate;
    private readonly TpmNvExtendOptions _options;
    private readonly Func<Tpm2Device>? _deviceFactory;
    private readonly ILogger<Tpm2NvExtendRollbackAnchor> _logger;

    public Tpm2NvExtendRollbackAnchor(
        IOptions<TpmNvExtendOptions> options,
        ILogger<Tpm2NvExtendRollbackAnchor>? logger = null)
        : this(options, null, logger)
    {
    }

    /// <summary>
    /// Test seam only: lets tests supply a TPM transport (e.g. a swtpm socket). Production wiring uses the
    /// public constructor, which keeps the Windows TBS / strict Linux device-node path and no fallback.
    /// </summary>
    internal Tpm2NvExtendRollbackAnchor(
        IOptions<TpmNvExtendOptions> options,
        Func<Tpm2Device>? deviceFactory,
        ILogger<Tpm2NvExtendRollbackAnchor>? logger = null)
    {
        _deviceFactory = deviceFactory;
        _logger = logger ?? NullLogger<Tpm2NvExtendRollbackAnchor>.Instance;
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
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ExecuteTpm(ReadDigest, "read");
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
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ExecuteTpm(tpm =>
            {
                var index = CreateAuthorizedIndexHandle();
                try
                {
                    var current = ReadDigest(tpm, index);
                    if (!string.Equals(current, expectedCurrentDigest, StringComparison.Ordinal))
                    {
                        throw new OfflineRevocationRollbackAnchorUnavailableException();
                    }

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
            }, "extend");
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
        if ((attributes & NvWritten) == 0)
        {
            return Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest;
        }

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

    private TResult ExecuteTpm<TResult>(Func<Tpm2, TResult> operation, string operationName)
    {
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
        catch (TpmException exception)
        {
            // TPM response codes are safe diagnostic metadata; never log exception text,
            // authorization values, command buffers, NV contents, or key material.
            _logger.LogWarning(
                "TPM command failed. Operation={Operation} ResponseCode=0x{ResponseCode:X8}.",
                operationName,
                (uint)exception.RawResponse);
            throw new OfflineRevocationRollbackAnchorUnavailableException(exception);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "TPM transport or adapter operation failed. Operation={Operation} ExceptionType={ExceptionType}.",
                operationName,
                exception.GetType().Name);
            throw new OfflineRevocationRollbackAnchorUnavailableException(exception);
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
