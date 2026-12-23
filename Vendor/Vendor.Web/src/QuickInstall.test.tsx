import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { QuickInstall } from './QuickInstall';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), {
  status, headers: { 'Content-Type': 'application/json' },
});

function api(licenseFails: () => boolean) {
  const posts: string[] = [];
  const licenses: { productCode?: string }[] = [];
  vi.stubGlobal('fetch', vi.fn(async (input: string, init?: RequestInit) => {
    const url = String(input);
    if (url === '/api/auth/antiforgery') return json({ requestToken: 't' });
    if (init?.method === 'POST') posts.push(url);
    if (url === '/api/vendor/customers/') return json({ id: 'c1' }, 201);
    if (url === '/api/vendor/installations/') return json({ id: 'i1' }, 201);
    if (url.startsWith('/api/vendor/license-defaults')) return json({ resolvedProductCode: 'FARANOU-PRO', products: [{ code: 'FARANOU-BASE' }, { code: 'FARANOU-PRO' }] });
    if (url === '/api/vendor/licenses/') licenses.push(JSON.parse(String(init?.body)));
    if (url === '/api/vendor/licenses/') return licenseFails() ? json({ error: 'installation_license_exists' }, 409) : json({ id: 'l1' }, 201);
    if (url === '/api/vendor/licenses/l1') return json({ status: 'Draft', rowVersion: 'r' });
    if (url === '/api/vendor/approvals/pending/license/l1') return json({ status: 'None' });
    if (url.endsWith('/approval-request')) return json({ id: 'a1', rowVersion: 'r2' }, 202);
    if (url === '/api/vendor/approvals/a1/decision') return json({});
    if (url === '/api/vendor/licenses/l1/envelope/export') return new Response('{"kid":"k"}');
    return json({}, 404);
  }));
  return Object.assign(posts, { licenses });
}

describe('QuickInstall', () => {
  afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

  it('names the failed step, keeps finished records and builds the lock on retry', async () => {
    let fails = true;
    const posts = api(() => fails);
    render(<QuickInstall />);
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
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
    expect(posts.licenses.at(-1)?.productCode).toBe('FARANOU-PRO');
  });

  it('creates nothing when the end date is not after the start date or is half typed', async () => {
    const posts = api(() => false);
    render(<QuickInstall />);
    fireEvent.change(screen.getByLabelText('نام شرکت'), { target: { value: 'شرکت آزمون' } });
    const until = document.getElementById('quick-until')!;
    fireEvent.change(until, { target: { value: '۱۴۰۵/' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت و ساخت قفل' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('تاریخ');
    expect(posts).toHaveLength(0);
  });
});
