# Issue #982 — Vendor ↔ Customer Lock/Unlock Lifecycle: Readiness & Controlled Activation

**Branch:** `arena/91a58b30-accounting` (base `main@a54719ab`)
**Latest code and operational-guidance SHA verified by CI:** `d9dc5ff21c235d882fa2204ea528091fe10f5eca` (a later status-only entry records this result).
**Date:** 2026-12-15
**Scope:** readiness + controlled activation for the already-merged Stages 1–7 (PR #882 / #887 / #889),
not a reimplementation. No entity/table/migration/endpoint/UI or duplicate service/engine/provider was created.
Two operational-access gaps were closed (targeted company writes and locked-installation recovery sign-in),
and the existing Vendor ACK processor's license binding was corrected after the new offline-import test exposed
that it compared the echoed command GUID to a Vendor-only LicenseNumber.

---

## 1. Gap Assessment — results and focused changes

The existing implementation was reviewed from Vendor issuance through Customer verification, effect, runtime
enforcement, signed ACK, Vendor intake, trust configuration, migrations and test harnesses.

| Area | Result | Evidence / change |
|---|---|---|
| Vendor issuance (MFA/CSRF/permission/resource authorization/audit/scope/sequence/fail-closed) | Complete | Existing `VendorOperationalCommandEndpoints` + `VendorOperationalCommandIssuanceService`; permission `vendor.operational-commands.issue`, SERIALIZABLE + `sp_getapplock`, overlap/supersede rules. Existing SQL HTTP suite exercises permission, CSRF and signer refusal. |
| Vendor signing boundary | Complete | `IOperationalCommandSigningProvider`, `UnavailableOperationalCommandSigningProvider`, independent self-verification trust; issuance/export reject unavailable or untrusted signer. |
| Customer verification and state | Complete | Exact signed bytes, trust/revocation before payload use, installation/customer binding, signed CompanyReference resolution, monotonic sequence, nonce, expiry/digest/idempotency and transactional state in `CustomerVendorCommandVerifier` / `VendorOperationalCommandConsumer`. |
| Company-scoped runtime write gate | **Gap fixed** | `CompanyOperationalLockMiddleware` previously bypassed every authenticated `Infrastructure` identity before checking an explicitly targeted company. Removed that blanket identity bypass. New SQL integration test asserts a targeted locked-company write is denied for ordinary **and Infrastructure** identities, Dedicated read is allowed, another company remains writable, and the login recovery path remains exempt. |
| Installation-wide runtime gate / recovery | **Gap fixed with explicit path scope** | The pre-auth `LicenseRuntimeGateMiddleware` admitted the exact recovery URL, but `LoginModel` then refused every account while an installation lock was active; additionally, `AuthenticationService` returned a valid Infrastructure master before invoking the policy callback. The service now invokes that callback after master-password verification and before success audit, with a server-derived `isInfrastructureMaster=true`. Login permits only the Infrastructure account when both query destination and bound form `ReturnUrl` exactly match `/licensing/operational-commands`; company accounts and other destinations remain denied before session/success audit. Unit regressions cover both sides; live Cloud staging remains required. |
| Customer ACK v2 / Vendor ACK intake | **License binding corrected** | Customer ACK v2 echoes the command's signed `LicenseId` (canonical Vendor license GUID). Vendor previously resolved the database `LicenseNumber` and compared that unrelated display field; the existing processor now binds to `command.LicenseId.ToString("D")`, the exact value the Customer receives and echoes. Online M2M and offline operator import continue to share `VendorOperationalCommandAcknowledgementService.ProcessAsync`. |
| Offline ACK import acceptance | **Coverage gap filled; CI passed** | New `VendorOperationalCommandSqlServerIntegrationTests.OfflineAcknowledgementImportRequiresAntiforgeryAndUsesTheSharedVerifier`: authenticated/CSRF-protected import, wrong but validly signed license GUID and invalid signature both leave state `Issued`, valid import with the signed command GUID reaches `Applied`, exact replay is idempotent. The test explicitly asserts the ACK echoes the GUID; Vendor CI passed on code SHA `7949c46`. Live staging remains unrun. |
| Persistence across fresh host state | **Coverage gap filled at DB/service boundary** | New `VendorOperationalCommandExecutionSqlServerTests.AppliedLockPersistsWhenResolvedThroughAFreshDatabaseContext` reopens the SQL DB through a fresh context/service and checks the real gate. It is not a process restart; real host restart remains a Staging-only check. |
| Customer-side ACK signing configuration | Matrix/runbook corrected | Exact `Provisioning:CustomerAcknowledgementSigning:*` settings and `Server.exe --provisioning-ack-key create` flow documented. The Vendor Development bootstrap does **not** provision an operational-command key; the runbook no longer claims otherwise. |
| Runtime deactivation behavior | Documented explicitly | Disabling either Customer feature switch also disables runtime lock enforcement. Routine deactivation therefore requires signed Unlock + accepted ACK for every active scope before switch-off. |

### Actual execution boundary and alternate writers

Normal Customer API/page writes pass through the global license/runtime gate and post-auth company gate;
company-scoped targets are resolved from route target or authenticated work context. The source review found no
in-process scheduled accounting writer among the registered hosted services and no separate bulk/background
operational-command writer. The new post-auth test now exercises company scope directly (the previous dual-host
harness exercised installation-wide middleware but not this post-auth company middleware).

The application does **not** install SQL triggers or a `SaveChanges` lock interceptor. Privileged direct SQL,
external ETL, or code that deliberately calls persistence without traversing the HTTP pipeline is outside the
middleware boundary. Do not grant the Customer service credential to such jobs/operators. This is documented as
an operational boundary, not represented as a DB-level write barrier.

---

## 2. Acceptance scenarios — evidence map

**Important:** an existing test method is evidence only when CI executes it. The Agent sandbox has no .NET 10
SDK/SQL Server; local execution of all .NET/SQL tests is **Not Run — Infrastructure unavailable**. PR-specific
CI results are recorded in §5 and are separate from the previously green PR #889 baseline.

| # | Scenario | Existing/new evidence | Verification status |
|---|---|---|---|
| 1 | Issue valid Vendor Lock | `VendorOperationalCommandSqlServerIntegrationTests.FullOperationalCommandLifecycleSignExportDeliverSupersedeAndAuditChainWorkEndToEnd`; dual-host E2E | Existing SQL/HTTP and dual-host tests passed in Vendor CI / .NET CI on code SHA `7949c46`; live staging execution remains separate |
| 2 | No permission cannot issue | `VendorOperationalCommandSqlServerIntegrationTests.SecurityBoundariesEnforceFailClosedSignerRbacAntiforgeryAndOwnership` | Existing HTTP test |
| 3 | Missing/invalid signer rejected | Vendor SQL integration + `VendorOperationalCommandUnitTests` | Existing test; fail-closed code reviewed |
| 4 | Customer receives/verifies command | `VendorCustomerOperationalCommandsDualHostE2ETests.E2E_01To09_FullLockAndUnlockLifecycleBetweenVendorAndCustomerWithSignedAckV2AndRuntimeGate` | Existing dual-host test |
| 5 | Apply company-scoped Lock | Dual-host state test + new `CompanyScopedLockBlocksTargetWritesForCompanyAndInfrastructurePrincipals` | New SQL test checks real post-auth company gate |
| 6 | Apply installation-wide Lock | Dual-host E2E `E2E_01To09` and SQL execution suite | Existing test |
| 7 | Locked-company write denied | New `CompanyScopedLockBlocksTargetWritesForCompanyAndInfrastructurePrincipals` | New SQL regression test |
| 8 | Dedicated read/report remains allowed | New company-gate SQL test + existing installation-lock E2E | New company-specific assertion + existing installation assertion |
| 9 | Other company unaffected | New company-gate SQL test (`CompanyB` write succeeds while `CompanyA` is locked) | New SQL regression test |
| 10 | Company/installation Unlock | Dual-host E2E `E2E_01To09`; SQL execution suite | Existing test |
| 11 | Infrastructure recovery remains available | Login recovery test + `MasterCredentialTests.MasterSignInPolicyRunsAfterCredentialVerificationAndBeforeSuccessAudit`, pre-auth gate exception and company-gate path exception | Automated code tests added; live Cloud staging still required |
| 12 | Ordinary user cannot use recovery | Login coverage refuses company account before session/success audit and refuses Infrastructure sign-in for a non-recovery destination or mismatched query/form destination | Automated code tests added; live Cloud staging still required |
| 13 | Duplicate/lower sequence rejected | Dual-host `E2E_10To15`; consumer SQL/unit tests | Existing test |
| 14 | Reused nonce rejected | Consumer tests + SQL concurrency tests | Existing test |
| 15 | Expired command rejected | Dual-host `E2E_10To15`; consumer expiry-before-insert tests | Existing test |
| 16 | Invalid command signature rejected | Dual-host `E2E_10To15`; canonical verifier | Existing test |
| 17 | Wrong CustomerReference/InstallationId/company binding rejected | Consumer binding tests and signed `CompanySetupRecords` resolution | Existing tests + code review |
| 18 | Replay does not re-execute | Dual-host `E2E_10To15` and SQL execution suite | Existing test |
| 19 | ACK signed only after real apply | Dual-host `E2E_01To09`; ACK signer self-verification | Existing test |
| 20 | Revoked ACK key rejected | `VendorOperationalCommandAcknowledgementSqlServerTests.M2MAckV2AppliesCommandIsIdempotentRejectsTamperingAndPublishesAuditAndSummary` | Existing SQL test |
| 21 | Wrong ACK installation binding rejected | `ProvisioningAcknowledgementTrustStore.IsTrustedForInstallation` exact pair; cross-scope ACK SQL case | Existing test/code; exact-pair enforcement |
| 22 | Conflicting/duplicate ACK handled | Vendor ACK SQL suite: exact replay and conflicting result; global ACK ID replay guard | Existing test |
| 23 | Online ACK intake | Dual-host E2E `SendAckToVendorAsync` + Vendor ACK SQL suite | Existing test |
| 24 | Offline ACK import | New `VendorOperationalCommandSqlServerIntegrationTests.OfflineAcknowledgementImportRequiresAntiforgeryAndUsesTheSharedVerifier` | New SQL HTTP test checks missing CSRF, wrong but validly signed license GUID, invalid signature, no mutation on refusal, valid Applied import and idempotent replay; Vendor CI passed on code SHA `7949c46`, live staging remains unrun |
| 25 | Retry after transient execution/signing/transport failure | Dual-host `E2E_19To22`; SQL execution failure/retry and missing-ACK recovery test | Existing retry/recovery coverage; a real staging fault-injection remains required |
| 26 | Persistence after restart | New `AppliedLockPersistsWhenResolvedThroughAFreshDatabaseContext` verifies durable DB-derived state from a new service/context; runbook requires actual host restart | DB persistence test added; real process restart not run here |
| 27 | Failure does not become Applied | Dual-host failure/retry + SQL execution failure test | Existing test |
| 28 | Concurrent company/install scopes | Dual-host `E2E_19To22` + Vendor/Customer SQL sequence/concurrency tests | Existing test |
| 29 | Expiry before effect under processing delay | Consumer SQL tests: expires while waiting/reading before insert | Existing test |
| 30 | No in-process background/alternate application writer bypass | Hosted-service registration and write-path review; no operational-command accounting job found | Code review; direct privileged SQL is outside HTTP enforcement as stated above |

The dual-host suite still has four `[Fact]` methods containing 22 scenarios; it was not rewritten. The new tests
fill offline import, fresh-context persistence, company middleware execution, and the locked-installation
Infrastructure recovery sign-in gap.

---

## 3. Migration verification

**Customer:** `Infrastructure/Persistence/Migrations` and
`Infrastructure/Persistence/Migrations/DatabaseContextModelSnapshot.cs`.

`20261204070514_AddVendorOperationalCommandInbox` →
`20261204120000_SeedTradeBusinessProfilePermissions` →
`20261204160000_AddVendorOperationalCommandExecutionAndAck` (then subsequent unrelated migrations in the chain).
The operational-command `Up()` work is additive; model snapshot contains the current inbox/ACK model and its
indexes/constraints. `20261204160000` `Down()` drops ACK evidence columns: **never run it on a populated DB**.

**Vendor:** `Vendor/Vendor.Persistence/Migrations` and its current model snapshot.

`20261204120000_VendorOperationalCommands` → `20261204150000_VendorOperationalCommandAcknowledgement`
(then later unrelated migrations, if present). The ACK migration adds ACK metadata/indexes/constraints; its
`Down()` drops ACK evidence columns/constraints: **never run it on a populated DB**.

No duplicate/incomplete operational-command migration or destructive `Up()` was found. New install and
in-place upgrade are supported by the forward chains. Rollback is evidence export + verified backup restore,
not `Down`, reset or data deletion.

---

## 4. Configuration deliverables

`docs/VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md` is the source-derived matrix. It records defaults,
consumers, trust-store paths, signer selection, missing/malformed behavior, key rotation/revocation, the safe
two-switch order, the `Validated` replay rule, ACK self-sign/self-verify configuration, and the fact that
switch-off also disables enforcement. It now distinguishes record-only `Validated` from the separate
`applied=false` apply response and documents that a license-bound command is checked against `InstalledLicenses`
only when execution is enabled. The runbook also requires a Vendor restart after both ACK trust additions and
revocations because the trust store is a process-lifetime singleton, and documents the exact emitted apply/ACK
binding error codes. The linked `docs/api/VENDOR_COMMAND_APPLY_API.md` was also brought in line with the current two-switch execution/ACK behavior and response/error contract.

Customer-side paths from source (the Issue body uses a different guess for ACK trust):
- Command verification: `Provisioning:TrustedVendorCommandKeys:<keyId>` and
  `Provisioning:RevokedVendorCommandKeys:<keyId>`.
- Customer ACK self-verification: `Provisioning:TrustedAcknowledgementKeys:<keyId>` and
  `Provisioning:RevokedAcknowledgementKeys:<keyId>`.
- Customer ACK CNG signer: `Provisioning:CustomerAcknowledgementSigning:*`.
- Vendor command self-trust: `OperationalCommandSigningTrust:Keys`.
- Vendor Customer-ACK trust: `ProvisioningAcknowledgementTrust:Keys` with exact installation pairs.

Operational-command signing remains a separate purpose. Issue #236 / D-107 central License/Provisioning
signing is not reused or turned into a new HSM/KMS mandate for command signing.

---

## 5. Test execution and CI status

- Local .NET execution: **Not Run — Infrastructure unavailable**. `dotnet`/.NET 10 SDK and SQL Server are not
  installed in the Agent sandbox; do not interpret file presence as a passing test.
- Baseline evidence supplied by Issue #982: PR #889 is merged; its Semgrep, Vendor CI and .NET CI workflow runs
  completed successfully, with all 12 review threads resolved. This baseline does not execute the new tests.
- New tests added in this delivery:
  - Customer SQL Server: `CompanyScopedLockBlocksTargetWritesForCompanyAndInfrastructurePrincipals` and
    `AppliedLockPersistsWhenResolvedThroughAFreshDatabaseContext`.
  - Customer login unit coverage: `OperationallyLockedInstallationAllowsInfrastructureSignInOnlyToExplicitRecovery`,
    `OperationallyLockedInstallationRequiresRecoveryQueryAndPostedReturnUrlToMatch`, and
    `OperationallyLockedInstallationDoesNotGiveInfrastructureAGeneralSignInBypass`; `MasterCredentialTests`
    verifies the Infrastructure policy callback runs before success audit.
  - Vendor SQL Server + HTTP: `OfflineAcknowledgementImportRequiresAntiforgeryAndUsesTheSharedVerifier`
    (the fixture includes a license-bound command and asserts the signed ACK echoes the command GUID).
- Hosted CI passed on code-bearing SHA `7949c46cfc6396da4dcb4cc26a88b01a1c421cf2`: [Vendor CI](https://github.com/hamidreza1394/Accounting/actions/runs/49510195650), [.NET CI](https://github.com/hamidreza1394/Accounting/actions/runs/49510195253), [Semgrep](https://github.com/hamidreza1394/Accounting/actions/runs/49510195516), [CodeQL](https://github.com/hamidreza1394/Accounting/runs/152422996914), and [Semgrep OSS](https://github.com/hamidreza1394/Accounting/runs/152423376413); 18 checks passed and the optional `tpm-device-adapter` job was skipped.
- The docs-only HEAD `c91cf6f7e7ec2f88385c52d9b2a92f3e5de7653a` also passed: [Vendor CI](https://github.com/hamidreza1394/Accounting/actions/runs/49514500174), [.NET CI](https://github.com/hamidreza1394/Accounting/actions/runs/49514500191), [Semgrep](https://github.com/hamidreza1394/Accounting/actions/runs/49514500207), [CodeQL](https://github.com/hamidreza1394/Accounting/runs/152437875260), and [Semgrep OSS](https://github.com/hamidreza1394/Accounting/runs/152438141722). Its first E2E attempt failed 11 of 49 browser tests while locating the sign-in form; rerunning the E2E job on the same SHA passed all 49 with no source changes.
- The next docs-only HEAD `23ae6a1a782cda2b1969bbe8a2043f93d474a9df` completed with 20 successful check runs, `tpm-device-adapter` skipped, and Graphify neutral. The [Vendor CI](https://github.com/hamidreza1394/Accounting/actions/runs/49520634470), [.NET CI](https://github.com/hamidreza1394/Accounting/actions/runs/49520634416), [Semgrep](https://github.com/hamidreza1394/Accounting/actions/runs/49520634362), [CodeQL](https://github.com/hamidreza1394/Accounting/runs/152459190420), and [Semgrep OSS](https://github.com/hamidreza1394/Accounting/runs/152459594832) checks passed; its E2E job passed all 49 browser tests. This is CI, not a staging run.
- The first Vendor CI run on `d72cc8a` found the missing fresh-context status helper; it was added in `7949c46`. Local .NET/SQL execution remains **Not Run — Infrastructure unavailable**.
- PR author marked #983 ready for review at 2026-12-15 10:37 UTC. CodeRabbit submitted a `COMMENTED` review on `23ae6a1` at 10:51 UTC with one major and three minor documentation findings; this is not an approval or a formal review decision. The findings were checked against the source and corrected in docs-only commit `d9dc5ff`.
- Hosted checks passed on `d9dc5ff21c235d882fa2204ea528091fe10f5eca`: 19 check runs succeeded; the optional `tpm-device-adapter` was skipped, and CodeRabbit/Graphify were neutral. Vendor CI, .NET CI (including all 49 E2E browser tests), Semgrep, CodeQL, and Semgrep OSS passed: [Vendor CI](https://github.com/hamidreza1394/Accounting/actions/runs/49525966691), [.NET CI](https://github.com/hamidreza1394/Accounting/actions/runs/49525966671), [Semgrep](https://github.com/hamidreza1394/Accounting/actions/runs/49525966936), [CodeQL](https://github.com/hamidreza1394/Accounting/runs/152477771913), [Semgrep OSS](https://github.com/hamidreza1394/Accounting/runs/152477994075). No human review/approval or reviewer request is recorded; formal review decision remains unset. The current record update is documentation-only; hosted CI evidence is for the complete code and runbook/API correction commit `d9dc5ff`.

---

## 6. Three distinct status reports

- **Code Complete:** **Hosted CI verified** on code-bearing SHA `7949c46` and on the complete review-response commit `d9dc5ff21c235d882fa2204ea528091fe10f5eca` (19 checks succeeded; optional TPM adapter skipped; CodeRabbit and Graphify neutral; all 49 E2E browser tests passed). The subsequent status-record edit changes only CI/review history, not code, configuration guidance, API semantics or staging procedures. PR #983 is ready for review; CodeRabbit left comment-only feedback and no formal review decision or human approval is recorded. See §5 for exact runs. Local .NET/SQL execution was unavailable, so only hosted CI results are claimed.
- **Staging Verified:** **Not Run — Infrastructure unavailable.** No Windows Customer host, separate Vendor/Customer
  SQL Server pair, or dedicated staging installation was available here. Use the runbook once on owner-provided
  staging; do not describe CI as Staging.
- **Production Ready:** **Not Run — owner action pending.** No production key ceremony, target trust/configuration,
  backup/restore evidence or owner activation approval was performed. No production command or customer is
  affected by this task.

---

## 7. Files changed in this delivery

- `Server/Infrastructure/Licensing/LicenseRuntimeGateMiddleware.cs` — remove blanket Infrastructure identity
  bypass from the post-auth company lock; retain explicit recovery-path allowances.
- `Server/Pages/Account/Login.cshtml.cs` — allow locked-installation Infrastructure sign-in only for the exact
  operational-recovery destination, matching both the pre-auth query gate and posted return value.
- `Server/Infrastructure/Security/AuthenticationService.cs` — run the server-side login policy callback after
  Infrastructure password verification but before its success audit, using the verified account-kind flag.
- `tests/Template.Tests/LoginAuthenticationTests.cs` and `tests/Template.Tests/MasterCredentialTests.cs` —
  allow/deny recovery sign-in cases and prove policy denial prevents the Infrastructure success audit, with no unintended
  Infrastructure or company-user bypass.
- `tests/Template.Tests/Integration/VendorOperationalCommandExecutionSqlServerTests.cs` — company target write/read/
  isolation, Infrastructure non-bypass, path-scoped recovery exception, and fresh DB context durability check.
- `Vendor/Vendor.Host/Signing/VendorOperationalCommandAcknowledgementService.cs` — bind ACK `LicenseId` to the
  GUID in the signed command, not the Vendor-only display license number.
- `tests/Vendor.Host.Tests/VendorOperationalCommandSqlServerIntegrationTests.cs` — offline ACK import HTTP,
  CSRF, signature, exact license binding, shared processing and replay test.
- `tests/Vendor.Host.Tests/VendorOperationalCommandAcknowledgementSqlServerTests.cs` — clarify that offline
  endpoint coverage is maintained in the operational-command SQL integration suite.
- `docs/VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md` — exact source configuration and safe lifecycle.
- `docs/VENDOR_OPERATIONAL_COMMANDS_STAGING_RUNBOOK.md` — key ceremony, two-host run, switches, online/offline,
  recovery, migration rollback, direct-SQL boundary and owner-gated production steps.
- `docs/api/VENDOR_COMMAND_APPLY_API.md` — current record-only and opt-in execution responses, ACK behavior,
  state semantics, license-binding checks and emitted error codes.
- `docs/handoffs/ISSUE-982-vendor-operational-commands-readiness-2026-12-15.md` — this final gap/status handoff.
- `docs/PROJECT_STATUS.md`, `docs/WORK_LOG.md`, `docs/INDEX.md` — project snapshot, log and index.

No migration, signed contract, data schema, key material, customer data, default switch or production setting
was changed. No merge or deployment was performed.
