import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import App from './App';

/**
 * The mobile drawer is a modal surface of the shell. These tests pin its keyboard contract:
 * Escape closes an open drawer, a closed drawer ignores Escape entirely, a dialog opened on top of
 * the drawer (not just the unsaved-changes prompt) owns the first Escape while the drawer stays
 * open underneath, and the keydown listener does not survive the shell's unmount. Desktop
 * behaviour and navigation stay untouched.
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

function sidebarAside(): HTMLElement {
  const aside = document.getElementById('vendor-sidebar');
  if (!aside) throw new Error('the vendor sidebar did not render');
  return aside;
}

/** The drawer is open when the sidebar carries its open state and the scrim is rendered. */
function isDrawerOpen(): boolean {
  return (
    sidebarAside().classList.contains('sidebar-open') &&
    document.querySelector('.scrim') !== null
  );
}

beforeEach(() => {
  window.history.replaceState(null, '', '/');
});

afterEach(() => {
  cleanup();
  window.history.replaceState(null, '', '/');
});

describe('mobile drawer Escape handling', () => {
  it('closes the open drawer on Escape without navigating', async () => {
    installApi();
    render(<App />);
    await screen.findByRole('navigation', { name: 'منوی اصلی' });
    expect(isDrawerOpen()).toBe(false);

    fireEvent.click(screen.getByRole('button', { name: 'باز کردن منو' }));
    expect(isDrawerOpen()).toBe(true);

    fireEvent.keyDown(window, { key: 'Escape' });
    await waitFor(() => expect(isDrawerOpen()).toBe(false));
    // Closing the drawer is not navigation: the address stays where it was.
    expect(window.location.hash).toBe('');
  });

  it('returns focus to the menu opener when Escape closes a focused drawer', async () => {
    installApi();
    render(<App />);
    await screen.findByRole('navigation', { name: 'منوی اصلی' });

    const opener = screen.getByRole('button', { name: 'باز کردن منو' });
    fireEvent.click(opener);
    const sidebar = sidebarAside();
    const navigationButton = screen.getByRole('button', { name: 'مشتریان تجاری' });
    navigationButton.focus();
    expect(sidebar.contains(document.activeElement)).toBe(true);

    fireEvent.keyDown(window, { key: 'Escape' });
    await waitFor(() => expect(isDrawerOpen()).toBe(false));
    expect(document.activeElement).toBe(opener);
  });

  it('leaves a closed drawer and the current page untouched on Escape', async () => {
    installApi();
    render(<App />);
    await screen.findByRole('navigation', { name: 'منوی اصلی' });
    expect(isDrawerOpen()).toBe(false);

    expect(() => fireEvent.keyDown(window, { key: 'Escape' })).not.toThrow();
    expect(() => fireEvent.keyDown(window, { key: 'Escape' })).not.toThrow();
    expect(isDrawerOpen()).toBe(false);
    expect(window.location.hash).toBe('');
    // Repeated Escape never opened, closed anything else or moved the page away from the overview.
    expect(screen.queryByRole('heading', { name: 'صفحه یافت نشد' })).not.toBeInTheDocument();
  });

  it('removes the keydown listener when the shell unmounts', async () => {
    installApi();
    const { unmount } = render(<App />);
    await screen.findByRole('navigation', { name: 'منوی اصلی' });

    fireEvent.click(screen.getByRole('button', { name: 'باز کردن منو' }));
    expect(isDrawerOpen()).toBe(true);

    const removeSpy = vi.spyOn(window, 'removeEventListener');
    unmount();
    // The drawer effect is the only window keydown subscriber in this scenario (no dialog is
    // open), so its cleanup must have run on unmount.
    expect(removeSpy).toHaveBeenCalledWith('keydown', expect.any(Function));
    removeSpy.mockRestore();

    // A stale listener would keep firing after the shell is gone; dispatching Escape must not
    // reach anything or throw.
    expect(() => fireEvent.keyDown(window, { key: 'Escape' })).not.toThrow();
    expect(document.getElementById('vendor-sidebar')).toBeNull();
  });

  it('lets a dialog opened from the drawer own Escape; the drawer closes only on the next one', async () => {
    installApi();
    render(<App />);
    await screen.findByRole('navigation', { name: 'منوی اصلی' });

    // A wizard form holding unsaved edits arms the navigation guard.
    fireEvent.click(screen.getByRole('button', { name: 'راه‌اندازی مشتری جدید' }));
    const legalName = await screen.findByLabelText('نام حقوقی');
    fireEvent.change(legalName, { target: { value: 'شرکت نمونه' } });

    // Drawer open, then another destination picked from inside it: the guard dialog opens on top
    // while the drawer underneath stays open.
    fireEvent.click(screen.getByRole('button', { name: 'باز کردن منو' }));
    expect(isDrawerOpen()).toBe(true);
    const securityButton = screen.getByRole('button', { name: 'امنیت و احراز هویت' });
    securityButton.focus();
    fireEvent.click(securityButton);
    await screen.findByRole('dialog', { name: 'تغییرات ذخیره‌نشده' });
    expect(isDrawerOpen()).toBe(true);

    // First Escape belongs to the dialog: it cancels, focus returns to the nav item that opened
    // it, and the drawer underneath stays open.
    fireEvent.keyDown(window, { key: 'Escape' });
    await waitFor(() =>
      expect(screen.queryByRole('dialog', { name: 'تغییرات ذخیره‌نشده' })).not.toBeInTheDocument());
    expect(isDrawerOpen()).toBe(true);
    expect(securityButton).toHaveFocus();

    // The second Escape, with no dialog left to claim the key, closes the drawer.
    fireEvent.keyDown(window, { key: 'Escape' });
    await waitFor(() => expect(isDrawerOpen()).toBe(false));

    // No Escape ever confirmed the navigation: the wizard form and its unsaved value are intact.
    expect(window.location.hash).toBe('#/customer-setup');
    expect(screen.getByLabelText('نام حقوقی')).toHaveValue('شرکت نمونه');
  });
});
