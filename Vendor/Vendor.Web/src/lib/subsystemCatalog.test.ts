// The drift guard against Licensing.Contracts/LicenseSubsystemCodes.cs lives in
// tests/vendor-ui/subsystem-catalog-contract.test.mjs (Node can read the C# file; Vitest's sandbox cannot).
import {
  buildSubsystemViews,
  reconcileSubsystemSelection,
  selectableSubsystemCodes,
  subsystemsRequestValue,
} from '@/lib/subsystemCatalog';

describe('subsystem catalog', () => {
  it('shows every catalog entry with its license state and keeps unknown codes visible', () => {
    // 'hr' نه در کاتالوگ است و نه مجاز: باید دیده شود ولی قابل انتخاب نباشد.
    const views = buildSubsystemViews(['finance', 'TRADE_IMPORT', 'hr', 'finance']);
    expect(views.map(view => [view.code, view.availability])).toEqual([
      ['finance', 'allowed'],
      ['sales', 'notLicensed'],
      ['inventory', 'notLicensed'],
      ['treasury', 'notLicensed'],
      ['payroll', 'notLicensed'],
      ['TRADE_IMPORT', 'notProvisionable'],
      ['hr', 'unknown'],
    ]);
    expect(buildSubsystemViews([]).every(view => view.availability === 'notLicensed')).toBe(true);
  });

  it('never makes unknown, unlicensed or non-provisionable codes selectable', () => {
    // payroll قابل لایسنس است ولی فعال‌سازی سمت مشتری هنوز ندارد (IsProvisioningReady)؛
    // بنابراین در مسیر Provisioning مثل TRADE_IMPORT قابل انتخاب نیست.
    expect(selectableSubsystemCodes(['finance', 'sales', 'TRADE_IMPORT', 'payroll', 'hr']))
      .toEqual(['finance', 'sales']);
  });

  it('keeps a selection across reloads and drops codes that disappeared', () => {
    expect(reconcileSubsystemSelection(['sales'], ['finance', 'sales'])).toEqual(['sales']);
    expect(reconcileSubsystemSelection(['sales', 'inventory'], ['finance', 'sales'])).toEqual(['sales']);
    // payroll دیگر قابل توزیع نیست: از انتخاب باقی‌مانده حذف می‌شود.
    expect(reconcileSubsystemSelection(['payroll', 'hr'], ['payroll'])).toEqual([]);
  });

  it('sends null only when the selection covers the whole signed license', () => {
    expect(subsystemsRequestValue(['sales', 'finance'], ['finance', 'sales'])).toBeNull();
    expect(subsystemsRequestValue(['sales'], ['finance', 'sales'])).toEqual(['sales']);
    expect(subsystemsRequestValue(['treasury', 'finance'], ['finance', 'treasury', 'payroll'])).toEqual(['finance', 'treasury']);
    expect(subsystemsRequestValue([], [])).toEqual([]);
  });
});
