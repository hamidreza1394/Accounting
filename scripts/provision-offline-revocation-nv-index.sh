#!/usr/bin/env bash
set -euo pipefail
umask 077

if [[ $# -ne 3 ]]; then
  echo "Usage: $0 <nv-index-offset> <platform-auth-file> <nv-index-auth-file>" >&2
  exit 2
fi

offset="$1"
platform_auth_file="$2"
nv_auth_file="$3"

[[ "$offset" =~ ^(0x[0-9a-fA-F]+|[0-9]+)$ ]] || { echo "Invalid NV index offset." >&2; exit 2; }
if [[ "$offset" == 0x* ]]; then
  numeric_offset=$((offset))
else
  numeric_offset=$((10#$offset))
fi
(( numeric_offset >= 0x1000 && numeric_offset <= 0x00FFFFFF )) || {
  echo "NV index offset must be between 0x1000 and 0x00FFFFFF." >&2
  exit 2
}
[[ -r "$platform_auth_file" ]] || { echo "Platform authorization file is not readable." >&2; exit 2; }
[[ -r "$nv_auth_file" ]] || { echo "NV index authorization file is not readable." >&2; exit 2; }
[[ -c /dev/tpmrm0 ]] || { echo "Local TPM resource-manager device /dev/tpmrm0 is unavailable." >&2; exit 1; }

command -v tpm2_nvdefine >/dev/null
command -v tpm2_nvreadpublic >/dev/null

# Explicit local TCTI: never use a TCP simulator or automatic device fallback.
export TPM2TOOLS_TCTI="device:/dev/tpmrm0"

tmpdir="$(mktemp -d /dev/shm/faranou-tpm-nv.XXXXXX)"
trap 'rm -rf "$tmpdir"' EXIT

# Create-only: an existing index causes TPM_RC_NV_DEFINED and is never removed or reset.
# TPMA_NV_PLATFORMCREATE is requested explicitly rather than relying on the tool to derive it from
# the platform hierarchy: the runtime provider requires the bit, and a define that omits it is
# refused with TPM_RC_ATTRIBUTES (0x182, "inconsistent attributes").
tpm2_nvdefine \
  -C p \
  -P "file:$platform_auth_file" \
  -p "file:$nv_auth_file" \
  -s 32 \
  -g sha256 \
  -a "nt=extend|authread|authwrite|platformcreate" \
  "$offset"

# Exact attribute allow-list on the numeric TPMA_NV mask (not on the human-readable names):
# nt=extend (0x40) | authwrite (0x4) | authread (0x40000) | platformcreate (0x40000000); only the status
# bit WRITTEN (0x20000000) may differ. Any extra bit (clear_stclear, orderly, writelocked, readlocked,
# no_da, policy bits ...) fails closed. The structured output has several "friendly:/value:" pairs
# (e.g. "hash algorithm"), so only the value under the "attributes:" key is read.
nvpublic="$(tpm2_nvreadpublic "$offset")"
attr_value="$(printf '%s\n' "$nvpublic" | awk '
  /^[[:space:]]*attributes:[[:space:]]*$/ { in_attr = 1; next }
  in_attr && /^[[:space:]]*value:[[:space:]]*/ { sub(/^[[:space:]]*value:[[:space:]]*/, ""); print; exit }
  in_attr && /^[[:space:]]*[A-Za-z][A-Za-z ]*:[[:space:]]*$/ { exit }
')"
if [[ ! "$attr_value" =~ ^0[xX][0-9a-fA-F]{1,8}$ ]]; then
  echo "Could not read the numeric NV index attributes; failing closed." >&2
  exit 1
fi
attrs=$((attr_value))
expected=$((0x40040044))
written=$((0x20000000))
if (( (attrs & ~written) != expected )); then
  printf 'Unexpected NV index attributes 0x%08X (expected 0x%08X, WRITTEN bit aside); failing closed.\n' "$attrs" "$expected" >&2
  exit 1
fi
# A fresh Extend index is "unwritten": tpm2_nvread on it fails with TPM_RC_NV_UNINITIALIZED by design, and the
# runtime treats it as the zero initial state. So verify the WRITTEN bit is absent instead of reading it.
if (( (attrs & written) != 0 )); then
  echo "The NV Extend index is already written; it is not a fresh index. Failing closed." >&2
  exit 1
fi

echo "Provisioned and verified TPM 2.0 NV Extend index offset $offset."
echo "Verified: index is unwritten (initial state). Runtime will verify SHA-256, Extend, AuthRead, AuthWrite and PlatformCreate."
echo "Record TPM identity and index offset only; never copy authorization values into logs or inventory."
