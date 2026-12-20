using System;
using Infrastructure.Licensing;
using Tpm2Lib;
using Xunit;

namespace Template.Tests.Licensing;

/// <summary>
/// Pure, transport-free tests of the TPM dictionary-attack guard decision and the non-secret
/// failure diagnostics added with the TPM lockout root-cause fix.
/// </summary>
public sealed class TpmDictionaryAttackGuardTests
{
    [Theory]
    [InlineData(false, 0u, 3u, true)]
    [InlineData(false, 1u, 3u, false)]
    [InlineData(false, 2u, 3u, false)]
    [InlineData(true, 0u, 3u, false)]
    [InlineData(true, 3u, 3u, false)]
    [InlineData(false, 0u, 0u, false)] // invalid/unknown threshold: fail-closed
    [InlineData(false, 1u, 0u, false)]
    [InlineData(false, 3u, 3u, false)] // at-threshold counter: subsumed by counter > 0
    [InlineData(false, 4u, 3u, false)]
    public void AuthorizationAttemptRiskiness_MatchesTheDictionaryAttackPolicy(
        bool inLockout,
        uint lockoutCounter,
        uint maxAuthFail,
        bool attemptAllowed)
    {
        var state = new TpmDaState(inLockout, lockoutCounter, maxAuthFail, 3600);
        Assert.Equal(attemptAllowed, !state.AuthorizationAttemptIsRisky);
    }

    [Fact]
    public void MaxAuthFailZero_IsAlwaysRisky()
    {
        // Per the TPM 2.0 reference implementation inLockout == (lockoutCounter >= maxAuthFail),
        // so a reported zero threshold is invalid information and the attempt is refused.
        Assert.True(new TpmDaState(false, 0, 0, 3600).AuthorizationAttemptIsRisky);
    }

    [Fact]
    public void InLockoutBit_IsBit9()
    {
        // TPMA_PERMANENT.inLockout — bit 9 per the TPM 2.0 Part 2 attribute definition
        // (ownerAuthSet=0x1, endorsementAuthSet=0x2, lockoutAuthSet=0x4, disableClear=0x100,
        // inLockout=0x200, tpmGeneratedEPS=0x400, as generated in TSS.MSR).
        Assert.Equal(0x00000200u, TpmFailureDiagnostics.InLockoutBit);
    }

    [Fact]
    public void HealthyState_AllowsTheAttempt()
    {
        var state = new TpmDaState(false, 0, 3, 3600);
        Assert.False(state.AuthorizationAttemptIsRisky);
        Assert.False(state.InLockout);
        Assert.Equal(0u, state.LockoutCounter);
    }

    [Fact]
    public void TryGetTpmResponseCode_FindsTheRawResponseCode_ThroughTheWrapperChain()
    {
        var tpmFailure = new TpmException((TpmRc)0x222, "unit test", null);
        var wrapper = new Faranou.Licensing.Contracts.OfflineRevocationRollbackAnchorUnavailableException(tpmFailure);

        Assert.Equal(0x222u, TpmFailureDiagnostics.TryGetTpmResponseCode(wrapper));
        Assert.Equal(0x222u, TpmFailureDiagnostics.TryGetTpmResponseCode(tpmFailure));
    }

    [Fact]
    public void TryGetTpmResponseCode_NonTpmFailures_ReturnNull()
    {
        Assert.Null(TpmFailureDiagnostics.TryGetTpmResponseCode(new InvalidOperationException("no tpm")));
        Assert.Null(TpmFailureDiagnostics.TryGetTpmResponseCode(null));
    }

    [Fact]
    public void FormatResponseCode_UsesFourHexDigits()
    {
        Assert.Equal("0x014A", TpmFailureDiagnostics.FormatResponseCode(0x14A));
        Assert.Equal("0x0222", TpmFailureDiagnostics.FormatResponseCode(0x222));
    }

    [Fact]
    public void DaGuardRefusal_CarriesOperationAndState_WithoutAnySecret()
    {
        var exception = new TpmDictionaryAttackGuardRefusalException("nv_extend", new TpmDaState(false, 1, 3, 3600));

        Assert.Equal("nv_extend", exception.Operation);
        Assert.NotNull(exception.State);
        Assert.Equal(1u, exception.State!.Value.LockoutCounter);
        Assert.Contains("lockoutCounter=1", exception.Message);
    }

    [Fact]
    public void DaGuardRefusal_WithUnreadableState_IsFailClosed()
    {
        var exception = new TpmDictionaryAttackGuardRefusalException("nv_read", null);

        Assert.Null(exception.State);
        Assert.Contains("fail-closed", exception.Message);
    }
}