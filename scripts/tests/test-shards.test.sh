#!/usr/bin/env bash
# Behaviour tests of the parallel-test helpers:
#   .github/scripts/check-skipped-sum.sh  (skipped-test gate over the shards)
#   .github/scripts/check-test-skips.sh   (hands the count to a later job via GITHUB_OUTPUT)
#   .github/scripts/run-test-shard.sh     (argument validation; the partition itself is verified at run time)
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
sum_gate="$repo_root/.github/scripts/check-skipped-sum.sh"
skip_gate="$repo_root/.github/scripts/check-test-skips.sh"
shard_script="$repo_root/.github/scripts/run-test-shard.sh"
temp_root="$(mktemp -d)"
trap 'rm -rf -- "$temp_root"' EXIT

failures=0
fail() { echo "FAIL: $*" >&2; failures=$((failures + 1)); }

# expect <name> <expected-exit> <command...>
expect() {
  local name="$1" expected="$2"; shift 2
  local actual=0
  "$@" > "$temp_root/out" 2>&1 || actual=$?
  if [[ "$actual" != "$expected" ]]; then
    fail "$name: expected exit $expected, got $actual"
    sed 's/^/    /' "$temp_root/out" >&2
  fi
}

# --- sum gate
expect sum_equal_to_ceiling 0 bash "$sum_gate" 16 10 6
expect sum_above_ceiling 1 bash "$sum_gate" 16 10 7
expect sum_zero 0 bash "$sum_gate" 0 0 0
expect sum_zero_ceiling_with_skip 1 bash "$sum_gate" 0 0 1
expect missing_shard_value_fails 1 bash "$sum_gate" 16 10 ""
expect non_numeric_shard_value_fails 1 bash "$sum_gate" 16 10 abc
expect negative_shard_value_fails 1 bash "$sum_gate" 16 10 -1
expect leading_zero_is_decimal 0 bash "$sum_gate" 09 08 01
expect leading_zero_is_decimal_above 1 bash "$sum_gate" 08 08 01
expect bad_ceiling_is_usage_error 2 bash "$sum_gate" x 1 2
expect no_shard_is_usage_error 2 bash "$sum_gate" 16
expect three_shards_summed 1 bash "$sum_gate" 16 6 6 5

# --- the per-shard script hands its count over through GITHUB_OUTPUT
log="$temp_root/shard.log"
printf 'Test run summary: Passed!\n  total: 100\n  failed: 0\n  succeeded: 93\n  skipped: 7\n' > "$log"
out_file="$temp_root/github-output"
: > "$out_file"
GITHUB_OUTPUT="$out_file" bash "$skip_gate" "$log" > /dev/null
if [[ "$(cat "$out_file")" != "skipped=7" ]]; then
  fail "GITHUB_OUTPUT: expected 'skipped=7', got '$(cat "$out_file")'"
fi

# --- shard script: argument validation (no build needed)
expect shard_zero 2 bash "$shard_script" 0 2
expect shard_above_count 2 bash "$shard_script" 3 2
expect shard_non_numeric 2 bash "$shard_script" a 2
expect count_zero 2 bash "$shard_script" 1 0
expect shard_missing 2 bash "$shard_script"

# --- shard script: project guard and class discovery run in a throw-away repo layout with a fake runner
fake_repo="$temp_root/fake-repo"
mkdir -p "$fake_repo/tests/Template.Tests/bin/Release/net10.0"
fake_exe="$fake_repo/tests/Template.Tests/bin/Release/net10.0/Template.Tests"
write_sln() {  # write_sln <extra csproj path as written in the .sln>...
  {
    printf '%s\n' 'Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "A", "tests\Template.Tests\Template.Tests.csproj", "{1}"'
    printf '%s\n' 'Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "B", "tests\Licensing.Contracts.Tests\Licensing.Contracts.Tests.csproj", "{2}"'
    local extra
    for extra in "$@"; do
      echo "Project(\"{9A19103F-16F7-4668-BE54-9A1E7A4F7556}\") = \"X\", \"$extra\", \"{3}\""
    done
  } > "$fake_repo/Template.sln"
}
write_exe() {  # write_exe <line>...  : the fake runner prints these lines for "-list classes"
  { echo '#!/usr/bin/env bash'; printf 'printf "%%s\\n" '; printf '%q ' "$@"; echo; } > "$fake_exe"
  chmod +x "$fake_exe"
}
in_fake_repo() { ( cd "$fake_repo" && "$@" ); }

write_sln; write_exe Template.Tests.A Template.Tests.B
expect known_projects_pass 0 in_fake_repo bash "$shard_script" 1 2 --list
write_sln 'tests\New-Suite\New-Suite.csproj'
expect unknown_project_with_hyphen_fails 1 in_fake_repo bash "$shard_script" 1 2 --list
write_sln 'tests/New.Tests/New.Tests.csproj'
expect unknown_project_with_slashes_fails 1 in_fake_repo bash "$shard_script" 1 2 --list
write_sln '.\tests\New.Tests\New.Tests.csproj'
expect unknown_project_dot_backslash_fails 1 in_fake_repo bash "$shard_script" 1 2 --list
write_sln './tests/New.Tests/New.Tests.csproj'
expect unknown_project_dot_slash_fails 1 in_fake_repo bash "$shard_script" 1 2 --list
write_sln 'src/../tests/New.Tests/New.Tests.csproj'
expect unknown_project_dotdot_fails 1 in_fake_repo bash "$shard_script" 1 2 --list
write_sln 'tests\\Template.Tests\\..\\Template.Tests\\Template.Tests.csproj'
expect known_project_with_dotdot_passes 0 in_fake_repo bash "$shard_script" 1 2 --list
write_sln
write_exe Template.Tests.A 'Template.Tests.آزمون'
out_all="$(in_fake_repo bash "$shard_script" 1 1 --list)"
if [[ "$out_all" != *'Template.Tests.آزمون'* ]]; then
  fail "non-ASCII class name was dropped from the shard listing: $out_all"
fi
write_exe Template.Tests.A 'error: something went wrong'
expect unexpected_listing_line_fails 1 in_fake_repo bash "$shard_script" 1 1 --list
write_exe Template.Tests.A; printf 'exit 3\n' >> "$fake_exe"
expect runner_failure_after_partial_listing_fails 1 in_fake_repo bash "$shard_script" 1 1 --list
write_exe
expect empty_listing_fails 1 in_fake_repo bash "$shard_script" 1 1 --list

if (( failures > 0 )); then
  echo "$failures test(s) failed" >&2
  exit 1
fi
echo "All shard helper tests passed"
