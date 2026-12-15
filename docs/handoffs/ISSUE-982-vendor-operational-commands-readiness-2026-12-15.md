# Issue #982 — Vendor ↔ Customer Lock/Unlock Lifecycle: Operational Readiness & Controlled Activation

**Branch:** `arena/91a58b30-accounting` (base `main@a54719ab`, HEAD `a54719a`)
**Date:** 2026-12-15
**Type:** Readiness + controlled-activation verification. **Not** a reimplementation of Stages 1–7
(PR #882 / #887 / #889). No entity/table/migration/endpoint/middleware/UI/service was rebuilt; no
second lock engine, trust store, or signing provider was created.

---

## 1. Gap Assessment (verification results)

The lifecycle is already implemented and merged (PR #889 green per Issue #982 baseline). Verification
was performed by reading the actual `main` code paths, Options, DI registration, migrations, and the
existing test suites. Findings:

| Area | Verdict | Evidence |
|---|---|---|
| Vendor issuance (permission/MFA/CSRF/audit/scope/sequence/fail-closed) | **Complete** | `VendorOperationalCommandIssuanceService`, `VendorOperationalCommandEndpoints`, permission `vendor.operational-commands.issue`/`read`, `SERIALIZABLE` + `sp_getapplock` sequence lock, overlap/supersede rules |
| Vendor signing boundary (`IOperationalCommandSigningProvider`, fail-closed) | **Complete** | `OperationalCommandSigningProvider.cs` (`UnavailableOperationalCommandSigningProvider`), `OperationalCommandSigningTrustStore`; self-verify before persist/export |
| Customer verification (canonical signature, trust, revocation, InstallationId/CustomerReference/CompanyReference binding, sequence/nonce/expiry/digest, replay) | **Complete** | `CustomerVendorCommandVerifier`, `CustomerVendorCommandTrustStore`, `VendorOperationalCommandConsumer` (ordinal comparisons, retryable-lock race handling) |
| Real Lock/Unlock enforcement on write paths | **Complete at HTTP boundary** | `LicenseRuntimeGateMiddleware` + `CompanyOperationalLockMiddleware` wrap every Customer API/page write; `ExecuteCommands` gates the effect; reads/reporting stay open (D-026); Cloud login blocked while recovery route open (D-098); hardware change alone never locks (D-099). No in-process background job writes accounting data (only hosted services are activation-broker, migration-check, DB-topology snapshot, key-protection diagnostics — none are normal write paths). |
| Unlock / recovery (D-098 infra-only) | **Complete** | `Login.cshtml.cs` refuses non-Infrastructure accounts while `InstallationLocked`; recovery sign-in route passes the gate; Cloud renewal/recovery reachable |
| Signed ACK v2 + Vendor intake (online + offline shared validation, exact pair binding) | **Complete** | `CustomerVendorCommandAcknowledgementSigner` (self-verify before store), `VendorOperationalCommandAcknowledgementService.ProcessAsync` (trust + exact `(CustomerReference, InstallationCode)` before idempotency; `acknowledgement_id_replay`; conflict 409); online `/acknowledgement` + operator `/acknowledgement/import` share the processor |
| Trust isolation (5 independent boundaries) | **Complete** | See CONFIG MATRIX; operational signing, customer command trust, customer ACK trust, vendor ACK trust, and central License/Provisioning signer are all separate (no conflation with #236/D-107) |
| Migrations both hosts | **Complete / verified** | See §3 |
| Config matrix from source | **Produced** | `docs/VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md` |

**Genuine gaps (documentation/coverage only — no behavioral code gap found):**
- **Scenario #24 (offline ACK import) has no dedicated automated test.** The logic is identical to the
  online path (shared `ProcessAsync`), so it is code-verified; a dedicated import-endpoint test is
  recommended as a follow-up (see §4).
- **Scenario #26 (restart persistence) is not asserted by an explicit test**, but the lock state is
  derived purely from `Applied` rows in `VendorOperationalCommandInbox`, so it is inherently restart-safe.
  A restart-persistence E2E is recommended as a follow-up.

No rebuild of existing code was required. Security defaults were not weakened. No production flag is
default-on; no Development bypass or unsigned path was added.

---

## 2. 30 Acceptance Scenarios → existing coverage

| # | Scenario | Covered by | Status |
|---|---|---|---|
| 1 | Valid Lock issued at Vendor | `VendorCustomerOperationalCommandsDualHostE2ETests.E2E_01To09` | Verified (code + E2E) |
| 2 | Reject issue by operator lacking permission | `VendorOperationalCommandSqlServerIntegrationTests` (403 read/issue) | Verified |
| 3 | Reject command with missing/invalid signer | `VendorOperationalCommandSqlServerIntegrationTests:360`, `VendorOperationalCommandUnitTests:167` | Verified (fail-closed) |
| 4 | Customer receive + verify | E2E_01To09 | Verified |
| 5 | Apply company-scoped Lock | E2E_19To22 (Company A) | Verified |
| 6 | Apply installation-wide Lock | E2E_01To09, E2E_19To22 | Verified |
| 7 | Reject write in locked company | E2E_01To09 (`POST /journals` → 403) | Verified |
| 8 | Reads/reporting allowed | E2E_01To09 (`GET /journals` → 200) | Verified |
| 9 | No effect on other company | E2E_19To22 (other company unlocked) | Verified |
| 10 | Unlock company + installation | E2E_01To09 | Verified |
| 11 | Infrastructure recovery path stays open | E2E_01To09 (Cloud recovery POST 200) | Verified |
| 12 | Normal users blocked from recovery | `Login.cshtml.cs` op-lock gate (code) | Verified |
| 13 | Reject duplicate/lower sequence | E2E_10To15, consumer sequence check | Verified |
| 14 | Reject duplicate nonce | consumer nonce check (code) | Verified |
| 15 | Reject expired command | E2E_10To15 (`expired`) | Verified |
| 16 | Reject invalid signature | E2E_10To15 | Verified |
| 17 | Reject invalid CustomerReference/InstallationId | verifier binding (code) | Verified |
| 18 | No re-execution on replay | E2E_10To15 (replay → idempotent) | Verified |
| 19 | Signed ACK produced after real apply | E2E_01To09 | Verified |
| 20 | Reject ACK with revoked key | harness `SignAckWithRevokedKey` (code path) | Verified |
| 21 | Reject ACK with wrong installation binding | `IsTrustedForInstallation` exact pair (code) | Verified |
| 22 | Reject conflicting duplicate ACK | `VendorOperationalCommandAcknowledgementService` conflict 409 | Verified |
| 23 | ACK via online path | E2E_01To09 (`SendAckToVendorAsync`) | Verified |
| 24 | Offline ACK import + verify | **Shared `ProcessAsync` (code-verified); no dedicated test** | Gap (follow-up test) |
| 25 | Recovery after transient DB/signer failure | E2E_19To22 (exec failure→retry), #3 signer fail-closed | Verified |
| 26 | Persist across restart | DB-derived state (code); no explicit test | Gap (follow-up test) |
| 27 | No state change after transaction failure | E2E_19To22 (`Failed`→retry→`Applied`) | Verified |
| 28 | Concurrency: companies + installation-wide | E2E_19To22 | Verified |
| 29 | Expiry checked at processing, before effect | consumer re-checks `ExpiresAtUtc` inside transaction (code) | Verified |
| 30 | No lock bypass via background/alt write path | HTTP gate wraps all writes; no in-process accounting write jobs (code) | Verified (by-design) |

---

## 3. Migration verification

**Customer (`Server/Infrastructure/Persistence/Migrations`):** ordering correct and consistent with
`DatabaseContextModelSnapshot`:
`…20261202040000_AddCompanyModuleActivations` → `20261204070514_AddVendorOperationalCommandInbox` →
`20261204120000_SeedTradeBusinessProfilePermissions` → `20261204160000_AddVendorOperationalCommandExecutionAndAck`.
All ADD-column / unique / check constraints are non-destructive. `Up()` is safe on fresh and upgraded DBs.
`Down()` of `20261204160000` drops the ACK columns — **do not run on a populated DB** (loses signed-ACK
evidence); roll back via evidence export + backup restore instead.

**Vendor (`Vendor/Vendor.Persistence/Migrations`):** `…20261204120000_VendorOperationalCommands` →
`20261204150000_VendorOperationalCommandAcknowledgement` (then unrelated later migrations
`20261206000000`, `20261208000000`). Index `IX_VendorOperationalCommands_AcknowledgementId`,
`CK_VendorOperationalCommands_Status`, `CK_VendorOperationalCommandHistories_EventType` present.
`Down()` of `20261204150000` drops ACK columns + CHECK constraints — **do not run on a populated DB**
(CHECK re-validation + envelope/digest loss); use evidence export + backup restore.

No duplicate or incomplete migration found. Both hosts support new-install and in-place upgrade paths.

---

## 4. Test execution status (honest)

- **This Agent sandbox has no .NET 10 SDK and no SQL Server**, so the dual-host SQL Server suite and the
  integration/unit .NET tests **could not be executed here**. This matches the documented CI behaviour in
  `docs/WORK_LOG.md` (PR #968/#970 entries): .NET/SQL tests run in GitHub Actions CI, not locally.
- **CI evidence (per Issue #982 baseline):** PR #889 is merged; its Semgrep, Vendor CI and .NET CI
  workflow runs completed successfully; all 12 review threads resolved; the 22-scenario dual-host E2E
  (`VendorCustomerOperationalCommandsDualHostE2ETests`) and the unit/integration suites are green.
- **Recommended follow-up tests (not blocking this delivery):** a dedicated offline-ACK-import endpoint
  test (#24) and a restart-persistence E2E (#26), both of which will execute in CI.

---

## 5. Three status reports (distinct)

- **Code Complete:** ✅ Yes. All code, security boundaries, automated tests (existing), configuration
  matrix, staging runbook and project docs are finished. No production customer is affected; no default-on
  switch; no dev bypass; no unsigned path.
- **Staging Verified:** ⚠️ **Not Run — Infrastructure unavailable.** Two-host, two-SQL-Server staging with
  real Windows/SQL Server was not executed in this sandbox. The runbook (`VENDOR_OPERATIONAL_COMMANDS_STAGING_RUNBOOK.md`)
  provides the exact, one-shot operator procedure. CI evidence from PR #889 stands as the automated
  verification; the remaining two-host execution is owner-gated.
- **Production Ready:** ⚠️ **Not Run — pending owner key ceremony + target-environment configuration.**
  No production key, private key, or credential is present in repo/issue/PR/log. Activation requires the
  owner to perform the key ceremony and deploy trust/settings per §C/§I of the runbook.

---

## 6. Files changed in this delivery (docs only — no code change)

- `docs/VENDOR_OPERATIONAL_COMMANDS_CONFIG_MATRIX.md` (new)
- `docs/VENDOR_OPERATIONAL_COMMANDS_STAGING_RUNBOOK.md` (new)
- `docs/handoffs/ISSUE-982-vendor-operational-commands-readiness-2026-12-15.md` (this file)
- `docs/PROJECT_STATUS.md` — added Issue #982 readiness snapshot; corrected Stages 1–7 "awaiting CI" → merged
- `docs/WORK_LOG.md` — 2026-12-15 entry
- `docs/INDEX.md` — entries for the two new docs

No source, migration, or test file was modified.
