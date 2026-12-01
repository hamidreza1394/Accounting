import { toPersianDigits } from '@/lib/persian';
import {
  addDaysIso,
  daysBetweenIso,
  isValidJalaliDate,
  isoToJalali,
  jalaliToIso,
  localDateToIso,
  parseIsoDate,
} from '@/lib/jalali';

/**
 * Fiscal-period rules of the provisioning form. Values are Gregorian ISO dates, matching the
 * `fiscalPeriodStartDate`/`fiscalPeriodEndDate` (`DateOnly`) contract; nothing here is hardcoded to a year.
 * The server stays authoritative: it rejects a period whose end is not after its start.
 */

export const FISCAL_TITLE_MAX_LENGTH = 100;

/** First day (1 Farvardin) of the Jalali year that contains `today`, as ISO. */
export function defaultFiscalPeriodStart(today: Date = new Date()): string {
  const current = isoToJalali(localDateToIso(today));
  if (!current) throw new RangeError('Today is outside the supported Jalali range.');
  return jalaliToIso({ year: current.year, month: 1, day: 1 })!;
}

/**
 * Last day of a one-year period starting on `startIso`: the day before the same Jalali date of the
 * next year. When that date does not exist (Esfand 30 of a leap year), the next period starts on the
 * first day of the following month, so the period ends on the last day of Esfand.
 *   1405/01/01 → 1405/12/29 · 1408/01/01 → 1408/12/30 (leap) · 1405/07/15 → 1406/07/14
 */
export function computeFiscalPeriodEnd(startIso: string): string | undefined {
  const start = isoToJalali(startIso);
  if (!start) return undefined;
  const sameDayNextYear = { year: start.year + 1, month: start.month, day: start.day };
  const nextStart = isValidJalaliDate(sameDayNextYear)
    ? jalaliToIso(sameDayNextYear)
    : jalaliToIso(start.month === 12
      ? { year: start.year + 2, month: 1, day: 1 }
      : { year: start.year + 1, month: start.month + 1, day: 1 });
  return nextStart ? addDaysIso(nextStart, -1) : undefined;
}

/** «سال مالی ۱۴۰۵», or «سال مالی ۱۴۰۵–۱۴۰۶» when the period crosses a Jalali year. */
export function suggestFiscalPeriodTitle(startIso: string, endIso: string): string {
  const start = isoToJalali(startIso);
  const end = isoToJalali(endIso);
  if (!start) return '';
  if (!end || end.year === start.year) return `سال مالی ${toPersianDigits(start.year)}`;
  return `سال مالی ${toPersianDigits(start.year)}–${toPersianDigits(end.year)}`;
}

export type FiscalPeriodErrors = { title?: string; start?: string; end?: string };

export function validateFiscalPeriod(title: string, startIso: string, endIso: string): FiscalPeriodErrors {
  const errors: FiscalPeriodErrors = {};
  const trimmed = title.trim();
  if (!trimmed) errors.title = 'عنوان دوره مالی را وارد کنید.';
  else if (trimmed.length > FISCAL_TITLE_MAX_LENGTH) errors.title = `عنوان دوره مالی حداکثر ${toPersianDigits(FISCAL_TITLE_MAX_LENGTH)} نویسه است.`;
  // eslint-disable-next-line no-control-regex
  else if (/[\u0000-\u001f\u007f-\u009f]/.test(trimmed)) errors.title = 'عنوان دوره مالی نویسهٔ نامعتبر دارد.';

  const startValid = Boolean(startIso) && Boolean(parseIsoDate(startIso)) && Boolean(isoToJalali(startIso));
  const endValid = Boolean(endIso) && Boolean(parseIsoDate(endIso)) && Boolean(isoToJalali(endIso));
  if (!startIso) errors.start = 'تاریخ شروع دوره مالی را انتخاب کنید.';
  else if (!startValid) errors.start = 'تاریخ شروع معتبر نیست.';
  if (!endIso) errors.end = 'تاریخ پایان دوره مالی را انتخاب کنید.';
  else if (!endValid) errors.end = 'تاریخ پایان معتبر نیست.';
  else if (startValid && (daysBetweenIso(startIso, endIso) ?? 0) <= 0) errors.end = 'تاریخ پایان باید بعد از تاریخ شروع باشد.';
  return errors;
}

/** Length of the period in days, inclusive of both ends; undefined for an invalid period. */
export function fiscalPeriodLengthDays(startIso: string, endIso: string): number | undefined {
  const days = daysBetweenIso(startIso, endIso);
  return days === undefined || days < 0 ? undefined : days + 1;
}
