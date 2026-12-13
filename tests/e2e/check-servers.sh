#!/usr/bin/env bash
# Starts the two server variants of the E2E run on their own and fails with the server log
# (as CI annotations) when one does not answer, so start-up problems are visible.
#
# The runtime gate is mandatory, so every variant runs under it:
#   - setup variant (no connection string): /DatabaseSetup is on the pre-license surface;
#   - database variant (shared seeded FaranouE2E database): the seed installed a real,
#     signature-valid license envelope bound to a seeded installation identity, and the server
#     trusts that envelope's verification key. The gate therefore gets past license_missing and
#     signature validation and stops exactly at the TPM-anchored offline revocation step, which
#     is fail-closed when no TPM device is available (hosted runners have none): plain
#     /Account/Login must answer 503 license_invalid. With a TPM device present (the approved
#     ceremony) the same host becomes Active and the plain page answers 200 again.
set -uo pipefail
publish="${FARANOU_E2E_PUBLISH:?}"
failed=0
# The first-run settings live in LocalApplicationData, which .NET only reports when it exists.
mkdir -p "${RUNNER_TEMP:-/tmp}/faranou-e2e-setup"

stateFile="$(dirname "$0")/.e2e-state.json"
if [ ! -f "$stateFile" ]; then
  echo "::error title=E2E server check::tests/e2e/.e2e-state.json is missing; run 'npm run seed' first (it installs the licensed installation the server must use)."
  exit 1
fi
license="$(node --input-type=commonjs -e 'const s = JSON.parse(require("node:fs").readFileSync(process.argv[1], "utf8")).license; process.stdout.write(`${s.installationId}\n${s.kid}\n${s.publicKeySpkiBase64}`);' "$stateFile")"
installationId="$(sed -n '1p' <<<"$license")"
licenseKid="$(sed -n '2p' <<<"$license")"
licenseSpki="$(sed -n '3p' <<<"$license")"

# The recovery sign-in carries the explicit activation destination, so the mandatory gate admits
# it whether the installation is unlicensed, fail-closed or licensed: it proves the server is up
# and the Razor surface renders, in every license state.
recoveryUrl="/Account/Login?ReturnUrl=%2Flicensing%2Factivation"

start() { # start <name> <port> <path> [env...]
  local name="$1" port="$2" path="$3"; shift 3
  local log; log="$(mktemp)"
  (cd "$publish" && env "$@" ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://localhost:$port" AllowedHosts=localhost dotnet Server.dll) >"$log" 2>&1 &
  local pid=$!
  local status=000
  for _ in $(seq 1 40); do
    status="$(curl -s -o /dev/null -w '%{http_code}' "http://localhost:$port$path" || true)"
    [ "$status" = "200" ] && break
    kill -0 "$pid" 2>/dev/null || break
    sleep 1
  done
  kill "$pid" 2>/dev/null; wait "$pid" 2>/dev/null
  if [ "$status" = "200" ]; then
    echo "ok   $name answers $path"
  else
    echo "::error title=E2E server '$name' did not start (last status $status)::$(tail -n 60 "$log" | tr '\n' '~' | cut -c1-6000)"
    failed=1
  fi
}

# License-pipeline check on the database variant, against the REAL published server: while the
# server is up, the plain sign-in page must reflect the license state — 503 license_invalid
# (fail-closed after the envelope was found and signature-verified, with the TPM-anchored
# revocation unavailable) or 200 once a TPM device anchors the seeded license.
checkDatabaseLicenseState() {
  local log; log="$(mktemp)"
  (cd "$publish" && env ConnectionStrings__ConnectionString="$FARANOU_E2E_SQL" \
      "Provisioning__InstallationId=$installationId" \
      "Licensing__TrustedLicenseKeys__${licenseKid}=${licenseSpki}" \
      ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://localhost:5090" AllowedHosts=localhost \
      dotnet Server.dll) >"$log" 2>&1 &
  local pid=$!
  local ready=000
  for _ in $(seq 1 40); do
    ready="$(curl -s -o /dev/null -w '%{http_code}' "http://localhost:5090$recoveryUrl" || true)"
    [ "$ready" = "200" ] && break
    kill -0 "$pid" 2>/dev/null || break
    sleep 1
  done
  if [ "$ready" != "200" ]; then
    echo "::error title=E2E database variant did not start (last status $ready)::$(tail -n 60 "$log" | tr '\n' '~' | cut -c1-6000)"
    failed=1
    kill "$pid" 2>/dev/null; wait "$pid" 2>/dev/null
    return 0
  fi
  echo "ok   database answers $recoveryUrl"
  local expectedPlainStatus expectation
  if [ -e /dev/tpmrm0 ] || [ -e /dev/tpm0 ] || [ -n "${FARANOU_E2E_TPM_DEVICE:-}" ]; then
    expectedPlainStatus=200
    expectation="licensed (TPM-anchored revocation available)"
  else
    expectedPlainStatus=503
    expectation="fail-closed (no TPM device: revocation unavailable)"
  fi
  local plainStatus bodyFile; bodyFile="$(mktemp)"
  plainStatus="$(curl -s -o "$bodyFile" -w '%{http_code}' "http://localhost:5090/Account/Login" || true)"
  if [ "$plainStatus" = "$expectedPlainStatus" ]; then
    echo "ok   database plain sign-in is $plainStatus ($expectation)"
  else
    echo "::error title=E2E database variant license state::plain /Account/Login expected $expectedPlainStatus ($expectation), got $plainStatus::$(head -c 2000 "$bodyFile")"
    failed=1
  fi
  if [ "$expectedPlainStatus" = "503" ]; then
    local licenseStatusBody; licenseStatusBody="$(mktemp)"
    local licenseStatusCode
    licenseStatusCode="$(curl -s -o "$licenseStatusBody" -w '%{http_code}' "http://localhost:5090/api/v1/licensing/status" || true)"
    if [ "$licenseStatusCode" != "200" ] ||
       ! node -e 'const fs=require("fs"); const value=JSON.parse(fs.readFileSync(process.argv[1],"utf8")); process.exit(value.ErrorCode === "offline_revocation_unavailable" ? 0 : 1)' "$licenseStatusBody"; then
      echo "::error title=E2E revocation validation reason::Expected licensing status to expose offline_revocation_unavailable, got HTTP $licenseStatusCode::$(head -c 2000 "$licenseStatusBody")"
      failed=1
    else
      echo "ok   database licensing status confirms offline_revocation_unavailable"
    fi
    rm -f "$licenseStatusBody"
  fi
  kill "$pid" 2>/dev/null; wait "$pid" 2>/dev/null
}

checkDatabaseLicenseState
start setup 5091 /DatabaseSetup "LOCALAPPDATA=${RUNNER_TEMP:-/tmp}/faranou-e2e-setup" "XDG_DATA_HOME=${RUNNER_TEMP:-/tmp}/faranou-e2e-setup"
exit "$failed"
