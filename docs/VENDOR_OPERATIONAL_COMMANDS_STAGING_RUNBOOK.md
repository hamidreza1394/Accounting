# Vendor Operational Command — Staging & Activation Runbook (Issue #982)

This runbook defines the one controlled two-host/two-database staging acceptance for the existing
Vendor → Customer → Lock/Unlock → signed ACK → Vendor intake lifecycle (D-026 / D-098 / D-099 / D-131 /
D-134). It does not rebuild Stages 1–7, target a real production customer, or enable any default-on
switch. This sandbox has no .NET 10 SDK, Windows host or independent SQL Server pair, so the real
staging run is **Not Run — Infrastructure unavailable**; use this runbook on owner-provided staging.

**Hard constraints:**
- Use only a disposable test Vendor SQL database, a disposable test Customer SQL database, and a dedicated
  staging installation/company. Never point at a real customer installation.
- Never put production secrets, private keys, PINs or credentials in Git, appsettings committed to Git,
  an Issue/PR, or logs. Generate keys on the secure target host/token and distribute **public SPKI only**.
- No unsigned path, Development bypass, broad trust entry, destructive database reset, or `Down` against a
  populated database.

## A. Pre-flight and schema

1. **Back up both staging databases** and perform a restore rehearsal. Record restore evidence and the
   pre-migration backup identifiers.
2. **Apply the current migration chain** to each staging host using the repository's normal EF migration
   deployment process; compare applied migrations with the deployed application SHA before enabling any
   switch. Customer migration files are under `Infrastructure/Persistence/Migrations`; Vendor migration
   files are under `Vendor/Vendor.Persistence/Migrations`.
3. In particular, verify the operational-command chain already in the repo:
   - Customer: `20261204070514_AddVendorOperationalCommandInbox` →
     `20261204120000_SeedTradeBusinessProfilePermissions` →
     `20261204160000_AddVendorOperationalCommandExecutionAndAck`.
   - Vendor: `20261204120000_VendorOperationalCommands` →
     `20261204150000_VendorOperationalCommandAcknowledgement` (then later unrelated migrations, if present).
4. Create a dedicated staging `CustomerReference`, `InstallationId`/Vendor `InstallationCode`, and a signed
   provisioning `CompanyReference` mapping for the test company. Confirm the Vendor target record and
   Customer `CompanySetupRecords` map the same company. Customer `CompanyReference` is not a setting to
   guess or hand-enter at the apply endpoint; it must resolve from the signed setup record.
5. Configure separate service identities, SQL permissions, secret-store access, network paths, and host
   allowlists for Vendor and Customer. The Vendor host must not receive Customer database credentials.

## B. Key ceremony (public trust distributed separately)

### B.1 Vendor command-signing key
- Select an existing supported provider only:
  - PKCS#11: enable `Signing:Pkcs11:Enabled`, provision a dedicated operational-command key object in the
    test token, and configure `Signing:Pkcs11:OperationalCommandKey:KeyId` (plus the existing validated
    token options). Keep the PIN in the deployment secret store.
  - Windows CNG: enable `Signing:CertificateStore:Enabled` and configure the distinct
    `Signing:CertificateStore:OperationalCommandKey:KeyId` and `...:Thumbprint` for a non-exportable
    certificate/private key in the intended certificate store.
- Configure the corresponding public key under Vendor `OperationalCommandSigningTrust:Keys` so the Vendor
  verifies its own signature before command persistence/export. Copy only Base64 SPKI.
- The automatic `DevelopmentSigning`/SoftHSM bootstrap creates `license`, `provisioning` and
  `offline-revocation` keys only; it does **not** create an operational-command key. Do not reuse one of
  those central keys or treat the Development bootstrap as an operational-command signer. If a dedicated
  provider/key is not available, leave the signer unavailable and stop before issuing.
- Rotation: deploy the new public trust and dedicated signer first; verify issuance; retain old public trust
  for in-flight commands; revoke the old key only after outstanding commands have expired or been reconciled.

### B.2 Customer trust of Vendor command key
- Add the Vendor command public key to Customer
  `Provisioning:TrustedVendorCommandKeys:<keyId>` (Base64 SPKI).
- Revocation uses `Provisioning:RevokedVendorCommandKeys:<keyId> = true`. Keep old public material only as
  needed for audit; a revoked key never authorizes a new apply.

### B.3 Customer ACK signing and local self-verification
- On the intended Windows Customer host, configure `Provisioning:InstallationId` and
  `Provisioning:CustomerAcknowledgementSigning:ProviderName`, `KeyVersion`, and `MachineKey` (the options
  default to TPM KSP, version 1, machine scope; `Enabled` remains false during key creation).
- Run the existing one-time command from the Customer executable directory/normal deployment environment:
  `Server.exe --provisioning-ack-key create`
  With the Microsoft Software Key Storage Provider add `--confirm-software-provider-risk`; without it the
  command creates nothing and exits with code 3.
  It creates a non-exportable ECDSA P-256 key and emits public metadata/SPKI only. Do not capture stdout in
  a public log. The private key remains in the selected Windows KSP.
- Add the returned public SPKI to Customer `Provisioning:TrustedAcknowledgementKeys:<keyId>` so the local
  ACK signer can self-verify. Do not set
  `Provisioning:CustomerAcknowledgementSigning:Enabled = true` until this trust entry is installed and the
  service identity can open the key. Non-Windows or disabled provider remains fail-closed/unavailable.

### B.4 Vendor trust of Customer ACK — exact installation pair
- Add that same Customer ACK public SPKI to Vendor `ProvisioningAcknowledgementTrust:Keys` with
  `AllowedInstallations: [{ CustomerReference: <staging reference>, InstallationCode: <staging code> }]`.
- No wildcard, partial pair, or test/production key reuse. A wrong pair is rejected as
  `acknowledgement_key_scope_mismatch`.
- For ACK-key rotation, add the new local self-trust and Vendor exact-pair trust, then restart Vendor so its
  process-lifetime trust-store snapshot includes the new key. Switch the Customer key version only after that
  restart, then verify self-signature and exact-pair Vendor intake with the new key. Keep old Vendor trust until
  in-flight ACKs are reconciled; after revoking the old Vendor entry, restart Vendor again before treating that
  key as revoked.

## C. Two-switch controlled activation

The signer and both directions of public trust must already be healthy before step 1. `ExecuteCommands`
controls both real execution and runtime lock enforcement; disabling either switch disables enforcement.

1. Deploy Customer with `Provisioning:VendorCommands:Enabled = true` and
   `Provisioning:VendorCommands:ExecuteCommands = false`.
2. Use the Vendor Operational Commands UI/API with an authorized operator (existing MFA, CSRF, resource
   authorization, permission and audit remain required) to issue a disposable staging Lock. Capture the
   `POST /api/v1/licensing/vendor-commands/apply` response and confirm `applied=false`; separately confirm
   `GET /api/v1/licensing/vendor-commands/status` lists that command with `state=Validated` and
   `hasSignedAcknowledgement=false`. The status response has no `applied` field. Verify there is no lock effect
   and no ACK.
   - Record-only validation does not check an optional command `LicenseId` against `InstalledLicenses` or
     its optional minimum `LicenseSequence`. If staging acceptance includes license binding, verify it only
     with the executed, license-bound smoke command after enabling `ExecuteCommands` (step 6).
3. Confirm negative cases on the disposable hosts: unknown/revoked key, wrong installation/customer/company
   binding, invalid signature, expired envelope, duplicate/lower sequence and nonce replay. Check stable error
   codes and verify refusals create no inbox/effect/ACK transition; inspect audit only for paths the implementation
   records (for example, accepted/applied commands and rejected Vendor ACK imports). No production target is involved.
4. The record-only smoke-test command remains `Validated` on replay: replay does **not** promote it to
   `Applied`. Supersede/expire it and plan the next command with a higher sequence.
5. Enable the Customer ACK signer only after its key exists, the local SPKI self-trust is installed, Vendor
   has the exact pair trust, and the service identity has the approved KSP key-use permission. The Customer
   host exposes no non-mutating operational-command ACK signer health/self-test endpoint; do not claim signer
   health from configuration alone.
6. Set `Provisioning:VendorCommands:ExecuteCommands = true` and restart the **disposable staging** Customer
   host. On an installation verified to be currently unlocked, issue a new higher-sequence signed **Unlock**
   (superseding any still-open record-only command). If this staging case verifies license binding, include the
   intended `LicenseId` and optional minimum `LicenseSequence` in that new command; `Applied=true` then confirms
   the execution path's installed-license and sequence checks passed — the binding is only against a `Current`
   `InstalledLicenses` row, and a `Superseded` row never authorizes execution. This is a real staging smoke command,
   not a passive probe: confirm `Applied=true`, the installation remains unlocked, the Customer returns a
   self-verified signed ACK v2, and Vendor accepts it. If no ACK is produced or accepted, stop before any Lock
   command and repair the staging configuration.
7. Issue a new higher-sequence company Lock. Verify target-company writes are denied, Dedicated reads remain
   allowed, another company remains writable, and the matching signed ACK is accepted. Then issue the matching
   higher-sequence company Unlock and verify only that company reopens.
8. Issue an installation-wide Lock and verify all Customer business writes are denied. Run both deployment
   modes: **Dedicated** keeps reads/reporting available while writes are denied; **Cloud** blocks normal
   application access (including reads) while the scoped Infrastructure recovery path remains available.
   Verify ordinary company users cannot use the recovery route.
9. Issue a higher-sequence installation-wide Unlock. Confirm the installation is open, Customer status is
   unlocked, and Vendor accepted the matching ACK. Use only the disposable staging target for every command.

## D. Online lifecycle

- Vendor issuance is performed through the existing Operational Commands UI or API. Vendor signs with
  `IOperationalCommandSigningProvider`, verifies against `OperationalCommandSigningTrust:Keys`, then stores
  status `Issued`. Export or delivery never means `Applied`.
- Customer `POST /api/v1/licensing/vendor-commands/apply` requires Infrastructure authentication and
  antiforgery. It verifies canonical bytes, trust/revocation, installation/customer/company binding, sequence,
  nonce, expiry and digest; only with both switches true does it commit the real effect and produce ACK v2.
- Vendor online ACK endpoint:
  `POST /api/vendor/operational-commands/{id}/acknowledgement` (signature-authenticated, anonymous M2M,
  rate-limited). It verifies the ACK and exact `(CustomerReference, InstallationCode)` pair before mutation.
  If the signed command includes `licenseId`, ACK v2 must echo that canonical GUID; Vendor `LicenseNumber` is
  not sent to Customer and is not the ACK binding value. Exact duplicate ACK is idempotent (`200`,
  `replayed=true`); conflicting ACK is `409`.
- Customer status endpoint: `GET /api/v1/licensing/vendor-commands/status` (Infrastructure-authenticated).
  Vendor audit endpoint: `GET /api/vendor/operational-commands/{id}/audit` (read permission).

## E. Offline / air-gapped lifecycle

1. Vendor exports the signed command envelope using the existing Export action. Export is integrity-checked
   and does not mark the command `Applied`.
2. Transfer the exact envelope out of band to the staging Customer. Apply it through the same
   `POST /api/v1/licensing/vendor-commands/apply` handler (Infrastructure authentication + antiforgery); do
   not invent a second verifier or alter the signed bytes.
3. Retrieve the stored ACK v2 through the Customer's existing
   `GET /api/v1/licensing/vendor-commands/{commandId}/acknowledgement` route and transfer the exact ACK file
   back out of band.
4. On Vendor, import it at
   `POST /api/vendor/operational-commands/{id}/acknowledgement/import` using an authenticated operator with
   `vendor.operational-commands.issue` and a valid antiforgery token. The endpoint calls the same
   `VendorOperationalCommandAcknowledgementService.ProcessAsync` as online intake. Confirm signature,
   exact-pair scope, digest, idempotency, final status, and audit.

## F. Restart, expiry, replay, failure and isolation

- Verify persistence by restarting the disposable Customer host after an `Applied` Lock and confirming the
  same `Applied` row still governs control state; state is derived from `VendorOperationalCommandInbox`, not
  process memory.
- Expiry is checked again inside the decision transaction before insert/effect. Use a controlled staging clock
  or short-lived test envelope; never alter production time.
- Replay uses command id, nonce, and per-installation monotonic sequence under `SERIALIZABLE` plus a
  transaction-owned application lock. Concurrent company and installation-wide commands must retain order;
  scope overlap is rejected or explicitly superseded.
- Inject a transient effect failure and a recoverable signing/transport failure using the existing test/harness
  mechanisms in a disposable environment. Verify `Failed` is not treated as a lock, same-envelope retry can
  succeed safely, and missing ACK recovery does not re-execute an already-applied effect.
- There are no in-process scheduled accounting writers in the current host. This is an application control
  plane: out-of-band DBA/SQL writes made with privileged database credentials are outside middleware
  enforcement and must be prohibited operationally; do not share the service credential with ETL/manual jobs.

## G. Recovery, deactivation and migration rollback

- D-098 Infrastructure recovery sign-in is the explicit
  `GET/POST /Account/Login?ReturnUrl=/licensing/operational-commands` path. While the installation is
  operationally locked, only an Infrastructure account whose query destination and bound form `ReturnUrl`
  exactly match that recovery path may complete sign-in; ordinary accounts and Infrastructure sign-ins to any
  other destination are refused before session/success-audit persistence. The post-auth company gate does
  **not** grant Infrastructure a general bypass for a targeted locked-company write.
- Cloud normal application requests stay blocked while locked; only scoped activation/renewal/recovery
  endpoints and session-exit behavior remain available under their existing authorization rules.
- **Routine deactivation:** first send signed Unlock commands for every active scope, confirm `Applied` and
  accepted ACKs, then set `ExecuteCommands=false`, followed by `Enabled=false`. Do not disable while relying on
  an active lock to deny writes.
- **Emergency deactivation:** if either switch is turned off while a lock is active, the lock middleware stops
  enforcing and writes reopen even though the `Applied` inbox rows remain. Treat as an owner-approved incident
  action with audit/change approval; restore trust/configuration and use a valid signed Unlock as soon as safe.
- Vendor ACK migration `20261204150000_VendorOperationalCommandAcknowledgement` and Customer ACK migration
  `20261204160000_AddVendorOperationalCommandExecutionAndAck` have destructive `Down()` operations that drop
  ACK evidence columns/constraints. Never run `Down` on a populated database. Roll back only after evidence
  export and by restoring the pre-migration backup; then re-apply forward migrations as required.
- A transient effect failure is persisted as `Failed` and can be retried; a failed transaction is not an
  `Applied` lock. Preserve Customer `SecurityAuditEvents`, Vendor `VendorAuditEvents`, command history, inbox
  rows and ACK evidence during incident handling.

## H. Audit, checks and production owner gate

- Customer audit events are in `SecurityAuditEvents`; durable command state/ACK payloads are in
  `VendorOperationalCommandInbox`. Vendor timeline is `VendorOperationalCommandHistories`; Vendor's
  hash-chained audit store is `VendorAuditEvents`.
- Rejected Vendor ACK imports (signature, trust, scope or conflict failures) are audited without changing
  command state. Match Vendor intake codes such as `acknowledgement_key_untrusted`,
  `acknowledgement_key_scope_mismatch`, `acknowledgement_conflict`, and `acknowledgement_id_replay`; an ACK
  whose signed contents do not match its command is reported as
  `vendor_command_acknowledgement_binding_mismatch`.
- Customer operational-command apply refusals use the exact emitted codes `vendor_command_binding_mismatch`,
  `vendor_command_expired`, `vendor_command_replay_detected`, and `vendor_command_sequence_invalid` (plus
  other codes documented in the apply API). Do not shorten these to `binding_mismatch`, `expired`,
  `replay_detected`, or `sequence_invalid`; operators should match the full code in the response and audit.
- Production activation is a separate owner-authorized change and is **not** performed or authorized by this
  staging runbook. Prerequisites include a dedicated Vendor signer; Customer trust of that Vendor public key;
  Customer ACK signer + local self-trust; Vendor ACK trust bound to exact production pairs; backup/restore
  rehearsal; and verified service-identity/secret-store access. The exact production switches and any command
  require a separate approved change plan after staging sign-off.
- **Production Ready is not established by this runbook or CI.** No real customer command or production switch
  change is issued by this task. Do not copy any staging key into production.

Related reference: [`VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md`](VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md),
[`api/VENDOR_OPERATIONAL_COMMANDS_API.md`](api/VENDOR_OPERATIONAL_COMMANDS_API.md), and
[`api/VENDOR_COMMAND_APPLY_API.md`](api/VENDOR_COMMAND_APPLY_API.md).
