import {
  computeFiscalPeriodEnd,
  defaultFiscalPeriodStart,
  fiscalPeriodLengthDays,
  suggestFiscalPeriodTitle,
  validateFiscalPeriod,
} from '@/lib/fiscalPeriod';
import { jalaliToIso } from '@/lib/jalali';

const j = (year: number, month: number, day: number) => jalaliToIso({ year, month, day })!;

describe('fiscal period', () => {
  it('defaults to 1 Farvardin of the current Jalali year, whatever the year is', () => {
    expect(defaultFiscalPeriodStart(new Date(2026, 11, 1, 10))).toBe(j(1405, 1, 1));
    expect(defaultFiscalPeriodStart(new Date(2026, 2, 20, 10))).toBe(j(1404, 1, 1));
    expect(defaultFiscalPeriodStart(new Date(2026, 2, 21, 0, 1))).toBe(j(1405, 1, 1));
    expect(defaultFiscalPeriodStart(new Date(2031, 5, 1))).toBe(j(1410, 1, 1));
  });

  it.each([
    ['common year', j(1405, 1, 1), j(1405, 12, 29)],
    ['leap year', j(1408, 1, 1), j(1408, 12, 30)],
    ['year before a leap year', j(1402, 1, 1), j(1402, 12, 29)],
    ['mid-year start', j(1405, 7, 15), j(1406, 7, 14)],
    ['start on day 31', j(1405, 6, 31), j(1406, 6, 30)],
    ['start on Esfand 30 of a leap year', j(1403, 12, 30), j(1404, 12, 29)],
    ['start on Esfand 29 before a leap Esfand', j(1407, 12, 29), j(1408, 12, 28)],
  ])('computes the end for a %s', (_name, start, end) => {
    expect(computeFiscalPeriodEnd(start)).toBe(end);
  });

  it('matches the owner example 1405/01/01 → 1405/12/29 in ISO', () => {
    expect(computeFiscalPeriodEnd('2026-03-21')).toBe('2027-03-20');
    expect(fiscalPeriodLengthDays('2026-03-21', '2027-03-20')).toBe(365);
    expect(fiscalPeriodLengthDays(j(1408, 1, 1), j(1408, 12, 30))).toBe(366);
  });

  it('returns undefined for an invalid start', () => {
    expect(computeFiscalPeriodEnd('')).toBeUndefined();
    expect(computeFiscalPeriodEnd('2026-13-01')).toBeUndefined();
  });

  it('suggests a title from the Jalali year', () => {
    expect(suggestFiscalPeriodTitle(j(1405, 1, 1), j(1405, 12, 29))).toBe('سال مالی ۱۴۰۵');
    expect(suggestFiscalPeriodTitle(j(1405, 7, 1), j(1406, 6, 31))).toBe('سال مالی ۱۴۰۵–۱۴۰۶');
    expect(suggestFiscalPeriodTitle('', '')).toBe('');
  });

  it('validates title and range like the server', () => {
    expect(validateFiscalPeriod('سال مالی ۱۴۰۵', j(1405, 1, 1), j(1405, 12, 29))).toEqual({});
    expect(validateFiscalPeriod('  ', '', '')).toEqual({
      title: 'عنوان دوره مالی را وارد کنید.',
      start: 'تاریخ شروع دوره مالی را انتخاب کنید.',
      end: 'تاریخ پایان دوره مالی را انتخاب کنید.',
    });
    expect(validateFiscalPeriod('x'.repeat(101), j(1405, 1, 1), j(1405, 12, 29)).title).toMatch('حداکثر');
    expect(validateFiscalPeriod('سال\u0085مالی', j(1405, 1, 1), j(1405, 12, 29)).title)
      .toBe('عنوان دوره مالی نویسهٔ نامعتبر دارد.');
    expect(validateFiscalPeriod('a', j(1405, 1, 1), j(1405, 1, 1)).end).toBe('تاریخ پایان باید بعد از تاریخ شروع باشد.');
    expect(validateFiscalPeriod('a', j(1405, 2, 1), j(1405, 1, 1)).end).toBe('تاریخ پایان باید بعد از تاریخ شروع باشد.');
    expect(validateFiscalPeriod('a', '2026-02-30', j(1405, 1, 1)).start).toBe('تاریخ شروع معتبر نیست.');
  });
});
