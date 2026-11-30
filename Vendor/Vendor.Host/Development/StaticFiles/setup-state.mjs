// The setup challenge is delivered to the operator's browser in the URL fragment
// (#setup=...) by the Vendor process itself when it opens the page; it is never served
// over HTTP. The fragment value is the console challenge: 16 random bytes in base64
// without padding (22 characters). Anything else is rejected so a stray fragment can
// never be mistaken for a session.
const CHALLENGE_PATTERN = /^[A-Za-z0-9+/]{22}$/;

// Parsed by hand rather than with URLSearchParams: form-urlencoded parsing turns "+"
// into a space, and base64 challenges legitimately contain "+" and "/". A hand parser
// keeps the value byte-exact, so a valid challenge is never rejected because of an
// encoding rule that does not apply to a URL fragment.
export function parseChallengeFragment(hash) {
  if (typeof hash !== "string" || !hash.startsWith("#")) return null;
  const body = hash.slice(1);
  const marker = "setup=";
  const markerIndex = body.startsWith(marker) ? 0 : body.indexOf("&" + marker);
  if (markerIndex < 0) return null;
  const start = markerIndex + (markerIndex === 0 ? marker.length : marker.length + 1);
  const end = body.indexOf("&", start);
  const raw = end === -1 ? body.slice(start) : body.slice(start, end);
  if (raw === "") return null;
  let value;
  try {
    value = decodeURIComponent(raw);
  } catch {
    // Malformed percent-encoding is a tampered fragment, never a session.
    return null;
  }
  if (!CHALLENGE_PATTERN.test(value)) return null;
  return value;
}

// Setup overview keys shown on the page. Every value is derived from a real backend
// result; a step is never marked successful merely because a button was clicked.
export const SETUP_STATUS_KEYS = [
  "connection",
  "access",
  "database",
  "schema",
  "runtime",
  "saved"
];

// Maps the provisioning stage results to the six overview steps. Verification is the
// authority for the Runtime step: an identity that was created and then failed the readiness
// check must never be shown as ready. The "saved" step is not derivable from stages.
export function provisionStageStatus(stages) {
  const byKey = {};
  for (const stage of stages || []) byKey[stage.key] = stage.state;
  const fromStage = (state) => (state === "success" ? "success" : state === "failed" ? "failed" : "unchecked");
  const database = byKey.createDatabase;
  const runtime =
    byKey.verify === "failed" || byKey.runtimeIdentity === "failed"
      ? "failed"
      : byKey.verify === "success" && byKey.runtimeIdentity === "success"
        ? "success"
        : "unchecked";
  return {
    connection: fromStage(byKey.connection),
    access: fromStage(byKey.test),
    database: fromStage(database === "skipped" ? "success" : database),
    schema: fromStage(byKey.migrate === "skipped" ? "success" : byKey.migrate),
    runtime
  };
}

export function createSetupState() {
  let generation = 0;
  let testInFlight = false;
  let testFlightGeneration = 0;
  let inspectionInFlight = false;
  let provisioning = false;
  let saving = false;
  let testedSignature = "";
  const setupStatus = {};
  for (const key of SETUP_STATUS_KEYS) setupStatus[key] = "unchecked";

  return {
    // Editing the form invalidates the pending approval (generation) but must
    // never release an in-flight request's lock: until the response settles,
    // no new test or inspection may start.
    invalidateTest() {
      generation += 1;
      testedSignature = "";
    },

    beginTest(signature) {
      if (provisioning || saving || testInFlight || inspectionInFlight) return null;
      generation += 1;
      testInFlight = true;
      testFlightGeneration = generation;
      testedSignature = "";
      return Object.freeze({ generation, signature });
    },

    completeTest(token, currentSignature, succeeded) {
      // Only the token of the currently in-flight request may release the lock;
      // a response from a superseded request must never free a newer test's lock.
      if (!token || token.generation !== testFlightGeneration || !testInFlight) return "stale";
      const resultIsStale = token.generation !== generation;
      testInFlight = false;
      // The request has settled, but a result captured before form edits no
      // longer belongs to the current inputs and is discarded, not rendered.
      if (resultIsStale) return "stale";
      if (provisioning || saving || !succeeded || token.signature !== currentSignature) return "failed";
      testedSignature = token.signature;
      return "passed";
    },

    beginInspection() {
      if (provisioning || saving || testInFlight || inspectionInFlight) return null;
      generation += 1;
      inspectionInFlight = true;
      return Object.freeze({ generation });
    },

    completeInspection(token, succeeded) {
      if (!token || token.generation !== generation || !inspectionInFlight) return "stale";
      inspectionInFlight = false;
      if (provisioning || saving || !succeeded) return "failed";
      return "passed";
    },

    endInspection() {
      inspectionInFlight = false;
    },

    beginSave(signature, canSave) {
      if (provisioning || saving || testInFlight || inspectionInFlight || !canSave || testedSignature === "" || testedSignature !== signature) {
        return false;
      }

      saving = true;
      generation += 1;
      testedSignature = "";
      return true;
    },

    endSave() {
      saving = false;
    },

    beginDelete() {
      if (provisioning || saving || inspectionInFlight) return false;
      saving = true;
      generation += 1;
      testInFlight = false;
      testedSignature = "";
      return true;
    },

    endDelete() {
      saving = false;
    },

    beginProvisioning() {
      if (provisioning || saving || inspectionInFlight) return false;
      provisioning = true;
      generation += 1;
      testInFlight = false;
      testedSignature = "";
      return true;
    },

    endProvisioning() {
      provisioning = false;
    },

    canSave(signature, canSave) {
      return !provisioning && !saving && !testInFlight && !inspectionInFlight &&
        canSave && testedSignature !== "" && testedSignature === signature;
    },

    isBusy() {
      return provisioning || saving || inspectionInFlight;
    },

    isTestInFlight() {
      return testInFlight;
    },

    isInspectionInFlight() {
      return inspectionInFlight;
    },

    // Overview status: "unchecked" | "checking" | "success" | "failed" | "action".
    // Form edits reset the steps that depend on the edited inputs, so a stale success
    // can never survive a changed server, database or credential.
    setSetupStatus(key, state) {
      if (Object.prototype.hasOwnProperty.call(setupStatus, key)) {
        setupStatus[key] = state;
      }
    },

    getSetupStatus() {
      return { ...setupStatus };
    },

    invalidateSetupStatus(keys) {
      for (const key of keys) {
        if (Object.prototype.hasOwnProperty.call(setupStatus, key)) {
          setupStatus[key] = "unchecked";
        }
      }
    }
  };
}
