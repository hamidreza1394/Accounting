using System;
using System.ComponentModel;
using System.Security.Cryptography;
using Infrastructure.Licensing;
using Infrastructure.Licensing.KeyProtection;
using Xunit;

namespace Template.Tests.Licensing.KeyProtection;

/// <summary>
/// The failure classification must keep access errors and absence strictly apart: a TPM access
/// problem is never reported as "no TPM", and every unmapped failure stays OperationalFailure.
/// </summary>
public sealed class TpmFailureClassificationTests
{
    private sealed class FixedHResultException : CryptographicException
    {
        public FixedHResultException(int hresult) => HResult = hresult;
    }

    [Fact]
    public void AccessDeniedIsClassifiedAsAccessDenied_AndNeverAsAbsent()
    {
        var unauthorized = Tpm2FailureClassification.ClassifyFailure(new UnauthorizedAccessException());
        var win32AccessDenied = Tpm2FailureClassification.ClassifyFailure(
            new FixedHResultException(Tpm2FailureClassification.HResultAccessDenied));
        var rawErrorFive = Tpm2FailureClassification.ClassifyFailure(
            new FixedHResultException(Tpm2FailureClassification.ErrorAccessDenied));

        Assert.Equal(TpmAvailabilityState.AccessDenied, unauthorized);
        Assert.Equal(TpmAvailabilityState.AccessDenied, win32AccessDenied);
        Assert.Equal(TpmAvailabilityState.AccessDenied, rawErrorFive);
        Assert.NotEqual(TpmAvailabilityState.Absent, unauthorized);
        Assert.NotEqual(TpmAvailabilityState.Absent, win32AccessDenied);
    }

    [Fact]
    public void TbsServiceNotRunning_IsReportedAsDisabledNotAbsent()
    {
        var state = Tpm2FailureClassification.ClassifyFailure(
            new FixedHResultException(Tpm2FailureClassification.TbsServiceNotRunning));

        Assert.Equal(TpmAvailabilityState.Disabled, state);
        Assert.NotEqual(TpmAvailabilityState.Absent, state);
    }

    [Fact]
    public void MissingTpm2Keyset_IsReportedAsUnsupported()
    {
        var badKeyset = Tpm2FailureClassification.ClassifyFailure(
            new FixedHResultException(Tpm2FailureClassification.NteBadKeyset));
        var keysetNotDefined = Tpm2FailureClassification.ClassifyFailure(
            new FixedHResultException(Tpm2FailureClassification.NteKeysetNotDefined));
        var badKeysetParam = Tpm2FailureClassification.ClassifyFailure(
            new FixedHResultException(Tpm2FailureClassification.NteBadKeysetParam));

        Assert.Equal(TpmAvailabilityState.Unsupported, badKeyset);
        Assert.Equal(TpmAvailabilityState.Unsupported, keysetNotDefined);
        Assert.Equal(TpmAvailabilityState.Unsupported, badKeysetParam);
    }

    [Fact]
    public void PlatformWithoutTpmSupport_IsReportedAsUnsupported()
    {
        var state = Tpm2FailureClassification.ClassifyFailure(new PlatformNotSupportedException());

        Assert.Equal(TpmAvailabilityState.Unsupported, state);
    }

    [Fact]
    public void UnmappedFailures_AreNeverMislabelledAsAbsentOrAccessDenied()
    {
        var internalError = Tpm2FailureClassification.ClassifyFailure(
            new FixedHResultException(Tpm2FailureClassification.TbsInternalError));
        var unknown = Tpm2FailureClassification.ClassifyFailure(
            new FixedHResultException(unchecked((int)0x80131500)));

        Assert.Equal(TpmAvailabilityState.OperationalFailure, internalError);
        Assert.Equal(TpmAvailabilityState.OperationalFailure, unknown);
    }

    [Fact]
    public void EveryFailureMapsToAReasonCodeInTheStableCatalog()
    {
        foreach (var state in new[]
                 {
                     TpmAvailabilityState.Absent,
                     TpmAvailabilityState.Disabled,
                     TpmAvailabilityState.NotReady,
                     TpmAvailabilityState.AccessDenied,
                     TpmAvailabilityState.Unsupported,
                     TpmAvailabilityState.OperationalFailure,
                     TpmAvailabilityState.Operational,
                 })
        {
            var reason = KeyProtectionProviderSelector.TpmReasonCode(
                new Tpm2ProbeReport(state, null, null, false, null, null), allowVirtualTpm: false);
            Assert.False(string.IsNullOrWhiteSpace(reason));
            Assert.StartsWith("key_protection_tpm_", reason, StringComparison.Ordinal);
        }
    }
}
