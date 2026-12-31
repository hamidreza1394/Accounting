import { renderHook } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { can, deniedAccess, type AccessSnapshot, usePermissions } from './permissions';

function snapshot(overrides: Partial<AccessSnapshot> = {}): AccessSnapshot {
  return { status: 'ready', isInstallationAdministrator: false, companyId: 'a', companyCodes: [], ...overrides };
}

const installationAdmin = snapshot({ isInstallationAdministrator: true });
const ordinaryMember = snapshot({ companyCodes: ['users.list'] });
const companyAdmin = snapshot({ companyCodes: ['roles.view', 'roles.create', 'roles.update', 'roles.assign'] });
const companyAdminViewOnly = snapshot({ companyCodes: ['roles.view'] });

const installationOnly = [
  'admin.users.view',
  'admin.users.create',
  'admin.users.update',
  'admin.security.view',
] as const;
const roleHints = [
  'admin.roles.view',
  'admin.roles.create',
  'admin.roles.update',
  'admin.roles.assign',
  'admin.permissions.view',
] as const;

const taxIdActions = [
  'inventory.tax-ids.view',
  'inventory.tax-ids.create',
  'inventory.tax-ids.edit',
  'inventory.tax-ids.deactivate',
  'inventory.tax-ids.delete',
] as const;

describe('inventory tax-id hints (D-180, server codes of TaxIdEndpoints)', () => {
  it('grants each action only for its own company code', () => {
    const codes = ['inventory.tax-ids.create', 'inventory.tax-ids.edit'];
    const access = snapshot({ companyCodes: codes });
    expect(can(access, 'inventory.tax-ids.create')).toBe(true);
    expect(can(access, 'inventory.tax-ids.edit')).toBe(true);
    expect(can(access, 'inventory.tax-ids.deactivate')).toBe(false);
    expect(can(access, 'inventory.tax-ids.delete')).toBe(false);
  });

  it('grants the view hint when any tax-id code is present, and denies it without one', () => {
    for (const code of taxIdActions) expect(can(snapshot({ companyCodes: [code] }), 'inventory.tax-ids.view')).toBe(true);
    expect(can(snapshot({ companyCodes: ['inventory.units.view'] }), 'inventory.tax-ids.view')).toBe(false);
    for (const permission of taxIdActions) expect(can(snapshot({ companyCodes: [] }), permission)).toBe(false);
  });

  it('grants an installation administrator every tax-id hint, and another company nothing', () => {
    for (const permission of taxIdActions) expect(can(installationAdmin, permission)).toBe(true);
    const holder = snapshot({ companyCodes: ['inventory.tax-ids.view', 'inventory.tax-ids.edit'] });
    for (const permission of taxIdActions) expect(can(holder, permission, 'other-company')).toBe(false);
    for (const permission of taxIdActions) expect(can({ ...holder, status: 'loading' }, permission)).toBe(false);
  });
});

describe('permissions (UI hint only, fail-closed)', () => {
  describe('installation administrator (from /me/permissions, not the session flag)', () => {
    it('is granted every admin hint', () => {
      for (const permission of [...installationOnly, ...roleHints]) expect(can(installationAdmin, permission)).toBe(true);
    });
  });

  describe('company administrator', () => {
    it('is granted the role hints their company permission codes name, and no installation-wide hint', () => {
      for (const permission of roleHints) expect(can(companyAdmin, permission)).toBe(true);
      for (const permission of installationOnly) expect(can(companyAdmin, permission)).toBe(false);
    });

    it('is granted only the hints matching each individual code', () => {
      expect(can(companyAdminViewOnly, 'admin.roles.view')).toBe(true);
      expect(can(companyAdminViewOnly, 'admin.permissions.view')).toBe(true);
      expect(can(companyAdminViewOnly, 'admin.roles.create')).toBe(false);
      expect(can(companyAdminViewOnly, 'admin.roles.update')).toBe(false);
      expect(can(companyAdminViewOnly, 'admin.roles.assign')).toBe(false);
      expect(can(snapshot({ companyCodes: ['roles.assign'] }), 'admin.roles.view')).toBe(false);
    });

    it('treats a company admin WITHOUT role permissions like an ordinary member', () => {
      const adminWithoutRoles = snapshot({ companyCodes: ['users.list', 'users.membership.approve'] });
      for (const permission of [...installationOnly, ...roleHints]) expect(can(adminWithoutRoles, permission)).toBe(false);
    });
  });

  describe('ordinary company member', () => {
    it('is granted no admin hint', () => {
      for (const permission of [...installationOnly, ...roleHints]) expect(can(ordinaryMember, permission)).toBe(false);
    });
  });

  describe('fail-closed', () => {
    it.each(['loading', 'error'] as const)('grants no admin hint while permissions are %s, even for an administrator', (status) => {
      const pending = snapshot({ status, isInstallationAdministrator: true, companyCodes: ['roles.view'] });
      for (const permission of [...installationOnly, ...roleHints]) expect(can(pending, permission)).toBe(false);
    });

    it('grants nothing without any snapshot', () => {
      for (const permission of [...installationOnly, ...roleHints, 'account.view'] as const) {
        expect(can(null, permission)).toBe(false);
        expect(can(undefined, permission)).toBe(false);
      }
    });

    it('denies everything by default', () => {
      for (const permission of [...installationOnly, ...roleHints] as const) expect(can(deniedAccess, permission)).toBe(false);
    });

    it('does not trust a stale snapshot for another company', () => {
      const stale = snapshot({ companyCodes: ['roles.view'], companyId: 'old' });
      expect(can(stale, 'admin.roles.view', 'new')).toBe(false);
      expect(can(stale, 'admin.roles.view', 'OLD')).toBe(true);
    });
  });

  it('always allows account.view to a signed-in user, even while permissions load', () => {
    expect(can(snapshot({ status: 'loading' }), 'account.view')).toBe(true);
    expect(can(snapshot({ status: 'error' }), 'account.view')).toBe(true);
    expect(can(deniedAccess, 'account.view')).toBe(true);
  });

  it('exposes a stable can() through the hook and follows the snapshot', () => {
    const { result, rerender } = renderHook(({ access }) => usePermissions(access), {
      initialProps: { access: ordinaryMember },
    });
    const first = result.current;
    expect(first.can('admin.roles.view')).toBe(false);
    rerender({ access: ordinaryMember });
    expect(result.current).toBe(first);
    rerender({ access: companyAdmin });
    expect(result.current.can('admin.roles.view')).toBe(true);
  });
});

describe('HR hints (company-scoped list codes)', () => {
  const ready = (codes: string[], overrides: Partial<AccessSnapshot> = {}): AccessSnapshot => ({
    status: 'ready',
    isInstallationAdministrator: false,
    companyId: 'a',
    companyCodes: codes,
    ...overrides,
  });

  it.each([
    ['hr.units.view', 'hr.organizational-units.list'],
    ['hr.units.create', 'hr.organizational-units.create'],
    ['hr.units.update', 'hr.organizational-units.update'],
    ['hr.positions.view', 'hr.positions.list'],
    ['hr.positions.create', 'hr.positions.create'],
    ['hr.positions.update', 'hr.positions.update'],
    ['hr.employees.view', 'hr.employees.list'],
    ['hr.employees.create', 'hr.employees.create'],
    ['hr.employees.update', 'hr.employees.update'],
  ] as const)('%s is granted only by %s', (permission, code) => {
    expect(can(ready([code]), permission)).toBe(true);
    expect(can(ready([]), permission)).toBe(false);
    expect(can(ready(['hr.employees.view', 'hr.positions.create'].filter((c) => c !== code)), permission)).toBe(false);
  });

  it('does not let one HR family unlock another', () => {
    const access = ready(['hr.employees.list']);
    expect(can(access, 'hr.units.view')).toBe(false);
    expect(can(access, 'hr.positions.view')).toBe(false);
    expect(can(access, 'hr.units.create')).toBe(false);
    expect(can(access, 'hr.employees.update')).toBe(false);
  });

  it('grants every HR hint — list, create and update — to a ready installation administrator, like the server', () => {
    const access = ready([], { isInstallationAdministrator: true });
    const hints = [
      'hr.units.view', 'hr.units.create', 'hr.units.update',
      'hr.positions.view', 'hr.positions.create', 'hr.positions.update',
      'hr.employees.view', 'hr.employees.create', 'hr.employees.update',
    ] as const;
    expect(hints.every((hint) => can(access, hint))).toBe(true);
  });

  it('grants nothing while loading, after an error, or for another company', () => {
    expect(can({ ...deniedAccess }, 'hr.employees.view')).toBe(false);
    expect(can({ ...deniedAccess, status: 'error' }, 'hr.employees.view')).toBe(false);
    expect(can(ready(['hr.employees.list']), 'hr.employees.view', 'b')).toBe(false);
    expect(can(ready(['hr.employees.list']), 'hr.employees.view', 'A')).toBe(true);
  });
});

describe('module hints are bound to the snapshot company', () => {
  const withModules = (overrides: Partial<AccessSnapshot> = {}): AccessSnapshot => ({
    status: 'ready',
    isInstallationAdministrator: false,
    companyId: 'a',
    companyCodes: [],
    enabledModules: ['TRADE_IMPORT'],
    ...overrides
  });

  it('grants a module hint for the snapshot company and denies it for another company, even to an administrator', () => {
    expect(can(withModules(), 'module.TRADE_IMPORT', 'A')).toBe(true);
    expect(can(withModules(), 'module.TRADE_IMPORT', 'b')).toBe(false);
    expect(can(withModules({ isInstallationAdministrator: true }), 'module.TRADE_IMPORT', 'b')).toBe(false);
  });

  it('denies a module that is not enabled, for an administrator too', () => {
    expect(can(withModules({ isInstallationAdministrator: true, enabledModules: [] }), 'module.TRADE_IMPORT')).toBe(false);
    expect(can(withModules({ enabledModules: null }), 'module.TRADE_IMPORT')).toBe(false);
  });
});
