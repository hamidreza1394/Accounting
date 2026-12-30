#!/usr/bin/env bash
# Runs one deterministic shard of the .NET test suite so that CI can run the shards in parallel.
#
# Usage: run-test-shard.sh <shard> <shard-count> [--list]
#   <shard>        1..<shard-count>
#   <shard-count>  number of shards (the workflow matrix and this number must agree)
#   --list         only print the test classes assigned to this shard (used by the partition tests)
#
# How the split works: every test class of Template.Tests is assigned to exactly one shard by
# CRC32(class name) mod shard-count. Whole classes stay together, so IClassFixture/collection
# fixtures behave as before. The assignment is a pure function of the class name: no list has
# to be maintained and a new class is picked up automatically. Shard 1 also runs the other test
# project(s) of Template.sln, so no test project is ever left out.
#
# Safety nets (each one fails the job instead of silently running fewer tests):
#  - the class listing must be non-empty and every listed class must be assigned to a shard;
#  - a test project that this script does not know is a hard error (it would otherwise never run);
#  - the run uses `dotnet test`, so the output keeps the "Test run summary" block that the
#    skipped-test gate (check-test-skips.sh) reads; the gate sums the logs of all shards.
# A skipped test is not a passed test: the REQUIRE flags of the workflow stay in force per shard.
set -euo pipefail

shard="${1:-}"
count="${2:-}"
mode="${3:-run}"

if [[ ! "$shard" =~ ^[0-9]+$ || ! "$count" =~ ^[0-9]+$ ]] || (( 10#$count < 1 || 10#$shard < 1 || 10#$shard > 10#$count )); then
  echo "run-test-shard: usage: run-test-shard.sh <shard 1..N> <shard-count> [--list]" >&2
  exit 2
fi
shard=$((10#$shard)); count=$((10#$count))

main_project="tests/Template.Tests/Template.Tests.csproj"
extra_projects=(
  "tests/Licensing.Contracts.Tests/Licensing.Contracts.Tests.csproj"
  "tests/Ai.Core.Tests/Ai.Core.Tests.csproj"
 )
exe="tests/Template.Tests/bin/Release/net10.0/Template.Tests"

# Every test project that Template.sln builds must be known here. Project paths are read from
# the solution entries themselves (the second quoted field), without any restriction on the
# characters of the directory or file name; backslashes, ./ and ../ segments are normalized
# before the comparison.
# Paths are normalized lexically (realpath -m -s: "./" and "dir/../" segments are resolved, no
# symlink is followed) relative to the repository root before the tests/ filter is applied.
unknown="$(grep -E '^Project\(' Template.sln | grep -oE '"[^"]*\.csproj"' | tr -d '"' | sed -E 's#\\#/#g' \
  | while IFS= read -r sln_path; do realpath -m -s --relative-to=. -- "$sln_path"; done \
  | grep -iE '^tests/' | sort -u \
  | grep -vxF -e "$main_project" "${extra_projects[@]/#/-e}" || true)"
if [[ -n "$unknown" ]]; then
  echo "::error title=Test shards::Template.sln contains a test project that run-test-shard.sh does not run: ${unknown}"
  exit 1
fi

[[ -x "$exe" ]] || { echo "::error title=Test shards::${exe} not built (run the Release build first)" >&2; exit 1; }

# Every non-empty line of the listing is a class name; none is dropped. A line that cannot be a
# class name (it contains whitespace, e.g. a banner or an error text) fails the job explicitly
# instead of being filtered out, so a class can never silently fall out of every shard.
# A failing runner must fail the job (pipefail): only grep's "no line selected" (status 1) is
# tolerated here, because an empty listing is rejected explicitly below.
if ! raw_classes="$({ "$exe" -list classes -noLogo | tr -d '\r' | sed -e 's/\x1b\[[0-9;]*m//g' \
  | { grep -v '^[[:space:]]*$' || [[ $? -eq 1 ]]; } | sort -u; })"; then
  echo "::error title=Test shards::listing the test classes failed"
  exit 1
fi
if bad="$(printf '%s\n' "$raw_classes" | grep -E '[[:space:]]' || true)" && [[ -n "$bad" ]]; then
  echo "::error title=Test shards::unexpected line in the test class listing: ${bad%%$'\n'*}"
  exit 1
fi
all_classes="$raw_classes"
total_classes="$(printf '%s\n' "$all_classes" | grep -c . || true)"
if (( total_classes < 1 )); then
  echo "::error title=Test shards::no test class was listed; refusing to run an empty shard"
  exit 1
fi

mine=()
assigned=0
while IFS= read -r name; do
  [[ -n "$name" ]] || continue
  crc="$(printf '%s' "$name" | cksum | cut -d' ' -f1)"
  if (( crc % count + 1 == shard )); then
    mine+=("$name")
  fi
  assigned=$((assigned + 1))
done <<< "$all_classes"

if (( assigned != total_classes )); then
  echo "::error title=Test shards::assigned ${assigned} of ${total_classes} classes"
  exit 1
fi

if [[ "$mode" == "--list" ]]; then
  printf '%s\n' "${mine[@]}"
  exit 0
fi

if (( ${#mine[@]} < 1 )); then
  echo "::error title=Test shards::shard ${shard}/${count} has no class"
  exit 1
fi

# Optional: TRX_RESULTS_DIR makes every dotnet test call write its TRX report there (the identity
# gate of the skipped tests reads them). Unset = no report, as before.
trx_args=()
if [[ -n "${TRX_RESULTS_DIR:-}" ]]; then
  mkdir -p -- "$TRX_RESULTS_DIR"
  trx_args=(-- --report-trx --results-directory "$TRX_RESULTS_DIR")
fi

echo "Shard ${shard}/${count}: ${#mine[@]} of ${total_classes} Template.Tests classes"
dotnet test --project "$main_project" --no-build --configuration Release --filter-class "${mine[@]}" "${trx_args[@]}"

if (( shard == 1 )); then
  for project in "${extra_projects[@]}"; do
    dotnet test --project "$project" --no-build --configuration Release "${trx_args[@]}"
  done
fi
