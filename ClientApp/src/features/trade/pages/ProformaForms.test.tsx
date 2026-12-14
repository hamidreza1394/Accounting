import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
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
  partyItem,
  partyList,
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

const openValidity = async () => {
  const button = await screen.findByRole('button', { name: 'تغییر اعتبار' }, { timeout: 5000 });
  await waitFor(() => expect(button).toBeEnabled());
  await userEvent.click(button);
};

// Only `Date` is faked, so timers and user events keep running.
const pinToday = (day: Date) => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(day);
};

describe('Proforma forms', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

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
    await openValidity();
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

  it('asks for a reason only when the draft validity date changes, and sends it', async () => {
    // Pinned away from the stored validity day (2027-03-20), so "today" is always a change.
    pinToday(new Date(2027, 0, 10, 12));
    const { calls } = stubTradeApi(api(proformaDetail(), { [`PUT ${base}`]: { status: 200, body: proformaDetail() } }));
    renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    await editHeading();
    expect(screen.queryByRole('textbox', { name: /دلیل تغییر تاریخ اعتبار/ })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /^تاریخ اعتبار/ }));
    await userEvent.click(await screen.findByRole('button', { name: 'امروز' }));
    const save = screen.getByRole('button', { name: /^ذخیره/ });
    expect(save).toBeDisabled();
    await userEvent.type(screen.getByRole('textbox', { name: /دلیل تغییر تاریخ اعتبار/ }), 'تمدید فروشنده');
    await userEvent.click(save);
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'ذخیره' }));
    await waitFor(() => expect(calls.some((call) => call.method === 'PUT')).toBe(true));
    expect(calls.find((call) => call.method === 'PUT')?.body).toMatchObject({ validityChangeReason: 'تمدید فروشنده' });
  });

  it('lists every recorded draft validity change with its reason', async () => {
    stubTradeApi(
      api(
        proformaDetail({
          validityChanges: [
            {
              revisionId: proformaDetail().revisions[0]!.id,
              previousValidUntil: '2027-05-20',
              newValidUntil: '2027-06-20',
              reason: 'تمدید فروشنده',
              changedByUserId: '3b1f5c70-5555-4000-8000-00000000c001',
              changedAtUtc: '2026-12-07T08:30:00',
            },
          ],
        }),
      ),
    );
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await userEvent.click(await screen.findByRole('tab', { name: 'نسخه‌ها' }, { timeout: 5000 }));
    const table = screen.getByRole('table', { name: 'تغییرات تاریخ اعتبار پیش‌نویس' });
    expect(within(table).getByText('تمدید فروشنده')).toBeInTheDocument();
  });

  const comparison = (from: number, to: number, changedFields: string[]) => ({
    status: 200,
    body: {
      proformaId,
      fromRevisionId: '3b1f5c70-bbbb-4000-8000-00000000f001',
      fromRevisionNumber: from,
      toRevisionId: '3b1f5c70-bbbb-4000-8000-00000000f003',
      toRevisionNumber: to,
      changedFields,
      from: proformaRevisionView({ revisionNumber: from }),
      to: proformaRevisionView({ revisionNumber: to }),
    },
  });

  const twoRevisions = {
    [`GET ${base}/revisions`]: {
      status: 200,
      body: { items: [proformaDetail().revisions[0], { ...proformaDetail().revisions[0], id: '3b1f5c70-bbbb-4000-8000-00000000f002', revisionNumber: 2 }] },
    },
  };

  const openCompare = async () => {
    await userEvent.click(await screen.findByRole('tab', { name: 'مقایسهٔ نسخه‌ها' }, { timeout: 5000 }));
    return { from: screen.getByRole('textbox', { name: 'نسخهٔ مبدأ' }), to: screen.getByRole('textbox', { name: 'نسخهٔ مقصد' }) };
  };

  const retype = async (field: HTMLElement, value: string) => {
    await userEvent.clear(field);
    await userEvent.type(field, value);
  };

  it.each([['۱', '۲'], ['١', '٢'], ['1', '2']])('compares revisions typed as %s and %s and names the fields in Persian', async (a, b) => {
    stubTradeApi(api(proformaDetail(), { ...twoRevisions, [`GET ${base}/revisions/1/compare/2`]: comparison(1, 2, ['validUntil', 'finalAmount', 'paymentPlan']) }));
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    const { from, to } = await openCompare();
    await retype(from, a);
    await retype(to, b);
    await userEvent.click(screen.getByRole('button', { name: 'مقایسه' }));
    expect(await screen.findByText(/تاریخ اعتبار، مبلغ نهایی، برنامهٔ پرداخت/)).toBeInTheDocument();
  });

  it('ignores a comparison answer that arrives after a newer one', async () => {
    let release: () => void = () => undefined;
    stubTradeApi(
      api(proformaDetail(), {
        ...twoRevisions,
        [`GET ${base}/revisions/1/compare/2`]: () =>
          new Promise((resolve) => {
            release = () => resolve(comparison(1, 2, ['currencyCode']));
          }),
        [`GET ${base}/revisions/1/compare/3`]: comparison(1, 3, ['incotermCode']),
      }),
    );
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    const { from, to } = await openCompare();
    await retype(from, '1');
    await retype(to, '2');
    await userEvent.click(screen.getByRole('button', { name: 'مقایسه' }));
    await retype(to, '3');
    await userEvent.click(screen.getByRole('button', { name: 'مقایسه' }));
    await screen.findByText(/زمینه‌های متفاوت: Incoterm/);
    await act(async () => {
      release();
      await new Promise((resolve) => setTimeout(resolve, 20));
    });
    expect(screen.getByText(/زمینه‌های متفاوت: Incoterm/)).toBeInTheDocument();
  });

  it('keeps the finalize dialog open and shows the refusal inside it', async () => {
    stubTradeApi(api(proformaDetail(), { [`POST ${base}/finalize`]: { status: 500 } }));
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    const open = await screen.findByRole('button', { name: 'نهایی‌کردن نسخهٔ جاری' }, { timeout: 5000 });
    await waitFor(() => expect(open).toBeEnabled());
    await userEvent.click(open);
    const dialog = screen.getByRole('alertdialog');
    await userEvent.click(within(dialog).getByRole('button', { name: 'نهایی‌کردن' }));
    expect(await within(dialog).findByRole('alert')).toBeInTheDocument();
  });

  it('keeps the typed reason and shows a general refusal inside the validity dialog', async () => {
    stubTradeApi(api(proformaDetail({ status: 'Finalized' }), { [`POST ${base}/validity-changes`]: { status: 500 } }));
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await openValidity();
    const dialog = screen.getByRole('dialog');
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^دلیل/ }), 'تمدید');
    await userEvent.click(within(dialog).getByRole('button', { name: 'ثبت تغییر اعتبار' }));
    expect(await within(dialog).findByRole('alert')).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /^دلیل/ })).toHaveValue('تمدید');
  });

  it.each(['new', `${proformaId}/edit`, `${proformaId}/revisions/new`])('does not treat an empty reference list as loaded on %s', async (path) => {
    let attempts = 0;
    stubTradeApi(
      api(proformaDetail(path.endsWith('revisions/new') ? { status: 'Finalized' } : {}), {
        'GET /api/v1/trade/reference/currencies': () =>
          ++attempts === 1 ? { status: 200, body: [] } : { status: 200, body: [{ code: 'USD', nameFa: 'دلار', nameEn: 'US Dollar', minorUnits: 2 }] },
      }),
    );
    renderTradeApp(`/trade/proformas/${path}`, tradeRoutes);
    await userEvent.click(await screen.findByRole('button', { name: 'بارگیری دوبارهٔ فهرست‌ها' }, { timeout: 5000 }));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'بارگیری دوبارهٔ فهرست‌ها' })).not.toBeInTheDocument());
  });

  it('names why a validity change was refused, even for a field the dialog has no input for', async () => {
    stubTradeApi(api(proformaDetail({ status: 'Finalized' }), { [`POST ${base}/validity-changes`]: invalid({ changeReason: ['تاریخ تغییری نکرده است'] }) }));
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await openValidity();
    const dialog = screen.getByRole('dialog');
    await userEvent.click(within(dialog).getByRole('button', { name: 'ثبت تغییر اعتبار' }));
    expect(await within(dialog).findByText(/تاریخ تغییری نکرده است/)).toBeInTheDocument();
  });

  it('accepts Persian and Arabic digits in the number fields', async () => {
    stubTradeApi(api());
    renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    await editHeading();
    const quantity = screen.getByRole('textbox', { name: /^مقدار/ });
    await retype(quantity, '۱۲٣');
    expect(quantity).toHaveValue('123');
  });

  it.each([['-۵', '-5'], ['1,5', '1,5'], ['۵abc', '5abc']])('keeps invalid number text %s visible instead of rewriting it', async (typed, shown) => {
    stubTradeApi(api());
    renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    await editHeading();
    const quantity = screen.getByRole('textbox', { name: /^مقدار/ });
    await retype(quantity, typed);
    expect(quantity).toHaveValue(shown);
  });

  it('drops invisible direction marks that come with pasted Persian text', async () => {
    stubTradeApi(api());
    renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    await editHeading();
    const quantity = screen.getByRole('textbox', { name: /^مقدار/ });
    await retype(quantity, '\u200F۱۲\u200C\u200E');
    expect(quantity).toHaveValue('12');
  });

  it.each([
    ['۱٬۵', '1٬5'],
    ['۱٬۵۰۰', '1٬500'],
    ['1,500', '1,500'],
    ['1 5', '1 5'],
    ['-۵', '-5'],
  ])('never drops a separator from %s: typed or pasted it stays visible and blocks saving', async (typed, shown) => {
    stubTradeApi(api());
    renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    await editHeading();
    const quantity = screen.getByRole('textbox', { name: /^مقدار/ });
    await retype(quantity, typed);
    expect(quantity).toHaveValue(shown);
    expect(screen.getByRole('button', { name: /^ذخیره/ })).toBeDisabled();
    await userEvent.clear(quantity);
    await userEvent.paste(typed);
    expect(quantity).toHaveValue(shown);
    expect(screen.getByRole('button', { name: /^ذخیره/ })).toBeDisabled();
  });

  it.each(['۱۲٫۵', '١٢٫٥', '\u061C\u200F۱۲٫۵\u200E'])('sends the pasted decimal %s as 12.5', async (pasted) => {
    const { calls } = stubTradeApi(api(proformaDetail(), { [`PUT ${base}`]: { status: 200, body: proformaDetail() } }));
    renderTradeApp(`/trade/proformas/${proformaId}/edit`, tradeRoutes);
    await editHeading();
    const quantity = screen.getByRole('textbox', { name: /^مقدار/ });
    await userEvent.clear(quantity);
    await userEvent.paste(pasted);
    expect(quantity).toHaveValue('12.5');
    await userEvent.click(screen.getByRole('button', { name: /^ذخیره/ }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'ذخیره' }));
    await waitFor(() => expect(calls.some((call) => call.method === 'PUT')).toBe(true));
    expect(calls.find((call) => call.method === 'PUT')?.body).toMatchObject({ lines: [{ quantity: '12.5' }] });
  });

  const never = () => new Promise<never>(() => undefined);

  it('keeps the validity change disabled until the terms are loaded', async () => {
    stubTradeApi(api(proformaDetail({ status: 'Finalized' }), { [`GET ${base}/revisions/1`]: never }));
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    expect(await screen.findByRole('button', { name: 'تغییر اعتبار' }, { timeout: 5000 })).toBeDisabled();
  });

  it('disables the validity change while the terms on screen are of another version', async () => {
    let detail = proformaDetail({ status: 'Finalized', rowVersion: 'AAAAAAAAAAE=' });
    let reads = 0;
    stubTradeApi(
      api(detail, {
        [`GET ${base}`]: () => ({ status: 200, body: detail }),
        [`GET ${base}/revisions/1`]: () => (++reads === 1 ? { status: 200, body: { revision: proformaRevisionView() } } : never()),
      }),
    );
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    const button = await screen.findByRole('button', { name: 'تغییر اعتبار' }, { timeout: 5000 });
    await waitFor(() => expect(button).toBeEnabled());
    detail = proformaDetail({ status: 'Finalized', rowVersion: 'AAAAAAAAAAI=' });
    act(() => invalidateProformaList());
    await waitFor(() => expect(button).toBeDisabled());
  });

  it('keeps the entered date and the reviewed version when a re-read arrives under the validity dialog', async () => {
    pinToday(new Date(2027, 0, 10, 12));
    let detail = proformaDetail({ status: 'Finalized', rowVersion: 'AAAAAAAAAAE=' });
    const { calls } = stubTradeApi(
      api(detail, {
        [`GET ${base}`]: () => ({ status: 200, body: detail }),
        [`POST ${base}/validity-changes`]: { status: 200, body: proformaDetail({ status: 'Finalized' }) },
      }),
    );
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await openValidity();
    const dialog = screen.getByRole('dialog');
    await userEvent.click(within(dialog).getByRole('button', { name: /^تاریخ اعتبار/ }));
    await userEvent.click(await screen.findByRole('button', { name: 'امروز' }));
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^دلیل/ }), 'تمدید');
    detail = proformaDetail({ status: 'Finalized', rowVersion: 'AAAAAAAAAAI=', validUntil: '2027-07-01' });
    const reads = () => calls.filter((call) => call.url.pathname === base).length;
    const before = reads();
    await act(async () => {
      invalidateProformaList();
      await new Promise((resolve) => setTimeout(resolve, 20));
    });
    expect(reads()).toBeGreaterThan(before);
    await userEvent.click(within(dialog).getByRole('button', { name: 'ثبت تغییر اعتبار' }));
    await waitFor(() => expect(calls.some((call) => call.method === 'POST')).toBe(true));
    expect(calls.find((call) => call.method === 'POST')?.body).toMatchObject({
      validUntil: '2027-01-10',
      reason: 'تمدید',
      rowVersion: 'AAAAAAAAAAE=',
    });
  });

  const compareOneAndTwo = async () => {
    const { from, to } = await openCompare();
    await retype(from, '1');
    await retype(to, '2');
    await userEvent.click(screen.getByRole('button', { name: 'مقایسه' }));
  };

  it('clears a shown comparison when the data is refreshed and can compare again', async () => {
    stubTradeApi(api(proformaDetail(), { ...twoRevisions, [`GET ${base}/revisions/1/compare/2`]: comparison(1, 2, ['currencyCode']) }));
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await compareOneAndTwo();
    await screen.findByText(/زمینه‌های متفاوت/);
    act(() => invalidateProformaList());
    await waitFor(() => expect(screen.queryByText(/زمینه‌های متفاوت/)).not.toBeInTheDocument());
    await compareOneAndTwo();
    expect(await screen.findByText(/زمینه‌های متفاوت/)).toBeInTheDocument();
  });

  it('clears a comparison error when the data is refreshed', async () => {
    stubTradeApi(api(proformaDetail(), { ...twoRevisions, [`GET ${base}/revisions/1/compare/2`]: { status: 500 } }));
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await compareOneAndTwo();
    await screen.findByRole('alert');
    act(() => invalidateProformaList());
    await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument());
  });

  it('drops a comparison answer that was requested before the data was refreshed', async () => {
    let release: () => void = () => undefined;
    stubTradeApi(
      api(proformaDetail(), {
        ...twoRevisions,
        [`GET ${base}/revisions/1/compare/2`]: () =>
          new Promise((resolve) => {
            release = () => resolve(comparison(1, 2, ['currencyCode']));
          }),
      }),
    );
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await compareOneAndTwo();
    act(() => invalidateProformaList());
    await act(async () => {
      release();
      await new Promise((resolve) => setTimeout(resolve, 20));
    });
    expect(screen.queryByText(/زمینه‌های متفاوت/)).not.toBeInTheDocument();
  });

  const refusedCreate = async (response: StubHandler) => {
    stubTradeApi(
      api(proformaDetail(), {
        'GET /api/v1/trade/import-cases': { status: 200, body: importCaseList([importCaseSummary()]) },
        [`GET /api/v1/trade/import-cases/${importCaseId}`]: { status: 200, body: importCaseDetail() },
        'GET /api/v1/trade/parties': { status: 200, body: partyList([partyItem()]) },
        'GET /api/v1/trade/products': { status: 200, body: productList([productItem()]) },
        'POST /api/v1/trade/proformas': response,
      }),
    );
    renderTradeApp('/trade/proformas/new', tradeRoutes);
    await userEvent.type(await screen.findByRole('textbox', { name: /^شمارهٔ پیش‌فاکتور/ }, { timeout: 5000 }), 'PF-1');
    await userEvent.click(screen.getByRole('combobox', { name: /پروندهٔ واردات/ }));
    await userEvent.click(await screen.findByRole('option', { name: new RegExp(importCaseSummary().caseNumberDisplay) }));
    await userEvent.click(screen.getByRole('combobox', { name: /فروشنده/ }));
    await userEvent.click(await screen.findByRole('option', { name: new RegExp(partyItem().code) }));
    await userEvent.click(screen.getByRole('button', { name: /^تاریخ اعتبار/ }));
    await userEvent.click(await screen.findByRole('button', { name: 'امروز' }));
    await userEvent.selectOptions(screen.getByRole('combobox', { name: /^ارز/ }), 'USD');
    await userEvent.click(screen.getByRole('button', { name: 'افزودن کالا' }));
    await userEvent.click(screen.getByRole('combobox', { name: 'کالای ردیف 1' }));
    await userEvent.click(await screen.findByRole('option', { name: new RegExp(productItem().name) }));
    await userEvent.type(screen.getByRole('textbox', { name: /^مقدار/ }), '1');
    await userEvent.type(screen.getByRole('textbox', { name: /^فی/ }), '1');
    await userEvent.type(screen.getByRole('textbox', { name: /^مبلغ نهایی/ }), '1');
    await userEvent.click(screen.getByRole('button', { name: 'افزودن مرحلهٔ پرداخت' }));
    await userEvent.selectOptions(screen.getByRole('combobox', { name: /^روش پرداخت/ }), 'TT');
    await userEvent.type(screen.getByRole('textbox', { name: /^درصد/ }), '100');
    await userEvent.click(screen.getByRole('button', { name: 'ثبت پیش‌فاکتور' }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'ثبت' }));
    return screen.getByRole('textbox', { name: /^شمارهٔ پیش‌فاکتور/ });
  };

  it('retires the duplicate-number error once the number is edited', async () => {
    const number = await refusedCreate({ status: 409, body: { status: 409, detail: 'trade_proforma_number_duplicate' } });
    await waitFor(() => expect(number).toHaveAttribute('aria-invalid', 'true'));
    await userEvent.type(number, '2');
    expect(number).not.toHaveAttribute('aria-invalid');
    expect(screen.queryByText(/پیش‌تر/)).not.toBeInTheDocument();
  });

  it('keeps unrelated field errors when the number is edited', async () => {
    const number = await refusedCreate(invalid({ proformaNumber: ['خطای شماره'], finalAmount: ['خطای مبلغ'] }));
    await screen.findByText('خطای شماره');
    await userEvent.type(number, '2');
    expect(screen.queryByText('خطای شماره')).not.toBeInTheDocument();
    expect(screen.getByText('خطای مبلغ')).toBeInTheDocument();
  });

  const conflict: StubHandler = { status: 409, body: { status: 409, detail: 'trade_concurrency_conflict' } };
  const freshVersion = 'AAAAAAAAAAI=';

  const conflictCases = [
    { page: 'edit', path: `${proformaId}/edit`, write: `PUT ${base}`, status: 'Draft', movedTo: 'Finalized', save: /^ذخیره/, confirm: 'ذخیره' },
    { page: 'revision', path: `${proformaId}/revisions/new`, write: `POST ${base}/revisions`, status: 'Finalized', movedTo: 'Draft', save: 'ثبت نسخهٔ جدید', confirm: 'ثبت نسخهٔ جدید' },
  ] as const;

  /** Opens the form, types an amount, and gets the first save refused with a concurrency conflict. */
  const conflicted = async (setup: (typeof conflictCases)[number], after: Partial<ReturnType<typeof proformaDetail>> = {}) => {
    let detail = proformaDetail({ status: setup.status });
    let amount = '1000';
    let writes = 0;
    const stub = stubTradeApi(
      api(detail, {
        [`GET ${base}`]: () => ({ status: 200, body: detail }),
        [`GET ${base}/revisions/1`]: () => ({ status: 200, body: { revision: proformaRevisionView({ finalAmount: amount }) } }),
        [setup.write]: () => (++writes === 1 ? conflict : { status: 200, body: detail }),
      }),
    );
    renderTradeApp(`/trade/proformas/${setup.path}`, tradeRoutes);
    const field = await screen.findByRole('textbox', { name: /^مبلغ نهایی/ }, { timeout: 5000 });
    await userEvent.clear(field);
    await userEvent.type(field, '1500');
    if (setup.page === 'revision') await userEvent.type(screen.getByRole('textbox', { name: /^دلیل تغییر/ }), 'اصلاح قیمت');
    const send = async () => {
      await userEvent.click(screen.getByRole('button', { name: setup.save }));
      await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: setup.confirm }));
    };
    await send();
    detail = proformaDetail({ status: setup.status, rowVersion: freshVersion, ...after });
    amount = '2000';
    const written = () => stub.calls.filter((call) => `${call.method} ${call.url.pathname}` === setup.write);
    return { field, send, written };
  };

  const keepMine = 'دریافت نسخهٔ تازه و حفظ ویرایش‌های من';

  it.each(conflictCases)('reloads the row version after a conflict on $page, keeping the inputs and warning', async (setup) => {
    const { field, send, written } = await conflicted(setup);
    await userEvent.click(await screen.findByRole('button', { name: keepMine }));
    expect(await screen.findByText(/توسط کاربر دیگری تغییر کرده بود/)).toBeInTheDocument();
    expect(field).toHaveValue('1500');
    await send();
    await waitFor(() => expect(written()).toHaveLength(2));
    expect(written()[1]?.body).toMatchObject({ rowVersion: freshVersion, finalAmount: '1500' });
  });

  it.each(conflictCases)('shows the server values on $page only after discarding is confirmed', async (setup) => {
    const { field } = await conflicted(setup);
    await userEvent.click(await screen.findByRole('button', { name: 'نمایش مقادیر تازه' }));
    expect(field).toHaveValue('1500');
    await userEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'کنار گذاشتن ویرایش‌های من' }));
    await waitFor(() => expect(field).toHaveValue('2000'));
  });

  it.each(conflictCases)('refuses to save on $page when the reloaded proforma is no longer editable', async (setup) => {
    const { field } = await conflicted(setup, { status: setup.movedTo });
    await userEvent.click(await screen.findByRole('button', { name: keepMine }));
    expect(await screen.findByText(/امکان ذخیره وجود ندارد/)).toBeInTheDocument();
    expect(field).toHaveValue('1500');
    expect(screen.getByRole('button', { name: setup.save })).toBeDisabled();
    expect(screen.queryByText(/بازنویسی می‌کند/)).not.toBeInTheDocument();
  });

  it.each(conflictCases)('shows the case and seller as read-only on $page', async (setup) => {
    stubTradeApi(api(proformaDetail({ status: setup.status })));
    renderTradeApp(`/trade/proformas/${setup.path}`, tradeRoutes);
    await screen.findByRole('textbox', { name: /^مبلغ نهایی/ }, { timeout: 5000 });
    expect(screen.getByRole('textbox', { name: /^پروندهٔ واردات/ })).toHaveAttribute('readonly');
    expect(screen.getByRole('textbox', { name: /^فروشنده/ })).toHaveAttribute('readonly');
    expect(screen.queryByRole('combobox', { name: /پروندهٔ واردات|فروشنده/ })).not.toBeInTheDocument();
  });

  it('starts every validity change with an empty reason', async () => {
    stubTradeApi(api(proformaDetail({ status: 'Finalized' })));
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await openValidity();
    await userEvent.type(within(screen.getByRole('dialog')).getByRole('textbox', { name: /^دلیل/ }), 'تمدید');
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'بازگشت' }));
    await openValidity();
    expect(within(screen.getByRole('dialog')).getByRole('textbox', { name: /^دلیل/ })).toHaveValue('');
  });

  it('disables comparing while there is only one revision', async () => {
    stubTradeApi(api());
    renderTradeApp(`/trade/proformas/${proformaId}`, tradeRoutes);
    await userEvent.click(await screen.findByRole('tab', { name: 'مقایسهٔ نسخه‌ها' }, { timeout: 5000 }));
    expect(screen.getByRole('button', { name: 'مقایسه' })).toBeDisabled();
    expect(screen.getByText(/دست‌کم دو نسخه/)).toBeInTheDocument();
  });
});
