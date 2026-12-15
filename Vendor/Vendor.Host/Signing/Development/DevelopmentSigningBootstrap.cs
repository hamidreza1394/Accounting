using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Net.Pkcs11Interop.Common;
using Net.Pkcs11Interop.HighLevelAPI;

namespace Faranou.Vendor.Host.Signing.Development;

public sealed class DevelopmentSigningResult
{
    public bool Succeeded { get; init; }
    public DevelopmentSigningFailure? Failure { get; init; }
    public Pkcs11SigningOptions? Options { get; init; }
    public IReadOnlyList<DevelopmentSigningPublicKey> PublicKeys { get; init; } = [];
    public bool TokenCreated { get; init; }
    public IReadOnlyList<string> CreatedKeyIds { get; init; } = [];

    public static DevelopmentSigningResult Fail(string code, string messageFa) =>
        new() { Failure = new DevelopmentSigningFailure(code, messageFa) };
}

/// <summary>
/// Automatic Development signing infrastructure: finds or installs SoftHSM2, creates a persistent token and the
/// three purpose-separated P-256 keys, publishes only the public keys, and is safe to run repeatedly and from
/// several processes at once. Private keys are generated inside the token as non-extractable objects and are
/// never read, exported or logged; PINs live only in the secret store and process memory.
/// </summary>
public sealed partial class DevelopmentSigningBootstrap
{
    public const string LicensePurpose = "license";
    public const string ProvisioningPurpose = "provisioning";
    public const string OfflineRevocationPurpose = "offline-revocation";

    public static readonly IReadOnlyList<string> Purposes =
        [LicensePurpose, ProvisioningPurpose, OfflineRevocationPurpose];

    private const int StateSchemaVersion = 1;
    private static readonly byte[] P256EcParameters = [0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07];
    private static readonly SemaphoreSlim ProcessGate = new(1, 1);

    [GeneratedRegex("^(license|provisioning|offline-revocation)-dev-v([1-9][0-9]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex DevelopmentKeyIdPattern();

    private readonly DevelopmentSigningOptions _options;
    private readonly DevelopmentSigningPaths _paths;
    private readonly IDevelopmentSigningSecretStore _secrets;
    private readonly ISoftHsmInstaller _installer;
    private readonly DevelopmentSigningStatus _status;
    private readonly ILogger _logger;
    private readonly TimeSpan _lockTimeout;

    public DevelopmentSigningBootstrap(
        DevelopmentSigningOptions options,
        DevelopmentSigningPaths paths,
        IDevelopmentSigningSecretStore secrets,
        ISoftHsmInstaller installer,
        DevelopmentSigningStatus status,
        ILogger logger,
        TimeSpan? lockTimeout = null)
    {
        _options = options;
        _paths = paths;
        _secrets = secrets;
        _installer = installer;
        _status = status;
        _logger = logger;
        _lockTimeout = lockTimeout ?? TimeSpan.FromSeconds(90);
    }

    public static string KeyId(string purpose, int version) => $"{purpose}-dev-v{version}";

    /// <summary>Idempotent: creates whatever is missing and changes nothing that already exists.</summary>
    public Task<DevelopmentSigningResult> EnsureAsync(bool allowInstall, CancellationToken cancellationToken) =>
        RunAsync(allowInstall, rotate: null, cancellationToken);

    /// <summary>Adds a new versioned key for each purpose and activates it; earlier keys stay for verification.</summary>
    public Task<DevelopmentSigningResult> RotateAsync(IReadOnlyCollection<string> purposes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(purposes);
        var unknown = purposes.FirstOrDefault(purpose => !Purposes.Contains(purpose));
        return unknown is not null
            ? Task.FromResult(DevelopmentSigningResult.Fail("unknown_purpose", "هدف کلید نامعتبر است."))
            : RunAsync(allowInstall: false, rotate: purposes.ToHashSet(StringComparer.Ordinal), cancellationToken);
    }

    /// <summary>
    /// Trust-store configuration entries for the three independent public trust sets, merged as COMPLETE records
    /// keyed by KeyId with whatever is already configured: configured entries (including their Revoked flag) are
    /// preserved untouched and a generated key is appended only when its KeyId is not configured yet. A configured
    /// entry with the same KeyId but different public material (compared as decoded SPKI bytes, not as text) is a
    /// conflict and fails closed; so does an ACTIVE key whose effective trust record is revoked.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> BuildTrustConfiguration(
        IEnumerable<DevelopmentSigningPublicKey> keys,
        IConfiguration? existing = null)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        var generated = keys.OrderBy(item => item.KeyId, StringComparer.Ordinal).ToList();

        foreach (var key in generated.Where(item => item.Purpose == LicensePurpose))
        {
            var path = $"Licensing:TrustedSigningKeys:{key.KeyId}";
            var configured = existing?[path + ":PublicKeySubjectPublicKeyInfoBase64"];
            if (!string.IsNullOrWhiteSpace(configured))
            {
                RequireSamePublicKey(key, configured);
            }

            // Revocation applies to the KeyId, with or without a configured public key.
            RequireNotRevokedWhenActive(key, existing?[path + ":Revoked"]);

            values[path + ":PublicKeySubjectPublicKeyInfoBase64"] = key.PublicKeySubjectPublicKeyInfoBase64;
        }

        MergeIndexedTrust(values, existing, "ProvisioningSigningTrust:Keys", generated.Where(item => item.Purpose == ProvisioningPurpose));
        MergeIndexedTrust(values, existing, "OfflineRevocationSigningTrust:Keys", generated.Where(item => item.Purpose == OfflineRevocationPurpose));
        return values;
    }

    /// <summary>
    /// True when the configured trust record of this key is revoked (or its flag cannot be parsed: fail closed).
    /// Used to keep revoked keys out of the set that recovery may re-enable.
    /// </summary>
    public static bool IsRevokedInConfiguration(IConfiguration? existing, DevelopmentSigningPublicKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (existing is null)
        {
            return false;
        }

        if (key.Purpose == LicensePurpose)
        {
            return IsRevokedFlag(existing[$"Licensing:TrustedSigningKeys:{key.KeyId}:Revoked"]);
        }

        var section = key.Purpose == ProvisioningPurpose ? "ProvisioningSigningTrust:Keys" : "OfflineRevocationSigningTrust:Keys";
        return existing.GetSection(section).GetChildren()
            .Where(entry => string.Equals(entry["KeyId"], key.KeyId, StringComparison.Ordinal))
            .Any(entry => IsRevokedFlag(entry["Revoked"]));
    }

    private static bool IsRevokedFlag(string? value) =>
        !string.IsNullOrWhiteSpace(value) && (!bool.TryParse(value, out var revoked) || revoked);

    private static void RequireNotRevokedWhenActive(DevelopmentSigningPublicKey key, string? revokedValue)
    {
        if (key.Active && IsRevokedFlag(revokedValue))
        {
            throw new DevelopmentSigningTrustRevokedException(key.KeyId);
        }
    }

    /// <summary>Compares decoded SubjectPublicKeyInfo bytes; malformed Base64 is rejected as a conflict.</summary>
    private static void RequireSamePublicKey(DevelopmentSigningPublicKey key, string configuredBase64)
    {
        byte[] configuredBytes;
        byte[] generatedBytes;
        try
        {
            configuredBytes = Convert.FromBase64String(configuredBase64);
            generatedBytes = Convert.FromBase64String(key.PublicKeySubjectPublicKeyInfoBase64);
        }
        catch (FormatException)
        {
            throw new DevelopmentSigningTrustConflictException(key.KeyId);
        }

        if (!CryptographicOperations.FixedTimeEquals(configuredBytes, generatedBytes))
        {
            throw new DevelopmentSigningTrustConflictException(key.KeyId);
        }
    }

    private static void MergeIndexedTrust(
        Dictionary<string, string?> values,
        IConfiguration? existing,
        string section,
        IEnumerable<DevelopmentSigningPublicKey> generatedKeys)
    {
        var byKeyId = new Dictionary<string, IConfigurationSection>(StringComparer.Ordinal);
        var duplicated = new HashSet<string>(StringComparer.Ordinal);
        var nextIndex = 0;
        if (existing is not null)
        {
            foreach (var entry in existing.GetSection(section).GetChildren())
            {
                if (int.TryParse(entry.Key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index))
                {
                    nextIndex = Math.Max(nextIndex, index + 1);
                }

                var keyId = entry["KeyId"];
                if (!string.IsNullOrWhiteSpace(keyId) && !byKeyId.TryAdd(keyId, entry))
                {
                    duplicated.Add(keyId); // the real trust stores reject duplicate KeyIds
                }
            }
        }

        foreach (var key in generatedKeys)
        {
            if (duplicated.Contains(key.KeyId))
            {
                throw new DevelopmentSigningTrustConflictException(key.KeyId);
            }

            if (byKeyId.TryGetValue(key.KeyId, out var configuredEntry))
            {
                RequireSamePublicKey(key, configuredEntry["PublicKeySubjectPublicKeyInfoBase64"] ?? string.Empty);
                RequireNotRevokedWhenActive(key, configuredEntry["Revoked"]);
                continue; // The configured record (including Revoked) stays exactly as configured.
            }

            values[$"{section}:{nextIndex}:KeyId"] = key.KeyId;
            values[$"{section}:{nextIndex}:PublicKeySubjectPublicKeyInfoBase64"] = key.PublicKeySubjectPublicKeyInfoBase64;
            nextIndex++;
        }
    }

    private async Task<DevelopmentSigningResult> RunAsync(
        bool allowInstall,
        ISet<string>? rotate,
        CancellationToken cancellationToken)
    {
        DevelopmentSigningResult result;
        try
        {
            _options.Validate();
            DevelopmentSigningDirectories.CreateOwnerOnly(_paths.StateDirectory);
            DevelopmentSigningDirectories.CreateOwnerOnly(_paths.TokenDirectory);
            _status.Begin("Starting");
            result = await RunLockedAsync(allowInstall, rotate, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (DevelopmentSigningDirectoryException exception)
        {
            _logger.LogError("Development signing state directory is not private. FailureType={FailureType}.", exception.GetType().Name);
            result = DevelopmentSigningResult.Fail("state_directory_not_private", exception.MessageFa);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            _logger.LogError(
                "Development signing bootstrap failed unexpectedly. FailureType={FailureType}.",
                exception.GetType().Name);
            result = DevelopmentSigningResult.Fail(
                "bootstrap_unexpected_error",
                "راه‌اندازی خودکار امضای Development با خطای پیش‌بینی‌نشده متوقف شد؛ جزئیات فنی در لاگ برنامه ثبت شده است.");
        }

        if (!result.Succeeded && result.Failure is not null)
        {
            _status.RecordFailure(result.Failure);
        }

        return result;
    }

    private async Task<DevelopmentSigningResult> RunLockedAsync(
        bool allowInstall,
        ISet<string>? rotate,
        CancellationToken cancellationToken)
    {
        await ProcessGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var fileLock = await AcquireFileLockAsync(cancellationToken).ConfigureAwait(false);
            if (fileLock is null)
            {
                return DevelopmentSigningResult.Fail(
                    "lock_timeout",
                    "راه‌اندازی امضا هم‌اکنون توسط پردازهٔ دیگری انجام می‌شود؛ چند لحظه بعد دوباره تلاش کنید.");
            }

            return await EnsureCoreAsync(allowInstall, rotate, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ProcessGate.Release();
        }
    }

    private async Task<FileStream?> AcquireFileLockAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.Add(_lockTimeout);
        while (true)
        {
            try
            {
                return new FileStream(_paths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    return null;
                }

                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<DevelopmentSigningResult> EnsureCoreAsync(
        bool allowInstall,
        ISet<string>? rotate,
        CancellationToken cancellationToken)
    {
        // 1) Tool: find SoftHSM2 or (Windows, with the operator's UAC approval) install it.
        var location = SoftHsmLocator.Find(_options);
        if (location is null)
        {
            if (!string.IsNullOrWhiteSpace(_options.ModulePath))
            {
                return DevelopmentSigningResult.Fail(
                    "module_not_found",
                    "مسیر ماژول PKCS#11 تنظیم‌شده در DevelopmentSigning:ModulePath وجود ندارد.");
            }

            if (!allowInstall)
            {
                return DevelopmentSigningResult.Fail(
                    "module_not_found",
                    "SoftHSM2 نصب نیست؛ Vendor را دوباره اجرا کنید تا راه‌اندازی امضا یک‌بار دیگر تلاش شود.");
            }

            if (!_options.AutoInstall)
            {
                return DevelopmentSigningResult.Fail(
                    "module_not_found",
                    "SoftHSM2 نصب نیست و نصب خودکار غیرفعال است (پیش‌فرض امن). برای فعال‌سازی امضای Development یا SoftHSM2 را طبق Vendor/README.md دستی نصب کنید یا همزمان DevelopmentSigning:AutoInstall=true تنظیم کنید (نیازمند تأیید پنجرهٔ Windows Installer/UAC). ورود به پنل و ثبت مشتری به این مورد وابسته نیست.");
            }

            _status.Begin("Installing");
            var install = await _installer.InstallAsync(cancellationToken).ConfigureAwait(false);
            if (!install.Succeeded)
            {
                // Surface the same tracking id the installer logged: the operator can correlate the
                // message with the log line. (The customer wizard does the same with its tracking id.)
                var message = install.MessageFa ?? "نصب SoftHSM2 ناموفق بود.";
                if (!string.IsNullOrWhiteSpace(install.TrackingId))
                {
                    message += " (شناسه پیگیری: " + install.TrackingId + ")";
                }
                return DevelopmentSigningResult.Fail(
                    install.ErrorCode ?? "install_failed",
                    message);
            }

            location = SoftHsmLocator.Find(_options);
            if (location is null)
            {
                return DevelopmentSigningResult.Fail(
                    "module_not_found",
                    "نصب SoftHSM2 تمام شد اما ماژول PKCS#11 پیدا نشد؛ Vendor را دوباره اجرا کنید.");
            }
        }

        _status.RecordToolInstalled(true);

        // 2) Token storage: our own configuration points the module at a persistent per-user directory.
        WriteConfigurationIfChanged();
        NativeEnvironment.Set("SOFTHSM2_CONF", _paths.ConfigFile);

        // 3) Token: create once; never re-initialise (that would destroy the keys).
        var factories = new Pkcs11InteropFactories();
        var pins = _secrets.Read();
        var tokenPresent = HasToken(factories, location.ModulePath);
        var tokenCreated = false;
        if (!tokenPresent)
        {
            // Persisted state means a token was initialised earlier. Re-initialising would mint replacement keys
            // under key identifiers that were already published; that is a deliberate reset, never automatic.
            if (File.Exists(_paths.StateFile))
            {
                return DevelopmentSigningResult.Fail(
                    "token_lost",
                    "Token امنیتی قبلاً ساخته شده بود اما اکنون در دسترس نیست (پوشهٔ tokens حذف یا جابه‌جا شده). برای جلوگیری از ساخت کلید جایگزین با همان شناسه، ساخت خودکار متوقف شد؛ پوشهٔ tokens را از پشتیبان برگردانید یا برای بازنشانی عمدی کل پوشهٔ وضعیت Development و ورودی Credential را حذف کنید.");
            }

            // A token directory that exists although the module cannot see it means SOFTHSM2_CONF did not reach
            // the native module; initialising again would create a duplicate token and orphan the keys.
            if (Directory.Exists(_paths.TokenDirectory) && Directory.EnumerateDirectories(_paths.TokenDirectory).Any())
            {
                return DevelopmentSigningResult.Fail(
                    "env_not_applied",
                    "Token در پوشهٔ داده وجود دارد اما ماژول PKCS#11 آن را نمی‌بیند (SOFTHSM2_CONF اعمال نشد)؛ Token دوباره ساخته نشد. Vendor را دوباره اجرا کنید.");
            }

            // Never overwrite stored PINs: they are only generated when none exist yet.
            if (pins is null)
            {
                pins = DevelopmentSigningSecretStores.GeneratePins();
                _secrets.Write(pins);
            }

            // The token is created through the PKCS#11 API itself (C_InitToken / C_InitPIN): no helper process, so
            // the PINs never appear on a command line (process listings, Sysmon / Event 4688 command-line audit).
            var initFailure = InitializeToken(factories, location.ModulePath, pins);
            if (initFailure is not null)
            {
                return initFailure;
            }

            tokenCreated = true;
            if (!HasToken(factories, location.ModulePath))
            {
                return DevelopmentSigningResult.Fail(
                    "env_not_applied",
                    "Token ساخته شد اما ماژول PKCS#11 آن را در این پردازه نمی‌بیند (SOFTHSM2_CONF اعمال نشد)؛ Vendor را دوباره اجرا کنید.");
            }
        }
        else if (pins is null)
        {
            return DevelopmentSigningResult.Fail(
                "pin_unavailable",
                "Token وجود دارد اما PIN آن در محل امن ذخیره نیست. ابتدا PIN را بازیابی کنید: Credential Manager ویندوز یا فایل pins.json را از پشتیبان برگردانید. حذف پوشهٔ tokens به‌تنهایی راه‌حل نیست، چون state.json می‌ماند و ساخت خودکار کلید جایگزین عمداً متوقف می‌شود. فقط اگر از دست رفتن کلیدهای فعلی و اعتبار لایسنس‌های امضاشدهٔ آن‌ها پذیرفتنی است، بازنشانی کامل را طبق Vendor/README.md انجام دهید.");
        }
        else
        {
            // C_InitToken succeeded earlier but the process stopped before C_InitPIN: finish ONLY that step with the
            // stored PINs. An already initialised user PIN is never touched.
            var completion = CompleteUserPinIfMissing(factories, location.ModulePath, pins);
            if (completion is not null)
            {
                return completion;
            }
        }

        return await EnsureKeysAsync(factories, location, pins!, rotate, tokenCreated).ConfigureAwait(false);
    }

    private DevelopmentSigningResult? InitializeToken(Pkcs11InteropFactories factories, string modulePath, DevelopmentSigningPins pins)
    {
        try
        {
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(factories, modulePath, AppType.MultiThreaded);
            var free = library.GetSlotList(SlotsType.WithOrWithoutTokenPresent)
                .FirstOrDefault(slot => !slot.GetTokenInfo().TokenFlags.TokenInitialized);
            if (free is null)
            {
                return DevelopmentSigningResult.Fail(
                    "token_init_failed",
                    "هیچ Slot آزادی برای ساخت Token در SoftHSM2 وجود ندارد.");
            }

            free.InitToken(pins.SoPin, _options.TokenLabel);

            // SoftHSM re-assigns the freshly initialised token to a new slot id; look it up again by label.
            var slot = FindTokenSlot(library);
            if (slot is null)
            {
                return DevelopmentSigningResult.Fail(
                    "env_not_applied",
                    "Token ساخته شد اما ماژول PKCS#11 آن را نمی‌بیند (SOFTHSM2_CONF اعمال نشد)؛ Vendor را دوباره اجرا کنید.");
            }

            using var session = slot.OpenSession(SessionType.ReadWrite);
            session.Login(CKU.CKU_SO, pins.SoPin);
            try
            {
                session.InitPin(pins.UserPin);
            }
            finally
            {
                session.Logout();
            }

            return null;
        }
        catch (Pkcs11Exception exception)
        {
            _logger.LogWarning("Development signing token initialisation failed. FailureCode={FailureCode}.", exception.RV.ToString());
            return DevelopmentSigningResult.Fail(
                "token_init_failed",
                "ساخت Token امنیتی SoftHSM2 ناموفق بود؛ دسترسی نوشتن به پوشهٔ داده‌های کاربر را بررسی کنید.");
        }
    }

    private DevelopmentSigningResult? CompleteUserPinIfMissing(Pkcs11InteropFactories factories, string modulePath, DevelopmentSigningPins pins)
    {
        try
        {
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(factories, modulePath, AppType.MultiThreaded);
            var slot = FindTokenSlot(library);
            if (slot is null)
            {
                return DevelopmentSigningResult.Fail("token_missing", "Token امنیتی Development در دسترس نیست.");
            }

            if (slot.GetTokenInfo().TokenFlags.UserPinInitialized)
            {
                return null;
            }

            if (string.Equals(_rejectedSoPin, pins.SoPin, StringComparison.Ordinal))
            {
                return SoPinRejected();
            }

            using var session = slot.OpenSession(SessionType.ReadWrite);
            try
            {
                session.Login(CKU.CKU_SO, pins.SoPin);
            }
            catch (Pkcs11Exception exception) when (exception.RV is CKR.CKR_PIN_INCORRECT or CKR.CKR_PIN_LOCKED or CKR.CKR_PIN_EXPIRED)
            {
                // Never present a rejected SO PIN again in this process (repeated wrong PINs lock the token).
                _rejectedSoPin = pins.SoPin;
                _logger.LogWarning("The stored SO PIN was rejected by the token. FailureCode={FailureCode}.", exception.RV.ToString());
                return SoPinRejected();
            }

            try
            {
                session.InitPin(pins.UserPin);
            }
            finally
            {
                CloseQuietly(session, logout: true);
            }

            _logger.LogInformation("Development signing token user PIN initialisation was completed after an interrupted first run.");
            return null;
        }
        catch (Pkcs11Exception exception)
        {
            _logger.LogWarning("Completing the Development signing token user PIN failed. FailureCode={FailureCode}.", exception.RV.ToString());
            return DevelopmentSigningResult.Fail(
                "token_init_failed",
                "راه‌اندازی ناقص Token امنیتی (PIN کاربر) کامل نشد؛ PIN ذخیره‌شده یا دسترسی به پوشهٔ داده را بررسی کنید.");
        }
    }

    // Process-local (not persisted): a rejected SO PIN is not retried until Vendor restarts with a corrected PIN.
    private string? _rejectedSoPin;

    private static DevelopmentSigningResult SoPinRejected() =>
        DevelopmentSigningResult.Fail(
            "pin_rejected",
            "PIN مدیر (SO) ذخیره‌شده توسط Token پذیرفته نشد؛ برای جلوگیری از قفل‌شدن Token تلاش خودکار متوقف شد. PIN صحیح را بازیابی کنید و Vendor را دوباره اجرا کنید.");

    private void CloseQuietly(Net.Pkcs11Interop.HighLevelAPI.ISession? session, bool logout)
    {
        if (session is null)
        {
            return;
        }

        // Cleanup runs after the outcome is decided (possibly after state.json was committed): its own failure must
        // never turn a committed success into a reported failure, nor hide the primary error.
        if (logout)
        {
            try
            {
                BeforeSessionCleanup?.Invoke(session);
                session.Logout();
            }
            catch (Pkcs11Exception exception)
            {
                _logger.LogWarning("Development signing session logout failed. FailureCode={FailureCode}.", exception.RV.ToString());
            }
        }

        try
        {
            session.Dispose();
        }
        catch (Pkcs11Exception exception)
        {
            _logger.LogWarning("Development signing session close failed. FailureCode={FailureCode}.", exception.RV.ToString());
        }
    }

    private bool HasToken(Pkcs11InteropFactories factories, string modulePath)
    {
        using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(factories, modulePath, AppType.MultiThreaded);
        return FindTokenSlot(library) is not null;
    }

    private ISlot? FindTokenSlot(IPkcs11Library library) =>
        library.GetSlotList(SlotsType.WithTokenPresent)
            .FirstOrDefault(slot => string.Equals(slot.GetTokenInfo().Label.Trim(), _options.TokenLabel, StringComparison.Ordinal));

    private void WriteConfigurationIfChanged()
    {
        var content =
            $"directories.tokendir = {_paths.TokenDirectory}{Environment.NewLine}" +
            $"objectstore.backend = file{Environment.NewLine}" +
            $"log.level = ERROR{Environment.NewLine}" +
            $"slots.removable = false{Environment.NewLine}";
        if (File.Exists(_paths.ConfigFile) && File.ReadAllText(_paths.ConfigFile) == content)
        {
            return;
        }

        WriteAtomically(_paths.ConfigFile, content);
    }

    private Task<DevelopmentSigningResult> EnsureKeysAsync(
        Pkcs11InteropFactories factories,
        SoftHsmLocation location,
        DevelopmentSigningPins pins,
        ISet<string>? rotate,
        bool tokenCreated)
    {
        using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(factories, location.ModulePath, AppType.MultiThreaded);
        var slot = FindTokenSlot(library);
        if (slot is null)
        {
            return Task.FromResult(DevelopmentSigningResult.Fail("token_missing", "Token امنیتی Development در دسترس نیست."));
        }

        Net.Pkcs11Interop.HighLevelAPI.ISession? session = null;
        var loggedIn = false;
        try
        {
            session = slot.OpenSession(SessionType.ReadWrite);
            try
            {
                session.Login(CKU.CKU_USER, pins.UserPin);
                loggedIn = true;
            }
            catch (Pkcs11Exception exception) when (exception.RV is CKR.CKR_PIN_INCORRECT or CKR.CKR_PIN_LOCKED or CKR.CKR_PIN_EXPIRED)
            {
                // Never retried automatically: repeated wrong PINs would lock the token.
                return Task.FromResult(DevelopmentSigningResult.Fail(
                    "pin_rejected",
                    "PIN ذخیره‌شده توسط Token پذیرفته نشد؛ برای جلوگیری از قفل‌شدن Token تلاش خودکار متوقف شد. ابتدا PIN صحیح یا پشتیبان را بازیابی کنید؛ تغییر PIN ذخیره‌شده نیاز به اجرای مجدد Vendor دارد."));
            }

            // The commit (state.json) is the last PKCS#11-relevant step inside this call; everything after it is cleanup.
            var outcome = EnsureKeysInSession(session, pins, location, rotate, tokenCreated);
            return Task.FromResult(outcome);
        }
        catch (Pkcs11Exception exception)
        {
            _logger.LogWarning("Development signing PKCS#11 operation failed. FailureCode={FailureCode}.", exception.RV.ToString());
            return Task.FromResult(DevelopmentSigningResult.Fail(
                "pkcs11_error",
                $"عملیات PKCS#11 ناموفق بود ({exception.RV})."));
        }
        finally
        {
            CloseQuietly(session, loggedIn);
        }
    }

    private DevelopmentSigningResult EnsureKeysInSession(
        Net.Pkcs11Interop.HighLevelAPI.ISession session,
        DevelopmentSigningPins pins,
        SoftHsmLocation location,
        ISet<string>? rotate,
        bool tokenCreated)
    {
        var state = ReadState();
        if (state is null)
        {
            return DevelopmentSigningResult.Fail(
                "state_corrupt",
                "فایل state.json امضای Development معتبر نیست. آن را حذف نکنید: انتخاب کلید فعال از آن خوانده می‌شود و حذفش می‌تواند به ساخت کلید جدید با شناسهٔ قبلاً منتشرشده بینجامد. state.json را از پشتیبان برگردانید؛ بازنشانی کامل عمدی فقط طبق Vendor/README.md.");
        }

        // A published manifest without state means the selection of the published identities is lost: generating
        // anything now could replace a published KeyId's public key. Fresh directories (no manifest) are unaffected.
        if (!File.Exists(_paths.StateFile) && File.Exists(_paths.PublicKeysFile))
        {
            return DevelopmentSigningResult.Fail(
                "state_missing_manifest_present",
                "public-keys.json منتشر شده است اما state.json وجود ندارد؛ برای جلوگیری از جایگزینی کلید عمومی یک KeyId منتشرشده، ساخت خودکار متوقف شد. state.json را از پشتیبان برگردانید یا فقط در صورت پذیرش از دست رفتن اعتبار لایسنس‌های Development، بازنشانی کامل را طبق Vendor/README.md انجام دهید.");
        }

        var onToken = ListPublicKeys(session);
        var highestOnToken = Purposes.ToDictionary(
            purpose => purpose,
            purpose => onToken.Keys
                .Select(id => DevelopmentKeyIdPattern().Match(id))
                .Where(match => match.Success && match.Groups[1].Value == purpose)
                .Select(match => int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture))
                .DefaultIfEmpty(0)
                .Max(),
            StringComparer.Ordinal);

        var active = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var purpose in Purposes)
        {
            var current = state.Active.TryGetValue(purpose, out var version) && version > 0 ? version : 1;
            if (rotate is not null && rotate.Contains(purpose))
            {
                current = Math.Max(current, highestOnToken[purpose]) + 1;
            }

            active[purpose] = current;
        }

        var created = new List<string>();
        foreach (var purpose in Purposes)
        {
            var keyId = KeyId(purpose, active[purpose]);
            // A pair that was already committed as active is never re-created under the same identifier, even when
            // both objects vanished from an otherwise present token; only first setup and rotation (a NEW version)
            // may generate.
            var generationAllowed = !state.Active.TryGetValue(purpose, out var committed) || active[purpose] > committed;
            var ensured = EnsureKey(session, keyId, onToken.ContainsKey(keyId), generationAllowed, created);
            if (ensured is not null)
            {
                return ensured;
            }
        }

        // Re-read after generation so the published trust matches what the token really holds.
        onToken = ListPublicKeys(session);
        var published = new List<DevelopmentSigningPublicKey>();
        foreach (var (keyId, spki) in onToken.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            var match = DevelopmentKeyIdPattern().Match(keyId);
            var purpose = match.Groups[1].Value;
            var version = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            published.Add(new DevelopmentSigningPublicKey(
                purpose,
                keyId,
                Convert.ToBase64String(spki),
                Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant(),
                active[purpose] == version));
        }

        if (Purposes.Any(purpose => published.All(key => key.KeyId != KeyId(purpose, active[purpose]))))
        {
            return DevelopmentSigningResult.Fail("public_key_missing", "کلید عمومی یکی از کلیدهای فعال روی Token پیدا نشد.");
        }

        var options = new Pkcs11SigningOptions
        {
            ModulePath = location.ModulePath,
            TokenLabel = _options.TokenLabel,
            UserPin = pins.UserPin,
            AssuranceLevel = "Software",
            LicenseKey = new Pkcs11SigningKeyOptions { KeyId = KeyId(LicensePurpose, active[LicensePurpose]) },
            ProvisioningKey = new Pkcs11SigningKeyOptions { KeyId = KeyId(ProvisioningPurpose, active[ProvisioningPurpose]) },
            OfflineRevocationKey = new Pkcs11SigningKeyOptions { KeyId = KeyId(OfflineRevocationPurpose, active[OfflineRevocationPurpose]) }
        };
        options.Validate();

        // Validate every private key BEFORE anything is published or committed.
        foreach (var key in new[] { options.LicenseKey, options.ProvisioningKey, options.OfflineRevocationKey })
        {
            if (Pkcs11SigningModule.FindAndValidatePrivateKey(session, key) is null)
            {
                return DevelopmentSigningResult.Fail(
                    "key_validation_failed",
                    "کلید خصوصی یکی از اهداف امضا شرایط امنیتی لازم (غیرقابل‌استخراج، P-256) را ندارد.");
            }
        }

        // Non-secret evidence trail of what this host created (kept on disk; bounded to the latest 200 entries).
        var history = state.History.ToList();
        var now = DateTimeOffset.UtcNow;
        if (tokenCreated)
        {
            history.Add(new DevelopmentSigningHistoryEntry(now, "token-created", _options.TokenLabel));
        }

        history.AddRange(created.Select(keyId => new DevelopmentSigningHistoryEntry(now, "key-created", keyId)));
        var newState = new DevelopmentSigningState(
            StateSchemaVersion,
            _options.TokenLabel,
            active,
            history.TakeLast(200).ToList());

        // Publication is one recoverable generation: the public manifest first, the active-version state LAST (the
        // commit point). If the state cannot be replaced the previous manifest is restored, so the old keys stay
        // active everywhere; newly generated token objects stay unselected and are listed as inactive by the next run.
        var publication = PublishGeneration(
            JsonSerializer.Serialize(new { schemaVersion = 1, keys = published }, new JsonSerializerOptions { WriteIndented = true }),
            JsonSerializer.Serialize(newState));
        if (publication is not null)
        {
            return publication;
        }

        _status.RecordReady(published, publishedKeyIds: null);
        return new DevelopmentSigningResult
        {
            Succeeded = true,
            Options = options,
            PublicKeys = published,
            TokenCreated = tokenCreated,
            CreatedKeyIds = created
        };
    }

    private DevelopmentSigningResult? EnsureKey(
        Net.Pkcs11Interop.HighLevelAPI.ISession session,
        string keyId,
        bool publicKeyExists,
        bool generationAllowed,
        List<string> created)
    {
        var existingPrivate = FindPrivateKeyObjects(session, keyId);
        if (existingPrivate.Count > 1)
        {
            return DevelopmentSigningResult.Fail(
                "duplicate_key_objects",
                $"چند کلید خصوصی با شناسهٔ {keyId} روی Token وجود دارد؛ برای جلوگیری از ابهام امضا متوقف شد.");
        }

        if (existingPrivate.Count == 1)
        {
            return publicKeyExists
                ? null
                : DevelopmentSigningResult.Fail(
                    "public_key_missing",
                    $"کلید عمومی {keyId} روی Token نیست؛ کلید جدید ساخته نشد تا کلید یتیم ایجاد نشود.");
        }

        if (publicKeyExists)
        {
            return DevelopmentSigningResult.Fail(
                "private_key_missing",
                $"کلید خصوصی {keyId} روی Token نیست اما کلید عمومی آن هست؛ ساخت خودکار کلید جدید با همان شناسه ممنوع است.");
        }

        if (!generationAllowed)
        {
            return DevelopmentSigningResult.Fail(
                "committed_key_missing",
                $"کلید فعال {keyId} که قبلاً ثبت و منتشر شده روی Token نیست؛ برای جلوگیری از ساخت کلید جایگزین با همان شناسه، ساخت خودکار متوقف شد. Token یا پشتیبان آن را بازیابی کنید؛ برای نسخهٔ جدید با شناسهٔ تازه از rotate استفاده کنید.");
        }

        try
        {
            GenerateKeyPair(session, keyId);
            created.Add(keyId);
            _logger.LogInformation("Development signing key pair created. KeyId={KeyId}.", keyId);
            return null;
        }
        catch (Pkcs11Exception exception)
        {
            _logger.LogWarning(
                "Development signing key generation failed. KeyId={KeyId} FailureCode={FailureCode}.",
                keyId,
                exception.RV.ToString());
            return DevelopmentSigningResult.Fail("key_generation_failed", $"ساخت کلید {keyId} روی Token ناموفق بود.");
        }
    }

    private static List<IObjectHandle> FindPrivateKeyObjects(Net.Pkcs11Interop.HighLevelAPI.ISession session, string keyId)
    {
        var template = new List<IObjectAttribute>
        {
            session.Factories.ObjectAttributeFactory.Create(CKA.CKA_CLASS, CKO.CKO_PRIVATE_KEY),
            session.Factories.ObjectAttributeFactory.Create(CKA.CKA_KEY_TYPE, CKK.CKK_EC),
            session.Factories.ObjectAttributeFactory.Create(CKA.CKA_LABEL, keyId)
        };
        try
        {
            return session.FindAllObjects(template);
        }
        finally
        {
            DisposeAll(template);
        }
    }

    private static void GenerateKeyPair(Net.Pkcs11Interop.HighLevelAPI.ISession session, string keyId)
    {
        var id = Encoding.ASCII.GetBytes(keyId);
        var factory = session.Factories.ObjectAttributeFactory;
        var publicTemplate = new List<IObjectAttribute>
        {
            factory.Create(CKA.CKA_TOKEN, true),
            factory.Create(CKA.CKA_PRIVATE, false),
            factory.Create(CKA.CKA_LABEL, keyId),
            factory.Create(CKA.CKA_ID, id),
            factory.Create(CKA.CKA_EC_PARAMS, P256EcParameters),
            factory.Create(CKA.CKA_VERIFY, true)
        };
        var privateTemplate = new List<IObjectAttribute>
        {
            factory.Create(CKA.CKA_TOKEN, true),
            factory.Create(CKA.CKA_PRIVATE, true),
            factory.Create(CKA.CKA_LABEL, keyId),
            factory.Create(CKA.CKA_ID, id),
            factory.Create(CKA.CKA_SENSITIVE, true),
            factory.Create(CKA.CKA_EXTRACTABLE, false),
            factory.Create(CKA.CKA_SIGN, true)
        };
        try
        {
            using var mechanism = session.Factories.MechanismFactory.Create(CKM.CKM_EC_KEY_PAIR_GEN);
            session.GenerateKeyPair(mechanism, publicTemplate, privateTemplate, out _, out _);
        }
        finally
        {
            DisposeAll(publicTemplate);
            DisposeAll(privateTemplate);
        }
    }

    /// <summary>All Development public keys on the token as SubjectPublicKeyInfo, keyed by key identifier.</summary>
    private static Dictionary<string, byte[]> ListPublicKeys(Net.Pkcs11Interop.HighLevelAPI.ISession session)
    {
        var template = new List<IObjectAttribute>
        {
            session.Factories.ObjectAttributeFactory.Create(CKA.CKA_CLASS, CKO.CKO_PUBLIC_KEY),
            session.Factories.ObjectAttributeFactory.Create(CKA.CKA_KEY_TYPE, CKK.CKK_EC)
        };
        List<IObjectHandle> handles;
        try
        {
            handles = session.FindAllObjects(template);
        }
        finally
        {
            DisposeAll(template);
        }

        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var handle in handles)
        {
            var attributes = session.GetAttributeValue(handle, [CKA.CKA_LABEL, CKA.CKA_EC_POINT]);
            try
            {
                var label = attributes[0].GetValueAsString();
                if (label is null || !DevelopmentKeyIdPattern().IsMatch(label))
                {
                    continue;
                }

                result[label] = ToSubjectPublicKeyInfo(attributes[1].GetValueAsByteArray());
            }
            finally
            {
                DisposeAll(attributes);
            }
        }

        return result;
    }

    internal static byte[] ToSubjectPublicKeyInfo(byte[] ecPoint)
    {
        // CKA_EC_POINT is a DER OCTET STRING wrapping the uncompressed point; some modules return the raw point.
        var point = ecPoint.Length == 65 && ecPoint[0] == 0x04
            ? ecPoint
            : new AsnReader(ecPoint, AsnEncodingRules.DER).ReadOctetString();
        if (point.Length != 65 || point[0] != 0x04)
        {
            throw new CryptographicException("The EC point is not an uncompressed P-256 point.");
        }

        using var ecdsa = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = point[1..33], Y = point[33..65] }
        });
        return ecdsa.ExportSubjectPublicKeyInfo();
    }

    private DevelopmentSigningState? ReadState()
    {
        if (!File.Exists(_paths.StateFile))
        {
            return new DevelopmentSigningState(StateSchemaVersion, _options.TokenLabel, new Dictionary<string, int>(), []);
        }

        try
        {
            var state = JsonSerializer.Deserialize<DevelopmentSigningState>(File.ReadAllText(_paths.StateFile));
            return state is { SchemaVersion: StateSchemaVersion, Active: not null } &&
                   string.Equals(state.TokenLabel, _options.TokenLabel, StringComparison.Ordinal)
                ? state with { History = state.History ?? [] }
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Test seam: invoked just before the post-commit session logout (to simulate a cleanup failure).</summary>
    internal Action<Net.Pkcs11Interop.HighLevelAPI.ISession>? BeforeSessionCleanup { get; set; }

    /// <summary>Test seam: invoked with the target path right before each atomic file replacement.</summary>
    internal Action<string>? BeforeAtomicWrite { get; set; }

    private DevelopmentSigningResult? PublishGeneration(string manifestJson, string stateJson)
    {
        string? previousManifest = null;
        try
        {
            if (File.Exists(_paths.PublicKeysFile))
            {
                previousManifest = File.ReadAllText(_paths.PublicKeysFile);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return PublicationFailure(exception);
        }

        try
        {
            WriteAtomically(_paths.PublicKeysFile, manifestJson);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return PublicationFailure(exception); // Nothing was changed.
        }

        try
        {
            WriteAtomically(_paths.StateFile, stateJson);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return RestoreManifest(previousManifest)
                ? PublicationFailure(exception)
                : PublicationInconsistent(exception);
        }

        return null;
    }

    /// <summary>Returns false when the previous manifest could not be restored (manifest and state then disagree).</summary>
    private bool RestoreManifest(string? previousManifest)
    {
        try
        {
            if (previousManifest is null)
            {
                File.Delete(_paths.PublicKeysFile);
            }
            else
            {
                WriteAtomically(_paths.PublicKeysFile, previousManifest, injectFault: false);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // state.json is authoritative; the next successful run rewrites the manifest from the committed state.
            _logger.LogWarning("Restoring the previous public key manifest failed. FailureType={FailureType}.", exception.GetType().Name);
            return false;
        }
    }

    private DevelopmentSigningResult PublicationInconsistent(Exception exception)
    {
        _logger.LogError("Development signing publication failed and the manifest rollback also failed. FailureType={FailureType}.", exception.GetType().Name);
        return DevelopmentSigningResult.Fail(
            "publication_inconsistent",
            "انتشار ناموفق بود و بازگرداندن public-keys.json هم انجام نشد؛ state.json (مرجع معتبر) همچنان کلیدهای قبلی را فعال نگه می‌دارد اما public-keys.json ممکن است نسخهٔ جدید را نشان دهد. فایل‌ها را دستی ویرایش نکنید؛ پس از رفع مانع نوشتن (دسترسی/دیسک) Vendor را دوباره اجرا کنید تا public-keys.json از state.json بازتولید شود.");
    }

    private DevelopmentSigningResult PublicationFailure(Exception exception)
    {
        _logger.LogWarning("Development signing publication failed; the previous keys stay active. FailureType={FailureType}.", exception.GetType().Name);
        return DevelopmentSigningResult.Fail(
            "publication_failed",
            "انتشار فایل‌های وضعیت امضا ناموفق بود؛ نسخهٔ قبلی کلیدها فعال ماند و تغییری اعمال نشد. دسترسی نوشتن و وجود مانع روی public-keys.json و state.json را بررسی کنید.");
    }

    private void WriteAtomically(string path, string content, bool injectFault = true)
    {
        if (injectFault)
        {
            BeforeAtomicWrite?.Invoke(path);
        }

        WriteFileAtomically(path, content);
    }

    internal static void WriteFileAtomically(string path, string content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Cleanup must not hide the original error.
        }
    }

    private static void DisposeAll(IEnumerable<IObjectAttribute> attributes)
    {
        foreach (var attribute in attributes)
        {
            attribute.Dispose();
        }
    }

    private sealed record DevelopmentSigningState(
        int SchemaVersion,
        string TokenLabel,
        Dictionary<string, int> Active,
        List<DevelopmentSigningHistoryEntry> History);

    private sealed record DevelopmentSigningHistoryEntry(DateTimeOffset AtUtc, string Event, string Subject);
}

/// <summary>A configured trust entry has the same KeyId as a generated key but different public material.</summary>
public sealed class DevelopmentSigningTrustConflictException(string keyId)
    : InvalidOperationException($"Trust configuration already contains a different public key for {keyId}.")
{
    public string KeyId { get; } = keyId;
}

/// <summary>An active Development key is marked revoked in the effective trust configuration; signing must stay off.</summary>
public sealed class DevelopmentSigningTrustRevokedException(string keyId)
    : InvalidOperationException($"The active Development signing key {keyId} is revoked in the trust configuration.")
{
    public string KeyId { get; } = keyId;
}
