using System;
using System.IO;
using Faranou.Vendor.Host.Signing.Development;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// The SoftHSM installer (Development) failure contract: stable error code, Persian operator
/// message and a server-generated 32-hex tracking id. The installer never leaks exception text —
/// the operator-visible result carries the structured fields only.
/// </summary>
public sealed class VendorSoftHsmFailureTests
{
    private sealed class CapturingLogger : ILogger<NoSoftHsmInstaller>
    {
        public string? Message { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Message = formatter(state, exception);
    }

    [Fact]
    public void NewTrackingId_Is32LowerHexCharacters()
    {
        var id = SoftHsmInstallResult.NewTrackingId();
        Assert.Equal(32, id.Length);
        Assert.Matches("^[0-9a-f]{32}$", id);
    }

    [Fact]
    public void FailureWithoutExplicitTrackingId_StillCarriesNone()
    {
        // The NoSoftHsmInstaller and other failure factories are still usable without a tracking id
        // (the record carries it as nullable).
        var result = SoftHsmInstallResult.Failure("install_failed", "خطای تست");
        Assert.False(result.Succeeded);
        Assert.Equal("install_failed", result.ErrorCode);
        Assert.Equal("خطای تست", result.MessageFa);
        Assert.Null(result.TrackingId);
    }

    [Fact]
    public void Success_CarriesNoErrorFields()
    {
        var result = SoftHsmInstallResult.Success();
        Assert.True(result.Succeeded);
        Assert.Null(result.ErrorCode);
        Assert.Null(result.MessageFa);
        Assert.Null(result.TrackingId);
    }

    [Fact]
    public async Task NonWindowsInstall_RefusesWithATrackingId()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Covers the non-Windows refusal only.");
        }

        var installer = new WindowsMsiSoftHsmInstaller(
            new DevelopmentSigningPaths(Path.Combine(Path.GetTempPath(), "faranou-installer-unused")),
            NullLogger<WindowsMsiSoftHsmInstaller>.Instance);
        var result = await installer.InstallAsync(CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal("install_unsupported_platform", result.ErrorCode);
        // Every failure the installer returns carries a server-generated tracking id.
        Assert.NotNull(result.TrackingId);
        Assert.Equal(32, result.TrackingId!.Length);
        Assert.Matches("^[0-9a-f]{32}$", result.TrackingId);
    }

    [Fact]
    public void NoSoftHsmInstaller_AlsoCarriesATrackingId()
    {
        // The no-op installer (auto-install disabled) is a failure result too: the operator can
        // correlate the message with the log line the same way.
        var logger = new CapturingLogger();
        var installer = new NoSoftHsmInstaller(logger);
        var result = installer.InstallAsync(CancellationToken.None).GetAwaiter().GetResult();

        Assert.False(result.Succeeded);
        Assert.Contains($"FailureId={result.TrackingId}", logger.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("Code=module_not_found", logger.Message ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("module_not_found", result.ErrorCode);
        Assert.NotNull(result.TrackingId);
        Assert.Equal(32, result.TrackingId!.Length);
        Assert.Matches("^[0-9a-f]{32}$", result.TrackingId);
    }
}
