#!/usr/bin/env bash
# Tests of the output-directory guard of scripts/publish.sh (no build is run:
# FARANOU_PUBLISH_PREPARE_ONLY=1). Every refused case also proves that nothing was deleted.
# Usage: scripts/tests/publish-output.test.sh
set -uo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)"
publish="$repo_root/scripts/publish.sh"
sandbox="$(mktemp -d)"
trap 'rm -rf -- "$sandbox"' EXIT
failures=0
passed=0

mkdir -p "$sandbox/home" "$sandbox/work" "$sandbox/outside"
echo keep > "$sandbox/home/sentinel"
echo keep > "$sandbox/work/sentinel"

run() { # run <cwd> <args...> -> exit code; HOME points into the sandbox
  local cwd="$1"; shift
  (cd "$cwd" && HOME="$sandbox/home" XDG_DATA_HOME="$sandbox/home/.local/share" LOCALAPPDATA="$sandbox/home/AppData" FARANOU_PUBLISH_PREPARE_ONLY=1 bash "$publish" "$@" >/dev/null 2>"$sandbox/stderr")
}

expect_refused() { # expect_refused <name> <cwd> <path> <file-that-must-survive>
  local name="$1" cwd="$2" path="$3" survivor="$4"
  if run "$cwd" "$path"; then
    echo "FAIL $name: accepted '$path'"; failures=$((failures + 1)); return
  fi
  if ! grep -q "refusing output directory" "$sandbox/stderr"; then
    echo "FAIL $name: no refusal message"; failures=$((failures + 1)); return
  fi
  if [ ! -e "$survivor" ]; then
    echo "FAIL $name: $survivor was deleted"; failures=$((failures + 1)); return
  fi
  echo "ok   $name"; passed=$((passed + 1))
}

expect_accepted() { # expect_accepted <name> <cwd> <path> <expected-canonical>
  local name="$1" cwd="$2" path="$3" expected="$4"
  if ! run "$cwd" "$path"; then
    echo "FAIL $name: refused '$path': $(cat "$sandbox/stderr")"; failures=$((failures + 1)); return
  fi
  if [ ! -f "$expected/.faranou-publish-output" ]; then
    echo "FAIL $name: marker missing in $expected"; failures=$((failures + 1)); return
  fi
  echo "ok   $name"; passed=$((passed + 1))
}

# --- refused paths ----------------------------------------------------------------
expect_refused "file-system root"            "$sandbox/work" "/"                         "$sandbox/work/sentinel"
expect_refused "empty path"                  "$sandbox/work" ""                          "$sandbox/work/sentinel"
expect_refused "repository root"             "$sandbox/work" "$repo_root"                "$repo_root/Template.sln"
expect_refused "repository root via .."      "$sandbox/work" "$repo_root/Server/.."      "$repo_root/Template.sln"
expect_refused "ancestor of the repository"  "$sandbox/work" "$(dirname "$repo_root")"   "$repo_root/Template.sln"
expect_refused "source folder in the repo"   "$sandbox/work" "$repo_root/Server"         "$repo_root/Server/Program.cs"
expect_refused "artifacts itself"            "$sandbox/work" "$repo_root/artifacts"      "$repo_root/Template.sln"
expect_refused "home directory"              "$sandbox/work" "$sandbox/home"             "$sandbox/home/sentinel"
expect_refused "home directory via ~ value"  "$sandbox/work" "$sandbox/home/."           "$sandbox/home/sentinel"
expect_refused "ancestor of home"            "$sandbox/work" "$sandbox"                  "$sandbox/home/sentinel"
expect_refused "current directory (.)"       "$sandbox/work" "."                         "$sandbox/work/sentinel"
expect_refused "current directory (abs)"     "$sandbox/work" "$sandbox/work"             "$sandbox/work/sentinel"

mkdir -p "$sandbox/outside/data"; echo keep > "$sandbox/outside/data/important.txt"
expect_refused "non-empty foreign directory" "$sandbox/work" "$sandbox/outside/data"     "$sandbox/outside/data/important.txt"

echo keep > "$sandbox/outside/a-file"
expect_refused "existing file"               "$sandbox/work" "$sandbox/outside/a-file"   "$sandbox/outside/a-file"

ln -s "$repo_root" "$sandbox/outside/link-to-repo"
expect_refused "symbolic link to the repo"   "$sandbox/work" "$sandbox/outside/link-to-repo" "$repo_root/Template.sln"
ln -s "$sandbox/outside/data" "$sandbox/outside/link-to-data"
expect_refused "symbolic link to a folder"   "$sandbox/work" "$sandbox/outside/link-to-data" "$sandbox/outside/data/important.txt"
expect_refused "path below a symbolic link"  "$sandbox/work" "$sandbox/outside/link-to-data/sub" "$sandbox/outside/data/important.txt"

# --- accepted paths -----------------------------------------------------------------
expect_accepted "new directory outside the repo" "$sandbox/work" "$sandbox/outside/publish-1" "$sandbox/outside/publish-1"
echo stale > "$sandbox/outside/publish-1/stale.txt"
expect_accepted "earlier publish output (marker) is replaced" "$sandbox/work" "$sandbox/outside/publish-1" "$sandbox/outside/publish-1"
if [ -e "$sandbox/outside/publish-1/stale.txt" ]; then echo "FAIL stale file survived"; failures=$((failures + 1)); fi
mkdir -p "$sandbox/outside/empty"
expect_accepted "existing empty directory" "$sandbox/work" "$sandbox/outside/empty" "$sandbox/outside/empty"
expect_accepted "relative path" "$sandbox/outside" "relative-out" "$sandbox/outside/relative-out"

# --- vendor trust file (same strict rules as Server.exe at start; refused before anything runs) ----
trust_dir="$sandbox/trust"; mkdir -p "$trust_dir"
node - "$trust_dir" <<'NODE'
const { generateKeyPairSync } = require("node:crypto");
const fs = require("node:fs");
const dir = process.argv[2];
const key = () => generateKeyPairSync("ec", { namedCurve: "prime256v1" }).publicKey
  .export({ type: "spki", format: "der" }).toString("base64");
const valid = { formatVersion: 1, licenseKeys: { "license-1": key() },
  provisioningKeys: { "vendor-1": key() }, revocationKeys: { "revocation-1": key() } };
const write = (name, value) => fs.writeFileSync(`${dir}/${name}.json`,
  typeof value === "string" ? value : JSON.stringify(value));
write("valid", valid);
write("bom", "\uFEFF" + JSON.stringify(valid));
write("format-version", { ...valid, formatVersion: 2 });
write("unknown-property", { ...valid, extra: {} });
write("empty-purpose", { ...valid, revocationKeys: {} });
write("missing-purpose", { formatVersion: 1, licenseKeys: valid.licenseKeys, provisioningKeys: valid.provisioningKeys });
write("bad-id", { ...valid, licenseKeys: { "license 1": key() } });
write("not-a-key", { ...valid, licenseKeys: { "license-1": "bm90LWEta2V5" } });
write("p384", { ...valid, licenseKeys: { "license-1": generateKeyPairSync("ec", { namedCurve: "secp384r1" })
  .publicKey.export({ type: "spki", format: "der" }).toString("base64") } });
write("rsa", { ...valid, licenseKeys: { "license-1": generateKeyPairSync("rsa", { modulusLength: 2048 })
  .publicKey.export({ type: "spki", format: "der" }).toString("base64") } });
write("private", { ...valid, licenseKeys: { "license-1": generateKeyPairSync("ec", { namedCurve: "prime256v1" })
  .privateKey.export({ type: "pkcs8", format: "pem" }) } });
write("duplicate-id", JSON.stringify(valid).replace('"license-1"', `"license-1":"${key()}","license-1"`));
write("not-json", "{ half");
const text = JSON.stringify(valid);
write("escaped-duplicate-id", text.replace('"license-1"', `"license\\u002d1":"${key()}","license-1"`));
write("duplicate-format-version", text.replace('"formatVersion":1', '"formatVersion":1,"formatVersion":1.0'));
write("escaped-duplicate-format-version", text.replace('"formatVersion":1', '"formatVersion":1,"format\\u0056ersion":1'));
write("duplicate-purpose", text.replace('"licenseKeys":', `"licenseKeys":{"x":"${key()}"},"licenseKeys":`));
write("decimal-version", text.replace('"formatVersion":1', '"formatVersion":1.0'));
write("trailing-comma", text.slice(0, -1) + ",}");
write("comment", "/* note */" + text);
const offCurve = Buffer.from(key(), "base64"); offCurve[90] ^= 1;
write("off-curve", { ...valid, licenseKeys: { "license-1": offCurve.toString("base64") } });
NODE

expect_trust_refused() { # expect_trust_refused <name> <file>
  local name="$1" file="$2"
  if run "$sandbox/work" --vendor-trust-file "$file" "$sandbox/outside/trust-out"; then
    echo "FAIL trust $name: accepted"; failures=$((failures + 1)); return
  fi
  if ! grep -q "vendor trust file was refused" "$sandbox/stderr"; then
    echo "FAIL trust $name: no refusal message: $(cat "$sandbox/stderr")"; failures=$((failures + 1)); return
  fi
  if [ -e "$sandbox/outside/trust-out" ]; then
    echo "FAIL trust $name: the output directory was created before the refusal"; failures=$((failures + 1)); return
  fi
  echo "ok   trust $name"; passed=$((passed + 1))
}
for case in format-version unknown-property empty-purpose missing-purpose bad-id not-a-key p384 rsa private duplicate-id not-json \
  escaped-duplicate-id duplicate-format-version escaped-duplicate-format-version duplicate-purpose decimal-version \
  trailing-comma comment off-curve; do
  expect_trust_refused "$case" "$trust_dir/$case.json"
done
if run "$sandbox/work" --vendor-trust-file "$sandbox/trust/absent.json" "$sandbox/outside/trust-out"; then
  echo "FAIL trust absent: accepted"; failures=$((failures + 1))
else
  echo "ok   trust absent"; passed=$((passed + 1))
fi
for case in valid bom; do
  if run "$sandbox/work" --vendor-trust-file "$trust_dir/$case.json" "$sandbox/outside/trust-out-$case"; then
    echo "ok   trust $case accepted"; passed=$((passed + 1))
  else
    echo "FAIL trust $case: refused: $(cat "$sandbox/stderr")"; failures=$((failures + 1))
  fi
done

# Without the option the script looks where .NET puts LocalApplicationData. A broken file there
# must be refused, which proves it was found. On macOS that is Library/Application Support.
mac_dir="$sandbox/home/Library/Application Support/Faranou"
mkdir -p "$mac_dir"
echo 'not json' > "$mac_dir/vendor-trust.json"
if (cd "$sandbox/work" && HOME="$sandbox/home" OSTYPE=darwin23 FARANOU_PUBLISH_PREPARE_ONLY=1 \
     bash "$publish" "$sandbox/outside/mac-out" >"$sandbox/stdout" 2>"$sandbox/stderr"); then
  echo "FAIL macOS discovery: the exported file was not found"; failures=$((failures + 1))
elif grep -q "packaging the vendor public keys" "$sandbox/stdout"; then
  echo "ok   macOS discovery"; passed=$((passed + 1))
else
  echo "FAIL macOS discovery: $(cat "$sandbox/stderr")"; failures=$((failures + 1))
fi
rm -rf -- "$sandbox/home/Library"
if (cd "$sandbox/work" && env -u HOME -u XDG_DATA_HOME -u LOCALAPPDATA FARANOU_PUBLISH_PREPARE_ONLY=1 \
     bash "$publish" "$sandbox/outside/nohome-out" >/dev/null 2>"$sandbox/stderr"); then
  echo "ok   unset HOME"; passed=$((passed + 1))
else
  echo "FAIL unset HOME: $(cat "$sandbox/stderr")"; failures=$((failures + 1))
fi

# The default (artifacts/publish in the repository) must keep working. It is only touched when
# it does not exist yet or was created by a publish, and it is cleaned up again.
default_out="$repo_root/artifacts/publish"
if [ ! -e "$default_out" ] || [ -f "$default_out/.faranou-publish-output" ]; then
  had_default=0; [ -e "$default_out" ] && had_default=1
  if (cd "$sandbox/work" && HOME="$sandbox/home" XDG_DATA_HOME="$sandbox/home/.local/share" LOCALAPPDATA="$sandbox/home/AppData" FARANOU_PUBLISH_PREPARE_ONLY=1 bash "$publish" >/dev/null 2>"$sandbox/stderr") \
     && [ -f "$default_out/.faranou-publish-output" ]; then
    echo "ok   default output (artifacts/publish)"; passed=$((passed + 1))
  else
    echo "FAIL default output: $(cat "$sandbox/stderr")"; failures=$((failures + 1))
  fi
  if [ "$had_default" = 0 ]; then rm -rf -- "$default_out"; rmdir "$repo_root/artifacts" 2>/dev/null || true; fi
else
  echo "skip default output: $default_out exists without a publish marker"
fi

echo "$passed passed, $failures failed"
[ "$failures" -eq 0 ]
