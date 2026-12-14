# PR #923 review-completion report

Updated: 2026-12-08. Branch: `arena/72390eb9-accounting`. Base `main`: `6bb2593a210c9bdab6ee95cb1bd705ccc904bead` (synced after PR #924; no main work was overwritten).

## Scope and source review

The current diff was re-read rather than accepting findings from old SHA `bda8ea6`. It contains 112 files at mission start: v3 contracts/validation, Vendor authorization and signing, EF migration/model, Vendor React editors/approvals, production assets, tests, and decision/design documentation. No unrelated subsystem was changed. The generated asset changes are the production build output for the changed React source.

## Findings (1–21)

| # | Finding | Current status | Fix/evidence and regression |
|---|---|---|---|
| 1 | Stored plan ceiling on edit | Already Fixed | `LicenseForm.tsx` does not apply the current/default plan ceiling in edit mode; backend PUT resolves `item.PlanCode` and rejects removed plans. `does not apply the current default plan ceiling to an existing Draft`. |
| 2 | Preserve draft/current Customer during async Subject create | **Fixed** (`f8a0bc7`) | Current-state append, mounted/Customer ownership guards before request and response; duplicate-reference guard. Tests: `ignores an obsolete customer Subject response after switching customer during create`, existing in-flight append test, Chromium delayed Customer A→B case. |
| 3 | Approval RowVersion after Draft save | Already Fixed | SQL test refreshes `ExpectedResourceRowVersion` after saving the corrected hash and reloads the approval. Covered by `V3AmendmentRejectsStaleBaseAndHashMismatchThenHitsReadinessGateWithoutSigning`. |
| 4 | Separate clean migration round trip | **Fixed** (`ce5f258`) | Populated rollback and empty clean round trip are separate facts/fixtures: `V3MigrationEnforcesSubjectEvidenceAndIdempotencyUniquenessOnRealSqlServer`, `CleanV3MigrationRoundTripPreservesUnrelatedData`. |
| 5 | Reviewer preview without licenses.read | Already Fixed | Approvals-list projection includes immutable amendment snapshot; UI makes no detail GET. HTTP test `ApprovalListSuppliesAmendmentSnapshotWithoutRequiringLicenseRead`; UI no-detail-call assertion. |
| 6 | v3 fixture GraceDays | Already Fixed | Stored license metadata is copied from the v3 payload (`GraceDays = 0`). Original thread was already resolved. |
| 7 | Expired Cloud renewal-base envelope only | **Fixed** (`b083948`) | `allowExpiredTerm` is now limited to a Cloud v3 request whose requested term extends into the future; every other amendment path evaluates expiry normally. The inspector also refuses the exception for non-Cloud payloads. Signature/canonical/NotBefore/identity checks remain fatal. Regressions: `ExpiredSignedCloudTermCanBeVerifiedAsRenewalBaseWithoutWeakeningIdentityChecks`, `ExpiredBaseExceptionRequiresCloudV3TermExtension`. |
| 8 | Non-NULL BaseSequence SQL/model/snapshot | **Fixed** (`ce5f258`) | Migration, EF model, model snapshot, and migration designer now explicitly require `BaseSequence IS NOT NULL`. SQL NULL-sequence rejection regression. |
| 9 | Unambiguous v3 fingerprint | Already Fixed | Structured JSON with sorted normalized arrays, not delimiter concatenation. `V3FingerprintNormalizesOrderAndFormattingButNotDelimiterBoundaries`. |
| 10 | Legacy v1/v2 fingerprint compatibility | Already Fixed | Legacy delimiter encoding preserved byte-for-byte; v3 alone uses structured encoding. `LegacyV1FingerprintRemainsByteForByteCompatible` (known hash `9FB9DEEB…02239`). |
| 11 | Shared Jalali date control | Already Fixed | All Subject module dates use `JalaliDateField`; no native date input. Jalali invalid-date Save regression and Chromium check. |
| 12 | Preserve Cloud Support/Updates dates | Already Fixed | Presence flags and explicit-null values are serialized. `preserves Cloud service dates and their explicit-null presence flags`. |
| 13 | Installation metadata across pagination | **Fixed** (`f8a0bc7`) | Catalog pages merge previously seen Installation records/options; detail restoration also records deployment metadata. v3 pagination unit regression and Chromium `pr923-browser-installation-pagination.png`. |
| 14 | Reason validation on all persisted paths | Already Fixed | Length/control-character validation precedes the v3-only required/non-empty rule. `VendorLicenseAmendmentRulesTests`. |
| 15 | Keyed retry before active conflict | Already Fixed | Active-line conflict rechecks the exact key/fingerprint and replays only a matching request. Existing uniqueness-race SQL coverage; code reviewed at current SHA. |
| 16 | Feature values in preview | Already Fixed | Subject and Company previews render enabled/count/enum values. `VendorApprovals.test.tsx` and Chromium preview screenshot. |
| 17 | Nested snapshot validation | Already Fixed + regression added | Null/invalid Company, nested features, ownership, module/term consistency, descriptors, and feature value shape are validated before render. New null-Company regression; existing malformed-feature regression. |
| 18 | v3 approval readiness assertion | Already Fixed | Mock returns `409 customer_enforcement_not_ready`; UI error and one-POST behavior asserted. |
| 19 | Invalidate stale confirmation | Already Fixed | Successful refresh clears confirmation; changed/disappeared approval requires reselection. `drops a stale confirmation when the pending approval version changes`. |
| 20 | Reject invalid snapshot, never approve | Already Fixed | `invalid` disables approval only; rejection retains permission/busy/version guards. Unit and Chromium rejection/double-submit checks. |
| 21 | Preserve v3 fields in list→edit adapter | Already Fixed | `BusinessLists.tsx` carries `formatVersion`, `subjects`, `deploymentModel`, and `planCode`. App list-edit regression. |

## Security / HTTP / SQL

- Cookie authentication is real in the HTTP fixture; mutations require antiforgery. Bearer-only antiforgery was not added.
- `VendorLicenseSubjectHttpIntegrationTests` uses the real HTTP pipeline and real SQL Server: anonymous 401, separate GET/POST permissions, missing antiforgery, 105-row pagination, PageSize clamp (100), PageNumber bound, Customer A/B filtering, body-owned Customer creation, no-detail-route GET/PUT/DELETE disclosure or mutation, explicit collection PUT/DELETE rejection with 405 + Allow, and generic error responses without Subject data.
- Vendor administrators are global control-plane operators, not tenant users. Customer filtering/body ownership is therefore explicit; there is no invented per-Customer identity claim. License/contract/installation ownership mismatches remain server-rejected.
- Existing HTTP integration coverage exercises real RowVersion success/replay conflicts and approval/resource staleness. SQL tests additionally race two DbContexts on the same opaque idempotency key.
- Latest local environment has no `dotnet`, Docker, or SQL Server. Local .NET/SQL execution is **Blocked by tooling**, not skipped silently. The required real SQL/HSM/PKCS#11 matrix is delegated to Vendor CI. The real Vendor CI SQL job at code SHA `b1d52f7` passed, including migration/constraint/idempotency-race, HTTP authorization/isolation/pagination, and PKCS#11 coverage. Earlier fixture errors were corrected rather than waived.
- Security review confirmed the fixed `CustomerConsumerReady=false` / `customer_enforcement_not_ready` gate, renewal-only expiry relaxation, unchanged signature/canonical/identity checks, no private-key material added, and no Production key/Staging/HSM readiness claim.

## Browser

Real Chromium, current React source, deterministic mocked `/api` responses. Passed: Cloud v3 edit/restoration, Subject/Company feature values, shared Jalali dates and Save guards, duplicate-submit suppression, Installation pagination metadata retention, obsolete Customer response isolation, amendment snapshot preview without detail GET, blocked v3 approval, invalid-snapshot approval rejection, valid rejection, and final double-click suppression. No page errors.

This is browser UI evidence, **not live authenticated API/SQL E2E**. Screenshots and reproduction details: `docs/handoffs/pr923-browser-verification.md`.

## Final gates

- Frontend: production build/typecheck passed; final full suite **399/399 passed**. The loaded Windows-worker TOTP reveal assertion was made deterministic by keeping its click and queued commit in one fake-timer `act`; assertions were not weakened.
- CI at code SHA `b1d52f7`: **all reported checks passed** — Vendor `build-test-package`, Windows signer/setup HTTP matrix, both checkpoint regressions, Windows publish guard, .NET `build-and-test`, `publish`, `publish-windows`, `e2e`, `client`, `publish-scripts`, `secret-scan`, CodeQL, Semgrep, and all language analysis jobs. CodeRabbit is skipping, not a failure. The documentation-only head commit re-runs the same checks; the final mission response records that result.
- Review threads: **20/20 resolved**. Each previously unresolved thread received an in-thread fix/evidence reply before resolution; no review or comment was deleted.
- Branch Protection: legacy `/branches/main/protection` returns HTTP 403, but branch metadata and repository rules are readable. `main` is protected; the active PR ruleset requires thread resolution, code-owner review, linear history, and checks `secret-scan`, `client`, `build-and-test`, `publish-scripts`. The working branch itself is not protected.
- Independent approval: no `APPROVED` review exists (`reviewDecision` is null). After thread resolution GitHub reports `mergeStateStatus=CLEAN`; no independent approval is claimed.
- Customer runtime v3: **Not Ready**, unchanged. No Staging/HSM/Production-key evidence was produced.
- Merge: pending only the documentation-head CI rerun; merge is permitted only if that final check set is green and GitHub still reports the PR mergeable.
