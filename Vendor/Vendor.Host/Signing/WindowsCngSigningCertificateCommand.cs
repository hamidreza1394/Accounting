using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Read-only key-ceremony helper for the D-107 Windows CNG signer: prints only public
/// SubjectPublicKeyInfo for the configured purpose certificates so deployment can enrol the public
/// keys into the trust-store configuration. It never outputs private key material and never
/// enables runtime signing on its own.
/// </summary>
public static class WindowsCngSigningCertificateCommand
{
    public const string CommandName = "--signing-certificate";
    public const string ExportPublicAction = "export-public";

    public static bool IsRequested(IReadOnlyList<string> args) =>
        args.Count > 0 && string.Equals(args[0], CommandName, StringComparison.OrdinalIgnoreCase);

    public static Task<int> RunAsync(
        IReadOnlyList<string> args,
        IConfiguration configuration,
        TextWriter output,
        TextWriter error)
    {
        var action = args.Count > 1 ? args[1] : string.Empty;
        if (string.Equals(action, WindowsCngSigningCertificateCreation.CreateSelfSignedAction, StringComparison.Ordinal))
        {
            return Task.FromResult(RunCreateSelfSigned(args, output, error));
        }

        if (args.Count < 2 || !string.Equals(args[1], ExportPublicAction, StringComparison.Ordinal))
        {
            error.WriteLine(
                $"Usage: dotnet Vendor.Host.dll {CommandName} {ExportPublicAction}" + Environment.NewLine +
                $"       dotnet Vendor.Host.dll {CommandName} {WindowsCngSigningCertificateCreation.CreateSelfSignedAction} " +
                "--license-key-id <license-...-vN> --provisioning-key-id <provisioning-...-vN> " +
                "[--operational-command-key-id <operational-...-vN>] [--offline-revocation-key-id <offline-revocation-...-vN>] " +
                "[--store-location CurrentUser|LocalMachine] [--valid-days 1825]");
            return Task.FromResult(2);
        }

        var configured = configuration
            .GetSection("Signing:CertificateStore")
            .Get<WindowsCngSigningOptions>() ?? new WindowsCngSigningOptions();

        try
        {
            // Core scope: export-public enrols only the license/provisioning/operational trust
            // stores, so an unusable OPTIONAL revocation entry must not block the export of the
            // core certificates (CodeRabbit round 2 configuration isolation).
            configured.ValidateCoreKeys(isProduction: false, isWindowsHost: OperatingSystem.IsWindows());
        }
        catch (InvalidOperationException exception)
        {
            error.WriteLine("Signing certificate configuration is invalid: " + exception.Message);
            return Task.FromResult(2);
        }

        if (!Enum.TryParse(configured.StoreLocation, ignoreCase: true, out StoreLocation storeLocation))
        {
            error.WriteLine("Signing certificate store location is invalid.");
            return Task.FromResult(2);
        }

        using var store = new X509Store(configured.StoreName, storeLocation);
        try
        {
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        }
        catch (CryptographicException)
        {
            error.WriteLine("The configured certificate store could not be opened; verify access and store location.");
            return Task.FromResult(1);
        }

        using var licenseCertificate = WindowsCngCertificateLookup.TakeExactlyOne(
            store.Certificates,
            configured.ThumbprintNormalised(configured.LicenseKey));
        using var provisioningCertificate = WindowsCngCertificateLookup.TakeExactlyOne(
            store.Certificates,
            configured.ThumbprintNormalised(configured.ProvisioningKey));
        // The operational-command certificate is exported too whenever it is configured, so one
        // command can enrol every purpose trust store (license, provisioning and Lock/Unlock).
        using var operationalCertificate = configured.OperationalCommandKey is null
            ? null
            : WindowsCngCertificateLookup.TakeExactlyOne(
                store.Certificates,
                configured.ThumbprintNormalised(configured.OperationalCommandKey));
        if (licenseCertificate is null || provisioningCertificate is null ||
            (configured.OperationalCommandKey is not null && operationalCertificate is null))
        {
            error.WriteLine("Exactly one certificate for each signing purpose must be present; nothing was exported.");
            return Task.FromResult(1);
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var (purpose, certificate) in new[]
                 {
                     ("license", licenseCertificate),
                     ("provisioning", provisioningCertificate),
                     ("operational-command", operationalCertificate)
                 })
        {
            if (certificate is null)
            {
                continue;
            }

            var structuralError = WindowsCngCertificatePolicy.ValidateStructural(certificate, now);
            var privateKeyError = WindowsCngCertificatePolicy.ValidatePrivateKey(
                certificate, requireMachineKey: storeLocation == StoreLocation.LocalMachine);
            if (structuralError is not null || privateKeyError is not null)
            {
                error.WriteLine(
                    $"The '{purpose}' certificate is not acceptable (structural={structuralError ?? "ok"}, privateKey={privateKeyError ?? "ok"}); nothing was exported.");
                return Task.FromResult(1);
            }
        }

        if (WindowsCngCertificatePolicy.HaveSamePublicKey(licenseCertificate, provisioningCertificate) ||
            (operationalCertificate is not null &&
             (WindowsCngCertificatePolicy.HaveSamePublicKey(licenseCertificate, operationalCertificate) ||
              WindowsCngCertificatePolicy.HaveSamePublicKey(provisioningCertificate, operationalCertificate))))
        {
            error.WriteLine("License, provisioning and operational-command certificates must use independent public keys; nothing was exported.");
            return Task.FromResult(1);
        }

        var exports = new List<object>(3)
        {
            CreateExport("license", configured.LicenseKey, licenseCertificate),
            CreateExport("provisioning", configured.ProvisioningKey, provisioningCertificate)
        };
        if (operationalCertificate is not null && configured.OperationalCommandKey is not null)
        {
            exports.Add(CreateExport("operational-command", configured.OperationalCommandKey, operationalCertificate));
        }

        output.WriteLine(JsonSerializer.Serialize(exports));
        output.WriteLine(
            "Enrol each keyId + publicKeySubjectPublicKeyInfoBase64 under Licensing:TrustedSigningKeys / ProvisioningSigningTrust:Keys / OperationalCommandSigningTrust:Keys (each purpose has its own trust store; never share entries). Private keys never leave the store.");
        return Task.FromResult(0);
    }
    /// <summary>
    /// Hardware-free provisioning: creates the two purpose-separated, non-exportable CNG Software
    /// KSP certificates and prints only public material plus the enrolment steps.
    /// </summary>
    private static int RunCreateSelfSigned(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        string? licenseKeyId = null;
        string? provisioningKeyId = null;
        string? operationalCommandKeyId = null;
        string? offlineRevocationKeyId = null;
        var storeLocation = "CurrentUser";
        var validDays = 1825;
        for (var index = 2; index < args.Count; index += 2)
        {
            var name = args[index].ToLowerInvariant();
            var hasValue = index + 1 < args.Count;
            switch (name)
            {
                case "--license-key-id" when hasValue:
                    licenseKeyId = args[index + 1];
                    break;
                case "--provisioning-key-id" when hasValue:
                    provisioningKeyId = args[index + 1];
                    break;
                case "--operational-command-key-id" when hasValue:
                    operationalCommandKeyId = args[index + 1];
                    break;
                case "--offline-revocation-key-id" when hasValue:
                    offlineRevocationKeyId = args[index + 1];
                    break;
                case "--store-location" when hasValue:
                    storeLocation = args[index + 1];
                    break;
                case "--valid-days" when hasValue && int.TryParse(args[index + 1], out var days):
                    validDays = days;
                    break;
                default:
                    error.WriteLine($"Unknown or incomplete argument '{args[index]}'.");
                    return 2;
            }
        }

        var outcome = WindowsCngSigningCertificateCreation.Run(
            licenseKeyId,
            provisioningKeyId,
            storeLocation,
            validDays,
            output,
            operationalCommandKeyId,
            offlineRevocationKeyId);
        if (outcome.ErrorMessage is not null)
        {
            error.WriteLine(outcome.ErrorMessage);
        }

        return outcome.ExitCode;
    }

    private static object CreateExport(
        string purpose,
        WindowsCngSigningKeyOptions key,
        X509Certificate2 certificate)
    {
        using var publicKey = certificate.GetECDsaPublicKey()
            ?? throw new InvalidOperationException("The selected certificate has no ECDSA public key.");
        return new
        {
            purpose,
            keyId = key.KeyId,
            thumbprint = certificate.Thumbprint,
            subject = certificate.Subject,
            notAfterUtc = certificate.NotAfter.ToUniversalTime().ToString("O"),
            publicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(
                publicKey.ExportSubjectPublicKeyInfo())
        };
    }

}
