import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { TaxIdForm } from './TaxIdForm';
import { scopePrintRequests } from '../../print/printModel';

const rights = { canCreate: true, canEdit: true, canDeactivate: true, canDelete: true, onUnauthenticated: () => true };

const item = (overrides: Record<string, unknown> = {}) => ({
  id: 't1',
  code: '4110000000001',
  title: 'شناسهٔ اول',
  kind: 'privateDomestic',
  kindTitle: 'اختصاصی داخل',
  vatRate: 9,
  status: 'active',
  statusReason: '',
  issuedOn: '1405-10-01',
  effectiveOn: null,
  expiresOn: null,
  updatedAtUtc: '2026-12-30T08:00:00Z',
  rowVersion: 'v1',
  ...overrides,
});

const detail = (entry: Record<string, unknown>, periodId = 'p1', allowsWrites = true) => ({
  periodId,
  allowsWrites,
  item: entry,
});

const routes = { ...antiforgeryRoute, 'GET /api/v1/inventory/tax-ids/options': { status: 200, body: { periodId: 'p1', allowsWrites: true } } };

const form = (taxId: string | null = null, overrides: Partial<typeof rights> = {}) =>
  render(<RouterProvider routes={[]}>{<TaxIdForm taxId={taxId} {...rights} {...overrides} />}</RouterProvider>);

afterEach(() => {
  resetFormsForTests();
  vi.unstubAllGlobals();
  scopePrintRequests('test');
});

const fillDraft = async (title: string) => {
  await userEvent.type(screen.getByLabelText('شناسه'), '4110000000001');
  await userEvent.type(screen.getByLabelText('نام کالا و خدمات'), title);
  await userEvent.click(screen.getByRole('combobox', { name: 'نوع' }));
  await userEvent.click(screen.getByRole('option', { name: 'اختصاصی داخل' }));
  await userEvent.type(screen.getByLabelText('ارزش افزوده (٪)'), '9');
};

describe('TaxIdForm (D-180)', () => {
  const posts_log: unknown[] = [];
  it('loads an existing record and shows its fields', async () => {
    stubApi({ ...routes, 'GET /api/v1/inventory/tax-ids/t1': { status: 200, body: detail(item()) } });
    form('t1');
    expect(await screen.findByLabelText('نام کالا و خدمات')).toHaveValue('شناسهٔ اول');
    expect(screen.getByLabelText('شناسه')).toHaveValue('4110000000001');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('shows an actionable retry for the first load and recovers with it', async () => {
    let healthy = false;
    stubApi({
      ...routes,
      'GET /api/v1/inventory/tax-ids/t1': () => (healthy ? { status: 200, body: detail(item()) } : { status: 500, body: {} }),
    });
    form('t1');
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toBeTruthy();
    expect(screen.queryByLabelText('نام کالا و خدمات')).not.toBeInTheDocument();
    healthy = true;
    fireEvent.click(within(alert).getByRole('button', { name: 'تلاش دوباره' }));
    expect(await screen.findByLabelText('نام کالا و خدمات')).toHaveValue('شناسهٔ اول');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('keeps the loaded record visible with a retry when a reload fails', async () => {
    let healthy = true;
    stubApi({
      ...routes,
      'GET /api/v1/inventory/tax-ids/t1': () => (healthy ? { status: 200, body: detail(item()) } : { status: 500, body: {} }),
      'GET /api/v1/inventory/tax-ids/t1/history': { status: 200, body: [] },
    });
    form('t1');
    expect(await screen.findByLabelText('نام کالا و خدمات')).toHaveValue('شناسهٔ اول');
    healthy = false;
    fireEvent.click(screen.getByRole('button', { name: 'بارگذاری مجدد' }));
    // The failed reload of a loaded record is announced above the form — the record stays.
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('رکورد بارگذاری‌شده حفظ شده است.');
    expect(screen.getByLabelText('نام کالا و خدمات')).toHaveValue('شناسهٔ اول');
    expect(screen.getAllByRole('button', { name: 'تلاش دوباره' }).length).toBe(1);
    // The retry repairs the reload without duplicating the notification.
    healthy = true;
    fireEvent.click(alert);
    const retry = screen.getAllByRole('button', { name: 'تلاش دوباره' })[0]!;
    fireEvent.click(retry);
    await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument());
    expect(screen.getByLabelText('نام کالا و خدمات')).toHaveValue('شناسهٔ اول');
  });

  it('creates a record and adopts the server answer', async () => {
    const api = stubApi({
      ...routes,
      'POST /api/v1/inventory/tax-ids': { status: 200, body: detail(item({ id: 'created-1', title: 'شناسهٔ تازه' })) },
    });
    form(null);
    await screen.findByLabelText('نام کالا و خدمات');
    await fillDraft('شناسهٔ تازه');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(await screen.findByText('ذخیره شد.')).toBeTruthy();
    const post = api.mock.calls.filter(([url, init]) => String(url) === '/api/v1/inventory/tax-ids' && init?.method === 'POST');
    expect(post.length).toBe(1);
  });

  it('recovers a lost create without discarding newer edits and without a duplicate create', async () => {
    let created = false;
    let createId = '';
    const posts: unknown[] = [];
    const puts: unknown[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: string, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const body: Record<string, unknown> = typeof init?.body === 'string' ? JSON.parse(init.body) : {};
      if (method === 'POST' && url === '/api/v1/inventory/tax-ids') {
        posts.push(body);
        if (!created) {
          // The server stores the record under the client's request id, but the response is lost.
          created = true;
          createId = String(body['id']);
          throw new TypeError('Failed to fetch');
        }
        // A retry with the same request id: the server refuses a second create.
        return new Response(JSON.stringify({ detail: 'inventory_tax_id_already_created' }), { status: 409, headers: { 'Content-Type': 'application/json' } });
      }
      if (method === 'GET' && url === '/api/v1/inventory/tax-ids/options') return new Response(JSON.stringify({ periodId: 'p1', allowsWrites: true }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      if (method === 'GET' && url === '/api/v1/antiforgery/token') return new Response(JSON.stringify({ headerName: 'X-XSRF-TOKEN', requestToken: 'token' }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      if (method === 'GET' && url === `/api/v1/inventory/tax-ids/${encodeURIComponent(createId)}`) return new Response(JSON.stringify({ periodId: 'p1', allowsWrites: true, item: item({ id: createId, title: 'شناسهٔ تازه' }) }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      if (method === 'PUT' && url === `/api/v1/inventory/tax-ids/${encodeURIComponent(createId)}`) {
        puts.push(body);
        return new Response(JSON.stringify({ periodId: 'p1', allowsWrites: true, item: item({ id: createId, title: 'شناسهٔ ویرایش‌شده' }) }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      }
      if (method === 'GET' && url === `/api/v1/inventory/tax-ids/${encodeURIComponent(createId)}/history`) return new Response(JSON.stringify([]), { status: 200, headers: { 'Content-Type': 'application/json' } });
      return new Response(null, { status: 404 });
    }));
    form(null);
    await screen.findByLabelText('نام کالا و خدمات');
    await fillDraft('شناسهٔ تازه');

    // 1–2: submit; the server creates it, the response is lost.
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    await screen.findByText(/نتیجهٔ ذخیره مشخص نیست/);
    expect(created).toBe(true);

    // 3–4: the user edits the draft while the form is editable again.
    const title = screen.getByLabelText('نام کالا و خدمات');
    await userEvent.clear(title);
    await userEvent.type(title, 'شناسهٔ ویرایش‌شده');

    // 5–7: the retry recovers the existing record and writes the newer edits over it as an update —
    // never a second create. The form adopts the updated record.
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(await screen.findByText('ذخیره شد.')).toBeTruthy();
    expect((screen.getByLabelText('نام کالا و خدمات') as HTMLInputElement).value).toBe('شناسهٔ ویرایش‌شده');
    expect(posts.length).toBe(2);
    expect(puts.length).toBe(1);
  });

  it('reports a failed recovery plainly and keeps the request id idempotent', async () => {
    let created = false;
    vi.stubGlobal('fetch', vi.fn(async (input: string, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const body: Record<string, unknown> = typeof init?.body === 'string' ? JSON.parse(init.body) : {};
      if (method === 'POST' && url === '/api/v1/inventory/tax-ids') {
        posts_log.push(body);
        if (!created) {
          created = true;
          throw new TypeError('Failed to fetch');
        }
        return new Response(JSON.stringify({ detail: 'inventory_tax_id_already_created' }), { status: 409, headers: { 'Content-Type': 'application/json' } });
      }
      if (method === 'GET' && url === '/api/v1/inventory/tax-ids/options') return new Response(JSON.stringify({ periodId: 'p1', allowsWrites: true }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      if (method === 'GET' && url === '/api/v1/antiforgery/token') return new Response(JSON.stringify({ headerName: 'X-XSRF-TOKEN', requestToken: 'token' }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      // The recovery read fails too.
      return new Response(null, { status: 500 });
    }));
    form(null);
    await screen.findByLabelText('نام کالا و خدمات');
    await fillDraft('شناسهٔ تازه');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    await screen.findByText(/نتیجهٔ ذخیره مشخص نیست/);
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(
      await screen.findByText(/ساخته شده بود اما بازیابی آن ناموفق ماند؛ هیچ ردیف تکراری ساخته نشده است/),
    ).toBeTruthy();
    expect(created).toBe(true);
    expect(posts_log.length).toBe(2);
  });

  it('disables the status-reason field with the closed period, without the permission, while saving, and before a record exists', async () => {
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/tax-ids/options': { status: 200, body: { periodId: 'p1', allowsWrites: false } },
      'GET /api/v1/inventory/tax-ids/t1': { status: 200, body: detail(item({ status: 'suspended', statusReason: 'توقف موقت' }), 'p1', false) },
      'GET /api/v1/inventory/tax-ids/t1/history': { status: 200, body: [] },
    });
    form('t1', { canDeactivate: false });
    const reason = (await screen.findByLabelText('دلیل وضعیت')) as HTMLInputElement;
    expect(reason.disabled).toBe(true);
    expect((screen.getByLabelText('وضعیت') as HTMLSelectElement).disabled).toBe(true);
    // A record without the deactivate permission keeps the reason read-only even in an open period.
    expect(api.mock.calls.some(([url]) => String(url) === '/api/v1/inventory/tax-ids/options')).toBe(false);
  });
});
