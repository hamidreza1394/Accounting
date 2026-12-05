import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';
import { createTradeAccess } from '../access/TradeAccess';
import { businessProfile, importCaseDetail, importCaseList, importCaseSummary, problem, productItem, productList } from '../test/tradeFixtures';
import { onUnauthenticated, renderTradePage, stubTradeApi } from '../test/tradeTestUtils';
import { ImportCaseCreatePage } from './ImportCaseCreatePage';

const profilePath = 'GET /api/v1/trade/profile';
const productsPath = 'GET /api/v1/trade/products';
const casesPath = 'GET /api/v1/trade/import-cases';
const createPath = 'POST /api/v1/trade/import-cases';

const fullAccess = createTradeAccess({
  status: 'ready',
  accessMode: 'ReadWrite',
  permissions: ['trade.form.import-case.view', 'trade.form.import-case.create'],
});

const render = () =>
  renderTradePage(<ImportCaseCreatePage onUnauthenticated={onUnauthenticated} />, '/trade/import-cases/new', '/trade/import-cases/new', fullAccess);

/** Waits for the remote list to settle (options lose the stale flag) before choosing one. */
async function pickOption(user: ReturnType<typeof userEvent.setup>, name: RegExp) {
  const option = await screen.findByRole('option', { name });
  await waitFor(() => expect(option).not.toHaveAttribute('aria-disabled'));
  await user.click(option);
}

const ready = () => ({
  [profilePath]: { status: 200, body: businessProfile({ maxItemsPerCase: 2 }) },
  [productsPath]: { status: 200, body: productList([productItem(), productItem({ id: '3b1f5c70-4444-4000-8000-00000000b002', code: 'PRD-002', name: 'ذرت' })]) },
  [casesPath]: { status: 200, body: importCaseList([]) },
});

describe('ImportCaseCreatePage', () => {
  beforeEach(() => {
    onUnauthenticated.mockReset();
    onUnauthenticated.mockReturnValue(false);
  });

  it('shows the cap from the active profile and blocks the submit while the case number is missing', async () => {
    const stub = stubTradeApi(ready());
    render();

    expect(await screen.findByText(/سقف کالای پرونده از پروفایل جاری/)).toBeInTheDocument();
    const submit = screen.getByRole('button', { name: 'بررسی و ثبت پرونده' });
    expect(submit).toBeDisabled();
    expect(stub.calls.some((call) => call.method === 'POST')).toBe(false);
  });

  it('shows the friendly no-profile state instead of the form', async () => {
    stubTradeApi({ [profilePath]: { status: 404, body: '' }, [productsPath]: { status: 200, body: productList([]) } });
    render();

    expect(await screen.findByText('ایجاد پرونده ممکن نیست')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'بررسی و ثبت پرونده' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'رفتن به تنظیمات بازرگانی' })).toHaveAttribute('href', '/app/trade/settings/profile');
  });

  it('picks products from the real search results, keeps the cap and posts the exact create body', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({
      ...ready(),
      [createPath]: { status: 201, body: importCaseDetail() },
    });
    render();
    await screen.findByText(/سقف کالای پرونده از پروفایل جاری/);

    await user.type(screen.getByLabelText(/شمارهٔ پرونده/), 'FM-3001');
    const picker = screen.getByRole('combobox', { name: 'جست‌وجو و انتخاب کالا' });
    await waitFor(() => expect(picker).toBeEnabled());
    await user.click(picker);
    await pickOption(user, /گندم دوروم/);

    const picked = screen.getByRole('list', { name: 'کالاهای انتخاب‌شده' });
    expect(picked).toHaveTextContent('PRD-001');
    expect(screen.getByText(/انتخاب‌شده: ۱ کالا از/)).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'بررسی و ثبت پرونده' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText('FM-3001')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'ثبت پرونده' }));

    await waitFor(() => expect(stub.calls.some((call) => call.method === 'POST')).toBe(true));
    const post = stub.calls.find((call) => call.method === 'POST');
    expect(post?.body).toEqual({
      caseNumber: 'FM-3001',
      productIds: ['3b1f5c70-3333-4000-8000-00000000b001'],
      replacesImportCaseId: null,
      replacementReason: null,
      replacementEvidenceReference: null,
    });
  });

  it('never offers the same product twice and stops at the profile cap', async () => {
    const user = userEvent.setup();
    stubTradeApi(ready());
    render();
    await screen.findByText(/سقف کالای پرونده از پروفایل جاری/);

    const picker = screen.getByRole('combobox', { name: 'جست‌وجو و انتخاب کالا' });
    await waitFor(() => expect(picker).toBeEnabled());
    await user.click(picker);
    await pickOption(user, /گندم دوروم/);

    await user.click(picker);
    const sameProduct = await screen.findByRole('option', { name: /گندم دوروم/ });
    expect(sameProduct).toHaveAttribute('aria-disabled', 'true');
    await user.click(sameProduct);
    expect(screen.getByText(/انتخاب‌شده: ۱ کالا از/)).toBeInTheDocument();

    await pickOption(user, /PRD-002/);
    expect(await screen.findByText(/سقف کالای این پرونده \(۲ کالا\) پر شده است/)).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'جست‌وجو و انتخاب کالا' })).toBeDisabled();
    expect(screen.getByText(/انتخاب‌شده: ۲ کالا از/)).toBeInTheDocument();
  });

  it('requires the replacement reason and evidence, and picks the replaced case from real results', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({
      ...ready(),
      [createPath]: { status: 201, body: importCaseDetail({ replacesImportCaseId: '3b1f5c70-8888-4000-8000-00000000e002' }) },
      [casesPath]: { status: 200, body: importCaseList([importCaseSummary({ caseNumberDisplay: 'FM-3000' })]) },
    });
    render();
    await screen.findByText(/سقف کالای پرونده از پروفایل جاری/);

    await user.type(screen.getByLabelText(/شمارهٔ پرونده/), 'FM-3001');
    await user.click(screen.getByRole('checkbox', { name: /این پرونده جایگزین یک پروندهٔ دیگر می‌شود/ }));

    // Without the reason, the evidence and the picked case the submit stays blocked and the
    // messages show beside the fields.
    expect(screen.getByText('دلیل جایگزینی پرونده الزامی است.')).toBeInTheDocument();
    expect(screen.getByText('مدرک قابل ردیابی الزامی است.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'بررسی و ثبت پرونده' })).toBeDisabled();

    const casePicker = screen.getByRole('combobox', { name: 'جست‌وجو و انتخاب پروندهٔ جایگزین‌شونده' });
    await user.click(casePicker);
    await pickOption(user, /FM-3000/);
    await user.type(screen.getByLabelText(/دلیل جایگزینی پرونده/), 'شمارهٔ پرونده در سامانه اشتباه ثبت شد.');
    await user.type(screen.getByLabelText(/مدرک قابل ردیابی/), 'letter/2026/077');

    await user.click(screen.getByRole('button', { name: 'بررسی و ثبت پرونده' }));
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'ثبت پرونده' }));

    await waitFor(() => expect(stub.calls.some((call) => call.method === 'POST')).toBe(true));
    const post = stub.calls.find((call) => call.method === 'POST');
    expect(post?.body).toMatchObject({
      caseNumber: 'FM-3001',
      replacesImportCaseId: '3b1f5c70-7777-4000-8000-00000000e001',
      replacementReason: 'شمارهٔ پرونده در سامانه اشتباه ثبت شد.',
      replacementEvidenceReference: 'letter/2026/077',
    });
  });

  it('maps a duplicate case number 409 to the field message and stays on the page', async () => {
    const user = userEvent.setup();
    stubTradeApi({ ...ready(), [createPath]: problem(409, 'trade_import_case_number_duplicate') });
    render();
    await screen.findByText(/سقف کالای پرونده از پروفایل جاری/);

    await user.type(screen.getByLabelText(/شمارهٔ پرونده/), 'FM-3001');
    const picker = screen.getByRole('combobox', { name: 'جست‌وجو و انتخاب کالا' });
    await waitFor(() => expect(picker).toBeEnabled());
    await user.click(picker);
    await pickOption(user, /گندم دوروم/);
    await user.click(screen.getByRole('button', { name: 'بررسی و ثبت پرونده' }));
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'ثبت پرونده' }));

    expect(await within(screen.getByRole('dialog')).findByText(/این شمارهٔ پرونده پیش‌تر در همین شرکت ثبت شده است/)).toBeInTheDocument();
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });

  it('never sends the request twice on a double confirm', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({ ...ready(), [createPath]: { status: 201, body: importCaseDetail() } });
    render();
    await screen.findByText(/سقف کالای پرونده از پروفایل جاری/);

    await user.type(screen.getByLabelText(/شمارهٔ پرونده/), 'FM-3001');
    const picker = screen.getByRole('combobox', { name: 'جست‌وجو و انتخاب کالا' });
    await waitFor(() => expect(picker).toBeEnabled());
    await user.click(picker);
    await pickOption(user, /گندم دوروم/);
    await user.click(screen.getByRole('button', { name: 'بررسی و ثبت پرونده' }));
    const dialog = screen.getByRole('dialog');
    const confirm = within(dialog).getByRole('button', { name: 'ثبت پرونده' });
    await user.click(confirm);
    await user.click(confirm);

    await waitFor(() => expect(stub.calls.filter((call) => call.method === 'POST')).toHaveLength(1));
  });

  it('opens the usable form without the cap display when the profile read is forbidden', async () => {
    const stub = stubTradeApi({
      // The user holds import-case view/create but not business-profile.view: the profile GET 403s.
      [profilePath]: problem(403, 'no business-profile view'),
      [productsPath]: { status: 200, body: productList([]) },
      [casesPath]: { status: 200, body: importCaseList([]) },
    });
    render();

    // The form itself opens (the create endpoint never requires the profile read); only the cap
    // display hides, and the server enforces the cap anyway.
    expect(await screen.findByRole('button', { name: 'بررسی و ثبت پرونده' })).toBeInTheDocument();
    expect(screen.queryByText(/سقف کالای پرونده از پروفایل جاری/)).not.toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'جست‌وجو و انتخاب کالا' })).toBeInTheDocument();
    expect(stub.calls.some((call) => call.method === 'POST')).toBe(false);
  });
});
