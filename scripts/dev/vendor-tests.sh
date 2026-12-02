#!/usr/bin/env bash
# Runs the Vendor solution tests locally with a CI-equivalent environment so the
# result matches the Vendor CI "build-test-package" job as closely as this host allows.
#
# Why this exists: several Vendor HTTP integration tests resolve `VendorDbContext`
# options at request time. Without `FARANO_VENDOR_ConnectionStrings__VendorDb` the
# app fails those requests with "Vendor persistence is not configured" and 14 tests
# report 500 instead of 401/404 — an environment gap, not a code failure. Vendor CI
# sets that variable (plus Development mode and a Data Protection key directory)
# through .github/scripts/run-vendor-ci-database-checks.sh. This script mirrors the
# same environment locally so a plain local run is trustworthy.
#
# What this script does NOT do:
#   * it does not start SQL Server; SQL Server/E2E tests stay gated and skip exactly
#     like CI would when FARANO_VENDOR_TEST_SQLSERVER/FARANOU_TEST_SQLSERVER are unset.
#     For the full gated suite run scripts/dev/test-sqlserver.sh up first and export
#     FARANO_VENDOR_TEST_SQLSERVER/FARANOU_TEST_SQLSERVER as it prints.
#   * it does not set FARANO_REQUIRE_* flags; passing them through the environment
#     keeps the CI contract (unset locally => skips allowed, in CI => hard failure).
#   * it never writes anything inside the repository; the Data Protection key
#     directory is a disposable temp path removed on exit.
#
# Usage:
#   scripts/dev/vendor-tests.sh            # restore + build + test (Release)
#   scripts/dev/vendor-tests.sh --no-build # test an existing Release build without restore/build
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$repo_root"

case "${1:-}" in
  "") run_build=true ;;
  --no-build) run_build=false ;;
  *) echo "vendor-tests: unknown argument '$1' (usage: vendor-tests.sh [--no-build])" >&2; exit 1 ;;
esac

if ! command -v dotnet >/dev/null 2>&1; then
  echo "vendor-tests: dotnet is not installed; run scripts/dev/install-dotnet.sh first." >&2
  exit 1
fi

# CI parity (see .github/workflows/vendor-ci.yml build-test-package and
# .github/scripts/run-vendor-ci-database-checks.sh):
#   * Development environment for the WebApplicationFactory-based HTTP tests;
#   * a VendorDb connection string so DbContext options resolve. The placeholder
#     below is never dialled by the gated-off tests (SQL Server tests require
#     FARANO_VENDOR_TEST_SQLSERVER, which is intentionally not set here);
#   * a stable, writable Data Protection key directory outside the repo.
export ASPNETCORE_ENVIRONMENT="Development"
export FARANO_VENDOR_ConnectionStrings__VendorDb="Server=127.0.0.1,1433;Database=FaranouVendorLocalPlaceholder;User Id=sa;Password=LocalPlaceholder-NotARealSecret;TrustServerCertificate=True;Encrypt=True;Connection Timeout=2"
dp_keys_dir="$(mktemp -d /tmp/faranou-vendor-dp-keys.XXXXXX)"
trap 'rm -rf -- "$dp_keys_dir"' EXIT
export FARANO_VENDOR_DataProtection__KeysDirectory="$dp_keys_dir"

if [[ "$run_build" == true ]]; then
  echo "vendor-tests: restoring Vendor.sln"
  dotnet restore Vendor.sln

  echo "vendor-tests: building Vendor.sln (Release)"
  dotnet build Vendor.sln --no-restore --configuration Release
fi

echo "vendor-tests: testing Vendor.sln (SQL Server gated tests skip without FARANO_VENDOR_TEST_SQLSERVER)"
test_args=(--no-restore --configuration Release)
if [[ "$run_build" == false ]]; then
  test_args+=(--no-build)
fi
dotnet test Vendor.sln "${test_args[@]}"
