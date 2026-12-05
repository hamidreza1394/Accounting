import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';
import { createTradeAccess } from '../access/TradeAccess';
import { importCaseDetail, problem, productItem, productList } from '../test/tradeFixtures';
import { onUnauthenticated, renderTradePage, stubTradeApi } from '../test/tradeTestUtils';
import { setImportCaseFlash } from '../lib/importCaseFlash';
import { ImportCaseDetailPage } from './ImportCaseDetailPage';

const caseId = '3b1f5c70-7777-4000-8000-00000000e001';
const detailPath = `GET /api/v1/trade/import-cases/${caseId}`;
const productsPath = 'GET /api/v1/trade/products';

const viewOnlyAccess = createTradeAccess({
  status: 'ready',
  accessMode: 'ReadWrite',
  permissions: ['trade.form.import-case.view'],
});
const updaterAccess = createTradeAccess({
  status: 'ready',
  accessMode: 'ReadWrite',
  permissions: ['trade.form.import-case.view', 'trade.form.import-case.update'],
});

const render = (access = updaterAccess) =>
  renderTradePage(<ImportCaseDetailPage onUnauthenticated={onUnauthenticated} />, `/trade/import-cases/${caseId}`, '/trade/import-cases/:id', access);

async function pickOption(user: ReturnType<typeof userEvent.setup>, name: RegExp) {
  const option = await screen.findByRole('option', { name });
  await waitFor(() => expect(option).not.toHaveAttribute('aria-disabled'));
  await user.click(option);
}

describe('ImportCaseDetailPage', () => {
  beforeEach(() => {
    onUnauthenticated.mockReset();
    onUnauthenticated.mockReturnValue(false);
  });

  it('shows the summary, the goods table and the full change history', async () => {
    stubTradeApi({
      [detailPath]: {
        status: 200,
        body: importCaseDetail({
          itemHistory: [
            ...importCaseDetail().itemHistory,
            {
              sequence: 2,
              kind: 'Replaced',
              lineNumber: 1,
              previousProduct: { productId: '3b1f5c70-3333-4000-8000-00000000b001', code: 'PRD-001', name: 'گندم دوروم', hsCode: '1001.19' },
              newProduct: { productId: '3b1f5c70-4444-4000-8000-00000000b002', code: 'PRD-002', name: 'ذرت', hsCode: null },
              reason: 'کالای اشتباه بارگیری شد',
              occurredAtUtc: '2026-12-05T09:00:00',
            },
          ],
        }),
      },
    });
    render(viewOnlyAccess);

    expect(await screen.findByRole('heading', { level: 1, name: /FM-3001/ })).toBeInTheDocument();
    const facts = screen.getByRole('region', { name: 'خلاصهٔ پرونده' });
    expect(within(facts).getByText(/از ۳/)).toBeInTheDocument();

    const goods = screen.getByRole('table', { name: 'کالاهای پرونده' });
    expect(goods).toHaveTextContent('PRD-001');
    expect(goods).toHaveTextContent('گندم دوروم');
    expect(within(goods).queryByRole('button', { name: /اصلاح/ })).not.toBeInTheDocument();

    const history = screen.getByRole('list', { name: 'تاریخچهٔ تغییرات کالاهای پرونده' });
    expect(history).toHaveTextContent('افزودن کالا ردیف ۱');
    expect(history).toHaveTextContent('اصلاح کالا ردیف ۱');
    expect(history).toHaveTextContent('دلیل: کالای اشتباه بارگیری شد');
    // Newest first: the replacement appears before the creation line.
    const items = within(history).getAllByRole('listitem');
    expect(items[0]).toHaveTextContent('اصلاح کالا ردیف ۱');
  });

  it('offers the goods changes to an updater and posts the replacement with its reason', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({
      [detailPath]: { status: 200, body: importCaseDetail() },
      [productsPath]: { status: 200, body: productList([productItem({ id: '3b1f5c70-4444-4000-8000-00000000b002', code: 'PRD-002', name: 'ذرت' })]) },
      [`PUT /api/v1/trade/import-cases/${caseId}/items/1`]: {
        status: 200,
        body: importCaseDetail({
          itemHistory: [
            ...importCaseDetail().itemHistory,
            {
              sequence: 2,
              kind: 'Replaced',
              lineNumber: 1,
              previousProduct: { productId: '3b1f5c70-3333-4000-8000-00000000b001', code: 'PRD-001', name: 'گندم دوروم', hsCode: '1001.19' },
              newProduct: { productId: '3b1f5c70-4444-4000-8000-00000000b002', code: 'PRD-002', name: 'ذرت', hsCode: null },
              reason: 'کالای اشتباه بارگیری شد',
              occurredAtUtc: '2026-12-05T09:00:00',
            },
          ],
        }),
      },
    });
    render();

    await screen.findByRole('table', { name: 'کالاهای پرونده' });
    await user.click(screen.getByRole('button', { name: /اصلاح/ }));

    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText(/کالای فعلی این ردیف/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'ثبت تغییر' }));
    expect(within(dialog).getByText('دلیل تغییر الزامی است.')).toBeInTheDocument();

    const picker = within(dialog).getByRole('combobox', { name: 'جست‌وجو و انتخاب کالای ردیف' });
    await user.click(picker);
    await pickOption(user, /PRD-002/);
    await user.type(within(dialog).getByLabelText(/دلیل تغییر/), 'کالای اشتباه بارگیری شد');
    await user.click(within(dialog).getByRole('button', { name: 'ثبت تغییر' }));

    await waitFor(() => expect(stub.calls.some((call) => call.method === 'PUT')).toBe(true));
    const put = stub.calls.find((call) => call.method === 'PUT');
    expect(put?.url.pathname).toBe(`/api/v1/trade/import-cases/${caseId}/items/1`);
    expect(put?.body).toEqual({ productId: '3b1f5c70-4444-4000-8000-00000000b002', reason: 'کالای اشتباه بارگیری شد' });

    // The page shows the updated history without a reload and closes the dialog.
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    const history = screen.getByRole('list', { name: 'تاریخچهٔ تغییرات کالاهای پرونده' });
    expect(history).toHaveTextContent('اصلاح کالا ردیف ۱');
    expect(screen.getByRole('status')).toHaveTextContent(/تغییر کالاهای پرونده/);
  });

  it('adds a line with its reason and never offers a product that is already on the case', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({
      [detailPath]: { status: 200, body: importCaseDetail() },
      [productsPath]: { status: 200, body: productList([productItem(), productItem({ id: '3b1f5c70-4444-4000-8000-00000000b002', code: 'PRD-002', name: 'ذرت' })]) },
      [`POST /api/v1/trade/import-cases/${caseId}/items`]: { status: 200, body: importCaseDetail({ items: [], itemHistory: importCaseDetail().itemHistory }) },
    });
    render();
    await screen.findByRole('table', { name: 'کالاهای پرونده' });

    await user.click(screen.getByRole('button', { name: 'افزودن کالا' }));
    const dialog = screen.getByRole('dialog');
    const picker = within(dialog).getByRole('combobox', { name: 'جست‌وجو و انتخاب کالای ردیف' });
    await user.click(picker);
    const alreadyOnCase = await within(dialog).findByRole('option', { name: /گندم دوروم/ });
    expect(alreadyOnCase).toHaveAttribute('aria-disabled', 'true');

    const otherOption = within(dialog).getByRole('option', { name: /PRD-002/ });
    await waitFor(() => expect(otherOption).not.toHaveAttribute('aria-disabled'));
    await user.click(otherOption);
    await user.type(within(dialog).getByLabelText(/دلیل تغییر/), 'کالای فراموش‌شدهٔ پروانه');
    await user.click(within(dialog).getByRole('button', { name: 'ثبت تغییر' }));

    await waitFor(() => expect(stub.calls.some((call) => call.method === 'POST')).toBe(true));
    const post = stub.calls.find((call) => call.method === 'POST');
    expect(post?.body).toEqual({ productId: '3b1f5c70-4444-4000-8000-00000000b002', reason: 'کالای فراموش‌شدهٔ پروانه' });
  });

  it('removes a line with its reason through an explicit confirm', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({
      [detailPath]: { status: 200, body: importCaseDetail() },
      [`DELETE /api/v1/trade/import-cases/${caseId}/items/1`]: { status: 200, body: importCaseDetail({ items: [] }) },
    });
    render();
    await screen.findByRole('table', { name: 'کالاهای پرونده' });

    await user.click(screen.getByRole('button', { name: /حذف/ }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText(/شمارهٔ آن هرگز به کالای دیگری داده نمی‌شود/)).toBeInTheDocument();

    // The reason is mandatory even for a removal: the first confirm is refused locally.
    await user.click(within(dialog).getByRole('button', { name: 'حذف ردیف' }));
    expect(within(dialog).getByText('دلیل تغییر الزامی است.')).toBeInTheDocument();
    await user.type(within(dialog).getByLabelText(/دلیل تغییر/), 'کالا از پروندهٔ سامانه حذف شد');
    await user.click(within(dialog).getByRole('button', { name: 'حذف ردیف' }));

    await waitFor(() => expect(stub.calls.some((call) => call.method === 'DELETE')).toBe(true));
    const remove = stub.calls.find((call) => call.method === 'DELETE');
    expect(remove?.body).toEqual({ reason: 'کالا از پروندهٔ سامانه حذف شد' });
  });

  it('locks the goods changes behind the order-registration lock banner', async () => {
    stubTradeApi({
      [detailPath]: {
        status: 200,
        body: importCaseDetail({
          areItemsLocked: true,
          itemsLockedByOrderRegistrationId: '3b1f5c70-9999-4000-8000-00000000f001',
          itemsLockedAtUtc: '2026-12-05T10:00:00',
        }),
      },
    });
    render();

    await screen.findByRole('heading', { level: 1, name: /FM-3001/ });
    expect(screen.getByText(/کالاهای این پرونده پس از ثبت‌سفارش قفل شده‌اند/)).toBeInTheDocument();
    expect(screen.getByText('کالاها قفل‌شده')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'افزودن کالا' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /اصلاح/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /حذف/ })).not.toBeInTheDocument();
  });

  it('maps a foreign or missing case to the not-found message with a retry', async () => {
    const user = userEvent.setup();
    let attempt = 0;
    const stub = stubTradeApi({
      [detailPath]: () => (++attempt === 1 ? problem(404, 'not-found') : { status: 200, body: importCaseDetail() }),
    });
    render();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(/پرونده پیدا نشد یا به آن دسترسی ندارید/);
    await user.click(within(alert).getByRole('button', { name: 'تلاش دوباره' }));
    expect(await screen.findByRole('table', { name: 'کالاهای پرونده' })).toBeInTheDocument();
    expect(stub.calls.length).toBeGreaterThanOrEqual(2);
  });

  it('maps the locked 409 of a race to its own Persian message inside the dialog and refreshes the case', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({
      [detailPath]: { status: 200, body: importCaseDetail() },
      [productsPath]: { status: 200, body: productList([productItem({ id: '3b1f5c70-4444-4000-8000-00000000b002', code: 'PRD-002', name: 'ذرت' })]) },
      [`POST /api/v1/trade/import-cases/${caseId}/items`]: problem(409, 'trade_items_locked'),
    });
    render();
    await screen.findByRole('table', { name: 'کالاهای پرونده' });

    await user.click(screen.getByRole('button', { name: 'افزودن کالا' }));
    const dialog = screen.getByRole('dialog');
    const picker = within(dialog).getByRole('combobox', { name: 'جست‌وجو و انتخاب کالای ردیف' });
    await user.click(picker);
    const option = await within(dialog).findByRole('option', { name: /PRD-002/ });
    await waitFor(() => expect(option).not.toHaveAttribute('aria-disabled'));
    await user.click(option);
    await user.type(within(dialog).getByLabelText(/دلیل تغییر/), 'دلیل');
    await user.click(within(dialog).getByRole('button', { name: 'ثبت تغییر' }));

    // The 409 triggers a background refresh of the case (a second GET); the dialog survives the
    // reload with the mapped Persian lock message still visible.
    await waitFor(() =>
      expect(stub.calls.filter((call) => call.method === 'GET' && call.url.pathname === `/api/v1/trade/import-cases/${caseId}`)).toHaveLength(2),
    );
    const refreshedDialog = await screen.findByRole('dialog');
    expect(
      await within(refreshedDialog).findByText(/کالاهای این پرونده پس از ثبت‌سفارش قفل شده‌اند و قابل تغییر نیستند/),
    ).toBeInTheDocument();
  });

  it('explains the missing product permission in the add dialog instead of a dead picker', async () => {
    const user = userEvent.setup();
    stubTradeApi({
      [detailPath]: { status: 200, body: importCaseDetail() },
      [productsPath]: problem(403, 'no product view'),
    });
    render();
    await screen.findByRole('table', { name: 'کالاهای پرونده' });

    await user.click(screen.getByRole('button', { name: 'افزودن کالا' }));
    const dialog = screen.getByRole('dialog');
    await user.click(within(dialog).getByRole('combobox', { name: 'جست‌وجو و انتخاب کالای ردیف' }));
    expect(await within(dialog).findByText(/مجوز «کالا — مشاهده» لازم است/)).toBeInTheDocument();
  });

  it('shows the one-shot creation flash handed over by the form page', async () => {
    setImportCaseFlash(caseId, 'created');
    stubTradeApi({ [detailPath]: { status: 200, body: importCaseDetail() } });
    render();

    // Wait for the load to finish first: the loading placeholder is a status role too.
    await screen.findByRole('table', { name: 'کالاهای پرونده' });
    expect(screen.getByRole('status')).toHaveTextContent('پروندهٔ واردات با موفقیت ثبت شد.');
  });
});
