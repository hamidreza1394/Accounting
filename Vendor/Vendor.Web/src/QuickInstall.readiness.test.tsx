import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { QuickInstall } from './QuickInstall';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), {
  status, headers: { 'Content-Type': 'application/json' },
});

function server(readiness: () => Response | Promise<Response>) {
  const writes: string[] = [];
  vi.stubGlobal('fetch', vi.fn(async (input: string, init?: RequestInit) => {
    const url = String(input);
    if (url === '/api/vendor/quick-install/readiness') return readiness();
    if (url === '/api/auth/antiforgery') return json({ requestToken: 't' });
    if (init?.method === 'POST') writes.push(url);
    return json({}, 404);
  }));
  return writes;
}

function submit() {
  fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
  fireEvent.change(screen.getByLabelText('ایمیل مدیر برنامهٔ مشتری'), { target: { value: 'admin@example.com' } });
  fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));
}

describe('QuickInstall readiness (fail closed)', () => {
  afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

  it.each<[string, () => Response | Promise<Response>]>([
    ['the check is still pending', () => new Promise<Response>(() => {})],
    ['the network fails', () => Promise.reject(new TypeError('offline'))],
    ['the server refuses', () => json({ error: 'forbidden' }, 403)],
    ['the server errors', () => json({}, 500)],
    ['the answer is not JSON', () => new Response('<html>')],
    ['ready is missing', () => json({ problems: [] })],
    ['problems is missing', () => json({ ready: true })],
    ['ready is false without a reason', () => json({ ready: false, problems: [] })],
    ['problems are listed', () => json({ ready: false, problems: ['کلید امضا در دسترس نیست.'] })],
    ['ready contradicts the listed problems', () => json({ ready: true, problems: ['کلید امضا در دسترس نیست.'] })],
  ])('creates nothing when %s', async (_, readiness) => {
    const writes = server(readiness);
    render(<QuickInstall />);
    await new Promise(resolve => setTimeout(resolve, 0));
    submit();
    expect(await screen.findByRole('alert')).toHaveTextContent('چیزی ثبت نشد');
    expect(writes).toEqual([]);
  });

  it('starts after an explicit ready answer, also after a retried check', async () => {
    let answers = 0;
    const writes = server(() => (answers++ === 0 ? json({}, 500) : json({ ready: true, temporary: false, problems: [] })));
    render(<QuickInstall />);
    fireEvent.click(await screen.findByRole('button', { name: 'بررسی دوباره' }));
    await screen.findByText(/آماده است/);
    submit();
    await screen.findByRole('alert');
    expect(writes).toContain('/api/vendor/customers/');
  });

  it('does not let records saved for Cloud start a Dedicated install without readiness', async () => {
    const writes: string[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: string, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/vendor/quick-install/readiness') return json({ ready: false, temporary: false, problems: ['کلید امضا در دسترس نیست.'] });
      if (url === '/api/auth/antiforgery') return json({ requestToken: 't' });
      if (init?.method !== 'POST') return json({}, 404);
      writes.push(url);
      return url === '/api/vendor/customers/' ? json({ id: 'c1' }, 201) : json({ error: 'refused' }, 400);
    }));
    render(<QuickInstall />);
    await screen.findByText(/کلید امضا در دسترس نیست/);
    const type = screen.getByLabelText('نوع نسخه');
    fireEvent.change(type, { target: { value: 'Cloud' } });
    submit();
    await screen.findByRole('alert');
    const afterCloud = writes.length;
    fireEvent.change(type, { target: { value: 'Dedicated' } });
    fireEvent.click(screen.getByRole('button', { name: /ساخت قفل|ادامه|تلاش/ }));
    expect(await screen.findByText(/مرحلهٔ تازه‌ای ثبت نشد/)).toBeInTheDocument();
    expect(writes).toHaveLength(afterCloud);
  });

  it('asks again right before the first record and creates nothing when the answer has changed', async () => {
    let answers = 0;
    const writes = server(() => (answers++ === 0
      ? json({ ready: true, temporary: false, problems: [] })
      : json({ ready: false, temporary: false, problems: ['گواهی امضا منقضی شده است.'] })));
    render(<QuickInstall />);
    await screen.findByText(/آماده است/);
    submit();
    expect(await screen.findByRole('alert')).toHaveTextContent('چیزی ثبت نشد');
    expect(screen.getByText(/گواهی امضا منقضی شده است/)).toBeInTheDocument();
    expect(writes).toEqual([]);
  });
});
