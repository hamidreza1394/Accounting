#!/usr/bin/env bash
# Starts the two server variants of the E2E run on their own and fails with the server log
# (as CI annotations) when one does not answer, so start-up problems are visible.
#
# The runtime gate is mandatory, so every variant runs under it:
#   - setup variant (no connection string): /DatabaseSetup is on the pre-license surface;
#   - database variant (shared seeded FaranouE2E database): seed.mjs creates a real,
#     signature-valid license and a fresh signed revocation snapshot. This check authenticates as
#     the Infrastructure operator and applies that snapshot through the real API. With the
#     approved TPM device and NV-index credentials, the snapshot is anchored and normal sign-in
#     returns 200. Without them, the apply endpoint and runtime evaluator fail closed and the
#     anonymous licensing-status endpoint must identify offline_revocation_unavailable.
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
master="$(node --input-type=commonjs -e 'const m = JSON.parse(require("node:fs").readFileSync(process.argv[1], "utf8")).master; process.stdout.write(`${m.username}\n${m.password}\n${m.hash}`);' "$stateFile")"
masterUsername="$(sed -n '1p' <<<"$master")"
masterPassword="$(sed -n '2p' <<<"$master")"
masterPasswordHash="$(sed -n '3p' <<<"$master")"
revocation="$(node --input-type=commonjs -e 'const r = JSON.parse(require("node:fs").readFileSync(process.argv[1], "utf8")).revocation; process.stdout.write(`${r.kid}\n${r.publicKeySpkiBase64}\n${Buffer.from(r.envelopeJson).toString("base64")}`);' "$stateFile")"
revocationKid="$(sed -n '1p' <<<"$revocation")"
revocationSpki="$(sed -n '2p' <<<"$revocation")"
revocationEnvelopeBase64="$(sed -n '3p' <<<"$revocation")"

tpmAvailable=0
if [ -c "${FARANOU_E2E_TPM_DEVICE_PATH:-/dev/tpm0}" ] &&
   [ -n "${FARANOU_E2E_TPM_NV_INDEX_OFFSET:-}" ] &&
   [ -n "${FARANOU_E2E_TPM_NV_INDEX_AUTH_BASE64:-}" ]; then
  tpmAvailable=1
fi

# The recovery sign-in carries the explicit activation destination, so the mandatory gate admits
# it whether the installation is unlicensed, fail-closed or licensed: it proves the server is up
# and the Razor surface renders, in every license state.
activationDestination="/licensing/activation"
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
  local tpmEnv=()
  if [ -n "${FARANOU_E2E_TPM_NV_INDEX_OFFSET:-}" ] && [ -n "${FARANOU_E2E_TPM_NV_INDEX_AUTH_BASE64:-}" ]; then
    tpmEnv=(
      "Licensing__OfflineRevocation__Tpm__NvIndexOffset=${FARANOU_E2E_TPM_NV_INDEX_OFFSET}"
      "Licensing__OfflineRevocation__Tpm__LinuxDevicePath=${FARANOU_E2E_TPM_DEVICE_PATH:-/dev/tpm0}"
      "Licensing__OfflineRevocation__Tpm__NvIndexAuthValueBase64=${FARANOU_E2E_TPM_NV_INDEX_AUTH_BASE64}"
      "Licensing__OfflineRevocation__Tpm__LinuxDevicePath=${FARANOU_E2E_TPM_DEVICE_PATH:-/dev/tpm0}"
    )
  fi
  (cd "$publish" && env ConnectionStrings__ConnectionString="$FARANOU_E2E_SQL" \
      "Provisioning__InstallationId=$installationId" \
      "Licensing__TrustedLicenseKeys__${licenseKid}=${licenseSpki}" \
      "Licensing__OfflineRevocation__TrustedKeys__${revocationKid}=${revocationSpki}" \
      "ApplicationSettings__MasterUsername=${masterUsername}" \
      "ApplicationSettings__MasterPassword=${masterPasswordHash}" \
      "${tpmEnv[@]}" \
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

  # Apply the signed revocation snapshot through the real Infrastructure-only endpoint. The
  # browser host is licensed only after this succeeds and the TPM NV anchor is advanced.
  local cookieJar loginHtml csrf loginStatus activationHtml requestToken envelopeBody applyBody applyResponse applyStatus
  cookieJar="$(mktemp)"; loginHtml="$(mktemp)"
  envelopeBody="$(mktemp)"; applyBody="$(mktemp)"; applyResponse="$(mktemp)"
  loginPageStatus="$(curl -sS -c "$cookieJar" -b "$cookieJar" -o "$loginHtml" -w '%{http_code}' \
    "http://localhost:5090$recoveryUrl" || true)"
  # The token helper must never decide the exit code: CI runs `run:` steps as `bash -e`, so a
  # helper that exits non-zero would abort the whole check with a bare code instead of a reason.
  csrf="$(node -e 'const fs=require("fs"); const html=fs.readFileSync(process.argv[1],"utf8"); const m=html.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/i) || html.match(/value="([^"]+)"[^>]*name="__RequestVerificationToken"/i); if(m){process.stdout.write(m[1]);}' "$loginHtml" 2>/dev/null || true)"
  if [ -z "$csrf" ]; then
    echo "::error title=E2E master sign-in::Could not extract the login anti-forgery token (HTTP $loginPageStatus).::$(head -c 1000 "$loginHtml" | tr '\n' ' ')"
    failed=1
  else
    loginStatus="$(curl -sS -L -c "$cookieJar" -b "$cookieJar" -o /dev/null -w '%{http_code}' \
      "http://localhost:5090$recoveryUrl" \
      --data-urlencode "__RequestVerificationToken=$csrf" \
      --data-urlencode "ViewModel.Username=$masterUsername" \
      --data-urlencode "ViewModel.Password=$masterPassword" \
      --data-urlencode "ReturnUrl=$activationDestination" || true)"
    if [ "$loginStatus" != "200" ]; then
      echo "::error title=E2E master sign-in::Infrastructure sign-in did not reach the activation page (HTTP $loginStatus)."
      failed=1
    else
      # The anonymous token endpoint is an API path, so the mandatory gate denies it while the
      # installation is unlicensed, and the activation page is a static SPA without a form. The
      # recovery sign-in page is always reachable and its form renders the anti-forgery field, so
      # read it again now that the Infrastructure cookie exists: the token must be bound to the
      # signed-in identity, which is why it cannot be taken from the pre-login page.
      activationHtml="$(mktemp)"
      curl -sS -c "$cookieJar" -b "$cookieJar" -o "$activationHtml" \
        "http://localhost:5090$recoveryUrl" || true
      requestToken="$(node -e 'const fs=require("fs"); const html=fs.readFileSync(process.argv[1],"utf8"); const m=html.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/i) || html.match(/value="([^"]+)"[^>]*name="__RequestVerificationToken"/i); if(m){process.stdout.write(m[1]);}' "$activationHtml" 2>/dev/null || true)"
      rm -f "$activationHtml"
      if [ -z "$requestToken" ]; then
        echo "::error title=E2E revocation apply::Authenticated antiforgery token was not returned."
        failed=1
      else
        printf '%s' "$revocationEnvelopeBase64" | base64 -d > "$envelopeBody"
        node -e 'const fs=require("fs"); const data=JSON.stringify({envelopeJson: fs.readFileSync(process.argv[1],"utf8")}); fs.writeFileSync(process.argv[2], data);' "$envelopeBody" "$applyBody"
        applyStatus="$(curl -sS -c "$cookieJar" -b "$cookieJar" -o "$applyResponse" -w '%{http_code}' \
          -H 'Content-Type: application/json' -H "X-XSRF-TOKEN: $requestToken" \
          --data-binary "@$applyBody" "http://localhost:5090/api/v1/licensing/offline-revocation" || true)"
        if [ "$tpmAvailable" = "1" ] && [ "$applyStatus" != "200" ]; then
          echo "::error title=E2E TPM revocation apply::Expected HTTP 200 from the real TPM-backed applier, got $applyStatus::$(head -c 1200 "$applyResponse") | server: $(grep -iE 'revocation|license|error|warn' "$log" | tail -n 12 | tr '\n' '~' | cut -c1-1500)"
          failed=1
        elif [ "$tpmAvailable" = "0" ] && [ "$applyStatus" != "503" ]; then
          echo "::error title=E2E fail-closed revocation apply::Expected HTTP 503 without configured TPM anchor, got $applyStatus::$(head -c 2000 "$applyResponse")"
          failed=1
        else
          echo "ok   offline revocation apply returns the expected fail-closed/TPM result ($applyStatus)"
        fi
      fi
    fi
  fi
  rm -f "$cookieJar" "$loginHtml" "$envelopeBody" "$applyBody" "$applyResponse"

  local expectedPlainStatus expectation
  if [ "$tpmAvailable" = "1" ]; then
    expectedPlainStatus=200
    expectation="licensed (signed revocation snapshot accepted by the configured TPM anchor)"
  else
    expectedPlainStatus=503
    expectation="fail-closed (TPM device and/or NV index credentials unavailable)"
  fi
  local plainStatus bodyFile; bodyFile="$(mktemp)"
  plainStatus="$(curl -s -o "$bodyFile" -w '%{http_code}' "http://localhost:5090/Account/Login" || true)"
  if [ "$plainStatus" = "$expectedPlainStatus" ]; then
    echo "ok   database plain sign-in is $plainStatus ($expectation)"
  else
    echo "::error title=E2E database variant license state::plain /Account/Login expected $expectedPlainStatus ($expectation), got $plainStatus::$(head -c 800 "$bodyFile") | server: $(grep -iE 'revocation|license|error|warn' "$log" | tail -n 12 | tr '\n' '~' | cut -c1-1500)"
    failed=1
  fi
  if [ "$expectedPlainStatus" = "503" ]; then
    local licenseStatusBody; licenseStatusBody="$(mktemp)"
    local licenseStatusCode
    licenseStatusCode="$(curl -s -o "$licenseStatusBody" -w '%{http_code}' "http://localhost:5090/api/v1/licensing/status" || true)"
    if [ "$licenseStatusCode" != "200" ] ||
       ! node -e 'const fs=require("fs"); const value=JSON.parse(fs.readFileSync(process.argv[1],"utf8")); process.exit(value.errorCode === "offline_revocation_unavailable" ? 0 : 1)' "$licenseStatusBody"; then
      echo "::error title=E2E revocation validation reason::Expected licensing status to expose offline_revocation_unavailable, got HTTP $licenseStatusCode::$(head -c 2000 "$licenseStatusBody")"
      failed=1
    else
      echo "ok   database licensing status confirms offline_revocation_unavailable"
    fi
    rm -f "$licenseStatusBody"
  fi
  kill "$pid" 2>/dev/null; wait "$pid" 2>/dev/null

  # A fresh server process must reach the same license state: the browser host is exactly such a
  # fresh process (playwright starts its own server), so a state that only lives inside the
  # applying process would turn 48 browser sign-ins into timeouts. The check mirrors the browser
  # host exactly — the suite's rate-limit overrides and port included — so a browser-phase license
  # regression surfaces HERE with the stable licensing status errorCode and the fresh process's
  # log next to the assertion instead of as 48 browser sign-in timeouts.
  if [ "$expectedPlainStatus" = "200" ]; then
    local freshLog freshPid freshStatus freshBody freshLicenseStatusBody freshLicenseStatusCode
    freshLog="$(mktemp)"; freshBody="$(mktemp)"; freshLicenseStatusBody="$(mktemp)"
    (cd "$publish" && env ConnectionStrings__ConnectionString="$FARANOU_E2E_SQL" \
        "Provisioning__InstallationId=$installationId" \
        "Licensing__TrustedLicenseKeys__${licenseKid}=${licenseSpki}" \
        "Licensing__OfflineRevocation__TrustedKeys__${revocationKid}=${revocationSpki}" \
        "ApplicationSettings__MasterUsername=${masterUsername}" \
        "ApplicationSettings__MasterPassword=${masterPasswordHash}" \
        "${tpmEnv[@]}" \
        "RateLimiting__Login__PermitLimit=1000" \
        "RateLimiting__ApiSensitive__PermitLimit=100" \
        ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://localhost:5093" AllowedHosts=localhost \
        dotnet Server.dll) >"$freshLog" 2>&1 &
    freshPid=$!
    freshStatus=000
    for _ in $(seq 1 40); do
      freshStatus="$(curl -s -o /dev/null -w '%{http_code}' "http://localhost:5093$recoveryUrl" || true)"
      [ "$freshStatus" = "200" ] && break
      kill -0 "$freshPid" 2>/dev/null || break
      sleep 1
    done
    if [ "$freshStatus" != "200" ]; then
      echo "::error title=E2E fresh server process did not start (last status $freshStatus)::$(tail -n 60 "$freshLog" | tr '\n' '~' | cut -c1-3000)"
      failed=1
    else
      freshStatus="$(curl -s -o "$freshBody" -w '%{http_code}' "http://localhost:5093/Account/Login" || true)"
      if [ "$freshStatus" = "200" ]; then
        echo "ok   fresh server process stays licensed (plain sign-in 200)"
      else
        freshLicenseStatusCode="$(curl -s -o "$freshLicenseStatusBody" -w '%{http_code}' "http://localhost:5093/api/v1/licensing/status" || true)"
        echo "::error title=E2E fresh server process license state::plain /Account/Login expected 200 (licensed), got $freshStatus::$(head -c 800 "$freshBody") | licensing status: HTTP $freshLicenseStatusCode $(head -c 600 "$freshLicenseStatusBody") | server: $(grep -iE 'revocation|license|error|warn' "$freshLog" | tail -n 20 | tr '\n' '~' | cut -c1-2500)"
        failed=1
      fi
    fi
    kill "$freshPid" 2>/dev/null; wait "$freshPid" 2>/dev/null
    rm -f "$freshLog" "$freshBody" "$freshLicenseStatusBody"
  fi
}

checkDatabaseLicenseState
start setup 5091 /DatabaseSetup "LOCALAPPDATA=${RUNNER_TEMP:-/tmp}/faranou-e2e-setup" "XDG_DATA_HOME=${RUNNER_TEMP:-/tmp}/faranou-e2e-setup"
exit "$failed"
