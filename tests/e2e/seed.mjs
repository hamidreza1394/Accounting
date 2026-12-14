// Seeds the E2E database (already migrated by "dotnet Server.dll --migrate") with uniquely
// generated accounts and companies, and writes the credentials to .e2e-state.json (git-ignored)
// for the tests and for the server start (Master credential). Passwords are random per run.
// It also installs a real, signature-valid license for the seeded installation: the runtime gate
// is mandatory (startup validation rejects Enabled=false), so the browser suite must run against a
// licensed host, exactly like a production installation after its license delivery.
//   FARANOU_E2E_SQL  connection string of the E2E database (its name must start with FaranouE2E)
import { createHash, generateKeyPairSync, pbkdf2Sync, randomBytes, randomUUID, sign } from 'node:crypto';
import { chmodSync, writeFileSync } from 'node:fs';
import sql from 'mssql';
import { dotNetRoundTripUtc, serializeRevocationPayload } from './lib/revocationCanonicalJson.mjs';

const connectionString = process.env.FARANOU_E2E_SQL;
if (!connectionString || !/Database=FaranouE2E/i.test(connectionString)) {
  throw new Error('FARANOU_E2E_SQL must point to a disposable database whose name starts with FaranouE2E.');
}

/** ASP.NET Core Identity PasswordHasher V3: PBKDF2-HMAC-SHA512, 100,000 iterations, 128-bit salt. */
export function hashPasswordV3(password, iterations = 100_000) {
  const salt = randomBytes(16);
  const subkey = pbkdf2Sync(password, salt, iterations, 32, 'sha512');
  const header = Buffer.alloc(13);
  header.writeUInt8(0x01, 0);
  header.writeUInt32BE(2, 1); // KeyDerivationPrf.HMACSHA512
  header.writeUInt32BE(iterations, 5);
  header.writeUInt32BE(salt.length, 9);
  return Buffer.concat([header, salt, subkey]).toString('base64');
}

const password = () => `E2e-${randomBytes(12).toString('hex')}`;
const suffix = randomBytes(3).toString('hex');

const state = {
  master: { username: `e2e-master-${suffix}`, password: password() },
  users: {
    alice: { username: `alice${suffix}`, password: password(), id: randomUUID(), active: true },
    bob: { username: `bob${suffix}`, password: password(), id: randomUUID(), active: true },
    carol: { username: `carol${suffix}`, password: password(), id: randomUUID(), active: false },
    dave: { username: `dave${suffix}`, password: password(), id: randomUUID(), active: true },
    erin: { username: `erin${suffix}`, password: password(), id: randomUUID(), active: true },
    // Several companies (a long name, two companies with the same name) and three fiscal years.
    frank: { username: `frank${suffix}`, password: password(), id: randomUUID(), active: true },
    // One company with one open period: enters directly; requests membership in company b (UI E2E).
    heidi: { username: `heidi${suffix}`, password: password(), id: randomUUID(), active: true },
    // A dedicated database-backed installation administrator for positive authorization E2E.
    admin: { username: `admin${suffix}`, password: password(), id: randomUUID(), active: true, roleId: randomUUID() },
  },
  // Used only by the isolated role-administration test; created and removed by that test.
  roleAdmin: { username: `ra${randomBytes(6).toString('hex')}`, password: password(), id: randomUUID() },
  companies: {
    a: { id: randomUUID(), name: `شرکت الف ${suffix}`, roleId: randomUUID() },
    b: { id: randomUUID(), name: `شرکت ب ${suffix}`, roleId: randomUUID() },
    c: { id: randomUUID(), name: `شرکت ج ${suffix}`, roleId: randomUUID() },
    d: { id: randomUUID(), name: `شرکت صنایع غذایی پارس‌آریا و همکاران (سهامی خاص) ${suffix}`, roleId: randomUUID(), nationalId: '10100123456' },
    e: { id: randomUUID(), name: `شرکت همنام ${suffix}`, roleId: randomUUID(), nationalId: '10200234567' },
    f: { id: randomUUID(), name: `شرکت همنام ${suffix}`, roleId: randomUUID(), nationalId: '10300345678' },
    g: { id: randomUUID(), name: `شرکت گ ${suffix}`, roleId: randomUUID() },
  },
  secretPeriodTitle: `دوره محرمانه ب ${suffix}`,
};
state.master.hash = hashPasswordV3(state.master.password);

const pool = await sql.connect(connectionString);
const now = new Date();

async function run(statement, parameters) {
  const request = pool.request();
  for (const [name, [type, value]] of Object.entries(parameters)) {
    request.input(name, type, value);
  }
  await request.query(statement);
}

await run(
  `INSERT INTO Roles (Id, Ordering, InsertDateTime, IsActive, UpdateDateTime, Name, Description)
   VALUES (@id, 10000, @now, 1, @now, N'Admin', NULL)`,
  { id: [sql.UniqueIdentifier, state.users.admin.roleId], now: [sql.DateTime2, now] },
);

for (const user of Object.values(state.users)) {
  await run(
    `INSERT INTO Users (Id, RoleId, Ordering, InsertDateTime, UpdateDateTime, IsActive, IsSystemic, IsProgrammer, IsUndeletable,
       IsProfilePublic, IsVisibleInContactUsPage, IsEmailAddressVerified, IsCellPhoneNumberVerified,
       Username, Password, FirstName, LastName, EmailAddress, EmailAddressVerificationKey)
     VALUES (@id, @roleId, 10000, @now, @now, @active, 0, 0, 0, 0, 0, 1, 0, @username, @password, @first, N'آزمون', @email, @key)`,
    {
      id: [sql.UniqueIdentifier, user.id], roleId: [sql.UniqueIdentifier, user.roleId ?? null],
      now: [sql.DateTime2, now], active: [sql.Bit, user.active],
      username: [sql.VarChar(20), user.username], password: [sql.VarChar(255), hashPasswordV3(user.password)],
      first: [sql.NVarChar(50), user.username.replace(/[0-9a-f]+$/, '')], email: [sql.VarChar(254), `${user.username}@e2e.test`],
      key: [sql.UniqueIdentifier, randomUUID()],
    },
  );
}

for (const company of Object.values(state.companies)) {
  await run(`INSERT INTO Companies (Id, Ordering, InsertDateTime, Name, NationalId, IsActive) VALUES (@id, 10000, @now, @name, @nationalId, 1)`,
    { id: [sql.UniqueIdentifier, company.id], now: [sql.DateTime2, now], name: [sql.NVarChar(200), company.name],
      nationalId: [sql.NVarChar(50), company.nationalId ?? null] });
  await run(
    `INSERT INTO CompanyRoles (Id, Ordering, InsertDateTime, CompanyId, Code, Name, IsSystemRole, IsActive)
     VALUES (@id, 10000, @now, @tenant, 'accountant', N'حسابدار', 0, 1)`,
    { id: [sql.UniqueIdentifier, company.roleId], now: [sql.DateTime2, now], tenant: [sql.UniqueIdentifier, company.id] });
}

async function member(user, company) {
  await run(
    `INSERT INTO UserCompanyMemberships (Id, Ordering, InsertDateTime, UserId, CompanyId, RoleId, IsActive, CreatedAtUtc)
     VALUES (@id, 10000, @now, @user, @tenant, @role, 1, @now)`,
    { id: [sql.UniqueIdentifier, randomUUID()], now: [sql.DateTime2, now], user: [sql.UniqueIdentifier, user.id],
      tenant: [sql.UniqueIdentifier, company.id], role: [sql.UniqueIdentifier, company.roleId] });
}

async function period(company, title, start, end, status = 1) {
  await run(
    `INSERT INTO FiscalPeriods (Id, Ordering, InsertDateTime, CompanyId, Title, StartDate, EndDate, Status)
     VALUES (@id, 10000, @now, @tenant, @title, @start, @end, @status)`,
    { id: [sql.UniqueIdentifier, randomUUID()], now: [sql.DateTime2, now], tenant: [sql.UniqueIdentifier, company.id],
      title: [sql.NVarChar(100), title], start: [sql.Date, start], end: [sql.Date, end], status: [sql.Int, status] });
}

const { alice, bob, carol, dave, frank, heidi, admin } = state.users;
const { a, b, c, d, e, f, g } = state.companies;
await member(alice, a);
await member(alice, c);
await member(bob, b);
// The installation administrator is also a member of b, so it enters the app directly (single company,
// single open period) and can act as a destination-company approver in the UI E2E.
await member(admin, b);
await member(heidi, g);
await period(g, 'سال مالی ۱۴۰۵', '2026-03-21', '2027-03-20', 1);
await member(carol, a);
await member(dave, c); // company without any fiscal period
// erin has no company at all
await period(a, 'سال مالی ۱۴۰۵', '2026-03-21', '2027-03-20', 1);
await period(a, 'سال مالی ۱۴۰۴', '2025-03-21', '2026-03-20', 2);
await period(b, state.secretPeriodTitle, '2026-03-21', '2027-03-20', 1);
for (const company of [d, e, f]) {
  await member(frank, company);
}

// Company d: three years (open, closed, archived). The two same-named companies share the open year;
// f also has the closed year, e an archived one only for 1403.
await period(d, 'سال مالی ۱۴۰۵', '2026-03-21', '2027-03-20', 1);
await period(d, 'سال مالی ۱۴۰۴', '2025-03-21', '2026-03-20', 2);
await period(d, 'سال مالی ۱۴۰۳', '2024-03-20', '2025-03-20', 3);
await period(e, 'سال مالی ۱۴۰۵', '2026-03-21', '2027-03-20', 1);
await period(e, 'سال مالی ۱۴۰۳', '2024-03-20', '2025-03-20', 3);
await period(f, 'سال مالی ۱۴۰۵', '2026-03-21', '2027-03-20', 1);
await period(f, 'سال مالی ۱۴۰۴', '2025-03-21', '2026-03-20', 2);

// ---------------------------------------------------------------------------
// The mandatory runtime gate evaluates the installed license envelope on every
// request (LicenseRuntimeGateMiddleware → CustomerLicenseRuntimeEvaluator →
// LicenseEnvelopeValidator), so nothing here disables, mocks or weakens the
// gate: it installs a genuine envelope that the production validator accepts.
// The payload is the byte-exact canonical v2 layout (PayloadDto order, camelCase,
// nulls omitted, .NET "O" round-trip instants) and the signature is ECDSA P-256
// over the exact payload bytes in the IEEE P1363 fixed-field format the customer
// host verifies (the same cross-language combination the runtime gate checks).
// CanonicalJson.SerializePayload uses UnsafeRelaxedJsonEscaping, so JSON.stringify's
// literal output matches it; the offline-revocation contract uses the stricter default
// encoder instead, which is why its payload goes through lib/revocationCanonicalJson.mjs.
// The trusted-key configuration entries are keyed by the kid ("Licensing__TrustedLicenseKeys__<kid>"),
// and the browser host is spawned by playwright through "/bin/sh -c": POSIX shells do not
// re-export environment entries whose names are not valid shell identifiers, so a kid with '-'
// would silently drop the very trust configuration the mandatory gate needs (this exact failure
// cost several e2e runs a kid_unknown the startup diagnostics finally named). The e2e kids stay
// shell-export safe: ASCII letters, digits and underscores only — still inside the resolver's
// accepted kid charset (alphanumeric, '-' and '_').
const shellSafeKid = /^[A-Za-z0-9_]+$/;
const licenseInstallationId = 'e2e-installation-0001';
const licenseKid = 'e2e_license_key';
const licenseId = 'e2e-license-00000001';
if (!shellSafeKid.test(licenseKid)) {
  throw new Error('The e2e license kid must be shell-export safe (ASCII letters, digits, underscores).');
}

const issuedAtUtc = new Date('2026-01-01T00:00:00.000Z');
const notBeforeUtc = new Date('2026-01-01T00:00:00.000Z');
// Canonical v2: no installation-wide subsystems; companyEntitlements required (empty list is
// valid). Nothing in the browser suite drives the trade module, whose activation is the only
// surface that consults company entitlements.
const payloadJson = JSON.stringify({
  formatVersion: 2,
  licenseId,
  installationId: licenseInstallationId,
  productCode: 'FARANOU',
  licenseKind: 'perpetual',
  issuedAtUtc: dotNetRoundTripUtc(issuedAtUtc),
  notBeforeUtc: dotNetRoundTripUtc(notBeforeUtc),
  graceDays: 0,
  sequence: 1,
  limits: { maxCompanies: 10, subsystems: [] },
  companyEntitlements: [],
});

const { privateKey: licensePrivateKey, publicKey: licensePublicKey } =
  generateKeyPairSync('ec', { namedCurve: 'P-256' });
const signatureBase64 = sign('sha256', Buffer.from(payloadJson, 'utf8'), {
  key: licensePrivateKey,
  dsaEncoding: 'ieee-p1363', // DSASignatureFormat.IeeeP1363FixedFieldConcatenation
}).toString('base64');
const licenseSpkiBase64 = licensePublicKey.export({ type: 'spki', format: 'der' }).toString('base64');
const envelopeJson = JSON.stringify({
  formatVersion: 1,
  kid: licenseKid,
  algorithm: 'ECDSA-P256-SHA256',
  payloadJson,
  signatureBase64,
});

// The envelope row is bound to an installation identity row (FK), mirroring what the real
// enrollment writes. The ProviderName/AssuranceLevel pair and the software-provider consent
// columns must satisfy the table's CHECK constraints; RowVersion is rowversion (database
// generated) and is omitted.
const licenseIdentityId = randomUUID();
const markerDigest = createHash('sha256').update(`faranou-e2e-${licenseInstallationId}`).digest('hex');
await run(
  `INSERT INTO InstallationIdentities
     (Id, Ordering, InsertDateTime, InstallationId, KeyId, KeyVersion, ProviderName, AssuranceLevel,
      OsInstallationMarkerDigest, PublicKeyFingerprint, PublicKeySubjectPublicKeyInfoBase64,
      SoftwareProviderRiskAcceptedAtUtc, SoftwareProviderRiskAcceptedBy, State, ProvisionedAtUtc)
   VALUES (@id, 10000, @now, @installationId, N'e2e-install-key-1', 1,
      N'Microsoft Software Key Storage Provider', N'SoftwareProtected',
      @markerDigest, @fingerprint, @spki, @now, N'e2e-seed', N'Current', @now)`,
  {
    id: [sql.UniqueIdentifier, licenseIdentityId], now: [sql.DateTime2, now],
    installationId: [sql.VarChar(128), licenseInstallationId],
    markerDigest: [sql.VarChar(64), markerDigest],
    fingerprint: [sql.VarChar(64), createHash('sha256').update(licenseSpkiBase64).digest('hex')],
    spki: [sql.VarChar(512), licenseSpkiBase64],
  },
);
await run(
  `INSERT INTO InstalledLicenses
     (Id, Ordering, InsertDateTime, InstallationIdentityId, InstallationId, LicenseId, Sequence,
      FormatVersion, Kid, Algorithm, PayloadJson, SignatureBase64, EnvelopeJson, PayloadDigest,
      ImportedAtUtc, State)
   VALUES (@id, 10000, @now, @identityId, @installationId, @licenseId, 1, 2, @kid,
      N'ECDSA-P256-SHA256', @payloadJson, @signatureBase64, @envelopeJson, @payloadDigest,
      @now, N'Current')`,
  {
    id: [sql.UniqueIdentifier, randomUUID()], now: [sql.DateTime2, now],
    identityId: [sql.UniqueIdentifier, licenseIdentityId],
    installationId: [sql.VarChar(128), licenseInstallationId],
    licenseId: [sql.VarChar(128), licenseId],
    kid: [sql.VarChar(128), licenseKid],
    payloadJson: [sql.NVarChar, payloadJson],
    signatureBase64: [sql.VarChar(128), signatureBase64],
    envelopeJson: [sql.NVarChar, envelopeJson],
    payloadDigest: [sql.VarChar(64), createHash('sha256').update(payloadJson, 'utf8').digest('hex')],
  },
);
// The server is pointed at the seeded installation and the matching trusted verification key;
// without both, the mandatory gate correctly keeps the host fail-closed.
state.license = {
  installationId: licenseInstallationId,
  kid: licenseKid,
  publicKeySpkiBase64: licenseSpkiBase64,
};

// The runtime evaluator also requires a fresh signed revocation snapshot whose highest accepted
// sequence is anchored in the TPM NV index. The test applies this envelope through the real
// infrastructure-only endpoint; it never writes a software substitute into the database.
// The payload must be byte-identical to OfflineRevocationListValidator.Serialize: its Utf8JsonWriter
// escapes the default-encoder characters (notably '+00:00' becomes '\\u002B00:00'), and the validator
// re-serializes and compares Ordinal before accepting. Signing JSON.stringify output here made the
// real TPM-backed applier answer HTTP 400 offline_revocation_payload_invalid (E2E regression).
// The revocation kid follows the same shell-export-safe rule as the license kid above: the
// browser host receives "Licensing__OfflineRevocation__TrustedKeys__<kid>" through "/bin/sh -c".
const revocationKid = 'e2e_revocation_key';
if (!shellSafeKid.test(revocationKid)) {
  throw new Error('The e2e revocation kid must be shell-export safe (ASCII letters, digits, underscores).');
}
const revocationIssuedAtUtc = new Date();
const revocationExpiresAtUtc = new Date(revocationIssuedAtUtc.getTime() + 30 * 24 * 60 * 60 * 1000);
const revocationPayloadJson = serializeRevocationPayload({
  listId: randomUUID(),
  sequence: 1,
  issuedAtUtc: revocationIssuedAtUtc,
  expiresAtUtc: revocationExpiresAtUtc,
  revokedLicenseIds: [],
});
const { privateKey: revocationPrivateKey, publicKey: revocationPublicKey } =
  generateKeyPairSync('ec', { namedCurve: 'P-256' });
const revocationSignatureBase64 = sign('sha256', Buffer.from(revocationPayloadJson, 'utf8'), {
  key: revocationPrivateKey,
  dsaEncoding: 'ieee-p1363',
}).toString('base64');
const revocationPublicKeySpkiBase64 = revocationPublicKey.export({ type: 'spki', format: 'der' }).toString('base64');
state.revocation = {
  kid: revocationKid,
  publicKeySpkiBase64: revocationPublicKeySpkiBase64,
  envelopeJson: JSON.stringify({
    formatVersion: 1,
    keyId: revocationKid,
    algorithm: 'ECDSA-P256-SHA256',
    payloadJson: revocationPayloadJson,
    signatureBase64: revocationSignatureBase64,
  }),
};

await pool.close();
writeFileSync(new URL('./.e2e-state.json', import.meta.url), JSON.stringify(state, null, 2), { mode: 0o600 });
chmodSync(new URL('./.e2e-state.json', import.meta.url), 0o600);
console.log('E2E data seeded (credentials in tests/e2e/.e2e-state.json, never committed).');
