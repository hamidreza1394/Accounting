import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';
import { createTradeAccess } from '../access/TradeAccess';
import { proformaList, proformaSummary, problem } from '../test/tradeFixtures';
import { onUnauthenticated, renderTradePage, stubTradeApi } from '../test/tradeTestUtils';
import { ProformasPage } from './ProformasPage';

const listPath = 'GET /api/v1/trade/proformas';

const viewOnlyAccess = createTradeAccess({
  status: 'ready',
  accessMode: 'ReadWrite',
  permissions: ['trade.form.proforma.view'],
});
const fullAccess = createTradeAccess({
  status: 'ready',
  accessMode: 'ReadWrite',
  permissions: ['trade.form.proforma.view', 'trade.form.proforma.create', 'trade.form.proforma.update', 'trade.form.proforma.approve'],
});

const render = (access = fullAccess, searchDelayMs = 10) =>
  renderTradePage(<ProformasPage onUnauthenticated={onUnauthenticated} searchDelayMs={searchDelayMs} />, '/trade/proformas', '/trade/proformas', access);

describe('ProformasPage', () => {
  beforeEach(() => {
    onUnauthenticated.mockReset();
    onUnauthenticated.mockReturnValue(false);
  });

  it('shows the server-side list with the number, the current revision, the status and the validity', async () => {
    const stub = stubTradeApi({
      [listPath]: {
        status: 200,
        body: proformaList([
          proformaSummary(),
          proformaSummary({
            id: '3b1f5c70-9999-4000-8000-00000000f002',
            proformaNumberDisplay: 'PF-1002',
            status: 'Finalized',
            isExpired: true,
          }),
        ]),
      },
    });
    render();

    expect(await screen.findByRole('heading', { level: 1, name: 'پیش‌فاکتورها' })).toBeInTheDocument();
    const table = screen.getByRole('table', { name: 'فهرست پیش‌فاکتورها' });
    expect(table).toHaveTextContent('PF-1001');
    expect(table).toHaveTextContent('PF-1002');
    expect(table).toHaveTextContent('پیش‌نویس');
    expect(table).toHaveTextContent('نهایی‌شده');
    expect(stub.calls[0]?.url.search).toBe('?validity=All&page=1&pageSize=20');
    expect(screen.getAllByRole('link', { name: 'PF-1001' })[0]).toHaveAttribute(
      'href',
      '/app/trade/proformas/3b1f5c70-9999-4000-8000-00000000f001',
    );
  });

  it('hides the create button for a viewer and shows it for a creator', async () => {
    stubTradeApi({ [listPath]: { status: 200, body: proformaList([]) } });
    const first = render(viewOnlyAccess);
    await screen.findByRole('table', { name: 'فهرست پیش‌فاکتورها' });
    expect(screen.queryByRole('link', { name: /پیش‌فاکتور جدید/ })).not.toBeInTheDocument();
    first.unmount();

    stubTradeApi({ [listPath]: { status: 200, body: proformaList([]) } });
    render();
    await screen.findByRole('table', { name: 'فهرست پیش‌فاکتورها' });
    expect(screen.getByRole('link', { name: /پیش‌فاکتور جدید/ })).toHaveAttribute('href', '/app/trade/proformas/new');
  });

  it('searches on the server with the trimmed text and resets the page', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({ [listPath]: { status: 200, body: proformaList([]) } });
    render();
    await screen.findByRole('table', { name: 'فهرست پیش‌فاکتورها' });

    await user.type(screen.getByLabelText('جست‌وجو'), '  PF-1001  ');
    await waitFor(() => expect(stub.calls.some((call) => call.url.searchParams.get('search') === 'PF-1001')).toBe(true));
    const searchCall = stub.calls.filter((call) => call.url.searchParams.get('search') === 'PF-1001')[0];
    expect(searchCall?.url.searchParams.get('page')).toBe('1');
  });

  it('filters by validity without letting the client decide the expired flag', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({ [listPath]: { status: 200, body: proformaList([]) } });
    render();
    await screen.findByRole('table', { name: 'فهرست پیش‌فاکتورها' });

    await user.selectOptions(screen.getByLabelText('اعتبار'), 'Expired');
    await waitFor(() => expect(stub.calls.some((call) => call.url.searchParams.get('validity') === 'Expired')).toBe(true));
  });

  it('shows the retryable error state when the list fails', async () => {
    stubTradeApi({ [listPath]: problem(500, 'boom') });
    render();
    expect(await screen.findByRole('alert')).toHaveTextContent(/خطا/);
    expect(screen.getByRole('button', { name: /تلاش دوباره/ })).toBeInTheDocument();
  });

  it('maps a 403 module-unavailable answer to the module panel', async () => {
    stubTradeApi({ [listPath]: problem(403, 'trade_module_unavailable') });
    render();
    expect(await screen.findByText(/ماژول بازرگانی در دسترس نیست/)).toBeInTheDocument();
  });

  it('maps a 403 without the module code to the forbidden panel', async () => {
    stubTradeApi({ [listPath]: problem(403, 'no') });
    render();
    expect(await screen.findByText(/دسترسی ندارید/)).toBeInTheDocument();
  });

  it('says the list is empty and offers the create form to a creator', async () => {
    stubTradeApi({ [listPath]: { status: 200, body: proformaList([]) } });
    render();
    expect(await screen.findByText('پیش‌فاکتوری پیدا نشد')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /نخستین پیش‌فاکتور را ثبت کنید/ })).toHaveAttribute('href', '/app/trade/proformas/new');
  });

});
