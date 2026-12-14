// Drift guard: the Vendor UI subsystem catalog must mirror the C# licensing contract exactly.
// Runs with Node's built-in type stripping (Node >= 22.18), so the TypeScript catalog is imported as is.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';

const contract = readFileSync(new URL('../../Licensing.Contracts/LicenseSubsystemCodes.cs', import.meta.url), 'utf8');
const { SUBSYSTEM_CATALOG } = await import('../../Vendor/Vendor.Web/src/lib/subsystemCatalog.ts');

const constants = new Map([...contract.matchAll(/public const string (\w+) = "([^"]+)";/g)].map(m => [m[1], m[2]]));

test('UI catalog lists exactly the codes of LicenseSubsystemCodes', () => {
  assert.ok(constants.size >= 5, 'contract constants were not found');
  assert.deepEqual(SUBSYSTEM_CATALOG.map(entry => entry.code).sort(), [...constants.values()].sort());
});

test('provisionable UI entries are exactly LicenseSubsystemCodes.IsProvisioningReady', () => {
  const body = /IsProvisioningReady\(string\? code\)\s*=>\s*([^;]+);/.exec(contract)?.[1];
  assert.ok(body, 'IsProvisioningReady was not found');
  const ready = [...body.matchAll(/\b([A-Z]\w+)\b/g)].map(m => constants.get(m[1])).filter(Boolean).sort();
  assert.deepEqual(SUBSYSTEM_CATALOG.filter(entry => entry.provisionable).map(entry => entry.code).sort(), ready);
});
