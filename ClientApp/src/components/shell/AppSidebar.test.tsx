import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { AccessSnapshot, Permission } from '@/lib/permissions';
import { RouterProvider } from '@/lib/router';
import { TradeAccessContext, createTradeAccess, type TradeAccess } from '@/features/trade/access/TradeAccess';
import { AppSidebar } from './AppSidebar';

// The «module» fixtures: every server module effectively enabled, so the pre-existing permission/Trade cases stay
// about permissions. Module availability itself is covered by AppSidebarModules.test.tsx.
const allModules = ['finance', 'sales', 'inventory', 'treasury', 'TRADE_IMPORT'];
const installationAdmin: AccessSnapshot = {
  status: 'ready',
  isInstallationAdministrator: true,
  companyId: 'company-1',
  companyCodes: [],
  enabledModules: allModules,
};
const companyMember = (codes: string[]): AccessSnapshot => ({
  status: 'ready',
  isInstallationAdministrator: false,
  companyId: 'company-1',
  companyCodes: codes,
  enabledModules: allModules,
});

function setup(access: AccessSnapshot = installationAdmin, extra: { onLogout?: () => void; loggingOut?: boolean } = {}) {
  return render(
    <RouterProvider routes={[]}>
      <AppSidebar
        access={access}
        canAccess={(permission: Permission) =>
          access.status === 'ready' && (access.isInstallationAdministrator ||
            (permission === 'hr.units.view' && access.companyCodes.includes('hr.organizational-units.list')))
        }
        onRetryPermissions={vi.fn()}
        onNavigate={vi.fn()}
        mobileOpen={false}
        {...extra}
      />
    </RouterProvider>,
  );
}

beforeEach(() => {
  window.localStorage.clear();
  window.history.pushState(null, '', '/app/');
});

async function openSection(user: ReturnType<typeof userEvent.setup>, name: string) {
  const section = screen.getByRole('button', { name });
  await user.click(section);
  return section;
}

/** Every group starts folded; opening one is always an explicit click. */
async function openSystem() {
  const user = userEvent.setup();
  const system = screen.getByRole('button', { name: 'مدیریت سیستم' });
  await user.click(system);
  return { user, system };
}

describe('AppSidebar (Issue #444 stage 1 shell)', () => {
  it('groups the catalog subsystems as folded first-level groups with collapsible leaves', async () => {
    const user = userEvent.setup();
    render(
      <TradeAccessContext.Provider value={createTradeAccess({ status: 'ready', accessMode: 'ReadWrite', permissions: ['trade.form.party.view'] })}>
        <RouterProvider routes={[]}>
          <AppSidebar access={installationAdmin} canAccess={() => true} onRetryPermissions={vi.fn()} onNavigate={vi.fn()} mobileOpen={false} />
        </RouterProvider>
      </TradeAccessContext.Provider>,
    );
    // Only groups with at least one real, permitted leaf are offered; every group starts folded.
    for (const group of ['انبار و حسابداری انبار', 'بازرگانی خارجی', 'مدیریت سیستم']) {
      expect(screen.getByRole('button', { name: group })).toHaveAttribute('aria-expanded', 'false');
    }
    // Placeholder-only groups (even of an enabled module) and groups without a server module code are never offered.
    for (const group of ['حسابداری', 'فروش', 'خزانه‌داری', 'عمومی', 'حقوق و دستمزد', 'دارایی ثابت']) {
      expect(screen.queryByRole('button', { name: group })).not.toBeInTheDocument();
    }
    const trade = screen.getByRole('button', { name: 'بازرگانی خارجی' });
    expect(screen.queryByText('طرف‌حساب‌ها')).not.toBeInTheDocument();
    await user.click(trade);
    expect(trade).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByText('طرف‌حساب‌ها')).toBeInTheDocument();
    await user.click(trade);
    expect(screen.queryByText('طرف‌حساب‌ها')).not.toBeInTheDocument();
  });

  it('keeps the section icon when only a later leaf of the section is permitted', async () => {
    const access = companyMember(['hr.organizational-units.list']);
    const { container } = render(
      <RouterProvider routes={[]}>
        <AppSidebar
          access={access}
          canAccess={(permission: Permission) => permission === 'hr.units.view' && access.companyCodes.includes('hr.organizational-units.list')}
          onRetryPermissions={vi.fn()}
          onNavigate={vi.fn()}
          mobileOpen={false}
        />
      </RouterProvider>,
    );
    const { user } = await openSystem();
    const toggle = await openSection(user, 'ساختار سازمانی');
    expect(screen.getByRole('link', { name: 'واحدهای سازمانی' })).toBeInTheDocument();
    expect(screen.getByText('کارکنان').closest('[aria-disabled="true"]')).toBeTruthy();
    expect(toggle.querySelector('svg')).not.toBeNull();
    expect(container).toBeTruthy();
  });

  it('moves access permissions directly below user management and defers the access section', async () => {
    setup();
    const { user } = await openSystem();
    expect(screen.queryByText('منابع انسانی')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'ساختار سازمانی' })).toBeInTheDocument();
    expect(screen.queryByText('ساختار سازمانی و کارکنان')).not.toBeInTheDocument();
    expect(screen.getByText('سوابق امنیتی و مدیریتی')).toBeInTheDocument();

    for (const [name, href] of [
      ['مدیریت کاربران', '/app/admin/users'],
      ['مجوزهای دسترسی', '/app/admin/access'],
    ] as const) {
      expect(screen.getByRole('link', { name })).toHaveAttribute('href', href);
    }
    await openSection(user, 'ساختار سازمانی');
    for (const [name, href] of [
      ['واحدهای سازمانی', '/app/hr/org/units'],
      ['سمت‌های سازمانی', '/app/hr/org/positions'],
    ] as const) {
      expect(screen.getByRole('link', { name })).toHaveAttribute('href', href);
    }

    const users = screen.getByRole('link', { name: 'مدیریت کاربران' });
    const accessPage = screen.getByRole('link', { name: 'مجوزهای دسترسی' });
    expect(users.compareDocumentPosition(accessPage) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(accessPage.closest('li')?.querySelector('.faranou-nav-section-toggle')).toBeNull();

    const orgSection = screen.getByRole('button', { name: 'ساختار سازمانی' }).closest('li') as HTMLElement;
    expect(within(orgSection).getAllByRole('link').map((link) => link.textContent)).toEqual(['واحدهای سازمانی', 'سمت‌های سازمانی']);

    const employeeSection = screen.getByText('کارکنان').closest('[aria-disabled="true"]') as HTMLElement;
    const deferredAccessSection = screen.getByText('دسترسی و مجوزها').closest('[aria-disabled="true"]') as HTMLElement;
    expect(employeeSection).toBeTruthy();
    expect(deferredAccessSection).toBeTruthy();
    expect(deferredAccessSection.querySelector('a,button')).toBeNull();
    expect(screen.queryByText('گروه‌های دسترسی')).not.toBeInTheDocument();
    expect(screen.queryByText('کاتالوگ و جزئیات مجوزها')).not.toBeInTheDocument();
    expect(employeeSection.compareDocumentPosition(deferredAccessSection) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('keeps the access and permissions section disabled at the bottom', async () => {
    setup();
    await openSystem();
    const access = screen.getByText('دسترسی و مجوزها').closest('[aria-disabled="true"]') as HTMLElement;
    expect(access).toBeTruthy();
    expect(access.querySelector('a,button')).toBeNull();
    expect(screen.queryByRole('button', { name: 'دسترسی و مجوزها' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'گروه‌های دسترسی' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'کاتالوگ و جزئیات مجوزها' })).not.toBeInTheDocument();
    const users = screen.getByRole('link', { name: 'مدیریت کاربران' });
    const accessPage = screen.getByRole('link', { name: 'مجوزهای دسترسی' });
    const employees = screen.getByText('کارکنان').closest('[aria-disabled="true"]') as HTMLElement;
    expect(users.compareDocumentPosition(accessPage) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(employees.compareDocumentPosition(access) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('hides «مجوزهای دسترسی» from a member without role permissions (hint only; the server decides)', () => {
    setup(companyMember([]));
    expect(screen.queryByRole('link', { name: 'مجوزهای دسترسی' })).not.toBeInTheDocument();
  });

  it('never creates a link for a page that has no route (placeholders stay disabled)', async () => {
    setup();
    const { user } = await openSystem();
    await openSection(user, 'سوابق امنیتی و مدیریتی');
    expect(screen.getByText('سیاست‌های امنیتی').closest('[aria-disabled="true"]')).toBeTruthy();
  });

  it('opens one section flyout at a time and keeps the sibling placeholders in place', async () => {
    setup();
    const { user } = await openSystem();
    const section = screen.getByRole('button', { name: 'ساختار سازمانی' });
    expect(section).toHaveAttribute('aria-expanded', 'false');
    await user.click(section);
    expect(section).toHaveAttribute('aria-expanded', 'true');
    const security = await openSection(user, 'سوابق امنیتی و مدیریتی');
    expect(security).toHaveAttribute('aria-expanded', 'true');
    expect(section).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('link', { name: 'واحدهای سازمانی' })).not.toBeInTheDocument();
    expect(screen.getByText('کارکنان').closest('[aria-disabled="true"]')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'مدیریت سیستم' })).toHaveAttribute('aria-expanded', 'true');
  });

  it('closes the open flyout on an outside click and after choosing a page', async () => {
    setup();
    const { user, system } = await openSystem();
    const section = await openSection(user, 'ساختار سازمانی');
    await user.click(document.body);
    expect(section).toHaveAttribute('aria-expanded', 'false');
    expect(system).toHaveAttribute('aria-expanded', 'true');
    await user.click(section);
    await user.click(screen.getByRole('link', { name: 'واحدهای سازمانی' }));
    expect(window.location.pathname).toBe('/app/hr/org/units');
    expect(section).toHaveAttribute('aria-expanded', 'false');
  });

  it('closes the flyout when the keyboard focus leaves the menu, and on Escape from outside it', async () => {
    const outside = document.body.appendChild(document.createElement('button'));
    setup();
    const { user } = await openSystem();
    const section = await openSection(user, 'ساختار سازمانی');
    outside.focus();
    await vi.waitFor(() => expect(section).toHaveAttribute('aria-expanded', 'false'));
    await user.click(section);
    section.blur();
    await user.keyboard('{Escape}');
    expect(section).toHaveAttribute('aria-expanded', 'false');
    outside.remove();
  });

  it('dismisses the open flyout on an unconsumed Escape from the search box and from plain rows', async () => {
    // CodeRabbit regression: the document-level handler skips every inside-sidebar target, so an
    // Escape from the search box (or a sibling link) left the card open. Escape inside a nested
    // flyout is still consumed there first (deepest flyout only).
    const user = userEvent.setup();
    setup();
    await user.click(screen.getByRole('button', { name: 'انبار و حسابداری انبار' }));
    const base = await openSection(user, 'اطلاعات پایه');
    expect(base).toHaveAttribute('aria-expanded', 'true');

    const searchBox = screen.getByRole('searchbox', { name: 'جستجو در منو' });
    searchBox.focus();
    await user.keyboard('{Escape}');
    expect(base).toHaveAttribute('aria-expanded', 'false');
    // The search box keeps its own Escape behavior (clears the query) while the card closes too.
    expect(screen.queryByRole('button', { name: 'فهرست‌ها' })).not.toBeInTheDocument();

    await user.click(base);
    const dashboard = screen.getByRole('link', { name: 'داشبورد' });
    dashboard.focus();
    await user.keyboard('{Escape}');
    expect(base).toHaveAttribute('aria-expanded', 'false');
  });

  it('collapses to the icon rail, opens a group beside it and remembers the choice', async () => {
    const user = userEvent.setup();
    const { container, unmount } = setup();
    await user.click(screen.getByRole('button', { name: 'جمع‌کردن منو' }));
    expect(container.querySelector('aside')).toHaveClass('faranou-sidebar--rail');
    const system = screen.getByRole('button', { name: 'مدیریت سیستم' });
    await user.click(system);
    expect(document.getElementById(system.getAttribute('aria-controls')!)).toHaveClass('faranou-flyout');
    screen.getByRole('link', { name: 'مدیریت کاربران' }).focus();
    await user.keyboard('{Escape}');
    expect(system).toHaveAttribute('aria-expanded', 'false');
    expect(system).toHaveFocus();
    unmount();

    const again = setup();
    expect(again.container.querySelector('aside')).toHaveClass('faranou-sidebar--rail');
    await user.click(screen.getByRole('button', { name: 'باز کردن جستجوی منو' }));
    expect(again.container.querySelector('aside')).not.toHaveClass('faranou-sidebar--rail');
    expect(screen.getByRole('searchbox', { name: 'جستجو در منو' })).toHaveFocus();
  });

  it('searches only the permitted pages, matching Arabic ي/ك as Persian', async () => {
    const user = userEvent.setup();
    setup();
    const box = screen.getByRole('searchbox', { name: 'جستجو در منو' });
    await user.type(box, 'مديريت كاربران');
    expect(screen.getByRole('link', { name: 'مدیریت کاربران' })).toHaveAttribute('href', '/app/admin/users');
    await user.clear(box);
    await user.type(box, 'سیاست');
    expect(screen.getByRole('status')).toHaveTextContent('موردی پیدا نشد.');
    await user.keyboard('{Escape}');
    expect(screen.getByRole('button', { name: 'مدیریت سیستم' })).toBeInTheDocument();
  });

  it('finds labels with a half-space (ZWNJ) even when the query omits it', async () => {
    // CodeRabbit regression: «درخواست‌های عضویت» contains U+200C; a query typed without it
    // («درخواستهای») must still match instead of showing «موردی پیدا نشد.»
    const user = userEvent.setup();
    setup(companyMember(['users.membership.approve']));
    await user.type(screen.getByRole('searchbox', { name: 'جستجو در منو' }), 'درخواستهای عضویت');
    expect(screen.getByRole('link', { name: 'درخواست‌های عضویت' })).toBeInTheDocument();
    // The ZWNJ typed in the query must not break the match either.
    await user.clear(screen.getByRole('searchbox', { name: 'جستجو در منو' }));
    await user.type(screen.getByRole('searchbox', { name: 'جستجو در منو' }), 'درخواست‌های');
    expect(screen.getByRole('link', { name: 'درخواست‌های عضویت' })).toBeInTheDocument();
  });

  it('never offers a page in search that the menu would hide', async () => {
    const user = userEvent.setup();
    setup(companyMember([]));
    await user.type(screen.getByRole('searchbox', { name: 'جستجو در منو' }), 'مدیریت کاربران');
    expect(screen.queryByRole('link', { name: 'مدیریت کاربران' })).not.toBeInTheDocument();
  });

  it('keeps the active highlight and aria-current in search results on a detail route', async () => {
    // CodeRabbit regression: on /admin/users/123 the exact-equality check removed the highlight
    // from «مدیریت کاربران» as soon as the search results replaced the menu.
    window.history.pushState(null, '', '/app/admin/users/123');
    const user = userEvent.setup();
    setup();
    await user.type(screen.getByRole('searchbox', { name: 'جستجو در منو' }), 'مدیریت کاربران');
    const active = screen.getByRole('link', { name: 'مدیریت کاربران' });
    expect(active).toHaveAttribute('aria-current', 'page');
    expect(active).toHaveClass('faranou-nav-active');
    expect(document.querySelectorAll('[aria-current="page"]')).toHaveLength(1);
    // Clearing the search restores the folded menu; the highlight comes back with the group open.
    await user.clear(screen.getByRole('searchbox', { name: 'جستجو در منو' }));
    await user.click(screen.getByRole('button', { name: 'مدیریت سیستم' }));
    expect(screen.getByRole('link', { name: 'مدیریت کاربران' })).toHaveAttribute('aria-current', 'page');
  });

  it('marks only the most specific search result active: the list never lights up for its create form', async () => {
    // CodeRabbit regression: with the menu open on /inventory/warehouses/new, searching «انبار»
    // must highlight «معرفی انبار» and must NOT also mark the «انبار» list active.
    window.history.pushState(null, '', '/app/inventory/warehouses/new');
    const user = userEvent.setup();
    setup();
    await user.type(screen.getByRole('searchbox', { name: 'جستجو در منو' }), 'انبار');
    const active = screen.getByRole('link', { name: 'معرفی انبار' });
    expect(active).toHaveAttribute('aria-current', 'page');
    expect(active).toHaveClass('faranou-nav-active');
    expect(screen.getByRole('link', { name: 'انبار' })).not.toHaveAttribute('aria-current');
    expect(screen.getByRole('link', { name: 'انبار' })).toHaveClass('faranou-nav-link');
    expect(document.querySelectorAll('[aria-current="page"]')).toHaveLength(1);
  });

  it('renders the menu as one landmark inside a single frame with the footer after it', () => {
    const { container } = setup();
    const aside = container.querySelector('aside.faranou-sidebar') as HTMLElement;
    expect(aside).toHaveClass('faranou-sidebar--premium');
    expect(aside.children).toHaveLength(2);
    expect(aside.children[0]?.tagName).toBe('NAV');
    expect(aside.children[0]).toHaveAttribute('aria-label', 'منوی اصلی');
    expect(aside.children[1]).toHaveClass('faranou-sidebar-footer');
    // Layout relies on logical (RTL-safe) properties only: the markup carries no physical direction utilities.
    expect(aside.innerHTML).not.toMatch(/\b(?:ml|mr|pl|pr|left|right)-/);
  });

  it('uses one icon style: a coloured chip for groups, a uniform plain icon for sub-menu items', async () => {
    const { container } = setup();
    await openSystem();
    const groupChips = container.querySelectorAll('.faranou-nav-group .faranou-nav-icon');
    expect(groupChips.length).toBeGreaterThan(0);
    for (const chip of groupChips) expect(chip.className).not.toContain('--sub');
    const subIcons = container.querySelectorAll('.faranou-nav-sub .faranou-nav-icon');
    expect(subIcons.length).toBeGreaterThan(5);
    for (const icon of subIcons) {
      expect(icon).toHaveClass('faranou-nav-icon--sub');
      expect(icon.className).not.toMatch(/--(sky|emerald|amber|rose|violet|cyan|indigo|teal|orange|blue|green|slate)\b/);
      expect(icon).toHaveAttribute('aria-hidden', 'true');
    }
  });

  it('keeps every group folded by default and every entry Persian once opened (no internal English names)', async () => {
    setup();
    for (const group of screen.getAllByRole('button').filter((button) => button.classList.contains('faranou-nav-group'))) {
      expect(group).toHaveAttribute('aria-expanded', 'false');
    }
    expect(screen.queryByRole('link', { name: 'مدیریت کاربران' })).not.toBeInTheDocument();
    await openSystem();
    expect(screen.getByRole('link', { name: 'مدیریت کاربران' })).toBeInTheDocument();
    for (const internal of ['hr', 'reporting', 'trade', 'roles', 'users', 'consolidation', '/admin', '/hr']) {
      expect(screen.queryByText(internal, { exact: true })).not.toBeInTheDocument();
    }
  });

  it('shows every implemented Trade submenu when Trade commercial access is granted and the user has the real permissions', async () => {
    const tradeAccess = createTradeAccess({
      status: 'ready',
      accessMode: 'ReadWrite',
      permissions: [
        'trade.form.party.view',
        'trade.form.product.view',
        'trade.form.import-case.view',
        'trade.form.business-profile.view',
      ],
    });
    render(
      <RouterProvider routes={[]}>
        <TradeAccessContext.Provider value={tradeAccess}>
          <AppSidebar
            access={installationAdmin}
            canAccess={() => true}
            onRetryPermissions={vi.fn()}
            onNavigate={vi.fn()}
            mobileOpen={false}
          />
        </TradeAccessContext.Provider>
      </RouterProvider>,
    );
    await userEvent.setup().click(screen.getByRole('button', { name: 'بازرگانی خارجی' }));
    for (const label of ['طرف‌حساب‌ها', 'کالاها', 'پرونده‌های واردات', 'تنظیمات بازرگانی']) {
      expect(screen.getByRole('link', { name: label })).toBeInTheDocument();
    }
    // No fabricated link for the not-yet-implemented import/export workflow.
    expect(screen.queryByRole('link', { name: 'واردات و صادرات' })).not.toBeInTheDocument();
    expect(screen.getByText('واردات و صادرات').closest('[aria-disabled="true"]')).toBeTruthy();
  });

  it('does not show Trade routes to a user who lacks their role permissions', async () => {
    const tradeAccess = createTradeAccess({ status: 'ready', accessMode: 'ReadWrite', permissions: [] });
    render(
      <RouterProvider routes={[]}>
        <TradeAccessContext.Provider value={tradeAccess}>
          <AppSidebar access={installationAdmin} canAccess={() => true} onRetryPermissions={vi.fn()} onNavigate={vi.fn()} mobileOpen={false} />
        </TradeAccessContext.Provider>
      </RouterProvider>,
    );
    // No permitted real leaf: the whole group (title and the «به‌زودی» placeholder) is removed.
    expect(screen.queryByRole('button', { name: 'بازرگانی خارجی' })).not.toBeInTheDocument();
    expect(screen.queryByText('واردات و صادرات')).not.toBeInTheDocument();
  });

  it('hides every gated page when neither the installation flag nor any code exists', () => {
    setup(companyMember([]));
    expect(screen.queryByRole('link', { name: 'واحدهای سازمانی' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'مدیریت کاربران' })).not.toBeInTheDocument();
  });

  it('hides the organizational section entirely when none of its pages is permitted', () => {
    setup(companyMember([]));
    // Only company-code gated entries are visible to a plain member; the organizational section is gone entirely.
    expect(screen.queryByRole('button', { name: 'ساختار سازمانی' })).not.toBeInTheDocument();
  });

  it('marks the active page with aria-current, including deep routes, and only that page', async () => {
    window.history.pushState(null, '', '/app/admin/users/123');
    setup();
    await openSystem();
    const active = screen.getByRole('link', { name: 'مدیریت کاربران' });
    expect(active).toHaveAttribute('aria-current', 'page');
    expect(active).toHaveClass('faranou-nav-active');
    expect(document.querySelectorAll('[aria-current="page"]')).toHaveLength(1);
  });

  it('does not open any group for a deep-linked route: the active route only drives the highlight', async () => {
    window.history.pushState(null, '', '/app/hr/org/units');
    setup(installationAdmin);
    const system = screen.getByRole('button', { name: 'مدیریت سیستم' });
    expect(system).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('link', { name: 'واحدهای سازمانی' })).not.toBeInTheDocument();
    // The folded owner of the active page shows a dot, never opens by itself.
    expect(system.querySelector('.faranou-nav-group-dot')).not.toBeNull();
    const user = userEvent.setup();
    await user.click(system);
    expect(system).toHaveAttribute('aria-expanded', 'true');
    // The owning section is marked too, and stays closed until it is clicked.
    const section = screen.getByRole('button', { name: 'ساختار سازمانی' });
    expect(section.querySelector('.faranou-nav-group-dot')).not.toBeNull();
    await user.click(section);
    expect(screen.getByRole('link', { name: 'واحدهای سازمانی' })).toHaveAttribute('aria-current', 'page');
  });

  it('keeps the system group folded on the dashboard and on the create-user form', () => {
    for (const path of ['/app/', '/app/admin/users/new']) {
      window.history.pushState(null, '', path);
      const { unmount } = setup();
      expect(screen.getByRole('button', { name: 'مدیریت سیستم' })).toHaveAttribute('aria-expanded', 'false');
      expect(screen.queryByRole('link', { name: 'مدیریت کاربران' })).not.toBeInTheDocument();
      unmount();
    }
  });

  it('opens the system group on a click and folds it on the next click, independent of the active page', async () => {
    window.history.pushState(null, '', '/');
    setup();
    const { user, system } = await openSystem();
    expect(system).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByRole('link', { name: 'مدیریت کاربران' })).toBeInTheDocument();
    await user.click(system);
    expect(system).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('link', { name: 'مدیریت کاربران' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'داشبورد' })).toHaveAttribute('aria-current', 'page');
  });

  it('keeps what the user opened and opens nothing else when navigating to another page', async () => {
    window.history.pushState(null, '', '/');
    setup();
    const { user, system } = await openSystem();
    await user.click(screen.getByRole('link', { name: 'مجوزهای دسترسی' }));
    expect(window.location.pathname).toBe('/app/admin/access');
    expect(system).toHaveAttribute('aria-expanded', 'true');
    for (const group of screen.getAllByRole('button').filter((button) => button.classList.contains('faranou-nav-group') && button !== system)) {
      expect(group).toHaveAttribute('aria-expanded', 'false');
    }
    // A folded group stays folded after navigation too (the dot only marks it as the owner).
    await user.click(system);
    expect(system).toHaveAttribute('aria-expanded', 'false');
    await user.click(screen.getByRole('link', { name: 'داشبورد' }));
    expect(system).toHaveAttribute('aria-expanded', 'false');
  });

  it('supports keyboard operation of groups and sections with Enter and Space', async () => {
    const user = userEvent.setup();
    setup();
    const system = screen.getByRole('button', { name: 'مدیریت سیستم' });
    system.focus();
    expect(system).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(system).toHaveAttribute('aria-expanded', 'true');
    await user.keyboard(' ');
    expect(system).toHaveAttribute('aria-expanded', 'false');
    await user.keyboard('{Enter}');
    expect(system).toHaveAttribute('aria-expanded', 'true');
    const section = screen.getByRole('button', { name: 'ساختار سازمانی' });
    section.focus();
    await user.keyboard('{Enter}');
    expect(section).toHaveAttribute('aria-expanded', 'true');
    await user.keyboard(' ');
    expect(section).toHaveAttribute('aria-expanded', 'false');
  });

  it('puts the logout button last in the sidebar and calls the shell handler', async () => {
    const user = userEvent.setup();
    const onLogout = vi.fn();
    const { container } = setup(installationAdmin, { onLogout });
    const logout = screen.getByRole('button', { name: 'خروج از حساب' });
    const focusable = container.querySelectorAll('aside a, aside button');
    expect(focusable[focusable.length - 1]).toBe(logout);
    expect(container.querySelector('aside')?.lastElementChild).toContainElement(logout);
    await user.click(logout);
    expect(onLogout).toHaveBeenCalledTimes(1);
  });

  it('disables the sidebar logout while a logout is running', () => {
    setup(installationAdmin, { onLogout: vi.fn(), loggingOut: true });
    expect(screen.getByRole('button', { name: 'در حال خروج…' })).toBeDisabled();
  });

  it('shows no logout when the shell gives no handler', () => {
    setup();
    expect(screen.queryByRole('button', { name: 'خروج از حساب' })).not.toBeInTheDocument();
  });

  it('keeps icon sizes fixed: group glyphs 26px, sub-menu glyphs 22px', async () => {
    const { container } = setup();
    await openSystem();
    expect(container.querySelector('.faranou-nav-group .faranou-nav-icon svg')).toHaveAttribute('width', '26');
    expect(container.querySelector('.faranou-nav-sub .faranou-nav-icon svg')).toHaveAttribute('width', '22');
  });

  it('is rendered in an RTL page without physical-direction attributes on the frame', () => {
    const { container } = render(<div dir="rtl"><RouterProvider routes={[]}><AppSidebar access={installationAdmin} canAccess={() => true} onRetryPermissions={vi.fn()} onNavigate={vi.fn()} mobileOpen /></RouterProvider></div>);
    expect(container.firstElementChild).toHaveAttribute('dir', 'rtl');
    expect(container.querySelector('aside')).toHaveClass('is-open');
  });
});

describe('AppSidebar Trade leaf «طرف‌حساب‌ها» (S2-3)', () => {
  const tradeReady = (permissions: string[], accessMode: 'ReadWrite' | 'ReadOnly' = 'ReadWrite') =>
    createTradeAccess({ status: 'ready', accessMode, permissions });

  function setupTrade(trade: TradeAccess | null) {
    const sidebar = (
      <RouterProvider routes={[]}>
        <AppSidebar access={installationAdmin} canAccess={() => true} onRetryPermissions={vi.fn()} onNavigate={vi.fn()} mobileOpen={false} />
      </RouterProvider>
    );
    return render(trade ? <TradeAccessContext.Provider value={trade}>{sidebar}</TradeAccessContext.Provider> : sidebar);
  }

  const openTrade = async () => {
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'بازرگانی خارجی' }));
    return user;
  };

  it('is hidden by default (no provider), while loading, on error and when the module is unavailable; the whole group (placeholder included) disappears', async () => {
    for (const trade of [
      null,
      createTradeAccess({ status: 'loading' }),
      createTradeAccess({ status: 'error' }),
      createTradeAccess({ status: 'unavailable', reason: 'module' }),
    ]) {
      const { unmount } = setupTrade(trade);
      expect(screen.queryByRole('button', { name: 'بازرگانی خارجی' })).not.toBeInTheDocument();
      expect(screen.queryByRole('link', { name: 'طرف‌حساب‌ها' })).not.toBeInTheDocument();
      expect(screen.queryByText('واردات و صادرات')).not.toBeInTheDocument();
      unmount();
    }
  });

  it('is hidden without trade.form.party.view even when the user holds other Trade codes, and even for an installation administrator without the code', async () => {
    setupTrade(tradeReady(['trade.form.party.create', 'trade.form.party.update']));
    expect(screen.queryByRole('button', { name: 'بازرگانی خارجی' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'طرف‌حساب‌ها' })).not.toBeInTheDocument();
  });

  it('shows a real link to /trade/parties when capabilities allow the view, in the existing «بازرگانی خارجی» group', async () => {
    setupTrade(tradeReady(['trade.form.party.view']));
    expect(screen.queryByRole('link', { name: 'طرف‌حساب‌ها' })).not.toBeInTheDocument(); // folded until clicked
    await openTrade();
    const link = screen.getByRole('link', { name: 'طرف‌حساب‌ها' });
    expect(link).toHaveAttribute('href', '/app/trade/parties');
    expect(link).not.toHaveAttribute('aria-current');
    expect(screen.getByText('واردات و صادرات').closest('[aria-disabled="true"]')).toBeTruthy();
    // It is shown on a read-only period too (viewing is allowed).
    expect(link.closest('li')?.closest('ul')?.id).toBe(screen.getByRole('button', { name: 'بازرگانی خارجی' }).getAttribute('aria-controls'));
  });

  it('marks the leaf active (aria-current) on the list, details and edit routes', async () => {
    for (const path of ['/app/trade/parties', '/app/trade/parties/3b1f5c70-1111-4000-8000-00000000a001', '/app/trade/parties/3b1f5c70-1111-4000-8000-00000000a001/edit']) {
      window.history.pushState(null, '', path);
      const { unmount } = setupTrade(tradeReady(['trade.form.party.view'], 'ReadOnly'));
      // Direct load never opens a group: the folded owner shows a dot, the click opens it.
      const group = screen.getByRole('button', { name: 'بازرگانی خارجی' });
      expect(group).toHaveAttribute('aria-expanded', 'false');
      expect(group.querySelector('.faranou-nav-group-dot')).not.toBeNull();
      await openTrade();
      const active = screen.getByRole('link', { name: 'طرف‌حساب‌ها' });
      expect(active).toHaveAttribute('aria-current', 'page');
      expect(active).toHaveClass('faranou-nav-active');
      expect(document.querySelectorAll('[aria-current="page"]')).toHaveLength(1);
      unmount();
    }
  });

  it('does not leak the English internal names or the route into the visible labels', async () => {
    setupTrade(tradeReady(['trade.form.party.view']));
    await openTrade();
    expect(screen.queryByText('trade', { exact: true })).not.toBeInTheDocument();
    expect(screen.queryByText('/trade/parties', { exact: true })).not.toBeInTheDocument();
  });
});

describe('AppSidebar Trade leaf «کالاها» (S2-4)', () => {
  const tradeReady = (permissions: string[], accessMode: 'ReadWrite' | 'ReadOnly' = 'ReadWrite') =>
    createTradeAccess({ status: 'ready', accessMode, permissions });

  function setupTrade(trade: TradeAccess | null) {
    const sidebar = (
      <RouterProvider routes={[]}>
        <AppSidebar access={installationAdmin} canAccess={() => true} onRetryPermissions={vi.fn()} onNavigate={vi.fn()} mobileOpen={false} />
      </RouterProvider>
    );
    return render(trade ? <TradeAccessContext.Provider value={trade}>{sidebar}</TradeAccessContext.Provider> : sidebar);
  }

  const openTrade = async () => {
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'بازرگانی خارجی' }));
    return user;
  };

  it('is hidden by default, while loading, on error and when the module is unavailable', async () => {
    for (const trade of [
      null,
      createTradeAccess({ status: 'loading' }),
      createTradeAccess({ status: 'error' }),
      createTradeAccess({ status: 'unavailable', reason: 'module' }),
    ]) {
      const { unmount } = setupTrade(trade);
      expect(screen.queryByRole('button', { name: 'بازرگانی خارجی' })).not.toBeInTheDocument();
      expect(screen.queryByRole('link', { name: 'کالاها' })).not.toBeInTheDocument();
      unmount();
    }
  });

  it('is hidden without trade.form.product.view (other Trade codes, even all Party codes, do not count)', async () => {
    setupTrade(tradeReady(['trade.form.product.create', 'trade.form.product.update', 'trade.form.party.view', 'trade.form.party.create']));
    await openTrade();
    expect(screen.queryByRole('link', { name: 'کالاها' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'طرف‌حساب‌ها' })).toBeInTheDocument();
  });

  it('shows a real link to /trade/products with the product view, independent of the party leaf, in the «بازرگانی خارجی» group', async () => {
    setupTrade(tradeReady(['trade.form.product.view']));
    expect(screen.queryByRole('link', { name: 'کالاها' })).not.toBeInTheDocument(); // folded until clicked
    await openTrade();
    const link = screen.getByRole('link', { name: 'کالاها' });
    expect(link).toHaveAttribute('href', '/app/trade/products');
    expect(link).not.toHaveAttribute('aria-current');
    expect(screen.queryByRole('link', { name: 'طرف‌حساب‌ها' })).not.toBeInTheDocument();
    expect(link.closest('li')?.closest('ul')?.id).toBe(screen.getByRole('button', { name: 'بازرگانی خارجی' }).getAttribute('aria-controls'));
    expect(screen.getByText('واردات و صادرات').closest('[aria-disabled="true"]')).toBeTruthy();
  });

  it('marks only the product leaf active on the list, details and edit routes (a read-only period too)', async () => {
    for (const path of ['/app/trade/products', '/app/trade/products/3b1f5c70-3333-4000-8000-00000000b001', '/app/trade/products/3b1f5c70-3333-4000-8000-00000000b001/edit']) {
      window.history.pushState(null, '', path);
      const { unmount } = setupTrade(tradeReady(['trade.form.product.view', 'trade.form.party.view'], 'ReadOnly'));
      await openTrade();
      const active = screen.getByRole('link', { name: 'کالاها' });
      expect(active).toHaveAttribute('aria-current', 'page');
      expect(active).toHaveClass('faranou-nav-active');
      expect(screen.getByRole('link', { name: 'طرف‌حساب‌ها' })).not.toHaveAttribute('aria-current');
      expect(document.querySelectorAll('[aria-current="page"]')).toHaveLength(1);
      unmount();
    }
  });

  it('does not leak the route into the visible labels', async () => {
    setupTrade(tradeReady(['trade.form.product.view']));
    await openTrade();
    expect(screen.queryByText('/trade/products', { exact: true })).not.toBeInTheDocument();
  });
});
