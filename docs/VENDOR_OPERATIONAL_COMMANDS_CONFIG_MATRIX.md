# Vendor Operational Command — Configuration Matrix (Issue #982)

> Source of truth: the options classes, DI registrations, validators and endpoint consumers in the
> current repository. No setting name is inferred from Issue #982. A missing secret/public key never
> enables signing or trust. All production switches remain **off by default**.

## 1. Customer (Server) — consumer and execution switches

| Setting | Type / Default | Consumed at | Meaning | Environments | Missing / invalid |
|---|---|---|---|---|---|
| `Provisioning:VendorCommands:Enabled` | `bool`, default **`false`** | `Server/Infrastructure/VendorCommands/VendorOperationalCommandConsumer.cs` (`SectionName`); bound in `Server/Program.cs`; read in both runtime-gate middlewares | Enables the Vendor-command consumer. When false, `POST /api/v1/licensing/vendor-commands/apply` returns **503** before any command is verified or stored. | Explicitly enabled only on a prepared test/staging installation; production owner-gated | Missing → false. An unprepared installation cannot be reached through this command channel. |
| `Provisioning:VendorCommands:ExecuteCommands` | `bool`, default **`false`** | same options; `LicenseRuntimeGateMiddleware` | Enables real Lock/Unlock execution and ACK v2 production. With `Enabled=true, ExecuteCommands=false`, accepted envelopes are recorded `Validated` only (D-134); no lock effect or ACK is produced. The runtime lock middlewares also enforce only when **both** switches are true. | Explicitly enabled on a test/staging installation only after signer/trust/binding/readiness checks; production owner-gated | Missing → false. No command is executed. If turned false while an `Applied` lock exists, runtime enforcement is disabled and writes reopen even though the applied inbox row remains. See safe deactivation below. |

**Preconditions before enabling execution:** schema migrated; exact Vendor command SPKI trusted on Customer;
`Provisioning:InstallationId` and expected `CustomerReference` verified; Customer ACK signer available and
self-verification key trusted; Vendor trusts that ACK key for the exact installation pair; backups verified.

**Safe enablement order:**
1. Deploy trust, identity and ACK signing configuration while both command switches remain false.
2. Set `Provisioning:VendorCommands:Enabled = true`, keep `ExecuteCommands = false`; send a signed staging
   command and verify the installation/customer/company binding and `state=Validated`, with no lock effect or
   ACK. Confirm `applied=false` in the `POST /api/v1/licensing/vendor-commands/apply` response; the status
   endpoint exposes the command `State` (not an `Applied` field).
3. In record-only mode, a named `LicenseId` is **not checked against `InstalledLicenses`**. `Validated` does
   not prove that the license is installed or that its sequence meets `LicenseSequence`; it proves only the
   other consumer checks performed in this mode. A record-only command is **not promoted by replay** after
   execution is enabled. Supersede/expire the smoke-test command and issue a **new, higher-sequence** command.
4. Set `Provisioning:VendorCommands:ExecuteCommands = true`; for a license-bound smoke command, include the
   intended `LicenseId` and (if required) `LicenseSequence`. Before applying it, the consumer checks that the
   exact license is installed for the installation as a `Current` row and that its sequence is sufficient. Verify the command
   reaches `Applied`, the expected runtime gate behavior occurs, and a signed ACK is accepted by Vendor.

Both settings default to false and are absent from the repository's `Server/appsettings.json` and
`appsettings.Development.json`.

## 2. Customer (Server) — trust stores (public keys only)

| Setting | Type / Default | Consumed at | Meaning | Missing / invalid |
|---|---|---|---|---|
| `Provisioning:TrustedVendorCommandKeys:<keyId>` | Base64 ECDSA P-256 **SubjectPublicKeyInfo** | `Server/Infrastructure/VendorCommands/CustomerVendorCommandTrustStore.cs` (`SectionPath`) | Public key for verifying signed Vendor command bytes. Separate from provisioning-package trust. `<keyId>` is only an untrusted lookup hint; the envelope never supplies trusted key material. | Empty/missing key → command rejected as untrusted. Malformed key encoding/material → no key returned; fail-closed. |
| `Provisioning:RevokedVendorCommandKeys:<keyId>` | Boolean text; set to `true` to revoke; absent by default | same file (`RevokedSectionPath`) | Revocation for Vendor operational-command keys. The public key may remain configured for audit/history, but revoked keys no longer authorize commands. | Absent → not revoked. Malformed flag → treated as revoked. |
| `Provisioning:TrustedAcknowledgementKeys:<keyId>` | Base64 ECDSA P-256 SPKI | `Server/Infrastructure/Provisioning/CustomerProvisioningAcknowledgementTrustStore.cs` (`SectionPath`) | Local public key used to self-verify the Customer's ACK v2 immediately after signing and before storing/returning it. | Missing key → signer self-verification fails and ACK is omitted; no unverifiable ACK is persisted. |
| `Provisioning:RevokedAcknowledgementKeys:<keyId>` | Boolean text; set to `true` to revoke; absent by default | same file (`RevokedSectionPath`) | Revokes the Customer's ACK self-verification key. Independent from Vendor-command trust. | Absent → not revoked. Malformed flag → treated as revoked. |

These customer trust-store sections are scalar values keyed by `<keyId>` (for example, an environment
variable key uses the literal key-id suffix). They are **not** the Vendor-side `...:Keys` arrays below.

## 3. Customer (Server) — ACK signing provider and installation binding

| Setting | Type / Default | Consumed at | Meaning | Missing / invalid |
|---|---|---|---|---|
| `Provisioning:CustomerAcknowledgementSigning:Enabled` | `bool`, default **`false`** | `WindowsCngCustomerAcknowledgementSigningOptions`; `Server/Program.cs` registers the CNG provider only on Windows when true | Enables the existing Windows CNG Customer ACK signer. This is separate from the two Vendor-command feature switches. | Missing/false or non-Windows → `UnavailableCustomerProvisioningAcknowledgementSigningProvider`; an ACK is omitted. Invalid key/provider → signing fails closed. |
| `Provisioning:CustomerAcknowledgementSigning:ProviderName` | string; default `Microsoft Platform Crypto Provider` | same options / `WindowsCngCustomerAcknowledgementKeyProvisioner` | Allowed Windows KSP is the TPM provider or `Microsoft Software Key Storage Provider`; choose only a provider approved for the target environment. | Unsupported provider → key ceremony/signing fails closed. |
| `Provisioning:CustomerAcknowledgementSigning:KeyVersion` | `int`, default **`1`** | same options; key name/KeyId derivation | Version used to derive `Faranou.CustomerAck.<InstallationId>.vN` and `customer-ack-<InstallationId>-vN`. Rotation increments the version; existing keys are never overwritten. | Less than 1 → rejected. |
| `Provisioning:CustomerAcknowledgementSigning:MachineKey` | `bool`, default **`true`** | same options; CNG open/create options | Selects a machine-scoped key. Production key material must be generated and opened by the intended Windows service identity. | Missing → true. ACL/KSP failure → signer unavailable. |

The existing one-time operator command is `Server.exe --provisioning-ack-key create` on Windows. It uses
`Provisioning:InstallationId` and the options above, generates a non-exportable P-256 key, and prints only
public metadata/SPKI. It does **not** enable signing. Register the public key locally under
`Provisioning:TrustedAcknowledgementKeys:<keyId>` and at Vendor under `ProvisioningAcknowledgementTrust:Keys`
before setting `Enabled=true`.
With the Software KSP the command also requires `--confirm-software-provider-risk` (exit code 3 without it).

| Binding setting | Type / Default | Consumed at | Meaning / absent behavior |
|---|---|---|---|
| `Provisioning:InstallationId` | string, default empty; must be non-empty, trimmed, ≤128 chars, no control characters for command consumption | `CustomerVendorCommandVerifier`, `CustomerOperationalControlStateService`, and ACK key derivation | Exact ordinal installation binding. Missing/invalid → consumer refuses; control service reports no lock for an undefined installation. For the Windows ACK key ceremony, the narrower key-name contract is 8–103 ASCII letters/digits/`._-`. |
| `Provisioning:CustomerReference` | string, default empty | `CustomerVendorCommandVerifier` | Expected signed CustomerReference. With `AllowAnyCustomerReference=false`, the signed value must match ordinally. A missing/wrong value fails binding. |
| `Provisioning:AllowAnyCustomerReference` | `bool`, default **`false`** | same settings / verifier | Relaxes only the CustomerReference equality check for supported shared-installation scenarios. Keep false for a dedicated customer installation; do not enable as a workaround for a mismatch. |
| `Provisioning:CustomerBoundaryId` | `Guid`, default `Guid.Empty` | provisioning package/apply flow; **not** a direct Vendor-command verifier input | Vendor command company binding resolves the signed `CompanyReference` through the existing signed `CompanySetupRecords` mapping. Do not invent a separate CompanyReference setting or trust a request-body company id. |

## 4. Vendor (Vendor.Host) — public self-trust and Customer ACK trust

| Setting | Type / Default | Consumed at | Meaning | Missing / invalid |
|---|---|---|---|---|
| `OperationalCommandSigningTrust:Keys` | array of `{ KeyId, PublicKeySubjectPublicKeyInfoBase64, Revoked }`; default empty | `Vendor/Vendor.Host/Signing/OperationalCommandSigningProvider.cs` (`OperationalCommandSigningTrustStore`), registered in `Vendor/Vendor.Host/Program.cs` | Independent public trust used to verify each newly signed operational-command envelope **before persistence and before offline export**. KeyId pattern `^[a-z0-9][a-z0-9-]{0,49}-v[1-9][0-9]*$`; ECDSA P-256 SPKI ≤1024 bytes. | Empty → issuance/export cannot be verified and fails closed. Invalid/duplicate KeyId or bad public key → trust-store construction throws when its lazy DI registration is first resolved; the host does not necessarily fail at process start. `Revoked=true` → signer key not trusted. |
| `ProvisioningAcknowledgementTrust:Keys` | array of `{ KeyId, PublicKeySubjectPublicKeyInfoBase64, Revoked, AllowedInstallations:[{ CustomerReference, InstallationCode }] }`; default empty | `Vendor/Vendor.Host/Signing/ProvisioningAcknowledgementTrustStore.cs`, registered in `Vendor/Vendor.Host/Program.cs` | Trust for Customer ACK intake. Each key is authorized only for exact `(CustomerReference, InstallationCode)` pairs; there are no wildcards or independent lists. The trust store is a process-lifetime singleton snapshot. | Empty top-level trust set or empty `AllowedInstallations` → all ACKs rejected for that key. Duplicate/invalid KeyId, malformed key, invalid/duplicate installation pair → trust-store construction throws when first resolved; this singleton registration is lazy, so this is not guaranteed to fail at process start. `Revoked=true` → key not trusted. **Restart Vendor after every trust or revocation change** so the running process loads the intended trust set. |

Public keys, key ids, revocation flags and scopes are deployment configuration; **private keys and HSM PINs are not**.
The Vendor ACK trust store is constructed once per process. Restart Vendor after adding a new ACK key and before
selecting that Customer key version; then verify self-signature and Vendor intake for the exact pair. Retain the
old key until outstanding ACKs are reconciled. After revoking the old key, restart Vendor again before treating
it as revoked by the running service. Revoke only after the evidence and rotation window are complete.

## 5. Vendor — operational-command signer selection (separate key from central License/Provisioning)

The default DI registration is `UnavailableOperationalCommandSigningProvider`; it returns unavailable and
issuance fails with `operational_command_signing_unavailable`. A provider replaces that fallback only when
its top-level provider is enabled **and** an operational-command `KeyId` is configured.

| Provider / selection setting | Relevant options | Key material | Absent / failure behavior |
|---|---|---|---|
| `Signing:Pkcs11:Enabled` (`bool`, default `false`) | `Signing:Pkcs11:OperationalCommandKey:KeyId` binds `Pkcs11SigningOptions.OperationalCommandKey` (`Pkcs11SigningProvider.cs`). The key id must be distinct from License, Provisioning and OfflineRevocation key ids. Other token options include `ModulePath`, `TokenLabel`, `AssuranceLevel`, and `UserPin`. | Dedicated PKCS#11 private-key object in the configured token; PIN/token configuration belongs in the deployment secret store, never Git. | Provider remains unavailable unless PKCS#11 is enabled and the operational-command key id is non-empty. Invalid options, missing key/token, or signer failure fail closed. |
| `Signing:CertificateStore:Enabled` (`bool`, default `false`; mutually exclusive with PKCS#11) | `Signing:CertificateStore:OperationalCommandKey:KeyId` and `Signing:CertificateStore:OperationalCommandKey:Thumbprint` bind `WindowsCngSigningOptions.OperationalCommandKey`. `AssuranceLevel` must be `SoftwareProtected`; `StoreName` defaults to `My`; production requires `StoreLocation=LocalMachine`. | Dedicated certificate/private key in the Windows certificate store/CNG KSP; separate KeyId and certificate thumbprint from central License/Provisioning keys. | CNG is Windows-only. Missing op key leaves operational signing unavailable even if central CNG signing is enabled. Non-Windows, invalid certificate, KSP/ACL failure or audit failure fails closed. |
| `DevelopmentSigning:Enabled` (`bool`, default `false`; honored only in Development) | Existing automatic bootstrap provisions central `license`, `provisioning`, and `offline-revocation` keys. It does **not** generate/register an operational-command key. | Development-only SoftHSM2 infrastructure for those three purposes. | Do **not** treat the Development bootstrap as an operational-command signer. The operational-command provider remains unavailable unless a separate dedicated key is explicitly configured through the existing PKCS#11 or Windows CNG provider. |
| Fallback | `UnavailableOperationalCommandSigningProvider` | None | Always selected when no supported provider is explicitly configured; issuance refuses. |

**Boundary independence (D-131 / D-134; Issue #236 / D-107 remain separate):**
1. Vendor operational-command signer (`IOperationalCommandSigningProvider`) + Vendor self-trust
   `OperationalCommandSigningTrust:Keys`.
2. Customer trust of Vendor command keys (`Provisioning:TrustedVendorCommandKeys:<keyId>`).
3. Customer ACK signing and self-verification (`Provisioning:CustomerAcknowledgementSigning:*` +
   `Provisioning:TrustedAcknowledgementKeys:<keyId>`).
4. Vendor trust of Customer ACKs (`ProvisioningAcknowledgementTrust:Keys`).
5. Central License/Provisioning signer (`ILicenseSigningProvider` / `IProvisioningSigningProvider`).

Do not reuse one purpose's private key or trust record for another. No new HSM/KMS mandate is introduced for
the operational-command engine beyond the already-supported, explicitly selected provider.

## 6. Safe rotation, revocation, disable and audit behavior

- **Vendor command key rotation:** add the new public key to Vendor `OperationalCommandSigningTrust:Keys` and
  Customer `Provisioning:TrustedVendorCommandKeys:<newKeyId>`; deploy the new provider key; verify an issued
  command. Keep the old public key until all commands it signed have expired/been reconciled, then revoke it in
  the trust stores. Do not remove signed command/audit evidence.
- **Customer ACK key rotation:** create a new version; add its public SPKI to Customer
  `Provisioning:TrustedAcknowledgementKeys:<newKeyId>` and Vendor `ProvisioningAcknowledgementTrust:Keys` with
  exact installation pairs. Restart Vendor to load the new trust entry before switching the Customer key
  version; verify self-signature and Vendor intake. Retain old trust until in-flight ACKs are reconciled, then
  revoke the old Vendor entry and restart Vendor again so revocation takes effect in the running process.
- **Routine feature deactivation:** first issue and confirm signed Unlock commands for all active scopes; verify
  Customer status is unlocked and Vendor has accepted the ACKs. Only then set `ExecuteCommands=false`, then
  `Enabled=false`. Leave database rows and audit/ACK evidence intact.
- **Emergency deactivation with an active lock:** setting either feature switch false also disables lock
  enforcement in both middlewares; a locked installation/company's writes reopen even though its `Applied`
  rows remain. This is an owner-approved emergency control with explicit audit/change approval—not a safe
  way to preserve a lock while stopping delivery. Restore trust/configuration and execute a signed Unlock, or
  follow the incident procedure.

## 7. Runtime guarantees (code cross-reference)

- `Validated` rows never govern lock state; `CustomerOperationalControlStateService` reads only `Applied` rows.
- The command envelope is authenticated on exact bytes; trust/revocation precede payload use; installation,
  customer and signed company mapping are bound before apply. Sequence, nonce, expiry, digest and idempotency
  are checked in the transactional consumer.
- A command is `Applied` only after effect commit; a Customer ACK v2 is self-verified before it is stored. A
  Vendor download/export/delivery mark does not mean `Applied`.
- Vendor issuance requires `vendor.operational-commands.issue` (plus existing MFA, CSRF, resource authorization
  and audit); reads use `vendor.operational-commands.read`.
- Vendor online M2M ACK intake and authenticated offline operator import share
  `VendorOperationalCommandAcknowledgementService.ProcessAsync`. For an optional command license binding,
  ACK v2 echoes the canonical GUID from the signed command's `licenseId`; Vendor compares that exact value
  to the command row. The Vendor-only display `LicenseNumber` is not part of the signed Customer contract.
