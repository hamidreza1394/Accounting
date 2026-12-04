# Handoff — Vendor & Customer Operational Commands (Stages 1–7)

- **Date:** 2026-12-04
- **Branch:** `arena/338e01db-accounting` (synced with `main@b4acb3f756707e9d5afa47fe0a582860fb59619a`, including PR #887 & #888)
- **Customer Migration Chain:** `20261204070514_AddVendorOperationalCommandInbox` → `20261204120000_SeedTradeBusinessProfilePermissions` (#888) → `20261204160000_AddVendorOperationalCommandExecutionAndAck` (#889)
- **Vendor Migration Chain:** `20261204120000_VendorOperationalCommands` (#887) → `20261204150000_VendorOperationalCommandAcknowledgement` (#889)
- **Decisions Honored:** D-026 (no destructive lock / no data deletion), D-098 (Cloud blocks normal login while keeping recovery paths open), D-099 (hardware change alone must never trigger lock), D-131 (signed operational commands & acknowledgements), D-134 (Stage 1 record-only default preserved; Stage 2/3 opt-in via `ExecuteCommands`).

## Summary of Implemented Stages

1. **Stage 1 — Scope Overlap & Concurrency (`d64215d`):**
   - Added `VendorOperationalCommandRules.ScopesOverlap` and `ClassifyOverlapError`.
   - Enforced installation-wide (`null`) overlap against all company scopes while permitting concurrent non-overlapping companies (`Company A` vs `Company B`) under existing `IsolationLevel.Serializable` + `sp_getapplock`.
   - Added unit tests and live SQL Server 5-row overlap matrix + concurrency tests.
2. **Stage 2 + Stage 3 Contracts & Customer Execution (`28e89bd`, `4f90421`):**
   - Added `VendorCommandAcknowledgementV2`, `VerifiedVendorCommandAcknowledgement`, `SerializeV2`, `TryValidateAndVerifyV2`, and backward-compatible `TryValidateAndVerifyAnyVersion` in `Licensing.Contracts/VendorCommandAcknowledgement.cs`.
   - Extended existing `Domain.VendorOperationalCommandInbox` with additive Customer migration `20261204160000_AddVendorOperationalCommandExecutionAndAck` (verified via `scripts/generate_migrations.py --check` and zero model drift).
   - Added `CustomerOperationalControlStateService`, `CustomerVendorCommandAcknowledgementSigner` (self-verifying ECDSA P-256 ACK v2), Stage 2 atomic execution + safe `Failed` retry + overlapping unapplied row superseding in `VendorOperationalCommandConsumer`, runtime gate enforcement in `LicenseRuntimeGateMiddleware` (D-026/D-098/D-099), and Customer status/ACK download endpoints.
3. **Stage 4 — Vendor ACK Processing (`e24df9f`):**
   - Extended existing `VendorOperationalCommand` with additive Vendor migration `20261204150000_VendorOperationalCommandAcknowledgement` (11 nullable ACK/timing columns, filtered unique index on `AcknowledgementId`, updated check constraints).
   - Added `VendorOperationalCommandAcknowledgementService` (signature + installation-scoped Trust Store check before idempotency, v1/v2 verification, `FixedTimeEquals` replay idempotency, global `AcknowledgementId` replay guard, safe `Failed -> Applied` retry transition, zero state mutation on invalid/conflicting ACKs, tamper-evident audit).
   - Added M2M ACK intake (`POST /api/vendor/operational-commands/{id}/acknowledgement`), Operator offline ACK import (`POST .../acknowledgement/import`), Audit viewer (`GET .../audit`), and enhanced reporting KPIs/filters/sorting.
4. **Stage 5 — Vendor & Customer UI (`b7f233d`):**
   - Upgraded `Vendor/Vendor.Web/src/VendorOperationalCommands.tsx` (6 KPI cards, timing metrics, Installation/Company/Failure reports tabs, company scope filter, sorting, ACK execution details, offline ACK import, tamper-evident audit trail, exact overlap warning) and rebuilt `Vendor/Vendor.Host/wwwroot`.
   - Added Customer Persian RTL page `ClientApp/src/components/OperationalCommandsPage.tsx` wired at `/licensing/operational-commands` in `ClientApp/src/Root.tsx` and `Server/Program.cs`.
5. **Stage 6 — 22-Scenario Real SQL Server Dual-Host E2E Suite (`0e310a7`):**
   - Added `tests/Vendor.Host.Tests/VendorCustomerOperationalCommandsDualHostE2ETests.cs` exercising all 22 scenarios across independent Vendor & Customer SQL Server databases.
6. **Stage 7 — Final Security & Quality Audit:**
   - Tightened installation-scoped ordinal filtering on Customer `/status` and `/acknowledgement` endpoints.
   - Kept `/licensing/operational-commands` reachable in Cloud mode when operationally locked (D-098 recovery path).
   - Added Vendor-side defense-in-depth check in `VendorOperationalCommandAcknowledgementService.IsAllowedTransition` rejecting any `Applied` ACK whose `ProcessingCompletedAtUtc > ExpiresAtUtc`.
## Rollback Procedure (Vendor Migration `20261204150000_VendorOperationalCommandAcknowledgement`)

- **Populated-database rollback limitation:** Once Vendor ACK processing has recorded rows containing `Applied`, `Failed`, or `AcknowledgementRejected`, SQL Server validates existing rows when `Down()` re-adds the pre-Stage-4 narrower `CHECK` constraints, so running `Down()` in place will fail. Additionally, `Down()` drops `AcknowledgementEnvelopeJson` and `AcknowledgementDigest`.
- **Mandatory pre-rollback procedure:** Never run `Down()` against a populated production database. Before any rollback, export/archive signed acknowledgement evidence (`AcknowledgementEnvelopeJson` and `AcknowledgementDigest`) from `VendorOperationalCommands`, and restore the database from a pre-migration backup.

## CodeRabbit Review Resolution (PR #889)

All 12 actionable findings from CodeRabbit on `f8d3cd5d` were verified and fixed cleanly:
1. Recovery UI `/licensing/operational-commands` exempted from BOTH operational lock and license-state switch in `LicenseRuntimeGateMiddleware`.
2. Added post-authentication `CompanyOperationalLockMiddleware` after `app.UseAuthentication()` resolving route `{companyId}` and `CompanyAccessService`-verified work-context membership.
3. Scoped Infrastructure recovery sign-in (`/Account/Login?ReturnUrl=/licensing/operational-commands`) allowed through gate while `Login.cshtml.cs` rejects non-Infrastructure accounts (HTTP 403, no cookie) whenever installation lock is active (D-098).
4. Unified strict unpadded `InstallationId` validation across `CustomerVendorCommandVerifier`, `CustomerOperationalControlStateService`, and `ApiEndpoints.DownloadVendorCommandAcknowledgementAsync`.
5. Fixed `CustomerOperationalControlStateService.ResolveAsync` so a higher-sequence company Unlock (e.g. seq 11) reopens that company after an older installation Lock (seq 10) while keeping other companies locked; verified with SQL Server integration test.
6. Added post-effect expiry re-check before mutating prior rows or staging `Applied` in `VendorOperationalCommandConsumer`.
7. Added lazy recovery signing for `Applied` rows missing an ACK envelope on replay (preserving original execution timestamps, never re-running effects).
8. Cleared stale prior ACK metadata if a retry succeeds while signing is unavailable.
9. Withheld terminal `Rejected` ACK on retryable `BindingMismatch` refusals (D-134).
10. Rewrote Vendor `GET /api/vendor/operational-commands/summary` to execute bounded SQL aggregates instead of loading all retained commands into host memory.
11. Updated Vendor company control-state reporting in `/summary` to evaluate the latest applied installation-wide command alongside company-scoped commands by sequence number.
12. Documented the populated-table rollback limitation and backup/evidence-preservation requirement for `20261204150000_VendorOperationalCommandAcknowledgement`.
