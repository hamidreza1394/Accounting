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
    const views = buildSubsystemViews(['finance', 'TRADE_IMPORT', 'payroll', 'finance']);
    expect(views.map(view => [view.code, view.availability, view.legacy ?? false])).toEqual([
      ['accounting', 'notLicensed', false],
      ['inventory', 'notLicensed', false],
      ['sales', 'notLicensed', false],
      ['treasury', 'notLicensed', false],
      ['payroll', 'allowed', false],
      ['TRADE_IMPORT', 'notProvisionable', false],
      ['finance', 'allowed', true],
    ]);
    expect(buildSubsystemViews([]).every(view => view.availability === 'notLicensed')).toBe(true);
  });

  it('keeps legacy codes selectable for provisioning while new purchases never offer them', () => {
    // Provisioning must stay able to install a legacy license that still carries `finance`.
    const allLicensed = ['accounting', 'inventory', 'sales', 'treasury', 'payroll', 'TRADE_IMPORT', 'finance'];
    expect(selectableSubsystemCodes(allLicensed))
      .toEqual(['accounting', 'inventory', 'sales', 'treasury', 'payroll', 'finance']);
  });

  it('never makes unknown, unlicensed or non-provisionable codes selectable', () => {
    expect(selectableSubsystemCodes(['finance', 'sales', 'TRADE_IMPORT', 'payroll'])).toEqual(['sales', 'payroll', 'finance']);
  });

  it('keeps a selection across reloads and drops codes that disappeared', () => {
    expect(reconcileSubsystemSelection(['sales'], ['accounting', 'sales'])).toEqual(['sales']);
    expect(reconcileSubsystemSelection(['sales', 'inventory'], ['accounting', 'sales'])).toEqual(['sales']);
    // The legacy alias stays in the selection while the license still carries it (provisioning compat).
    expect(reconcileSubsystemSelection(['finance', 'sales'], ['finance', 'sales'])).toEqual(['finance', 'sales']);
  });

  it('sends null only when the selection covers the whole signed license', () => {
    expect(subsystemsRequestValue(['sales', 'accounting'], ['accounting', 'sales'])).toBeNull();
    expect(subsystemsRequestValue(['sales'], ['accounting', 'sales'])).toEqual(['sales']);
    expect(subsystemsRequestValue(['treasury', 'finance'], ['finance', 'treasury', 'payroll'])).toEqual(['finance', 'treasury']);
    expect(subsystemsRequestValue([], [])).toEqual([]);
  });
});
