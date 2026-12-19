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
  isSafeOpaqueId,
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

describe('opaque id validation of customer deep links', () => {
  const validGuid = '8f14e45f-ceea-467f-abf5-fee6d90e1bb0';

  it('accepts a well-formed opaque id and keeps the addressed route intact', () => {
    expect(parseVendorHash(`#/customer-profile?customerId=${validGuid}`)).toEqual({
      section: 'customerProfile',
      customerId: validGuid,
      notFound: false,
    });
    expect(parseVendorHash(`#/customer-setup?setupId=${validGuid}&customerId=c-1`)).toEqual({
      section: 'customerSetup',
      setupId: validGuid,
      customerId: 'c-1',
      notFound: false,
    });
  });

  it('rejects an id longer than the allowed budget, not one exactly at it', () => {
    expect(parseVendorHash(`#/customer-profile?customerId=${'a'.repeat(129)}`)).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash(`#/customer-profile?customerId=${'a'.repeat(128)}`)).toEqual({
      section: 'customerProfile',
      customerId: 'a'.repeat(128),
      notFound: false,
    });
  });

  it('rejects an id carrying a control character or DEL', () => {
    // A control character inside the id (encoded or raw) is refused; the page is not opened.
    expect(parseVendorHash('#/customer-profile?customerId=customer%0A-1')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-setup?customerId=a%00b&setupId=s-1')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-setup?setupId=s\u007F-1')).toEqual({
      section: 'overview',
      notFound: true,
    });
  });

  it('rejects ids that carry URL-structural separators after decoding', () => {
    expect(parseVendorHash('#/customer-profile?customerId=..%2Fadmin')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-setup?customerId=a%2Fb')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-setup?customerId=a%23b&setupId=s-1')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-setup?customerId=a%5Cb')).toEqual({
      section: 'overview',
      notFound: true,
    });
  });

  it('keeps everything after the first question mark and refuses ids that smuggle one', () => {
    // The query is everything after the FIRST `?`: a later one belongs to the value, so the id
    // keeps its trailing garbage instead of losing `?bad` before validation ever runs.
    expect(parseVendorHash('#/customer-profile?customerId=c-1?bad')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-setup?setupId=s-1?bad&customerId=c-1')).toEqual({
      section: 'overview',
      notFound: true,
    });
    // The percent-encoded equivalent was already refused; it must stay refused.
    expect(parseVendorHash('#/customer-profile?customerId=c-1%3Fbad')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-setup?customerId=c-1&setupId=s-1%3Fbad')).toEqual({
      section: 'overview',
      notFound: true,
    });
  });

  it('keeps multi-parameter queries working in any parameter order', () => {
    const forward = parseVendorHash('#/customer-setup?customerId=c-1&setupId=s-1&returnTo=list');
    const reversed = parseVendorHash('#/customer-setup?returnTo=list&setupId=s-1&customerId=c-1');
    expect(forward).toEqual({
      section: 'customerSetup',
      customerId: 'c-1',
      setupId: 's-1',
      notFound: false,
    });
    expect(reversed).toEqual(forward);
    // The full query of a non-customer section keeps its meaning too.
    expect(parseVendorHash('#/customers?page=2&pageSize=50')).toEqual({
      section: 'customers',
      notFound: false,
    });
  });

  it('checks the decoded value for control characters before trimming', () => {
    // A newline or tab around an otherwise valid id must not be laundered away by trimming.
    expect(parseVendorHash('#/customer-profile?customerId=%0Ac-1')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-profile?customerId=c-1%0A')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-setup?setupId=%09s-1&customerId=c-1')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-setup?setupId=s-1%09&customerId=c-1')).toEqual({
      section: 'overview',
      notFound: true,
    });
    // A control-only id is unsafe input, not an absent one: it must not become the bare
    // "incomplete link" (which on the setup page would even flip the required permission).
    expect(parseVendorHash('#/customer-profile?customerId=%0A')).toEqual({
      section: 'overview',
      notFound: true,
    });
    expect(parseVendorHash('#/customer-setup?setupId=%09')).toEqual({
      section: 'overview',
      notFound: true,
    });
    // Ordinary spaces keep their previous meaning: blank stays the absent "incomplete link"…
    expect(parseVendorHash('#/customer-profile?customerId=%20%20')).toEqual({
      section: 'customerProfile',
      notFound: false,
    });
    // …and an id merely containing an ordinary space keeps today's meaning as well.
    expect(parseVendorHash('#/customer-profile?customerId=c%201')).toEqual({
      section: 'customerProfile',
      customerId: 'c 1',
      notFound: false,
    });
  });

  it('treats a malformed encoding as an invalid link instead of crashing', () => {
    // A truncated multibyte sequence decodes to U+FFFD, which never occurs in a real id.
    expect(parseVendorHash('#/customer-setup?customerId=%E0%A4%A')).toEqual({
      section: 'overview',
      notFound: true,
    });
    // A stray percent sign inside the decoded value is double-encoding noise.
    expect(parseVendorHash('#/customer-setup?setupId=s-1&customerId=a%25b')).toEqual({
      section: 'overview',
      notFound: true,
    });
    // A bare percent survives lenient decoding as literal text and is refused too.
    expect(parseVendorHash('#/customer-profile?customerId=%')).toEqual({
      section: 'overview',
      notFound: true,
    });
  });

  it('keeps every valid deep link of today parsing exactly as before', () => {
    expect(parseVendorHash('#/customer-profile?customerId=customer-1')).toEqual({
      section: 'customerProfile',
      customerId: 'customer-1',
      notFound: false,
    });
    expect(parseVendorHash('#/customer-setup?setupId=setup-1&customerId=customer-1')).toEqual({
      section: 'customerSetup',
      setupId: 'setup-1',
      customerId: 'customer-1',
      notFound: false,
    });
    // Ids stay scoped to the two pages that address a customer; other sections ignore them.
    expect(parseVendorHash('#/customers?customerId=customer-1')).toEqual({
      section: 'customers',
      notFound: false,
    });
    // A blank id keeps its existing "incomplete link" meaning (an absent target, not an unsafe one).
    expect(parseVendorHash('#/customer-profile?customerId=%20')).toEqual({
      section: 'customerProfile',
      notFound: false,
    });
  });

  it('draws the safe-id line without guessing an id format', () => {
    // Well-formed but unknown ids still reach the API; the server stays the resolution authority.
    expect(isSafeOpaqueId('totally-unknown-but-plain-id')).toBe(true);
    expect(isSafeOpaqueId(validGuid)).toBe(true);
    expect(isSafeOpaqueId(undefined)).toBe(false);
    expect(isSafeOpaqueId(null)).toBe(false);
    expect(isSafeOpaqueId('')).toBe(false);
    expect(isSafeOpaqueId('   ')).toBe(false);
    expect(isSafeOpaqueId('a'.repeat(129))).toBe(false);
    expect(isSafeOpaqueId('a\u0000b')).toBe(false);
    expect(isSafeOpaqueId('a\u001Fb')).toBe(false);
    expect(isSafeOpaqueId('a\u007Fb')).toBe(false);
    expect(isSafeOpaqueId('a/b')).toBe(false);
    expect(isSafeOpaqueId('a\\b')).toBe(false);
    expect(isSafeOpaqueId('a?b')).toBe(false);
    expect(isSafeOpaqueId('a#b')).toBe(false);
    expect(isSafeOpaqueId('a%b')).toBe(false);
    expect(isSafeOpaqueId('a\uFFFDb')).toBe(false);
    // The control-character check runs on the value as provided, before trimming.
    expect(isSafeOpaqueId('\nc-1')).toBe(false);
    expect(isSafeOpaqueId('c-1\n')).toBe(false);
    expect(isSafeOpaqueId('\tc-1')).toBe(false);
    expect(isSafeOpaqueId('\t')).toBe(false);
    expect(isSafeOpaqueId('\n')).toBe(false);
    // Ordinary surrounding spaces are still trimmed away, and an inner space stays usable.
    expect(isSafeOpaqueId(' c-1 ')).toBe(true);
    expect(isSafeOpaqueId('c 1')).toBe(true);
  });
});
