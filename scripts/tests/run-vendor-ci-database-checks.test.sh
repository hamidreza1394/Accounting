#!/usr/bin/env bash
# Behaviour tests for the Vendor CI database-check runner's TRX reporting contract.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
runner="$repo_root/.github/scripts/run-vendor-ci-database-checks.sh"
temp_root="$(mktemp -d)"
trap 'rm -rf -- "$temp_root"' EXIT
fake_bin="$temp_root/bin"
calls_file="$temp_root/dotnet-calls.log"
mkdir -p "$fake_bin"

cat > "$fake_bin/dotnet" <<'DOTNET'
#!/usr/bin/env bash
set -euo pipefail
printf '%s\n' "$*" >> "$DOTNET_CALLS_FILE"
if [[ "${FAKE_DOTNET_EXIT_CODE:-0}" != 0 ]]; then
  exit "$FAKE_DOTNET_EXIT_CODE"
fi
if [[ "$1" == test ]]; then
  results_dir=""
  previous=""
  for arg in "$@"; do
    if [[ "$previous" == --results-directory ]]; then results_dir="$arg"; fi
    previous="$arg"
  done
  if [[ "${FAKE_WRITE_TRX:-1}" == 1 ]]; then
    mkdir -p "$results_dir"
    printf '<TestRun />\n' > "$results_dir/fake.trx"
  fi
  printf 'Test run summary: Passed! total: 3 failed: 0 succeeded: 3 skipped: 0\n'
fi
DOTNET
chmod +x "$fake_bin/dotnet"

run_runner() {
  : > "$calls_file"
  env \
    PATH="$fake_bin:$PATH" \
    DOTNET_CALLS_FILE="$calls_file" \
    MSSQL_SA_PASSWORD='TestOnly-NotASecret' \
    FARANO_TEST_RESULTS_DIRECTORY="$temp_root/results" \
    FARANO_VENDOR_MAX_SKIPPED_TESTS=0 \
    "$@" bash "$runner" test
}

# A successful run must pass TRX options to dotnet and produce a report.
run_runner env FAKE_WRITE_TRX=1 > "$temp_root/success.out" 2>&1
grep -q -- '--report-trx' "$calls_file" || { echo 'TRX reporter option was not passed to dotnet' >&2; exit 1; }
grep -q -- '--results-directory' "$calls_file" || { echo 'TRX result directory was not passed to dotnet' >&2; exit 1; }
test -s "$temp_root/results/fake.trx"

# A green test run without a TRX file must fail closed.
rm -rf "$temp_root/results"
status=0
run_runner env FAKE_WRITE_TRX=0 > "$temp_root/missing-report.out" 2>&1 || status=$?
[[ "$status" -eq 1 ]] || { echo "missing TRX report: expected exit 1, got $status" >&2; exit 1; }
grep -q 'without producing a TRX report' "$temp_root/missing-report.out"

# The original test failure exit code must be preserved.
status=0
run_runner env FAKE_DOTNET_EXIT_CODE=23 > "$temp_root/test-failure.out" 2>&1 || status=$?
[[ "$status" -eq 23 ]] || { echo "test failure: expected exit 23, got $status" >&2; exit 1; }

echo 'Vendor CI TRX runner behavior: 3 scenarios passed'
