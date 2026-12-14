# Handoff — Vendor error contract regression (PR #971)

- **Scope:** Vendor-only error contract Phase 4/5/6/7; no Customer backend, `Server/**`, or customer database migration changes.
- **Baseline:** `main@3891c50c74b0c41d6c469fff3de1ddd7e37accd1`; PR head before this fix: `9399bda5cb51b048ee9c1dd8fe32cb0c0f56cfac`.
- **Root cause from CI log:** `VendorSchemaGuardHostWiringTests.AutoMode_BlocksSignInUntilTheSchemaIsCurrent` asserted that the raw response body contains the legacy `schema_update_required` string. PR #971 migrated the schema guard to `ApiErrorResponses.WriteProblemAsync`, whose stable contract places the code in `errorCode` and `detail`, not legacy `error`. The 503 behavior itself remains required.
- **Minimal regression correction:** parse the JSON response and assert `errorCode == schema_update_required`; retain the existing 503 assertion. Do not weaken the schema guard or alter fail-closed behavior.
- **Documentation:** `docs/VENDOR_ERROR_HANDLING.md` records the contract-specific assertion.
- **Validation:** CI on the pre-fix PR head had Vendor CI failed in `build-test-package` → `Test Vendor solution` (1367 total, 11 failed, 1337 passed, 19 skipped); the observed repeated failures were the stale schema-guard body assertion. No local test was run in this execution. New CI must verify the fix.
- **Security/review limits:** PR #971 still has additional CodeRabbit findings (including response-buffer setup in middleware tests, preserving email recovery on transient DB 503, and frontend typecheck test typing). Those must be verified/fixed before merge. No secrets or credentials were added.
- **Additional valid Review finding fixed:** body-reading tests now install a `MemoryStream` because ASP.NET Core 10 `DefaultHttpContext.Response.Body` defaults to `Stream.Null`; the response writer itself was not at fault. Regression tests now read the actual bytes for JSON and plain-text writers.
- **Files:** schema-guard contract test, response-buffer tests, Vendor error-handling documentation, this handoff, Work Log and docs index.
- **Status:** implemented in PR branch; not yet Verified until fresh required CI completes.
