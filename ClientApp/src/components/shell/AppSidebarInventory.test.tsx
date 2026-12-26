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

async function openInventory(canAccess: (permission: Permission) => boolean, path = '/') {
  window.history.pushState({}, '', `/app${path}`);
  const user = userEvent.setup();
  render(
    <RouterProvider routes={[]}>
      <AppSidebar access={installationAdmin} canAccess={canAccess} onRetryPermissions={vi.fn()} onNavigate={vi.fn()} mobileOpen={false} />
    </RouterProvider>,
  );
  await user.click(screen.getByRole('button', { name: 'انبار و حسابداری انبار' }));
  await user.click(screen.getByRole('button', { name: 'اطلاعات پایه' }));
  await user.click(screen.getByRole('button', { name: 'فهرست‌ها' }));
  return user;
}

describe('AppSidebar inventory menu', () => {
  it('nests the lists under the base information, beside the definition forms', async () => {
    const user = await openInventory(() => true);
    const base = screen.getByRole('button', { name: 'اطلاعات پایه' });
    const lists = screen.getByRole('button', { name: 'فهرست‌ها' });
    expect(screen.getByRole('link', { name: 'مرکز نگهداری کالا' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'معرفی مرکز نگهداری کالا' })).toBeInTheDocument();
    await user.click(lists);
    expect(screen.queryByRole('link', { name: 'مرکز نگهداری کالا' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'معرفی مرکز نگهداری کالا' })).toBeInTheDocument();
    await user.click(base);
    expect(screen.queryByRole('button', { name: 'فهرست‌ها' })).not.toBeInTheDocument();
  });

  it('hides the definition form from a user who may only view', async () => {
    await openInventory((permission) => permission === 'inventory.storage-centers.view');
    expect(screen.getByRole('link', { name: 'مرکز نگهداری کالا' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'معرفی مرکز نگهداری کالا' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'تعریف بخش‌ها' })).toBeInTheDocument();
  });

  it('highlights only the definition form, not the list its address lives under', async () => {
    await openInventory(() => true, '/inventory/storage-centers/new');
    expect(screen.getByRole('link', { name: 'معرفی مرکز نگهداری کالا' })).toHaveAttribute('aria-current', 'page');
    expect(screen.getByRole('link', { name: 'مرکز نگهداری کالا' })).not.toHaveAttribute('aria-current');
  });
});
