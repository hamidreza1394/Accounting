import { formatTradeDecimal } from './tradeFormat';
import { describe, expect, it } from 'vitest';
import { proformaRevisionView } from '../test/tradeFixtures';
import {
  buildProformaTerms,
  emptyProformaTerms,
  termsFromRevision,
  validateProformaTerms,
  type ProformaTermsDraft,
} from './proformaValidation';

function validTerms(): ProformaTermsDraft {
  return {
    validUntil: '2027-03-20',
    currencyCode: 'USD',
    incotermCode: 'FOB',
    lines: [{ productId: 'p1', productLabel: 'گندم', hsCode: '1001.19', quantity: '1000', unitCode: 'KGM', unitPrice: '1' }],
    finalAmount: '1000',
    stages: [{ methodCode: 'TT', percent: '100', amount: '' }],
  };
}

describe('validateProformaTerms', () => {
  it('refuses a thirteenth payment stage, as the server does', () => {
    const stage = { methodCode: 'TT', percent: '', amount: '1' };
    expect(validateProformaTerms({ ...validTerms(), stages: Array(12).fill(stage) }, 5).stages).toBeUndefined();
    expect(validateProformaTerms({ ...validTerms(), stages: Array(13).fill(stage) }, 5).stages).toContain('۱۲');
  });

  it('accepts a complete terms draft', () => {
    expect(validateProformaTerms(validTerms(), 5)).toEqual({});
  });

  it('requires the validity date, the currency, at least one line and one stage and a positive final amount', () => {
    const errors = validateProformaTerms(emptyProformaTerms, null);
    expect(errors.validUntil).toBeTruthy();
    expect(errors.currencyCode).toBeTruthy();
    expect(errors.lines).toBeTruthy();
    expect(errors.finalAmount).toBeTruthy();
    expect(errors.stages).toBeTruthy();
  });

  it('refuses a line count above the profile cap and hides the cap when it is not loaded', () => {
    const terms = validTerms();
    expect(validateProformaTerms(terms, 0).lines).toContain('سقف مجاز');
    expect(validateProformaTerms(terms, null)).toEqual({});
  });

  it('refuses a duplicated product, a non-positive quantity or price', () => {
    const duplicated = validateProformaTerms(
      { ...validTerms(), lines: [...validTerms().lines, ...validTerms().lines] },
      5,
    );
    expect(duplicated.lines).toContain('هر کالا فقط یک بار');

    const zero = validateProformaTerms(
      { ...validTerms(), lines: [{ ...validTerms().lines[0]!, quantity: '0' }] },
      5,
    );
    expect(zero.lines).toContain('مقدار هر ردیف باید عددی مثبت باشد.');
  });

  it('requires exactly one of percent and amount per stage, and a percent within 0..100', () => {
    const both = validateProformaTerms({ ...validTerms(), stages: [{ methodCode: 'TT', percent: '50', amount: '500' }] }, 5);
    expect(both.stages).toContain('یا درصد یا مبلغ');

    const neither = validateProformaTerms({ ...validTerms(), stages: [{ methodCode: 'TT', percent: '', amount: '' }] }, 5);
    expect(neither.stages).toContain('یا درصد یا مبلغ');

    const over = validateProformaTerms({ ...validTerms(), stages: [{ methodCode: 'TT', percent: '101', amount: '' }] }, 5);
    expect(over.stages).toContain('بین ۰ و ۱۰۰');
  });

  it('does not invent a payment-plan sum rule the server does not state here', () => {
    // The client only mirrors the shape rules; the sum/remainder rules belong to PaymentPlanCalculator.
    const terms = { ...validTerms(), stages: [{ methodCode: 'TT', percent: '40', amount: '' }] };
    expect(validateProformaTerms(terms, 5)).toEqual({});
  });
});

describe('termsFromRevision / buildProformaTerms', () => {
  it('round-trips a stored revision into form state and back into a write body', () => {
    const revision = proformaRevisionView();
    const terms = termsFromRevision(revision);
    expect(terms.validUntil).toBe('2027-03-20');
    expect(terms.currencyCode).toBe('USD');
    expect(terms.incotermCode).toBe('FOB');
    expect(terms.lines[0]?.unitCode).toBe('KGM');
    expect(terms.stages[0]?.percent).toBe('100');
    expect(terms.stages[0]?.amount).toBe('');

    const body = buildProformaTerms(terms);
    expect(body.incotermCode).toBe('FOB');
    expect(body.lines[0]).toMatchObject({ quantity: '1000', unitPrice: '1', unitCode: 'KGM' });
    expect(body.stages[0]).toMatchObject({ methodCode: 'TT', percent: '100', amount: null });
  });

  it('turns an absent Incoterm into null and keeps an amount stage amount-only', () => {
    const terms = { ...validTerms(), incotermCode: '', stages: [{ methodCode: 'LC', percent: '', amount: '1000' }] };
    const body = buildProformaTerms(terms);
    expect(body.incotermCode).toBeNull();
    expect(body.stages[0]).toMatchObject({ percent: null, amount: '1000' });
  });
});

describe('exact decimal amounts', () => {
  const exact = '123456789012345678.0123456789';

  it('keeps the stored product and sends every amount back digit for digit', () => {
    const terms = termsFromRevision(
      proformaRevisionView({
        finalAmount: exact,
        stages: [{ stageNumber: 1, methodCode: 'TT', percent: null, amount: exact }],
      }),
    );
    expect(terms.lines[0]?.productId).toBe('3b1f5c70-3333-4000-8000-00000000b001');
    const body = buildProformaTerms(terms);
    expect(body.finalAmount).toBe(exact);
    expect(body.stages[0]?.amount).toBe(exact);
  });

  it('rejects a value the server column cannot hold instead of rounding it', () => {
    const terms = termsFromRevision(proformaRevisionView());
    expect(validateProformaTerms({ ...terms, finalAmount: '1234567890123456789' }, null).finalAmount).toBeTruthy();
    expect(validateProformaTerms({ ...terms, finalAmount: '1.00000000001' }, null).finalAmount).toBeTruthy();
    expect(validateProformaTerms({ ...terms, finalAmount: '1.50000000000' }, null).finalAmount).toBeUndefined();
    const over = { methodCode: 'TT', percent: '100.0000000001', amount: '' };
    expect(validateProformaTerms({ ...terms, stages: [over] }, null).stages).toBeTruthy();
  });

  it('formats a long amount in Persian digits without passing through a Number', () => {
    expect(formatTradeDecimal(exact)).toBe('۱۲۳۴۵۶۷۸۹۰۱۲۳۴۵۶۷۸٫۰۱۲۳۴۵۶۷۸۹');
  });
});

describe('grouped or spaced numbers', () => {
  it.each(['-5', '1٬5', '1٬500', '1,500', '1 5'])('refuses %s in every decimal field', (text) => {
    const terms = validTerms();
    expect(validateProformaTerms({ ...terms, finalAmount: text }, null).finalAmount).toBeTruthy();
    expect(validateProformaTerms({ ...terms, lines: [{ ...terms.lines[0]!, quantity: text }] }, null).lines).toBeTruthy();
    expect(validateProformaTerms({ ...terms, lines: [{ ...terms.lines[0]!, unitPrice: text }] }, null).lines).toBeTruthy();
    expect(validateProformaTerms({ ...terms, stages: [{ methodCode: 'TT', percent: '', amount: text }] }, null).stages).toBeTruthy();
    expect(validateProformaTerms({ ...terms, stages: [{ methodCode: 'TT', percent: text, amount: '' }] }, null).stages).toBeTruthy();
  });
});
