import { describe, expect, it } from 'vitest';
import {
  VENDOR_SECTION_PATHS,
  buildVendorHash,
  canOpenRoute,
  canOpenSection,
  isIncompleteTarget,
  isRecoveryFragment,
  parseVendorHash,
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

  it('gates the sections the sidebar already hides behind their permission', () => {
    expect(canOpenSection('sales', [])).toBe(false);
    expect(canOpenSection('sales', ['vendor.payments.read'])).toBe(true);
    expect(canOpenSection('customers', [])).toBe(true);
    // Reading an existing setup is a read; only starting a new one is a write.
    expect(canOpenSection('customerSetup', ['vendor.customers.read'])).toBe(true);
    expect(canOpenSection('customerSetup', [])).toBe(false);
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
    expect(canOpenRoute(parseVendorHash('#/customers'), [])).toBe(true);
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
