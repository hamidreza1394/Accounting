import { describe, expect, it } from 'vitest';
import {
  VENDOR_NAV_GROUPS,
  canOpenVendorRoute,
  canShowInSidebar,
  formatVendorHash,
  parseVendorHash,
  routeGroupLabel,
  sidebarHighlightFor,
} from './vendorRoutes';

describe('vendorRoutes', () => {
  it('parses valid hash routes including customer profile and setup query parameters', () => {
    expect(parseVendorHash('#/')).toEqual({ route: 'overview', target: {} });
    expect(parseVendorHash('#/customers')).toEqual({ route: 'customers', target: {} });
    expect(parseVendorHash('#/customers/cust-42')).toEqual({ route: 'customerProfile', target: { customerId: 'cust-42' } });
    expect(parseVendorHash('#/customer-setup?setupId=setup-7&customerId=cust-42')).toEqual({
      route: 'customerSetup',
      target: { setupId: 'setup-7', customerId: 'cust-42' },
    });
    expect(parseVendorHash('#/security-ops/')).toEqual({ route: 'securityOps', target: {} });
  });

  it('ignores non-route recovery fragments and rejects unsafe identifiers', () => {
    expect(parseVendorHash('#recovery=reset&uid=u1&token=t1')).toBeNull();
    expect(parseVendorHash('#/unknown-page')).toBeNull();
    expect(parseVendorHash('#/customers/%2Fbad')).toBeNull();
    expect(parseVendorHash('#/customers/a/b')).toBeNull();
    expect(parseVendorHash('#/customer-setup?setupId=ok-1&customerId=bad/id')).toEqual({
      route: 'customerSetup',
      target: { setupId: 'ok-1' },
    });
  });

  it('formats canonical hash URLs cleanly and highlights parent route for profiles', () => {
    expect(formatVendorHash('overview')).toBe('#/');
    expect(formatVendorHash('customerProfile', { customerId: 'cust 1' })).toBe('#/customers/cust%201');
    expect(formatVendorHash('customerSetup', { setupId: 's-1', customerId: 'c-1' })).toBe('#/customer-setup?setupId=s-1&customerId=c-1');
    expect(sidebarHighlightFor('customerProfile')).toBe('customers');
    expect(routeGroupLabel('approvals')).toBe('مالی و عملیات');
    expect(VENDOR_NAV_GROUPS.flatMap(g => g.routes)).not.toContain('customerProfile');
  });

  it('enforces permission-aware sidebar visibility while permitting read-only setup deep links', () => {
    expect(canShowInSidebar('customers', undefined)).toBe(true);
    expect(canShowInSidebar('sales', undefined)).toBe(false);
    expect(canShowInSidebar('sales', ['vendor.payments.read'])).toBe(true);
    expect(canShowInSidebar('customerSetup', ['vendor.customers.read'])).toBe(false);
    expect(canOpenVendorRoute('customerSetup', ['vendor.customers.read'], { setupId: 's-1' })).toBe(true);
    expect(canOpenVendorRoute('customerProfile', ['vendor.customers.read'], {})).toBe(false);
    expect(canOpenVendorRoute('customerProfile', ['vendor.customers.read'], { customerId: 'c-1' })).toBe(true);
  });
});
