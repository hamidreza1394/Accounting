import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { can, type AccessSnapshot, type Permission } from '@/lib/permissions';
import { RouterProvider, RouteView, type Route } from '@/lib/router';
import { TradeAccessContext, createTradeAccess } from '@/features/trade/access/TradeAccess';
import { appRoutes } from '../AppRoutes';
import { AppSidebar, type NavEntry, type NavGroupInfo } from './AppSidebar';
import { BookOpen, Handshake, Ship, Users } from 'lucide-react';

const access = (enabledModules: readonly string[] | null | undefined, over: Partial<AccessSnapshot> = {}): AccessSnapshot => ({
  status: 'ready',
  isInstallationAdministrator: true,
  companyId: 'company-1',
  companyCodes: [],
  ...(enabledModules === undefined ? {} : { enabledModules }),
  ...over,
});

function setup(
  snapshot: AccessSnapshot,
  trade = createTradeAccess({ status: 'ready', accessMode: 'ReadWrite', permissions: ['trade.form.party.view'] }),
  entries?: readonly NavEntry[],
) {
  return render(
    <TradeAccessContext.Provider value={trade}>
      <RouterProvider routes={[]}>
        <AppSidebar
          access={snapshot}
          canAccess={(permission: Permission) => can(snapshot, permission)}
          onRetryPermissions={vi.fn()}
          onNavigate={vi.fn()}
          mobileOpen={false}
          {...(entries ? { entries } : {})}
        />
      </RouterProvider>
    </TradeAccessContext.Provider>,
  );
}

const group = (name: string) => screen.queryByRole('button', { name });

beforeEach(() => window.history.pushState(null, '', '/app/'));

describe('AppSidebar module availability', () => {
  it('shows only module groups that are enabled AND have a real permitted leaf; placeholder-only groups never show', () => {
    setup(access(['finance', 'TRADE_IMPORT']));
    expect(group('بازرگانی خارجی')).toBeInTheDocument();
    // finance is enabled but its group has only a placeholder leaf: removed entirely.
    for (const hidden of ['حسابداری', 'فروش', 'انبار و حسابداری انبار', 'خزانه‌داری', 'حقوق و دستمزد', 'دارایی ثابت']) expect(group(hidden)).not.toBeInTheDocument();
  });

  it('keeps the non-module entries that have a real permitted leaf (dashboard, system administration, support); the placeholder-only general group is gone', () => {
    setup(access([]));
    expect(screen.getByRole('link', { name: /داشبورد/ })).toBeInTheDocument();
    expect(group('مدیریت سیستم')).toBeInTheDocument();
    expect(screen.getByText('راهنما و پشتیبانی')).toBeInTheDocument();
    expect(group('عمومی')).not.toBeInTheDocument();
    expect(group('حسابداری')).not.toBeInTheDocument();
  });

  it.each([
    ['entitled and activated -> enabled but placeholder-only -> still hidden', ['sales']],
    ['entitled but not activated -> not in enabledModules', []],
    ['not entitled -> not in enabledModules', []],
  ])('sales group: %s', (_name, enabled) => {
    setup(access(enabled));
    expect(group('فروش')).not.toBeInTheDocument();
  });

  it('an old server response without modules (null or absent) fails closed for every module-backed group', () => {
    for (const enabled of [null, undefined]) {
      const { unmount } = setup(access(enabled));
      for (const name of ['حسابداری', 'انبار و حسابداری انبار', 'فروش', 'خزانه‌داری', 'بازرگانی خارجی']) expect(group(name)).not.toBeInTheDocument();
      expect(group('مدیریت سیستم')).toBeInTheDocument();
      unmount();
    }
  });

  it('hides module groups while permissions are not ready', () => {
    setup({ status: 'loading', isInstallationAdministrator: false, companyId: null, companyCodes: [], enabledModules: ['TRADE_IMPORT'] });
    expect(group('بازرگانی خارجی')).not.toBeInTheDocument();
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

  it('Trade module on but no Trade capability: the whole group, placeholder included, is removed', () => {
    setup(access(['TRADE_IMPORT']), createTradeAccess({ status: 'ready', accessMode: 'ReadWrite', permissions: [] }));
    expect(group('بازرگانی خارجی')).not.toBeInTheDocument();
    expect(screen.queryByText('واردات و صادرات')).not.toBeInTheDocument();
  });
});

describe('AppSidebar group title rule (generic, data-driven): a title needs at least one real, permitted, routed leaf', () => {
  const tradeAllowed = createTradeAccess({ status: 'ready', accessMode: 'ReadWrite', permissions: ['trade.form.party.view'] });
  const memberNoRoles = (modules: readonly string[]): AccessSnapshot => ({
    status: 'ready',
    isInstallationAdministrator: false,
    companyId: 'company-1',
    companyCodes: [],
    enabledModules: modules,
  });
  const entry = (label: string, module: 'finance' | 'TRADE_IMPORT' | undefined, children: NavGroupInfo['children']): NavEntry => ({
    kind: 'group',
    group: { label, icon: BookOpen, tone: 'slate', ...(module ? { module } : {}), children },
  });
  const permitted = { label: 'طرف‌حساب‌ها', icon: Handshake, to: '/trade/parties' };
  const forbidden = { label: 'مدیریت کاربران', icon: Users, to: '/admin/users' };
  const placeholder = { label: 'به‌زودی‌آیتم', icon: Ship };

  it('does not render the title when every routed leaf is forbidden by permission (even with a placeholder leaf left)', () => {
    setup(memberNoRoles(['finance']), tradeAllowed, [entry('گروه تست', 'finance', [forbidden, placeholder])]);
    expect(group('گروه تست')).not.toBeInTheDocument();
    expect(screen.queryByText('به‌زودی‌آیتم')).not.toBeInTheDocument();
  });

  it('does not render the title when the group has only leaves without `to` (placeholders)', () => {
    setup(access(['finance']), tradeAllowed, [entry('گروه تست', 'finance', [placeholder, { ...placeholder, label: 'دیگر' }])]);
    expect(group('گروه تست')).not.toBeInTheDocument();
  });

  it('does not render the title for a disabled module, even when its leaf is permitted', () => {
    setup(access(['sales']), tradeAllowed, [entry('گروه تست', 'finance', [permitted])]);
    expect(group('گروه تست')).not.toBeInTheDocument();
  });

  it('does not render the title for a non-module group when its only routed leaf is forbidden', () => {
    setup(memberNoRoles([]), tradeAllowed, [entry('گروه تست', undefined, [forbidden, placeholder])]);
    expect(group('گروه تست')).not.toBeInTheDocument();
  });

  it('renders the title with at least one permitted routed leaf and shows only the permitted/placeholder children', async () => {
    setup(memberNoRoles(['TRADE_IMPORT']), tradeAllowed, [entry('گروه تست', 'TRADE_IMPORT', [permitted, forbidden, placeholder])]);
    await userEvent.setup().click(group('گروه تست')!);
    expect(screen.getByRole('link', { name: 'طرف‌حساب‌ها' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'مدیریت کاربران' })).not.toBeInTheDocument();
  });

  it('updates when the License/Company snapshot changes: the group disappears when the module is no longer enabled and returns when it is', () => {
    const entries = [entry('گروه تست', 'TRADE_IMPORT', [permitted])];
    const view = (snapshot: AccessSnapshot) => (
      <TradeAccessContext.Provider value={tradeAllowed}>
        <RouterProvider routes={[]}>
          <AppSidebar access={snapshot} canAccess={(p: Permission) => can(snapshot, p)} onRetryPermissions={vi.fn()} onNavigate={vi.fn()} mobileOpen={false} entries={entries} />
        </RouterProvider>
      </TradeAccessContext.Provider>
    );
    const { rerender } = render(view(access(['TRADE_IMPORT'])));
    expect(group('گروه تست')).toBeInTheDocument();
    rerender(view(access([], { companyId: 'company-2' })));
    expect(group('گروه تست')).not.toBeInTheDocument();
    rerender(view(access(['TRADE_IMPORT'], { companyId: 'company-3' })));
    expect(group('گروه تست')).toBeInTheDocument();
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
