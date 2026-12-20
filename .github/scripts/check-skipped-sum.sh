#!/usr/bin/env bash
# Skipped-test gate over several parallel test shards.
# Usage: check-skipped-sum.sh <ceiling> <skipped-of-shard-1> <skipped-of-shard-2> [...]
# Every shard count must be a non-negative integer (an empty value means the shard never reported
# and fails the gate). The SUM must not exceed the ceiling. A skipped test is not a passed test.
set -euo pipefail

ceiling="${1:-}"
shift || true
if [[ ! "$ceiling" =~ ^[0-9]+$ || $# -lt 1 ]]; then
  echo "check-skipped-sum: usage: check-skipped-sum.sh <ceiling> <skipped>..." >&2
  exit 2
fi

sum=0
for value in "$@"; do
  if [[ ! "$value" =~ ^[0-9]+$ ]]; then
    echo "::error title=Skipped-test gate::a test shard reported no valid skipped count ('${value}'); the total cannot be verified"
    exit 1
  fi
  sum=$((sum + 10#$value))
done

echo "Skipped tests (sum of ${#} shards): ${sum} (ceiling $((10#$ceiling)))"
if (( sum > 10#$ceiling )); then
  echo "::error title=Skipped-test gate::${sum} tests were skipped, ceiling is $((10#$ceiling)). Find which test now skips (missing SQL Server, SoftHSM, swtpm or a wrong REQUIRE flag); raise the ceiling only with a written reason."
  exit 1
fi
