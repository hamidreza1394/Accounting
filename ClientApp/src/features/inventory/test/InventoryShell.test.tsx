import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { App } from '@/App';
import { resetFormsForTests } from '@/lib/formGuard';
import { can, type AccessSnapshot } from '@/lib/permissions';
import { antiforgeryRoute, company, contextBody, period, session, stubApi, type RouteHandler } from '@/test/api';
import { settingsErrors, type CodingSettings } from '../model';

/** The inventory settings page inside the REAL multi-tab shell, plus the module hint and the title comparison. */

const period1405 = period('p1', 'سال مالی ۱۴۰۵');
const companyA = company('a', 'شرکت الف', [period1405], '10101010101');

const settings = {
  settings: {
    separator: '-',
    autoCode: true,
    itemSerial: { enabled: true, kind: 'numeric', length: 4 },
    warehouseCodeLength: 2,
    storageCenterCodeLength: 2,
    rules: { allowManualCode: false, uniqueName: true, uniqueLatinName: false, allowRenameWithTransactions: true, lastLayerOnly: true },
    layers: [{ id: 'l1', title: 'گروه اصلی', kind: 'numeric', length: 2 }],
    attributes: [{ id: 'a1', title: 'رنگ', kind: 'numeric', length: 2, isTree: false, values: [{ id: 'v1', title: 'سفید', code: '01' }], levels: [] }],
  },
  saved: true,
  rowVersion: 'AAAAAAAAB9E=',
  copiedFromPeriodTitle: null,
  copiedFromRowVersion: null,
  locked: false,
  lockedAttributeIds: [],
  allowsWrites: true,
  periodTitle: 'سال مالی ۱۴۰۵',
  periodId: 'p1',
};

function stub(enabledModules: string[]) {
  const routes: Record<string, RouteHandler> = {
    ...antiforgeryRoute,
    'GET /api/v1/session': { status: 200, body: session },
    'GET /api/v1/context': {
      status: 200,
      body: contextBody({
        entry: 'directEntry',
        current: { company: { id: companyA.id, name: companyA.name, nationalId: companyA.nationalId, roleName: companyA.roleName }, fiscalPeriod: period1405 },
        companies: [companyA],
      }),
    },
    'GET /api/v1/companies/a/overview': { status: 200, body: { company: { ...companyA, fiscalPeriods: [period1405] } } },
    'GET /api/v1/me/permissions': {
      status: 200,
      body: {
        isInstallationAdministrator: true,
        company: { id: 'a', permissionCodes: ['inventory.settings.view', 'inventory.settings.edit'], enabledModules },
      },
    },
    'GET /api/v1/inventory/settings': { status: 200, body: settings },
  };
  return stubApi(routes);
}

function goTo(path: string) {
  act(() => {
    window.history.pushState(null, '', path);
    window.dispatchEvent(new PopStateEvent('popstate'));
  });
}

beforeEach(() => {
  window.history.replaceState(null, '', '/app/');
});
afterEach(() => {
  cleanup();
  window.history.pushState(null, '', '/app/');
  resetFormsForTests();
  vi.unstubAllGlobals();
});

describe('inventory settings in the workspace shell', () => {
  it('keeps an open attribute dialog inside its own tab, with its draft, while another tab is active', async () => {
    stub(['inventory']);
    const user = userEvent.setup();
    render(<App navigate={vi.fn()} />);
    await screen.findByRole('heading', { level: 1, name: /خوش آمدید/ });
    goTo('/app/inventory/settings');
    await user.click(await screen.findByRole('button', { name: /^مقادیر/ }, { timeout: 10000 }));
    const value = within(screen.getByRole('dialog')).getByRole('textbox', { name: 'عنوان مقدار ۱' });
    await user.type(value, ' براق');

    // Browser Back to the dashboard tab: the dialog leaves the screen together with its page.
    goTo('/app/');
    const pane = document.querySelector<HTMLElement>('[data-tab-pane="/inventory/settings"]')!;
    await waitFor(() => expect(pane.hidden).toBe(true));
    expect(screen.queryByRole('dialog')).toBeNull();
    // Escape belongs to the visible page now and must not throw the hidden draft away.
    await user.keyboard('{Escape}');

    goTo('/app/inventory/settings');
    const dialog = await screen.findByRole('dialog');
    expect(pane.contains(dialog)).toBe(true);
    expect(within(dialog).getByRole('textbox', { name: 'عنوان مقدار ۱' })).toHaveValue('سفید براق');
    // The modal gets the focus back from the page heading, and Escape works again.
    await waitFor(() => expect(document.activeElement).toBe(dialog));
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('shows the forbidden state, and asks the server nothing, when the module is off', async () => {
    const fetchMock = stub(['finance']);
    render(<App navigate={vi.fn()} />);
    await screen.findByRole('heading', { level: 1, name: /خوش آمدید/ });
    goTo('/app/inventory/settings');

    expect(await screen.findByRole('heading', { level: 1, name: /دسترسی/ }, { timeout: 10000 })).toBeInTheDocument();
    expect(fetchMock.mock.calls.some((call) => String(call[0]).includes('/inventory/settings'))).toBe(false);
  });
});

describe('inventory permission hints', () => {
  const access = (enabledModules: string[], isInstallationAdministrator: boolean): AccessSnapshot => ({
    status: 'ready',
    isInstallationAdministrator,
    companyId: 'a',
    companyCodes: ['inventory.settings.view', 'inventory.settings.create', 'inventory.settings.edit'],
    enabledModules,
  });

  it.each(['inventory.settings.view', 'inventory.settings.create', 'inventory.settings.edit'] as const)('%s needs the module of this company', (permission) => {
    for (const administrator of [false, true]) {
      expect(can(access(['inventory'], administrator), permission, 'a')).toBe(true);
      expect(can(access([], administrator), permission, 'a')).toBe(false);
      expect(can(access(['inventory'], administrator), permission, 'b')).toBe(false);
    }
  });
});

describe('duplicate titles are compared like the server (OrdinalIgnoreCase)', () => {
  const duplicatedTitles = (first: string, second: string) =>
    settingsErrors({
      layers: [first, second].map((title, i) => ({ key: String(i), id: null, title, kind: 'numeric', length: 2 })),
      attributes: [],
    } as unknown as CodingSettings).length > 0;

  it.each([
    ['Straße', 'STRASSE'],
    ['ﬁ', 'FI'],
    ['ı', 'I'],
    ['ſ', 'S'],
  ])('keeps %s and %s distinct', (first, second) => {
    expect(duplicatedTitles(first, second)).toBe(false);
  });

  it.each([
    ['Model', 'mODEL'],
    ['straße', 'STRAßE'],
    ['رنگ كالا', 'رنگ کالا'],
  ])('treats %s and %s as the same title', (first, second) => {
    expect(duplicatedTitles(first, second)).toBe(true);
  });
});
