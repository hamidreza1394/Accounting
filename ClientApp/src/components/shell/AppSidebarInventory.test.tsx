import { describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RouterProvider } from '@/lib/router';
import type { AccessSnapshot, Permission } from '@/lib/permissions';
import { AppSidebar } from './AppSidebar';

const allModules = ['finance', 'sales', 'inventory', 'treasury', 'TRADE_IMPORT'];

const installationAdmin: AccessSnapshot = {
  status: 'ready',
  isInstallationAdministrator: true,
  companyId: 'company-1',
  companyCodes: [],
  enabledModules: allModules,
};

/** Only opens the group; every fold below it starts closed until the test clicks it. */
async function openInventory(canAccess: (permission: Permission) => boolean, path = '/') {
  window.history.pushState({}, '', `/app${path}`);
  const user = userEvent.setup();
  render(
    <RouterProvider routes={[]}>
      <AppSidebar access={installationAdmin} canAccess={canAccess} onRetryPermissions={vi.fn()} onNavigate={vi.fn()} mobileOpen={false} />
    </RouterProvider>,
  );
  await user.click(screen.getByRole('button', { name: 'انبار و حسابداری انبار' }));
  return user;
}

/** Opens the base-information section flyout, then the lists flyout inside it. */
async function openBaseLists(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole('button', { name: 'اطلاعات پایه' }));
  await user.click(screen.getByRole('button', { name: 'فهرست‌ها' }));
}

describe('AppSidebar inventory menu', () => {
  it('opens the base information, then the lists, only when each is selected', async () => {
    const user = await openInventory(() => true);
    // Every fold starts closed; only an explicit click opens it (flyout design D-173).
    const base = screen.getByRole('button', { name: 'اطلاعات پایه' });
    expect(base).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('button', { name: 'فهرست‌ها' })).not.toBeInTheDocument();

    await user.click(base);
    const lists = screen.getByRole('button', { name: 'فهرست‌ها' });
    expect(lists).toHaveAttribute('aria-expanded', 'false');
    // The definition forms sit beside the folded lists inside the section flyout.
    expect(screen.getByRole('link', { name: 'معرفی مرکز نگهداری کالا' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'مرکز نگهداری کالا' })).not.toBeInTheDocument();

    await user.click(lists);
    expect(screen.getByRole('link', { name: 'مرکز نگهداری کالا' })).toBeInTheDocument();
    expect(lists.compareDocumentPosition(screen.getByRole('link', { name: 'معرفی مرکز نگهداری کالا' })) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();

    await user.click(base);
    expect(screen.queryByRole('button', { name: 'فهرست‌ها' })).not.toBeInTheDocument();
  });

  it('hides the definition form from a user who may only view', async () => {
    const user = await openInventory((permission) => permission === 'inventory.storage-centers.view');
    await openBaseLists(user);
    expect(screen.getByRole('link', { name: 'مرکز نگهداری کالا' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'معرفی مرکز نگهداری کالا' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'تعریف بخش‌ها' })).toBeInTheDocument();
  });

  it('highlights only the definition form, not the list its address lives under', async () => {
    const user = await openInventory(() => true, '/inventory/storage-centers/new');
    await openBaseLists(user);
    expect(screen.getByRole('link', { name: 'معرفی مرکز نگهداری کالا' })).toHaveAttribute('aria-current', 'page');
    expect(screen.getByRole('link', { name: 'مرکز نگهداری کالا' })).not.toHaveAttribute('aria-current');
  });
});
