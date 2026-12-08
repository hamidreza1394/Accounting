import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeAll, describe, expect, it } from 'vitest';
import {
  businessProfile,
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
  await Promise.all([import('./ProformaEditPage'), import('./ProformaRevisionPage'), import('./ProformaDetailPage')]);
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
});
