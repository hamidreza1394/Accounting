import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { QuickInstall } from './QuickInstall';
import { runQuickInstall, type QuickInstallInput } from '@/lib/quickInstall';
import { hasUnsavedChanges } from '@/lib/unsavedChanges';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), {
  status, headers: { 'Content-Type': 'application/json' },
});

const signedPackage = { formatVersion: 1, keyId: 'k', algorithm: 'a', payloadJson: '{}', signatureBase64: 's' };

const serverReady = () => screen.findByText(/آماده است/);

async function fillAndSubmit() {
  fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
  fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
  fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));
}

/** Answers the first call to `url` with `broken` after the server has handled it, then serves normally. */
function breakOnce(url: string, broken: () => Response) {
  const served = fetch as unknown as (input: string, init?: RequestInit) => Promise<Response>;
  let done = false;
  vi.stubGlobal('fetch', async (input: string, init?: RequestInit) => {
    const answer = await served(input, init);
    if (String(input) !== url || done) return answer;
    done = true;
    return broken();
  });
}

function api(licenseFails: () => boolean, signingFails: () => boolean = () => false) {
  const posts: string[] = [];
  const licenses: { productCode?: string }[] = [];
  const companies: { companyName?: string }[] = [];
  vi.stubGlobal('fetch', vi.fn(async (input: string, init?: RequestInit) => {
    const url = String(input);
    if (url === '/api/auth/antiforgery') return json({ requestToken: 't' });
    if (url === '/api/vendor/quick-install/readiness') return json({ ready: true, temporary: false, problems: [] });
    if (init?.method === 'POST') posts.push(url);
    if (url === '/api/vendor/customers/') return json({ id: 'c1' }, 201);
    if (url === '/api/vendor/installations/') return json({ id: 'i1', installationCode: 'INS-0001' }, 201);
    if (url.startsWith('/api/vendor/license-defaults')) return json({ resolvedProductCode: 'FARANOU-PRO', products: [{ code: 'FARANOU-BASE' }, { code: 'FARANOU-PRO' }] });
    if (url === '/api/vendor/licenses/') licenses.push(JSON.parse(String(init?.body)));
    if (url === '/api/vendor/licenses/') return licenseFails() ? json({ error: 'installation_license_exists' }, 409) : json({ id: 'l1' }, 201);
    if (url === '/api/vendor/licenses/l1') return json({ status: 'Draft', rowVersion: 'r', companies: [{ companyReference: 'company-ref-1' }] });
    if (url === '/api/vendor/licenses/l1/activation-bundle/export') return json({ formatVersion: 1, licenseEnvelopeJson: '{}' });
    if (url === '/api/vendor/approvals/pending/license/l1') return json({ status: 'None' });
    if (url.endsWith('/approval-request')) return json({ id: 'a1', rowVersion: 'r2' }, 202);
    if (url === '/api/vendor/approvals/a1/decision') return json({});
    if (url === '/api/vendor/licenses/l1/envelope/export') return new Response('{"kid":"k"}');
    if (url === '/api/vendor/provisioning-requests/') { companies.push(JSON.parse(String(init?.body))); return json({ id: 'p1' }, 201); }
    if (url === '/api/vendor/provisioning-requests/p1') return json({ status: 'AwaitingSigner', rowVersion: 'r3' });
    if (url === '/api/vendor/approvals/pending/provisioning/p1') return json({ status: 'None' });
    if (url === '/api/vendor/provisioning-requests/p1/package/export') return signingFails() ? json({ error: 'signing_unavailable' }, 503) : json(signedPackage);
    return json({}, 404);
  }));
  return Object.assign(posts, { licenses, companies });
}

describe('QuickInstall', () => {
  afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

  it('names the failed step, keeps finished records and builds the lock on retry', async () => {
    let fails = true;
    const posts = api(() => fails);
    render(<QuickInstall />);
    await serverReady();
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('ثبت لایسنس');
    expect(alert).toHaveTextContent('لایسنس تکراری ساخته نشد');
    expect(alert).not.toHaveTextContent('installation_license_exists');

    fails = false;
    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));
    expect(await screen.findByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
    expect(posts.filter(url => url === '/api/vendor/customers/')).toHaveLength(1);
    expect(posts.filter(url => url === '/api/vendor/installations/')).toHaveLength(1);
    expect(posts).toContain('/api/vendor/approvals/a1/decision');
    expect(screen.getByText('INS-0001')).toBeInTheDocument();
    expect(posts.licenses.at(-1)?.productCode).toBe('FARANOU-PRO');
  });

  it('keeps the user limit editable after a definite license refusal so the retry can change it', async () => {
    let fails = true;
    const posts = api(() => fails);
    render(<QuickInstall />);
    await serverReady();
    await fillAndSubmit();

    expect(await screen.findByRole('alert')).toHaveTextContent('ثبت لایسنس');
    // The customer and installation are saved; the user limit is sent only with the license create,
    // so after that definite validation refusal the input must stay editable — otherwise every
    // retry would resend the same rejected value.
    const limit = screen.getByLabelText('سقف کاربران') as HTMLInputElement;
    expect(limit).toBeEnabled();
    fireEvent.change(limit, { target: { value: '5' } });
    fails = false;
    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));
    expect(await screen.findByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
    expect((posts.licenses.at(-1) as { companies?: { maxUsers?: number }[] }).companies?.[0]?.maxUsers).toBe(5);
  });

  it('defaults to one year of validity and keeps those settings folded until they are wrong', async () => {
    api(() => false);
    render(<QuickInstall />);
    await serverReady();
    const more = screen.getByText(/تنظیمات بیشتر/).closest('details')!;
    expect(more.open).toBe(false);
    expect(more).toContainElement(screen.getByText('قرارداد پشتیبانی دارد'));
    await fillAndSubmit();
    expect(await screen.findByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
    const sent = (fetch as unknown as { mock: { calls: [string, RequestInit?][] } }).mock.calls
      .find(([url, init]) => url === '/api/vendor/licenses/' && init?.method === 'POST')!;
    const license = JSON.parse(String(sent[1]!.body)) as { licenseKind: string; validFromUtc: string; validUntilUtc: string };
    expect(license.licenseKind).toBe('term');
    const expectedExpiry = new Date(`${license.validFromUtc.slice(0, 10)}T00:00:00.000Z`);
    expectedExpiry.setUTCFullYear(expectedExpiry.getUTCFullYear() + 1);
    expect(license.validUntilUtc.slice(0, 10)).toBe(expectedExpiry.toISOString().slice(0, 10));
  });

  it.each([
    ['a year without 29 February', '2026-12-24T10:00:00Z', '2027-12-24'],
    ['a year that contains 29 February', '2027-03-01T10:00:00Z', '2028-03-01'],
    ['29 February itself', '2028-02-29T10:00:00Z', '2029-03-01'],
  ])('suggests one calendar year of validity across %s', async (_, now, expected) => {
    vi.useFakeTimers({ toFake: ['Date'], now: new Date(now) });
    try {
      api(() => false);
      render(<QuickInstall />);
      await serverReady();
      await fillAndSubmit();
      expect(await screen.findByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
      const sent = (fetch as unknown as { mock: { calls: [string, RequestInit?][] } }).mock.calls
        .find(([url, init]) => url === '/api/vendor/licenses/' && init?.method === 'POST')!;
      expect((JSON.parse(String(sent[1]!.body)) as { validUntilUtc: string }).validUntilUtc.slice(0, 10)).toBe(expected);
    } finally {
      vi.useRealTimers();
    }
  });

  it('opens the folded settings when a date in them is wrong', async () => {
    const posts = api(() => false);
    render(<QuickInstall />);
    await serverReady();
    const more = screen.getByText(/تنظیمات بیشتر/).closest('details')!;
    fireEvent.change(screen.getByLabelText('شروع اعتبار'), { target: { value: '' } });
    await fillAndSubmit();
    expect(await screen.findByRole('alert')).toHaveTextContent('اعتبار');
    expect(more.open).toBe(true);
    expect(posts).toHaveLength(0);
  });

  it('defines the company of a natural person from their own name', async () => {
    const posts = api(() => false);
    render(<QuickInstall />);
    await serverReady();
    fireEvent.change(screen.getByLabelText('نوع شخص'), { target: { value: 'Individual' } });
    fireEvent.change(screen.getByLabelText('نام و نام خانوادگی'), { target: { value: 'سارا نمونه' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'sara@example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));

    expect(await screen.findByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).toBeInTheDocument();
    expect(posts.companies).toEqual([expect.objectContaining({
      companyName: 'سارا نمونه', companyType: 'independent', initialAdminUserName: 'manager', subsystems: ['finance'],
    })]);
    expect(posts).toContain('/api/vendor/provisioning-requests/p1/package/export');
  });

  it('finds the record of a lost answer instead of creating it twice', async () => {
    const posts = api(() => false);
    const served = fetch as unknown as (input: string, init?: RequestInit) => Promise<Response>;
    const lost = new Set(['/api/vendor/customers/', '/api/vendor/installations/']);
    let customerNotes = '';
    vi.stubGlobal('fetch', async (input: string, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/customers/?')) {
        // Same name, other registration: only the token of this registration may match.
        return json(url.includes('page=2&')
          ? { items: [{ id: 'other', displayName: 'شرکت آزمون', notes: 'نصب سریع؛ کد ثبت: other' }], totalPages: 2 }
          : { items: [{ id: 'c1', displayName: 'شرکت آزمون', notes: customerNotes }], totalPages: 2 });
      }
      if (url === '/api/vendor/installations/?customerId=c1&page=1&pageSize=1') return json({ items: [{ id: 'i1' }] });
      if (url === '/api/vendor/customers/') customerNotes = JSON.parse(String(init?.body)).notes;
      const answer = await served(input, init);
      if (init?.method === 'POST' && lost.delete(url)) throw new TypeError('Failed to fetch');
      return answer;
    });
    render(<QuickInstall />);
    await serverReady();
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('ثبت مشتری');
    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('ثبت نصب'));
    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));

    expect(await screen.findByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
    expect(posts.filter(url => url === '/api/vendor/customers/')).toHaveLength(1);
    expect(posts.filter(url => url === '/api/vendor/installations/')).toHaveLength(1);
  });

  it('keeps the license input locked after an unreadable answer and replays the same payload', async () => {
    const posts = api(() => false);
    const served = fetch as unknown as (input: string, init?: RequestInit) => Promise<Response>;
    let broken = true;
    vi.stubGlobal('fetch', async (input: string, init?: RequestInit) => {
      const answer = await served(input, init);
      if (String(input) !== '/api/vendor/licenses/' || !broken) return answer;
      broken = false;
      return new Response('not json', { status: 201 });
    });
    render(<QuickInstall />);
    await serverReady();
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('نتیجهٔ این مرحله معلوم نیست');
    expect(screen.getByLabelText('فروش')).toBeDisabled();
    expect(hasUnsavedChanges()).toBe(true);

    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));
    expect(await screen.findByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
    expect(posts.licenses).toHaveLength(2);
    expect(posts.licenses[1]).toEqual(posts.licenses[0]);
    expect(await screen.findByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).toBeInTheDocument();
    expect(hasUnsavedChanges()).toBe(false);
  });

  it('stops when another operator already holds the issuance approval', async () => {
    const posts = api(() => false);
    const served = fetch as unknown as (input: string, init?: RequestInit) => Promise<Response>;
    vi.stubGlobal('fetch', (input: string, init?: RequestInit) =>
      String(input) === '/api/vendor/approvals/pending/license/l1'
        ? Promise.resolve(json({ status: 'PendingElsewhere' })) : served(input, init));
    render(<QuickInstall />);
    await serverReady();
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('کاربر دیگری');
    expect(posts.some(url => url.endsWith('/approval-request'))).toBe(false);
  });

  it('creates nothing when the end date is not after the start date or is half typed', async () => {
    const posts = api(() => false);
    render(<QuickInstall />);
    await serverReady();
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
    const until = screen.getByLabelText('پایان اعتبار (خالی = دائمی)');
    fireEvent.change(until, { target: { value: '۱۴۰۵/' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('تاریخ');
    expect(posts).toHaveLength(0);
  });

  it('still hands out the lock when the company package cannot be signed', async () => {
    api(() => false, () => true);
    render(<QuickInstall />);
    await serverReady();
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('تعریف خودکار شرکت');
    expect(screen.getByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).not.toBeInTheDocument();
  });

  it('replays the same company request after a lost answer and keeps its fields locked meanwhile', async () => {
    const posts = api(() => false);
    breakOnce('/api/vendor/provisioning-requests/', () => { throw new TypeError('network'); });
    render(<QuickInstall />);
    await serverReady();
    await fillAndSubmit();

    expect(await screen.findByRole('alert')).toHaveTextContent('نتیجهٔ این مرحله معلوم نیست');
    expect(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری')).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));

    expect(await screen.findByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).toBeInTheDocument();
    expect(posts.companies).toHaveLength(2);
    expect(posts.companies[1]).toEqual(posts.companies[0]);
  });

  it('lets the operator correct the company input after the server refused it', async () => {
    const posts = api(() => false);
    breakOnce('/api/vendor/provisioning-requests/', () => json({ error: 'invalid_provisioning_admin_email' }, 400));
    render(<QuickInstall />);
    await serverReady();
    await fillAndSubmit();

    expect(await screen.findByRole('alert')).toHaveTextContent('ایمیل مدیر معتبر نیست');
    const email = screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری');
    expect(email).toBeEnabled();
    fireEvent.change(email, { target: { value: 'boss@example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));

    expect(await screen.findByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).toBeInTheDocument();
    expect(posts.companies[1]).toMatchObject({ initialAdminEmail: 'boss@example.com' });
  });

  it('keeps the same company request when a refusal follows a lost answer', async () => {
    const posts = api(() => false);
    const served = fetch as unknown as (input: string, init?: RequestInit) => Promise<Response>;
    let calls = 0;
    vi.stubGlobal('fetch', async (input: string, init?: RequestInit) => {
      const answer = await served(input, init);
      if (String(input) !== '/api/vendor/provisioning-requests/') return answer;
      calls += 1;
      if (calls === 1) throw new TypeError('network');
      // The server refuses for a passing reason; the first request may still be stored.
      return calls === 2 ? json({ error: 'provisioning_target_inactive' }, 409) : answer;
    });
    render(<QuickInstall />);
    await serverReady();
    await fillAndSubmit();
    expect(await screen.findByRole('alert')).toHaveTextContent('ارتباط با سرور');
    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));
    expect(await screen.findByText(/مشتری یا نصب فعال نیست/)).toBeInTheDocument();
    expect(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری')).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));

    expect(await screen.findByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).toBeInTheDocument();
    expect(posts.companies).toHaveLength(3);
    expect(new Set(posts.companies.map(item => JSON.stringify(item))).size).toBe(1);
  });

  it('does not accept a cut-off company package as finished', async () => {
    api(() => false);
    breakOnce('/api/vendor/provisioning-requests/p1/package/export', () => new Response('{"keyId":"k"', { status: 200 }));
    render(<QuickInstall />);
    await serverReady();
    await fillAndSubmit();

    expect(await screen.findByRole('alert')).toHaveTextContent('ناقص دریافت شد');
    expect(screen.queryByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));
    expect(await screen.findByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).toBeInTheDocument();
  });

  it('creates nothing when no selected subsystem can set up a company', async () => {
    const posts = api(() => false);
    render(<QuickInstall />);
    await serverReady();
    fireEvent.click(screen.getByLabelText('مالی'));
    fireEvent.click(screen.getByLabelText('حقوق و دستمزد'));
    await fillAndSubmit();

    expect(await screen.findByRole('alert')).toHaveTextContent('به‌تنهایی قابل راه‌اندازی نیست');
    expect(posts).toHaveLength(0);
  });

  it('sells a Dedicated install company-scoped and downloads the one activation file', async () => {
    const posts = api(() => false);
    const create = vi.fn(() => 'blob:x');
    vi.stubGlobal('URL', Object.assign(URL, { createObjectURL: create, revokeObjectURL: vi.fn() }));
    render(<QuickInstall />);
    await serverReady();
    await fillAndSubmit();
    fireEvent.click(await screen.findByRole('button', { name: 'دریافت فایل راه‌اندازی کامل' }));

    await waitFor(() => expect(create).toHaveBeenCalledTimes(1));
    expect(posts.licenses[0]).toMatchObject({ subsystems: [], companies: [{ descriptor: 'شرکت آزمون', modules: ['finance'], maxUsers: 10 }] });
    expect(posts.companies[0]).toMatchObject({ companyReference: 'company-ref-1' });
    expect(posts).toContain('/api/vendor/licenses/l1/activation-bundle/export');
  });
});

describe('QuickInstall administrator user name', () => {
  afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

  it('refuses a name the customer software cannot sign in, before creating anything', async () => {
    const posts = api(() => false);
    render(<QuickInstall />);
    await serverReady();
    fireEvent.change(screen.getByLabelText('نام کاربری مدیر برنامهٔ مشتری'), { target: { value: 'مدیر سیستم' } });
    await fillAndSubmit();
    expect(await screen.findByRole('alert')).toHaveTextContent('لاتین');
    expect(posts).toHaveLength(0);
  });

  it('replays an already-accepted create instead of refusing its stored name', async () => {
    // A create whose answer was lost is retried with its STORED body, and the server answers that
    // request id from its row before applying the current username rule; so the retry must not be
    // refused locally because of a name that an older (3-64) build already accepted.
    const fetchMock = vi.fn(async () => json({}, 500));
    vi.stubGlobal('fetch', fetchMock);
    const stored = {
      requestId: '9b0d2c4d-53bc-4bb2-a22c-90b30f2b58e8', customerId: 'c1', installationId: 'i1', licenseId: 'l1',
      companyName: 'x', companyType: 'independent', initialAdminUserName: 'a'.repeat(24),
      initialAdminEmail: 'admin@example.com', subsystems: ['finance'], fiscalPeriodTitle: '۱۴۰۵',
      fiscalPeriodStartDate: '2026-03-21', fiscalPeriodEndDate: '2027-03-20', parentCompanyReference: null,
    };
    const input = { name: 'x', adminUserName: 'a'.repeat(24), adminEmail: 'admin@example.com' } as QuickInstallInput;
    const failure: unknown = await runQuickInstall(input,
      { customerId: 'c1', installationId: 'i1', licenseId: 'l1', companyRequest: stored }, () => {})
      .then(() => undefined, (reason: unknown) => reason);
    expect(failure).toBeInstanceOf(Error);
    // The run goes on to the server (and fails there) instead of stopping at the local name rule.
    expect(fetchMock).toHaveBeenCalled();
    expect((failure as Error).message).not.toContain('لاتین');
  });

  it('refuses it on a resumed run too, before the name is stored', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    const input = { name: 'x', adminUserName: 'مدیر سیستم' } as QuickInstallInput;
    await expect(runQuickInstall(input, { customerId: 'c1' }, () => {})).rejects.toThrow('لاتین');
    expect(fetchMock).not.toHaveBeenCalled();
  });
});
