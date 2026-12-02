import { describe, expect, it } from 'vitest';
import { CRITICAL_STEPS, SETUP_STEPS, isStepVerified, progressPercent, setupErrorMessage } from './customerSetup';
import { cleanValue, isValidIranianNationalCode, serverFieldMessage, validateProfile, EMPTY_PROFILE } from './customerProfile';

describe('customer setup contract helpers', () => {
  it('defines exactly the eight contract steps with step 2 optional', () => {
    expect(SETUP_STEPS.map(step => step.step)).toEqual([1, 2, 3, 4, 5, 6, 7, 8]);
    expect(CRITICAL_STEPS).toEqual([1, 3, 4, 5, 6, 7, 8]);
  });

  it('computes progress only from server-verified critical steps', () => {
    expect(progressPercent([])).toBe(0);
    expect(progressPercent([2])).toBe(0);
    expect(progressPercent([1, 2, 3])).toBe(29);
    expect(progressPercent([1, 3, 4, 5, 6, 7, 8])).toBe(100);
    expect(isStepVerified({ verifiedSteps: [1] }, 5)).toBe(false);
    expect(isStepVerified(null, 1)).toBe(false);
  });

  it.each([
    ['setup_in_progress', 409], ['customer_not_found', 400], ['invalid_setup_step', 400], ['setup_link_customer_mismatch', 400],
    ['stale_row_version', 409], ['setup_not_in_progress', 409], ['setup_step_not_satisfied', 409], ['invalid_setup_status', 400],
    ['setup_provisioning_installation_mismatch', 400], ['setup_provisioning_license_mismatch', 400],
  ])('maps %s to a specific Persian message', (code, status) => {
    const message = setupErrorMessage(status, code);
    expect(message).toMatch(/[؀-ۿ]/);
    expect(message).not.toBe(setupErrorMessage(status, 'unknown_code'));
  });
});

describe('customer profile helpers', () => {
  it('normalizes Persian/Arabic digits and empties', () => {
    expect(cleanValue(' ۱۲۳٤ ', true)).toBe('1234');
    expect(cleanValue('   ')).toBeNull();
  });

  it('validates national codes like the server', () => {
    expect(isValidIranianNationalCode('0013542419')).toBe(true);
    expect(isValidIranianNationalCode('1111111111')).toBe(false);
    expect(isValidIranianNationalCode('1234567890')).toBe(false);
  });

  it('ignores identifiers of the other type and validates lengths', () => {
    const errors = validateProfile({ ...EMPTY_PROFILE, nationalId: '123', nationalCode: '1', postalCode: '۱۲۳' }, 'Legal');
    expect(errors.nationalId).toBeDefined();
    expect(errors.nationalCode).toBeUndefined();
    expect(errors.postalCode).toBeDefined();
  });

  it('builds field messages without echoing values', () => {
    expect(serverFieldMessage('nationalCode', 'checksum')).toBe('کد ملی معتبر نیست؛ رقم کنترل آن را بررسی کنید.');
    expect(serverFieldMessage('email', 'too_long')).toBe('ایمیل بیش از اندازهٔ مجاز است.');
    expect(serverFieldMessage('customerNumber', 'reserved_number_pattern')).toContain('بیش از ۶ رقم');
    expect(serverFieldMessage('nationalId', 'customer_type_mismatch')).toContain('نوع مشتری');
    expect(serverFieldMessage('unknownField', 'required')).toBe('این فیلد الزامی است.');
  });
});
