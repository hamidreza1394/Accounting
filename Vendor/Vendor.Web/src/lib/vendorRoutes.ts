import type { BusinessSection } from '../BusinessLists';

/**
 * Every page of the Vendor control plane owns one URL. Before this module the shell kept a
 * single `activeSection` state: the sidebar item changed, but the URL never did, so a refresh
 * always landed on the overview and the browser Back/Forward buttons did nothing.
 *
 * The router is deliberately hash-based (`#/installations`): Vendor.Web is served as static
 * files by Vendor.Host with no per-route server rewrite, and hash navigation keeps deep links,
 * refresh and Back/Forward working in that hosting model without a new dependency.
 */
export type VendorSection =
  | 'overview'
  | 'security'
  | 'securityOps'
  | 'operationalCommands'
  | 'approvals'
  | 'sales'
  | 'readiness'
  | 'customerSetup'
  | 'customerProfile'
  | BusinessSection;

/** Canonical, stable URL path of each section (kept free of Persian text for copy/paste). */
export const VENDOR_SECTION_PATHS: Readonly<Record<VendorSection, string>> = {
  overview: '/',
  customers: '/customers',
  installations: '/installations',
  licenses: '/licenses',
  contracts: '/contracts',
  sales: '/sales',
  approvals: '/approvals',
  operationalCommands: '/operational-commands',
  readiness: '/readiness',
  customerSetup: '/customer-setup',
  customerProfile: '/customer-profile',
  security: '/security',
  securityOps: '/security-ops',
};

export const BUSINESS_SECTIONS: readonly BusinessSection[] = [
  'customers',
  'installations',
  'licenses',
  'contracts',
];

/**
 * Narrows a route section to the four business list pages. It lives here, not next to the list
 * component, so the shell can use it without statically importing the lazily loaded page.
 */
export function isBusinessSection(section: VendorSection): section is BusinessSection {
  return (BUSINESS_SECTIONS as readonly string[]).includes(section);
}

const PATH_TO_SECTION: ReadonlyMap<string, VendorSection> = new Map(
  (Object.entries(VENDOR_SECTION_PATHS) as [VendorSection, string][]).map(([section, path]) => [
    path,
    section,
  ]),
);

/**
 * Sections that are only reachable for a session holding the permission. The menu already
 * hides them; the same rule must hold for a direct URL, otherwise a bookmarked link would
 * render a page the session may not use. Backend authorization stays authoritative: this list
 * only stops the shell from rendering a page the API would reject anyway.
 */
export const VENDOR_SECTION_PERMISSIONS: Readonly<
  Partial<Record<VendorSection, readonly string[]>>
> = {
  sales: ['vendor.payments.read'],
  approvals: ['vendor.approvals.read'],
  operationalCommands: ['vendor.operational-commands.read'],
  readiness: ['vendor.customers.read'],
  customerProfile: ['vendor.customers.read'],
  // Opening the wizard on an existing setup is a read (the setup endpoints require read); only
  // creating a new setup needs `manage`, which `canOpenRoute` checks for the bare route.
  customerSetup: ['vendor.customers.read'],
};

export type VendorRoute = {
  section: VendorSection;
  /** Opaque server ids of the customer profile / setup wizard the URL addresses. */
  customerId?: string;
  setupId?: string;
  /** The hash did not address a known Vendor page. */
  notFound: boolean;
};

const DEFAULT_ROUTE: VendorRoute = { section: 'overview', notFound: false };

function firstParam(params: URLSearchParams, name: string): string | undefined {
  const raw = params.get(name)?.trim();
  return raw ? raw : undefined;
}

/** Parses `window.location.hash` (with or without the leading `#`) into a Vendor route. */
export function parseVendorHash(hash: string): VendorRoute {
  const raw = hash.startsWith('#') ? hash.slice(1) : hash;
  const [rawPath = '', rawQuery = ''] = raw.split('?');
  const path = rawPath.trim();
  if (path === '' || path === '/') return DEFAULT_ROUTE;

  // `/customers/` (a hand-written or truncated link) addresses the same page as `/customers`.
  const normalized = `/${path.replace(/^\/+/, '').replace(/\/+$/, '')}`;
  const section = PATH_TO_SECTION.get(normalized);
  if (!section) return { ...DEFAULT_ROUTE, notFound: true };

  const params = new URLSearchParams(rawQuery);
  const customerId = firstParam(params, 'customerId');
  const setupId = firstParam(params, 'setupId');
  const route: VendorRoute = { section, notFound: false };
  if (section === 'customerProfile' || section === 'customerSetup') {
    if (customerId) route.customerId = customerId;
    if (setupId) route.setupId = setupId;
  }
  return route;
}

/** Builds the hash (including `#`) for a section and its optional opaque ids. */
export function buildVendorHash(
  section: VendorSection,
  target: { customerId?: string; setupId?: string } = {},
): string {
  const path = VENDOR_SECTION_PATHS[section];
  const params = new URLSearchParams();
  if (section === 'customerProfile' || section === 'customerSetup') {
    if (target.customerId) params.set('customerId', target.customerId);
    if (target.setupId) params.set('setupId', target.setupId);
  }
  const query = params.toString();
  return `#${path}${query ? `?${query}` : ''}`;
}

/** Starting a new setup writes a record, so the bare wizard route needs the manage permission. */
export const CUSTOMER_SETUP_CREATE_PERMISSION = 'vendor.customers.manage';

/** True when the session holds every permission the section requires. */
export function canOpenSection(section: VendorSection, permissions: readonly string[]): boolean {
  const required = VENDOR_SECTION_PERMISSIONS[section];
  if (!required) return true;
  return required.every(permission => permissions.includes(permission));
}

/**
 * Section permission plus the target it addresses. An existing setup (`setupId` or `customerId`)
 * is readable with the read permission; the bare wizard creates one and needs `manage`.
 */
export function canOpenRoute(route: VendorRoute, permissions: readonly string[]): boolean {
  if (!canOpenSection(route.section, permissions)) return false;
  if (route.section !== 'customerSetup') return true;
  if (route.setupId || route.customerId) return true;
  return permissions.includes(CUSTOMER_SETUP_CREATE_PERMISSION);
}

/**
 * The customer profile and the setup wizard address a specific customer. A URL without ids is
 * not an authorization failure but an incomplete link, and is reported as "not found".
 */
export function isIncompleteTarget(route: VendorRoute): boolean {
  return route.section === 'customerProfile' && !route.customerId;
}

/**
 * `#recovery=reset&uid=…&token=…` is the password-recovery deep link handled by the auth flow.
 * It is not a Vendor page and must never be rewritten or reported as an unknown route.
 */
export function isRecoveryFragment(hash: string): boolean {
  const raw = hash.startsWith('#') ? hash.slice(1) : hash;
  return new URLSearchParams(raw).get('recovery') === 'reset';
}
