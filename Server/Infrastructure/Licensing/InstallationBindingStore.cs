using System.Text.Json;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// What this server learned from its first genuine activation file, plus the public half of its local
/// acknowledgement key. It holds no secret. It never overrides explicit configuration.
/// </summary>
public sealed record InstallationBinding(
    int FormatVersion,
    string InstallationId,
    string CustomerReference,
    Guid CustomerBoundaryId,
    string? AcknowledgementKeyId = null,
    string? AcknowledgementPublicKey = null,
    string? AcknowledgementProviderName = null)
{
    public const int CurrentFormatVersion = 1;
}

/// <summary>
/// <c>installation-binding.json</c> in the ACL-protected data directory (<c>Licensing:DataDirectory</c>,
/// default ProgramData\Faranou\Customer), with a copy in <c>installation-binding.json.bak</c>.
/// Only a file that does not exist counts as absent. A file that exists but cannot be read or parsed (and has no
/// usable copy) is retried, never cached, and then fails closed with <see cref="InstallationBindingUnavailableException"/>.
/// To drop an adopted identity on purpose, delete both files.
/// <para>
/// Recovery without the files: <c>InstallationId</c> alone can be recovered from the single current installed
/// license (<see cref="InstallationIdentityRecoveryService"/>). <c>CustomerReference</c> and
/// <c>CustomerBoundaryId</c> are not stored there; restore them from a backup of the data directory or set
/// <c>Provisioning:CustomerReference</c> / <c>Provisioning:CustomerBoundaryId</c>.
/// </para>
/// </summary>
public sealed class InstallationBindingStore
{
    public const string FileName = "installation-binding.json";
    public const string DirectoryKey = "Licensing:DataDirectory";
    public const string BackupSuffix = ".bak";
    private const int ReadAttempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly ILogger<InstallationBindingStore>? _logger;
    private readonly Lock _gate = new();
    private InstallationBinding? _current;
    private bool _loaded;

    public InstallationBindingStore(IConfiguration configuration, ILogger<InstallationBindingStore>? logger = null)
    {
        var directory = configuration[DirectoryKey];
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Faranou", "Customer");
        }

        _path = Path.Combine(Path.GetFullPath(directory), FileName);
        _logger = logger;
    }

    public InstallationBinding? Current
    {
        get
        {
            lock (_gate)
            {
                if (!_loaded)
                {
                    _current = Read();
                    _loaded = true;
                }

                return _current;
            }
        }
    }

    /// <summary>
    /// <see cref="Current"/> for callers that already have a configured identity: an unreadable file is not an
    /// answer (and is not cached), it must not disable them.
    /// </summary>
    public InstallationBinding? TryGetCurrent()
    {
        try
        {
            return Current;
        }
        catch (InstallationBindingUnavailableException)
        {
            return null;
        }
    }

    /// <summary>Forgets the cached value, so the next read sees what another process wrote.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            _loaded = false;
            _current = null;
        }
    }

    /// <summary>
    /// Flushed to disk and atomically replaced, so a crash never leaves half a file; then copied. The primary file
    /// is the save: as soon as it is replaced the cached binding follows it, so a later failure of the backup copy
    /// can never leave the process remembering a different identity than the disk. A backup holding older content
    /// is removed before the primary is replaced (only while the primary is itself usable), so neither a crash nor a
    /// failed rewrite leaves it to restore an old identity. A failed backup rewrite is then only a warning; it is an
    /// error only when an older usable backup could not be removed. <paramref name="committed"/> runs as soon as the
    /// primary is replaced, so the live options follow the disk even when the save then reports that error.
    /// </summary>
    public void Save(InstallationBinding binding, Action<InstallationBinding>? committed = null)
    {
        ArgumentNullException.ThrowIfNull(binding);
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var content = JsonSerializer.SerializeToUtf8Bytes(binding, JsonOptions);
            if (ReadFile(_path, out _) == FileState.Usable && IsStaleBackup(binding))
                TryDeleteBackup();
            Write(_path, content);
            _current = binding;
            _loaded = true;
            committed?.Invoke(binding);
            try
            {
                Write(_path + BackupSuffix, content);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger?.LogWarning(
                    "The installation binding was saved, but its backup copy could not be written. ExceptionType={ExceptionType}.",
                    exception.GetType().FullName);
                if (IsStaleBackup(binding))
                    TryDeleteBackup();
                if (IsStaleBackup(binding))
                    throw new IOException("An outdated installation binding backup could not be removed.", exception);
            }
        }
    }

    private bool IsStaleBackup(InstallationBinding binding) =>
        ReadFile(_path + BackupSuffix, out var copy) == FileState.Usable && copy != binding;

    private void TryDeleteBackup()
    {
        try
        {
            File.Delete(_path + BackupSuffix);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger?.LogError("The outdated binding backup could not be removed. ExceptionType={ExceptionType}.",
                exception.GetType().FullName);
        }
    }

    private static void Write(string path, byte[] content)
    {
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }

    private InstallationBinding? Read()
    {
        for (var attempt = 1; ; attempt++)
        {
            var primary = ReadFile(_path, out var binding);
            if (primary == FileState.Usable)
                return binding;

            var backup = ReadFile(_path + BackupSuffix, out var copy);
            if (backup == FileState.Usable)
            {
                _logger?.LogError("The installation binding file is missing or damaged; its backup copy is used.");
                return copy;
            }

            if (primary == FileState.Absent && backup == FileState.Absent)
                return null;

            if (attempt == ReadAttempts)
            {
                _logger?.LogCritical(
                    "The installation binding file exists but cannot be read. Restore it from a backup of the data directory.");
                throw new InstallationBindingUnavailableException();
            }

            Thread.Sleep(RetryDelay);
        }
    }

    private enum FileState { Absent, Usable, Unreadable }

    private FileState ReadFile(string path, out InstallationBinding? binding)
    {
        binding = null;
        try
        {
            // Not File.Exists: it answers "false" for a file that may not be accessed.
            var bytes = File.ReadAllBytes(path);
            var parsed = JsonSerializer.Deserialize<InstallationBinding>(bytes, JsonOptions);
            if (parsed is { FormatVersion: InstallationBinding.CurrentFormatVersion } &&
                !string.IsNullOrWhiteSpace(parsed.InstallationId))
            {
                binding = parsed;
                return FileState.Usable;
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return FileState.Absent;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogError("The installation binding file could not be read. ExceptionType={ExceptionType}.",
                exception.GetType().FullName);
        }

        return FileState.Unreadable;
    }
}

public sealed class InstallationBindingUnavailableException()
    : InvalidOperationException("The installation binding file exists but cannot be read.");

/// <summary>Fills the identity and acknowledgement-signer settings that configuration leaves empty.</summary>
public sealed class InstallationBindingOptionsSetup(InstallationBindingStore store, IConfiguration configuration)
    : IPostConfigureOptions<CustomerProvisioningSettings>,
      IPostConfigureOptions<WindowsCngCustomerAcknowledgementSigningOptions>
{
    public void PostConfigure(string? name, CustomerProvisioningSettings options)
    {
        // A configured identity never depends on the file, readable or not; the file may only complete it.
        var configured = !string.IsNullOrWhiteSpace(options.InstallationId);
        if (configured && !string.IsNullOrWhiteSpace(options.CustomerReference) && options.CustomerBoundaryId != Guid.Empty)
            return;

        if ((configured ? store.TryGetCurrent() : store.Current) is { } binding)
            Apply(options, binding);
    }

    public void PostConfigure(string? name, WindowsCngCustomerAcknowledgementSigningOptions options)
    {
        if (configuration[WindowsCngCustomerAcknowledgementSigningOptions.SectionName + ":Enabled"] is not null)
            return;

        var configured = !string.IsNullOrWhiteSpace(
            configuration[CustomerProvisioningSettings.SectionName + ":InstallationId"]);
        if ((configured ? store.TryGetCurrent() : store.Current) is { } binding)
            Apply(options, binding, configuration);
    }

    public static void Apply(CustomerProvisioningSettings options, InstallationBinding binding)
    {
        if (string.IsNullOrWhiteSpace(options.InstallationId) || options.InstallationIdFromBinding)
        {
            options.InstallationId = binding.InstallationId;
            options.InstallationIdFromBinding = true;
        }
        else if (!string.Equals(options.InstallationId, binding.InstallationId, StringComparison.Ordinal))
        {
            // Another installation's file says nothing about this one.
            return;
        }

        if (string.IsNullOrWhiteSpace(options.CustomerReference) || options.CustomerReferenceFromBinding)
        {
            options.CustomerReference = binding.CustomerReference;
            options.CustomerReferenceFromBinding = true;
        }

        if (options.CustomerBoundaryId == Guid.Empty || options.CustomerBoundaryIdFromBinding)
        {
            options.CustomerBoundaryId = binding.CustomerBoundaryId;
            options.CustomerBoundaryIdFromBinding = true;
        }
    }

    public static void Apply(
        WindowsCngCustomerAcknowledgementSigningOptions options,
        InstallationBinding binding,
        IConfiguration configuration)
    {
        if (binding.AcknowledgementPublicKey is null)
            return;

        if (configuration[WindowsCngCustomerAcknowledgementSigningOptions.SectionName + ":Enabled"] is null)
            options.Enabled = true;
        if (binding.AcknowledgementProviderName is { Length: > 0 } provider &&
            configuration[WindowsCngCustomerAcknowledgementSigningOptions.SectionName + ":ProviderName"] is null)
            options.ProviderName = provider;
    }
}
