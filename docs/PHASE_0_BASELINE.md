# Phase 0 — Baseline (Snapshot of `main` @ c6e50ed)

Status: **Complete.** Working tree clean on branch `arena/3caba1c0-accounting`, HEAD = `c6e50ed` = `origin/main`.
This document is the persistent source of truth for the baseline state before Phase 1.

## 1. Hard constraints (must hold for the entire mission)
- `Vendor/Vendor.Host/Signing/VendorV3IssuanceGate.cs` returns `"customer_enforcement_not_ready"` for
  **every** v3 draft. It is a HARD code lock. Do NOT weaken or remove it. It is called from:
  - `VendorLicenseIssuanceService.cs:68`
  - `VendorLicenseAmendmentIssuanceService.cs:133`
  - `VendorProvisioningLicenseResolver.cs:159`
  - `VendorLicenseAmendmentEndpoints.cs:74`
- Vendor v3 issuance may only be enabled after real Customer V3 enforcement + an explicit owner rollout
  decision (D-137 rollout steps 1–4). Gate flip is NOT a Phase 1 deliverable.
- `Server:Licensing:RuntimeGate:Enabled=true` is mandatory; `Program.cs` / `LicenseRuntimeGateMiddleware`
  refuse to start/serve with it explicitly false.
- `DevelopmentLicenseBypass:EnableTrade` MUST be OFF at end of mission; verify the effective config.
  **Done (2026-12-18):** the bypass (service, validator, DI, gate branch, `developmentBypass` capability
  field, UI banner, appsettings/launcher keys) was removed entirely; the legacy key is inert and
  `TradeDevelopmentNoBypassHttpTests` proves Development keeps the full license gate.
- NO reset/hard-reset/force-push/stash/clean on existing work.
- NO secrets/keys/certs/passwords in repo/CI/logs/PR.
- NO removing/skipping tests to green CI; NO fake Stub/Mock as Production proof.
- NO Maker-Checker model (single operator + full Audit is approved).
- NO duplicate Migrations/Entities/Services/Contracts; no destructive rewrite of existing migrations.
- Every phase = independent branch + PR; each PR must reach green CI + resolved reviews + "Ready for Merge".
  The owner merges; never self-merge.

## 2. Customer V3 runtime enforcement — current state (all on `main`)
The Customer-side v3 enforcement code **already exists and is wired**, but every v3 envelope is rejected
fail-closed unless `Licensing:SubjectEntitlementEnforcement:Enabled=true` (default OFF).

| Layer | File | v3 behavior |
|---|---|---|
| Envelope validation | `Licensing.Contracts/LicenseEnvelopeValidator.cs` | `ValidateSubjectEntitlementPayload` runs v3 structural validation, DeploymentModel match to policy, canonical check; TEMPORARY guard rejects v3 payloads with empty/null `CompanyEntitlements` (IndividualScopeNotSupported) until D-141 Customer AccountingScope runtime exists. |
| Payload v3 validation | `Licensing.Contracts/LicensePayloadV3Validation.cs` | Full structural validation (subjects/companies/scopes/deployment-model rules, moduleTerms, dedicated/cloud access-until, trade-requires-company). |
| Import | `Server/Infrastructure/Licensing/CustomerLicenseImportService.cs` | Rejects v3 unless `SubjectEntitlementEnforcementOptions.IsEnabled`. Accepts only `Valid/ExpiringSoon/Restricted` status; Restricted (read-only) accepted, Grace NOT. Sequence/replay/downgrade/id-change guards present. SQL Server `sp_getapplock` for serialised import. |
| Runtime evaluation | `Server/Infrastructure/Licensing/CustomerLicenseRuntimeEvaluator.cs` | Re-validates stored envelope through `ICustomerLicenseEnvelopeValidator` every call (no cache); rejects v3 unless `IsEnabled`. `ValidatedPayload` private-init (cannot be manufactured). |
| Policy engine (pure) | `Licensing.Contracts/EntitlementPolicyEngine.cs` | v3 methods: `EvaluateCompanyV3`, `EvaluateModuleV3`, `EvaluateFeatureV3`, `EvaluateScopeV3` + scope variants. Subject→Company→Module/Feature. Cloud `accessUntilUtc` enforced; Dedicated perpetual. Trade denied for scopes (D-059). Seats (maxUsers) intentionally NOT evaluated for v3 (OD-35 open). |
| Module activation | `Server/Infrastructure/Access/CompanyModuleActivationService.cs` | `EvaluateSubsystemEntitlement` routes v3 → `EvaluateModuleV3`. Restricted mode: read allowed, writes blocked; Cloud expired blocks. `BuildModuleStateItem` computes `IsEffectivelyEnabled = IsLicenseEntitled && IsActivatedInCompany && !cloudRestricted`. No Development exemption exists: the Development Trade bypass was removed in #996 (2026-12-18). |
| Seat enforcement | `Server/Infrastructure/Licensing/CompanySeatEnforcementService.cs` | Opt-in (`Licensing:SeatEnforcement:Enabled`, default OFF). v3: company must be allocated from exactly one Subject; cap = per-company `MaxUsers` (OD-35 open, no Subject pool). Block-new; never deactivates existing members. SQL Server app-lock + SERIALIZABLE. |
| Provisioning apply | `Server/Infrastructure/Provisioning/CustomerProvisioningApplyService.cs` | Uses runtime evaluator as sole licence source; v3 company-bound packages validated via `CustomerCompanyEntitlementResolver`. Seat reservation joins the apply transaction. Acknowledgements signed via protected provider + verified offline. |
| First activation | `Server/Infrastructure/Licensing/LicensingActivationEndpoints.cs` + `FirstActivationOptions.cs` | `Licensing:FirstActivation:Enabled` (default OFF); auto-suppressed by ReverseProxy; time-boxed `EnabledUntilUtc`. Loopback-only (D-142). Cloud returns 501. → Phase 3. |
| Runtime gate | `Server/Infrastructure/Licensing/LicenseRuntimeGateMiddleware.cs` + `LicenseRuntimeGateOptions.cs` | Startup refuses `RuntimeGate:Enabled=false`. Middleware enforces gate. |
| DI | `Server/Program.cs` (405–534, 650–742) | `AddCustomerLicenseRuntimeEvaluator` (binds `SubjectEntitlementEnforcement` + validates on start with `LicenseRuntimeGateOptions` + explicit `DeploymentMode`); `CompanyModuleActivationService` scoped; `ICompanySeatEnforcementService` scoped; `FirstActivationOptions` bound; no `DevelopmentLicenseBypass` registration (removed in #996); `UseMiddleware<LicenseRuntimeGateMiddleware>`. |

## 3. Open blockers (from VENDOR_FINAL_COMPLETION_MATRIX.md)
- **L02** — Vendor V3 issuance + Customer runtime compatibility: **Partially Completed / Blocked**.
  Consumer/enforcement V3 evidence (scope/expiry/replay) + owner rollout decision still required.
  `customer_enforcement_not_ready` must remain until then.
- **B02** — L02 readiness + owner rollout permission: needs an *independent* Consumer/enforcement PR with
  HTTP **and** SQL negative **and** positive evidence; gate preserved.
- **L04** — Dedicated/Cloud independent module dates: complete in contract/validation; runtime blocked.
- **U01/U02** — Usage: open. **S03** — audit sink: open. **K01** — key ceremony: open. **D02** — two-host staging: open.
- **Q01** — integrated release readiness: Blocked until L02/P03/S03/K01/U01/U02/D02 resolved.

## 4. Test inventory (361 test files; relevant subsets)
- `tests/Licensing.Contracts.Tests/`: `EntitlementPolicyV3Tests`, `PayloadV3ContractTests`,
  `ScopeEntitlementContractTests`, `SubjectEntitlementEnvelopeValidatorTests`, `LicenseRevisionRulesV3Tests`,
  `EnvelopeValidatorTests`, `CompanyEntitlementContractTests`, offline-revocation validators.
- `tests/Template.Tests/`: `CustomerSubjectEntitlementEnforcementTests`, `CustomerV3EntitlementResolverTests`,
  `CustomerScopeRuntimeCoreTests`, `CompanySeatEnforcementTests`, `CustomerProvisioningSeatEnforcementTests`,
  `CompanyModuleActivationModelTests`, `CompanyModuleRuntimeGateTests`,
  `Integration/ModuleEnforcementHttpTests`, `Integration/TradeLicensedRuntimeHttpTests`, `Integration/TradeDevelopmentNoBypassHttpTests`,
  `Integration/*SqlServerTests`, `Licensing/FirstActivationHttpTests`, `Licensing/LicenseRuntimeGateTests`.
- `tests/Vendor.Host.Tests/`: `VendorV3SubjectEntitlementTests.CustomerHostHttp.cs` (real Customer Host
  import + restart + replay/downgrade + status recovery over SQL Server), `VendorV3SubjectEntitlementTests.*`
  (EndToEnd, FirstActivation, ProcessKill, ActivationRecovery, BundleEndpoint, CustomerImport),
  `VendorIndividualScopeDraftTests`, amendment/issuance SQL tests, Windows CNG signing tests.

## 5. Toolchain limits in this sandbox
- `dotnet` SDK is **NOT installed**; cannot build/test locally. CI runs only via `gh` GitHub Actions:
  - `dotnet.yml` (SQL Server 2022 service container) — required checks: secret-scan, client, build-and-test, publish-scripts.
  - `vendor-ci.yml` (includes windows-latest for TPM NV / CNG signer hardware-bound tests).
  - `semgrep.yml`.
- No local Windows/TPM/CNG → hardware-bound tests only execute in `vendor-ci.yml`.

## 6. Baseline conclusion for Phase 1
The Customer V3 **runtime enforcement code path is implemented and gated** on `main`. Phase 1's value is to
deliver an *independent*, reviewable, CI-green PR that (a) proves the fail-closed behaviour and the positive
v3 path with HTTP + SQL Server integration tests under `SubjectEntitlementEnforcement:Enabled=true`,
(b) proves v3 is rejected when the flag is OFF, and (c) **keeps `VendorV3IssuanceGate` closed**. The exact
boundary of the Phase 1 PR is confirmed with the owner before code changes are committed.
