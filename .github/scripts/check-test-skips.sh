#!/usr/bin/env bash
# Gate on the number of skipped tests in a `dotnet test` log.
#
# Why: a skipped test is not a passed test. The REQUIRE flags (FARANOU_REQUIRE_SQLSERVER,
# FARANO_REQUIRE_VENDOR_SQLSERVER, FARANO_REQUIRE_PKCS11) turn missing infrastructure into a
# failure, but a test class without such a guard (or a guard with a wrong name) can still skip
# silently and CI stays green. This gate makes any NEW skip visible: the job fails when the
# number of skipped tests is above the ceiling that was measured on a real CI run.
#
# Usage: check-test-skips.sh <log-file> [max-skipped]
#   <log-file>     output of `dotnet test` (ANSI colours and CRs are removed here)
#   [max-skipped]  non-negative integer ceiling. When empty or missing the script only REPORTS
#                  the number (::warning::) and exits 0, so a new job can be calibrated from a
#                  real run before the gate is enforced.
# Exit codes: 0 = within the ceiling (or report-only), 1 = above the ceiling or no summary found,
#             2 = bad usage.
# Lowering the ceiling is always allowed; raising it needs a written reason in the pull request.
set -euo pipefail

log_file="${1:-}"
max_skipped="${2:-}"

if [[ -z "$log_file" || ! -f "$log_file" ]]; then
  echo "check-test-skips: log file '${log_file}' not found (usage: check-test-skips.sh <log-file> [max-skipped])" >&2
  exit 2
fi
if [[ -n "$max_skipped" && ! "$max_skipped" =~ ^[0-9]+$ ]]; then
  echo "check-test-skips: max-skipped must be a non-negative integer, got '${max_skipped}'" >&2
  exit 2
fi

# Bash arithmetic reads a leading zero as octal ("08" is an error, "010" is 8): force base 10.
if [[ -n "$max_skipped" ]]; then
  max_skipped=$((10#$max_skipped))
fi

clean_log="$(sed -e 's/\x1b\[[0-9;]*m//g' -e 's/\r//g' "$log_file")"

# `dotnet test` (Microsoft.Testing.Platform) prints one block per test run:
#   Test run summary: Passed!
#     total: 3440
#     failed: 0
#     succeeded: 3424
#     skipped: 16
# The count that follows each "Test run summary" line is read (also when it is on the same line);
# the counts of several runs in one log are added up.
parsed="$(printf '%s\n' "$clean_log" | awk '
  /Test run summary/ { summaries++; waiting = 1 }
  waiting && match($0, /skipped:[ \t]*[0-9]+/) {
    value = substr($0, RSTART, RLENGTH); sub(/skipped:[ \t]*/, "", value)
    sum += value; found++; waiting = 0
  }
  END { printf "%d %d %d\n", summaries, found, sum }')"
read -r summaries found total_skipped <<< "$parsed"

if (( summaries == 0 )); then
  echo "::error title=Skipped-test gate::no 'Test run summary' found in the log; the number of skipped tests cannot be verified"
  exit 1
fi
if (( found != summaries )); then
  echo "::error title=Skipped-test gate::${summaries} test run summaries but only ${found} 'skipped:' counts could be read; the number of skipped tests cannot be verified"
  exit 1
fi

echo "Skipped tests: ${total_skipped}${max_skipped:+ (ceiling ${max_skipped})}"

# Lets a CI job hand the count to a later job (the aggregator sums the shards).
if [[ -n "${GITHUB_OUTPUT:-}" ]]; then
  echo "skipped=${total_skipped}" >> "$GITHUB_OUTPUT"
fi

if [[ -z "$max_skipped" ]]; then
  echo "::warning title=Skipped-test gate::${total_skipped} skipped tests; no ceiling is set yet (report-only)"
  exit 0
fi

if (( total_skipped > max_skipped )); then
  echo "::error title=Skipped-test gate::${total_skipped} tests were skipped, ceiling is ${max_skipped}. A skipped test is not a passed test: find which test now skips (missing SQL Server, SoftHSM, swtpm or a wrong REQUIRE flag) and fix the cause; raise the ceiling only with a written reason."
  exit 1
fi

if (( total_skipped < max_skipped )); then
  echo "::notice title=Skipped-test gate::${total_skipped} skipped, below the ceiling ${max_skipped}; the ceiling can be lowered"
fi
exit 0
