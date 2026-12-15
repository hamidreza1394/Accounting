# Vendor Operational Command — Configuration Matrix (Issue #982)

> Source of truth: extracted directly from code, DI registration, Options classes and startup
> validation. **No setting name is guessed.** Every entry cites the file that consumes it.
> All keys are fail-closed by default: an absent or malformed key set blocks the relevant
> operation rather than weakening it.

## 1. Customer (Server) — control channel switches

| Setting | Type / Default | Consumed at | Meaning | Environments | Dependency | Absent / malformed |
|---|---|---|---|---|---|---|
| `Provisioning:VendorCommands:Enabled` | `bool`, default **`false`** | `Server/Infrastructure/VendorCommands/VendorOperationalCommandConsumerOptions.cs` (`SectionName = "Provisioning:VendorCommands"`); read in `Server/Program.cs` (options binding) and both gate middlewares | Master opt-in of the Vendor operational-command **consumer**. When `false`, the online apply endpoint answers **503** and the consumer refuses every envelope *before* reading/verifying/storing it. No data is ever written by the channel. | Any, off by default everywhere | None | Off (safe). Channel unreachable. |
| `Provisioning:VendorCommands:ExecuteCommands` | `bool`, default **`false`** | same `VendorOperationalCommandConsumerOptions` | Stage 2/3 opt-in: only when `true` does an accepted command execute its real lock/unlock effect (atomically, inside the decision transaction) and produce a signed ACK v2. Per **D-134**, the default `false` preserves **record-only (`Validated`)** behavior — a command is stored but never locks anything. | Any, off by default | Requires `Enabled = true` to have any effect | Off → commands recorded as `Validated`, no lock, no ACK. |

**Safe enablement order (both Customer switches):** set `Enabled = true` **first**, validate signature/trust/installation
binding + `Applied` state appears in `GET /api/v1/licensing/vendor-commands/status`, **then** set
`ExecuteCommands = true`. Fail-closed before trust/schema readiness: with `Enabled = false` the endpoint returns 503;
with `Enabled = true, ExecuteCommands = false` the gate middlewares skip lock enforcement.

> Note: `Server/appsettings.json` and `appsettings.Development.json` do **not** contain `Provisioning:VendorCommands`,
> so both keys take their C# defaults (`false`, `false`). No production flag is default-on.

## 2. Customer (Server) — trust stores (public keys only, no private material)

| Setting | Type / Default | Consumed at | Meaning | Environments | Behavior on absent / malformed |
|---|---|---|---|---|---|
| `Provisioning:TrustedVendorCommandKeys:<keyId>` | `string` = Base64 **SubjectPublicKeyInfo** of an **ECDSA P-256** key | `Server/Infrastructure/VendorCommands/CustomerVendorCommandTrustStore.cs` (`SectionPath = "Provisioning:TrustedVendorCommandKeys"`) | Public key for **verifying Vendor command signatures**. Deliberately separate from provisioning-package keys. `<keyId>` is an untrusted lookup hint, never key material. | Any that receives commands | Empty set → every command rejected (`TrustedKeyInvalid`). Malformed Base64/key → trust store returns nothing for that id (fail-closed). |
| `Provisioning:RevokedVendorCommandKeys:<keyId>` | `string` = `"true"` | same file (`RevokedSectionPath = "Provisioning:RevokedVendorCommandKeys"`) | Explicit revocation. A key may stay configured (for audit of already-signed commands) but is no longer trusted. A malformed flag value is treated as **revoked** (fail-closed). | Any | Absent → not revoked. Malformed → treated as revoked. |
| `Provisioning:TrustedAcknowledgementKeys:<keyId>` | `string` = Base64 SPKI ECDSA P-256 | `Server/Infrastructure/Provisioning/CustomerProvisioningAcknowledgementTrustStore.cs` (`SectionPath = "Provisioning:TrustedAcknowledgementKeys"`) | Public key the Customer uses to **self-verify its own ACK v2** before storing/returning it (proves the local signer produced a verifiable receipt). | Any that emits ACKs | Empty → `CustomerVendorCommandAcknowledgementSigner` omits the ACK (returns `null`), so no unverifiable receipt is persisted. |
| `Provisioning:RevokedAcknowledgementKeys:<keyId>` | `string` = `"true"` | same file (`RevokedSectionPath = "Provisioning:RevokedAcknowledgementKeys"`) | Revocation of the Customer ACK self-verify key. Malformed → treated as revoked. | Any | Absent → not revoked. |

**Binding settings (installation identity) used by the verifier:**

| Setting | Type / Default | Consumed at | Meaning |
|---|---|---|---|
| `Provisioning:InstallationId` | `string` (required, non-empty, trimmed) | `Server/Infrastructure/Provisioning/CustomerProvisioningSettings` + `CustomerVendorCommandVerifier` + `CustomerOperationalControlStateService` | The current installation identity. A command whose signed `InstallationId` does not match ordinally is rejected (`BindingMismatch`). An empty/whitespace id → control state reports *not locked* and the consumer refuses. |
| `Provisioning:CustomerReference` | `string` | `CustomerProvisioningSettings` + `CustomerVendorCommandVerifier` | Expected signed customer reference. If `AllowAnyCustomerReference` is `false` (default), a non-matching signed `CustomerReference` is `BindingMismatch`. |
| `Provisioning:AllowAnyCustomerReference` | `bool`, default `false` | `CustomerVendorCommandVerifier` | When `true`, the customer-reference equality check is relaxed (multi-tenant test/ops use only). Default `false` enforces exact binding. |

## 3. Vendor (Vendor.Host) — signing + trust stores

| Setting | Type / Default | Consumed at | Meaning | Environments | Behavior on absent / malformed |
|---|---|---|---|---|---|
| `OperationalCommandSigningTrust:Keys` | array of `{ KeyId, PublicKeySubjectPublicKeyInfoBase64, Revoked }` | `Vendor/Vendor.Host/Signing/OperationalCommandSigningProvider.cs` (`OperationalCommandSigningTrustStore`); registered in `Vendor/Vendor.Host/Program.cs` | Independent **public** trust for Vendor self-verification of issued command envelopes *before persistence and before offline export*. `KeyId` must match `^[a-z0-9][a-z0-9-]{0,49}-v[1-9][0-9]*$`; key must be ECDSA P-256, ≤1024 bytes. | Any that issues/exports commands | Empty → issuance/export blocked (fail-closed). **Malformed or duplicate key id, or bad key encoding → host fails to start.** |
| `ProvisioningAcknowledgementTrust:Keys` | array of `{ KeyId, PublicKeySubjectPublicKeyInfoBase64, Revoked, AllowedInstallations:[{ CustomerReference, InstallationCode }] }` | `Vendor/Vendor.Host/Signing/ProvisioningAcknowledgementTrustStore.cs`; registered in `Vendor/Vendor.Host/Program.cs` | Trust for **Customer ACK intake**, bound strictly to the exact `(CustomerReference, InstallationCode)` pair. Empty `AllowedInstallations` fails closed (no wildcards, no independent customer/installation lists). | Any that intakes ACKs | Empty key set → all ACKs rejected. A key trusted for the wrong pair → `acknowledgement_key_scope_mismatch` (403). Malformed → host fails to start. |

### Vendor operational-command signing provider (private key — never in config)

The private signer is **not** configured by a config secret. It is selected at startup from infrastructure:

| Provider | Selection | Config that references it | Key material location |
|---|---|---|---|
| `Pkcs11OperationalCommandSigningProvider` | Default when Development signing subsystem is active (PR #965, D-144) | `Pkcs11SigningOptions.OperationalCommandKey` (`Vendor/Vendor.Host/Signing/Pkcs11SigningProvider.cs`) | PKCS#11 token (SoftHSM2 in Development/Staging, HSM in Production) |
| `WindowsCngOperationalCommandSigningProvider` | Windows-only, opt-in when `Signing:CertificateStore:OperationalCommandKey:KeyId` is set | `WindowsCngSigningOptions` (`Vendor/Vendor.Host/Signing/WindowsCngSigningProviders.cs`) | Windows CNG KSP, non-exportable MachineKey |
| `UnavailableOperationalCommandSigningProvider` | Fail-closed fallback otherwise | `Vendor/Vendor.Host/Signing/OperationalCommandSigningProvider.cs` | n/a — returns `Unavailable()`; issuance is refused with `operational_command_signing_unavailable` |

> **Boundary independence (per Issue #982 / D-131 / D-134):** the five signing boundaries each keep their
> own key id + public trust and are never conflated:
> 1. Vendor **operational command** signing (`IOperationalCommandSigningProvider`) + `OperationalCommandSigningTrust:Keys`
> 2. Customer trust of Vendor command keys (`Provisioning:TrustedVendorCommandKeys:<keyId>`)
> 3. Customer **ACK** self-sign/verify (`Provisioning:TrustedAcknowledgementKeys:<keyId>`)
> 4. Vendor trust of Customer ACK (`ProvisioningAcknowledgementTrust:Keys`)
> 5. Central **License/Provisioning** signer (Issue #236 / D-107) — separate `ILicenseSigningProvider` / `IProvisioningSigningProvider`
>
> No HSM/KMS requirement is imposed on the operational-command engine beyond what the existing,
> already-configured signing provider supplies (D-144 / Windows CNG). Do **not** create a second
> lock engine or a duplicate trust/signing provider.

## 4. Fail-closed guarantees (cross-reference)

- No command is unsigned or signed by an invalid key: the signer is fail-closed (`UnavailableOperationalCommandSigningProvider`); the envelope factory rejects non-P-256 / 64-byte / wrong-algorithm signatures. `VendorOperationalCommandUnitTests` + `VendorOperationalCommandSqlServerIntegrationTests` assert `operational_command_signing_unavailable`.
- Download / "delivered" is never treated as `Applied`: `Applied` is set only after real execution inside the decision transaction; the Vendor status stays `Issued` until a verified ACK arrives.
- Operator permission: issuance endpoints require `vendor.operational-commands.issue`; read requires `vendor.operational-commands.read`. `VendorOperationalCommandSqlServerIntegrationTests` asserts 403 without the permission.
- Replay / sequence / expiry / nonce / digest / idempotency: enforced in `VendorOperationalCommandConsumer` (Customer) and `VendorOperationalCommandAcknowledgementService` (Vendor) — see the gap-assessment handoff for the 30-scenario mapping.
