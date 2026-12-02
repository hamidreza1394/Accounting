import { normalizeAsciiDigits, toPersianDigits } from '@/lib/persian';

/**
 * Pure Jalali (Solar Hijri) calendar arithmetic for Vendor forms.
 *
 * The API contract stores calendar dates as Gregorian ISO `yyyy-MM-dd` (C# `DateOnly`); the Jalali
 * calendar is only how a date is shown and chosen. These helpers never touch time zones: an ISO date
 * is a calendar day, not an instant. The conversion is the arithmetic (33-year break table)
 * algorithm used by jalaali-js (MIT), re-implemented here so the form logic stays dependency-free and
 * unit-testable. Valid range: Jalali years -61..3177.
 */

export type JalaliDate = { year: number; month: number; day: number };

const BREAKS = [
  -61, 9, 38, 199, 426, 686, 756, 818, 1111, 1181, 1210, 1635, 2060, 2097, 2192, 2262, 2324, 2394, 2456, 3178,
] as const;

export const JALALI_MONTH_NAMES = [
  'فروردین', 'اردیبهشت', 'خرداد', 'تیر', 'مرداد', 'شهریور',
  'مهر', 'آبان', 'آذر', 'دی', 'بهمن', 'اسفند',
] as const;

const div = (a: number, b: number) => Math.trunc(a / b);
const mod = (a: number, b: number) => a - Math.trunc(a / b) * b;

function jalCal(jy: number): { leap: number; gy: number; march: number } {
  const first = BREAKS[0];
  const last = BREAKS[BREAKS.length - 1]!;
  if (!Number.isInteger(jy) || jy < first || jy >= last) throw new RangeError(`Jalali year out of range: ${jy}`);
  const gy = jy + 621;
  let leapJ = -14;
  let jp: number = first;
  let jump = 0;
  for (let i = 1; i < BREAKS.length; i += 1) {
    const jm = BREAKS[i]!;
    jump = jm - jp;
    if (jy < jm) break;
    leapJ = leapJ + div(jump, 33) * 8 + div(mod(jump, 33), 4);
    jp = jm;
  }
  let n = jy - jp;
  leapJ = leapJ + div(n, 33) * 8 + div(mod(n, 33) + 3, 4);
  if (mod(jump, 33) === 4 && jump - n === 4) leapJ += 1;
  const leapG = div(gy, 4) - div((div(gy, 100) + 1) * 3, 4) - 150;
  const march = 20 + leapJ - leapG;
  if (jump - n < 6) n = n - jump + div(jump + 4, 33) * 33;
  let leap = mod(mod(n + 1, 33) - 1, 4);
  if (leap === -1) leap = 4;
  return { leap, gy, march };
}

function g2d(gy: number, gm: number, gd: number): number {
  let d = div((gy + div(gm - 8, 6) + 100100) * 1461, 4) + div(153 * mod(gm + 9, 12) + 2, 5) + gd - 34840408;
  d = d - div(div(gy + 100100 + div(gm - 8, 6), 100) * 3, 4) + 752;
  return d;
}

function d2g(jdn: number): { year: number; month: number; day: number } {
  let j = 4 * jdn + 139361631;
  j = j + div(div(4 * jdn + 183187720, 146097) * 3, 4) * 4 - 3908;
  const i = div(mod(j, 1461), 4) * 5 + 308;
  const day = div(mod(i, 153), 5) + 1;
  const month = mod(div(i, 153), 12) + 1;
  const year = div(j, 1461) - 100100 + div(8 - month, 6);
  return { year, month, day };
}

function j2d(jy: number, jm: number, jd: number): number {
  const r = jalCal(jy);
  return g2d(r.gy, 3, r.march) + (jm - 1) * 31 - div(jm, 7) * (jm - 7) + jd - 1;
}

function d2j(jdn: number): JalaliDate {
  const gy = d2g(jdn).year;
  let jy = gy - 621;
  const r = jalCal(jy);
  const start = g2d(gy, 3, r.march);
  let k = jdn - start;
  if (k >= 0) {
    if (k <= 185) return { year: jy, month: 1 + div(k, 31), day: mod(k, 31) + 1 };
    k -= 186;
  } else {
    jy -= 1;
    k += 179;
    if (r.leap === 1) k += 1;
  }
  return { year: jy, month: 7 + div(k, 30), day: mod(k, 30) + 1 };
}

/** True when the Jalali year has 366 days (Esfand has 30 days). */
export function isJalaliLeapYear(year: number): boolean {
  return jalCal(year).leap === 0;
}

export function jalaliMonthLength(year: number, month: number): number {
  if (month <= 6) return 31;
  if (month <= 11) return 30;
  return isJalaliLeapYear(year) ? 30 : 29;
}

export function isValidJalaliDate(date: JalaliDate): boolean {
  const { year, month, day } = date;
  if (![year, month, day].every(Number.isInteger) || month < 1 || month > 12 || day < 1) return false;
  try {
    return day <= jalaliMonthLength(year, month);
  } catch {
    return false;
  }
}

const ISO_PATTERN = /^(\d{4})-(\d{2})-(\d{2})$/;

/** Parses a strict, real Gregorian ISO calendar date; returns undefined for anything else. */
export function parseIsoDate(iso: string): { year: number; month: number; day: number } | undefined {
  const match = ISO_PATTERN.exec(iso);
  if (!match) return undefined;
  const year = Number(match[1]);
  const month = Number(match[2]);
  const day = Number(match[3]);
  const probe = new Date(Date.UTC(year, month - 1, day));
  if (probe.getUTCFullYear() !== year || probe.getUTCMonth() !== month - 1 || probe.getUTCDate() !== day) return undefined;
  return { year, month, day };
}

function pad(value: number, width = 2): string {
  return String(value).padStart(width, '0');
}

function isoFromParts(year: number, month: number, day: number): string {
  return `${pad(year, 4)}-${pad(month)}-${pad(day)}`;
}

export function isoToJalali(iso: string): JalaliDate | undefined {
  const parts = parseIsoDate(iso);
  if (!parts) return undefined;
  try {
    return d2j(g2d(parts.year, parts.month, parts.day));
  } catch {
    return undefined;
  }
}

export function jalaliToIso(date: JalaliDate): string | undefined {
  if (!isValidJalaliDate(date)) return undefined;
  const g = d2g(j2d(date.year, date.month, date.day));
  return isoFromParts(g.year, g.month, g.day);
}

/** Adds whole days to an ISO calendar date (negative values go back). */
export function addDaysIso(iso: string, days: number): string | undefined {
  const parts = parseIsoDate(iso);
  if (!parts || !Number.isInteger(days)) return undefined;
  const g = d2g(g2d(parts.year, parts.month, parts.day) + days);
  return isoFromParts(g.year, g.month, g.day);
}

/** Whole days from `fromIso` to `toIso` (positive when `toIso` is later). */
export function daysBetweenIso(fromIso: string, toIso: string): number | undefined {
  const from = parseIsoDate(fromIso);
  const to = parseIsoDate(toIso);
  if (!from || !to) return undefined;
  return g2d(to.year, to.month, to.day) - g2d(from.year, from.month, from.day);
}

/** The local calendar day of a `Date` (not its UTC day) as ISO. */
export function localDateToIso(date: Date): string {
  return isoFromParts(date.getFullYear(), date.getMonth() + 1, date.getDate());
}

/** Local noon of an ISO date, so DST changes cannot move it to another day. */
export function isoToLocalDate(iso: string): Date | undefined {
  const parts = parseIsoDate(iso);
  if (!parts) return undefined;
  return new Date(parts.year, parts.month - 1, parts.day, 12);
}

/** `۱۴۰۵/۰۱/۰۱` */
export function formatJalaliNumeric(iso: string): string {
  const j = isoToJalali(iso);
  if (!j) return '—';
  return toPersianDigits(`${pad(j.year, 4)}/${pad(j.month)}/${pad(j.day)}`);
}

/** `۱ فروردین ۱۴۰۵` */
export function formatJalaliLong(iso: string): string {
  const j = isoToJalali(iso);
  if (!j) return '—';
  return `${toPersianDigits(j.day)} ${JALALI_MONTH_NAMES[j.month - 1]} ${toPersianDigits(j.year)}`;
}

/** Today's local calendar day as ISO (not the UTC day, which is a day behind in Iran before 03:30). */
export function todayIso(): string {
  return localDateToIso(new Date());
}

/**
 * Today's UTC calendar day as ISO. Use it for defaults the server compares with "now" in UTC: e.g. a
 * license `ValidFromUtc` is rejected by provisioning while it is in the future, so a local-day default
 * (`todayIso()`) would block provisioning in Iran between 00:00 and 03:30 local time.
 */
export function todayUtcIso(): string {
  return new Date().toISOString().slice(0, 10);
}

/**
 * Vendor API date-only convention: a calendar day travels as UTC midnight of that day
 * (`yyyy-MM-ddT00:00:00.000Z`) and is read back by its UTC calendar day, so no time zone can shift it.
 */
export function isoDateToUtcInstant(iso: string): string {
  return `${iso}T00:00:00.000Z`;
}

/** The UTC calendar day of an API instant (`2026-12-01T00:00:00+00:00` → `2026-12-01`), or `''`. */
export function utcInstantToIsoDate(value: string | null | undefined): string {
  if (!value) return '';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '';
  return date.toISOString().slice(0, 10);
}

/** A date-only API value shown as a Jalali day (`۱ فروردین ۱۴۰۵`); `—` when empty or invalid. */
export function formatDateOnly(value: string | null | undefined): string {
  const iso = utcInstantToIsoDate(value);
  return iso ? formatJalaliLong(iso) : '—';
}

/** A point in time (created/updated/seen) shown in the user's local time with the Persian calendar. */
export function formatDateTime(value: string | null | undefined): string {
  if (!value) return '—';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '—';
  return new Intl.DateTimeFormat('fa-IR-u-ca-persian', { dateStyle: 'medium', timeStyle: 'short' }).format(date);
}

export type JalaliInputResult =
  | { ok: true; iso: string }
  | { ok: false; reason: 'format' | 'invalid' };

const JALALI_INPUT_PATTERN = /^(\d{4})[/\-.\s](\d{1,2})[/\-.\s](\d{1,2})$/;
const JALALI_COMPACT_PATTERN = /^(\d{4})(\d{2})(\d{2})$/;

/**
 * Parses a typed Jalali date: `۱۴۰۵/۰۹/۱۰`, `1405-9-10`, `١٤٠٥.٠٩.١٠` or `14050910`.
 * Persian/Arabic digits are accepted; the year must have four digits (1300–1499).
 */
export function parseJalaliInput(text: string): JalaliInputResult {
  const normalized = normalizeAsciiDigits(text).trim().replace(/\s*([/\-.])\s*/g, '$1');
  const match = JALALI_INPUT_PATTERN.exec(normalized) ?? JALALI_COMPACT_PATTERN.exec(normalized);
  if (!match) return { ok: false, reason: 'format' };
  const date = { year: Number(match[1]), month: Number(match[2]), day: Number(match[3]) };
  if (date.year < 1300 || date.year > 1499) return { ok: false, reason: 'invalid' };
  const iso = jalaliToIso(date);
  return iso ? { ok: true, iso } : { ok: false, reason: 'invalid' };
}
