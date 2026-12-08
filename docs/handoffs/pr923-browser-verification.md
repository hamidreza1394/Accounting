# PR #923 — Real Chromium UI verification (2026-12-08)

## Scope and evidence limits

This is **real Chromium execution of the actual Vendor React application**, not a static mockup and not a reused E2E artifact. API responses were intercepted with deterministic, realistic control-plane fixtures because no live Vendor SQL Server/API was available in this workspace. Therefore this evidence verifies browser rendering and client interaction only; it is **not** live-backend E2E, SQL integration, Staging, HSM, Production-key, or Customer-runtime evidence.

Environment: headless Chromium from `@sparticuz/chromium`, Playwright Core, Vendor Vite dev server on port 5174. The bundled NSS/NSPR libraries were extracted to `/tmp/al2023/lib`; no repository runtime configuration was weakened. The temporary dev server was stopped after capture.

Reproduction script (workspace cache, not a product artifact): `.cache/ui-browser/capture-pr923.mjs`.

## Executed checks

- Opened a Cloud v3 Draft from the licenses list and verified `formatVersion`, Subjects, Company allocation, feature values, and deployment metadata survived the list-to-form adapter.
- Created a new v3 Draft, selected a Dedicated Installation, paged the Installation catalog, and verified the selection and Dedicated-derived kind survived. Started a delayed Subject POST for Customer A, switched to Customer B, and verified the obsolete response did not append Subject A.
- Rendered the actual `SubjectEntitlementsEditor` and `CompanyEntitlementsEditor`, including purchased modules, per-module Cloud access date, optional support/update dates, Subject/Company ownership, `MaxUsers`, and feature values.
- Confirmed there is no native `input[type="date"]` in the v3 form. Entered an impossible Jalali date and verified Save became disabled; entered a valid Jalali date and verified Save became enabled.
- Sent two synchronous Save clicks and verified exactly one update request was issued.
- Opened the Amendment preview directly from the approvals list with a reviewer that has no `vendor.licenses.read`; verified no amendment-detail GET occurred and the snapshot, BaseSequence, reason, Subject rights, Company allocation, and feature values rendered.
- Opened final approval confirmation and simulated the immutable server gate response `customer_enforcement_not_ready`; verified the explicit Persian blocked message.
- Opened a structurally invalid nested snapshot; verified Approve was disabled, Reject remained enabled, final rejection was allowed, and two synchronous final clicks produced only one decision request.
- No browser `pageerror` events were observed.

## Screenshots

- `docs/handoffs/pr923-browser-license-cloud-desktop.png`
- `docs/handoffs/pr923-browser-license-cloud-mobile.png`
- `docs/handoffs/pr923-browser-subject-company-editor.png`
- `docs/handoffs/pr923-browser-installation-pagination.png`
- `docs/handoffs/pr923-browser-amendment-preview-desktop.png`
- `docs/handoffs/pr923-browser-amendment-confirmation.png`
- `docs/handoffs/pr923-browser-invalid-snapshot-reject.png`

## Remaining gates

Live authenticated API/SQL browser E2E remains separate from this fixture-backed UI run. Staging, HSM, Production Private Key, approved independent review, Branch Protection verification, and Customer v3 enforcement readiness remain unproven. `CustomerConsumerReady=false` and `customer_enforcement_not_ready` remain unchanged.
