import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { QuickInstall } from './QuickInstall';
import { hasUnsavedChanges } from '@/lib/unsavedChanges';

// LicenseEnvelope as the server stores it (PascalCase) and CustomerProvisioningPackage as it answers.
const ENVELOPE = '{"FormatVersion":1,"Kid":"k","Algorithm":"a","PayloadJson":"{}","SignatureBase64":"cw=="}';
const PACKAGE = { formatVersion: 1, keyId: 'k', algorithm: 'a', payloadJson: '{}', signatureBase64: 'cw==' };

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), {
  status, headers: { 'Content-Type': 'application/json' },
});

function api(licenseFails: () => boolean, signingFails: () => boolean = () => false) {
  const posts: string[] = [];
  const licenses: { productCode?: string }[] = [];
  const companies: { companyName?: string }[] = [];
  vi.stubGlobal('fetch', vi.fn(async (input: string, init?: RequestInit) => {
    const url = String(input);
    if (url === '/api/auth/antiforgery') return json({ requestToken: 't' });
    if (init?.method === 'POST') posts.push(url);
    if (url === '/api/vendor/customers/') return json({ id: 'c1' }, 201);
    if (url === '/api/vendor/installations/') return json({ id: 'i1', installationCode: 'INS-0001' }, 201);
    if (url.startsWith('/api/vendor/license-defaults')) return json({ resolvedProductCode: 'FARANOU-PRO', products: [{ code: 'FARANOU-BASE' }, { code: 'FARANOU-PRO' }] });
    if (url === '/api/vendor/licenses/') licenses.push(JSON.parse(String(init?.body)));
    if (url === '/api/vendor/licenses/') return licenseFails() ? json({ error: 'installation_license_exists' }, 409) : json({ id: 'l1' }, 201);
    if (url === '/api/vendor/licenses/l1') return json({ status: 'Draft', rowVersion: 'r' });
    if (url === '/api/vendor/approvals/pending/license/l1') return json({ status: 'None' });
    if (url.endsWith('/approval-request')) return json({ id: 'a1', rowVersion: 'r2' }, 202);
    if (url === '/api/vendor/approvals/a1/decision') return json({});
    if (url === '/api/vendor/licenses/l1/envelope/export') return new Response(ENVELOPE);
    if (url === '/api/vendor/provisioning-requests/') { companies.push(JSON.parse(String(init?.body))); return json({ id: 'p1' }, 201); }
    if (url === '/api/vendor/provisioning-requests/p1') return json({ status: 'AwaitingSigner', rowVersion: 'r3' });
    if (url === '/api/vendor/approvals/pending/provisioning/p1') return json({ status: 'None' });
    if (url === '/api/vendor/provisioning-requests/p1/package/export') return signingFails() ? json({ error: 'signing_unavailable' }, 503) : json(PACKAGE);
    return json({}, 404);
  }));
  return Object.assign(posts, { licenses, companies });
}

describe('QuickInstall', () => {
  afterEach(() => { cleanup(); vi.useRealTimers(); vi.unstubAllGlobals(); });

  it('names the failed step, keeps finished records and builds the lock on retry', async () => {
    let fails = true;
    const posts = api(() => fails);
    render(<QuickInstall />);
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('ثبت لایسنس');
    expect(alert).toHaveTextContent('installation_license_exists');

    fails = false;
    fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));
    expect(await screen.findByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
    expect(posts.filter(url => url === '/api/vendor/customers/')).toHaveLength(1);
    expect(posts.filter(url => url === '/api/vendor/installations/')).toHaveLength(1);
    expect(posts).toContain('/api/vendor/approvals/a1/decision');
    expect(screen.getByText('INS-0001')).toBeInTheDocument();
    expect(posts.licenses.at(-1)?.productCode).toBe('FARANOU-PRO');
  });

  it('defines the company of a natural person from their own name', async () => {
    const posts = api(() => false);
    render(<QuickInstall />);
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
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('کاربر دیگری');
    expect(posts.some(url => url.endsWith('/approval-request'))).toBe(false);
  });

  it('creates nothing when the end date is not after the start date or is half typed', async () => {
    const posts = api(() => false);
    render(<QuickInstall />);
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
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('تعریف خودکار شرکت');
    expect(screen.getByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).not.toBeInTheDocument();
  });

  const fill = () => {
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
  };
  const start = () => fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));
  const retry = () => fireEvent.click(screen.getByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' }));
  const email = () => screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری');

  /** Replaces the answers of one URL, one per call; later calls reach the normal mock again. */
  function override(url: string, ...answers: (() => Response)[]) {
    const served = fetch as unknown as (input: string, init?: RequestInit) => Promise<Response>;
    const sent: string[] = [];
    vi.stubGlobal('fetch', async (input: string, init?: RequestInit) => {
      if (String(input) !== url) return served(input, init);
      sent.push(String(init?.body));
      const answer = answers.shift();
      return answer ? answer() : served(input, init);
    });
    return sent;
  }

  it('creates no record when the selected subsystems cannot lead to a company package', async () => {
    const posts = api(() => false);
    render(<QuickInstall />);
    fill();
    fireEvent.click(screen.getByLabelText('مالی'));
    fireEvent.click(screen.getByLabelText('حقوق و دستمزد'));
    start();

    expect(await screen.findByRole('alert')).toHaveTextContent('شرکت تعریف نمی‌شود');
    expect(posts).toHaveLength(0);
    expect(screen.queryByRole('button', { name: 'دریافت فایل قفل' })).not.toBeInTheDocument();
  });

  it('replays the exact company request after a lost answer, even in a new fiscal year', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(2026, 9, 28, 10));
    api(() => false);
    const sent = override('/api/vendor/provisioning-requests/',
      () => json({}, 500), () => json({ error: 'rate_limited' }, 429), () => new Response('not json', { status: 201 }));
    render(<QuickInstall />);
    fill();
    start();
    expect(await screen.findByRole('alert')).toHaveTextContent('همان درخواست عیناً');
    expect(email()).toBeDisabled();

    fireEvent.change(email(), { target: { value: 'other@example.com' } });
    vi.setSystemTime(new Date(2027, 9, 28, 10));
    // A rate limit after a lost answer proves nothing about the first attempt.
    retry();
    await waitFor(() => expect(sent).toHaveLength(2));
    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent('rate_limited'));
    expect(email()).toBeDisabled();
    retry();
    await waitFor(() => expect(sent).toHaveLength(3));
    await screen.findByRole('button', { name: 'ادامه از مرحلهٔ ناموفق' });
    retry();

    expect(await screen.findByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).toBeInTheDocument();
    expect(sent).toHaveLength(4);
    expect(new Set(sent).size).toBe(1);
  });

  it('lets the input be corrected only after the company request is refused outright', async () => {
    api(() => false);
    const sent = override('/api/vendor/provisioning-requests/',
      () => json({ error: 'invalid_provisioning_admin_email' }, 400));
    render(<QuickInstall />);
    fill();
    start();
    expect(await screen.findByRole('alert')).toHaveTextContent('ایمیل مدیر معتبر نیست');
    expect(email()).toBeEnabled();

    fireEvent.change(email(), { target: { value: 'fixed@example.com' } });
    retry();
    expect(await screen.findByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).toBeInTheDocument();
    expect(JSON.parse(sent[1]!).initialAdminEmail).toBe('fixed@example.com');
  });

  it.each([
    ['unreadable', () => new Response('<html>', { status: 200 })],
    ['incomplete', () => json({ formatVersion: 1, keyId: 'k' })],
  ])('does not record an %s company package and downloads it again', async (_, answer) => {
    api(() => false);
    override('/api/vendor/provisioning-requests/p1/package/export', answer);
    render(<QuickInstall />);
    fill();
    start();
    expect(await screen.findByRole('alert')).toHaveTextContent('فایل راه‌اندازی شرکت ناقص یا ناخوانا');
    expect(screen.queryByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).not.toBeInTheDocument();
    retry();
    expect(await screen.findByRole('button', { name: 'دریافت فایل راه‌اندازی شرکت' })).toBeInTheDocument();
  });

  it.each(['{"FormatVersion":1,"Kid":"k"', '{}'])('does not offer the broken lock file %s', async body => {
    api(() => false);
    override('/api/vendor/licenses/l1/envelope/export', () => new Response(body));
    render(<QuickInstall />);
    fill();
    start();
    expect(await screen.findByRole('alert')).toHaveTextContent('فایل قفل ناقص یا ناخوانا');
    expect(screen.queryByRole('button', { name: 'دریافت فایل قفل' })).not.toBeInTheDocument();
    retry();
    expect(await screen.findByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
  });
});
