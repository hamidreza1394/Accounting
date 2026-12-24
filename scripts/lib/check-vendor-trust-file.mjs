#!/usr/bin/env node
// Strict check of a vendor-trust.json before it is packaged (scripts/publish.sh): the SAME rules Server.exe
// applies at start (Server/Infrastructure/Licensing/VendorTrustFile.Parse), so a file that would stop the
// installed service is refused here, before anything is published.
//   - at most 64 KiB, no "PRIVATE" anywhere (public keys only)
//   - a JSON object with exactly: formatVersion (the number 1), licenseKeys, provisioningKeys, revocationKeys
//   - every purpose a non-empty object; key ids 1–128 characters of [A-Za-z0-9_-], unique per purpose
//     (case-insensitively, as the server's configuration keys are)
//   - every value the base64 SubjectPublicKeyInfo of an ECDSA P-256 public key (uncompressed point)
// Usage: node check-vendor-trust-file.mjs <file>     exit 0 = valid, 1 = refused (reason on stderr)
import { readFileSync } from "node:fs";
import { createPublicKey } from "node:crypto";

const MAXIMUM_LENGTH = 64 * 1024;
const PURPOSES = ["licenseKeys", "provisioningKeys", "revocationKeys"];
// SEQUENCE { SEQUENCE { id-ecPublicKey, prime256v1 }, BIT STRING { 0x04 || X || Y } } = 91 bytes.
const P256_SPKI_PREFIX = Buffer.from("3059301306072a8648ce3d020106082a8648ce3d03010703420004", "hex");
const P256_SPKI_LENGTH = 91;

function refusal(text) {
  if (Buffer.byteLength(text, "utf8") > MAXIMUM_LENGTH) return "it is too large";
  if (/PRIVATE/i.test(text)) return "it must contain public keys only";
  const json = text.replace(/^\uFEFF/, "");
  let trust;
  try {
    trust = JSON.parse(json);
  } catch {
    return "it is not valid JSON";
  }
  if (trust === null || typeof trust !== "object" || Array.isArray(trust)) return "unknown format";
  if (Object.keys(trust).some((name) => name !== "formatVersion" && !PURPOSES.includes(name))) return "unknown format";
  // JSON.parse keeps the last of two equal names and reads 1.0 as 1, the server does neither: the names are
  // compared after decoding (and, like the server's key ids, without case) and the version token must be 1.
  const scan = scanNames(json);
  if (scan.duplicate) return "a name is used twice";
  if (scan.formatVersion !== "1" || typeof trust.formatVersion !== "number") return "unknown format";

  for (const purpose of PURPOSES) {
    const keys = trust[purpose];
    if (keys === null || typeof keys !== "object" || Array.isArray(keys) || Object.keys(keys).length === 0)
      return "a key purpose is missing";
    const seen = new Set();
    for (const [id, value] of Object.entries(keys)) {
      if (!/^[A-Za-z0-9_-]{1,128}$/.test(id) || !isPublicP256(value)) return "a key entry is not an ECDSA P-256 public key";
      if (seen.has(id.toLowerCase())) return "a key entry is not an ECDSA P-256 public key";
      seen.add(id.toLowerCase());
    }
  }

  return null;
}

// Walks text JSON.parse already accepted: per object, the decoded member names; and the raw top-level formatVersion.
function scanNames(json) {
  const stack = [];
  const tokens = json.match(/"(?:\\.|[^"\\])*"|[{}[\]:,]|[^\s{}[\]:,"]+/g) ?? [];
  let formatVersion = null;
  for (let index = 0; index < tokens.length; index += 1) {
    const token = tokens[index];
    if (token === "{") stack.push(new Set());
    else if (token === "[") stack.push(null);
    else if (token === "}" || token === "]") stack.pop();
    else if (token[0] === '"' && tokens[index + 1] === ":") {
      const name = JSON.parse(token);
      const names = stack[stack.length - 1];
      if (names.has(name.toLowerCase())) return { duplicate: true, formatVersion };
      names.add(name.toLowerCase());
      if (stack.length === 1 && name === "formatVersion") formatVersion = tokens[index + 2];
    }
  }
  return { duplicate: false, formatVersion };
}

function isPublicP256(value) {
  if (typeof value !== "string") return false;
  // Convert.FromBase64String ignores these white-space characters and requires correct padding.
  const base64 = value.replace(/[ \t\r\n]/g, "");
  if (!/^[A-Za-z0-9+/]+={0,2}$/.test(base64) || base64.length % 4 !== 0) return false;
  const bytes = Buffer.from(base64, "base64");
  if (bytes.length !== P256_SPKI_LENGTH || !bytes.subarray(0, P256_SPKI_PREFIX.length).equals(P256_SPKI_PREFIX)) return false;
  try {
    // The point must be on the curve, exactly as the server's import requires.
    const key = createPublicKey({ key: bytes, format: "der", type: "spki" });
    return key.asymmetricKeyType === "ec" && (key.asymmetricKeyDetails?.namedCurve ?? "prime256v1") === "prime256v1";
  } catch {
    return false;
  }
}

const file = process.argv[2];
if (!file) {
  console.error("usage: check-vendor-trust-file.mjs <vendor-trust.json>");
  process.exit(2);
}
const reason = refusal(readFileSync(file, "utf8"));
if (reason !== null) {
  console.error(`publish: the vendor trust file was refused: ${reason}.`);
  process.exit(1);
}
