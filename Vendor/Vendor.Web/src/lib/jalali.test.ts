import {
  addDaysIso,
  daysBetweenIso,
  formatDateOnly,
  formatJalaliLong,
  formatJalaliNumeric,
  isJalaliLeapYear,
  isoDateToUtcInstant,
  isValidJalaliDate,
  isoToJalali,
  jalaliMonthLength,
  jalaliToIso,
  localDateToIso,
  parseIsoDate,
  parseJalaliInput,
  todayIso,
  utcInstantToIsoDate,
} from '@/lib/jalali';

/** Independent oracle: ICU's own Persian calendar. */
const icu = new Intl.DateTimeFormat('en-US-u-ca-persian-nu-latn', {
  timeZone: 'UTC', year: 'numeric', month: 'numeric', day: 'numeric',
});
function icuJalali(iso: string) {
  const parts = icu.formatToParts(new Date(`${iso}T00:00:00Z`));
  const get = (type: string) => Number(parts.find(part => part.type === type)?.value);
  return { year: get('year'), month: get('month'), day: get('day') };
}

describe('jalali calendar arithmetic', () => {
  it.each([
    ['2026-03-21', { year: 1405, month: 1, day: 1 }],
    ['2027-03-20', { year: 1405, month: 12, day: 29 }],
    ['2025-03-20', { year: 1403, month: 12, day: 30 }],
    ['2025-03-21', { year: 1404, month: 1, day: 1 }],
    ['2026-12-01', { year: 1405, month: 9, day: 10 }],
    ['2026-09-22', { year: 1405, month: 6, day: 31 }],
    ['2026-09-23', { year: 1405, month: 7, day: 1 }],
  ])('converts %s ⇄ Jalali', (iso, jalali) => {
    expect(isoToJalali(iso)).toEqual(jalali);
    expect(jalaliToIso(jalali)).toBe(iso);
  });

  it('matches the ICU Persian calendar for every day of 1390–1420 and round-trips', () => {
    let iso = '2011-03-21'; // 1390/01/01
    const end = '2042-03-20';
    let checked = 0;
    while (iso <= end) {
      const ours = isoToJalali(iso)!;
      expect(ours).toEqual(icuJalali(iso));
      expect(jalaliToIso(ours)).toBe(iso);
      iso = addDaysIso(iso, 1)!;
      checked += 1;
    }
    expect(checked).toBeGreaterThan(11_000);
  });

  it('knows the leap years and Esfand lengths', () => {
    for (const year of [1399, 1403, 1408, 1412]) {
      expect(isJalaliLeapYear(year)).toBe(true);
      expect(jalaliMonthLength(year, 12)).toBe(30);
    }
    for (const year of [1400, 1401, 1402, 1404, 1405, 1406, 1407]) {
      expect(isJalaliLeapYear(year)).toBe(false);
      expect(jalaliMonthLength(year, 12)).toBe(29);
    }
    expect(jalaliMonthLength(1405, 6)).toBe(31);
    expect(jalaliMonthLength(1405, 7)).toBe(30);
  });

  it('rejects impossible dates instead of rolling them over', () => {
    expect(isValidJalaliDate({ year: 1405, month: 12, day: 30 })).toBe(false);
    expect(isValidJalaliDate({ year: 1408, month: 12, day: 30 })).toBe(true);
    expect(isValidJalaliDate({ year: 1405, month: 13, day: 1 })).toBe(false);
    expect(jalaliToIso({ year: 1405, month: 7, day: 31 })).toBeUndefined();
    expect(parseIsoDate('2026-02-30')).toBeUndefined();
    expect(parseIsoDate('2026-2-3')).toBeUndefined();
    expect(isoToJalali('not-a-date')).toBeUndefined();
  });

  it('adds and counts days across month and year boundaries', () => {
    expect(addDaysIso('2026-03-21', -1)).toBe('2026-03-20');
    expect(addDaysIso('2024-02-28', 1)).toBe('2024-02-29');
    expect(daysBetweenIso('2026-03-21', '2027-03-20')).toBe(364);
    expect(daysBetweenIso('2027-03-20', '2026-03-21')).toBe(-364);
  });

  it('uses the local calendar day, not the UTC day', () => {
    expect(localDateToIso(new Date(2026, 2, 21, 0, 30))).toBe('2026-03-21');
    expect(localDateToIso(new Date(2026, 2, 20, 23, 59))).toBe('2026-03-20');
  });

  it('formats with Persian digits and month names', () => {
    expect(formatJalaliNumeric('2026-03-21')).toBe('۱۴۰۵/۰۱/۰۱');
    expect(formatJalaliLong('2027-03-20')).toBe('۲۹ اسفند ۱۴۰۵');
    expect(formatJalaliLong('')).toBe('—');
  });
});

describe('typed Jalali input and API date-only conversion', () => {
  it('accepts Persian, Arabic and Latin digits with common separators', () => {
    expect(parseJalaliInput('۱۴۰۵/۰۹/۱۰')).toEqual({ ok: true, iso: '2026-12-01' });
    expect(parseJalaliInput('1405-9-10')).toEqual({ ok: true, iso: '2026-12-01' });
    expect(parseJalaliInput('١٤٠٥.٠٩.١٠')).toEqual({ ok: true, iso: '2026-12-01' });
    expect(parseJalaliInput(' 14050910 ')).toEqual({ ok: true, iso: '2026-12-01' });
    expect(parseJalaliInput('1405 / 1 / 1')).toEqual({ ok: true, iso: '2026-03-21' });
  });

  it('rejects incomplete or malformed text as a format error', () => {
    expect(parseJalaliInput('1405/09')).toEqual({ ok: false, reason: 'format' });
    expect(parseJalaliInput('05/09/10')).toEqual({ ok: false, reason: 'format' });
    expect(parseJalaliInput('abc')).toEqual({ ok: false, reason: 'format' });
    expect(parseJalaliInput('')).toEqual({ ok: false, reason: 'format' });
  });

  it('knows leap Esfand: 1403/12/30 exists, 1404/12/30 does not', () => {
    expect(parseJalaliInput('1403/12/30')).toEqual({ ok: true, iso: '2025-03-20' });
    expect(parseJalaliInput('1404/12/30')).toEqual({ ok: false, reason: 'invalid' });
    expect(parseJalaliInput('1404/12/29')).toEqual({ ok: true, iso: '2026-03-20' });
  });

  it('validates month ends: 31 days in the first half, 30 in Mehr..Bahman', () => {
    expect(parseJalaliInput('1405/06/31')).toEqual({ ok: true, iso: '2026-09-22' });
    expect(parseJalaliInput('1405/07/31')).toEqual({ ok: false, reason: 'invalid' });
    expect(parseJalaliInput('1405/07/30')).toEqual({ ok: true, iso: '2026-10-22' });
    expect(parseJalaliInput('1405/13/01')).toEqual({ ok: false, reason: 'invalid' });
    expect(parseJalaliInput('1405/00/10')).toEqual({ ok: false, reason: 'invalid' });
    expect(parseJalaliInput('1299/01/01')).toEqual({ ok: false, reason: 'invalid' });
  });

  it('round-trips a calendar day through the API without shifting it', () => {
    for (const iso of ['2026-03-21', '2026-03-20', '2025-03-20', '2026-12-31', '2027-01-01']) {
      const sent = isoDateToUtcInstant(iso);
      expect(sent).toBe(`${iso}T00:00:00.000Z`);
      expect(utcInstantToIsoDate(sent)).toBe(iso);
      expect(utcInstantToIsoDate(`${iso}T00:00:00+00:00`)).toBe(iso);
    }
    expect(utcInstantToIsoDate('')).toBe('');
    expect(utcInstantToIsoDate('not-a-date')).toBe('');
    expect(formatDateOnly('2026-03-21T00:00:00+00:00')).toBe('۱ فروردین ۱۴۰۵');
    expect(formatDateOnly(null)).toBe('—');
  });

  it('uses the local day for today (Tehran 01:00 is still the new day)', () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    try {
      vi.setSystemTime(new Date(2026, 11, 1, 1, 0));
      expect(todayIso()).toBe('2026-12-01');
    } finally {
      vi.useRealTimers();
    }
  });
});
