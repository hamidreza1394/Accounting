import { cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { latinNumber, taxIdExportUrl } from '../taxid/api';
import { TaxIdForm } from '../taxid/TaxIdForm';
import { TaxIdsPage } from '../taxid/TaxIdsPage';

const item = {
  id: 't1', code: '2720000019175', title: 'کیف اداری', kind: 'publicDomestic', kindTitle: 'عمومی داخل', vatRate: 10,
  status: 'active', statusReason: '', issuedOn: '2025-08-27', effectiveOn: null, expiresOn: null,
  updatedAtUtc: '2026-12-01T08:00:00Z', rowVersion: 'v1',
};
const list = { periodId: 'p1', allowsWrites: true, items: [item] };
const rights = { canCreate: true, canEdit: true, canDeactivate: true, canDelete: true, onUnauthenticated: () => true };
const inRouter = (node: React.ReactNode) => render(<RouterProvider routes={[]}>{node}</RouterProvider>);

afterEach(() => {
  cleanup();
  resetFormsForTests();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('TaxIdsPage', () => {
  it('lists the identifiers in the shared list design', async () => {
    stubApi({ ...antiforgeryRoute, 'GET /api/v1/inventory/tax-ids': { status: 200, body: list } });
    inRouter(<TaxIdsPage companyId="c1" {...rights} />);

    expect(await screen.findByRole('button', { name: 'کیف اداری' })).toBeTruthy();
    expect(screen.getByText('۲۷۲۰۰۰۰۰۱۹۱۷۵')).toBeTruthy();
    expect(screen.getByRole('toolbar', { name: 'ابزار فهرست' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'فایل الگوی Excel' })).toBeTruthy();
  });
});

describe('TaxIdForm', () => {
  it('names what is missing and sends nothing', async () => {
    const calls = stubApi({ ...antiforgeryRoute, 'GET /api/v1/inventory/tax-ids/options': { status: 200, body: { periodId: 'p1', allowsWrites: true } } });
    inRouter(<TaxIdForm taxId={null} {...rights} />);
    await userEvent.type(await screen.findByLabelText('شناسه'), '123');

    expect(screen.getByText('۳ از ۱۳ رقم')).toBeTruthy();
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect((await screen.findByRole('alert')).textContent).toContain('شناسه (۱۳ رقم)');
    expect(calls.mock.calls.every(([, init]) => (init?.method ?? 'GET') === 'GET')).toBe(true);
  });

  it('writes a changed status with its reason on the status address only', async () => {
    let sent: unknown;
    stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/tax-ids/t1': { status: 200, body: { periodId: 'p1', allowsWrites: true, item } },
      'GET /api/v1/inventory/tax-ids/t1/history': { status: 200, body: [] },
      'POST /api/v1/inventory/tax-ids/t1/status': ({ body }) => {
        sent = body;
        return { status: 200, body: { periodId: 'p1', allowsWrites: true, item: { ...item, status: 'suspended', statusReason: 'بررسی', rowVersion: 'v2' } } };
      },
    });
    inRouter(<TaxIdForm taxId="t1" {...rights} />);
    await userEvent.click(await screen.findByRole('combobox', { name: 'وضعیت' }));
    await userEvent.click(screen.getByRole('option', { name: 'معلق' }));
    await userEvent.type(screen.getByLabelText('دلیل وضعیت'), 'بررسی');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent).toEqual({ periodId: 'p1', rowVersion: 'v1', status: 'suspended', reason: 'بررسی' }));
    expect(await screen.findByText('ذخیره شد.')).toBeTruthy();
  });

  it('is read only in a closed period', async () => {
    stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/tax-ids/t1': { status: 200, body: { periodId: 'p1', allowsWrites: false, item } },
      'GET /api/v1/inventory/tax-ids/t1/history': { status: 200, body: [] },
    });
    inRouter(<TaxIdForm taxId="t1" {...rights} />);

    expect(await screen.findByLabelText('شناسه')).toHaveAttribute('readonly');
    expect(screen.getByRole('button', { name: 'ذخیره' })).toHaveAttribute('aria-disabled', 'true');
  });
});

describe('TaxIdForm after a lost create answer', () => {
  it('writes what was typed meanwhile over the stored record', async () => {
    vi.spyOn(crypto, 'getRandomValues').mockImplementation((array) => array);
    const id = '00000000-0000-4000-8000-000000000000';
    const stored = { ...item, id, title: 'عنوان اول' };
    let written: unknown;
    stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/tax-ids/options': { status: 200, body: { periodId: 'p1', allowsWrites: true } },
      'POST /api/v1/inventory/tax-ids': { status: 409, body: { detail: 'inventory_tax_id_already_created' } },
      [`GET /api/v1/inventory/tax-ids/${id}`]: { status: 200, body: { periodId: 'p1', allowsWrites: true, item: stored } },
      [`PUT /api/v1/inventory/tax-ids/${id}`]: ({ body }) => {
        written = body;
        return { status: 200, body: { periodId: 'p1', allowsWrites: true, item: { ...stored, title: 'عنوان تازه', rowVersion: 'v2' } } };
      },
    });
    inRouter(<TaxIdForm taxId={null} {...rights} />);
    await userEvent.type(await screen.findByLabelText('شناسه'), item.code);
    await userEvent.type(screen.getByLabelText('نام کالا و خدمات'), 'عنوان تازه');
    await userEvent.click(screen.getByRole('combobox', { name: 'نوع' }));
    await userEvent.click(screen.getByRole('option', { name: 'عمومی داخل' }));
    await userEvent.type(screen.getByLabelText('ارزش افزوده (٪)'), '10');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(written).toMatchObject({ title: 'عنوان تازه', rowVersion: 'v1' }));
    vi.restoreAllMocks();
  });
});

describe('tax id addresses and numbers', () => {
  it('reads Persian digits and names only chosen rows in the export', () => {
    expect(latinNumber(' ۹٫۵ ')).toBe('9.5');
    expect(taxIdExportUrl([])).toContain('/inventory/tax-ids/export');
    expect(taxIdExportUrl(['a', 'b'])).toContain('export?id=a&id=b');
  });
});
