export type VendorNavGroupId =
  | 'dashboard'
  | 'customers'
  | 'licensing'
  | 'operations'
  | 'security';

export type VendorRouteKey =
  | 'overview'
  | 'customers'
  | 'customerSetup'
  | 'customerProfile'
  | 'installations'
  | 'contracts'
  | 'licenses'
  | 'sales'
  | 'approvals'
  | 'operationalCommands'
  | 'readiness'
  | 'security'
  | 'securityOps';

export type VendorRouteTarget = {
  customerId?: string | undefined;
  setupId?: string | undefined;
};

export type VendorRouteLocation = {
  route: VendorRouteKey;
  target: VendorRouteTarget;
};

export type VendorNavGroupMeta = {
  id: VendorNavGroupId;
  label: string;
  routes: readonly VendorRouteKey[];
};

export type VendorRouteMeta = {
  key: VendorRouteKey;
  label: string;
  group: VendorNavGroupId;
  hash: string;
  /** Empty means always visible in the sidebar (server APIs still enforce authorization). */
  requiredPermissions: readonly string[];
  /** When true, the route may still be opened via an explicit deep link if the user holds read permission. */
  deepLinkReadPermission?: string;
  /** Route highlighted in the sidebar when this non-sidebar detail view is active. */
  sidebarParent?: VendorRouteKey;
};

export const VENDOR_NAV_GROUPS: readonly VendorNavGroupMeta[] = [
  { id: 'dashboard', label: 'داشبورد', routes: ['overview'] },
  { id: 'customers', label: 'مشتریان و راه‌اندازی', routes: ['customers', 'customerSetup', 'readiness'] },
  { id: 'licensing', label: 'محصول و مجوزدهی', routes: ['installations', 'licenses', 'contracts'] },
  { id: 'operations', label: 'مالی و عملیات', routes: ['sales', 'approvals', 'operationalCommands'] },
  { id: 'security', label: 'امنیت و ممیزی', routes: ['security', 'securityOps'] },
];

export const VENDOR_ROUTE_META: Record<VendorRouteKey, VendorRouteMeta> = {
  overview: {
    key: 'overview',
    label: 'نمای کلی',
    group: 'dashboard',
    hash: '#/',
    requiredPermissions: [],
  },
  customers: {
    key: 'customers',
    label: 'مشتریان تجاری',
    group: 'customers',
    hash: '#/customers',
    requiredPermissions: [],
  },
  customerSetup: {
    key: 'customerSetup',
    label: 'راه‌اندازی مشتری جدید',
    group: 'customers',
    hash: '#/customer-setup',
    requiredPermissions: ['vendor.customers.read', 'vendor.customers.manage'],
    deepLinkReadPermission: 'vendor.customers.read',
  },
  customerProfile: {
    key: 'customerProfile',
    label: 'پروندهٔ مشتری',
    group: 'customers',
    hash: '#/customers',
    requiredPermissions: ['vendor.customers.read'],
    sidebarParent: 'customers',
  },
  readiness: {
    key: 'readiness',
    label: 'وضعیت چرخه مشتری',
    group: 'customers',
    hash: '#/readiness',
    requiredPermissions: ['vendor.customers.read'],
  },
  installations: {
    key: 'installations',
    label: 'نصب‌ها',
    group: 'licensing',
    hash: '#/installations',
    requiredPermissions: [],
  },
  licenses: {
    key: 'licenses',
    label: 'مجوزها و لایسنس‌ها',
    group: 'licensing',
    hash: '#/licenses',
    requiredPermissions: [],
  },
  contracts: {
    key: 'contracts',
    label: 'اشتراک‌ها و قراردادها',
    group: 'licensing',
    hash: '#/contracts',
    requiredPermissions: [],
  },
  sales: {
    key: 'sales',
    label: 'فروش و پرداخت',
    group: 'operations',
    hash: '#/sales',
    requiredPermissions: ['vendor.payments.read'],
  },
  approvals: {
    key: 'approvals',
    label: 'درخواست‌های تأیید',
    group: 'operations',
    hash: '#/approvals',
    requiredPermissions: ['vendor.approvals.read'],
  },
  operationalCommands: {
    key: 'operationalCommands',
    label: 'فرمان‌های عملیاتی',
    group: 'operations',
    hash: '#/operational-commands',
    requiredPermissions: ['vendor.operational-commands.read'],
  },
  security: {
    key: 'security',
    label: 'امنیت و احراز هویت',
    group: 'security',
    hash: '#/security',
    requiredPermissions: [],
  },
  securityOps: {
    key: 'securityOps',
    label: 'عملیات امنیتی و ممیزی',
    group: 'security',
    hash: '#/security-ops',
    requiredPermissions: [],
  },
};

const PATH_TO_ROUTE = new Map<string, VendorRouteKey>([
  ['', 'overview'],
  ['/', 'overview'],
  ['/overview', 'overview'],
  ['/customers', 'customers'],
  ['/customer-setup', 'customerSetup'],
  ['/readiness', 'readiness'],
  ['/installations', 'installations'],
  ['/licenses', 'licenses'],
  ['/contracts', 'contracts'],
  ['/sales', 'sales'],
  ['/approvals', 'approvals'],
  ['/operational-commands', 'operationalCommands'],
  ['/security', 'security'],
  ['/security-ops', 'securityOps'],
]);

function isSafeOpaqueId(value: string | null | undefined): value is string {
  if (!value) return false;
  const trimmed = value.trim();
  if (!trimmed || trimmed.length > 128) return false;
  // eslint-disable-next-line no-control-regex
  return !/[\u0000-\u001F\u007F/\\?#]/.test(trimmed);
}

function safeDecode(segment: string): string | null {
  try {
    return decodeURIComponent(segment);
  } catch {
    return null;
  }
}

/**
 * Parses an app hash route (`#/...`). Non-route fragments such as `#recovery=reset&...`
 * return `null` so auth/recovery flows keep sole ownership of their fragments.
 */
export function parseVendorHash(hash: string): VendorRouteLocation | null {
  if (!hash || !hash.startsWith('#/')) return null;
  const withoutHash = hash.slice(1);
  const queryIndex = withoutHash.indexOf('?');
  const rawPath = queryIndex >= 0 ? withoutHash.slice(0, queryIndex) : withoutHash;
  const rawQuery = queryIndex >= 0 ? withoutHash.slice(queryIndex + 1) : '';
  const path = rawPath.length > 1 && rawPath.endsWith('/') ? rawPath.slice(0, -1) : rawPath;

  const customerMatch = /^\/customers\/([^/]+)$/.exec(path);
  if (customerMatch) {
    const decoded = safeDecode(customerMatch[1]!);
    if (!isSafeOpaqueId(decoded)) return null;
    return { route: 'customerProfile', target: { customerId: decoded.trim() } };
  }

  const route = PATH_TO_ROUTE.get(path);
  if (!route) return null;
  if (route !== 'customerSetup') return { route, target: {} };

  const params = new URLSearchParams(rawQuery);
  const rawSetupId = params.get('setupId');
  const rawCustomerId = params.get('customerId');
  const target: VendorRouteTarget = {};
  if (isSafeOpaqueId(rawSetupId)) target.setupId = rawSetupId.trim();
  if (isSafeOpaqueId(rawCustomerId)) target.customerId = rawCustomerId.trim();
  return { route, target };
}

export function formatVendorHash(route: VendorRouteKey, target: VendorRouteTarget = {}): string {
  if (route === 'customerProfile') {
    return isSafeOpaqueId(target.customerId)
      ? `#/customers/${encodeURIComponent(target.customerId.trim())}`
      : VENDOR_ROUTE_META.customers.hash;
  }
  if (route === 'customerSetup') {
    const params = new URLSearchParams();
    if (isSafeOpaqueId(target.setupId)) params.set('setupId', target.setupId.trim());
    if (isSafeOpaqueId(target.customerId)) params.set('customerId', target.customerId.trim());
    const qs = params.toString();
    return qs ? `#/customer-setup?${qs}` : '#/customer-setup';
  }
  return VENDOR_ROUTE_META[route].hash;
}

export function canShowInSidebar(route: VendorRouteKey, permissions: readonly string[] | undefined): boolean {
  const required = VENDOR_ROUTE_META[route].requiredPermissions;
  if (required.length === 0) return true;
  if (!permissions) return false;
  return required.every(perm => permissions.includes(perm));
}

export function canOpenVendorRoute(
  route: VendorRouteKey,
  permissions: readonly string[] | undefined,
  target: VendorRouteTarget = {},
): boolean {
  if (route === 'customerProfile' && !isSafeOpaqueId(target.customerId)) return false;
  if (canShowInSidebar(route, permissions)) return true;
  const readPerm = VENDOR_ROUTE_META[route].deepLinkReadPermission;
  return Boolean(readPerm && permissions?.includes(readPerm));
}

export function sidebarHighlightFor(route: VendorRouteKey): VendorRouteKey {
  return VENDOR_ROUTE_META[route].sidebarParent ?? route;
}

export function routeGroupLabel(route: VendorRouteKey): string {
  const groupId = VENDOR_ROUTE_META[route].group;
  return VENDOR_NAV_GROUPS.find(group => group.id === groupId)?.label ?? 'پنل فروشنده';
}

export function pageTitleFor(route: VendorRouteKey): string {
  if (route === 'customerSetup') return 'راه‌اندازی مشتری';
  return VENDOR_ROUTE_META[route].label;
}
