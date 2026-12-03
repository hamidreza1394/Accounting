using Faranou.Vendor.Host.Authentication;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// The deployment-level SMTP password may only be carried into the first database-backed settings
/// row for the identical relay and account. Reusing it for a different host would hand a stored
/// credential to an SMTP server that never owned it (PR #875 review finding).
/// </summary>
public sealed class VendorSmtpFallbackCredentialScopeTests
{
    private static VendorEmailOptions Fallback(string? host, string? userName) => new()
    {
        Enabled = true,
        SmtpHost = host,
        SmtpPort = 587,
        UseTls = true,
        UserName = userName,
        Password = "x",
        FromAddress = "no-reply@example.invalid"
    };

    [Fact]
    public void IdenticalRelayAndAccount_AllowsReusingTheConfiguredPassword()
    {
        Assert.True(VendorSmtpEndpoints.IsSameFallbackAccount(
            "smtp.example.invalid",
            "mailer",
            Fallback("smtp.example.invalid", "mailer")));
    }

    [Fact]
    public void RelayComparison_IgnoresSurroundingWhitespaceAndCase()
    {
        Assert.True(VendorSmtpEndpoints.IsSameFallbackAccount(
            "  SMTP.Example.Invalid ",
            " mailer ",
            Fallback("smtp.example.invalid", "mailer")));
    }

    [Fact]
    public void DifferentRelay_NeverReusesTheConfiguredPassword()
    {
        Assert.False(VendorSmtpEndpoints.IsSameFallbackAccount(
            "attacker.example.invalid",
            "mailer",
            Fallback("smtp.example.invalid", "mailer")));
    }

    [Fact]
    public void DifferentAccountOnTheSameRelay_NeverReusesTheConfiguredPassword()
    {
        Assert.False(VendorSmtpEndpoints.IsSameFallbackAccount(
            "smtp.example.invalid",
            "someone-else",
            Fallback("smtp.example.invalid", "mailer")));
    }

    [Fact]
    public void AnonymousConnection_NeverMatchesAConfiguredAccountAndViceVersa()
    {
        Assert.True(VendorSmtpEndpoints.IsSameFallbackAccount(
            "smtp.example.invalid",
            null,
            Fallback("smtp.example.invalid", null)));
        Assert.False(VendorSmtpEndpoints.IsSameFallbackAccount(
            "smtp.example.invalid",
            null,
            Fallback("smtp.example.invalid", "mailer")));
        Assert.False(VendorSmtpEndpoints.IsSameFallbackAccount(
            "smtp.example.invalid",
            "mailer",
            Fallback("smtp.example.invalid", null)));
    }
}
