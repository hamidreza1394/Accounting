import { describe, expect, it } from 'vitest';
import { formatAmount, parseAmount, wireAmountFrom } from './amount';

describe('parseAmount (exact decimal string, never a JS number)', () => {
  it('returns null for empty input', () => {
    expect(parseAmount('')).toBeNull();
    expect(parseAmount('   ')).toBeNull();
  });

  it('normalizes Persian/Arabic digits and separators to a plain ASCII decimal string', () => {
    expect(parseAmount('۱٬۲۵۰٬۰۰۰')).toBe('1250000');
    expect(parseAmount('1,250,000.5')).toBe('1250000.5');
    expect(parseAmount('۱۲۵۰٫۷۵')).toBe('1250.75');
  });

  it('keeps digits beyond double precision exactly', () => {
    expect(parseAmount('9007199254740993.01')).toBe('9007199254740993.01');
    expect(parseAmount('9999999999999999.99')).toBe('9999999999999999.99');
  });

  it('rejects more than two fractional digits instead of rounding', () => {
    expect(parseAmount('1.234')).toBe('invalid');
    expect(parseAmount('0.001')).toBe('invalid');
  });

  it('rejects values above decimal(18,2), negatives, exponents and junk', () => {
    expect(parseAmount('10000000000000000')).toBe('invalid');
    expect(parseAmount('-5')).toBe('invalid');
    expect(parseAmount('1e5')).toBe('invalid');
    expect(parseAmount('abc')).toBe('invalid');
    expect(parseAmount('1.')).toBe('invalid');
    expect(parseAmount('.5')).toBe('invalid');
  });

  it('accepts separators only as valid three-digit groups, never guessing a decimal comma', () => {
    expect(parseAmount('1,250,000')).toBe('1250000');
    expect(parseAmount('۱٬۲۵۰')).toBe('1250');
    expect(parseAmount('1,250,000.50')).toBe('1250000.50');
    // "1250,50" could mean 1250.50 in some locales; silently storing 125050 would be a wrong amount.
    expect(parseAmount('1250,50')).toBe('invalid');
    expect(parseAmount('12,34')).toBe('invalid');
    expect(parseAmount('1,2500')).toBe('invalid');
    expect(parseAmount(',123')).toBe('invalid');
    expect(parseAmount('1,250.5,0')).toBe('invalid');
  });

  it('strips redundant leading zeros without changing the value', () => {
    expect(parseAmount('007')).toBe('7');
    expect(parseAmount('0.50')).toBe('0.50');
  });
});

describe('wireAmountFrom (server value to form text)', () => {
  it('passes exact strings through', () => {
    expect(wireAmountFrom('9007199254740993.01')).toBe('9007199254740993.01');
  });
  it('accepts a legacy JSON number', () => {
    expect(wireAmountFrom(1250000)).toBe('1250000');
  });
  it('maps null/undefined/other to null', () => {
    expect(wireAmountFrom(null)).toBeNull();
    expect(wireAmountFrom(undefined)).toBeNull();
    expect(wireAmountFrom({})).toBeNull();
    expect(wireAmountFrom('not a number')).toBeNull();
  });
});

describe('formatAmount (display without Number conversion)', () => {
  it('groups with Persian digits and hides a zero fraction', () => {
    expect(formatAmount('1250000.00')).toBe('۱٬۲۵۰٬۰۰۰');
  });
  it('shows a non-zero fraction', () => {
    expect(formatAmount('1250000.50')).toBe('۱٬۲۵۰٬۰۰۰٫۵۰');
  });
  it('is exact beyond double precision', () => {
    expect(formatAmount('9007199254740993.01')).toBe('۹٬۰۰۷٬۱۹۹٬۲۵۴٬۷۴۰٬۹۹۳٫۰۱');
  });
  it('returns null when the value is not a decimal', () => {
    expect(formatAmount(null)).toBeNull();
    expect(formatAmount('x')).toBeNull();
  });
});
