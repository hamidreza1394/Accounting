import assert from "node:assert/strict";
import test from "node:test";

import {
  createSetupState,
  parseChallengeFragment,
  provisionStageStatus,
  SETUP_STATUS_KEYS
} from "../../Vendor/Vendor.Host/Development/StaticFiles/setup-state.mjs";

test("a late successful connection test cannot restore Save after provisioning starts", () => {
  const state = createSetupState();
  const pendingTest = state.beginTest("setup-connection");
  assert.ok(pendingTest);

  assert.equal(state.beginProvisioning(), true);
  assert.equal(state.completeTest(pendingTest, "setup-connection", true), "stale");
  assert.equal(state.canSave("setup-connection", true), false);

  state.endProvisioning();
  assert.equal(state.canSave("setup-connection", true), false);
});

test("changing form values invalidates a pending test result", () => {
  const state = createSetupState();
  const pendingTest = state.beginTest("old-connection");
  assert.ok(pendingTest);

  state.invalidateTest();

  assert.equal(state.completeTest(pendingTest, "new-connection", true), "stale");
  assert.equal(state.canSave("new-connection", true), false);
});

test("only the exact successfully tested signature can be saved", () => {
  const state = createSetupState();
  const testToken = state.beginTest("connection-a");
  assert.ok(testToken);

  assert.equal(state.completeTest(testToken, "connection-a", true), "passed");
  assert.equal(state.canSave("connection-a", true), true);
  assert.equal(state.canSave("connection-b", true), false);
  assert.equal(state.canSave("connection-a", false), false);
});

test("Save and Provisioning mutations cannot overlap", () => {
  const state = createSetupState();
  const testToken = state.beginTest("connection-a");
  assert.ok(testToken);
  assert.equal(state.completeTest(testToken, "connection-a", true), "passed");

  assert.equal(state.beginSave("connection-a", true), true);
  assert.equal(state.isBusy(), true);
  assert.equal(state.beginProvisioning(), false);
  assert.equal(state.beginTest("connection-a"), null);
  assert.equal(state.canSave("connection-a", true), false);

  state.endSave();
  assert.equal(state.isBusy(), false);
  assert.equal(state.beginProvisioning(), true);
  assert.equal(state.beginSave("connection-a", true), false);
  assert.equal(state.beginTest("connection-a"), null);
  state.endProvisioning();
});

test("Delete and Provisioning credential writes cannot overlap", () => {
  const state = createSetupState();
  assert.equal(state.beginDelete(), true);
  assert.equal(state.isBusy(), true);
  assert.equal(state.beginProvisioning(), false);
  assert.equal(state.beginSave("connection-a", true), false);
  assert.equal(state.beginTest("connection-a"), null);
  state.endDelete();
  assert.equal(state.isBusy(), false);
  assert.equal(state.beginProvisioning(), true);
  assert.equal(state.beginDelete(), false);
  state.endProvisioning();
});

test("a failed or stale test never enables Save", () => {
  const state = createSetupState();
  const failedTest = state.beginTest("connection-a");
  assert.ok(failedTest);
  assert.equal(state.completeTest(failedTest, "connection-a", false), "failed");
  assert.equal(state.canSave("connection-a", true), false);

  const staleTest = state.beginTest("connection-a");
  assert.ok(staleTest);
  assert.equal(state.completeTest(staleTest, "connection-b", true), "failed");
  assert.equal(state.canSave("connection-a", true), false);
});

test("an inspection can start and holds a single inspection lock", () => {
  const state = createSetupState();
  const inspectToken = state.beginInspection();
  assert.ok(inspectToken);
  assert.equal(state.isInspectionInFlight(), true);
  assert.equal(state.isBusy(), true);

  assert.equal(state.completeInspection(inspectToken, true), "passed");
  assert.equal(state.isInspectionInFlight(), false);
  assert.equal(state.isBusy(), false);
});

test("a second inspection is rejected while the first inspection is in flight", () => {
  const state = createSetupState();
  const first = state.beginInspection();
  assert.ok(first);

  assert.equal(state.beginInspection(), null);
  assert.equal(state.isInspectionInFlight(), true);

  assert.equal(state.completeInspection(first, true), "passed");
  const second = state.beginInspection();
  assert.ok(second);
  assert.equal(state.completeInspection(second, true), "passed");
});

test("editing the form during an inspection cannot re-enable or restart Inspect", () => {
  const state = createSetupState();
  const inspectToken = state.beginInspection();
  assert.ok(inspectToken);

  // The operator edits the form while the inspect request is running:
  // invalidateTest() fires, but the inspection lock must survive it.
  state.invalidateTest();

  assert.equal(state.isInspectionInFlight(), true);
  assert.equal(state.isBusy(), true);
  assert.equal(state.beginInspection(), null);

  // The late response belongs to the old inputs and is discarded as stale;
  // the finally path (endInspection) then releases the lock.
  assert.equal(state.completeInspection(inspectToken, true), "stale");
  assert.equal(state.isInspectionInFlight(), true);
  state.endInspection();
  assert.equal(state.isInspectionInFlight(), false);

  const next = state.beginInspection();
  assert.ok(next);
  state.endInspection();
});

test("Inspection cannot start during Save, Delete or Provisioning and mutations cannot start during Inspection", () => {
  const saveState = createSetupState();
  const testToken = saveState.beginTest("connection-a");
  assert.ok(testToken);
  assert.equal(saveState.completeTest(testToken, "connection-a", true), "passed");
  assert.equal(saveState.beginSave("connection-a", true), true);
  assert.equal(saveState.beginInspection(), null);
  saveState.endSave();

  const deleteState = createSetupState();
  assert.equal(deleteState.beginDelete(), true);
  assert.equal(deleteState.beginInspection(), null);
  deleteState.endDelete();

  const provisioningState = createSetupState();
  assert.equal(provisioningState.beginProvisioning(), true);
  assert.equal(provisioningState.beginInspection(), null);
  provisioningState.endProvisioning();

  // Reverse direction: an in-flight inspection rejects every credential mutation.
  const inspectState = createSetupState();
  const inspectToken = inspectState.beginInspection();
  assert.ok(inspectToken);
  assert.equal(inspectState.beginSave("connection-a", true), false);
  assert.equal(inspectState.beginDelete(), false);
  assert.equal(inspectState.beginProvisioning(), false);
  assert.equal(inspectState.completeInspection(inspectToken, true), "passed");
});

test("after a successful inspection a new inspection can start", () => {
  const state = createSetupState();
  const first = state.beginInspection();
  assert.ok(first);
  assert.equal(state.completeInspection(first, true), "passed");
  assert.equal(state.isInspectionInFlight(), false);

  const second = state.beginInspection();
  assert.ok(second);
  assert.notEqual(second.generation, first.generation);
  assert.equal(state.completeInspection(second, true), "passed");
});

test("a failed inspection and the finally path release the inspection lock", () => {
  const failureState = createSetupState();
  const failedToken = failureState.beginInspection();
  assert.ok(failedToken);
  assert.equal(failureState.completeInspection(failedToken, false), "failed");
  assert.equal(failureState.isInspectionInFlight(), false);
  const retry = failureState.beginInspection();
  assert.ok(retry);
  failureState.endInspection();

  // Exception/transport path: the finally hook releases the lock unconditionally.
  const exceptionState = createSetupState();
  const exceptionToken = exceptionState.beginInspection();
  assert.ok(exceptionToken);
  exceptionState.endInspection();
  assert.equal(exceptionState.isInspectionInFlight(), false);

  // Inspect must be possible again after the released lock.
  const reinspect = exceptionState.beginInspection();
  assert.ok(reinspect);
  assert.equal(exceptionState.completeInspection(reinspect, true), "passed");

  // Double release is a no-op and never resurrects a phantom lock.
  exceptionState.endInspection();
  assert.equal(exceptionState.isInspectionInFlight(), false);
});

test("a stale inspection response cannot overwrite a newer inspection result", () => {
  const state = createSetupState();
  const oldToken = state.beginInspection();
  assert.ok(oldToken);

  // The operator changes inputs (invalidateTest) and starts a new inspection
  // after the old one was released by the finally path.
  state.invalidateTest();
  state.endInspection();
  const newToken = state.beginInspection();
  assert.ok(newToken);

  // The old response arriving now is stale and cannot take the lock or render.
  assert.equal(state.completeInspection(oldToken, true), "stale");
  assert.equal(state.isInspectionInFlight(), true);

  // The newer inspection still completes normally.
  assert.equal(state.completeInspection(newToken, true), "passed");
  assert.equal(state.isInspectionInFlight(), false);
});

test("Test and Inspection are mutually exclusive under the state machine contract", () => {
  const testFirstState = createSetupState();
  const testToken = testFirstState.beginTest("connection-a");
  assert.ok(testToken);
  assert.equal(testFirstState.beginInspection(), null);
  assert.equal(testFirstState.completeTest(testToken, "connection-a", true), "passed");

  const inspectFirstState = createSetupState();
  const inspectToken = inspectFirstState.beginInspection();
  assert.ok(inspectToken);
  assert.equal(inspectFirstState.beginTest("connection-a"), null);
  assert.equal(inspectFirstState.completeInspection(inspectToken, true), "passed");

  // After either probe finishes, the other may run.
  const nextTest = inspectFirstState.beginTest("connection-a");
  assert.ok(nextTest);
  assert.equal(inspectFirstState.completeTest(nextTest, "connection-a", true), "passed");
  const nextInspect = inspectFirstState.beginInspection();
  assert.ok(nextInspect);
  assert.equal(inspectFirstState.completeInspection(nextInspect, true), "passed");
});

test("editing the form during an in-flight test keeps the test lock until the request settles", () => {
  const state = createSetupState();
  const testToken = state.beginTest("connection-a");
  assert.ok(testToken);

  // The operator edits the form while the test request is running: the approval
  // is invalidated, but the in-flight request keeps holding the lock.
  state.invalidateTest();
  assert.equal(state.isTestInFlight(), true);
  assert.equal(state.beginTest("connection-b"), null);
  assert.equal(state.beginInspection(), null);

  // The late response belongs to the edited-away inputs: the request settles
  // (lock released) but its result is discarded as stale, never rendered.
  assert.equal(state.completeTest(testToken, "connection-b", true), "stale");
  assert.equal(state.isTestInFlight(), false);

  const retry = state.beginTest("connection-b");
  assert.ok(retry);
  assert.equal(state.completeTest(retry, "connection-b", true), "passed");
});

test("a response from a superseded test cannot release a newer test's lock", () => {
  const state = createSetupState();
  const firstTest = state.beginTest("connection-a");
  assert.ok(firstTest);

  // A credential mutation takes over the in-flight test request, then a newer
  // test starts once the mutation has ended.
  assert.equal(state.beginDelete(), true);
  state.endDelete();
  const secondTest = state.beginTest("connection-b");
  assert.ok(secondTest);
  assert.equal(state.isTestInFlight(), true);

  // The first request's late response arrives now: it is stale and must not
  // free the lock held by the newer in-flight test.
  assert.equal(state.completeTest(firstTest, "connection-a", true), "stale");
  assert.equal(state.isTestInFlight(), true);
  assert.equal(state.beginTest("connection-c"), null);
  assert.equal(state.beginInspection(), null);

  // The current request's own response settles the lock normally.
  assert.equal(state.completeTest(secondTest, "connection-b", true), "passed");
  assert.equal(state.isTestInFlight(), false);
  const thirdTest = state.beginTest("connection-c");
  assert.ok(thirdTest);
  assert.equal(state.completeTest(thirdTest, "connection-c", true), "passed");
});

// ---------------------------------------------------------------------------
// Automatic setup-session delivery: the challenge arrives in the URL fragment
// ---------------------------------------------------------------------------

test("a valid setup challenge fragment is parsed", () => {
  const value = "AbCdEfGhIjKlMnOpQrStUv";
  assert.equal(parseChallengeFragment(`#setup=${value}`), value);
});

test("fragments without a setup challenge are ignored", () => {
  assert.equal(parseChallengeFragment(""), null);
  assert.equal(parseChallengeFragment("#"), null);
  assert.equal(parseChallengeFragment("#other=1"), null);
  // A 6-character prefix followed by 22 base64 characters must not be mistaken for setup=...
  assert.equal(parseChallengeFragment("#other!AbCdEfGhIjKlMnOpQrStUv"), null);
  assert.equal(parseChallengeFragment("setup=AbCdEfGhIjKlMnOpQrStUv"), null);
  assert.equal(parseChallengeFragment(undefined), null);
});

test("malformed or truncated setup challenges are rejected, never guessed", () => {
  assert.equal(parseChallengeFragment("#setup="), null);
  assert.equal(parseChallengeFragment("#setup=short"), null);
  assert.equal(parseChallengeFragment("#setup=AbCdEfGhIjKlMnOpQrStUvExtra"), null);
  assert.equal(parseChallengeFragment("#setup=AbCdEfGhIjKlMnOpQrStU!"), null);
  assert.equal(parseChallengeFragment("#setup=<script>alert(1)</script>"), null);
});

test("base64 challenges containing + and / survive the fragment round-trip", () => {
  // Regression: URLSearchParams decodes "+" as a space, which silently broke every
  // challenge whose base64 contained "+" or "/".
  const withPlusSlash = "+/AbCdEfGhIjKlMnOpQrSt";
  assert.equal(withPlusSlash.length, 22);
  assert.equal(parseChallengeFragment(`#setup=${withPlusSlash}`), withPlusSlash);
  assert.equal(parseChallengeFragment(`#setup=${encodeURIComponent(withPlusSlash)}`), withPlusSlash);
  // A percent-encoded challenge is decoded back to its exact value.
  const decoded = "ab/cd+efGhIjKlMnOpQrSt";
  assert.equal(decoded.length, 22);
  const encoded = encodeURIComponent(decoded);
  assert.equal(parseChallengeFragment(`#setup=${encoded}`), decoded);
});

test("the challenge parser follows the exact escaping the backend produces", () => {
  // Mirrors Uri.EscapeDataString (encodeURIComponent) used by Program.cs.
  const value = "lLInLpp3rjq8k/VWGXbLBA";
  assert.equal(parseChallengeFragment(`#setup=${encodeURIComponent(value)}`), value);
});

test("a malformed percent-encoded fragment is rejected, not guessed", () => {
  assert.equal(parseChallengeFragment("#setup=%E0%A4%A"), null);
  assert.equal(parseChallengeFragment("#setup=%"), null);
});

test("the setup challenge may be preceded by other fragment parameters", () => {
  const value = "AbCdEfGhIjKlMnOpQrStUv";
  assert.equal(parseChallengeFragment(`#a=1&setup=${value}`), value);
  assert.equal(parseChallengeFragment(`#a=1&b=2&setup=${value}&c=3`), value);
  assert.equal(parseChallengeFragment(`#setupx=${value}`), null);
  assert.equal(parseChallengeFragment(`#xsetup=${value}`), null);
});

test("the challenge is never derived from a place that reaches the server", () => {
  // Only the fragment form is accepted; query strings are sent to the server and
  // proxies in logs, so they must never carry the setup session.
  assert.equal(parseChallengeFragment("#setup=AbCdEfGhIjKlMnOpQrStUv&x=1"), "AbCdEfGhIjKlMnOpQrStUv");
  assert.equal(parseChallengeFragment("?setup=AbCdEfGhIjKlMnOpQrStUv"), null);
});

// ---------------------------------------------------------------------------
// Setup overview: status only ever reflects real backend results
// ---------------------------------------------------------------------------

test("every setup step starts unchecked", () => {
  const state = createSetupState();
  const status = state.getSetupStatus();
  assert.deepEqual(Object.keys(status).sort(), [...SETUP_STATUS_KEYS].sort());
  for (const key of SETUP_STATUS_KEYS) assert.equal(status[key], "unchecked");
});

test("setup status updates are isolated to the requested step", () => {
  const state = createSetupState();
  state.setSetupStatus("connection", "success");
  state.setSetupStatus("access", "checking");
  const status = state.getSetupStatus();
  assert.equal(status.connection, "success");
  assert.equal(status.access, "checking");
  assert.equal(status.database, "unchecked");
  assert.equal(status.saved, "unchecked");
});

test("an unknown setup step cannot be invented", () => {
  const state = createSetupState();
  state.setSetupStatus("madeUpStep", "success");
  assert.equal(state.getSetupStatus().madeUpStep, undefined);
});

test("editing connection inputs resets every derived step", () => {
  const state = createSetupState();
  for (const key of SETUP_STATUS_KEYS) state.setSetupStatus(key, "success");

  state.invalidateSetupStatus(["connection", "access", "database", "schema", "runtime"]);
  const status = state.getSetupStatus();
  for (const key of ["connection", "access", "database", "schema", "runtime"]) {
    assert.equal(status[key], "unchecked", `${key} must be reset after an edit`);
  }
  // A stored credential is a filesystem fact, not a form-derived result.
  assert.equal(status.saved, "success");
});

test("the status snapshot is a copy and cannot be mutated from outside", () => {
  const state = createSetupState();
  const snapshot = state.getSetupStatus();
  snapshot.connection = "success";
  assert.equal(state.getSetupStatus().connection, "unchecked");
});

test("the parser is the only gate: a challenge is never trimmed or partially accepted", () => {
  // The console code is copied verbatim by the server comparison (case sensitive,
  // no trimming). The fragment parser must not silently normalize it either.
  const value = "AbCdEfGhIjKlMnOpQrStUv";
  assert.equal(value.length, 22);
  assert.equal(parseChallengeFragment(`#setup=${value} `), null);
  assert.equal(parseChallengeFragment(` #setup=${value}`), null);
  assert.equal(parseChallengeFragment(`#setup=${value.toLowerCase()}`), value.toLowerCase());
});

// ---------------------------------------------------------------------------
// Provisioning stage results -> overview status (review findings)
// ---------------------------------------------------------------------------

test("a created but unverified Runtime identity is never shown as ready", () => {
  // Provisioning can create the login and then fail the readiness check. Reporting that as
  // success would tell the operator the Runtime account is usable when it is not.
  const status = provisionStageStatus([
    { key: "connection", state: "success" },
    { key: "test", state: "success" },
    { key: "createDatabase", state: "success" },
    { key: "migrate", state: "success" },
    { key: "runtimeIdentity", state: "success" },
    { key: "verify", state: "failed" }
  ]);
  assert.equal(status.runtime, "failed");
  assert.equal(status.database, "success");
  assert.equal(status.schema, "success");
});

test("runtime success requires both creation and verification", () => {
  const base = [
    { key: "connection", state: "success" },
    { key: "test", state: "success" },
    { key: "createDatabase", state: "success" },
    { key: "migrate", state: "success" }
  ];
  assert.equal(provisionStageStatus([...base, { key: "runtimeIdentity", state: "success" }]).runtime, "unchecked");
  assert.equal(provisionStageStatus([...base, { key: "verify", state: "success" }]).runtime, "unchecked");
  assert.equal(
    provisionStageStatus([...base, { key: "runtimeIdentity", state: "success" }, { key: "verify", state: "success" }]).runtime,
    "success"
  );
  assert.equal(
    provisionStageStatus([...base, { key: "runtimeIdentity", state: "failed" }, { key: "verify", state: "success" }]).runtime,
    "failed"
  );
});

test("a skipped create/migrate step counts as satisfied, a failed one does not", () => {
  const rerun = provisionStageStatus([
    { key: "connection", state: "success" },
    { key: "test", state: "success" },
    { key: "createDatabase", state: "skipped" },
    { key: "migrate", state: "skipped" }
  ]);
  assert.equal(rerun.database, "success");
  assert.equal(rerun.schema, "success");

  const broken = provisionStageStatus([
    { key: "connection", state: "success" },
    { key: "createDatabase", state: "failed" },
    { key: "migrate", state: "failed" }
  ]);
  assert.equal(broken.database, "failed");
  assert.equal(broken.schema, "failed");
});

test("steps a stage list does not mention stay unchecked, never optimistic", () => {
  const status = provisionStageStatus([]);
  assert.deepEqual(status, {
    connection: "unchecked", access: "unchecked", database: "unchecked", schema: "unchecked", runtime: "unchecked"
  });
  assert.equal(provisionStageStatus(undefined).connection, "unchecked");
});

test("the saved step is never derived from provisioning stages", () => {
  const status = provisionStageStatus([
    { key: "connection", state: "success" },
    { key: "test", state: "success" },
    { key: "createDatabase", state: "success" },
    { key: "migrate", state: "success" },
    { key: "runtimeIdentity", state: "success" },
    { key: "verify", state: "success" }
  ]);
  assert.equal(Object.prototype.hasOwnProperty.call(status, "saved"), false);
  assert.deepEqual(Object.keys(status).sort(), ["access", "connection", "database", "runtime", "schema"]);
});
