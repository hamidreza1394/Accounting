using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

public sealed class OfflineRevocationListValidatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ValidSignedList_VerifiesExactPayloadAndSequence()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = Sign(key, Sample());

        var valid = OfflineRevocationListValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, minimumSequenceExclusive: 7,
            out var list, out var error);

        Assert.True(valid, error);
        Assert.NotNull(list);
        Assert.Equal(8L, list!.Sequence);
        Assert.Equal(new[] { "license-a", "license-z" }, list.RevokedLicenseIds);
    }

    [Fact]
    public void TamperedPayload_IsRejectedBeforeParsing()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = Sign(key, Sample()) with { PayloadJson = "{not-json" };

        Assert.False(OfflineRevocationListValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, 7, out var list, out var error));
        Assert.Null(list);
        Assert.Equal("offline_revocation_signature_invalid", error);
    }

    [Fact]
    public void ExpiredList_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = Sign(key, Sample() with { ExpiresAtUtc = Now.AddMinutes(-1) });

        Assert.False(OfflineRevocationListValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, 7, out var list, out var error));
        Assert.Null(list);
        Assert.Equal("offline_revocation_payload_invalid", error);
    }

    [Fact]
    public void ReplayOrRollbackSequence_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = Sign(key, Sample() with { Sequence = 7 });

        Assert.False(OfflineRevocationListValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, 7, out var list, out var error));
        Assert.Null(list);
        Assert.Equal("offline_revocation_sequence_invalid", error);
    }

    [Fact]
    public void DuplicateOrUnsortedLicenseIds_AreRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var duplicate = Sign(key, Sample() with { RevokedLicenseIds = ["license-a", "license-a"] });
        Assert.False(OfflineRevocationListValidator.TryValidateAndVerify(
            duplicate, key.ExportSubjectPublicKeyInfo(), Now, 7, out _, out var duplicateError));
        Assert.Equal("offline_revocation_payload_invalid", duplicateError);

        var unsorted = Sign(key, Sample() with { RevokedLicenseIds = ["license-z", "license-a"] });
        Assert.False(OfflineRevocationListValidator.TryValidateAndVerify(
            unsorted, key.ExportSubjectPublicKeyInfo(), Now, 7, out _, out var unsortedError));
        Assert.Equal("offline_revocation_payload_invalid", unsortedError);
    }

    [Fact]
    public void MissingTrustOrWrongCurve_FailsClosed()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = Sign(key, Sample());
        Assert.False(OfflineRevocationListValidator.TryValidateAndVerify(
            envelope, ReadOnlySpan<byte>.Empty, Now, 7, out _, out var error));
        Assert.Equal("offline_revocation_envelope_invalid", error);

        using var wrongCurve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Assert.False(OfflineRevocationListValidator.TryValidateAndVerify(
            envelope, wrongCurve.ExportSubjectPublicKeyInfo(), Now, 7, out _, out var invalidKeyError));
        Assert.Equal("offline_revocation_trusted_key_invalid", invalidKeyError);
    }

    [Fact]
    public void CanonicalSerialization_EscapesThePlusSignLikeTheDefaultJsonEncoder()
    {
        // Utf8JsonWriter's default JavaScriptEncoder escapes the HTML-sensitive '+' as \u002B.
        // The canonical bytes are therefore NOT plain JSON.stringify output, and cross-language
        // producers (the E2E seed) must reproduce exactly this escaping before signing.
        var json = OfflineRevocationListValidator.Serialize(Sample());
        Assert.Contains("\\u002B00:00", json, StringComparison.Ordinal);
        Assert.DoesNotContain("+00:00", json, StringComparison.Ordinal);
    }

    [Fact]
    public void NonCanonicalJsonStringifyPayload_WithLiteralPlus_IsRejected()
    {
        // E2E regression: a producer that signs JSON.stringify output (literal "+00:00") satisfies
        // the signature check but fails the canonical round-trip comparison, so the validator must
        // reject it with offline_revocation_payload_invalid. The canonical bytes of the same list
        // remain accepted; this proves the failure was the producer's serialization, not the trust
        // chain, and that the contract stays fail-closed.
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payload = Sample();
        var stringifyStyle = SerializeWithUnsafeRelaxedEncoder(payload); // what JSON.stringify emits
        var signature = key.SignData(Encoding.UTF8.GetBytes(stringifyStyle), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var envelope = new OfflineRevocationListEnvelope(
            1, "offline-revocation-key-1", LicenseAlgorithms.EcdsaP256Sha256,
            stringifyStyle, Convert.ToBase64String(signature));

        Assert.False(OfflineRevocationListValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, 7, out var list, out var error));
        Assert.Null(list);
        Assert.Equal("offline_revocation_payload_invalid", error);

        // The same list serialized canonically is accepted, so nothing else about the data changed.
        Assert.True(OfflineRevocationListValidator.TryValidateAndVerify(
            Sign(key, payload), key.ExportSubjectPublicKeyInfo(), Now, 7, out _, out var canonicalError),
            canonicalError);
    }

    /// <summary>Serializes exactly like the contract but with the escaping Node's JSON.stringify produces.</summary>
    private static string SerializeWithUnsafeRelaxedEncoder(OfflineRevocationList payload)
    {
        using var stream = new MemoryStream();
        var options = new System.Text.Json.JsonWriterOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream, options))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", payload.SchemaVersion);
            writer.WriteString("listId", payload.ListId);
            writer.WriteNumber("sequence", payload.Sequence);
            writer.WriteString("issuedAtUtc", payload.IssuedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("expiresAtUtc", payload.ExpiresAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteStartArray("revokedLicenseIds");
            foreach (var licenseId in payload.RevokedLicenseIds ?? Array.Empty<string>())
            {
                writer.WriteStringValue(licenseId);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static OfflineRevocationListEnvelope Sign(ECDsa key, OfflineRevocationList payload)
    {
        var json = OfflineRevocationListValidator.Serialize(payload);
        var signature = key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new OfflineRevocationListEnvelope(
            1, "offline-revocation-key-1", LicenseAlgorithms.EcdsaP256Sha256,
            json, Convert.ToBase64String(signature));
    }

    private static OfflineRevocationList Sample() => new(
        1, "revocation-list-2026-10", 8, Now.AddMinutes(-10), Now.AddDays(7),
        ["license-a", "license-z"]);
}
