import { normalizeAsciiDigits, toPersianDigits } from '@/lib/persian';

/**
 * Contract amounts are exchanged with the API as exact decimal strings (PR #853, Option C):
 * the server writes `"1250000.00"` and accepts either that string or a legacy JSON number.
 * They never pass through a JS `number`, which would silently lose precision above 2^53.
 */

/** Marker returned by {@link parseAmount} for non-empty input that is not a valid decimal(18,2) amount. */
export const INVALID_AMOUNT = 'invalid' as const;

const PLAIN_DECIMAL = /^\d+(\.\d+)?$/;
const MAX_INTEGER_DIGITS = 16; // decimal(18,2)
const MAX_FRACTION_DIGITS = 2;

/**
 * Accepts Persian/Arabic digits and thousands separators. Returns `null` for empty input,
 * {@link INVALID_AMOUNT} for anything that is not a non-negative decimal with at most two
 * fractional digits that fits decimal(18,2), otherwise the canonical ASCII decimal string.
 * Never rounds or truncates.
 */
export function parseAmount(value: string): string | null | typeof INVALID_AMOUNT {
  const compact = normalizeAsciiDigits(value).replace(/\s/g, '').replace('٫', '.');
  if (!compact) return null;
  const [rawInteger = '', ...rest] = compact.split('.');
  if (rest.length > 1) return INVALID_AMOUNT;
  // Thousands separators are accepted only as proper three-digit groups ("1,250,000"); a lone "1250,50" is
  // ambiguous (decimal comma in some locales), so it is rejected rather than read as 125050.
  if (/[,٬]/.test(rawInteger) && !/^\d{1,3}([,٬]\d{3})+$/.test(rawInteger)) return INVALID_AMOUNT;
  const normalized = [rawInteger.replace(/[,٬]/g, ''), ...rest].join('.');
  if (!PLAIN_DECIMAL.test(normalized)) return INVALID_AMOUNT;
  const [integerPart, fraction = ''] = normalized.split('.');
  if (fraction.length > MAX_FRACTION_DIGITS) return INVALID_AMOUNT;
  const integer = integerPart!.replace(/^0+(?=\d)/, '');
  if (integer.length > MAX_INTEGER_DIGITS) return INVALID_AMOUNT;
  return fraction ? `${integer}.${fraction}` : integer;
}

/** Normalizes a server amount (exact string, or a legacy JSON number) to a decimal string, else `null`. */
export function wireAmountFrom(value: unknown): string | null {
  if (typeof value === 'number') {
    if (!Number.isFinite(value)) return null;
    const text = String(value);
    return PLAIN_DECIMAL.test(text) ? text : null;
  }
  if (typeof value === 'string' && PLAIN_DECIMAL.test(value)) return value;
  return null;
}

/** Display text with Persian digits and grouping, computed on the decimal string (no `Number`). */
export function formatAmount(value: unknown): string | null {
  const text = wireAmountFrom(value);
  if (text === null) return null;
  const [integerPart, fraction = ''] = text.split('.');
  const grouped = integerPart!.replace(/\B(?=(\d{3})+(?!\d))/g, '٬');
  const shownFraction = /^0*$/.test(fraction) ? '' : `٫${fraction}`;
  return toPersianDigits(`${grouped}${shownFraction}`);
}
