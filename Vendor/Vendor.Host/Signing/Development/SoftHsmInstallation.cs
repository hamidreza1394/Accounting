using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.Signing.Development;

/// <summary>Where the SoftHSM2 PKCS#11 module and its utility live on this host.</summary>
public sealed record SoftHsmLocation(string ModulePath, string? UtilityPath);

public static class SoftHsmLocator
{
    public static SoftHsmLocation? Find(DevelopmentSigningOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        foreach (var candidate in CandidateModules(options))
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return new SoftHsmLocation(Path.GetFullPath(candidate), FindUtility(options, candidate));
            }
        }

        return null;
    }

    internal static IEnumerable<string?> CandidateModules(DevelopmentSigningOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ModulePath))
        {
            yield return options.ModulePath;
            yield break;
        }

        yield return Environment.GetEnvironmentVariable("FARANO_VENDOR_SOFTHSM2_MODULE");

        if (OperatingSystem.IsWindows())
        {
            var dll = Environment.Is64BitProcess ? "softhsm2-x64.dll" : "softhsm2.dll";
            if (Environment.GetEnvironmentVariable("SOFTHSM2_CONF") is { Length: > 0 } conf)
            {
                // The MSI sets SOFTHSM2_CONF=<install>\etc\softhsm2.conf machine-wide.
                var installRoot = Path.GetDirectoryName(Path.GetDirectoryName(conf));
                if (!string.IsNullOrEmpty(installRoot))
                {
                    yield return Path.Combine(installRoot, "lib", dll);
                }
            }

            yield return Path.Combine(@"C:\SoftHSM2", "lib", dll);
            yield return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SoftHSM2", "lib", dll);
        }
        else
        {
            foreach (var path in new[]
                     {
                         "/usr/lib/softhsm/libsofthsm2.so",
                         "/usr/lib/x86_64-linux-gnu/softhsm/libsofthsm2.so",
                         "/usr/lib/aarch64-linux-gnu/softhsm/libsofthsm2.so",
                         "/usr/local/lib/softhsm/libsofthsm2.so",
                         "/opt/homebrew/lib/softhsm/libsofthsm2.so",
                         "/usr/local/opt/softhsm/lib/softhsm/libsofthsm2.so"
                     })
            {
                yield return path;
            }
        }
    }

    private static string? FindUtility(DevelopmentSigningOptions options, string modulePath)
    {
        if (!string.IsNullOrWhiteSpace(options.UtilityPath))
        {
            return File.Exists(options.UtilityPath) ? options.UtilityPath : null;
        }

        var name = OperatingSystem.IsWindows() ? "softhsm2-util.exe" : "softhsm2-util";
        var moduleDirectory = Path.GetDirectoryName(modulePath);
        var parent = moduleDirectory is null ? null : Path.GetDirectoryName(moduleDirectory);
        var candidates = new List<string>();
        if (parent is not null)
        {
            candidates.Add(Path.Combine(parent, "bin", name));
        }

        if (OperatingSystem.IsWindows())
        {
            candidates.Add(Path.Combine(@"C:\SoftHSM2", "bin", "softhsm2-util.exe"));
        }

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            candidates.Add(Path.Combine(directory, name));
        }

        return candidates.FirstOrDefault(File.Exists);
    }
}

public sealed record SoftHsmInstallResult(bool Succeeded, string? ErrorCode, string? MessageFa, string? TrackingId = null)
{
    /// <summary>Server-generated correlation ID (32 hex characters, like the installer correlation contract).</summary>
    internal static string NewTrackingId() => System.Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static SoftHsmInstallResult Success() => new(true, null, null);

    public static SoftHsmInstallResult Failure(string code, string messageFa, string? trackingId = null) => new(false, code, messageFa, trackingId);
}

public interface ISoftHsmInstaller
{
    Task<SoftHsmInstallResult> InstallAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Installs SoftHSM2 on Windows from the official disig MSI. The download is verified against a pinned
/// SHA-256 before anything runs; the install runs elevated, so Windows itself shows the UAC prompt and the
/// operator must approve it. No other system change is made. Development only.
/// </summary>
public sealed class WindowsMsiSoftHsmInstaller(
    DevelopmentSigningPaths paths,
    ILogger<WindowsMsiSoftHsmInstaller> logger,
    Func<HttpClient>? httpClientFactory = null,
    string expectedSha256 = WindowsMsiSoftHsmInstaller.MsiSha256,
    TimeSpan? downloadDeadline = null) : ISoftHsmInstaller
{
    public const string MsiUrl =
        "https://github.com/disig/SoftHSM2-for-Windows/releases/download/v2.5.0/SoftHSM2-2.5.0.msi";

    /// <summary>SHA-256 of SoftHSM2-2.5.0.msi, computed 2026-12-11 from the release asset above.</summary>
    public const string MsiSha256 = "F9215D8F3965327519B09483AC29FF2A90306DA95239859489F69E44185C599C";

    private const int ErrorCancelledByUser = 1223;
    private const int MaximumMsiBytes = 20 * 1024 * 1024;

    public async Task<SoftHsmInstallResult> InstallAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return FailureResult(
                "install_unsupported_platform",
                "نصب خودکار SoftHSM2 فقط روی ویندوز پشتیبانی می‌شود؛ روی این سیستم‌عامل بستهٔ softhsm2 را با مدیر بستهٔ سیستم نصب کنید.");
        }

        string msiPath;
        FileStream? msiHold = null;
        try
        {
            msiPath = await DownloadVerifiedMsiAsync(cancellationToken).ConfigureAwait(false);

            // The verified file stays open (read-sharing only: no writer or deleter) until msiexec has finished, and
            // its hash is checked again through that very handle, so nothing can swap it between verification and
            // the elevated install. The download directory is additionally private to this user.
            msiHold = new FileStream(msiPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!await HashMatchesAsync(msiHold, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException("The installer hash does not match.");
            }
        }
        catch (InvalidDataException)
        {
            msiHold?.Dispose();
            return FailureResult(
                "install_hash_mismatch",
                "فایل دانلودشدهٔ SoftHSM2 با هش SHA-256 تأییدشده یکسان نیست و نصب انجام نشد.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Caller cancellation is propagated (never turned into a "download failed" result); only the download
            // deadline below is reported as a failure.
            msiHold?.Dispose();
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            msiHold?.Dispose();
            var downloadTrackingId = SoftHsmInstallResult.NewTrackingId();
            logger.LogWarning("SoftHSM2 installer download failed. FailureId={FailureId}; FailureType={FailureType}.",
                downloadTrackingId, exception.GetType().Name);
            return SoftHsmInstallResult.Failure(
                "install_download_failed",
                "دانلود نصب‌کنندهٔ SoftHSM2 انجام نشد؛ اتصال اینترنت را بررسی کنید و Vendor را دوباره اجرا کنید.",
                downloadTrackingId);
        }

        using var holdLease = msiHold;
        try
        {
            var start = new ProcessStartInfo("msiexec.exe")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Normal
            };
            start.ArgumentList.Add("/i");
            start.ArgumentList.Add(msiPath);
            start.ArgumentList.Add("/qb");
            // Prefer Program Files (admin-writable only) over the MSI default of the drive root (C:\SoftHSM2).
            start.ArgumentList.Add("INSTALLDIR=" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SoftHSM2"));
            start.ArgumentList.Add("/norestart");

            using var process = Process.Start(start);
            if (process is null)
            {
                return FailureResult("install_failed", "اجرای نصب‌کنندهٔ SoftHSM2 شروع نشد.");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);

            // 0 = success, 3010 = success but a reboot is pending (not needed for the PKCS#11 DLL).
            logger.LogInformation("SoftHSM2 msiexec finished with exit code {ExitCode}.", process.ExitCode);
            return process.ExitCode is 0 or 3010
                ? SoftHsmInstallResult.Success()
                : FailureResult(
                    "install_failed",
                    $"نصب SoftHSM2 با کد خروج {process.ExitCode} ناموفق بود.");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == ErrorCancelledByUser)
        {
            return FailureResult(
                "install_declined",
                "نصب SoftHSM2 نیازمند تأیید پنجرهٔ Windows (UAC) است و تأیید داده نشد. Vendor را دوباره اجرا کنید و پنجرهٔ تأیید را بپذیرید.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return FailureResult("install_failed", "نصب SoftHSM2 در زمان مجاز کامل نشد.");
        }
    }

    internal async Task<string> DownloadVerifiedMsiAsync(CancellationToken cancellationToken)
    {
        DevelopmentSigningDirectories.CreateOwnerOnly(paths.DownloadDirectory);
        var target = Path.Combine(paths.DownloadDirectory, "SoftHSM2-2.5.0.msi");
        if (File.Exists(target) && await HashMatchesAsync(target, cancellationToken).ConfigureAwait(false))
        {
            return target;
        }

        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        // One deadline for the WHOLE transfer (headers and body): HttpClient.Timeout stops at the headers.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(downloadDeadline ?? TimeSpan.FromMinutes(5));
        cancellationToken = deadline.Token;
        try
        {
            using var client = httpClientFactory?.Invoke() ?? new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            using var response = await client.GetAsync(MsiUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is > MaximumMsiBytes)
            {
                throw new InvalidDataException("The installer is larger than expected.");
            }

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var destination = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaximumMsiBytes)
                    {
                        throw new InvalidDataException("The installer is larger than expected.");
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }

            if (!await HashMatchesAsync(temporary, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidDataException("The installer hash does not match.");
            }

            File.Move(temporary, target, overwrite: true);
            return target;
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private async Task<bool> HashMatchesAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await HashMatchesAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Log a safe failure line (FailureId + code; no exception text) and return a Persian failure carrying that id.</summary>
    private SoftHsmInstallResult FailureResult(string code, string messageFa)
    {
        var trackingId = SoftHsmInstallResult.NewTrackingId();
        logger.LogWarning("SoftHSM2 install failed. FailureId={FailureId}; Code={Code}.", trackingId, code);
        return SoftHsmInstallResult.Failure(code, messageFa, trackingId);
    }

    private async Task<bool> HashMatchesAsync(Stream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        stream.Position = 0;
        return string.Equals(Convert.ToHexString(hash), expectedSha256, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Installer for hosts where no unattended installation is offered; never changes the system.</summary>
public sealed class NoSoftHsmInstaller(ILogger<NoSoftHsmInstaller> logger) : ISoftHsmInstaller
{
    public Task<SoftHsmInstallResult> InstallAsync(CancellationToken cancellationToken)
    {
        var trackingId = SoftHsmInstallResult.NewTrackingId();
        logger.LogWarning("SoftHSM2 install unavailable. FailureId={FailureId}; Code={Code}.", trackingId, "module_not_found");
        return Task.FromResult(SoftHsmInstallResult.Failure(
            "module_not_found",
            "ماژول PKCS#11 مربوط به SoftHSM2 پیدا نشد و نصب خودکار غیرفعال است (DevelopmentSigning:AutoInstall=false).",
            trackingId));
    }
}
