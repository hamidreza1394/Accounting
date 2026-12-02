import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { SchemaUpdateNotice, type SchemaStatusDto } from './SchemaUpdateNotice';

const upToDate: SchemaStatusDto = {
  mode: 'Confirm', state: 'UpToDate', pending: [], canApply: false, failureCode: null, lastApply: null,
};

const behind: SchemaStatusDto = {
  mode: 'Confirm',
  state: 'UpdateRequired',
  pending: ['20261201064250_VendorCustomerSetupWizard'],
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

  it('announces an automatic production update once and lets the user dismiss it', async () => {
    const status: SchemaStatusDto = {
      ...upToDate,
      mode: 'Auto',
      lastApply: { atUtc: '2026-12-02T08:00:00Z', trigger: 'startup-auto', migrations: ['m1', 'm2'] },
    };
    stubFetch(url => (url === '/api/system/schema' ? json(status) : undefined));
    const { container } = render(<SchemaUpdateNotice />);

    expect(await screen.findByText('دیتابیس به‌صورت خودکار به‌روزرسانی شد')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'متوجه شدم' }));
    await waitFor(() => expect(screen.queryByText('دیتابیس به‌صورت خودکار به‌روزرسانی شد')).toBeNull());
    expect(container.textContent).not.toContain('خودکار');
  });
});
