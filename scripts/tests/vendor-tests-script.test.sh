#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
temp_root="$(mktemp -d)"
trap 'rm -rf -- "$temp_root"' EXIT
fake_bin="$temp_root/bin"
calls_file="$temp_root/dotnet-calls.log"
dp_path_file="$temp_root/dp-path.txt"
connection_string_file="$temp_root/connection-string.txt"
mkdir -p "$fake_bin"

cat > "$fake_bin/dotnet" <<'DOTNET'
#!/usr/bin/env bash
set -euo pipefail
printf '%s\n' "$*" >> "$DOTNET_CALLS_FILE"
printf '%s\n' "$FARANO_VENDOR_DataProtection__KeysDirectory" > "$DOTNET_DP_DIR_FILE"
printf '%s' "$FARANO_VENDOR_ConnectionStrings__VendorDb" > "$DOTNET_CONNECTION_STRING_FILE"
exit "${FAKE_DOTNET_EXIT_CODE:-0}"
DOTNET
chmod +x "$fake_bin/dotnet"

run_vendor_tests() {
  DOTNET_CALLS_FILE="$calls_file" \
  DOTNET_DP_DIR_FILE="$dp_path_file" \
  DOTNET_CONNECTION_STRING_FILE="$connection_string_file" \
  PATH="$fake_bin:$PATH" \
    "$repo_root/scripts/dev/vendor-tests.sh" "$@"
}

assert_safe_connection_string() {
  local connection_string
  connection_string="$(cat "$connection_string_file")"
  [[ "$connection_string" == *"Integrated Security=true"* ]]
  ! grep -qi 'password[[:space:]]*=' "$connection_string_file"
}

: > "$calls_file"
run_vendor_tests --no-build
mapfile -t no_build_calls < "$calls_file"
[[ "${#no_build_calls[@]}" -eq 1 ]]
[[ "${no_build_calls[0]}" == "test Vendor.sln --no-restore --no-build --configuration Release" ]]
dp_path="$(cat "$dp_path_file")"
[[ -n "$dp_path" && ! -e "$dp_path" ]]
assert_safe_connection_string

: > "$calls_file"
run_vendor_tests
mapfile -t build_calls < "$calls_file"
[[ "${#build_calls[@]}" -eq 3 ]]
[[ "${build_calls[0]}" == "restore Vendor.sln" ]]
[[ "${build_calls[1]}" == "build Vendor.sln --no-restore --configuration Release" ]]
[[ "${build_calls[2]}" == "test Vendor.sln --no-restore --no-build --configuration Release" ]]
dp_path="$(cat "$dp_path_file")"
[[ -n "$dp_path" && ! -e "$dp_path" ]]
assert_safe_connection_string

# A failing test command must propagate its exit code and still remove the temp key directory.
: > "$calls_file"
set +e
FAKE_DOTNET_EXIT_CODE=23 run_vendor_tests --no-build
failure_status=$?
set -e
[[ "$failure_status" -eq 23 ]]
mapfile -t failure_calls < "$calls_file"
[[ "${#failure_calls[@]}" -eq 1 ]]
[[ "${failure_calls[0]}" == "test Vendor.sln --no-restore --no-build --configuration Release" ]]
dp_path="$(cat "$dp_path_file")"
[[ -n "$dp_path" && ! -e "$dp_path" ]]
assert_safe_connection_string

echo "vendor-tests script behavior: 3 scenarios passed (including failure cleanup)"
