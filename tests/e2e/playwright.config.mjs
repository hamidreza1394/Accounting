// Browser E2E of a *published* Faranou server against a real SQL Server (CI job "e2e").
// Required environment:
//   FARANOU_E2E_PUBLISH  publish directory (scripts/publish.sh output)
//   FARANOU_E2E_SQL      connection string of the migrated + seeded E2E database
import { defineConfig, devices } from '@playwright/test';
import { mkdirSync, readFileSync } from 'node:fs';

const publish = process.env.FARANOU_E2E_PUBLISH;
const connectionString = process.env.FARANOU_E2E_SQL;
if (!publish || !connectionString) {
  throw new Error('Set FARANOU_E2E_PUBLISH and FARANOU_E2E_SQL (see tests/e2e/README.md).');
}

const state = JSON.parse(readFileSync(new URL('./.e2e-state.json', import.meta.url), 'utf8'));
const port = 5090;
const setupPort = 5091;
// LocalApplicationData of the setup-mode instance; .NET only reports the folder when it exists.
const setupData = `${process.env.RUNNER_TEMP ?? '/tmp'}/faranou-e2e-setup`;
mkdirSync(setupData, { recursive: true });

// The suite runs sequentially against one server and concentrates its traffic on the shared
// seeded installation administrator: audit views, role/membership administration and the HR
// endpoints all share the single `api-sensitive` partition (30 requests per 60 seconds per
// user in Production), so a fixed window fills up mid-suite and an unrelated spec receives
// an intermittent 429. Only this E2E server instance raises the limit; Production keeps the
// appsettings defaults and the rate-limit spec of the membership-workflow suite still proves
// that 429 rejection and the fixed window work (same pattern as RateLimiting__Login__PermitLimit
// in the webServer env below).
const apiSensitivePermitLimit = 100;
// The flood of the rate-limit spec reads the same value, so the spec and the server stay in step.
process.env.FARANOU_E2E_API_SENSITIVE_LIMIT = String(apiSensitivePermitLimit);

const browserHostEnv = {
  ASPNETCORE_ENVIRONMENT: 'Production',
  ASPNETCORE_URLS: `http://localhost:${port}`,
  AllowedHosts: 'localhost',
  ConnectionStrings__ConnectionString: connectionString,
  ApplicationSettings__MasterUsername: state.master.username,
  ApplicationSettings__MasterPassword: state.master.hash,
  // The runtime gate is mandatory: point the host at the installation seed.mjs licensed and
  // trust the verification key of that (real, signature-valid) envelope. Without both the
  // gate correctly keeps every normal route 503 and the suite could not run at all; nothing
  // about the gate is disabled or weakened here.
  Provisioning__InstallationId: state.license.installationId,
  [`Licensing__TrustedLicenseKeys__${state.license.kid}`]: state.license.publicKeySpkiBase64,
  [`Licensing__OfflineRevocation__TrustedKeys__${state.revocation.kid}`]: state.revocation.publicKeySpkiBase64,
  ...(process.env.FARANOU_E2E_TPM_NV_INDEX_OFFSET && process.env.FARANOU_E2E_TPM_NV_INDEX_AUTH_BASE64
    ? {
        Licensing__OfflineRevocation__Tpm__NvIndexOffset: process.env.FARANOU_E2E_TPM_NV_INDEX_OFFSET,
        Licensing__OfflineRevocation__Tpm__NvIndexAuthValueBase64: process.env.FARANOU_E2E_TPM_NV_INDEX_AUTH_BASE64,
        Licensing__OfflineRevocation__Tpm__LinuxDevicePath: process.env.FARANOU_E2E_TPM_DEVICE_PATH || '/dev/tpm0',
      }
    : {}),
  // The suite signs in many times from one address.
  RateLimiting__Login__PermitLimit: '1000',
  // The shared administrator account exceeds the Production api-sensitive allowance
  // (see the comment on apiSensitivePermitLimit above).
  RateLimiting__ApiSensitive__PermitLimit: String(apiSensitivePermitLimit),
};
// A missing or empty licensing entry makes the fresh browser host fail closed (503
// license_invalid) with no visible cause — every sign-in then times out in every test.
// Fail here, with the exact entry name, instead.
for (const [key, value] of Object.entries(browserHostEnv)) {
  if (value === undefined || value === null || value === '') {
    throw new Error(`The browser host environment entry '${key}' is empty or undefined.`);
  }
}
console.log(
  '[e2e] browser host licensing env entries:',
  Object.keys(browserHostEnv).filter((key) => key.startsWith('Licensing') || key.startsWith('Provisioning')).join(', '),
);

export default defineConfig({
  testDir: './specs',
  globalSetup: './lib/licensingPreflight.mjs',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  expect: {
    timeout: 15_000,
  },
  // In CI the github reporter turns every failure into an annotation of the run.
  reporter: process.env.CI ? [['github'], ['list'], ['html', { open: 'never' }]] : [['list'], ['html', { open: 'never' }]],
  use: {
    baseURL: `http://localhost:${port}`,
    locale: 'fa-IR',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: [
    {
      // The application as deployed: Production environment, published files, SQL Server.
      // The readiness probe is the gate-admitted operator recovery sign-in: the mandatory gate
      // keeps the plain sign-in page 503 until the installation is licensed AND its offline
      // revocation snapshot is TPM-anchored, so the plain URL would never turn healthy on a
      // runner without a TPM device. The recovery page answers 200 in every license state.
      command: 'dotnet Server.dll',
      cwd: publish,
      url: `http://localhost:${port}/Account/Login?ReturnUrl=%2Flicensing%2Factivation`,
      timeout: 120_000,
      reuseExistingServer: false,
      stdout: 'pipe',
      stderr: 'pipe',
      env: browserHostEnv,
    },
    {
      // A second instance without a connection string: the first-run setup page.
      command: 'dotnet Server.dll',
      cwd: publish,
      url: `http://localhost:${setupPort}/DatabaseSetup`,
      timeout: 120_000,
      reuseExistingServer: false,
      env: {
        ASPNETCORE_ENVIRONMENT: 'Production',
        ASPNETCORE_URLS: `http://localhost:${setupPort}`,
        AllowedHosts: 'localhost',
        LOCALAPPDATA: setupData,
        XDG_DATA_HOME: setupData,
      },
    },
  ],
});
