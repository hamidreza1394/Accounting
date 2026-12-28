import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { FileStoragePage } from './FileStoragePage';

const status = { location: '/data/files', available: true, freeBytes: 2048, pending: 3, companies: [] };
const idle = { running: false, total: 0, moved: 0, skipped: 0, failed: 0, reportPath: null, problems: [], error: null };
const json = (body: unknown, code = 200) => new Response(JSON.stringify(body), { status: code, headers: { 'Content-Type': 'application/json' } });

function serve(forbidden = false) {
  const calls: string[] = [];
  vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    calls.push(`${init?.method ?? 'GET'} ${url}`);
    if (url.endsWith('/antiforgery/token')) return Promise.resolve(json({ headerName: 'X-XSRF-TOKEN', requestToken: 't' }));
    if (forbidden) return Promise.resolve(json({ error: 'x' }, 403));
    if (url.endsWith('/transfer/start')) return Promise.resolve(new Response(null, { status: 204 }));
    return Promise.resolve(json(url.endsWith('/transfer') ? idle : status));
  }));
  return calls;
}

afterEach(() => vi.unstubAllGlobals());

describe('FileStoragePage', () => {
  it('starts a transfer only after the backup is confirmed', async () => {
    const calls = serve();
    render(<FileStoragePage onUnauthenticated={() => false} />);
    const start = await screen.findByRole('button', { name: 'شروع انتقال' });
    expect(start).toBeDisabled();

    await userEvent.click(screen.getByRole('checkbox'));
    await userEvent.click(start);

    await waitFor(() => expect(calls.some((call) => call.startsWith('POST') && call.endsWith('/admin/file-storage/transfer/start'))).toBe(true));
  });

  it('lists files with timestamps, and retries the open tab after a failure', async () => {
    let failing = true;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/files?')) {
        if (failing) return Promise.resolve(json({ error: 'x' }, 500));
        const file = { id: 'f', company: 'شرکت', name: 'سند.pdf', contentType: 'application/pdf', size: 1, createdAtUtc: '2026-12-28T10:45:36.123', deletedAtUtc: null, purgeAfterUtc: null };
        return Promise.resolve(json({ total: 1, page: 1, pageSize: 50, items: [file] }));
      }
      return Promise.resolve(json(url.endsWith('/transfer') ? idle : status));
    }));
    render(<FileStoragePage onUnauthenticated={() => false} />);
    await userEvent.click(await screen.findByRole('tab', { name: 'فایل‌ها' }));
    const retry = await screen.findByRole('button', { name: 'تلاش دوباره' });
    failing = false;
    await userEvent.click(retry);
    expect(await screen.findByText('سند.pdf')).toBeInTheDocument();
  });

  it('says who may see the page when the server refuses', async () => {
    serve(true);
    render(<FileStoragePage onUnauthenticated={() => false} />);
    expect(await screen.findByRole('alert')).toHaveTextContent('فقط مدیر سیستم');
  });
});
