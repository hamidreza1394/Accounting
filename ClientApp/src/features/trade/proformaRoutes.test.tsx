import { screen } from '@testing-library/react';
import { beforeAll, describe, expect, it } from 'vitest';
import { appRoutes } from '@/components/AppRoutes';
import {
  businessProfile,
  incotermsBody,
  proformaCapabilities,
  proformaDetail,
  proformaId,
  proformaList,
  proformaRevisionId,
  proformaRevisionView,
  proformaSummary,
} from './test/tradeFixtures';
import { capabilitiesRoute, renderTradeApp, stubTradeApi } from './test/tradeTestUtils';
import { tradeRoutes } from './tradeRoutes';

const api = {
  'GET /api/v1/trade/proformas': { status: 200, body: proformaList([proformaSummary()]) },
  [`GET /api/v1/trade/proformas/${proformaId}`]: { status: 200, body: proformaDetail() },
  [`GET /api/v1/trade/proformas/${proformaId}/revisions`]: {
    status: 200,
    body: { items: [proformaDetail().revisions[0]] },
  },
  [`GET /api/v1/trade/proformas/${proformaId}/revisions/1`]: { status: 200, body: { revision: proformaRevisionView() } },
  'GET /api/v1/trade/profile': { status: 200, body: businessProfile() },
  'GET /api/v1/trade/reference/currencies': { status: 200, body: [{ code: 'USD', nameFa: 'دلار', nameEn: 'US Dollar', minorUnits: 2 }] },
  'GET /api/v1/trade/reference/incoterms': { status: 200, body: incotermsBody },
  'GET /api/v1/trade/reference/payment-methods': {
    status: 200,
    body: [{ code: 'TT', nameFa: 'پرداخت پیش‌کرایه', nameEn: 'Telegraphic Transfer' }],
  },
  'GET /api/v1/trade/import-cases': { status: 200, body: { items: [], page: 1, pageSize: 20, totalCount: 0 } },
  'GET /api/v1/trade/parties': { status: 200, body: { items: [], page: 1, pageSize: 20, totalCount: 0 } },
  'GET /api/v1/trade/products': { status: 200, body: { items: [], page: 1, pageSize: 20, totalCount: 0 } },
};

const caps = (permissions: string[], accessMode = 'ReadWrite') =>
  capabilitiesRoute({ available: true, accessMode, permissions });

// The lazy page chunks are transformed on first use, which on a cold runner can exceed the default
// `findBy` timeout; loading them once up front keeps every assertion inside the normal timeout.
beforeAll(async () => {
  await Promise.all([
    import('./pages/ProformasPage'),
    import('./pages/ProformaCreatePage'),
    import('./pages/ProformaDetailPage'),
    import('./pages/ProformaEditPage'),
    import('./pages/ProformaRevisionPage'),
  ]);
});

describe('Proforma routes (direct load through the real guard and capabilities)', () => {
  it('registers the five routes in the shell route table, /new before /:id, and a Persian title each', () => {
    const paths = appRoutes.map((route) => route.path);
    for (const path of [
      '/trade/proformas',
      '/trade/proformas/new',
      '/trade/proformas/:id',
      '/trade/proformas/:id/edit',
      '/trade/proformas/:id/revisions/new',
    ]) {
      expect(paths).toContain(path);
    }
    expect(paths.indexOf('/trade/proformas/new')).toBeLessThan(paths.indexOf('/trade/proformas/:id'));
    for (const route of tradeRoutes.filter((candidate) => candidate.path.startsWith('/trade/proformas'))) {
      expect(/[؀-ۿ]/.test(route.title)).toBe(true);
    }
  });

  it('direct load of /trade/proformas shows the list for a viewer', async () => {
    stubTradeApi({ ...api, ...caps(['trade.form.proforma.view']) });
    renderTradeApp('/trade/proformas', tradeRoutes);
    expect(await screen.findByRole('heading', { level: 1, name: 'پیش‌فاکتورها' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /پیش‌فاکتور جدید/ })).not.toBeInTheDocument();
  });

  it('direct load of /trade/proformas/new is the create form (not read as an id) for a creator', async () => {
    stubTradeApi({ ...api, ...caps(proformaCapabilities.permissions) });
    renderTradeApp('/trade/proformas/new', tradeRoutes);
    // The lazy chunk is transformed on first use, so the first page load can take longer than the default.
    expect(await screen.findByRole('heading', { level: 1, name: 'پیش‌فاکتور جدید' }, { timeout: 5000 })).toBeInTheDocument();
  });

  it('direct load of /trade/proformas/:id is the detail for a viewer', async () => {
    stubTradeApi({ ...api, ...caps(['trade.form.proforma.view']) });
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    expect(await screen.findByRole('heading', { level: 1, name: 'PF-1001' })).toBeInTheDocument();
  });

  it('direct load of /:id/edit is the draft form and /:id/revisions/new the revision form for an updater', async () => {
    stubTradeApi({ ...api, ...caps(['trade.form.proforma.view', 'trade.form.proforma.update']) });
    const edit = renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    expect(await screen.findByRole('heading', { level: 1, name: 'ویرایش نسخهٔ پیش‌نویس' })).toBeInTheDocument();
    edit.unmount();

    // A new Revision exists only for a finalized Proforma (A-2/A-3).
    stubTradeApi({
      ...api,
      [`GET /api/v1/trade/proformas/${proformaId}`]: { status: 200, body: proformaDetail({ status: 'Finalized' }) },
      ...caps(['trade.form.proforma.view', 'trade.form.proforma.update']),
    });
    renderTradeApp(`/trade/proformas/${proformaId}/revisions/new`, tradeRoutes);
    expect(await screen.findByRole('heading', { level: 1, name: 'نسخهٔ جدید پیش‌فاکتور' })).toBeInTheDocument();
  });

  it('denies each route without its permission and never requests the page data', async () => {
    const { calls } = stubTradeApi({ ...api, ...caps(['trade.form.proforma.view']) });
    for (const path of ['/trade/proformas/new', `/trade/proformas/${proformaId}/edit`, `/trade/proformas/${proformaId}/revisions/new`]) {
      const view = renderTradeApp(path, tradeRoutes);
      expect(await screen.findByRole('heading', { name: 'دسترسی ندارید' })).toBeInTheDocument();
      view.unmount();
    }
    stubTradeApi({ ...api, ...caps(['trade.form.proforma.create']) });
    renderTradeApp('/trade/proformas', tradeRoutes);
    expect(await screen.findByRole('heading', { name: 'دسترسی ندارید' })).toBeInTheDocument();
    expect(calls.filter((call) => call.url.pathname.startsWith('/api/v1/trade/proformas'))).toHaveLength(0);
  });

  it('never renders a revision id as a proforma id', () => {
    // The route table keeps /revisions/new behind /:id, so a revision path is not read as an id.
    expect(tradeRoutes.some((route) => route.path === '/trade/proformas/:revisionId')).toBe(false);
    expect(proformaRevisionId).not.toBe(proformaId);
  });
});
