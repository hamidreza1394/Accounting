# Faranou — browser E2E tests

Real Chromium against a **published** server (Production environment) and a **real SQL Server**.
They run in CI (the `e2e` job of `.github/workflows/dotnet.yml`); the job:

1. starts SQL Server 2022 as a service container;
2. publishes with `scripts/publish.sh`;
3. creates the schema with `dotnet Server.dll --migrate`;
4. seeds random accounts/companies with `npm run seed` (passwords are generated per run and kept in
   the git-ignored `.e2e-state.json`);
5. applies a freshly generated, signed offline-revocation snapshot through the real Infrastructure-only API; the Customer host accepts it only when a TPM NV anchor is configured and advanced, and otherwise fails closed with `offline_revocation_unavailable` (the deterministic path on a runner without a TPM device);
6. runs `npx playwright test` (starts two server instances: one with the database, one in first-run
   setup mode).

The suite runs sequentially and concentrates its requests on the shared seeded accounts, so the
E2E instance of the server raises two rate limits through environment variables only
(`RateLimiting__Login__PermitLimit` and `RateLimiting__ApiSensitive__PermitLimit`, see
`playwright.config.mjs`). Production keeps the `appsettings.json` defaults, and the
membership-workflow spec still proves on every run that the sensitive limit really rejects with
429 at the configured permit count.

Local run (Linux only; disposable database and disposable software TPM only — the database name must start with FaranouE2E):

The TPM-backed variant of this flow runs in the separate `tpm-device-adapter` job, which is opt-in (`vars.FARANOU_TPM_RUNNER == 'true'`) and requires a self-hosted runner that exposes `/dev/vtpmx`. GitHub-hosted runner kernels do not ship the `tpm_vtpm_proxy` module (it lives in `linux-modules-extra`, which those images omit), so `/dev/vtpmx` never appears and a software vTPM cannot be presented as `/dev/tpmN` there; the default `e2e` job therefore runs without a TPM and asserts the fail-closed branch instead. When the dedicated job does run, it creates a fresh swtpm TPM 2.0 instance behind the Linux `tpm_vtpm_proxy` character-device interface, provisions a new NV Extend index, and passes that device to the production strict-device adapter. That validates the TPM command protocol and signed-revocation integration; it does **not** prove hardware-backed key isolation, firmware trust, or the physical TPM ceremony. Never point this E2E flow at a production TPM or reuse a persistent hardware NV index.

~~~bash
cd tests/e2e && npm ci && npx playwright install chromium
export FARANOU_E2E_PUBLISH=/path/to/publish
export FARANOU_E2E_SQL="Server=localhost,1433;Database=FaranouE2E;User Id=...;Password=...;TrustServerCertificate=True;Encrypt=True"

sudo modprobe tpm_vtpm_proxy
# Each run gets an isolated state directory and its own swtpm process.
state_dir="$(mktemp -d /tmp/faranou-e2e-swtpm.XXXXXX)"
swtpm_pid=''
cleanup_swtpm() {
  if [ -n "$swtpm_pid" ]; then
    sudo kill "$swtpm_pid" 2>/dev/null || true
    wait "$swtpm_pid" 2>/dev/null || true
  fi
  rm -rf -- "$state_dir"
}
trap cleanup_swtpm EXIT INT TERM
sudo swtpm chardev --tpm2 --vtpm-proxy --tpmstate dir="$state_dir" --ctrl type=tcp,port=2322 >"$state_dir/swtpm.log" 2>&1 &
swtpm_pid=$!
# Inspect "$state_dir/swtpm.log" and use the disposable /dev/tpmN device reported by swtpm.
export FARANOU_E2E_TPM_DEVICE_PATH=/dev/tpm0
sudo chmod 666 "$FARANOU_E2E_TPM_DEVICE_PATH"
nv_offset=86016
nv_auth_base64="$(openssl rand -base64 24 | paste -sd '' -)"
printf '%s' "$nv_auth_base64" | base64 --decode > "$state_dir/nv-auth"
TPM2TOOLS_TCTI="device:$FARANOU_E2E_TPM_DEVICE_PATH" tpm2_startup -c
nv_handle=$((0x01000000 + nv_offset))
TPM2TOOLS_TCTI="device:$FARANOU_E2E_TPM_DEVICE_PATH" tpm2_nvdefine -C p -P '' -p file:/tmp/faranou-e2e-nv-auth -s 32 -g sha256 -a 'nt=extend|authread|authwrite' "$nv_handle"
export FARANOU_E2E_TPM_NV_INDEX_OFFSET="$nv_offset"
export FARANOU_E2E_TPM_NV_INDEX_AUTH_BASE64="$nv_auth_base64"

ConnectionStrings__ConnectionString="$FARANOU_E2E_SQL" dotnet "$FARANOU_E2E_PUBLISH/Server.dll" --migrate
npm run seed
./check-servers.sh
npx playwright test
~~~

The CI workflow performs the same setup automatically and cleans up the vTPM process after the browser suite. The software TPM is a test transport only; production still requires the approved physical TPM NV-index ceremony.
The role-administration spec creates a separate installation administrator referencing the existing global `Admin` role
for its own run, using credentials generated in the ignored state file. It verifies authorization
against the live database, and removes its account, login/audit records and created company
role in a `finally` block, including on assertion failure. Shared Alice/Bob/admin accounts are not
changed. It uses the existing seeded companies, runs sequentially with the suite, and disables
trace/screenshots for this spec to avoid retaining its credentials or antiforgery token. As with
all E2E data, use a disposable database; hard process termination or loss of SQL connectivity can
prevent `finally` cleanup, so discard the database after the run.

The browser job is a required security check. On a runner without a TPM device it proves the deterministic fail-closed contract (`offline_revocation_unavailable`, 503) instead of skipping; the TPM device adapter itself is exercised by the opt-in `tpm-device-adapter` job (see above) and, at protocol level, by `Template.Tests.Licensing.Tpm2NvExtendRollbackAnchorSwtpmTests` over swtpm's socket server on every pull request. TPM-device coverage is not proof of hardware-backed key isolation or the physical TPM ceremony; those remain separate deployment checks. Do not replace the TPM anchor with a software counter, disable the runtime gate, or report a skipped TPM test as passed to make CI green.

## The user-profile spec (stage 3)

`specs/user-profile.spec.mjs` drives the seven-tab profile workspace of Issue #444 stage 3
against the published server and SQL Server: the HR link management (connect/disconnect
through the real HR endpoints), the inter-company membership request states (Pending,
Approved with the decider, Rejected with the reason), the effective permissions with their
source role, the D-073 §1 step-up session revocation (proven dead by the target user's next
401), the authentication history and the management change history. It also runs axe
(WCAG 2.x A/AA) on the opened tabs and writes real browser screenshots of every tab to
`artifacts/ui-preview/stage-3-profile/` (uploaded as the `stage-3-profile-screenshots`
artifact; never captured while the step-up dialog is open, so no credential can leak).
