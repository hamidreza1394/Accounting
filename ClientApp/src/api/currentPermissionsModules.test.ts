import { describe, expect, it } from 'vitest';
import { parseCurrentPermissions } from './types';

const row = (code: string, entitled: boolean, activated: boolean, bypassAccessible = false) => ({
  subsystemCode: code,
  isLicenseEntitled: entitled,
  isActivatedInCompany: activated,
  isEffectivelyEnabled: entitled && activated,
  isDevelopmentBypassAccessible: bypassAccessible,
});
const body = (company: Record<string, unknown>) => ({ isInstallationAdministrator: false, company: { id: 'a', permissionCodes: [], ...company } });

describe('parseCurrentPermissions: modules', () => {
  it('reads enabledModules and modules[] with the three flags from the real server shape', () => {
    const parsed = parseCurrentPermissions(body({
      enabledModules: ['finance'],
      modules: [row('finance', true, true), row('sales', true, false), row('treasury', false, true)],
    }));
    expect(parsed.company?.enabledModules).toEqual(['finance']);
    expect(parsed.company?.modules).toEqual([
      { subsystemCode: 'finance', isLicenseEntitled: true, isActivatedInCompany: true, isEffectivelyEnabled: true, isDevelopmentBypassAccessible: false },
      { subsystemCode: 'sales', isLicenseEntitled: true, isActivatedInCompany: false, isEffectivelyEnabled: false, isDevelopmentBypassAccessible: false },
      { subsystemCode: 'treasury', isLicenseEntitled: false, isActivatedInCompany: true, isEffectivelyEnabled: false, isDevelopmentBypassAccessible: false },
    ]);
  });

  it('reads the separate D-169 Development bypass flag without rewriting persisted activation', () => {
    const parsed = parseCurrentPermissions(body({
      enabledModules: ['finance'],
      modules: [row('finance', false, false, true)],
    }));
    expect(parsed.company?.modules).toEqual([
      { subsystemCode: 'finance', isLicenseEntitled: false, isActivatedInCompany: false, isEffectivelyEnabled: false, isDevelopmentBypassAccessible: true },
    ]);
  });

  it('treats a malformed Development bypass flag as absent instead of enabling anything', () => {
    const parsed = parseCurrentPermissions(body({
      enabledModules: ['finance'],
      modules: [{ subsystemCode: 'finance', isLicenseEntitled: true, isActivatedInCompany: true, isEffectivelyEnabled: true, isDevelopmentBypassAccessible: 'yes' }],
    }));
    // Malformed rows fail the whole module hint closed (D-169 review): a non-boolean bypass
    // flag can neither smuggle a module through the row check nor fall back to enabledModules.
    expect(parsed.company).toMatchObject({ enabledModules: null, modules: null });
  });

  it('yields null (fail-closed) for an old server response without the module fields', () => {
    const parsed = parseCurrentPermissions(body({}));
    expect(parsed.company).toMatchObject({ id: 'a', enabledModules: null, modules: null });
  });

  it('treats malformed module data as absent instead of enabling anything', () => {
    const parsed = parseCurrentPermissions(body({ enabledModules: [1], modules: [{ subsystemCode: 'finance', isEffectivelyEnabled: 'yes' }] }));
    expect(parsed.company).toMatchObject({ enabledModules: null, modules: null });
  });

  it('keeps a company-less answer (no work context) without modules', () => {
    expect(parseCurrentPermissions({ isInstallationAdministrator: true, company: null }).company).toBeNull();
  });
});
