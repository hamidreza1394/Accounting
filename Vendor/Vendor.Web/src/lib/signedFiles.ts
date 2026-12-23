/**
 * Shape check of the signed files the Vendor server hands out, so a truncated or unreadable answer is
 * never offered as a finished file. The signature itself is verified by the customer software.
 */
function hasSignedFields(value: unknown, keyIdName: string): boolean {
  if (typeof value !== 'object' || value === null) return false;
  // Stored license envelopes exist in both PascalCase and camelCase; the server reads either.
  const fields = new Map(Object.entries(value).map(([key, field]) => [key.toLowerCase(), field]));
  return typeof fields.get('formatversion') === 'number'
    && [keyIdName, 'algorithm', 'payloadjson', 'signaturebase64'].every(key => {
      const field = fields.get(key);
      return typeof field === 'string' && field.length > 0;
    });
}

/** `LicenseEnvelope` of the lock file, checked on the exact text that will be downloaded. */
export function isLicenseEnvelopeText(text: string): boolean {
  try {
    return hasSignedFields(JSON.parse(text), 'kid');
  } catch {
    return false;
  }
}

/** `CustomerProvisioningPackage` of the company setup file. */
export const isProvisioningPackage = (value: unknown) => hasSignedFields(value, 'keyid');
