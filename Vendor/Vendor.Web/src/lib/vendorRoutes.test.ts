import { describe, expect, it } from 'vitest';
import {
  VENDOR_NAV_GROUPS,
  VENDOR_PERMISSIONS,
  VENDOR_SECTION_PATHS,
  VENDOR_SECTION_PERMISSIONS,
  activeSidebarSection,
  buildVendorHash,
  canOpenRoute,
  canOpenSection,
  canOpenSidebarDestination,
  isIncompleteTarget,
  isRecoveryFragment,
  missingPermissionsFor,
  missingPermissionsForRoute,
  parseVendorHash,
  visibleNavGroups,
  type VendorSection,
} from './vendorRoutes';

describe('vendor route table', () => {
  it('parses every section path back to its section', () => {
    for (const [section, path] of Object.entries(VENDOR_SECTION_PATHS) as [VendorSection, string][]) {
      expect(parseVendorHash(`#${path}`)).toEqual({ section, notFound: false });
      expect(parseVendorHash(`#${path}`).section).toBe(section);
    }
  });

  it('treats an empty hash and the root path as the overview', () => {
    expect(parseVendorHash('')).toEqual({ section: 'overview', notFound: false });
    expect(parseVendorHash('#')).toEqual({ section: 'overview', notFound: false });
    expect(parseVendorHash('#/')).toEqual({ section: 'overview', notFound: false });
  });

  it('accepts a trailing slash as the same page', () => {
    expect(parseVendorHash('#/installations/')).toEqual({ section: 'installations', notFound: false });
  });

  it('reports unknown paths instead of silently rendering the overview', () => {
    expect(parseVendorHash('#/no-such-page')).toEqual({ section: 'overview', notFound: true });
    expect(parseVendorHash('#/customers/extra')).toEqual({ section: 'overview', notFound: true });
  });

  it('keeps opaque ids only on the customer profile and setup pages', () => {
    expect(parseVendorHash('#/customer-profile?customerId=c-1')).toEqual({
      section: 'customerProfile',
      customerId: 'c-1',
      notFound: false,
    });
    expect(parseVendorHash('#/customer-setup?setupId=s-1&customerId=c-1')).toEqual({
      section: 'customerSetup',
      setupId: 's-1',
      customerId: 'c-1',
      notFound: false,
    });
    expect(parseVendorHash('#/customers?customerId=c-1')).toEqual({
      section: 'customers',
      notFound: false,
    });
  });

  it('round-trips every section through build and parse', () => {
    for (const section of Object.keys(VENDOR_SECTION_PATHS) as VendorSection[]) {
      const hash = buildVendorHash(section);
      expect(hash.startsWith('#/')).toBe(true);
      expect(parseVendorHash(hash).section).toBe(section);
    }
  });

  it('gates every page behind the read permission of the endpoint it loads', () => {
    expect(canOpenSection('sales', [])).toBe(false);
    expect(canOpenSection('sales', ['vendor.payments.read'])).toBe(true);

    // A previously ungated business page is not public either: the list endpoint requires read.
    expect(canOpenSection('customers', [])).toBe(false);
    expect(canOpenSection('customers', ['vendor.customers.read'])).toBe(true);
    expect(canOpenSection('installations', ['vendor.installations.read'])).toBe(true);
    expect(canOpenSection('installations', [])).toBe(false);
    expect(canOpenSection('licenses', ['vendor.licenses.read'])).toBe(true);
    expect(canOpenSection('contracts', ['vendor.contracts.read'])).toBe(true);

    // The audit page follows /api/admin/audit; the security center is self-service
    // (/api/auth/* for the operator's own authenticators, passkeys, sessions and password) and
    // gates its administrator panels inside the page with vendor.administrators.manage.
    expect(canOpenSection('security', [])).toBe(true);
    expect(canOpenSection('security', ['vendor.audit.read'])).toBe(true);
    expect(canOpenSection('securityOps', [])).toBe(false);
    expect(canOpenSection('securityOps', ['vendor.audit.read'])).toBe(true);

    // Reading an existing setup is a read; only starting a new one is a write.
    expect(canOpenSection('customerSetup', ['vendor.customers.read'])).toBe(true);
    expect(canOpenSection('customerSetup', [])).toBe(false);
  });

  it('never treats a missing permission list as an open door', () => {
    expect(canOpenSection('customers', undefined)).toBe(false);
    expect(canOpenSection('customers', null)).toBe(false);
    expect(canOpenRoute(parseVendorHash('#/customers'), undefined)).toBe(false);
    // The overview and the operator's own security page need no Vendor claim: they stay reachable
    // for an authenticated session without claims, and nothing else does.
    expect(canOpenSection('overview', [])).toBe(true);
    expect(visibleNavGroups(undefined).map(view => view.group.id)).toEqual(['overview', 'access']);
  });

  it('requires a permission for every data page; only the self-service pages stay open', () => {
    const selfService: VendorSection[] = ['overview', 'security'];
    for (const section of Object.keys(VENDOR_SECTION_PERMISSIONS) as VendorSection[]) {
      const required = VENDOR_SECTION_PERMISSIONS[section];
      expect(Array.isArray(required)).toBe(true);
      if (selfService.includes(section)) {
        expect(required).toHaveLength(0);
      } else {
        expect(required.length).toBeGreaterThan(0);
      }
    }
  });

  it('models the sidebar as seven functional groups and drops the empty ones', () => {
    expect(VENDOR_NAV_GROUPS).toHaveLength(7);
    const ids = VENDOR_NAV_GROUPS.map(group => group.id);
    expect(new Set(ids).size).toBe(7);

    const all = Object.values(VENDOR_PERMISSIONS);
    const full = visibleNavGroups(all);
    expect(full).toHaveLength(7);
    // Every sidebar destination appears exactly once across the groups.
    const sections = full.flatMap(view => view.sections);
    expect(new Set(sections).size).toBe(sections.length);

    // A customer operator sees the overview, the customer group and the self-service security
    // group; nothing else is offered.
    const customerOnly = visibleNavGroups([
      'vendor.customers.read',
      'vendor.customers.manage',
    ]);
    expect(customerOnly.map(view => view.group.id)).toEqual(['overview', 'customerCare', 'access']);

    // Licences without a customer read permission: the group is gone, not half-rendered.
    const licenceOnly = visibleNavGroups(['vendor.licenses.read']);
    expect(licenceOnly.map(view => view.group.id)).toEqual(['overview', 'software', 'access']);
    expect(licenceOnly[1]!.sections).toEqual(['licenses']);
  });

  it('offers the setup entry only to a session that may create a setup', () => {
    // The sidebar item opens the bare route, which POSTs a new setup and needs manage.
    expect(canOpenSidebarDestination('customerSetup', ['vendor.customers.read'])).toBe(false);
    expect(canOpenSidebarDestination('customerSetup', ['vendor.customers.read', 'vendor.customers.manage'])).toBe(true);

    const reader = visibleNavGroups(['vendor.customers.read']);
    expect(reader.flatMap(view => view.sections)).not.toContain('customerSetup');
    // Reading an existing setup through a URL stays allowed.
    expect(canOpenRoute(parseVendorHash('#/customer-setup?setupId=setup-1'), ['vendor.customers.read'])).toBe(true);
  });

  it('names the extra permission the bare setup route needs', () => {
    expect(missingPermissionsForRoute(parseVendorHash('#/customer-setup'), ['vendor.customers.read']))
      .toEqual(['vendor.customers.manage']);
    expect(missingPermissionsForRoute(
      parseVendorHash('#/customer-setup'),
      ['vendor.customers.read', 'vendor.customers.manage'],
    )).toEqual([]);
    expect(missingPermissionsForRoute(parseVendorHash('#/customer-setup?setupId=s-1'), ['vendor.customers.read']))
      .toEqual([]);
    expect(missingPermissionsForRoute(parseVendorHash('#/sales'), []))
      .toEqual(['vendor.payments.read']);
  });

  it('highlights the parent list while a customer detail page is open', () => {
    expect(activeSidebarSection('customerProfile')).toBe('customers');
    expect(activeSidebarSection('customers')).toBe('customers');
    expect(activeSidebarSection('securityOps')).toBe('securityOps');
  });

  it('reports exactly the permissions a session is missing for a page', () => {
    expect(missingPermissionsFor('sales', [])).toEqual(['vendor.payments.read']);
    expect(missingPermissionsFor('sales', ['vendor.payments.read'])).toEqual([]);
    expect(missingPermissionsFor('overview', [])).toEqual([]);
  });

  it('opens an existing setup read-only but requires manage to start a new one', () => {
    const reader = ['vendor.customers.read'];
    const manager = ['vendor.customers.read', 'vendor.customers.manage'];

    expect(canOpenRoute(parseVendorHash('#/customer-setup'), reader)).toBe(false);
    expect(canOpenRoute(parseVendorHash('#/customer-setup'), manager)).toBe(true);

    // Existing setups stay readable (the setup GET endpoint requires exactly read).
    expect(canOpenRoute(parseVendorHash('#/customer-setup?setupId=setup-1'), reader)).toBe(true);
    expect(canOpenRoute(parseVendorHash('#/customer-setup?customerId=customer-1'), reader)).toBe(true);
    expect(canOpenRoute(parseVendorHash('#/customer-setup?setupId=setup-1'), manager)).toBe(true);

    // A session without read may not even look at a setup it names.
    expect(canOpenRoute(parseVendorHash('#/customer-setup?setupId=setup-1'), [])).toBe(false);
    // Other sections keep their own rule.
    expect(canOpenRoute(parseVendorHash('#/approvals'), reader)).toBe(false);
    expect(canOpenRoute(parseVendorHash('#/customers'), [])).toBe(false);
    expect(canOpenRoute(parseVendorHash('#/customers'), reader)).toBe(true);
  });

  it('flags a profile link that addresses no customer', () => {
    expect(isIncompleteTarget(parseVendorHash('#/customer-profile'))).toBe(true);
    expect(isIncompleteTarget(parseVendorHash('#/customer-profile?customerId=c-1'))).toBe(false);
    expect(isIncompleteTarget(parseVendorHash('#/customer-setup'))).toBe(false);
  });

  it('recognises the password-recovery fragment as a non-route', () => {
    expect(isRecoveryFragment('#recovery=reset&uid=u&token=t')).toBe(true);
    expect(isRecoveryFragment('#/customers')).toBe(false);
  });
});
