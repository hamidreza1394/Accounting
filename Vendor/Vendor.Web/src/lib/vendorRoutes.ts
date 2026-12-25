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
  | 'quickInstall'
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
  quickInstall: '/quick-install',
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
 * Server-side permission identifiers of the Vendor API (`Vendor.Vendor.Host.Authorization
 * .VendorPermissionCatalog`). They are API/security contracts: the UI only reads them, it never
 * invents a new one and never treats a missing value as "allowed".
 */
export const VENDOR_PERMISSIONS = {
  customersRead: 'vendor.customers.read',
  customersManage: 'vendor.customers.manage',
  installationsRead: 'vendor.installations.read',
  installationsManage: 'vendor.installations.manage',
  contractsRead: 'vendor.contracts.read',
  contractsManage: 'vendor.contracts.manage',
  licensesRead: 'vendor.licenses.read',
  licensesManage: 'vendor.licenses.manage',
  licensesIssue: 'vendor.licenses.issue',
  paymentsRead: 'vendor.payments.read',
  paymentsManage: 'vendor.payments.manage',
  paymentsVerify: 'vendor.payments.verify',
  approvalsRead: 'vendor.approvals.read',
  approvalsRequest: 'vendor.approvals.request',
  approvalsReview: 'vendor.approvals.review',
  operationalCommandsRead: 'vendor.operational-commands.read',
  operationalCommandsIssue: 'vendor.operational-commands.issue',
  administratorsManage: 'vendor.administrators.manage',
  auditRead: 'vendor.audit.read',
} as const;

/**
 * The read permission of every page, matching the `RequireAuthorization` of the endpoint group
 * that page actually loads:
 *
 *  - customers / customer setups / lifecycle / metrics  → `vendor.customers.read`
 *  - installations                                      → `vendor.installations.read`
 *  - contracts                                          → `vendor.contracts.read`
 *  - licenses and license subjects                       → `vendor.licenses.read`
 *  - sales orders and payments                           → `vendor.payments.read`
 *  - approvals                                           → `vendor.approvals.read`
 *  - operational commands                                → `vendor.operational-commands.read`
 *  - security center: self-service `/api/auth/*` (authenticators, passkeys, sessions, password)
 *    needs only an authenticated session; its administrator panels check
 *    `vendor.administrators.manage` inside the page
 *  - security operations / audit integrity               → `vendor.audit.read`
 *
 * The map is total on purpose. A page without an entry used to be treated as "public"; the API
 * never agreed with that, so a bookmarked link rendered a shell whose every request failed with
 * 403. An unknown page, an empty permission list and a session without the claim are all denied.
 *
 * Opening the wizard on an existing setup is a read (the setup endpoints require read); only
 * creating a new setup needs `manage`, which `canOpenRoute` checks for the bare route.
 */
export const VENDOR_SECTION_PERMISSIONS: Readonly<Record<VendorSection, readonly string[]>> = {
  overview: [],
  customers: [VENDOR_PERMISSIONS.customersRead],
  customerSetup: [VENDOR_PERMISSIONS.customersRead],
  customerProfile: [VENDOR_PERMISSIONS.customersRead],
  quickInstall: [
    VENDOR_PERMISSIONS.customersManage, VENDOR_PERMISSIONS.installationsManage,
    VENDOR_PERMISSIONS.licensesManage, VENDOR_PERMISSIONS.licensesIssue, VENDOR_PERMISSIONS.licensesRead,
    // Needed to find a record whose create answer was lost.
    VENDOR_PERMISSIONS.customersRead, VENDOR_PERMISSIONS.installationsRead,
  ],
  readiness: [VENDOR_PERMISSIONS.customersRead],
  installations: [VENDOR_PERMISSIONS.installationsRead],
  contracts: [VENDOR_PERMISSIONS.contractsRead],
  licenses: [VENDOR_PERMISSIONS.licensesRead],
  sales: [VENDOR_PERMISSIONS.paymentsRead],
  approvals: [VENDOR_PERMISSIONS.approvalsRead],
  operationalCommands: [VENDOR_PERMISSIONS.operationalCommandsRead],
  // The security page is mostly the operator's OWN security: authenticators, passkeys, sessions
  // and password changes are `/api/auth/*` endpoints that only require an authenticated session.
  // Its administrator-only panels (roles, lockouts, SMTP, owner recovery) are gated inside the page
  // by `vendor.administrators.manage`, so the page itself must stay reachable for every operator.
  security: [],
  securityOps: [VENDOR_PERMISSIONS.auditRead],
};

/** Persian label and one-line purpose of every page (sidebar, page title, breadcrumb). */
export const VENDOR_SECTION_LABELS: Readonly<Record<VendorSection, string>> = {
  overview: 'نمای کلی',
  customers: 'مشتریان تجاری',
  customerSetup: 'راه‌اندازی مشتری جدید',
  customerProfile: 'پروندهٔ مشتری',
  quickInstall: 'نصب سریع',
  readiness: 'وضعیت چرخه مشتری',
  installations: 'نصب‌ها',
  contracts: 'اشتراک‌ها و قراردادها',
  licenses: 'مجوزها و لایسنس‌ها',
  sales: 'فروش و پرداخت',
  approvals: 'درخواست‌های تأیید',
  operationalCommands: 'فرمان‌های عملیاتی',
  security: 'امنیت و احراز هویت',
  securityOps: 'عملیات امنیتی و ممیزی',
};

/** A section that is a detail view rather than a sidebar destination. */
export const VENDOR_SIDEBAR_PARENT: Readonly<Partial<Record<VendorSection, VendorSection>>> = {
  customerProfile: 'customers',
};

export type VendorNavGroupId =
  | 'overview'
  | 'customerCare'
  | 'software'
  | 'commercial'
  | 'operations'
  | 'access'
  | 'assurance';

export type VendorNavGroup = {
  id: VendorNavGroupId;
  label: string;
  /** Sidebar group caption helper text (collapsed rail shows the label only). */
  description: string;
  sections: readonly VendorSection[];
};

/**
 * Seven functional sidebar groups. They follow the operator's job, not the API layout: a group
 * with no openable page is removed entirely (see `visibleNavGroups`), so an operator never sees a
 * heading that only leads to 403 answers.
 */
export const VENDOR_NAV_GROUPS: readonly VendorNavGroup[] = [
  {
    id: 'overview',
    label: 'نمای کلی',
    description: 'وضعیت سامانه در یک نگاه',
    sections: ['overview'],
  },
  {
    id: 'customerCare',
    label: 'مشتریان و راه‌اندازی',
    description: 'پرونده، راه‌اندازی و چرخه عمر مشتری',
    sections: ['quickInstall', 'customers', 'customerSetup', 'readiness'],
  },
  {
    id: 'software',
    label: 'نصب و مجوزها',
    description: 'نصب‌ها، مجوزها و زیرسیستم‌های مجاز',
    sections: ['installations', 'licenses'],
  },
  {
    id: 'commercial',
    label: 'قرارداد و مالی',
    description: 'قراردادهای تجاری و فروش و پرداخت',
    sections: ['contracts', 'sales'],
  },
  {
    id: 'operations',
    label: 'عملیات',
    description: 'فرمان‌های عملیاتی',
    sections: ['operationalCommands'],
  },
  {
    id: 'access',
    label: 'کاربران و دسترسی',
    description: 'حساب اپراتورها، ورود امن و نقش‌ها',
    sections: ['security'],
  },
  {
    id: 'assurance',
    label: 'ممیزی و پایداری',
    description: 'ممیزی، یکپارچگی و آمادگی سامانه',
    sections: ['securityOps'],
  },
];

export type VendorNavGroupView = {
  group: VendorNavGroup;
  /** Only the sections this session may open; never empty (empty groups are dropped). */
  sections: readonly VendorSection[];
};

/**
 * The sidebar model of a session. Missing claims, an empty list or an unknown permission all
 * shrink the menu; none of them widens it.
 */
export function visibleNavGroups(
  permissions: readonly string[] | null | undefined,
): VendorNavGroupView[] {
  const granted = permissions ?? [];
  const views: VendorNavGroupView[] = [];
  for (const group of VENDOR_NAV_GROUPS) {
    const sections = group.sections.filter(section => canOpenSidebarDestination(section, granted));
    if (sections.length > 0) views.push({ group, sections });
  }
  return views;
}

/**
 * A sidebar item is a link to a concrete URL, not to "some page of this section": the customer
 * wizard item opens `#/customer-setup` without a target, which creates a setup and therefore needs
 * `vendor.customers.manage`. Offering the item to a read-only operator used to end in the
 * access-denied page right after the click.
 */
export function canOpenSidebarDestination(
  section: VendorSection,
  permissions: readonly string[] | null | undefined,
): boolean {
  if (!canOpenSection(section, permissions)) return false;
  if (section !== 'customerSetup') return true;
  // A new customer starts at «نصب سریع» whenever the session may use it; one menu item is enough.
  if (canOpenSection('quickInstall', permissions)) return false;
  return canOpenRoute({ section: 'customerSetup', notFound: false }, permissions);
}

/**
 * «راه‌اندازی مشتری جدید» (the setup page without a target) is served by the one-form «نصب سریع».
 * The step-by-step wizard remains for resuming an existing setup or customer, and for sessions that
 * lack the permissions the one-form flow needs.
 */
export function redirectsToQuickInstall(
  route: VendorRoute,
  permissions: readonly string[] | null | undefined,
): boolean {
  return route.section === 'customerSetup' && !route.notFound && !route.customerId && !route.setupId &&
    canOpenSection('quickInstall', permissions);
}

/** The sidebar item highlighted while a page is open (a detail page highlights its parent). */
export function activeSidebarSection(section: VendorSection): VendorSection {
  return VENDOR_SIDEBAR_PARENT[section] ?? section;
}

/** True when a page is a sidebar destination at all (detail views are reached from a list). */
export function isSidebarSection(section: VendorSection): boolean {
  return VENDOR_SIDEBAR_PARENT[section] === undefined;
}

export type VendorRoute = {
  section: VendorSection;
  /** Opaque server ids of the customer profile / setup wizard the URL addresses. */
  customerId?: string;
  setupId?: string;
  /** A record form opened as its own page on a business list; `recordId` accompanies `edit`. */
  form?: 'new' | 'edit';
  recordId?: string;
  /** The hash did not address a known Vendor page. */
  notFound: boolean;
};

const FORM_SECTIONS: ReadonlySet<VendorSection> = new Set(['customers', 'installations', 'contracts', 'licenses']);

const DEFAULT_ROUTE: VendorRoute = { section: 'overview', notFound: false };

/**
 * Longest opaque server id a deep link may carry. Real ids are server-generated GUID strings
 * (36 characters); 128 leaves room for every shape the server may issue while refusing
 * hand-crafted payloads that exist only to stress the shell, the logs and the API.
 */
const MAX_OPAQUE_ID_LENGTH = 128;

/**
 * Characters an opaque id must never contain, checked on the decoded value:
 *  - C0 control characters and DEL: they break URLs, logs and fetch calls and are never part of a
 *    server-generated id;
 *  - `/`, `\`, `?`, `#`: the URL-structural separators, rejected so a percent-encoded copy cannot
 *    smuggle path traversal or query/fragment structure into a value the shell later reuses;
 *  - `%`: a percent sign inside the already-decoded value marks a double-encoded or otherwise
 *    mangled link — real ids never carry one;
 *  - U+FFFD: what a malformed percent-encoding decodes to, i.e. proof the link was corrupted on
 *    the way here.
 */
const UNSAFE_OPAQUE_ID_PATTERN = /[\u0000-\u001F\u007F%\/\\?#\uFFFD]/;

/**
 * C0 control characters and DEL — checked on a value exactly as it was decoded, before any
 * trimming. Trimming would launder `%0Ac-1` into the acceptable `c-1`, and a control-only value
 * (`%09`) into an "absent" id; a control character is hostile input wherever it sits.
 */
const CONTROL_CHARACTER_PATTERN = /[\u0000-\u001F\u007F]/;

/**
 * True when a deep-link id is a safe opaque string: non-empty after trimming, within the length
 * budget and free of control characters and URL-structural separators. The control check runs on
 * the value as provided, before trimming (see `CONTROL_CHARACTER_PATTERN`); ordinary spaces keep
 * their old meaning — a blank value is simply not a usable id, which the caller reports as an
 * absent one. Validation is deliberately a deny-list, not an id-format guess: the server stays the
 * only authority on whether an id resolves, so a well-formed but unknown id still reaches the API
 * and its own 404.
 */
export function isSafeOpaqueId(value: string | null | undefined): value is string {
  if (typeof value !== 'string') return false;
  if (CONTROL_CHARACTER_PATTERN.test(value)) return false;
  const trimmed = value.trim();
  if (trimmed === '' || trimmed.length > MAX_OPAQUE_ID_LENGTH) return false;
  return !UNSAFE_OPAQUE_ID_PATTERN.test(trimmed);
}

/**
 * A decoded deep-link id parameter is either absent, safe to pass to the addressed page, or
 * unsafe — and an unsafe one refuses the whole link.
 */
type OpaqueIdParam =
  | { readonly kind: 'absent' }
  | { readonly kind: 'safe'; readonly value: string }
  | { readonly kind: 'unsafe' };

/**
 * Decodes one deep-link id in this exact order:
 *  1. the security check runs on the raw decoded value, before any trimming — a control character
 *     is hostile wherever it sits, so `%0Ac-1` is refused instead of laundered into `c-1` and a
 *     control-only `%09` is unsafe instead of an absent id;
 *  2. ordinary spaces keep their old meaning: a value that is blank after trimming is an absent
 *     id (the existing "incomplete link"), not a hostile one;
 *  3. what remains is validated as a whole and, when safe, handed to the page trimmed as before.
 */
function decodeIdParam(params: URLSearchParams, name: string): OpaqueIdParam {
  const raw = firstParam(params, name);
  if (raw === undefined) return { kind: 'absent' };
  if (CONTROL_CHARACTER_PATTERN.test(raw)) return { kind: 'unsafe' };
  const trimmed = raw.trim();
  if (trimmed === '') return { kind: 'absent' };
  return isSafeOpaqueId(trimmed) ? { kind: 'safe', value: trimmed } : { kind: 'unsafe' };
}

/** First decoded value of a query parameter, or `undefined` when the parameter is absent. */
function firstParam(params: URLSearchParams, name: string): string | undefined {
  return params.get(name) ?? undefined;
}

/**
 * Parses `window.location.hash` (with or without the leading `#`) into a Vendor route.
 *
 * A deep link that names a customer target must name it safely: a `customerId`/`setupId` that is
 * too long, carries control characters or URL-structural separators, or is the product of a broken
 * encoding is hostile or corrupted input, and the whole link degrades to the not-found page (the
 * safe equivalent of an unaddressable route). A link that names no id at all keeps its existing
 * "incomplete link" behaviour, and well-formed ids keep today's meaning unchanged.
 */
export function parseVendorHash(hash: string): VendorRoute {
  try {
    return parseHashRoute(hash);
  } catch {
    // `URLSearchParams` (the only decoder of this contract) never throws, even on malformed
    // percent-encodings — no decoding step may crash the shell. This catch is defence in depth
    // against unexpected host behaviour: a mangled hash degrades to the not-found page, never down.
    return { ...DEFAULT_ROUTE, notFound: true };
  }
}

function parseHashRoute(hash: string): VendorRoute {
  const raw = hash.startsWith('#') ? hash.slice(1) : hash;
  // The query is everything after the FIRST `?`: a later `?` is part of a value, not a new
  // separator, so `customerId=c-1?bad` keeps its trailing garbage and is refused by validation
  // instead of losing it before the check.
  const questionMark = raw.indexOf('?');
  const rawPath = questionMark === -1 ? raw : raw.slice(0, questionMark);
  const rawQuery = questionMark === -1 ? '' : raw.slice(questionMark + 1);
  const path = rawPath.trim();
  if (path === '' || path === '/') return DEFAULT_ROUTE;

  // `/customers/` (a hand-written or truncated link) addresses the same page as `/customers`.
  const normalized = `/${path.replace(/^\/+/, '').replace(/\/+$/, '')}`;
  const section = PATH_TO_SECTION.get(normalized);
  if (!section) return { ...DEFAULT_ROUTE, notFound: true };

  const params = new URLSearchParams(rawQuery);
  const route: VendorRoute = { section, notFound: false };
  if (section === 'customerProfile' || section === 'customerSetup') {
    // An id that is present but unsafe rejects the whole deep link: silently dropping it would
    // change the link's meaning (an existing-setup link turning into a new-setup link would even
    // flip the required permission), so the route is reported as not found instead.
    const customerId = decodeIdParam(params, 'customerId');
    const setupId = decodeIdParam(params, 'setupId');
    if (customerId.kind === 'unsafe' || setupId.kind === 'unsafe') {
      return { ...DEFAULT_ROUTE, notFound: true };
    }
    if (customerId.kind === 'safe') route.customerId = customerId.value;
    if (setupId.kind === 'safe') route.setupId = setupId.value;
  }
  if (FORM_SECTIONS.has(section)) {
    const form = params.get('form');
    const recordId = decodeIdParam(params, 'recordId');
    if (recordId.kind === 'unsafe') return { ...DEFAULT_ROUTE, notFound: true };
    if (form === 'new') route.form = 'new';
    if (form === 'edit' && recordId.kind === 'safe') Object.assign(route, { form, recordId: recordId.value });
  }
  return route;
}

/** Builds the hash (including `#`) for a section and its optional opaque ids. */
export function buildVendorHash(
  section: VendorSection,
  target: { customerId?: string; setupId?: string; form?: 'new' | 'edit'; recordId?: string } = {},
): string {
  const path = VENDOR_SECTION_PATHS[section];
  const params = new URLSearchParams();
  if (section === 'customerProfile' || section === 'customerSetup') {
    if (target.customerId) params.set('customerId', target.customerId);
    if (target.setupId) params.set('setupId', target.setupId);
  }
  if (FORM_SECTIONS.has(section) && target.form) {
    params.set('form', target.form);
    if (target.form === 'edit' && target.recordId) params.set('recordId', target.recordId);
  }
  const query = params.toString();
  return `#${path}${query ? `?${query}` : ''}`;
}

/** Starting a new setup writes a record, so the bare wizard route needs the manage permission. */
export const CUSTOMER_SETUP_CREATE_PERMISSION = 'vendor.customers.manage';

/** True when the session holds every permission the section requires. */
export function canOpenSection(
  section: VendorSection,
  permissions: readonly string[] | null | undefined,
): boolean {
  const required = VENDOR_SECTION_PERMISSIONS[section];
  // Unknown section (a hand-edited route) is denied, never treated as public.
  if (!required) return false;
  if (required.length === 0) return true;
  if (!permissions || permissions.length === 0) return false;
  return required.every(permission => permissions.includes(permission));
}

/** Permissions the session is missing for a page (used by the access-denied notice). */
export function missingPermissionsFor(
  section: VendorSection,
  permissions: readonly string[] | null | undefined,
): string[] {
  const required = VENDOR_SECTION_PERMISSIONS[section] ?? [];
  return required.filter(permission => !permissions?.includes(permission));
}

/**
 * Same as `missingPermissionsFor`, plus the extra requirement of the addressed route: a bare
 * `#/customer-setup` creates a setup and needs `vendor.customers.manage` on top of the page read.
 */
export function missingPermissionsForRoute(
  route: VendorRoute,
  permissions: readonly string[] | null | undefined,
): string[] {
  const missing = missingPermissionsFor(route.section, permissions);
  if (route.section !== 'customerSetup' || route.setupId || route.customerId) return missing;
  if (!permissions?.includes(CUSTOMER_SETUP_CREATE_PERMISSION) &&
      !missing.includes(CUSTOMER_SETUP_CREATE_PERMISSION)) {
    missing.push(CUSTOMER_SETUP_CREATE_PERMISSION);
  }
  return missing;
}

/**
 * Section permission plus the target it addresses. An existing setup (`setupId` or `customerId`)
 * is readable with the read permission; the bare wizard creates one and needs `manage`.
 */
export function canOpenRoute(
  route: VendorRoute,
  permissions: readonly string[] | null | undefined,
): boolean {
  if (!canOpenSection(route.section, permissions)) return false;
  if (route.section !== 'customerSetup') return true;
  if (route.setupId || route.customerId) return true;
  return permissions?.includes(CUSTOMER_SETUP_CREATE_PERMISSION) ?? false;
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
