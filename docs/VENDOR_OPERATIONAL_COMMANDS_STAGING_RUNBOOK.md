# Vendor Operational Command — Staging & Activation Runbook (Issue #982)

This runbook is the operator procedure for the two-host, two-database staging acceptance and the
controlled production activation of the Vendor → Customer → Lock/Unlock → signed ACK → Vendor intake
lifecycle (D-026 / D-098 / D-099 / D-131 / D-134). It is **readiness + controlled activation only**
— it never issues a command against a real production customer installation and never turns on a
default-on switch.

**Hard constraints (do not violate):**
- No production customer installation is targeted in staging. Use a dedicated test installation + company.
- No production key, private key, or credential is ever written to the repository, an issue, a PR, a
  config file committed to source control, or a log. Key ceremonies happen on secure, out-of-band hosts.
- No Development bypass, no unsigned command/ACK path, no broad trust key, no destructive `Down` on a
  populated database.

---

## A. Prerequisites (both hosts)

1. **Backups & restore rehearsal** — take verified backups of the two disposable staging databases
   (Vendor SQL, Customer SQL). Confirm a restore succeeds before any migration.
2. **Independent identities** — a dedicated staging `InstallationId` + `CustomerReference` on the
   Customer, and a dedicated Vendor `Customer` + `Installation` record pointing at that pair.
3. **Independent test keys** — generate Vendor operational-command signing key, Customer ACK signing
   key, and the matching public trust entries. Never reuse production key ids.

---

## B. Key ceremony (out of band, no private material in repo)

### B.1 Vendor operational-command signing key
- Production/Staging: generate the key inside the HSM/PKCS#11 token (or Windows CNG KSP for the
  Windows host). Record only the **public** `SubjectPublicKeyInfo` (Base64) for `OperationalCommandSigningTrust:Keys`.
- Development: PR #965 (D-144) provides a SoftHSM2/PKCS#11 Development signer; configure
  `Pkcs11SigningOptions.OperationalCommandKey` with a Development key id. The public key still lands in
  `OperationalCommandSigningTrust:Keys`.
- **Rotation / revocation:** add a new `KeyId` to the trust array (overlap window) and set `Revoked = true`
  on the retired id; the Vendor host rejects issuance with an untrusted/revoked key.

### B.2 Customer command-verification trust
- Add the Vendor public command key to the **Customer** `Provisioning:TrustedVendorCommandKeys:<keyId>`
  (Base64 SPKI). To revoke, add `Provisioning:RevokedVendorCommandKeys:<keyId> = true` (the public key may
  stay for audit of already-signed commands).

### B.3 Customer ACK self-sign/verify key
- Generate the Customer ACK key (TPM-anchored CNG per D-142, or the configured provider). Add its public
  key to the Customer `Provisioning:TrustedAcknowledgementKeys:<keyId>`.

### B.4 Vendor trust of Customer ACK — exact pair binding
- Add the Customer ACK public key to the **Vendor** `ProvisioningAcknowledgementTrust:Keys` with
  `AllowedInstallations: [{ CustomerReference, InstallationCode }]` set to the exact staging pair.
  No wildcard, no independent customer/installation lists (cross-pair trust is rejected with
  `acknowledgement_key_scope_mismatch`).

---

## C. Controlled enablement order (Customer switches)

1. Deploy Customer with `Provisioning:VendorCommands:Enabled = true`, `ExecuteCommands = false`.
2. Issue a **test Lock** from Vendor; confirm the Customer stores it as `Validated`
   (`GET /api/v1/licensing/vendor-commands/status` shows `Applied = false`, no lock effect).
3. Confirm signature/trust/installation binding + replay/sequence/expiry rejections (negative tests).
4. Only then set `Provisioning:VendorCommands:ExecuteCommands = true` and restart the Customer host.
5. Re-issue the test Lock; confirm `Applied = true`, the installation/company is locked, reads stay open
   (Dedicated), and Cloud login is blocked while the recovery sign-in route stays open (D-098).
6. Issue the matching Unlock; confirm the lock clears and access is restored.

---

## D. Online path

- Vendor issues → signs with `IOperationalCommandSigningProvider` → self-verifies against
  `OperationalCommandSigningTrust:Keys` → persists `VendorOperationalCommands` (`Issued`).
- Customer `POST /api/v1/licensing/vendor-commands/apply` (anti-forgery, consumer enabled) → verifies
  canonical signature + trust + `InstallationId`/`CustomerReference`/`CompanyReference` binding →
  enforces sequence/nonce/expiry → executes real effect (if `ExecuteCommands`) → stores `Applied` +
  signed ACK v2 (self-verified against `Provisioning:TrustedAcknowledgementKeys`).
- Vendor `POST /api/vendor/operational-commands/{id}/acknowledgement` (anonymous, signature-authenticated,
  rate-limited) → verifies ACK signature + `ProvisioningAcknowledgementTrust:Keys` exact pair →
  transitions command to `Applied`/`Failed`; duplicate ACK is idempotent (200, `replayed=true`);
  conflicting ACK is `409 acknowledgement_conflict`.

## E. Offline / air-gapped path

- Vendor **export** of the signed command envelope (offline delivery file) — integrity-checked, never
  claimed `Applied` on the Customer side.
- Customer applies the same envelope through the `apply` endpoint (file delivered out of band).
- Vendor **operator import** of a Customer ACK: `POST /api/vendor/operational-commands/{id}/acknowledgement/import`
  (operator permission `vendor.operational-commands.issue` + anti-forgery). It calls the **same**
  `VendorOperationalCommandAcknowledgementService.ProcessAsync` as the online path, so verification,
  pair-binding, replay and idempotency are identical.
- Both paths share one transactional processor → no divergence between online and offline verification.

---

## F. Recovery & rollback (safe)

- **Infrastructure recovery sign-in (D-098):** `GET/POST /Account/Login?ReturnUrl=/licensing/operational-commands`
  passes the license/runtime gate even while locked; `Login.cshtml.cs` refuses every **non-Infrastructure**
  account while the installation is operationally locked (returns 403). A locked installation cannot be
  entered by a normal user; only the Infrastructure operator reaches the recovery surface.
- **Cloud behavior (D-098):** normal operations blocked, renewal/recovery routes stay reachable.
- **Unlock:** only a valid, signed, higher-sequence command with correct scope clears the lock; it never
  affects other companies.
- **Disable (safe, no data loss):** set `ExecuteCommands = false` (effects stop, data intact) then
  `Enabled = false` (consumer refuses all, data intact). No `Down` needed to deactivate.
- **Migration rollback limitation:** the Vendor ACK migration `20261204150000` and Customer ACK migration
  `20261204160000` `Down()` methods drop ACK envelope/digest columns and (Vendor) CHECK constraints. On a
  **populated** database this destroys signed-ACK evidence. **Never run `Down` on a populated DB.** To roll
  back: export the ACK/audit evidence, restore from the pre-migration backup, and re-apply only after
  evidence is preserved.
- **Transaction failure:** if the effect hook throws (transient), the Customer row is `Failed`, the signed
  `Failed` ACK is returned, the Vendor records `Failed`; re-delivery of the same envelope retries and, on
  success, records `Applied`. Database and operational state never become inconsistent.

---

## G. Restart / expiry / replay verification

- **Restart persistence:** the lock state is derived entirely from `Applied` rows in
  `VendorOperationalCommandInbox` (`CustomerOperationalControlStateService`), so it survives a process
  restart with no extra state.
- **Expiry before effect:** the consumer re-evaluates `ExpiresAtUtc` inside the decision transaction,
  *before* recording/executing, so an expired command never takes effect.
- **Replay:** command id (idempotency), nonce (replay) and per-installation monotonic sequence are enforced
  with `SERIALIZABLE` + a transaction-owned application lock; a delivery that loses the race is answered
  from the stored row, never recorded twice.

---

## H. Error tracing & audit

- Every command carries a hash-chained audit trail (`VendorOperationalCommandHistories`,
  `VendorOperationalCommandAuditEvents` on Vendor; `VendorOperationalCommandInbox` audit on Customer).
- Vendor audit viewer: `GET /api/vendor/operational-commands/{id}/audit` (read permission).
- Signature failures, trust/scope mismatches, and conflicting ACKs are recorded as **rejected-ACK audit
  events** before any state mutation.
- Negative authorization outcomes use stable, non-sensitive codes (`signature_invalid`,
  `acknowledgement_key_untrusted`, `acknowledgement_key_scope_mismatch`, `acknowledgement_conflict`,
  `binding_mismatch`, `expired`, `replay_detected`, `sequence_invalid`).

---

## I. Production readiness (owner-gated)

Production activation is **Not Run** from this task. It requires, on the target environment, with owner
approval and a completed key ceremony:
1. Vendor HSM/PKCS#11 operational-command key provisioned; public trust deployed to `OperationalCommandSigningTrust:Keys`.
2. Customer `Provisioning:TrustedVendorCommandKeys:<keyId>` + `Provisioning:TrustedAcknowledgementKeys:<keyId>` deployed.
3. Vendor `ProvisioningAcknowledgementTrust:Keys` with the exact production `(CustomerReference, InstallationCode)` pairs.
4. Customer `Provisioning:InstallationId` / `CustomerReference` confirmed; switches enabled in the order of §C.
5. Backup/restore rehearsal + signed-ACK evidence export procedure confirmed for the production DB.
6. No secret/key in repo/issue/PR/log; all keys supplied via secure deployment configuration only.
