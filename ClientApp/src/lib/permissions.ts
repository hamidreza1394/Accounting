import { useMemo } from 'react';
import type { ModuleCode } from './modules';

/**
 * UI permissions. IMPORTANT: this is a presentation hint only (to hide or disable a control the
 * user could not use anyway). The server is authoritative and checks every request again
 * (D-013, D-064, D-071); never rely on this for security.
 *
 * The hints come from `GET /me/permissions` for the ACTIVE company (see {@link AccessSnapshot}),
 * never from `session.isAdministrator` (a display flag, not company-level authorization).
 */
export type Permission =
  // Installation administrator only (no company permission code exists for these).
  | 'admin.users.view'
  | 'admin.users.create'
  | 'admin.users.update'
  | 'admin.security.view'
  // Installation administrator, or a company member holding the matching company permission code.
  | 'admin.roles.view'
  | 'admin.roles.create'
  | 'admin.roles.update'
  | 'admin.roles.assign'
  | 'admin.permissions.view'
  // HR organizational structure (D-072): installation administrator (the server lets them through), or a
  // company member holding the matching `hr.*` company code. Hints for the menu, the route guard and
  // the create/update actions of the base structure pages only (Issue #444 stage 1).
  | 'hr.units.view'
  | 'hr.units.create'
  | 'hr.units.update'
  | 'hr.positions.view'
  | 'hr.positions.create'
  | 'hr.positions.update'
  | 'hr.employees.view'
  | 'hr.employees.create'
  | 'hr.employees.update'
  // Inventory coding settings of the active company (D-155).
  | 'inventory.settings.view'
  | 'inventory.settings.create'
  | 'inventory.settings.edit'
  // Storage centers and warehouse regions (the server authorizes every request again).
  | 'inventory.storage-centers.view'
  | 'inventory.storage-centers.create'
  | 'inventory.storage-centers.edit'
  | 'inventory.storage-centers.deactivate'
  | 'inventory.storage-centers.delete'
  | 'inventory.warehouses.view'
  | 'inventory.warehouses.create'
  | 'inventory.warehouses.edit'
  | 'inventory.warehouses.deactivate'
  | 'inventory.warehouses.delete'
  | 'inventory.units.view'
  | 'inventory.units.create'
  | 'inventory.units.edit'
  | 'inventory.units.deactivate'
  | 'inventory.units.delete'
  | 'inventory.attributes.view'
  | 'inventory.attributes.create'
  | 'inventory.attributes.edit'
  | 'inventory.attributes.deactivate'
  | 'inventory.attributes.delete'
  | 'inventory.goods.view'
  | 'inventory.goods.create'
  | 'inventory.goods.edit'
  | 'inventory.goods.deactivate'
  | 'inventory.goods.delete'
  | 'inventory.tax-ids.view'
  | 'inventory.tax-ids.create'
  | 'inventory.tax-ids.edit'
  | 'inventory.tax-ids.deactivate'
  | 'inventory.tax-ids.delete'
  // Module availability of the active company (licensed AND activated, server-computed). Not even an installation
  // administrator passes without it: the module itself is off for the company.
  | `module.${ModuleCode}`
  // Any signed-in user.
  | 'account.view';

/** Where the permission answer stands. Anything but `ready` grants nothing (fail-closed). */
export type AccessStatus = 'loading' | 'ready' | 'error';

/**
 * What `/me/permissions` said for the active company. `companyId` names the company the codes
 * belong to, so a snapshot that outlives a company change can never authorize anything for the
 * new company.
 */
export type AccessSnapshot = {
  status: AccessStatus;
  isInstallationAdministrator: boolean;
  companyId: string | null;
  companyCodes: readonly string[];
  /**
   * Effective module codes of the active company (`enabledModules` of `/me/permissions`). Absent or `null` (an old
   * server, malformed data, not ready) means NO module is enabled: fail-closed.
   */
  enabledModules?: readonly string[] | null;
};

/** The state before the server answered, after a failure and for a signed-out user: nothing is granted. */
export const deniedAccess: AccessSnapshot = {
  status: 'loading',
  isInstallationAdministrator: false,
  companyId: null,
  companyCodes: [],
};

/** Company permission codes (server-owned, D-071) that unlock each role hint. */
const roleCodes = {
  view: 'roles.view',
  create: 'roles.create',
  update: 'roles.update',
  assign: 'roles.assign',
} as const;

/**
 * Company permission codes (server-owned, `HrOrganizationalStructureEndpoints`) that unlock each HR hint.
 * The server passes the installation administrator through without any code, and `can` mirrors that:
 * a ready installation administrator is granted every hint, so no page needs its own copy of the rule.
 */
const hrCodes = {
  unitsView: 'hr.organizational-units.list',
  unitsCreate: 'hr.organizational-units.create',
  unitsUpdate: 'hr.organizational-units.update',
  positionsView: 'hr.positions.list',
  positionsCreate: 'hr.positions.create',
  positionsUpdate: 'hr.positions.update',
  employeesView: 'hr.employees.list',
  employeesCreate: 'hr.employees.create',
  employeesUpdate: 'hr.employees.update',
} as const;

/** True only for a ready snapshot whose server answer lists the module as effectively enabled (fail-closed). */
export function isModuleEnabled(access: AccessSnapshot | null | undefined, moduleCode: string): boolean {
  return access?.status === 'ready' && (access.enabledModules?.includes(moduleCode) ?? false);
}

const sameCompany = (left: string | null, right: string): boolean => left !== null && left.toLowerCase() === right.toLowerCase();

/**
 * Answers a UI hint. `companyId` is the company the caller is about to act on; when it is given
 * and differs from the company the snapshot was loaded for, company-level codes grant nothing.
 */
export function can(access: AccessSnapshot | null | undefined, permission: Permission, companyId?: string): boolean {
  if (!access) return false;
  if (permission === 'account.view') return true;
  if (access.status !== 'ready') return false;

  if (permission.startsWith('module.')) {
    // Module state belongs to the snapshot's company: a different company grants nothing, even to an administrator.
    if (companyId !== undefined && !sameCompany(access.companyId, companyId)) return false;
    return isModuleEnabled(access, permission.slice('module.'.length));
  }

  if (access.isInstallationAdministrator) return true;

  switch (permission) {
    case 'admin.users.view':
    case 'admin.users.create':
    case 'admin.users.update':
    case 'admin.security.view':
      return false;
    default: {
      if (companyId !== undefined && !sameCompany(access.companyId, companyId)) return false;
      const has = (code: string) => access.companyCodes.includes(code);
      switch (permission) {
        case 'admin.roles.view':
          return has(roleCodes.view);
        case 'admin.roles.create':
          return has(roleCodes.create);
        case 'admin.roles.update':
          return has(roleCodes.update);
        case 'admin.roles.assign':
          return has(roleCodes.assign);
        case 'admin.permissions.view':
          return Object.values(roleCodes).some(has);
        case 'hr.units.view':
          return has(hrCodes.unitsView);
        case 'hr.units.create':
          return has(hrCodes.unitsCreate);
        case 'hr.units.update':
          return has(hrCodes.unitsUpdate);
        case 'hr.positions.view':
          return has(hrCodes.positionsView);
        case 'hr.positions.create':
          return has(hrCodes.positionsCreate);
        case 'hr.positions.update':
          return has(hrCodes.positionsUpdate);
        case 'hr.employees.view':
          return has(hrCodes.employeesView);
        case 'hr.employees.create':
          return has(hrCodes.employeesCreate);
        case 'hr.employees.update':
          return has(hrCodes.employeesUpdate);
        case 'inventory.storage-centers.view':
          return ['view', 'create', 'edit', 'deactivate', 'delete'].some((action) => has(`inventory.storage-centers.${action}`));
        case 'inventory.storage-centers.create':
        case 'inventory.storage-centers.edit':
        case 'inventory.storage-centers.deactivate':
        case 'inventory.storage-centers.delete':
          return has(permission);
        case 'inventory.warehouses.view':
          return ['view', 'create', 'edit', 'deactivate', 'delete'].some((action) => has(`inventory.warehouses.${action}`));
        case 'inventory.warehouses.create':
        case 'inventory.warehouses.edit':
        case 'inventory.warehouses.deactivate':
        case 'inventory.warehouses.delete':
          return has(permission);
        case 'inventory.units.view':
          return ['view', 'create', 'edit', 'deactivate', 'delete'].some((action) => has(`inventory.units.${action}`));
        case 'inventory.units.create':
        case 'inventory.units.edit':
        case 'inventory.units.deactivate':
        case 'inventory.units.delete':
          return has(permission);
        case 'inventory.attributes.view':
          // As on the server (AttributeValueEndpoints): whoever holds any attribute code may read the list.
          return ['view', 'create', 'edit', 'deactivate', 'delete'].some((action) => has(`inventory.attributes.${action}`));
        case 'inventory.attributes.create':
        case 'inventory.attributes.edit':
        case 'inventory.attributes.deactivate':
        case 'inventory.attributes.delete':
          return has(permission);
        case 'inventory.goods.view':
          // As on the server (GoodsItemEndpoints): whoever holds any goods code may read the list.
          return ['view', 'create', 'edit', 'deactivate', 'delete'].some((action) => has(`inventory.goods.${action}`));
        case 'inventory.goods.create':
        case 'inventory.goods.edit':
        case 'inventory.goods.deactivate':
        case 'inventory.goods.delete':
          return has(permission);
        case 'inventory.tax-ids.view':
          // As on the server (TaxIdEndpoints): whoever holds any tax-id code may read the list.
          return ['view', 'create', 'edit', 'deactivate', 'delete'].some((action) => has(`inventory.tax-ids.${action}`));
        case 'inventory.tax-ids.create':
        case 'inventory.tax-ids.edit':
        case 'inventory.tax-ids.deactivate':
        case 'inventory.tax-ids.delete':
          return has(permission);
        case 'inventory.settings.view':
          // As on the server: whoever may create or edit the settings may also read them.
          return ['inventory.settings.view', 'inventory.settings.create', 'inventory.settings.edit'].some(has);
        case 'inventory.settings.create':
        case 'inventory.settings.edit':
          // The code of this hint is the server permission code itself.
          return has(permission);
        default:
          return false;
      }
    }
  }
}

/** A hint function bound to a snapshot; `companyId` is the company the page is about to act on. */
export type CanHint = (permission: Permission, companyId?: string) => boolean;

/** True only while a ready answer names the signed-in user an installation administrator. */
export function isInstallationAdministrator(access: AccessSnapshot | null | undefined): boolean {
  return access?.status === 'ready' && access.isInstallationAdministrator;
}

/** Returns a stable `can(permission)` function for the given snapshot (see {@link can}). */
export function usePermissions(access: AccessSnapshot | null | undefined): { can: CanHint } {
  return useMemo(
    () => ({ can: (permission: Permission, companyId?: string) => can(access, permission, companyId) }),
    [access],
  );
}
