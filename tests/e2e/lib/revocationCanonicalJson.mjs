// Byte-exact mirror of Licensing.Contracts' OfflineRevocationListValidator.Serialize, so the E2E
// seed signs exactly the payload bytes the .NET validator canonicalizes against. The .NET writer
// (Utf8JsonWriter with the default JavaScriptEncoder) escapes the HTML-sensitive characters
// <, >, &, ' and + as \uXXXX (uppercase hex). Node's JSON.stringify keeps them literal, so a
// JSON.stringify payload with a literal "+00:00" instant is NOT canonical: the validator's
// round-trip check fails and the snapshot is rejected with offline_revocation_payload_invalid
// (the E2E regression this module prevents). Field order, camelCase names, 7-fraction-digit
// ".NET O" instants and the strictly ascending, duplicate-free RevokedLicenseIds order all
// mirror the contract exactly; nothing here relaxes or bypasses validation.
export function dotNetRoundTripUtc(date) {
  const iso = date.toISOString(); // 2026-01-01T00:00:00.000Z
  const [main, millis] = iso.slice(0, -1).split('.');
  return `${main}.${(millis + '0000000').slice(0, 7)}+00:00`;
}

/**
 * Mirrors System.Text.Json's JavaScriptEncoder.Default, the encoder Utf8JsonWriter uses when no
 * encoder is configured (what OfflineRevocationListValidator.Serialize relies on).
 */
export function jsonEscapeDotNetDefault(value) {
  let escaped = '';
  for (const char of value) {
    const code = char.codePointAt(0);
    if (char === '"') escaped += '\\"';
    else if (char === '\\') escaped += '\\\\';
    else if (char === '<') escaped += '\\u003C';
    else if (char === '>') escaped += '\\u003E';
    else if (char === '&') escaped += '\\u0026';
    else if (char === "'") escaped += '\\u0027';
    else if (char === '+') escaped += '\\u002B';
    else if (code === 0x08) escaped += '\\b';
    else if (code === 0x09) escaped += '\\t';
    else if (code === 0x0A) escaped += '\\n';
    else if (code === 0x0C) escaped += '\\f';
    else if (code === 0x0D) escaped += '\\r';
    else if (code < 0x20 || code === 0x85 || code === 0x2028 || code === 0x2029) {
      escaped += `\\u${code.toString(16).toUpperCase().padStart(4, '0')}`;
    } else {
      escaped += char;
    }
  }
  return escaped;
}

/**
 * Canonical OfflineRevocationList payload bytes: schemaVersion, listId, sequence, issuedAtUtc,
 * expiresAtUtc, revokedLicenseIds — the exact record order Serialize() writes. License IDs are
 * sorted Ordinal-unique (StringComparer.Ordinal == UTF-16 code-unit order), matching the Vendor
 * snapshot factory's SortedSet.
 */
export function serializeRevocationPayload({
  listId,
  sequence,
  issuedAtUtc,
  expiresAtUtc,
  revokedLicenseIds,
}) {
  const canonicalIds = [...new Set(revokedLicenseIds ?? [])]
    .sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
  return '{"schemaVersion":1'
    + `,"listId":"${jsonEscapeDotNetDefault(listId)}"`
    + `,"sequence":${sequence}`
    + `,"issuedAtUtc":"${jsonEscapeDotNetDefault(dotNetRoundTripUtc(issuedAtUtc))}"`
    + `,"expiresAtUtc":"${jsonEscapeDotNetDefault(dotNetRoundTripUtc(expiresAtUtc))}"`
    + `,"revokedLicenseIds":[${canonicalIds.map((id) => `"${jsonEscapeDotNetDefault(id)}"`).join(',')}]}`
    ;
}
