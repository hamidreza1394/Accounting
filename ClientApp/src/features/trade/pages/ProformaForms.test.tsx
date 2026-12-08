import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, describe, expect, it } from 'vitest';
import {
  businessProfile,
  importCaseDetail,
  importCaseId,
  importCaseList,
  importCaseSummary,
  incotermsBody,
  proformaCapabilities,
  proformaDetail,
  proformaId,
  proformaRevisionView,
  productList,
  productItem,
} from '../test/tradeFixtures';
import { capabilitiesRoute, renderTradeApp, stubTradeApi, type StubHandler } from '../test/tradeTestUtils';
import { tradeRoutes } from '../tradeRoutes';
import { invalidateProformaList } from '../lib/proformaListRefresh';

const base = `/api/v1/trade/proformas/${proformaId}`;
const api = (detail = proformaDetail(), extra: Record<string, StubHandler> = {}) => ({
  ...capabilitiesRoute(proformaCapabilities),
  [`GET ${base}`]: { status: 200, body: detail },
  [`GET ${base}/revisions`]: { status: 200, body: { items: [detail.revisions[0]] } },
  [`GET ${base}/revisions/1`]: { status: 200, body: { revision: proformaRevisionView() } },
  'GET /api/v1/trade/profile': { status: 200, body: businessProfile() },
  'GET /api/v1/trade/reference/currencies': { status: 200, body: [{ code: 'USD', nameFa: 'دلار', nameEn: 'US Dollar', minorUnits: 2 }] },
  'GET /api/v1/trade/reference/incoterms': { status: 200, body: incotermsBody },
  'GET /api/v1/trade/reference/payment-methods': { status: 200, body: [{ code: 'TT', nameFa: 'حواله', nameEn: 'TT' }] },
  ...extra,
});

const invalid = (errors: Record<string, string[]>): StubHandler => ({
  status: 400,
  body: { title: 'One or more validation errors occurred.', status: 400, errors },
});

beforeAll(async () => {
  await Promise.all([import('./ProformaEditPage'), import('./ProformaRevisionPage'), import('./ProformaDetailPage'), import('./ProformaCreatePage')]);
});

const editHeading = () => screen.findByRole('heading', { level: 1, name: 'ویرایش نسخهٔ پیش‌نویس' }, { timeout: 5000 });

describe('Proforma forms', () => {
  it('leaves an unchanged draft edit without asking about unsaved changes', async () => {
    stubTradeApi(api());
    renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    await editHeading();
    await userEvent.click(screen.getByRole('button', { name: 'انصراف' }));
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    await waitFor(() => expect(window.location.pathname).toBe(`/app/trade/proformas/${proformaId}`));
  });

  it('shows each server validation message on its own field and closes the confirmation', async () => {
    stubTradeApi(
      api(proformaDetail(), {
        [`PUT ${base}`]: invalid({ 'lines[0].quantity': ['خطای مقدار ردیف'], validUntil: ['خطای تاریخ'] }),
      }),
    );
    renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    await editHeading();
    await userEvent.click(screen.getByRole('button', { name: /^ذخیره/ }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'ذخیره' }));
    expect(await screen.findByText('خطای مقدار ردیف')).toBeInTheDocument();
    expect(screen.getByText('خطای تاریخ')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^مقدار/ })).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByRole('textbox', { name: /^فی/ })).not.toHaveAttribute('aria-invalid');
  });

  it('shows the server message of a refused validity change inside the dialog', async () => {
    const finalized = proformaDetail({ status: 'Finalized' });
    stubTradeApi(api(finalized, { [`POST ${base}/validity-changes`]: invalid({ reason: ['خطای دلیل'] }) }));
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await userEvent.click(await screen.findByRole('button', { name: 'تغییر اعتبار' }, { timeout: 5000 }));
    const dialog = screen.getByRole('dialog');
    await userEvent.click(within(dialog).getByRole('button', { name: 'ثبت تغییر اعتبار' }));
    expect(await within(dialog).findByText('خطای دلیل')).toBeInTheDocument();
  });

  it('takes the unit of a product picked from the search results', async () => {
    stubTradeApi(
      api(proformaDetail(), {
        'GET /api/v1/trade/products': {
          status: 200,
          body: productList([productItem({ id: '3b1f5c70-3333-4000-8000-00000000b002', name: 'جو', baseUnitCode: 'TNE' })]),
        },
      }),
    );
    renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    await editHeading();
    await userEvent.click(screen.getByRole('button', { name: 'افزودن کالا' }));
    await userEvent.click(screen.getByRole('combobox', { name: 'کالای ردیف 2' }));
    await userEvent.click(await screen.findByRole('option', { name: /جو/ }));
    expect(screen.getByDisplayValue('TNE')).toBeInTheDocument();
  });

  it('re-reads an open detail after the Proforma was changed elsewhere in the workspace', async () => {
    const { calls } = stubTradeApi(api());
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await screen.findByRole('heading', { level: 1, name: 'PF-1001' }, { timeout: 5000 });
    const reads = () => calls.filter((call) => call.url.pathname === base).length;
    const before = reads();
    act(() => invalidateProformaList());
    await waitFor(() => expect(reads()).toBeGreaterThan(before));
  });

  it('flags a quantity the server would refuse', async () => {
    stubTradeApi(api());
    renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    await editHeading();
    const quantity = screen.getByRole('textbox', { name: /^مقدار/ });
    for (const refused of ['1000000000.5', '1.0000001']) {
      await userEvent.clear(quantity);
      await userEvent.type(quantity, refused);
      expect(screen.getByRole('button', { name: /^ذخیره/ })).toBeDisabled();
    }
    await userEvent.clear(quantity);
    await userEvent.type(quantity, '1000000000.000000');
    expect(screen.getByRole('button', { name: /^ذخیره/ })).toBeEnabled();
  });

  it('finalizes with the row version the reviewer saw, not one that arrived under the open dialog', async () => {
    let detail = proformaDetail({ rowVersion: 'AAAAAAAAAAE=' });
    const { calls } = stubTradeApi(
      api(detail, {
        [`GET ${base}`]: () => ({ status: 200, body: detail }),
        [`POST ${base}/finalize`]: { status: 200, body: proformaDetail({ status: 'Finalized' }) },
      }),
    );
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    const open = await screen.findByRole('button', { name: 'نهایی‌کردن نسخهٔ جاری' }, { timeout: 5000 });
    await waitFor(() => expect(open).toBeEnabled());
    await userEvent.click(open);
    detail = proformaDetail({ rowVersion: 'AAAAAAAAAAI=' });
    const reads = () => calls.filter((call) => call.url.pathname === base).length;
    const before = reads();
    act(() => invalidateProformaList());
    await waitFor(() => expect(reads()).toBeGreaterThan(before));
    await userEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'نهایی‌کردن' }));
    await waitFor(() => expect(calls.some((call) => call.url.pathname === `${base}/finalize`)).toBe(true));
    expect(calls.find((call) => call.url.pathname === `${base}/finalize`)?.body).toMatchObject({ rowVersion: 'AAAAAAAAAAE=' });
  });

  it('offers a retry when a required reference list fails to load', async () => {
    let attempts = 0;
    const { calls } = stubTradeApi(
      api(proformaDetail(), {
        'GET /api/v1/trade/reference/currencies': () =>
          ++attempts === 1 ? { status: 500 } : { status: 200, body: [{ code: 'USD', nameFa: 'دلار', nameEn: 'US Dollar', minorUnits: 2 }] },
      }),
    );
    renderTradeApp('/trade/proformas/new', tradeRoutes);
    await userEvent.click(await screen.findByRole('button', { name: 'بارگیری دوبارهٔ فهرست‌ها' }, { timeout: 5000 }));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'بارگیری دوبارهٔ فهرست‌ها' })).not.toBeInTheDocument());
    expect(calls.filter((call) => call.url.pathname.endsWith('/reference/currencies')).length).toBe(2);
  });

  it('applies the item cap of the profile version recorded on the picked case', async () => {
    stubTradeApi(
      api(proformaDetail(), {
        'GET /api/v1/trade/import-cases': { status: 200, body: importCaseList([importCaseSummary()]) },
        [`GET /api/v1/trade/import-cases/${importCaseId}`]: { status: 200, body: importCaseDetail({ profileVersion: 2 }) },
        'GET /api/v1/trade/profile/versions/2': { status: 200, body: businessProfile({ profileVersion: 2, maxItemsPerProforma: 7 }) },
      }),
    );
    renderTradeApp('/trade/proformas/new', tradeRoutes);
    await userEvent.click(await screen.findByRole('combobox', { name: /پروندهٔ واردات/ }, { timeout: 5000 }));
    await userEvent.click(await screen.findByRole('option', { name: new RegExp(importCaseSummary().caseNumberDisplay) }));
    expect(await screen.findByText(/هر پیش‌فاکتور در این شرکت: ۷ ردیف|هر پیش‌فاکتور این پرونده: ۷ ردیف/)).toBeInTheDocument();
  });
});
