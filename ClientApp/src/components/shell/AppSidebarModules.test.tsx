import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { can, type AccessSnapshot, type Permission } from '@/lib/permissions';
import { RouterProvider, RouteView, type Route } from '@/lib/router';
import { TradeAccessContext, createTradeAccess } from '@/features/trade/access/TradeAccess';
import { appRoutes } from '../AppRoutes';
import { AppSidebar } from './AppSidebar';

const access = (enabledModules: readonly string[] | null | undefined, over: Partial<AccessSnapshot> = {}): AccessSnapshot => ({
  status: 'ready',
  isInstallationAdministrator: true,
  companyId: 'company-1',
  companyCodes: [],
  ...(enabledModules === undefined ? {} : { enabledModules }),
  ...over,
});

function setup(snapshot: AccessSnapshot, trade = createTradeAccess({ status: 'ready', accessMode: 'ReadWrite', permissions: ['trade.form.party.view'] })) {
  return render(
    <TradeAccessContext.Provider value={trade}>
      <RouterProvider routes={[]}>
        <AppSidebar
          access={snapshot}
          canAccess={(permission: Permission) => can(snapshot, permission)}
          onRetryPermissions={vi.fn()}
          onNavigate={vi.fn()}
          mobileOpen={false}
        />
      </RouterProvider>
    </TradeAccessContext.Provider>,
  );
}

const group = (name: string) => screen.queryByRole('button', { name });

beforeEach(() => window.history.pushState(null, '', '/app/'));

describe('AppSidebar module availability', () => {
  it('shows only the groups of effectively enabled modules; groups without a server module code never show', () => {
    setup(access(['finance', 'TRADE_IMPORT']));
    expect(group('حسابداری')).toBeInTheDocument();
    expect(group('بازرگانی خارجی')).toBeInTheDocument();
    for (const hidden of ['فروش', 'انبار', 'خزانه‌داری', 'حقوق و دستمزد', 'دارایی ثابت']) expect(group(hidden)).not.toBeInTheDocument();
  });

  it('keeps the non-module entries (dashboard, general, system administration, support)', () => {
    setup(access([]));
    expect(screen.getByRole('link', { name: /داشبورد/ })).toBeInTheDocument();
    expect(group('عمومی')).toBeInTheDocument();
    expect(group('مدیریت سیستم')).toBeInTheDocument();
    expect(screen.getByText('راهنما و پشتیبانی')).toBeInTheDocument();
    expect(group('حسابداری')).not.toBeInTheDocument();
  });

  it.each([
    ['entitled and activated -> enabled', ['sales'], true],
    ['entitled but not activated -> not in enabledModules', [], false],
    ['not entitled -> not in enabledModules', [], false],
  ])('sales group: %s', (_name, enabled, shown) => {
    setup(access(enabled));
    if (shown) expect(group('فروش')).toBeInTheDocument();
    else expect(group('فروش')).not.toBeInTheDocument();
  });

  it('an old server response without modules (null or absent) fails closed for every module-backed group', () => {
    for (const enabled of [null, undefined]) {
      const { unmount } = setup(access(enabled));
      for (const name of ['حسابداری', 'انبار', 'فروش', 'خزانه‌داری', 'بازرگانی خارجی']) expect(group(name)).not.toBeInTheDocument();
      expect(group('عمومی')).toBeInTheDocument();
      unmount();
    }
  });

  it('hides module groups while permissions are not ready', () => {
    setup({ status: 'loading', isInstallationAdministrator: false, companyId: null, companyCodes: [], enabledModules: ['finance'] });
    expect(group('حسابداری')).not.toBeInTheDocument();
  });

  it('keeps the placeholder of an enabled module', async () => {
    setup(access(['finance']));
    await userEvent.setup().click(group('حسابداری')!);
    expect(screen.getByText('اسناد و دفاتر').closest('[aria-disabled="true"]')).toBeTruthy();
  });

  it('Trade: enabled module still needs the Trade capabilities (unchanged), and a disabled module hides the group even with them', async () => {
    const { unmount } = setup(access(['TRADE_IMPORT']));
    await userEvent.setup().click(group('بازرگانی خارجی')!);
    expect(screen.getByRole('link', { name: 'طرف‌حساب‌ها' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'کالاها' })).not.toBeInTheDocument();
    unmount();
    setup(access(['finance']));
    expect(group('بازرگانی خارجی')).not.toBeInTheDocument();
  });

  it('Trade module on but no Trade capability: no real link is offered, only the honest placeholder remains', async () => {
    setup(access(['TRADE_IMPORT']), createTradeAccess({ status: 'ready', accessMode: 'ReadWrite', permissions: [] }));
    await userEvent.setup().click(group('بازرگانی خارجی')!);
    expect(screen.queryByRole('link', { name: 'طرف‌حساب‌ها' })).not.toBeInTheDocument();
    expect(screen.getByText('واردات و صادرات').closest('[aria-disabled="true"]')).toBeTruthy();
  });
});

describe('module-backed client routes (direct URL)', () => {
  const tradeRoute = appRoutes.find((route) => route.path === '/trade/parties') as Route;
  it('carries the module permission on every Trade route', () => {
    const trade = appRoutes.filter((route) => route.path.startsWith('/trade/'));
    expect(trade.length).toBeGreaterThan(0);
    expect(trade.every((route) => route.permission === 'module.TRADE_IMPORT')).toBe(true);
  });

  const renderRoute = (snapshot: AccessSnapshot) => {
    window.history.replaceState(null, '', '/app/trade/parties');
    return render(
      <RouterProvider
        routes={[{ ...tradeRoute, element: () => <h1>صفحهٔ طرف‌حساب</h1> }]}
        canAccess={(permission) => can(snapshot, permission)}
        accessStatus={snapshot.status}
      >
        <RouteView />
      </RouterProvider>,
    );
  };

  it('shows the forbidden state, not the page, when the module is not enabled (also for an installation administrator)', () => {
    renderRoute(access(['finance']));
    expect(screen.getByText('شما مجوز مشاهدهٔ این صفحه را ندارید.')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'صفحهٔ طرف‌حساب' })).not.toBeInTheDocument();
  });

  it('is forbidden for an old server response without modules (fail-closed)', () => {
    renderRoute(access(null));
    expect(screen.queryByRole('heading', { name: 'صفحهٔ طرف‌حساب' })).not.toBeInTheDocument();
  });

  it('renders the page when the module is effectively enabled', () => {
    renderRoute(access(['TRADE_IMPORT']));
    expect(screen.getByRole('heading', { name: 'صفحهٔ طرف‌حساب' })).toBeInTheDocument();
  });
});
