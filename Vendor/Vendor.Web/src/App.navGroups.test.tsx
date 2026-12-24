import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import App from './App';

/**
 * The sidebar is a projection of the server permission claims. These tests pin the two rules that
 * matter for security and usability:
 *  1. a group is rendered only when at least one of its pages is openable, and
 *  2. a page whose read permission is missing is never rendered, even by a deep link.
 */

const ALL_PERMISSIONS = [
  'vendor.customers.read',
  'vendor.customers.manage',
  'vendor.installations.read',
  'vendor.installations.manage',
  'vendor.contracts.read',
  'vendor.contracts.manage',
  'vendor.licenses.read',
  'vendor.licenses.manage',
  'vendor.licenses.issue',
  'vendor.payments.read',
  'vendor.approvals.read',
  'vendor.operational-commands.read',
  'vendor.administrators.manage',
  'vendor.audit.read',
];

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body, text: async () => JSON.stringify(body) };
}

function installApi(permissions: string[] = ALL_PERMISSIONS) {
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url === '/api/auth/me') {
      return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions }));
    }
    if (url.startsWith('/api/vendor/customers/')) {
      return Promise.resolve(response({
        items: [], page: 1, pageSize: 25, totalCount: 0, totalPages: 0,
        hasPreviousPage: false, hasNextPage: false,
      }));
    }
    return Promise.resolve(response({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

async function sidebar() {
  return screen.findByRole('navigation', { name: 'منوی اصلی' });
}

// The one-form install is a lazy chunk whose date-picker dependencies (react-day-picker,
// date-fns-jalali) take seconds to compile in vite-node, longer than the 5 s query budget on a
// loaded CI runner. Compile it once up front, so the route check below measures the redirect and
// the render, not the compiler.
beforeAll(async () => {
  await import('./QuickInstall');
});

beforeEach(() => {
  window.history.replaceState(null, '', '/');
});

afterEach(() => {
  cleanup();
  window.history.replaceState(null, '', '/');
});

describe('Vendor sidebar groups', () => {
  it('renders the seven functional groups for a fully privileged operator', async () => {
    installApi();
    render(<App />);

    const nav = await sidebar();
    for (const label of [
      'نمای کلی',
      'مشتریان و راه‌اندازی',
      'نصب و مجوزها',
      'قرارداد و مالی',
      'عملیات',
      'کاربران و دسترسی',
      'ممیزی و پایداری',
    ]) {
      // Each group is an accessible region of the menu.
      expect(within(nav).getByRole('group', { name: label })).toBeInTheDocument();
    }
  });

  it('removes a group that has no permitted page instead of showing it disabled', async () => {
    installApi(['vendor.customers.read']);
    render(<App />);

    const nav = await sidebar();
    expect(within(nav).getByText('مشتریان و راه‌اندازی')).toBeInTheDocument();
    expect(within(nav).queryByText('نصب و مجوزها')).not.toBeInTheDocument();
    expect(within(nav).queryByText('قرارداد و مالی')).not.toBeInTheDocument();
    expect(within(nav).queryByText('ممیزی و پایداری')).not.toBeInTheDocument();
    expect(within(nav).queryByRole('button', { name: 'نصب‌ها' })).not.toBeInTheDocument();
    // The setup entry opens the bare route, which creates a setup: read alone must not offer it.
    expect(within(nav).queryByRole('button', { name: 'راه‌اندازی مشتری جدید' })).not.toBeInTheDocument();
    // The operator's own security page is not permission-gated by the server.
    expect(within(nav).getByRole('button', { name: 'امنیت و احراز هویت' })).toBeInTheDocument();
  });

  it('keeps only the self-service pages for a session without any Vendor claim', async () => {
    installApi([]);
    render(<App />);

    const nav = await sidebar();
    expect(within(nav).getByRole('button', { name: 'نمای کلی' })).toBeInTheDocument();
    expect(within(nav).getByRole('button', { name: 'امنیت و احراز هویت' })).toBeInTheDocument();
    expect(within(nav).getAllByRole('button')).toHaveLength(2);
    expect(within(nav).queryByText('مشتریان و راه‌اندازی')).not.toBeInTheDocument();
  });

  it('opens the operator security page without administrator-management permission', async () => {
    installApi(['vendor.customers.read']);
    render(<App />);

    fireEvent.click(within(await sidebar()).getByRole('button', { name: 'امنیت و احراز هویت' }));
    expect(window.location.hash).toBe('#/security');
    expect(screen.queryByRole('heading', { name: 'دسترسی به این صفحه مجاز نیست' })).not.toBeInTheDocument();
  });

  it('refuses a permission-gated deep link and names the missing permission', async () => {
    installApi(['vendor.customers.read']);
    window.history.replaceState(null, '', '/#/security-ops');
    render(<App />);

    expect(await screen.findByRole('heading', { name: 'دسترسی به این صفحه مجاز نیست' })).toBeInTheDocument();
    expect(screen.getByText('vendor.audit.read')).toBeInTheDocument();
  });

  it('highlights the customers menu item while a customer profile is open', async () => {
    installApi();
    window.history.replaceState(null, '', '/#/customer-profile?customerId=customer-1');
    render(<App />);

    const nav = await sidebar();
    expect(within(nav).getByRole('button', { name: 'مشتریان تجاری' })).toHaveAttribute('aria-current', 'page');
  });

  it('navigates with the group model without losing the URL contract', async () => {
    installApi();
    render(<App />);

    const nav = await sidebar();
    fireEvent.click(within(nav).getByRole('button', { name: 'نصب سریع' }));
    expect(window.location.hash).toBe('#/quick-install');
    expect(within(await sidebar()).getByRole('button', { name: 'نصب سریع' }))
      .toHaveAttribute('aria-current', 'page');
  });

  it('serves a new customer setup with the one-form install and offers it once in the menu', async () => {
    installApi([
      'vendor.customers.read', 'vendor.customers.manage', 'vendor.installations.read',
      'vendor.installations.manage', 'vendor.licenses.read', 'vendor.licenses.manage', 'vendor.licenses.issue',
    ]);
    window.history.replaceState(null, '', '/#/customer-setup');
    render(<App />);

    expect(await screen.findByRole('form', { name: 'نصب سریع' })).toBeInTheDocument();
    expect(window.location.hash).toBe('#/quick-install');
    const nav = await sidebar();
    expect(within(nav).queryByRole('button', { name: 'راه‌اندازی مشتری جدید' })).not.toBeInTheDocument();
    expect(within(nav).getByRole('button', { name: 'نصب سریع' })).toHaveAttribute('aria-current', 'page');
  });
});
