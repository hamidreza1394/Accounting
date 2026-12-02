import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { SchemaUpdateNotice, type SchemaStatusDto } from './SchemaUpdateNotice';

const upToDate: SchemaStatusDto = {
  mode: 'Confirm', state: 'UpToDate', pending: [], pendingCount: 0, canApply: false, failureCode: null, lastApply: null,
};

const behind: SchemaStatusDto = {
  mode: 'Confirm',
  state: 'UpdateRequired',
  pending: ['20261201064250_VendorCustomerSetupWizard'],
  pendingCount: 1,
  canApply: true,
  failureCode: null,
  lastApply: null,
};

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

type Route = (url: string, init?: RequestInit) => Response | undefined;

function stubFetch(routes: Route) {
  const calls: Array<{ url: string; init: RequestInit | undefined }> = [];
  const mock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    calls.push({ url, init });
    return Promise.resolve(routes(url, init) ?? json({}, 404));
  });
  vi.stubGlobal('fetch', mock);
  return calls;
}

describe('SchemaUpdateNotice', () => {
  beforeEach(() => {
    vi.unstubAllGlobals();
    window.sessionStorage.clear();
  });
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  it('renders nothing when the database is up to date', async () => {
    const calls = stubFetch(url => (url === '/api/system/schema' ? json(upToDate) : undefined));
    const { container } = render(<SchemaUpdateNotice />);
    await waitFor(() => expect(calls.length).toBeGreaterThan(0));
    expect(container).toBeEmptyDOMElement();
  });

  it('never breaks the panel when the status endpoint fails', async () => {
    const calls = stubFetch(() => json({ error: 'x' }, 500));
    const { container } = render(<SchemaUpdateNotice />);
    await waitFor(() => expect(calls.length).toBeGreaterThan(0));
    expect(container).toBeEmptyDOMElement();
  });

  it('asks for confirmation, requires the backup checkbox and posts the explicit confirmation', async () => {
    const onApplied = vi.fn();
    let applied = false;
    const calls = stubFetch((url, init) => {
      if (url === '/api/system/schema') return json(applied ? upToDate : behind);
      if (url === '/api/auth/antiforgery') return json({ requestToken: 'csrf-1' });
      if (url === '/api/system/schema/apply' && init?.method === 'POST') {
        applied = true;
        return json({ outcome: 'Applied', migrations: behind.pending, auditRecorded: true });
      }
      return undefined;
    });

    render(<SchemaUpdateNotice onApplied={onApplied} />);
    fireEvent.click(await screen.findByRole('button', { name: 'به‌روزرسانی دیتابیس' }));

    // The dialog explains the change and lists the pending migration.
    expect(screen.getByText('20261201064250_VendorCustomerSetupWizard')).toBeTruthy();
    const confirm = screen.getByRole('button', { name: 'بله، به‌روزرسانی شود' }) as HTMLButtonElement;
    expect(confirm.disabled).toBe(true);

    fireEvent.click(screen.getByRole('checkbox'));
    expect(confirm.disabled).toBe(false);
    fireEvent.click(confirm);

    await waitFor(() => expect(onApplied).toHaveBeenCalledTimes(1));
    const post = calls.find(call => call.url === '/api/system/schema/apply');
    expect(post?.init?.method).toBe('POST');
    expect((post?.init?.headers as Record<string, string>)['X-CSRF-TOKEN']).toBe('csrf-1');
    expect(JSON.parse(String(post?.init?.body))).toEqual({ confirmed: true, backupAcknowledged: true });
    expect(await screen.findByText('دیتابیس به‌روزرسانی شد')).toBeTruthy();
  });

  it('shows a stable Persian message when the login lacks DDL permission', async () => {
    stubFetch((url, init) => {
      if (url === '/api/system/schema') return json(behind);
      if (url === '/api/auth/antiforgery') return json({ requestToken: 'csrf-1' });
      if (url === '/api/system/schema/apply' && init?.method === 'POST') {
        return json({ error: 'ddl_permission_denied' }, 500);
      }
      return undefined;
    });

    render(<SchemaUpdateNotice />);
    fireEvent.click(await screen.findByRole('button', { name: 'به‌روزرسانی دیتابیس' }));
    fireEvent.click(screen.getByRole('checkbox'));
    fireEvent.click(screen.getByRole('button', { name: 'بله، به‌روزرسانی شود' }));

    expect(await screen.findByText(/اجازهٔ تغییر ساختار ندارد/)).toBeTruthy();
  });

  it('offers no update button to an administrator without the permission', async () => {
    stubFetch(url => (url === '/api/system/schema' ? json({ ...behind, canApply: false }) : undefined));
    render(<SchemaUpdateNotice />);

    expect(await screen.findByText('دیتابیس نیاز به به‌روزرسانی دارد')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'به‌روزرسانی دیتابیس' })).toBeNull();
    expect(screen.getByText(/مجوز مدیریت مدیران/)).toBeTruthy();
  });

  it('reports an unsafe database without any update action', async () => {
    stubFetch(url =>
      url === '/api/system/schema'
        ? json({ ...behind, mode: 'Auto', state: 'Unsafe', canApply: false })
        : undefined);
    render(<SchemaUpdateNotice />);

    expect(await screen.findByText('دیتابیس قابل به‌روزرسانی خودکار نیست')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'به‌روزرسانی دیتابیس' })).toBeNull();
  });

  it('tells the operator why the automatic update failed', async () => {
    stubFetch(url =>
      url === '/api/system/schema'
        ? json({ ...behind, mode: 'Auto', canApply: false, failureCode: 'ddl_permission_denied' })
        : undefined);
    render(<SchemaUpdateNotice />);

    expect(await screen.findByText(/کاربر اتصال اجازهٔ تغییر ساختار ندارد/)).toBeTruthy();
  });

  it.each([
    ['migration_target_mismatch', /غیر از دیتابیس Vendor برنامه/],
    ['migration_target_unproven', /هویت دیتابیس مقصد Migration قابل اثبات نبود/],
    ['migration_target_unavailable', /اتصال Migration باز نشد/],
    ['destructive_migration_requires_review', /حذف یا بازنویسی کند/],
    ['migration_verification_failed', /هنوز Migration در انتظار باقی مانده/],
    ['migration_target_rejected', /ورود یا دسترسی اتصال Migration رد شد/],
    ['migration_runtime_not_updated', /هنوز به‌روز نیست/],
  ])('explains the failure code %s in Persian instead of a raw code', async (failureCode, expected) => {
    stubFetch(url =>
      url === '/api/system/schema'
        ? json({ ...behind, mode: 'Auto', canApply: false, failureCode })
        : undefined);
    render(<SchemaUpdateNotice />);

    expect(await screen.findByText(expected)).toBeTruthy();
    expect(screen.queryByText(failureCode)).toBeNull();
  });

  it('announces an automatic production update once and lets the user dismiss it', async () => {
    const status: SchemaStatusDto = {
      ...upToDate,
      mode: 'Auto',
      lastApply: { atUtc: '2026-12-02T08:00:00Z', trigger: 'startup-auto', migrations: ['m1', 'm2'], migrationCount: 2 },
    };
    stubFetch(url => (url === '/api/system/schema' ? json(status) : undefined));
    const { container } = render(<SchemaUpdateNotice />);

    expect(await screen.findByText('دیتابیس به‌صورت خودکار به‌روزرسانی شد')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'متوجه شدم' }));
    await waitFor(() => expect(screen.queryByText('دیتابیس به‌صورت خودکار به‌روزرسانی شد')).toBeNull());
    expect(container.textContent).not.toContain('خودکار');
  });

  it('shows the count to everyone and never lists ids or a zero for a non-manager', async () => {
    stubFetch(url =>
      url === '/api/system/schema'
        ? json({ ...behind, pending: [], pendingCount: 3, canApply: false })
        : undefined);
    const { container } = render(<SchemaUpdateNotice />);

    expect(await screen.findByText(/تعداد تغییرات در انتظار: ۳/)).toBeTruthy();
    expect(container.textContent).not.toContain('۰');
    expect(container.querySelector('li')).toBeNull();
  });

  it('uses migrationCount for the startup-auto notice even when the id list is empty', async () => {
    stubFetch(url =>
      url === '/api/system/schema'
        ? json({
            ...upToDate,
            mode: 'Auto',
            lastApply: { atUtc: '2026-12-02T09:00:00Z', trigger: 'startup-auto', migrations: [], migrationCount: 4 },
          })
        : undefined);
    render(<SchemaUpdateNotice />);
    expect(await screen.findByText(/۴ تغییر ساختاری/)).toBeTruthy();
  });

  it('does not claim that APIs are blocked when the guard is Off', async () => {
    stubFetch(url =>
      url === '/api/system/schema' ? json({ ...behind, mode: 'Off', canApply: false }) : undefined);
    const { container } = render(<SchemaUpdateNotice />);

    expect(await screen.findByText(/محافظت خودکار خاموش است/)).toBeTruthy();
    expect(container.textContent).not.toContain('مسدود');
    expect(container.textContent).not.toContain('در دسترس نیستند');
    expect(screen.queryByRole('button', { name: 'به‌روزرسانی دیتابیس' })).toBeNull();
  });

  it('shows an error alert for ReviewRequired without any apply button', async () => {
    stubFetch(url =>
      url === '/api/system/schema'
        ? json({ ...behind, state: 'ReviewRequired', canApply: false })
        : undefined);
    render(<SchemaUpdateNotice />);

    expect(await screen.findByText('تغییرات دیتابیس نیازمند بازبینی دستی است')).toBeTruthy();
    expect(screen.getByText(/حذف یا دگرگون کند/)).toBeTruthy();
    expect(screen.getByText(/DBA/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'به‌روزرسانی دیتابیس' })).toBeNull();
  });

  it('words the backup checkbox as the operator declaration, not a verified fact', async () => {
    stubFetch(url => (url === '/api/system/schema' ? json(behind) : undefined));
    render(<SchemaUpdateNotice />);
    fireEvent.click(await screen.findByRole('button', { name: 'به‌روزرسانی دیتابیس' }));
    expect(screen.getByLabelText(/سامانه وجود نسخهٔ پشتیبان را بررسی نمی‌کند/)).toBeTruthy();
  });

  it('warns, and does not reload the host, when the apply succeeded but the audit event was not recorded', async () => {
    const onApplied = vi.fn();
    let applied = false;
    stubFetch((url, init) => {
      if (url === '/api/system/schema') return json(applied ? upToDate : behind);
      if (url === '/api/auth/antiforgery') return json({ requestToken: 'csrf-1' });
      if (url === '/api/system/schema/apply' && init?.method === 'POST') {
        applied = true;
        return json({ outcome: 'Applied', migrations: behind.pending, auditRecorded: false });
      }
      return undefined;
    });

    render(<SchemaUpdateNotice onApplied={onApplied} />);
    fireEvent.click(await screen.findByRole('button', { name: 'به‌روزرسانی دیتابیس' }));
    fireEvent.click(screen.getByRole('checkbox'));
    fireEvent.click(screen.getByRole('button', { name: 'بله، به‌روزرسانی شود' }));

    expect(await screen.findByText('دیتابیس به‌روزرسانی شد، اما رویداد Audit ثبت نشد')).toBeTruthy();
    expect(screen.queryByText('دیتابیس به‌روزرسانی شد')).toBeNull();
    expect(onApplied).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی صفحه' }));
    expect(onApplied).toHaveBeenCalledTimes(1);
  });
});

describe('SchemaUpdateNotice polling and refresh', () => {
  const auto = { ...behind, mode: 'Auto' as const, canApply: false };

  beforeEach(() => {
    vi.unstubAllGlobals();
    window.sessionStorage.clear();
    vi.useFakeTimers();
  });
  afterEach(() => {
    cleanup();
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  const statusCalls = (calls: Array<{ url: string }>) => calls.filter(call => call.url === '/api/system/schema').length;

  it('polls every 3 seconds during an automatic migration and stops as soon as the state changes', async () => {
    let current: unknown = auto;
    const calls = stubFetch(url => (url === '/api/system/schema' ? json(current) : undefined));
    render(<SchemaUpdateNotice />);
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    expect(statusCalls(calls)).toBe(1);

    await act(async () => { await vi.advanceTimersByTimeAsync(3000); });
    expect(statusCalls(calls)).toBe(2);

    current = { ...upToDate, mode: 'Auto' };
    await act(async () => { await vi.advanceTimersByTimeAsync(3000); });
    expect(statusCalls(calls)).toBe(3);
    await act(async () => { await vi.advanceTimersByTimeAsync(30000); });
    expect(statusCalls(calls)).toBe(3);
  });

  it('bounds the polling to 20 attempts', async () => {
    const calls = stubFetch(url => (url === '/api/system/schema' ? json(auto) : undefined));
    render(<SchemaUpdateNotice />);
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    await act(async () => { await vi.advanceTimersByTimeAsync(10 * 60 * 1000); });
    expect(statusCalls(calls)).toBe(21); // initial load + 20 polls
    // The budget is spent while the state is still behind: say so and offer a manual re-check.
    expect(screen.getByText(/بررسی خودکار وضعیت پایان یافت/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'بررسی مجدد' }));
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    expect(statusCalls(calls)).toBe(22);
  });

  it('does not poll while a failure code is recorded', async () => {
    const calls = stubFetch(url => (url === '/api/system/schema' ? json({ ...auto, failureCode: 'migration_failed' }) : undefined));
    render(<SchemaUpdateNotice />);
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    await act(async () => { await vi.advanceTimersByTimeAsync(60 * 1000); });
    expect(statusCalls(calls)).toBe(1);
  });

  it('cancels timers and aborts the in-flight request on unmount', async () => {
    let signal: AbortSignal | undefined;
    let count = 0;
    vi.stubGlobal('fetch', vi.fn((_url: string, init?: RequestInit) => {
      count += 1;
      if (count === 1) return Promise.resolve(json(auto));
      signal = init?.signal ?? undefined;
      return new Promise<Response>(() => undefined); // second request never settles
    }));
    const { unmount } = render(<SchemaUpdateNotice />);
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    await act(async () => { await vi.advanceTimersByTimeAsync(3000); });
    expect(count).toBe(2);
    expect(signal?.aborted).toBe(false);

    unmount();
    expect(signal?.aborted).toBe(true);
    await act(async () => { await vi.advanceTimersByTimeAsync(60000); });
    expect(count).toBe(2);
  });

  it('refreshes when the tab becomes visible again so stale text does not linger', async () => {
    let current: unknown = { ...behind, canApply: false };
    const calls = stubFetch(url => (url === '/api/system/schema' ? json(current) : undefined));
    render(<SchemaUpdateNotice />);
    await act(async () => { await vi.advanceTimersByTimeAsync(0); });
    expect(screen.getByText('دیتابیس نیاز به به‌روزرسانی دارد')).toBeTruthy();

    current = upToDate;
    await act(async () => { await vi.advanceTimersByTimeAsync(5000); });
    await act(async () => { document.dispatchEvent(new Event('visibilitychange')); await vi.advanceTimersByTimeAsync(0); });
    expect(statusCalls(calls)).toBe(2);
    expect(screen.queryByText('دیتابیس نیاز به به‌روزرسانی دارد')).toBeNull();

    // Throttled: an immediate second signal does not fetch again.
    await act(async () => { window.dispatchEvent(new Event('focus')); await vi.advanceTimersByTimeAsync(0); });
    expect(statusCalls(calls)).toBe(2);
  });
});
