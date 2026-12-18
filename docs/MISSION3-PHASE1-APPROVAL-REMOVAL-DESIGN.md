# Mission 3 — Phase 1 design: remove unnecessary human approval from activation, issuance and status changes

Status: **approved by the owner; step 1a-1 implemented** (see §12)
Owner decision this design implements: one Vendor operator exists (the owner). Registration and
activation of an installation need **no human approval**. Validation and signed-response generation
are automatic. Offline (signed request file → automatic validated signed response) and Online (API
request → automatic validated response) are the two target modes.
Chosen scope: **activation (provisioning) + license issuance/revocation + customer/installation status
changes become automatic.** Payment verification (D-108) and license-amendment issuance keep their
approval workflow (owner confirmed: amendments stay approved).

---

## 1. What is removed vs. what stays

| # | Today | After Phase 1 | Kind |
|---|-------|---------------|------|
| 1 | `POST /api/vendor/approvals/status-change` creates a Pending approval for a customer/installation status transition | **removed**; `POST /api/vendor/customers/{id}/status` (today `409 approval_required`) and `POST /api/vendor/installations/{id}/status` become the real, audited, permission-checked action | human approval |
| 2 | `POST /api/vendor/provisioning-requests/{id}/approval-request` then `POST /api/vendor/approvals/{id}/decision` signs the provisioning package | **replaced by** `POST /api/vendor/provisioning-requests/{id}/issue`: same validation, signed immediately, `AwaitingSigner → PendingDelivery` | human approval |
| 3 | `POST /api/vendor/licenses/{id}/approval-request` (`issue`/`revoke`) then a decision signs the envelope | **replaced by** `POST /api/vendor/licenses/{id}/issue` and `POST /api/vendor/licenses/{id}/revoke` | human approval |
| 4 | `GET /api/vendor/approvals/pending/customer/{id}` tri-state lookup + `PendingElsewhere` | **removed** with the status-change approval workflow (this is exactly what PR #993 added) | human approval recovery |
| 5 | Payment verification approval (`salesOrderPayment`, `vendor.payments.verify`) | unchanged | business workflow (D-108) |
| 6 | License amendment approval (`licenseAmendment`) | unchanged | business workflow |
| — | Permissions, MFA/active-admin base policy, resource-scoped authorization, antiforgery, `no-store`, RowVersion concurrency, transition allow-list, payload/hash/binding/signature validation, fail-closed signer, audit, tenant/company isolation, idempotency | **unchanged — not one of these is weakened** | security |

Rationale, in one line each:

- The approval row never added a second human: `canSelfApprove = approval.RequestedByUserId == actor.Id`
  (`VendorApprovalEndpoints.cs:314-318`, D-109), and no `ReviewedByUserId != RequestedByUserId` rule
  exists anywhere in the codebase.
- The validation the owner wants to keep **already runs inside the issuance services**
  (`VendorProvisioningIssuanceService.cs:63-118`: target active, payload schema/hash, RequestId/Nonce/
  customer reference/installation code, freshly signature-verified license binding, parent reference;
  signer fail-closed with timeout). Only the *entry gate* is human.
- On the activation path the approval therefore costs two HTTP round trips, one Pending row, one visit
  to the approvals page — and buys no control that the permission check does not already give.

## 2. Target endpoint contract

### 2.1 Status change (direct, audited)

```
POST /api/vendor/customers/{id}/status        { targetStatus, rowVersion }
POST /api/vendor/installations/{id}/status    { targetStatus, rowVersion }
```
- Authorization: `vendor.customers.manage` / `vendor.installations.manage` **on the addressed resource**
  (same `VendorResourceDescriptor` policy as today); antiforgery required; every response path of both
  routes is `Cache-Control: no-store` — enforced by a route-scoped middleware in `Program.cs` that
  runs before authentication/authorization (so even the pre-handler `401`/`403` answers carry it, and
  the trailing-slash variant routing treats as the same endpoint is covered too), and re-asserted as
  the first statement of both handlers for their own `400/403/409/200` paths.
- Control order is part of the contract: no-store → antiforgery (`400 invalid_antiforgery_token`) →
  **resource authorization (`403`)** → `rowVersion` decoding (`400 invalid_row_version`) → row read →
  transition allow-list → write + audit. Authorization therefore precedes payload decoding: an
  unauthorized caller answers `403` regardless of the body shape, and `400 invalid_row_version` is
  only ever returned to callers the resource policy already accepted.
- Antiforgery is enforced by exception (`IAntiforgery.ValidateRequestAsync`, fail closed):
  a missing, stale or forged token answers `400 invalid_antiforgery_token`. The enforcement
  deliberately never converts the caller-supplied token material into a boolean that guards the
  authorization call — that user-controlled guard shape is the `cs/user-controlled-bypass`
  (CWE-807) finding the pre-1a-1 endpoints still carry; these two endpoints do not reintroduce it.
- `rowVersion` mandatory → `400 invalid_row_version` when it is missing, malformed or not exactly
  eight bytes, and `409 stale_row_version` on mismatch (today's conflict code, unchanged).
- Existence and authorization are one decision: an unknown or non-authorized id answers **`403`**
  (the resource policy fails before the row is read, so nothing about existence is disclosed).
  The `404` branch is unreachable except as a defense-in-depth guard for the read-after-authorize
  race; it is not part of the caller contract. Customer and installation behave identically.
- `VendorBusinessMutationRules.IsOperationalStatusTransitionAllowed` still decides `409
  invalid_status_transition`.
- One transaction: status update + `vendor.customer.status-changed` / `vendor.installation.status-changed`
  (same event codes the approved decision writes today) + correlation id. A failed audit append
  (e.g. a chain-integrity failure) aborts the transaction: the status change is rolled back, the
  row keeps its exact `RowVersion`, and no partial state survives.
- `200 { id, status, rowVersion }` — the fresh version lets the client refresh the row without a second
  call; a lost response is recoverable by re-reading the row (see §2.4).

### 2.2 License issuance / revocation (direct)

```
POST /api/vendor/licenses/{id}/issue    { rowVersion }
POST /api/vendor/licenses/{id}/revoke   { rowVersion }
```
- `vendor.licenses.issue` on the license resource; same `Draft → Issued` / `Issued → Revoked`
  allow-list (`409 invalid_license_transition`); serializable transaction; envelope signing unchanged.
- Errors already produced by the issuance service are preserved verbatim (`stale_row_version`,
  signer-unavailable, entitlement failures).
- Audit: `vendor.license.issued` / `vendor.license.revoked` (the issuance service already writes
  `vendor.license.issued`, `VendorLicenseIssuanceService.cs:146`); the wrapper events
  `vendor.approval.requested` / `vendor.approval.approved` disappear with the wrapper.

### 2.3 Provisioning activation (direct)

```
POST /api/vendor/provisioning-requests/{id}/issue   { rowVersion }
```
- Resource authorization exactly as today: `customers.manage` on the request's customer **and**
  `installations.manage` on its installation (`404` when either fails — no scope probing).
- `AwaitingSigner` only; otherwise `409 provisioning_request_not_awaiting_signer` (unchanged).
- Runs the same validation + signing inside one serializable transaction as
  `IssueApprovedAsync`, then `PendingDelivery`, `vendor.provisioning.signed`
  (`:210`) + `vendor.provisioning.package-ready`; `package/export` stays untouched.
- Idempotency by state: calling `issue` twice returns the same `409` the client already handles and the
  package stays exportable, so a lost response never blocks delivery.

### 2.4 Unknown outcome (carried over from PR #993, still needed)

A direct mutation can still be committed while its response is lost. The client rule stays:
on transport failure / 5xx / unparseable body it **refreshes the row** instead of retrying blindly.
If the refreshed row already shows the target status, the operation is treated as done and the
refresh stops there. **Otherwise the client must not retry automatically with the fresh version:**
a retry can undo a concurrent change another session legitimately made after the lost response
(suspend committed but unanswered → the same operator reactivated from another tab → an automatic
retry would re-suspend). The refreshed state is surfaced to the operator instead, and any further
change is a new, deliberate, confirmed action on the direct contract. No client ever claims success
it did not see, and no retry silently reverses someone else's committed decision.

## 3. Data model — no migration

- `VendorApprovalRequests` **stays** (payment + amendment still use it), so **no migration, no entity
  removal, no table rename**. Pending rows of the removed kinds simply stop being produced.
- The unique Pending index stays as-is; it now guards only payment/amendment.
- One correctness fix in the domain comment: `VendorApprovalRequest` says "two-person approval request"
  and must say "single-operator approval request (D-109)" — a comment change, not schema.
- Leftover rows created before the change remain readable/decidable (the decision endpoint keeps
  handling `customer`/`installation`/`license`/`provisioning` for a transition period) — the removal is
  additive-safe: new code stops creating them, existing ones can still be decided or ignored. This is
  deliberately kept so a deployment never has an undecidable Pending row; the follow-up phase deletes
  the dead branches once no rows remain.

## 4. Service changes (backend)

1. `VendorProvisioningIssuanceService`: extract the current validation+signing body into a private
   `IssueCoreAsync(request, expectedRequestVersion, actorUserId, comment, correlationId, ct)`; keep
   `IssueApprovedAsync` (legacy rows) calling it wrapped in the approval decision, and add
   `IssueAsync(...)` for the direct path. **Both call the identical validation code** — no second,
   weaker path.
2. `VendorLicenseIssuanceService`: same split (`IssueCoreAsync` + `IssueAsync`/`RevokeAsync`).
3. `VendorBusinessEndpoints`: replace the `409 approval_required` stubs with the real handlers (§2.1).
4. `VendorApprovalEndpoints`: drop `POST /status-change` and `POST /licenses/{id}/approval-request`;
   keep `GET /pending/customer/{id}` only while legacy rows exist (then delete with PR #993's code);
   `PermissionFor` no longer needs `customer`/`installation`/`license`/`provisioning` branches for new
   requests.
5. No new permission, no new policy, no bypass flag, no environment switch.

## 5. Frontend changes

| file | change |
|---|---|
| `components/CustomerStatusDialog.tsx` | 690 → ~180 lines: one `POST` with `rowVersion`, `409` handling (`stale_row_version` → refresh + retry with the new version, `invalid_status_transition` → message), unknown-outcome refresh, generation guard kept. Lookup, `PendingElsewhere`, retention and `onOpenApprovals` disappear with their subject. |
| `BusinessLists.tsx` | calls the direct status endpoint; the approvals hand-off prop disappears; adoption of the new `rowVersion` from the response. |
| `ProvisioningForm.tsx` | one «فعال‌سازی و امضای بسته» action instead of request+decide; package export unchanged. |
| `CustomerSetupWizard.tsx` | license issuance becomes one `POST /licenses/{id}/issue`. |
| `VendorApprovals.tsx` | keeps rendering payment + amendment approvals; status/license/provisioning branches removed. |
| `VENDOR_UI_NAVIGATION.md` | §2.1/§2.2 replaced by the direct-action contract. |

## 6. Tests — replaced, never deleted

Every guarantee the removed code carried gets a test on the new path (RED first):

- Status change: success + audit event, `403` without the resource permission (existence is never
  disclosed through HTTP), `409 stale_row_version`, `409 invalid_status_transition`, tenant isolation,
  unknown-outcome refresh (frontend), retry with the fresh version, generation guard (superseded cycle
  writes nothing).
- License issue/revoke: allowed transitions, signer-unavailable failure keeps `Draft`, audit, concurrency.
- Provisioning issue: `AwaitingSigner` only, validation failures unchanged (`provisioning_payload_invalid`,
  `..._hash_mismatch`, `..._license_binding_required`, `..._target_inactive`), signed package exports,
  second `issue` is a handled conflict, no approval row created.
- Regression guards kept: D-108 payment flow and amendment approvals pass untouched.
- Frontend suites touched: `CustomerStatusDialog.test.tsx` (21 → rewritten), `BusinessLists.customers.test.tsx`
  (10), `App.customerApprovalRemount.test.tsx` (2, replaced by direct-action remount cases),
  `VendorApprovals` tests. Backend: `VendorCustomerMutationHttpIntegrationTests` (7 `status-change`
  sites), `VendorBusinessMutationAuthorizationIntegrationTests`, `VendorPermissionAuthorizationTests`,
  `VendorCustomerSetupHttpIntegrationTests`, provisioning/payment SQL suites.
- No test is removed to make CI green: a test is either replaced by an equivalent one on the new
  contract or it keeps running unchanged.

## 7. What the owner keeps gaining from this

- Offline mode becomes expressible: customer request → import → automatic validation → signed response,
  with nothing to click except the import itself.
- Online mode: an incoming API request is displayed but needs no operator decision.
- The single operator's own workflow loses two round trips and a page visit per activation.

## 8. Risks and mitigations

| risk | mitigation |
|---|---|
| a weaker validation path appears by accident | one shared `IssueCoreAsync`; the legacy approval path and the direct path both call it; tests assert identical error codes |
| concurrent activation of the same request | serializable transaction + mandatory `rowVersion` + `AwaitingSigner` guard (unchanged) |
| lost response double-mutates | idempotency by state (§2.4) and RowVersion conflict |
| audit gap | business events (`vendor.*.status-changed`, `vendor.license.issued`, `vendor.provisioning.signed`) are the same ones written today; only `vendor.approval.*` wrappers disappear |
| legacy Pending rows stranded | decision endpoint keeps handling them for a transition period |
| PR #993 becomes dead code | explicit decision required (§10) |

## 9. Sequencing (RED-first, one small PR per step)

1. **1a — status changes direct** (customer + installation) + the frontend simplification; supersedes
   PR #993. Smallest step, biggest owner benefit, and it settles #993's fate.
2. **1b — license issue/revoke direct** (`CustomerSetupWizard` one call).
3. **1c — provisioning issue direct** (`ProvisioningForm` one action).
4. **1d — cleanup**: remove the now-unused approval branches, the lookup endpoint, `PendingElsewhere`,
   and (only then) the dead permission branches; update D-108/D-109 wording and `VendorApprovalRequest`.
5. Mission 3 proper (offline request import with retry/resume) starts after 1d, as a separate mission.

## 10. Decision needed on PR #993

Once 1a lands, #993's subject (recovering a Pending customer-status approval; `Pending`/`PendingElsewhere`/
`None`; the approvals link) no longer exists. Two honest options:

- **Close #993 as superseded** — its 5 commits and 24 resolved threads stay as the record of the audit;
  nothing is lost, and the repository does not carry unreachable recovery machinery. **Recommended.**
- **Merge #993 first, then remove it in 1a** — keeps the history linear and shows that the contract was
  correct, at the cost of shipping then deleting ~700 lines and 21 tests.

## 11. Owner answers (recorded)

1. **PR #993: merge first, then remove** — done: merged as squash commit `8b29390` on 2026-12-17. The
   tri-state lookup and the dialog recovery machinery stay in the tree until 1a-2 removes them together
   with the status-change approval route, so the repository never carries a half-removed workflow.
2. **License amendments keep their approval** — they are a deliberate pause before a signed entitlement
   change, and the owner did not include them in the removal scope.
3. **Offline import auto-issues** — import validates and signs in one transaction; the operator only sees
   the result. No "generate" click, no approval record.

## 12. Implementation log

### 1a-1 — direct status endpoints (this change)

- `POST /api/vendor/customers/{id}/status` and `POST /api/vendor/installations/{id}/status` implemented
  (`VendorBusinessEndpoints.cs`): antiforgery, resource-scoped `manage` permission, mandatory
  `targetStatus` + `rowVersion`, operational transition allow-list, one transaction, audit
  `vendor.customer.status-changed` / `vendor.installation.status-changed`, `200 { id, status, rowVersion }`.
- Antiforgery is enforced by exception (`ValidateRequestAsync` → `400 invalid_antiforgery_token`),
  not by a validity boolean derived from the caller-supplied token. `IsRequestValidAsync`-style
  guards turn the antiforgery outcome into user-controlled data sitting between the request and the
  `AuthorizeAsync` call — the `cs/user-controlled-bypass` (CWE-807) finding CodeQL raised against
  both new handlers (and that the older endpoints of this file still carry on `main`). Both new
  endpoints remove the pattern instead of suppressing or reordering anything: same fail-closed
  validation, same `400` contract, same control order (no-store → antiforgery → authorization → row
  version → read → transition → write+audit).
- Additive only: the approval route and the UI still exist in this step, so every previously green test
  keeps its subject. The two legacy assertions that expected `409 approval_required` from the direct
  endpoint now assert the real contract (`invalid_status_transition` for a body without `targetStatus`).
- New suite `VendorDirectStatusChangeHttpIntegrationTests` (real SQL Server), four tests:
  1. `StatusChangeIsDirectAuditedAndCreatesNoApprovalRequest` — anonymous `401`, missing **and forged**
     antiforgery material `400`, malformed/wrong-length/missing `rowVersion` `400`, stale version `409`,
     successful suspend/reactivate with a fresh version, replay `409`, invalid transitions `409`,
     installation path, `403` for an unknown id (no existence disclosure), **zero
     `VendorApprovalRequest` rows**, business audit events present, approval wrapper events absent, and
     the recovery lookup answering `None` (nothing left to recover).
  2. `DirectStatusChangeRequiresTheResourceSpecificManagePermission` — three separate operators:
     customer-only manage can move the customer but **not** the installation, installation-only manage
     can move the installation but **not** the customer, a read-only operator can move neither; each
     denied attempt mutates nothing, writes no status-changed audit event and creates no approval row.
  3. `ResourceEvaluatorNeverTrustsCallerSuppliedParentRelations` — the persisted evaluator accepts an
     installation only under its real customer relation (parent row must exist); forged, nonexistent,
     cross-permission, anonymous and empty-id descriptors fail closed.
  4. `FailedAuditAppendRollsBackTheDirectStatusChange` — a tampered audit-chain leaf aborts the append
     inside the shared transaction: the endpoint answers `5xx`, the customer keeps its suspended status
     **and its exact `RowVersion`**, and no additional audit row exists.

### 1a-2 — next (removal)

- Sequencing prerequisite (so a deployment never carries an undecidable Pending row, per §3):
  **first** stop creating new customer/installation status approvals (UI + `POST
  /approvals/status-change`), **then** keep the decision handler, `GET /pending/customer/{id}` and the
  recovery lookup available while any Pending customer/installation row may still exist, and treat
  "zero Pending rows of these kinds" as the gate before deleting the decision branches. Deciding a
  leftover row releases the unique Pending slot even after the direct path has shipped.
- Delete `POST /api/vendor/approvals/status-change`, the customer/installation branches of the decision
  endpoint, `GET /pending/customer/{id}` and the `customer`/`installation` cases of `PermissionFor`.
- Rewrite the status-change segments of `VendorCustomerMutationHttpIntegrationTests` to the direct calls
  (including the reviewer-operator, recovery-lookup and post-decision blocks that only existed to make
  the approval recoverable).
- Replace `CustomerStatusDialog` (690 → ~180 lines) and its 21 tests; drop the approvals hand-off in
  `BusinessLists`; replace `App.customerApprovalRemount.test.tsx` with a direct-action remount case;
  update `VENDOR_UI_NAVIGATION.md`.
