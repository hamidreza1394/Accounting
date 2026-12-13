import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';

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

test('published-server check applies the snapshot through the infrastructure endpoint', () => {
  assert.match(serverCheck, /\/api\/v1\/licensing\/offline-revocation/);
  assert.match(serverCheck, /ApplicationSettings__MasterUsername/);
  assert.match(serverCheck, /ApplicationSettings__MasterPassword/);
  assert.match(serverCheck, /Licensing__OfflineRevocation__TrustedKeys__/);
  assert.match(serverCheck, /offline_revocation_unavailable/);
  assert.match(serverCheck, /value\.errorCode ===/);
  assert.match(serverCheck, /FARANOU_E2E_TPM_NV_INDEX_OFFSET/);
  assert.match(serverCheck, /FARANOU_E2E_TPM_NV_INDEX_AUTH_BASE64/);
});

test('browser host trusts the same revocation key and TPM NV configuration', () => {
  assert.match(browserConfig, /state\.revocation\.kid/);
  assert.match(browserConfig, /state\.revocation\.publicKeySpkiBase64/);
  assert.match(browserConfig, /Licensing__OfflineRevocation__Tpm__NvIndexOffset/);
  assert.match(browserConfig, /Licensing__OfflineRevocation__Tpm__NvIndexAuthValueBase64/);
  assert.match(browserConfig, /Licensing__OfflineRevocation__Tpm__LinuxDevicePath/);
});

test('CI provisions a fresh disposable TPM device and NV index for every browser run', () => {
  assert.match(workflow, /swtpm chardev --tpm2 --vtpm-proxy/);
  assert.match(workflow, /modprobe tpm_vtpm_proxy/);
  assert.match(workflow, /tpm2_nvdefine/);
  assert.match(workflow, /FARANOU_E2E_TPM_DEVICE_PATH=\\/dev\\/tpm0/);
  assert.match(workflow, /Licensing__OfflineRevocation__Tpm__LinuxDevicePath/);
  assert.match(workflow, /Stop disposable TPM 2\\.0 vTPM/);
  assert.doesNotMatch(workflow, /secrets\\.FARANOU_E2E_TPM_/);
});

test('browser regression fails rather than silently skipping without its TPM device', () => {
  assert.match(workflow, /Browser tests \\(TPM-backed vTPM required\\)/);
  assert.match(workflow, /disposable TPM 2\\.0 vTPM/);
  assert.match(workflow, /exit 1/);
  assert.doesNotMatch(workflow, /Browser tests \\(TPM-backed vTPM required\\)[\\s\\S]*?exit 0/);
});
