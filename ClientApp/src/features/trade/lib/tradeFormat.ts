import { asUtcInstant } from '@/lib/time';
import { formatDate, formatDateTime, notRecorded } from '@/lib/format';

/**
 * Formats one `*Utc` instant for display (Jalali date and time). The backend can send instants without the `Z`
 * (docs/TIME_CONTRACT.md); they are UTC by contract, so `asUtcInstant` marks them before the formatting.
 */
export function formatTradeInstant(value: string | null | undefined, fallback: string = notRecorded): string {
  if (value === null || value === undefined || value === '') return fallback;
  return formatDateTime(asUtcInstant(value), fallback);
}

/**
 * Formats one calendar date of the Trade API (`DateOnly` travels as `yyyy-MM-dd`) as a Jalali date.
 * No time zone is involved: the value is a calendar date by contract (A-1).
 */
export function formatTradeDate(value: string | null | undefined, fallback: string = notRecorded): string {
  if (value === null || value === undefined || value === '') return fallback;
  return formatDate(value, fallback);
}

/** Persian digits of a server decimal, character by character: no Number conversion, so nothing is rounded. */
export function formatTradeDecimal(value: string): string {
  return value.replace(/\d/g, (digit) => String.fromCharCode(0x06f0 + Number(digit))).replace('.', '٫').replace('-', '−');
}
