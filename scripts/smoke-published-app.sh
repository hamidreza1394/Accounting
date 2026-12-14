#!/usr/bin/env bash
# Starts a published Faranou server WITHOUT a license and checks the mandatory runtime gate
# contract plus the shipped client output:
#   - the gate denies the SPA and the plain sign-in page while unlicensed (503 license_required,
#     Cache-Control no-store) — the fail-closed behaviour the mandatory gate guarantees;
#   - the strict CSP still applies to every response;
#   - the shipped index.html (read from the publish output) references real bundles, and every
#     referenced bundle, the local font and image are served (static files answer before the gate);
#   - the API session query is denied before authentication while unlicensed and the gate-admitted
#     operator recovery sign-in (GET /Account/Login?ReturnUrl=/licensing/activation) still renders.
# Usage: scripts/smoke-published-app.sh <publish-directory>
# The server needs a non-empty connection string to leave first-run setup mode; the checked
# routes do not use the database, and with an empty Provisioning:InstallationId the gate is
# deterministic (license_missing → 503 license_required) regardless of the unreachable server.
set -euo pipefail

publish="${1:?usage: smoke-published-app.sh <publish-directory>}"
port="${SMOKE_PORT:-5080}"
base="http://127.0.0.1:$port"
log="$(mktemp)"

export ASPNETCORE_URLS="$base"
export ASPNETCORE_ENVIRONMENT="Production"
export ConnectionStrings__ConnectionString="${SMOKE_CONNECTION_STRING:-Server=127.0.0.1,1;Database=FaranouSmoke;User Id=smoke;Password=unused;Connect Timeout=2;TrustServerCertificate=True}"

(cd "$publish" && exec dotnet Server.dll) >"$log" 2>&1 &
server=$!
trap 'kill "$server" 2>/dev/null || true; wait "$server" 2>/dev/null || true' EXIT

for _ in $(seq 1 60); do
  if curl -s -o /dev/null "$base/api/v1/session"; then break; fi
  if ! kill -0 "$server" 2>/dev/null; then echo "server exited:" >&2; cat "$log" >&2; exit 1; fi
  sleep 1
done

failures=0
check() { # check <description> <expected> <actual>
  if [ "$2" = "$3" ]; then echo "  ok   $1"; else echo "  FAIL $1 (expected '$2', got '$3')"; echo "::error title=Smoke test::$1 (expected '$2', got '$3')"; failures=$((failures + 1)); fi
}
status() { curl -s -o /dev/null -w '%{http_code}' "$base$1"; }
header() { curl -s -D - -o /dev/null "$base$1" | tr -d '\r' | awk -v name="$(echo "$2" | tr 'A-Z' 'a-z')" 'BEGIN{FS=": "} tolower($1)==name {sub(/^[^:]*: /,""); print; exit}'; }

echo "==> Smoke test of $publish at $base"
denial="$(curl -s "$base/app/")"
check "GET /app/ -> 503 while unlicensed (mandatory gate)" 503 "$(status /app/)"
check "GET /app/ denial carries license_required" yes "$(grep -q 'license_required' <<<"$denial" && echo yes || echo no)"
check "GET /app/companies/x (client route) -> 503 while unlicensed" 503 "$(status /app/companies/x)"
check "denial is not cached (no-store)" no-store "$(header /app/ Cache-Control)"
check "/app/ denial carries the strict CSP" yes "$(header /app/ Content-Security-Policy | grep -q "script-src 'self'; style-src 'self'" && echo yes || echo no)"

# The SPA fallback is gated, so the shipped index.html is verified from the publish output itself:
# it must reference real bundles, and every referenced bundle must be served over HTTP (static
# files answer before the licensing gate). `|| true` keeps `set -e -o pipefail` alive when the
# first grep of this line finds no match.
shippedIndex="$(cat "$publish/wwwroot/app/index.html")"
check "shipped index.html is the client entry (id=root)" yes "$(grep -q 'id="root"' <<<"$shippedIndex" && echo yes || echo no)"
assets="$(grep -oE '(src|href)="/app/assets/[^"]+"' <<<"$shippedIndex" | sed -E 's/^(src|href)="//; s/"$//' || true)"
check "shipped index.html references bundles" yes "$( [ -n "$assets" ] && echo yes || echo no)"
for asset in $assets; do
  check "GET $asset -> 200" 200 "$(status "$asset")"
done

check "GET /fonts/woff2/IRANSansX-Regular.woff2 -> 200" 200 "$(status /fonts/woff2/IRANSansX-Regular.woff2)"
check "GET /images/faranou-mark.svg -> 200" 200 "$(status /images/faranou-mark.svg)"
# The session query is a normal API read: the mandatory gate denies it before authentication
# while unlicensed (on a licensed host the same call answers 401 for an anonymous caller —
# covered by the browser E2E suite against its licensed server).
session="$(curl -s "$base/api/v1/session")"
check "GET /api/v1/session (anonymous) -> 503 while unlicensed" 503 "$(status /api/v1/session)"
check "session denial carries license_required" yes "$(grep -q 'license_required' <<<"$session" && echo yes || echo no)"
check "GET /Account/Login (plain) -> 503 while unlicensed" 503 "$(status /Account/Login)"
# The one sign-in surface the mandatory gate admits while unlicensed: the operator recovery form
# with the explicit activation destination. It must still render the real Razor form.
recoveryUrl="/Account/Login?ReturnUrl=%2Flicensing%2Factivation"
check "GET recovery sign-in (gate-admitted) -> 200" 200 "$(status "$recoveryUrl")"
# Read the whole body first: with `curl | grep -q` under pipefail, grep exits at the first match and
# curl can die with SIGPIPE (exit 23) while still writing, which made this check fail at random.
recovery="$(curl -s "$base$recoveryUrl")"
check "recovery sign-in renders the anti-forgery token" yes "$(grep -q '__RequestVerificationToken' <<<"$recovery" && echo yes || echo no)"
check "recovery sign-in response is not cached" yes "$(header "$recoveryUrl" Cache-Control | grep -q 'no-store' && echo yes || echo no)"

if [ "$failures" -ne 0 ]; then
  echo "==> $failures smoke check(s) failed. Server log:" >&2
  tail -n 80 "$log" >&2
  exit 1
fi

echo "==> Smoke test passed"
