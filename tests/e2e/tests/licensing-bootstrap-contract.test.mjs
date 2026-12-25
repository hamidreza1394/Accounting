import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { spawnSync } from 'node:child_process';
import test from 'node:test';

import { dotNetRoundTripUtc, jsonEscapeDotNetDefault, serializeRevocationPayload } from '../lib/revocationCanonicalJson.mjs';

const root = new URL('../../../', import.meta.url);
const read = (relative) => readFileSync(new URL(relative, root), 'utf8');

const seed = read('tests/e2e/seed.mjs');
const serverCheck = read('tests/e2e/check-servers.sh');
const browserConfig = read('tests/e2e/playwright.config.mjs');
const workflow = read('.github/workflows/dotnet.yml');

test('E2E seed creates a fresh signed offline-revocation envelope', () => {
  assert.match(seed, /revocationPayloadJson/);
  assert.match(seed, /revocationExpiresAtUtc/);
  assert.match(seed, /revokedLicenseIds:\s*\[\]/);
  assert.match(seed, /revocationPrivateKey/);
  assert.match(seed, /dsaEncoding:\s*'ieee-p1363'/);
  assert.match(seed, /state\.revocation\s*=/);
});

test('E2E seed signs the byte-exact canonical revocation payload, not JSON.stringify output', () => {
  // The .NET validator re-serializes the parsed payload and compares Ordinal. Its Utf8JsonWriter
  // escapes the default-encoder characters (notably '+00:00' becomes '\\u002B00:00'), while
  // JSON.stringify keeps '+' literal. Signing JSON.stringify output made the real TPM-backed
  // applier answer HTTP 400 offline_revocation_payload_invalid, and the gate then refused every
  // sign-in with 503 license_invalid. The seed must go through the canonical builder.
  assert.match(seed, /serializeRevocationPayload\(\{[\s\S]*?revokedLicenseIds:\s*\[\]/);
  assert.doesNotMatch(seed, /revocationPayloadJson\s*=\s*JSON\.stringify/);
});

test('the e2e kids stay shell-export safe for the playwright-spawned browser host', () => {
  // The trusted-key configuration entries are keyed by the kid
  // ("Licensing__TrustedLicenseKeys__<kid>", "Licensing__OfflineRevocation__TrustedKeys__<kid>"),
  // and the browser host is spawned by playwright through "/bin/sh -c". POSIX shells do not
  // re-export environment entries whose names are not valid shell identifiers, so a kid with
  // '-' silently dropped the browser host's trust configuration and the mandatory gate answered
  // kid_unknown on every sign-in while every bash-spawned server stayed licensed. The seed must
  // keep both kids inside the shell-safe subset (letters, digits, underscores — still within the
  // resolver's accepted kid charset), and it must guard itself at seed time.
  const licenseKid = seed.match(/const licenseKid\s*=\s*'([^']+)'/)?.[1];
  const revocationKid = seed.match(/const revocationKid\s*=\s*'([^']+)'/)?.[1];
  assert.ok(licenseKid, 'the seed must define licenseKid');
  assert.ok(revocationKid, 'the seed must define revocationKid');
  assert.match(licenseKid, /^[A-Za-z0-9_]+$/, 'license kid must be shell-export safe');
  assert.match(revocationKid, /^[A-Za-z0-9_]+$/, 'revocation kid must be shell-export safe');
  assert.match(seed, /shellSafeKid\.test\(licenseKid\)/);
  assert.match(seed, /shellSafeKid\.test\(revocationKid\)/);
});

test('the canonical builder reproduces OfflineRevocationListValidator.Serialize byte-for-byte', () => {
  const payload = serializeRevocationPayload({
    listId: '0f5a3b2c-4d5e-6f70-8a9b-c0d1e2f3a4b5',
    sequence: 8,
    issuedAtUtc: new Date('2026-10-29T11:50:00.000Z'),
    expiresAtUtc: new Date('2026-11-05T12:00:00.000Z'),
    revokedLicenseIds: ['license-z', 'license-a', 'license-a'],
  });
  // Golden .NET vector: record order, no spaces, "O" instants, default-encoder escaping,
  // Ordinal-sorted duplicate-free license IDs. Any divergence breaks the Ordinal round-trip check.
  assert.equal(
    payload,
    '{"schemaVersion":1,'
    + '"listId":"0f5a3b2c-4d5e-6f70-8a9b-c0d1e2f3a4b5",'
    + '"sequence":8,'
    + '"issuedAtUtc":"2026-10-29T11:50:00.0000000\\u002B00:00",'
    + '"expiresAtUtc":"2026-11-05T12:00:00.0000000\\u002B00:00",'
    + '"revokedLicenseIds":["license-a","license-z"]}',
  );
});

test('a JSON.stringify revocation payload with a literal + is NOT canonical (regression)', () => {
  const issued = new Date('2026-10-29T11:50:00.000Z');
  const expires = new Date('2026-11-05T12:00:00.000Z');
  const inputs = { listId: '0f5a3b2c-4d5e-6f70-8a9b-c0d1e2f3a4b5', sequence: 8, issuedAtUtc: issued, expiresAtUtc: expires, revokedLicenseIds: [] };
  const stringifyStyle = JSON.stringify({
    schemaVersion: 1,
    listId: inputs.listId,
    sequence: inputs.sequence,
    issuedAtUtc: dotNetRoundTripUtc(inputs.issuedAtUtc),
    expiresAtUtc: dotNetRoundTripUtc(inputs.expiresAtUtc),
    revokedLicenseIds: [],
  });
  const canonical = serializeRevocationPayload(inputs);
  assert.notEqual(stringifyStyle, canonical);
  assert.ok(stringifyStyle.includes('+00:00'));
  assert.ok(!canonical.includes('+00:00'));
  assert.ok(canonical.includes('\\u002B00:00'));
});

test('the default-encoder escaper mirrors JavaScriptEncoder.Default', () => {
  assert.equal(jsonEscapeDotNetDefault('a+b <c> d&e f\'g "h" i\\j'),
    'a\\u002Bb \\u003Cc\\u003E d\\u0026e f\\u0027g \\"h\\" i\\\\j');
  assert.equal(jsonEscapeDotNetDefault('\b\t\n\f\r'), '\\b\\t\\n\\f\\r');
  assert.equal(jsonEscapeDotNetDefault('\u0000\u001F\u0085\u2028\u2029'),
    '\\u0000\\u001F\\u0085\\u2028\\u2029');
});

test('published-server check applies the snapshot through the infrastructure endpoint', () => {
  assert.match(serverCheck, /\/api\/v1\/licensing\/offline-revocation/);
  assert.match(serverCheck, /ApplicationSettings__MasterUsername/);
  assert.match(serverCheck, /ApplicationSettings__MasterPassword/);
  assert.match(serverCheck, /Licensing__OfflineRevocation__TrustedKeys__/);
  assert.match(serverCheck, /offline_revocation_unavailable/);
  assert.match(serverCheck, /value\.errorCode ===/);
  assert.match(serverCheck, /FARANOU_E2E_TPM_NV_INDEX_OFFSET/);
  assert.match(serverCheck, /FARANOU_E2E_TPM_NV_INDEX_AUTH_BASE64/);
  assert.match(serverCheck, /Licensing__OfflineRevocation__Tpm__LinuxDevicePath/);
});

test('published-server check parses before CI runs it', () => {
  // CI executes this script directly, so a syntax error makes the step fail with a bare exit code
  // and no diagnostic while the browser artifacts are never produced.
  const parsed = spawnSync('bash', ['-n', new URL('tests/e2e/check-servers.sh', root).pathname], {
    encoding: 'utf8',
  });
  assert.equal(parsed.status, 0, `check-servers.sh has a syntax error: ${parsed.stderr}`);
});

test('Infrastructure recovery sign-in posts the destination the gate actually reads', () => {
  // The gate resolves the recovery destination from the page property (ReturnUrl). Posting it as
  // ViewModel.ReturnUrl made the gate see no allowed destination, so the operator's valid
  // credentials were refused and the revocation snapshot could never be applied.
  assert.match(serverCheck, /--data-urlencode "ReturnUrl=\$activationDestination"/);
  assert.ok(!serverCheck.includes('--data-urlencode "ReturnUrl=/licensing/activation"'));
  assert.match(serverCheck, /^activationDestination="\/licensing\/activation"$/m);
});

test('the anti-forgery token is taken from an always-reachable surface', () => {
  // /api/v1/antiforgery/token is an API path, so the mandatory gate denies it while the
  // installation is unlicensed, and /licensing/activation is a static SPA without a form.
  // The recovery sign-in page always renders the field and is re-read after signing in, because
  // the request token must be bound to the authenticated identity.
  assert.ok(!serverCheck.includes('/api/v1/antiforgery/token'));
  assert.match(serverCheck, /curl -sS -c "\$cookieJar" -b "\$cookieJar" -o "\$activationHtml" \\\n\s+"http:\/\/localhost:5090\$recoveryUrl"/);
  assert.ok(!serverCheck.includes('"http://localhost:5090$activationDestination" \\'));
});

test('browser host trusts the same revocation key and TPM NV configuration', () => {
  assert.match(browserConfig, /state\.revocation\.kid/);
  assert.match(browserConfig, /state\.revocation\.publicKeySpkiBase64/);
  assert.match(browserConfig, /Licensing__OfflineRevocation__Tpm__NvIndexOffset/);
  assert.match(browserConfig, /Licensing__OfflineRevocation__Tpm__NvIndexAuthValueBase64/);
  assert.match(browserConfig, /Licensing__OfflineRevocation__Tpm__LinuxDevicePath/);
});

test('the pull-request browser suite runs against a real TPM device', () => {
  // The mandatory gate refuses every normal sign-in until the installation is licensed AND its
  // offline-revocation snapshot is TPM-anchored, so the browser suite cannot run without a TPM.
  // Hosted Azure kernels ship no tpm_vtpm_proxy module, so the e2e job provisions a disposable
  // swtpm: the character device when the module exists, CUSE otherwise. Either way the production
  // adapter gets a real /dev/tpmN; no software anchor is substituted for it. The servers consume
  // the kernel resource-manager node (/dev/tpmrm0): the raw vtpm-proxy device has intermittently
  // failed session-authenticated NV reads, while the provisioning ceremony never failed through
  // the RM node the job requires to exist.
  const e2eJobStart = workflow.indexOf('  e2e:');
  const tpmCommentStart = workflow.indexOf('  # TPM-backed revocation assurance.');
  assert.ok(e2eJobStart !== -1 && tpmCommentStart > e2eJobStart);
  const e2eJob = workflow.slice(e2eJobStart, tpmCommentStart);
  assert.match(e2eJob, /Provision a disposable TPM 2\.0 device for the browser suite/);
  assert.match(e2eJob, /modprobe tpm_vtpm_proxy/);
  assert.match(e2eJob, /swtpm cuse --tpm2 -n tpm0/);
  assert.match(e2eJob, /tpm2_nvdefine/);
  assert.ok(e2eJob.includes('FARANOU_E2E_TPM_DEVICE_PATH=/dev/tpmrm0'));
  assert.ok(!e2eJob.includes('FARANOU_E2E_TPM_DEVICE_PATH=/dev/tpm0'));
  // A missing device must fail the job instead of letting the suite run unlicensed.
  assert.match(e2eJob, /::error title=E2E TPM startup failed/);
  assert.ok(!e2eJob.includes('secrets.FARANOU_E2E_TPM_'));
  // The seed and the browser host read the same NV credentials from the job environment, and the
  // device must outlive every step that needs it: stopping it before the browser tests left the
  // suite running without a TPM, so every sign-in was fail-closed.
  const provisionAt = e2eJob.indexOf('Provision a disposable TPM');
  const serversAt = e2eJob.indexOf('Check that both server variants start');
  const browserAt = e2eJob.indexOf('npx playwright test');
  const stopAt = e2eJob.indexOf('Stop the disposable TPM');
  assert.ok(provisionAt !== -1 && provisionAt < serversAt && serversAt < browserAt && browserAt < stopAt);
});

test('every script the e2e job executes directly is stored executable', () => {
  // The job calls these by path, so a 100644 entry fails with "Permission denied" at run time.
  // Both regressions happened in this PR (check-servers.sh and the TPM provisioning ceremony).
  for (const relative of [
    'tests/e2e/check-servers.sh',
    'scripts/provision-offline-revocation-nv-index.sh',
  ]) {
    const mode = spawnSync('git', ['ls-files', '-s', relative], { cwd: root, encoding: 'utf8' })
      .stdout.trim().split(/\s+/)[0];
    assert.equal(mode, '100755', `${relative} must be stored as 100755, found ${mode}`);
  }
});

test('the hardware TPM adapter keeps its own opt-in job', () => {
  assert.match(workflow, /tpm-device-adapter:/);
  assert.match(workflow, /vars\.FARANOU_TPM_RUNNER == 'true'/);
  assert.match(workflow, /Stop the disposable vTPM/);
  assert.ok(!workflow.includes('secrets.FARANOU_E2E_TPM_'));
});

test('the TPM job fails closed when its prerequisite is missing', () => {
  const tpmJob = workflow.slice(workflow.indexOf('  tpm-device-adapter:'));
  assert.match(tpmJob, /if \[ ! -c \/dev\/vtpmx \]/);
  assert.match(tpmJob, /::error title=TPM runner prerequisite missing/);
  assert.ok(!tpmJob.includes('exit 0'));
});

// ---------------------------------------------------------------------------
// D-142 recovery loop: the Infrastructure import fallback of /licensing/activation.
// The gate routes unlicensed browsers to the activation page without credentials; the
// fallback must hand the operator the exact gate-admitted sign-in destination while the
// import endpoint itself stays Infrastructure-only. These source contracts run everywhere
// (`npm run test:contract`) so a lost link or a widened destination fails before the
// (slow) browser step.
// ---------------------------------------------------------------------------

const activationPage = read('ClientApp/src/components/LicenseActivationPage.tsx');
const activationPageTexts = read('ClientApp/src/components/licensing/licenseMessages.ts');
const gateMiddleware = read('Server/Infrastructure/Licensing/LicenseRuntimeGateMiddleware.cs');
const apiEndpoints = read('Server/Api/ApiEndpoints.cs');
const activationSpec = read('tests/e2e/specs/licensing-activation.spec.mjs');

test('the import fallback offers the exact gate-admitted infrastructure sign-in', () => {
  // The one destination the gate lets through while the installation has no usable license.
  // The destination is a named constant that the sign-in anchor renders, so the guard resolves the
  // constant and pins both its exact value and that an anchor really uses it (a literal href is
  // accepted too). A constant that nothing renders, or a different destination, still fails.
  const gateDestination = '/Account/Login?ReturnUrl=%2Flicensing%2Factivation';
  const constant = activationPage.match(/const (\w+) = '([^']*)';[^\n]*\n/g)
    ?.map((line) => line.match(/const (\w+) = '([^']*)'/))
    .find((match) => match[2] === gateDestination);
  const literalAnchor = activationPage.includes(`href="${gateDestination}"`);
  const constantAnchor = constant !== undefined && activationPage.includes(`href={${constant[1]}}`);
  assert.ok(
    literalAnchor || constantAnchor,
    `the fallback must render an anchor to exactly ${gateDestination}`,
  );
  // The fallback keeps explaining that the import itself is infrastructure-only (UI-02: the
  // sentence lives in the colocated text module the page imports and renders).
  assert.match(activationPageTexts, /فعال‌سازی مجوز فقط با حساب زیرساخت/);
  assert.match(activationPage, /operatorNote/);
});

test('the gate keeps the recovery sign-in limited to the two explicit destinations', () => {
  // D-142: exactly the operational recovery page and the activation page; nothing broader.
  assert.match(
    gateMiddleware,
    /InfrastructureRecoverySignInReturnUrls\s*=\s*\[\s*"\/licensing\/operational-commands",\s*ActivationPagePath\s*\]/,
  );
  assert.match(gateMiddleware, /public const string ActivationPagePath = "\/licensing\/activation";/);
});

test('the license import endpoint stays infrastructure-only', () => {
  assert.match(
    apiEndpoints,
    /MapPost\("\/licensing\/import", ImportCustomerLicenseAsync\)\s*\.RequireAuthorization\(policy => policy\.RequireClaim\("AccountKind", "Infrastructure"\)\)/,
  );
});

test('the licensing-activation browser spec drives the real recovery loop without mocking', () => {
  // The spec must assert the fallback link, the sign-in form and the operator landing; it must
  // never stub the server (Playwright route mocking would turn it into a smoke test).
  assert.match(activationSpec, /a\[href="\/Account\/Login\?ReturnUrl=%2Flicensing%2Factivation"\]/);
  assert.match(activationSpec, /#ViewModel_Username/);
  assert.ok(activationSpec.includes('activation$/i'), 'the spec pins the /licensing/activation landing');
  assert.ok(!activationSpec.includes('page.route'), 'the spec must not mock the server');
  assert.ok(!activationSpec.includes('page.evaluate(async'), 'the spec must not fetch through the browser');
});
