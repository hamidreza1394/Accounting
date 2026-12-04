import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it } from 'vitest';
import { createTradeAccess } from '../access/TradeAccess';
import { problem } from '../test/tradeFixtures';
import {
  businessProfile,
  businessProfileVersionSummary,
  businessProfileVersions,
  incotermsBody,
} from '../test/tradeFixtures';
import { onUnauthenticated, renderTradePage, stubTradeApi, type StubRequest } from '../test/tradeTestUtils';
import { BusinessProfilePage } from './BusinessProfilePage';

const activePath = 'GET /api/v1/trade/profile';
const versionsPath = 'GET /api/v1/trade/profile/versions';
const incotermsPath = 'GET /api/v1/trade/reference/incoterms';
const publishPath = 'POST /api/v1/trade/profile/versions';

const viewOnlyAccess = createTradeAccess({
  status: 'ready',
  accessMode: 'ReadWrite',
  permissions: ['trade.form.business-profile.view'],
});
const fullAccess = createTradeAccess({
  status: 'ready',
  accessMode: 'ReadWrite',
  permissions: ['trade.form.business-profile.view', 'trade.form.business-profile.create'],
});

const render = (access = fullAccess) =>
  renderTradePage(<BusinessProfilePage onUnauthenticated={onUnauthenticated} />, '/trade/settings/profile', '/trade/settings/profile', access);

const notFound = { status: 404, body: '' };

const publishedAccess = (profileVersion: 1 | 2) => {
  const versionTwo = profileVersion === 2;
  return stubTradeApi({
    [activePath]: {
      status: 200,
      body: businessProfile(
        versionTwo
          ? { profileVersion: 2, maxItemsPerCase: 20, maxCurrentProformasPerCase: 2, allowProformaSellerChange: true, isInitialVersion: false }
          : {},
      ),
    },
    [versionsPath]: {
      status: 200,
      body: businessProfileVersions(
        versionTwo
          ? [businessProfileVersionSummary(), businessProfileVersionSummary({ profileVersion: 2, maxItemsPerCase: 20, maxCurrentProformasPerCase: 2, allowProformaSellerChange: true })]
          : [businessProfileVersionSummary()],
      ),
    },
    [incotermsPath]: { status: 200, body: incotermsBody },
    [publishPath]: {
      status: 200,
      body: businessProfile(
        versionTwo
          ? { profileVersion: 2, maxItemsPerCase: 20, maxCurrentProformasPerCase: 2, allowProformaSellerChange: true, isInitialVersion: false }
          : { profileVersion: 2, maxItemsPerCase: 20, isInitialVersion: false },
      ),
    },
  });
};

describe('BusinessProfilePage', () => {
  beforeEach(() => {
    onUnauthenticated.mockReset();
    onUnauthenticated.mockReturnValue(false);
  });

  it('shows the current version with its caps, the incoterm chips and the version history', async () => {
    publishedAccess(1);
    render();

    expect(await screen.findByText(/نسخهٔ جاری/)).toBeInTheDocument();
    const current = screen.getByRole('region', { name: /نسخهٔ جاری/ });
    expect(within(current).getByText('۱۰')).toBeInTheDocument();
    expect(within(current).getByText('۵')).toBeInTheDocument();
    expect(within(current).getByTitle('تحویل در محل فروشنده')).toHaveTextContent('EXW');
    const history = screen.getByRole('table', { name: 'تاریخچهٔ نسخه‌های پروفایل' });
    expect(history).toHaveTextContent('v1');
    expect(within(history).getAllByText('فعال').length).toBeGreaterThanOrEqual(1);
  });

  it('shows the empty state with the first-publish call to action only for a user who may publish', async () => {
    stubTradeApi({ [activePath]: notFound, [versionsPath]: notFound, [incotermsPath]: { status: 200, body: incotermsBody } });
    const first = render();
    expect(await screen.findByText('هنوز پروفایلی منتشر نشده است')).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'انتشار نسخهٔ نخست' }).length).toBeGreaterThanOrEqual(1);
    first.unmount();

    render(viewOnlyAccess);
    expect(await screen.findByText('هنوز پروفایلی منتشر نشده است')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /انتشار/ })).not.toBeInTheDocument();
  });

  it('publishes the next version after an explicit confirm and refreshes the page', async () => {
    const user = userEvent.setup();
    const stub = publishedAccess(1);
    render();
    await screen.findByText(/نسخهٔ جاری/);

    await user.click(screen.getAllByRole('button', { name: 'انتشار نسخهٔ جدید' })[0]!);
    const dialog = screen.getByRole('dialog');
    const items = within(dialog).getByLabelText(/سقف کالای هر پرونده/);
    await user.clear(items);
    await user.type(items, '20');
    await user.click(within(dialog).getByRole('checkbox', { name: /تغییر فروشنده مجاز است/ }));

    // The diff names the changed values before the publish (its row header is not the field label).
    const diffTable = within(dialog).getByRole('table', { name: 'تغییرها نسبت به نسخهٔ جاری' });
    expect(within(diffTable).getAllByText('سقف کالای هر پرونده').length).toBeGreaterThanOrEqual(1);
    expect(within(diffTable).getByText('۱۰')).toBeInTheDocument();
    expect(within(diffTable).getByText('۲۰')).toBeInTheDocument();

    await user.click(within(dialog).getByRole('button', { name: 'انتشار نسخه' }));
    await waitFor(() => expect(stub.calls.some((call) => call.method === 'POST')).toBe(true));
    const publish = stub.calls.find((call) => call.method === 'POST') as StubRequest;
    expect(publish.body).toMatchObject({
      maxItemsPerCase: 20,
      maxItemsPerProforma: 5,
      maxCurrentProformasPerCase: 1,
      allowProformaSellerChange: true,
      maxCurrentOrderRegistrationsPerCase: 1,
      allowedIncoterms: ['EXW', 'FOB', 'CIF'],
    });

    // The page re-reads both endpoints after the publish (version 2 of the fixture).
    await waitFor(() => expect(screen.getAllByText(/نسخهٔ جاری/).length).toBeGreaterThan(0));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('status')).toHaveTextContent(/نسخهٔ ۲ پروفایل منتشر شد/);
  });

  it('blocks the publish on invalid values and never sends the request', async () => {
    const user = userEvent.setup();
    const stub = publishedAccess(1);
    render();
    await screen.findByText(/نسخهٔ جاری/);

    await user.click(screen.getAllByRole('button', { name: 'انتشار نسخهٔ جدید' })[0]!);
    const dialog = screen.getByRole('dialog');
    const items = within(dialog).getByLabelText(/سقف کالای هر پیش‌فاکتور/);
    await user.clear(items);
    await user.type(items, '0');
    await user.click(within(dialog).getByRole('button', { name: 'انتشار نسخه' }));

    expect(within(dialog).getByText('عددی صحیح و حداقل ۱ وارد کنید.')).toBeInTheDocument();
    expect(stub.calls.some((call) => call.method === 'POST')).toBe(false);
  });

  it('maps the concurrent duplicate publish to its own Persian message and stays in the dialog', async () => {
    const user = userEvent.setup();
    stubTradeApi({
      [activePath]: { status: 200, body: businessProfile() },
      [versionsPath]: { status: 200, body: businessProfileVersions([businessProfileVersionSummary()]) },
      [incotermsPath]: { status: 200, body: incotermsBody },
      [publishPath]: problem(409, 'trade_profile_version_duplicate', 'نسخهٔ تکراری'),
    });
    render();
    await screen.findByText(/نسخهٔ جاری/);

    await user.click(screen.getAllByRole('button', { name: 'انتشار نسخهٔ جدید' })[0]!);
    const dialog = screen.getByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'انتشار نسخه' }));

    expect(await within(dialog).findByText(/نسخهٔ دیگری از پروفایل همین حالا منتشر شده است/)).toBeInTheDocument();
    expect(dialog).toBeInTheDocument();
  });

  it('maps a server validation error to its field message inside the dialog', async () => {
    const user = userEvent.setup();
    stubTradeApi({
      [activePath]: { status: 200, body: businessProfile() },
      [versionsPath]: { status: 200, body: businessProfileVersions([businessProfileVersionSummary()]) },
      [incotermsPath]: { status: 200, body: incotermsBody },
      [publishPath]: {
        status: 400,
        body: {
          title: 'اعتبارسنجی ناموفق',
          errors: { allowedIncoterms: ['اینکوترمز باید از قواعد کاتالوگ Incoterms 2020 باشد.'] },
        },
      },
    });
    render();
    await screen.findByText(/نسخهٔ جاری/);

    await user.click(screen.getAllByRole('button', { name: 'انتشار نسخهٔ جدید' })[0]!);
    const dialog = screen.getByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'انتشار نسخه' }));

    expect(await within(dialog).findByText('برخی فیلدها نامعتبرند؛ خطاها را بررسی و اصلاح کنید.')).toBeInTheDocument();
    // The server's field message shows beside the Incoterm selection, not only in the banner.
    expect(await within(dialog).findByText('اینکوترمز باید از قواعد کاتالوگ Incoterms 2020 باشد.')).toBeInTheDocument();
  });

  it('does not send the publish while the Incoterm catalog is not ready and keeps retry available', async () => {
    const user = userEvent.setup();
    const stub = stubTradeApi({
      [activePath]: { status: 200, body: businessProfile() },
      [versionsPath]: { status: 200, body: businessProfileVersions([businessProfileVersionSummary()]) },
      [incotermsPath]: { status: 500 },
      [publishPath]: { status: 200, body: businessProfile({ profileVersion: 2, isInitialVersion: false }) },
    });
    render();
    await screen.findByText(/نسخهٔ جاری/);

    await user.click(screen.getAllByRole('button', { name: 'انتشار نسخهٔ جدید' })[0]!);
    const dialog = screen.getByRole('dialog');
    // The draft carries the active profile's codes, but the catalog is missing: submitting would
    // filter the draft through an empty catalog and send an empty list.
    await user.click(within(dialog).getByRole('button', { name: 'انتشار نسخه' }));

    expect(stub.calls.some((call) => call.method === 'POST')).toBe(false);
    expect(within(dialog).getByText('بارگذاری کاتالوگ اینکوترمز انجام نشد.')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: /تلاش دوباره/ })).toBeInTheDocument();
  });

  it('hands a 401 on the profile reads to the unauthenticated handler instead of a retry loop', async () => {
    onUnauthenticated.mockReturnValue(true);
    stubTradeApi({
      [activePath]: { status: 401, body: '' },
      [versionsPath]: { status: 401, body: '' },
      [incotermsPath]: { status: 200, body: incotermsBody },
    });
    render();

    await waitFor(() => expect(onUnauthenticated).toHaveBeenCalled());
    expect(screen.queryByText(/نسخهٔ جاری/)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'تلاش دوباره' })).not.toBeInTheDocument();
  });

  it('shows a retryable error when the profile read fails', async () => {
    const user = userEvent.setup();
    let attempt = 0;
    stubTradeApi({
      [activePath]: () => (++attempt === 1 ? { status: 500 } : { status: 200, body: businessProfile() }),
      [versionsPath]: { status: 200, body: businessProfileVersions([businessProfileVersionSummary()]) },
      [incotermsPath]: { status: 200, body: incotermsBody },
    });
    render();
    const alert = await screen.findByRole('alert');
    await user.click(within(alert).getByRole('button', { name: 'تلاش دوباره' }));
    expect(await screen.findByText(/نسخهٔ جاری/)).toBeInTheDocument();
  });

  it('cancels the publish dialog without sending anything', async () => {
    const user = userEvent.setup();
    const stub = publishedAccess(1);
    render();
    await screen.findByText(/نسخهٔ جاری/);

    await user.click(screen.getAllByRole('button', { name: 'انتشار نسخهٔ جدید' })[0]!);
    await user.click(screen.getByRole('button', { name: 'انصراف' }));

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(stub.calls.some((call) => call.method === 'POST')).toBe(false);
  });
});
