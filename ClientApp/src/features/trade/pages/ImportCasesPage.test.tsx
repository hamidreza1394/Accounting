import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';
import { createTradeAccess } from '../access/TradeAccess';
import { importCaseList, importCaseSummary, otherImportCaseId, problem } from '../test/tradeFixtures';
import { onUnauthenticated, renderTradePage, stubTradeApi } from '../test/tradeTestUtils';
import { ImportCasesPage } from './ImportCasesPage';

const listPath = 'GET /api/v1/trade/import-cases';

const viewOnlyAccess = createTradeAccess({
  status: 'ready',
  accessMode: 'ReadWrite',
  permissions: ['trade.form.import-case.view'],
});
const fullAccess = createTradeAccess({
  status: 'ready',
  accessMode: 'ReadWrite',
  permissions: ['trade.form.import-case.view', 'trade.form.import-case.create', 'trade.form.import-case.update'],
});

const render = (access = fullAccess, searchDelayMs = 10) =>
  renderTradePage(
    <ImportCasesPage onUnauthenticated={onUnauthenticated} searchDelayMs={searchDelayMs} />,
    '/trade/import-cases',
    '/trade/import-cases',
    access,
  );

describe('ImportCasesPage', () => {
  beforeEach(() => {
    onUnauthenticated.mockReset();
    onUnauthenticated.mockReturnValue(false);
  });

  it('shows the server-side list with the number, the item count, the lock state and paging', async () => {
    const stub = stubTradeApi({
      [listPath]: {
        status: 200,
        body: importCaseList([
          importCaseSummary(),
          importCaseSummary({
            id: '3b1f5c70-8888-4000-8000-00000000e002',
            caseNumberDisplay: 'FM-3002',
            itemsLockedByOrderRegistrationId: '3b1f5c70-9999-4000-8000-00000000f001',
            activeItemCount: 0,
          }),
        ]),
      },
    });
    render();

    expect(await screen.findByRole('heading', { level: 1, name: 'پرونده‌های واردات' })).toBeInTheDocument();
    const table = screen.getByRole('table', { name: 'فهرست پرونده‌های واردات' });
    expect(table).toHaveTextContent('FM-3001');
    expect(table).toHaveTextContent('FM-3002');
    expect(table).toHaveTextContent('قفل‌شده');
    expect(stub.calls[0]?.url.search).toBe('?page=1&pageSize=20');
    expect(screen.getAllByRole('link', { name: 'FM-3001' })[0]).toHaveAttribute(
      'href',
      '/app/trade/import-cases/3b1f5c70-7777-4000-8000-00000000e001',
    );
  });

  it('hides the create button for a viewer and shows it for a creator', async () => {
    stubTradeApi({ [listPath]: { status: 200, body: importCaseList([]) } });
    const first = render(viewOnlyAccess);
    await screen.findByRole('table', { name: 'فهرست پرونده‌های واردات' });
    expect(screen.queryByRole('link', { name: /پروندهٔ جدید/ })).not.toBeInTheDocument();
    first.unmount();

    stubTradeApi({ [listPath]: { status: 200, body: importCaseList([]) } });
    render();
    await screen.findByRole('table', { name: 'فهرست پرونده‌های واردات' });
    expect(screen.getByRole('link', { name: /پروندهٔ جدید/ })).toHaveAttribute('href', '/app/trade/import-cases/new');
  });

  it('searches on the server with the trimmed text and resets the page', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({ [listPath]: { status: 200, body: importCaseList([]) } });
    render();
    await screen.findByRole('table', { name: 'فهرست پرونده‌های واردات' });

    await user.type(screen.getByLabelText('جست‌وجو'), '  FM-3001  ');
    await waitFor(() => expect(stub.calls.some((call) => call.url.searchParams.get('search') === 'FM-3001')).toBe(true));
    const searchCall = stub.calls.filter((call) => call.url.searchParams.get('search') === 'FM-3001')[0];
    expect(searchCall?.url.searchParams.get('page')).toBe('1');
  });

  it('shows the retryable error state when the list fails', async () => {
    const user = userEvent.setup();
    let attempt = 0;
    const stub = stubTradeApi({ [listPath]: () => (++attempt === 1 ? { status: 500 } : { status: 200, body: importCaseList([]) }) });
    render();
    const alert = await screen.findByRole('alert');
    await user.click(within(alert).getByRole('button', { name: 'تلاش دوباره' }));
    expect(await screen.findByRole('table', { name: 'فهرست پرونده‌های واردات' })).toBeInTheDocument();
    expect(stub.calls.length).toBeGreaterThanOrEqual(2);
  });

  it('hands a 401 to the shell instead of a retry loop', async () => {
    onUnauthenticated.mockReturnValue(true);
    stubTradeApi({ [listPath]: { status: 401, body: '' } });
    render();
    await waitFor(() => expect(onUnauthenticated).toHaveBeenCalled());
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('maps a module-blocked answer to the friendly unavailable state', async () => {
    stubTradeApi({ [listPath]: problem(403, 'trade_module_unavailable') });
    render();
    expect(await screen.findByRole('heading', { name: 'ماژول بازرگانی در دسترس نیست' })).toBeInTheDocument();
  });

  it('marks a replacement row with an explicit replacement note, not an inactive badge', async () => {
    stubTradeApi({
      [listPath]: {
        status: 200,
        body: importCaseList([
          importCaseSummary({ replacesImportCaseId: otherImportCaseId }),
          importCaseSummary({ id: otherImportCaseId, caseNumberDisplay: 'FM-3002' }),
        ]),
      },
    });
    render();

    const table = await screen.findByRole('table', { name: 'فهرست پرونده‌های واردات' });
    expect(table).toHaveTextContent('جایگزین پرونده‌ای دیگر');
    expect(within(table).getAllByText('جایگزین پرونده‌ای دیگر')).toHaveLength(1);
  });
});
