import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import App from './App';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  window.history.replaceState(null, '', '/');
});

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body, text: async () => JSON.stringify(body) };
}

describe('App grouped navigation & hash routing', () => {
  it('renders grouped sidebar, hides unauthorized groups, and highlights parent route on customer profile deep links', async () => {
    window.history.replaceState(null, '', '/#/customers/cust-42');
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(response({
          userName: 'reader-admin',
          totpEnabled: true,
          permissions: ['vendor.customers.read'],
        }));
      }
      if (url === '/api/vendor/customers/cust-42') {
        return Promise.resolve(response({
          id: 'cust-42', customerNumber: 'CUS-0042', legalName: 'شرکت مهر', displayName: 'مهر', status: 'Active', rowVersion: 'AQ==',
        }));
      }
      if (url === '/api/vendor/customers/cust-42/summary') {
        return Promise.resolve(response({
          customerId: 'cust-42', softwareStatus: 'Ready', profileCompleteness: 'Basic',
          missingProfileFields: [], nearestLicenseExpiryUtc: null, supportStatus: 'None', warnings: [], activeSetupId: null,
        }));
      }
      return Promise.resolve(response({}, 404));
    }));

    render(<App />);
    expect(await screen.findByRole('heading', { name: 'مهر' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'مشتریان تجاری' })).toHaveAttribute('aria-current', 'page');
    // Operations group has no permitted items and must stay hidden.
    expect(screen.queryByRole('button', { name: 'مالی و عملیات' })).not.toBeInTheDocument();
    expect(screen.getByText('مشتریان و راه‌اندازی', { selector: 'small span' })).toBeInTheDocument();
  });

  it('guards browser Back/Forward with unsaved-changes confirmation and never loops when staying', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(response({
          userName: 'vendor-admin',
          totpEnabled: true,
          permissions: ['vendor.customers.read', 'vendor.customers.manage'],
        }));
      }
      return Promise.resolve(response({}, 404));
    }));

    render(<App />);
    fireEvent.click(await screen.findByRole('button', { name: 'راه‌اندازی مشتری جدید' }));
    const nameField = await screen.findByLabelText('نام حقوقی');
    fireEvent.change(nameField, { target: { value: 'شرکت در حال ثبت' } });

    expect(window.location.hash).toBe('#/customer-setup');
    act(() => {
      window.location.hash = '#/customers';
      window.dispatchEvent(new Event('hashchange'));
    });

    expect(await screen.findByRole('dialog')).toHaveTextContent('تغییرات ذخیره‌نشده');
    fireEvent.click(screen.getByRole('button', { name: 'ماندن و بررسی' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(window.location.hash).toBe('#/customer-setup');
    expect(screen.getByLabelText('نام حقوقی')).toHaveValue('شرکت در حال ثبت');

    // A second Back/Forward attempt must still trigger the guard cleanly (no stuck suppress flag).
    act(() => {
      window.location.hash = '#/customers';
      window.dispatchEvent(new Event('hashchange'));
    });
    expect(await screen.findByRole('dialog')).toHaveTextContent('تغییرات ذخیره‌نشده');
  });

  it('redirects an unauthorized deep link back to overview', async () => {
    window.history.replaceState(null, '', '/#/sales');
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions: ['vendor.customers.read'] }));
      }
      return Promise.resolve(response({}, 404));
    }));

    render(<App />);
    expect(await screen.findByText('دسترسی به مسیر درخواست‌شده برای حساب شما فعال نیست.')).toBeInTheDocument();
    expect(window.location.hash).toBe('#/');
  });
});
