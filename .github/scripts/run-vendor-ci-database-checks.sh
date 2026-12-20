#!/usr/bin/env bash
set -euo pipefail

build_connection_string() {
  local database="$1"
  local password="${MSSQL_SA_PASSWORD:?ephemeral SQL Server password is unavailable}"
  local value

  value="Server=localhost,1433"
  value+=";Database=${database}"
  value+=";User Id=sa"
  value+=";Password=${password}"
  value+=";TrustServerCertificate=True"
  value+=";Encrypt=True"
  printf '%s' "$value"
}

mask_connection_string() {
  printf '::add-mask::%s\n' "$1"
}

case "${1:-}" in
  test)
    vendor_auth_db="$(build_connection_string FaranouVendorAuthTests)"
    vendor_tests_db="$(build_connection_string FaranouVendorTests)"
    customer_tests_db="$(build_connection_string FaranouTests)"

    # Mask each complete value before it enters the child process environment.
    mask_connection_string "$vendor_auth_db"
    mask_connection_string "$vendor_tests_db"
    mask_connection_string "$customer_tests_db"

    export FARANO_VENDOR_ConnectionStrings__VendorDb="$vendor_auth_db"
    export FARANO_VENDOR_TEST_SQLSERVER="$vendor_tests_db"
    export FARANOU_TEST_SQLSERVER="$customer_tests_db"
    test_output_file="$(mktemp)"
    set +e
    dotnet test Vendor.sln --configuration Release | tee "$test_output_file"
    test_exit_code="${PIPESTATUS[0]}"
    set -e
    if [[ "$test_exit_code" -ne 0 ]]; then
      grep -E 'failed|Failed|Expected|Actual|Exception|Assert\.|at Faranou\.' "$test_output_file" | head -n 20 | while IFS= read -r summary_line; do
        printf '::error title=VendorTestFailure::%s\n' "$summary_line"
      done
      rm -f "$test_output_file"
      exit "$test_exit_code"
    fi
    # Report how many tests were skipped. FARANO_VENDOR_MAX_SKIPPED_TESTS is not set yet: the
    # first runs only report the number (::warning::); once a real CI run has measured it, set
    # the variable in vendor-ci.yml and the gate fails on any new skip. A missing summary does
    # not fail the report-only mode.
    skip_gate="$(dirname "${BASH_SOURCE[0]}")/check-test-skips.sh"
    if [[ -n "${FARANO_VENDOR_MAX_SKIPPED_TESTS:-}" ]]; then
      bash "$skip_gate" "$test_output_file" "$FARANO_VENDOR_MAX_SKIPPED_TESTS" || { rm -f "$test_output_file"; exit 1; }
    else
      bash "$skip_gate" "$test_output_file" || echo "::warning title=Skipped-test gate::the skipped-test count could not be read (report-only)"
    fi
    rm -f "$test_output_file"
    ;;
  ef-snapshot)
    master_db="$(build_connection_string master)"
    mask_connection_string "$master_db"
    export FARANO_VENDOR_ConnectionStrings__VendorDb="$master_db"
    dotnet ef migrations has-pending-model-changes \
      --project Vendor/Vendor.Persistence/Vendor.Persistence.csproj \
      --startup-project Vendor/Vendor.Host/Vendor.Host.csproj \
      --context VendorDbContext
    ;;
  *)
    echo "Usage: run-vendor-ci-database-checks.sh {test|ef-snapshot}" >&2
    exit 2
    ;;
esac
