# Vendor PR audit and integration plan — 2026-11-28

- **Issue:** UNNUMBERED (audit of open Vendor PRs; no new Issue number was invented)
- **Scope:** Verify the real state of all open Vendor pull requests, review the implementation (not the
  descriptions), and define a safe merge order.
- **Coordination status:** another agent (referred to below as **GLM**) is actively working on all four
  open Vendor PRs. Per the highest-priority coordination instruction, this document is **read-only
  analysis**. No branch was pushed, rebased, or merged, and no file owned by an active PR was modified.
- **Branch of this document:** `arena/e680e956-accounting` (new file only; `docs/WORK_LOG.md`,
  `docs/INDEX.md`, `docs/PROJECT_STATUS.md` were deliberately **not** edited because every open Vendor
  PR modifies them).

Legend for status words follows `docs/INDEX.md` (D-030): `Verified` requires actual execution evidence.

---

## 1. Verified PR inventory (GitHub API, 2026-11-28)

| PR | Title | Base | Head commit | Size | Mergeability | Required checks | Review | Unresolved threads |
|---|---|---|---|---|---|---|---|---|
| [#811](https://github.com/hamidreza1394/Accounting/pull/811) | feat(vendor): track license amendment delivery and signed acknowledgements | `main` | `1e81090c` | +3004/−12, 21 files | `MERGEABLE` / **`BLOCKED`** | all green | none | **4** |
| [#812](https://github.com/hamidreza1394/Accounting/pull/812) | feat(vendor): surface amendment delivery state and packet export in the sales workspace | `feat/vendor-amendment-delivery-ack` | `6cb0d038` | +142/−20, 12 files | `MERGEABLE` / `CLEAN` | all green | none | 0 |
| [#813](https://github.com/hamidreza1394/Accounting/pull/813) | fix(vendor): route local startup to setup or sign-in | `main` | `45c80947` | +186/−3, 6 files | `MERGEABLE` / `CLEAN` | all green | none | 0 |
| [#815](https://github.com/hamidreza1394/Accounting/pull/815) | fix(vendor): streamline local first-run setup and admin bootstrap | `main` | `0102df1a` | +304/−43, 17 files | `MERGEABLE` / **`BLOCKED`** | **4 cancelled** | none | **3** |

No other open PR exists in the repository; no PR is a draft. `#812` is **stacked** on `#811`.

### 1.1 Why the two `BLOCKED` PRs are blocked (from the actual ruleset, not inference)

Ruleset `main-protection` (id `27182756`, active on `refs/heads/main`):

- `pull_request`: `required_approving_review_count = 0`, **`require_code_owner_review = true`**,
  **`required_review_thread_resolution = true`**, linear history, allowed merge methods merge/squash/rebase.
- `required_status_checks`: `secret-scan`, `client`, `build-and-test`, `publish-scripts` (Actions integration 15368).
- A second ruleset (`Copilot review for default branch`) also requests Copilot review on pushes.

`CODEOWNERS` covers `/Vendor/`, `Vendor.sln`, `/tests/Vendor.Host.Tests/`, `/Licensing.Contracts/`, and
the two workflows — all owned by `@hamidreza1394`.

| PR | Blocking reason(s) — verified |
|---|---|
| #811 | **4 unresolved review threads** (`required_review_thread_resolution`). Required checks are green. |
| #815 | **3 unresolved review threads** + **all four required checks are `cancelled`** (not failed) on head `0102df1a`. |
| #812 | Main protection does not apply (base is a feature branch). It is logically **blocked by #811**; after retargeting to `main` it inherits the same required checks and thread rules. |
| #813 | `CLEAN`: no unresolved threads, all required checks green. |

**Observed behaviour of the CODEOWNERS rule (do not overstate):** `require_code_owner_review` is enabled and
`CODEOWNERS` maps `/Vendor/`, `Vendor.sln`, `/tests/Vendor.Host.Tests/`, `/Licensing.Contracts/` and the two
workflows to `@hamidreza1394`. Yet **no PR in this set has any approval** (`reviewDecision = null`,
`latestReviews` contains only a CodeRabbit comment), and #813 — which changes `/Vendor/…` files — is still
reported `CLEAN`. Conclusion from the API evidence: the unresolved-thread rule and the cancelled required
checks are the actual blockers today; whether a code-owner approval is additionally enforced (and whether the
author being the sole code owner makes it unsatisfiable) is **not** verifiable from the available surface and
must be confirmed by the repository owner before merging. This audit does not claim a review requirement that
GitHub is not showing.

### 1.2 The `cancelled` checks on #815 are a real blocker, not a flake

`.NET CI` run `46171729863` at head `0102df1a` was cancelled ~10 s after start (all 7 jobs `cancelled`),
and **no later run exists for that SHA**. The required contexts `secret-scan`, `client`,
`build-and-test`, `publish-scripts` therefore never reported success. Vendor CI, CodeQL, Semgrep and
CodeRabbit on the same SHA are green. Re-running `.NET CI` on the head commit is required before any merge
decision; this audit did not trigger it because it changes another agent's PR state.

---

## 2. Independent technical review

Method: read every changed file at the PR head commit (`git show <ref>:<path>`), read the surrounding
callers/contracts on `main`, and re-derive the behaviour instead of trusting the PR description or
CodeRabbit. Frontend behaviour was executed; backend behaviour was **not** executed (see §3).

### 2.1 #811 — Amendment delivery / signed ACK (backend)

**What is genuinely good (verified):**

- Lifecycle `Issued → Delivered → Applied|Rejected` is explicit; `Applied` is only reachable from a
  validated signed acknowledgement, never from delivery.
- Nonce: `RandomNumberGenerator.GetHexString(64, lowercase: true)` = 256 bits, shape-checked on re-export.
- ACK endpoint (`POST /api/vendor/license-amendment-requests/{id}/acknowledgement`) is `AllowAnonymous`
  + dedicated rate limit, authenticated **only** by a deployment trust-store key — an unknown `KeyId`
  returns 401 *before* any database access; an invalid/mismatched ACK never mutates state.
- Bindings are correct: request id, per-delivery nonce, delivered payload SHA-256, `CustomerNumber`,
  `InstallationCode`. First ACK wins; an identical signed retry is idempotent; a different digest gets
  409. Only digest/key/result/timestamps are persisted — never the envelope.
- Delivery re-verifies the stored envelope (kid/alg/payload hash) before exporting, is operator-gated
  (`LicensesIssue` + antiforgery), and is `no-store`. State + audit commit in one transaction.
- Customer rejection codes are a closed allowlist; unknown codes fail closed.

**Findings:**

**A1 — Major (data/operations): pre-upgrade `Issued` amendments can never be delivered and permanently
block their order line.**
`20261128161909_…` adds `IssuedSequence` as nullable with **no backfill**; `VendorLicenseAmendmentDeliveryService`
returns `amendment_envelope_missing` when it is null, and `VendorLicenseAmendmentRules.BlockingStatuses`
still contains `Issued`. There is no operator transition out of `Issued`. A live database that already has
issued amendments therefore inherits undeliverable rows that also prevent any new amendment for the same
line. The PR text ("upgrade path runs on live data without a rebuild") does not cover this.
Required before merge: an explicit policy — (a) backfill where provable from
`VendorSignedLicenseEnvelopes(LicenseId, Sequence)` using the approval record, or (b) an audited operator
"abandon" transition `Issued → Failed` so the line can be retried, or (c) a documented, owner-approved
manual remediation runbook. This matches the unresolved CodeRabbit thread on the migration.

**A2 — Major (rollback): `Down` fails as soon as one delivery or ACK exists, and silently destroys ACK
evidence.** `Down` restores `CK_…_Status` without `Delivered`/`Applied` and without touching rows; SQL
Server validates existing rows when the constraint is added, so rollback throws on any used database, and
the dropped columns lose the ACK digest/result/timestamps. The handoff and `WORK_LOG` claim a
"fully reversible `Down`". Fix: define the downgrade policy in code (downgrade `Delivered → Issued`, and
`THROW` a clear error if any `Applied` row exists rather than corrupting state) and correct the docs.

**A3 — Medium (API semantics/concurrency):** the delivery endpoint reads the request **before** opening
the `Serializable` transaction and the handler always returns 409, ignoring `VendorLicenseAmendmentDeliveryResult.StatusCode`.
The race is not exploitable (EF `RowVersion` concurrency token turns the loser into `stale_row_version`),
but a concurrent duplicate delivery returns 409 instead of the documented idempotent re-export. Read the
row inside the transaction (as the ACK handler does) and honour `result.StatusCode`.

**A4 — Medium-low (replay fragility):** the replay digest is computed over
`JsonSerializer.Serialize(envelope)` — a re-serialization of the deserialized model, not the received
bytes. Idempotency of an "exact" retry therefore depends on model shape/serializer options never changing.
Hash the received `AcknowledgementJson` (+ `KeyId`) instead; that is stable and still binds signature bytes.

**A5 — Low (documentation):** `docs/WORK_LOG.md` groups untrusted-key ACKs with the 400 cases; the endpoint
returns 401 for an unknown key. (Also an unresolved thread.)

### 2.2 #812 — Amendment delivery UI (frontend)

Executed verification: `npm ci && npm run typecheck && npm test` at `6cb0d038` → **10 files / 84 tests
passed**, and `npm run build` reproduced the committed `Vendor.Host/wwwroot` bundle **byte-for-byte**
(`git status` clean afterwards). The bundle and source in this PR are consistent — this is the only PR
in the set with that property.

**B1 — Major (functional, verified by contract reading): the downloaded amendment packet is not a valid
`LicenseEnvelope`.**
Canonical contract: `Licensing.Contracts/LicenseEnvelope.cs` →
`record LicenseEnvelope(int FormatVersion, string Kid, string Algorithm, string PayloadJson, string SignatureBase64)`.
Every consumer deserializes it with `JsonSerializerDefaults.Web` (`CustomerLicenseImportService.cs:28,65`),
so the wire names are `formatVersion` / **`kid`** / `algorithm` / `payloadJson` / `signatureBase64`.
`VendorSales.tsx` builds the downloaded file as
`{ formatVersion, keyId, algorithm, payloadJson, signatureBase64 }` and obtains `keyId` from an unchecked
`as { … keyId: string }` cast. `keyId` does not bind to `Kid` (matching is case-insensitive only), so the
customer import deserializes `Kid = null` and `LicenseEnvelopeValidator` fails at `_keys.TryResolve(envelope.Kid, …)`.
Net effect: the operator downloads a packet the customer cannot apply.
The new test only asserts that a `Blob` was created, so it enshrines the bug instead of catching it.
Fix: emit `kid`, and assert the **content** in the test (e.g. `await blob.text()` and compare keys/values),
ideally by having the server return the canonical file bytes rather than rebuilding contract JSON in the client.

**B2 — Major (functional gap): the per-delivery nonce is never shown.**
The ACK validator binds `request.DeliveredNonce`, but `deliverAmendment()` reads `nonce` from the response
and never displays or copies it. The operator therefore cannot hand the customer the value the ACK must
contain, so the end-to-end flow cannot complete from the UI. Fix: render nonce, payload SHA-256 and
sequence in the delivery panel (LTR, monospace, copy action), and document the hand-off.

**B3 — Minor:** status/delivery text is rendered in two places with slightly different phrasing; once the
nonce panel exists, the per-line row should not duplicate the delivery metadata.

### 2.3 #813 — Local first-run navigation

- `launchUrl` changes from `development/database-setup` to `/`; the setup-only host redirects `/` itself,
  and full-host serves the SPA. Behaviour is consistent with the documented modes in
  `docs/VENDOR_DEVELOPMENT_SETUP_RUNBOOK.md`, which is accurate and explicitly scopes itself to
  Development/Windows.
- Adds `.field-hint` plus operator guidance in the embedded setup page; no security control is relaxed
  (loopback, console challenge, Origin, antiforgery, rate limit untouched).
- No backend or schema change; documentation-only elsewhere.
- **Verdict: technically clean**, but see C1 — it is functionally superseded by #815.

### 2.4 #815 — First-run setup and administrator bootstrap

**What is good:** password sign-in now resolves e-mail through `FindByEmailAsync` (normalized, unique) only
when the identifier contains `@`, keeping the generic failure message — no user-enumeration regression.
Bootstrap remains command-mode only, never accepts the secret as an argv value, still requires ≥32 bytes,
TOTP confirmation and audit; `bootstrap-admin` reuses the per-user saved runtime connection only when no
explicit configuration exists and exits with code 2 otherwise.

**C1 — Major (integration): #813 and #815 implement the same feature and edit the same files.**
Both change `Vendor/Vendor.Host/Development/StaticFiles/index.html`, `…/setup.css` and
`Vendor/Vendor.Host/Properties/launchSettings.json`; `launchSettings.json` is byte-identical in both,
while `index.html` and `setup.css` diverge. Merging both produces a conflict and two competing
first-run navigations. #815 is the functional superset (operator guide, next-step panel, runtime-identity
warnings); #813's unique value is the runbook. **One** procedure is prescribed for both PRs, matching
merge-order step 1: land **#815** as the single implementation and re-issue **#813** as documentation-only,
so its runbook still lands without a second competing implementation. The owner may instead choose the
inverse (land #813 with its code, then rebase #815 onto it and drop the duplicated hunks), but then step 1
changes with it; the two branches must never be merged as they stand, because that ships two first-run
navigations and conflicts on `index.html` and `setup.css`.

**C2 — Blocking (documentation/UX), three verified CodeRabbit `Major` findings, all unresolved:**
1. `Vendor/README.md:99` generates the bootstrap secret with the **static**
   `[Security.Cryptography.RandomNumberGenerator]::GetBytes(32)`. That overload exists only in .NET
   (Core) 2.0+; on Windows PowerShell 5.1 (Windows PowerShell, .NET Framework) the call fails before
   bootstrap starts. Visual Studio's default terminal on many machines is exactly that shell.
2. The documented flow stores a random secret in an environment variable **that the operator never sees**,
   while `VendorBootstrapCommand.RunAsync` prompts `Enter the one-time bootstrap secret:` via
   `ReadPassword` and rejects a mismatch. The documented sequence cannot complete.
3. The same gap is reproduced in the new login-page guide (`Vendor.Web/src/App.tsx`) and
   `Development/StaticFiles/index.html`.
Fix: use a PowerShell-5.1-safe generation snippet, place the value on the clipboard
(`Set-Clipboard $secret`) without echoing it, and instruct the operator to paste it at the prompt; state
the `pwsh` 7 alternative.

**C3 — Major (packaging, verified by execution): the React change is not in the served bundle.**
#815 edits `Vendor/Vendor.Web/src/App.tsx` (the first-admin panel) but does not regenerate
`Vendor/Vendor.Host/wwwroot`. A fresh `npm run build` at `0102df1a` produces different chunk hashes and a
different `index.html` than the committed bundle, so the hosted SPA will not show the new guidance.
Fix: rebuild `Vendor.Web` and commit `wwwroot` (as #812 did), or the change is invisible in the deployed app.

**C4 — Minor (test design):** `VendorLocalStartupConfigurationTests.VendorConsolePromptsAndMessagesContainAsciiOnly`
asserts on source text of two files. It is brittle (any legitimate localized console message fails it) and
does not verify behaviour. Acceptable as a short-lived guard, but it should be scoped to the specific
messages it protects or replaced by a prompt-output test.

### 2.5 Cross-cutting, verified repository findings (not caused by any open PR)

**D1 — The committed SPA bundle is not reproducible from `main`'s source.** Building `Vendor.Web` at
`0766208f` in this environment (Node 22.22.3) yields `index` 272,660 B vs the committed 272,477 B and
different chunk hashes. The same toolchain reproduced #812's bundle exactly, so this is not toolchain noise
in isolation, but it should be confirmed on the CI-pinned toolchain before being stated as a `main` defect.
Recommend a CI guard: build `Vendor.Web` and fail on `git diff --exit-code Vendor/Vendor.Host/wwwroot`,
which would have caught C3 as well.

**D2 — Persian typography does not meet the redesign brief.** `Vendor.Web/src/styles/index.css` declares
`font-family: Tahoma, "Segoe UI", sans-serif` with no `@font-face` and no font file anywhere in the
repository (verified: no `.woff2/.ttf` in `Vendor/`). "Locally available Persian font" therefore means an
OS fallback only. Many sizes are 8–12 px (`.sidebar-bottom` 8 px, `.metric small` 9 px, `.nav-caption` and
`.preview-badge` 10 px), which is below a comfortable enterprise density, and the login panel leans on
multiple gradients plus Latin `letter-spacing` on Persian labels. All of this is design work that must wait
until GLM releases the UI files (see §5).

**D3 — Positive security baseline (verified reads):** no secrets or default credentials are introduced by
any of the four PRs; no CDN/external font reference is added; cookies/antiforgery/permission gates are
preserved; the ACK and delivery endpoints fail closed; the bootstrap path still exposes no HTTP endpoint.

---

## 3. What was executed, and what was not (honest evidence)

Environment: Node 22.22.3 / npm 10.9.8 available; **no .NET SDK** (`dotnet` absent) and the SDK download
hosts are unreachable from this sandbox (`dotnetcli.azureedge.net`, `builds.dotnet.microsoft.com` → no
connection). SQL Server and Docker are unavailable.

| Command / check | Result | Where |
|---|---|---|
| `npm ci`, `npm run typecheck`, `npm test` | **PASS** — 10 files, 84 tests | detached worktree at `6cb0d038` (#812) |
| `npm run build` | **reproduces committed bundle exactly** (`git status` clean) | same |
| `npm ci`, `npm run typecheck`, `npm test` | **PASS** — 10 files, 84 tests | detached worktree at `0102df1a` (#815) |
| `npm run build` | **differs from committed bundle** (C3) | same |
| `npm run build` on `0766208f` | differs from committed bundle (D1) | detached worktree at `main` |
| `dotnet build` / `dotnet test` / SQL Server integration tests / EF migration check | **NOT RUN** — no SDK, no SQL Server | — |
| Browser screenshots of login/setup | **NOT RUN** — backend cannot be started without the SDK | — |

The worktrees were read-only detached checkouts used for measurement and were removed afterwards; no branch
was checked out or altered.

---

## 4. Dependency graph and recommended merge order

```
#813 ──┐ (overlaps; do not merge both as-is)
#815 ──┘
#811 ──► #812   (stacked: #812's base is #811's branch)
```

**Recommended order (after GLM finishes and the fixes below are in):**

1. **#815, then #813 as documentation-only** — the single procedure prescribed in C1. Never merge both
   code branches as they stand.
2. **#811** — after A1 (legacy `IssuedSequence` policy), A2 (downgrade policy), A3/A4 (hardening),
   A5 (doc), and the 4 threads resolved (§1.1 for the review-requirement caveat).
3. **#812** — after #811 is on `main`; retarget to `main`, then fix B1/B2, add the content assertion,
   rebuild `wwwroot`, and satisfy the review requirement the owner confirms.
4. **#815** — after C1–C3 and a re-run of the cancelled `.NET CI` on the head commit.

Do not merge #811 before A1/A2: the migration is additive and safe to apply, but its remediation and
rollback stories are undefined, which is exactly the "customer data is never lost" criterion.

---

## 5. What was intentionally not done

- **No pushes, rebases, force-pushes or merges on any of the four PRs.** All four are actively owned by
  another agent; the coordination instruction overrides the merge authorization.
- **No edits to any file changed by an open PR** — including `docs/WORK_LOG.md`, `docs/INDEX.md`,
  `docs/PROJECT_STATUS.md`, `Vendor/**`, `tests/Vendor.Host.Tests/**`. Only this new file was added.
- **No CI re-run** on #815's cancelled run (it mutates another agent's PR state).
- **No UI/UX implementation.** The files that would carry it (`Vendor.Web/src/**`,
  `Development/StaticFiles/**`) are actively modified by #812/#813/#815, so any redesign now would collide.
  The verified design gaps are recorded in D2 for a follow-up slice on a clean tree.

---

## 6. Final PR report

| PR | Title | Technical review | CI | Actions performed | Final status |
|---|---|---|---|---|---|
| [#811](https://github.com/hamidreza1394/Accounting/pull/811) | track license amendment delivery and signed acknowledgements | Reviewed; security design sound; **A1/A2 blocking**, A3/A4/A5 follow-ups | All required checks green; **BLOCKED** by 4 unresolved review threads | Read-only review; findings documented | **Blocked — protected (GLM) + 4 unresolved threads + A1/A2** |
| [#812](https://github.com/hamidreza1394/Accounting/pull/812) | surface amendment delivery state and packet export | Reviewed; **B1 (invalid envelope `keyId`), B2 (nonce not surfaced)** blocking; positive: bundle reproducible | Green; base is a feature branch | Read-only review **plus executed typecheck/test/build** | **Blocked by dependency (#811) + B1/B2** |
| [#813](https://github.com/hamidreza1394/Accounting/pull/813) | route local startup to setup or sign-in | Reviewed; clean; overlaps #815 (C1) | Green | Read-only review | **Ready but not merged — superseded/overlapping with #815; protected (GLM)** |
| [#815](https://github.com/hamidreza1394/Accounting/pull/815) | streamline local first-run setup and admin bootstrap | Reviewed; **C1 conflict, C2 unusable bootstrap docs, C3 stale bundle** | **Required checks cancelled** (no later run) | Read-only review **plus executed typecheck/test/build** | **Blocked — cancelled required checks + 3 unresolved threads + C1–C3** |

**No PR was approved, updated, or merged by this audit.** Every "green"/"cancelled"/"blocked" value above
comes from the GitHub API for the commit SHAs listed in §1; every code finding cites the file and the
mechanism that produces it.
