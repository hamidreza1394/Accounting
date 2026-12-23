import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { regionTree } from '../storage/regionTree';
import { RegionsPage } from '../storage/RegionsPage';
import { StorageCenterForm } from '../storage/StorageCenterForm';
import { StorageCentersPage } from '../storage/StorageCentersPage';

const regions = [
  { id: 'r1', parentId: null, name: 'مرکزی', rowVersion: 'v1' },
  { id: 'r2', parentId: 'r1', name: 'تهران', rowVersion: 'v1' },
];

const options = (overrides: Record<string, unknown> = {}) => ({
  periodId: 'p1',
  allowsWrites: true,
  codeLength: 2,
  codeLengthLocked: false,
  nextCode: '01',
  warehouseCodeLength: 2,
  nextWarehouseCode: '02',
  regions,
  warehouses: [
    { id: 'w1', code: '01', name: 'انبار مواد', storageCenterId: 'other', rowVersion: 'v1' },
  ],
  ...overrides,
});

const detail = (overrides: Record<string, unknown> = {}) => ({
  periodId: 'p1',
  allowsWrites: true,
  id: 'c1',
  rowVersion: 'v1',
  code: '01',
  codeLocked: false,
  name: 'مرکز تهران',
  status: 'active',
  statusReason: '',
  regionId: 'r2',
  keeperName: '',
  phone: '',
  postalCode: '',
  address: '',
  tafsiliCode: '',
  tafsiliTitle: '',
  warehouseIds: [],
  docks: [],
  createdAtUtc: '2026-12-01T08:00:00Z',
  updatedAtUtc: '2026-12-01T08:00:00Z',
  ...overrides,
});

const list = {
  periodId: 'p1',
  allowsWrites: true,
  regions,
  items: [
    { id: 'c1', code: '01', name: 'مرکز تهران', status: 'active', regionId: 'r2', keeperName: 'علي کریمی', phone: '', warehouseCount: 2, updatedAtUtc: '2026-12-01T08:00:00Z' },
    { id: 'c2', code: '02', name: 'مرکز شیراز', status: 'inactive', regionId: null, keeperName: '', phone: '', warehouseCount: 0, updatedAtUtc: '2026-12-01T08:00:00Z' },
  ],
};

const routes = { ...antiforgeryRoute, 'GET /api/v1/inventory/storage-centers/options': { status: 200, body: options() } };
const inRouter = (node: React.ReactNode) => render(<RouterProvider routes={[]}>{node}</RouterProvider>);
const rights = { canCreate: true, canEdit: true, canDeactivate: true, canDelete: true, onUnauthenticated: () => true };
const form = (centerId: string | null, overrides: Partial<typeof rights> = {}) =>
  inRouter(<StorageCenterForm centerId={centerId} {...rights} {...overrides} />);
const sent = (mock: ReturnType<typeof stubApi>, method: string) =>
  mock.mock.calls.filter(([, init]) => init?.method === method).map(([, init]) => JSON.parse(String(init?.body)));

afterEach(() => {
  cleanup();
  resetFormsForTests();
  vi.unstubAllGlobals();
});

describe('regionTree', () => {
  it('orders children under their parent and names the full path', () => {
    expect(regionTree([...regions].reverse()).map((node) => [node.path, node.depth])).toEqual([
      ['مرکزی', 0],
      ['مرکزی / تهران', 1],
    ]);
  });
});

describe('StorageCentersPage', () => {
  it('marks the status in words and searches Persian text with either Arabic or Persian letters', async () => {
    stubApi({ 'GET /api/v1/inventory/storage-centers': { status: 200, body: list } });
    const user = userEvent.setup();
    inRouter(<StorageCentersPage canCreate onUnauthenticated={() => true} />);

    const inactive = (await screen.findByText('مرکز شیراز')).closest('tr') as HTMLTableRowElement;
    expect(within(inactive).getByText('غیرفعال')).toBeTruthy();
    expect((screen.getByRole('button', { name: 'باز کردن' }) as HTMLButtonElement).disabled).toBe(true);

    await user.type(screen.getByRole('textbox', { name: 'جستجو در مراکز' }), 'علی');
    expect(screen.queryByText('مرکز شیراز')).toBeNull();
    await user.click(screen.getByText('مرکز تهران'));
    expect(screen.getByRole('row', { selected: true })).toBeTruthy();
    expect((screen.getByRole('button', { name: 'باز کردن' }) as HTMLButtonElement).disabled).toBe(false);
  });

  it('offers no new center in a closed period', async () => {
    stubApi({ 'GET /api/v1/inventory/storage-centers': { status: 200, body: { ...list, allowsWrites: false } } });
    inRouter(<StorageCentersPage canCreate onUnauthenticated={() => true} />);

    expect(await screen.findByText(/دورهٔ مالی بسته است/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'جدید' })).toBeNull();
  });
});

describe('StorageCenterForm', () => {
  it('proposes the next code, keeps a warehouse of another center closed and sends the draft', async () => {
    const api = stubApi({
      ...routes,
      'POST /api/v1/inventory/storage-centers': { status: 200, body: detail() },
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
    });
    const user = userEvent.setup();
    form(null);

    const code = (await screen.findByRole('textbox', { name: 'کد' })) as HTMLInputElement;
    expect(code.value).toBe('01');
    expect((screen.getByRole('checkbox', { name: /انبار مواد/ }) as HTMLInputElement).disabled).toBe(true);
    await user.type(screen.getByRole('textbox', { name: 'عنوان' }), 'مرکز تهران');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'POST')).toHaveLength(1));
    expect(sent(api, 'POST')[0]).toMatchObject({ periodId: 'p1', rowVersion: null, code: '01', name: 'مرکز تهران', warehouseIds: [] });
  });

  it('locks the code of a center linked to a warehouse', async () => {
    stubApi({ ...routes, 'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ codeLocked: true }) } });
    form('c1');

    expect(((await screen.findByRole('textbox', { name: 'کد' })) as HTMLInputElement).readOnly).toBe(true);
  });

  it('warns about a concurrent edit instead of overwriting it', async () => {
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 409, body: { detail: 'inventory_concurrency_conflict' } },
    });
    const user = userEvent.setup();
    form('c1');

    await user.type(await screen.findByRole('textbox', { name: 'عنوان' }), ' نو');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect(await screen.findByRole('button', { name: 'بارگذاری نسخهٔ تازه' })).toBeTruthy();
    expect((screen.getByRole('button', { name: 'ذخیره' }) as HTMLButtonElement).disabled).toBe(true);
  });

  it('shows the message of the server for an invalid value', async () => {
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 400, body: { errors: { center: ['شمارهٔ تلفن معتبر نیست.'] } } },
    });
    const user = userEvent.setup();
    form('c1');

    await user.type(await screen.findByRole('textbox', { name: 'تلفن' }), '12');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect(await screen.findByText('شمارهٔ تلفن معتبر نیست.')).toBeTruthy();
  });

  it('is read-only in a closed period', async () => {
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ allowsWrites: false }) },
    });
    form('c1');

    const name = await screen.findByRole('textbox', { name: 'عنوان' });
    expect(name.closest('fieldset')?.disabled).toBe(true);
    expect(screen.queryByRole('button', { name: 'حذف' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'تغییر وضعیت' })).toBeNull();
  });

  it('sends a status change with its reason and shows field history', async () => {
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'POST /api/v1/inventory/storage-centers/c1/status': { status: 200, body: detail({ status: 'suspended', statusReason: 'انبارگردانی', rowVersion: 'v2' }) },
      'GET /api/v1/inventory/storage-centers/c1/history': {
        status: 200,
        body: [{ occurredAtUtc: '2026-12-01T08:00:00Z', userName: 'alice', eventType: 'StorageCenterStatusChanged', changes: [{ field: 'وضعیت', old: 'فعال', new: 'معلق' }] }],
      },
    });
    const user = userEvent.setup();
    form('c1');

    await user.click(await screen.findByRole('button', { name: 'تغییر وضعیت' }));
    const dialog = screen.getByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: 'دلیل' }), 'انبارگردانی');
    await user.click(within(dialog).getByRole('button', { name: 'تغییر وضعیت' }));

    expect(await screen.findByText(/این مرکز معلق است/)).toBeTruthy();
    expect(sent(api, 'POST')[0]).toEqual({ periodId: 'p1', rowVersion: 'v1', status: 'suspended', reason: 'انبارگردانی' });

    await user.click(screen.getByRole('tab', { name: 'سوابق تغییرات' }));
    expect(await screen.findByRole('cell', { name: 'alice' })).toBeTruthy();
  });
});

describe('RegionsPage', () => {
  it('opens a branch and adds a child with the plus button', async () => {
    const api = stubApi({ ...routes, 'POST /api/v1/inventory/regions': { status: 204 } });
    const user = userEvent.setup();
    inRouter(<RegionsPage canCreate canEdit canDelete onUnauthenticated={() => true} />);

    await user.click(await screen.findByRole('button', { name: 'زیربخش‌های مرکزی' }));
    expect(screen.queryByText('تهران')).toBeNull();
    await user.click(screen.getByRole('button', { name: 'افزودن زیربخش به مرکزی' }));
    await user.type(screen.getByRole('textbox', { name: 'عنوان بخش' }), 'کرج');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'POST')).toEqual([{ periodId: 'p1', name: 'کرج', parentId: 'r1' }]));
  });
});
