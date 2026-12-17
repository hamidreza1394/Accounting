import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import App from './App';

// A parked browser transition must be armed once. Re-arming it on every render re-registers the
// pending action forever and React reports "Maximum update depth exceeded"; this file keeps the real
// pages mounted so the render graph of the shell is the production one.
function response(body: unknown) {
  return { ok: true, status: 200, json: async () => body, text: async () => JSON.stringify(body) };
}

function page(items: Record<string, unknown>[]) {
  return { items, page: 1, pageSize: 25, totalCount: items.length, totalPages: items.length ? 1 : 0, hasPreviousPage: false, hasNextPage: false };
}

const CUSTOMER = {
  id: 'customer-1', customerNumber: 'C-001', legalName: 'شرکت نمونه', displayName: 'نمونه',
  status: 'Active', rowVersion: 'AQIDBAUGBwg=', createdAtUtc: '2026-01-01T00:00:00Z',
};

beforeEach(() => { window.history.replaceState(null, '', '/'); });
afterEach(() => { cleanup(); window.history.replaceState(null, '', '/'); vi.restoreAllMocks(); });

describe('Browser navigation guard stability', () => {
  it('arms the parked transition once instead of on every render', async () => {
    const errors: string[] = [];
    vi.spyOn(console, 'error').mockImplementation((...args: unknown[]) => {
      errors.push(args.map(arg => String(arg)).join(' '));
    });
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions: ['vendor.customers.read', 'vendor.customers.manage'] }));
      }
      if (url.startsWith('/api/vendor/customers/')) return Promise.resolve(response(page([CUSTOMER])));
      return Promise.resolve(response({}));
    }));
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    fireEvent.click(await screen.findByRole('button', { name: 'ثبت مشتری' }));
    fireEvent.change(await screen.findByLabelText('نام حقوقی'), { target: { value: 'شرکت در حال ویرایش' } });

    window.history.back();
    await screen.findByRole('dialog', { name: 'تغییرات ذخیره‌نشده' });
    await new Promise(resolve => setTimeout(resolve, 800));

    expect(errors.filter(message => message.includes('Maximum update depth exceeded'))).toEqual([]);
    // One prompt for one transition, not a stack of them.
    expect(screen.getAllByRole('dialog', { name: 'تغییرات ذخیره‌نشده' })).toHaveLength(1);
    // The address bar is already at the requested entry; the page stays until the operator answers.
    expect(window.location.hash).toBe('');
  });
});
