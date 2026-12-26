#!/usr/bin/env bash
# Production build of Faranou, in a fixed order:
#   1. npm ci (exact versions from ClientApp/package-lock.json)
#   2. type check and tests of the client
#   3. npm run build  -> Server/wwwroot/app
#   4. offline-resources check of the client build
#   5. dotnet publish of the server (net10.0, Release)
#   6. checks of the publish output: app/index.html, its JS/CSS, fonts and images
#   7. G2 content guard (D-041): package allow-list, no Vendor assemblies / private-key material
# Usage: scripts/publish.sh [output-directory] [--vendor-trust-file <public-keys.json>]   (default: artifacts/publish)
# --vendor-trust-file packages the public trust anchors as vendor-trust.json beside the server.
# The output directory is validated before anything is built or deleted
# (scripts/lib/publish-output.sh). FARANOU_PUBLISH_PREPARE_ONLY=1 stops after that step
# (used by scripts/tests/publish-output.test.sh).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
# shellcheck source=lib/publish-output.sh
source "$repo_root/scripts/lib/publish-output.sh"

requested=""
requested_given=""
vendor_trust=""
while [ "$#" -gt 0 ]; do
  case "$1" in
    --vendor-trust-file)
      [ "$#" -ge 2 ] || { echo "publish: --vendor-trust-file needs a path" >&2; exit 1; }
      vendor_trust="$2"; shift 2 ;;
    --vendor-trust-file=*) vendor_trust="${1#*=}"; shift ;;
    -*) echo "publish: unknown option $1" >&2; exit 1 ;;
    *)
      [ -z "$requested_given" ] || { echo "publish: give one output directory" >&2; exit 1; }
      requested="$1"; requested_given=1; shift ;;
  esac
done
[ -n "$requested_given" ] || requested="$repo_root/artifacts/publish"

# Without the option, package the file the Vendor panel on this machine exported (VendorTrustLocation).
if [ -z "$vendor_trust" ]; then
  # The same folder .NET calls LocalApplicationData on each system.
  case "${OSTYPE:-}" in
    msys*|cygwin*) local_data="${LOCALAPPDATA:-}" ;;
    darwin*) local_data="${HOME:+$HOME/Library/Application Support}" ;;
    *) local_data="${XDG_DATA_HOME:-${HOME:+$HOME/.local/share}}" ;;
  esac
  exported="$local_data/Faranou/vendor-trust.json"
  if [ -n "$local_data" ] && [ -f "$exported" ]; then
    vendor_trust="$exported"
    echo "publish: packaging the vendor public keys from $exported"
  fi
fi

if [ -n "$vendor_trust" ]; then
  # The same strict rules Server.exe applies at start (VendorTrustFile.Parse): a file that would stop the
  # installed service is refused before anything is built (scripts/lib/check-vendor-trust-file.mjs).
  [ -f "$vendor_trust" ] || { echo "publish: the vendor trust file does not exist" >&2; exit 1; }
  vendor_trust="$(realpath -- "$vendor_trust")"
  node "$repo_root/scripts/lib/check-vendor-trust-file.mjs" "$vendor_trust"
else
  echo "publish: WARNING: no --vendor-trust-file; the package carries no vendor trust anchors." >&2
fi
output="$(faranou_resolve_output "$requested" "$repo_root")"
faranou_prepare_output "$output"
echo "==> Output directory: $output"

if [ "${FARANOU_PUBLISH_PREPARE_ONLY:-}" = "1" ]; then
  exit 0
fi

echo "==> Client: npm ci"
cd "$repo_root/ClientApp"
npm ci --no-fund --no-audit

echo "==> Client: type check and tests"
npm run typecheck
npm test

echo "==> Client: production build (Server/wwwroot/app)"
npm run build
npm run check:offline

echo "==> Server: dotnet publish -> $output"
cd "$repo_root"
dotnet publish Server/Server.csproj --configuration Release --output "$output"

echo "==> Publish output: required client files"
test -f "$output/wwwroot/app/index.html" || { echo "missing wwwroot/app/index.html in the publish output" >&2; exit 1; }
ls "$output"/wwwroot/app/assets/*.js >/dev/null 2>&1 || { echo "no JavaScript bundle in wwwroot/app/assets" >&2; exit 1; }
ls "$output"/wwwroot/app/assets/*.css >/dev/null 2>&1 || { echo "no stylesheet in wwwroot/app/assets" >&2; exit 1; }

# The same static check as above, now against the publish output: every font, image and
# bundle that the client references must be present in the published wwwroot.
node "$repo_root/ClientApp/scripts/check-offline-build.mjs" --wwwroot "$output/wwwroot"

if [ -n "$vendor_trust" ]; then
  cp -- "$vendor_trust" "$output/vendor-trust.json"
fi

echo "==> Publish output: G2 content guard (D-041 allow-list; no Vendor assemblies / private keys)"
faranou_assert_customer_publish_clean "$output"

echo "==> Published to $output"
