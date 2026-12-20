#!/usr/bin/env bash
# Behaviour tests of .github/scripts/check-test-skips.sh (the skipped-test gate).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
gate="$repo_root/.github/scripts/check-test-skips.sh"
temp_root="$(mktemp -d)"
trap 'rm -rf -- "$temp_root"' EXIT

failures=0
fail() { echo "FAIL: $*" >&2; failures=$((failures + 1)); }

# run_gate <name> <expected-exit> <log-content> [ceiling]
run_gate() {
  local name="$1" expected="$2" content="$3" ceiling="${4-}"
  local log="$temp_root/${name}.log"
  printf '%b' "$content" > "$log"
  local actual=0
  if [[ -n "$ceiling" ]]; then
    bash "$gate" "$log" "$ceiling" > "$temp_root/${name}.out" 2>&1 || actual=$?
  else
    bash "$gate" "$log" > "$temp_root/${name}.out" 2>&1 || actual=$?
  fi
  if [[ "$actual" != "$expected" ]]; then
    fail "$name: expected exit $expected, got $actual"
    sed 's/^/    /' "$temp_root/${name}.out" >&2
  fi
}

plain='Test run summary: Passed!\n  total: 3440\n  failed: 0\n  succeeded: 3424\n  skipped: 16\n'
# The real CI log carries ANSI colours and CRs on the summary line.
ansi='\x1b[32mTest run summary: Passed! \x1b[m  total: 3440   failed: 0 \x1b[32m  succeeded: 3424 \x1b[m  skipped: 16 \r\n'
oneline='Test run summary: Passed! total: 3440 failed: 0 succeeded: 3424 skipped: 16\n'

run_gate multiline_equal_to_ceiling 0 "$plain" 16
run_gate multiline_above_ceiling 1 "$plain" 15
run_gate equal_to_ceiling 0 "$oneline" 16
run_gate below_ceiling 0 "$oneline" 20
run_gate above_ceiling 1 "$oneline" 15
run_gate ansi_and_cr_are_removed 0 "$ansi" 16
run_gate ansi_above_ceiling 1 "$ansi" 10
run_gate zero_ceiling_with_skips 1 "$oneline" 0
run_gate zero_skips_zero_ceiling 0 'Test run summary: Passed! total: 5 failed: 0 succeeded: 5 skipped: 0\n' 0
run_gate report_only_without_ceiling 0 "$oneline"
run_gate summary_without_skipped_count_fails 1 'Test run summary: Passed!\n  total: 5\n  failed: 0\n' 16
# A leading zero must not turn the ceiling into an octal number.
nine='Test run summary: Passed! total: 20 failed: 0 succeeded: 11 skipped: 9\n'
ten='Test run summary: Passed! total: 20 failed: 0 succeeded: 10 skipped: 10\n'
run_gate leading_zero_08_with_nine_skips_fails 1 "$nine" 08
run_gate leading_zero_09_with_nine_skips_passes 0 "$nine" 09
run_gate leading_zero_010_is_ten_not_eight 0 "$ten" 010
run_gate leading_zero_010_with_eleven_skips_fails 1 'Test run summary: Passed! total: 20 failed: 0 succeeded: 9 skipped: 11\n' 010
run_gate no_summary_fails 1 'build output only\n' 16
run_gate no_summary_fails_without_ceiling 1 'build output only\n'
# Several test runs in one log: the skipped counts are added up.
run_gate two_runs_sum_above 1 'Test run summary: Passed! total: 10 failed: 0 succeeded: 5 skipped: 5\nTest run summary: Passed! total: 10 failed: 0 succeeded: 4 skipped: 6\n' 10
run_gate two_runs_sum_equal 0 'Test run summary: Passed! total: 10 failed: 0 succeeded: 5 skipped: 5\nTest run summary: Passed! total: 10 failed: 0 succeeded: 4 skipped: 6\n' 11

# Usage errors exit 2.
actual=0; bash "$gate" "$temp_root/missing.log" 16 > /dev/null 2>&1 || actual=$?
[[ "$actual" == 2 ]] || fail "missing log: expected exit 2, got $actual"
printf '%b' "$oneline" > "$temp_root/bad.log"
actual=0; bash "$gate" "$temp_root/bad.log" abc > /dev/null 2>&1 || actual=$?
[[ "$actual" == 2 ]] || fail "non-numeric ceiling: expected exit 2, got $actual"
actual=0; bash "$gate" "$temp_root/bad.log" -1 > /dev/null 2>&1 || actual=$?
[[ "$actual" == 2 ]] || fail "negative ceiling: expected exit 2, got $actual"

# The failure message must name the ceiling so the cause is clear in the CI annotation.
run_gate message_check 1 "$oneline" 3
grep -q 'ceiling is 3' "$temp_root/message_check.out" || fail "failure message does not name the ceiling"

if (( failures > 0 )); then
  echo "check-test-skips tests: $failures failure(s)" >&2
  exit 1
fi
echo "check-test-skips tests: all passed"
