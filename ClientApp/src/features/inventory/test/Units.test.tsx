import { cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { UnitForm } from '../unit/UnitForm';
import { UnitsPage } from '../unit/UnitsPage';

const list = {
  periodId: 'p1',
  allowsWrites: true,
  items: [
    { id: 'u1', code: 1, name: 'کیلوگرم', shortName: 'کیلو', dimension: 'weight', dimensionTitle: 'وزن', status: 'active', statusReason: '', updatedAtUtc: '2026-12-01T08:00:00Z', rowVersion: 'v1' },
  ],
};
const options = { periodId: 'p1', allowsWrites: true, nextCode: 2, dimensions: [{ key: 'weight', title: 'وزن' }, { key: 'volume', title: 'حجم' }] };
const detail = {
  periodId: 'p1', allowsWrites: true, id: 'u1', rowVersion: 'v1', code: 1, name: 'کیلوگرم', shortName: 'کیلو', dimension: 'weight',
  status: 'active', statusReason: '', notes: [], messages: [], attachments: [],
};
const rights = { canCreate: true, canEdit: true, canDeactivate: true, canDelete: true, onUnauthenticated: () => true };
const inRouter = (node: React.ReactNode) => render(<RouterProvider routes={[]}>{node}</RouterProvider>);

afterEach(() => {
  cleanup();
  resetFormsForTests();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('UnitsPage', () => {
  it('lists the units with the shared toolbar', async () => {
    stubApi({ ...antiforgeryRoute, 'GET /api/v1/inventory/units': { status: 200, body: list } });
    inRouter(<UnitsPage {...rights} />);

    expect(await screen.findByRole('button', { name: 'کیلوگرم' })).toBeTruthy();
    expect(screen.getByRole('toolbar', { name: 'ابزار فهرست' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'جدید' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'حذف' })).toBeDisabled();
  });
});

describe('UnitForm', () => {
  it('keeps «جدید» off on a new unit and names the missing fields', async () => {
    stubApi({ ...antiforgeryRoute, 'GET /api/v1/inventory/units/options': { status: 200, body: options } });
    inRouter(<UnitForm unitId={null} {...rights} />);
    await screen.findByLabelText(/^عنوان \*/);

    expect(screen.getByRole('button', { name: 'جدید' })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect((await screen.findByRole('alert')).textContent).toContain('عنوان، بعد سنجش');
  });

  it('names the missing reason of a unit that is not active before sending it', async () => {
    stubApi({ ...antiforgeryRoute, 'GET /api/v1/inventory/units/options': { status: 200, body: options } });
    inRouter(<UnitForm unitId={null} {...rights} />);
    await screen.findByLabelText(/^عنوان \*/);

    await userEvent.click(screen.getByRole('button', { name: /غیرفعال/ }));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect((await screen.findByRole('alert')).textContent).toContain('دلیل تغییر وضعیت');
  });

  it('saves a change with the version it read and shows the refusal of the server', async () => {
    const api = stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/units/options': { status: 200, body: options },
      'GET /api/v1/inventory/units/u1': { status: 200, body: detail },
      'GET /api/v1/inventory/units/u1/history': { status: 200, body: [] },
      'PUT /api/v1/inventory/units/u1': { status: 409, body: { code: 'inventory_duplicate_unit' } },
    });
    inRouter(<UnitForm unitId="u1" {...rights} />);
    const name = await screen.findByLabelText(/^عنوان \*/);
    await waitFor(() => expect(name).toHaveValue('کیلوگرم'));

    expect(screen.getByRole('button', { name: 'ذخیره' })).toBeDisabled();
    await userEvent.type(name, ' صنعتی');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect(await screen.findByRole('alert')).toBeTruthy();
    expect(name).toHaveValue('کیلوگرم صنعتی');
    const put = api.mock.calls.find(([, init]) => init?.method === 'PUT');
    expect(JSON.parse(String(put?.[1]?.body))).toMatchObject({ name: 'کیلوگرم صنعتی', rowVersion: 'v1' });
  });
});
