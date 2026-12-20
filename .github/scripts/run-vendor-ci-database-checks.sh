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
    test_results_directory="${FARANO_TEST_RESULTS_DIRECTORY:-${RUNNER_TEMP:-${TMPDIR:-/tmp}}/vendor-test-results}"
    mkdir -p "$test_results_directory"
    set +e
    dotnet test Vendor.sln --no-build --configuration Release -- --report-trx --results-directory "$test_results_directory" | tee "$test_output_file"
    test_exit_code="${PIPESTATUS[0]}"
    set -e
    if [[ "$test_exit_code" -ne 0 ]]; then
      {
        grep -E 'failed|Failed|Expected|Actual|Exception|Assert\\.|at Faranou\\.' "$test_output_file" | head -n 20 | while IFS= read -r summary_line; do
          printf '::error title=VendorTestFailure::%s\\n' "$summary_line"
        done
      } || true
      rm -f "$test_output_file"
      exit "$test_exit_code"
    fi
    if ! find "$test_results_directory" -type f -name '*.trx' -print -quit | grep -q .; then
      echo "::error title=Vendor TRX report::the Vendor test application completed without producing a TRX report"
      rm -f "$test_output_file"
      exit 1
    fi
    # Skipped-test gate. vendor-ci.yml sets FARANO_VENDOR_MAX_SKIPPED_TESTS (measured on a real
    # run), so a total above that number fails the job. Without the variable the number is only
    # reported (::warning::) and a missing summary does not fail the report-only mode.
    skip_gate="$(dirname "${BASH_SOURCE[0]}")/check-test-skips.sh"
    if [[ -n "${FARANO_VENDOR_MAX_SKIPPED_TESTS:-}" ]]; then
      bash "$skip_gate" "$test_output_file" "$FARANO_VENDOR_MAX_SKIPPED_TESTS" || { rm -f "$test_output_file"; exit 1; }
    else
      bash "$skip_gate" "$test_output_file" || echo "::warning title=Skipped-test gate::the skipped-test count could not be read (report-only)"
    fi
    python3 scripts/check_test_skip_identities.py \
      --baseline scripts/test-skip-baseline.json \
      --suite vendor \
      --trx-dir "$test_results_directory" || { rm -f "$test_output_file"; exit 1; }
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
