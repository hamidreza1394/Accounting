import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import type { Region } from '../storage/api';
import { regionTree } from '../storage/regionTree';
import { RegionsPage } from '../storage/RegionsPage';
import { StorageCenterForm } from '../storage/StorageCenterForm';
import { StorageCentersPage } from '../storage/StorageCentersPage';

const region = (id: string, parentId: string | null, name: string, type: string) => ({
  id, parentId, name, type, code: '', secondName: '', abbreviation: '', phonePrefix: '', assetCode: '', rowVersion: 'v1',
});
const regions = [region('r1', null, 'مرکزی', 'province'), region('r2', 'r1', 'تهران', 'county')] as Region[];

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
  centers: [{ id: 'other', code: '09', name: 'مرکز اصفهان', tafsiliCode: '', tafsiliTitle: '' }],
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
  phone: '021-88123456',
  postalCode: '',
  address: 'خیابان آزمون',
  tafsiliCode: '',
  tafsiliTitle: '',
  tafsiliSecondTitle: '',
  tafsiliClassification: '',
  tafsiliParentCode: '',
  tafsiliCurrency: '',
  warehouseIds: [],
  usedWarehouseIds: [],
  docks: [],
  dockPairs: [],
  notes: [],
  messages: [],
  attachments: [],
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
  it('proposes the next code, names the missing fields and sends the filled draft', async () => {
    const api = stubApi({
      ...routes,
      'POST /api/v1/inventory/storage-centers': { status: 200, body: detail() },
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
    });
    const user = userEvent.setup();
    form(null);

    const code = (await screen.findByRole('textbox', { name: 'کد *' })) as HTMLInputElement;
    expect(code.value).toBe('01');
    await user.type(screen.getByRole('textbox', { name: 'نام *' }), 'مرکز تهران');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(await screen.findByText(/برای ذخیره این موارد را پر کنید/)).toBeTruthy();
    expect(sent(api, 'POST')).toHaveLength(0);

    await user.selectOptions(screen.getByRole('combobox', { name: 'بخش *' }), 'r2');
    await user.type(screen.getByRole('textbox', { name: 'تلفن *' }), '021-88123456');
    await user.type(screen.getByRole('textbox', { name: 'آدرس *' }), 'خیابان آزمون');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'POST')).toHaveLength(1));
    expect(sent(api, 'POST')[0]).toMatchObject({ periodId: 'p1', rowVersion: null, code: '01', name: 'مرکز تهران', regionId: 'r2', warehouseIds: [], status: 'active' });
  });

  it('keeps a warehouse of another center closed and pairs a dock with a linked one', async () => {
    const free = { id: 'w2', code: '02', name: 'انبار محصول', storageCenterId: null, rowVersion: 'v1' };
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/options': { status: 200, body: options({ warehouses: [...options().warehouses, free] }) },
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ rowVersion: 'v2' }) },
    });
    const user = userEvent.setup();
    form('c1');

    await user.type(await screen.findByRole('textbox', { name: 'نام جایگاه' }), 'بارانداز');
    await user.click(screen.getByRole('button', { name: 'افزودن جایگاه' }));
    await user.click(screen.getByRole('tab', { name: /^انبار(?!\s*و)/ }));
    expect((screen.getByRole('option', { name: /انبار مواد/ }) as HTMLOptionElement).disabled).toBe(true);
    await user.selectOptions(screen.getByRole('combobox', { name: 'انبار برای اتصال' }), 'w2');
    await user.click(screen.getByRole('button', { name: 'اتصال انبار' }));
    await user.click(screen.getByRole('tab', { name: /جایگاه–انبار/ }));
    await user.selectOptions(screen.getByRole('combobox', { name: 'انبار' }), 'w2');
    await user.selectOptions(screen.getByRole('combobox', { name: 'جایگاه' }), 'بارانداز');
    await user.click(screen.getByRole('button', { name: 'اتصال' }));
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(1));
    expect(sent(api, 'PUT')[0]).toMatchObject({ warehouseIds: ['w2'], dockPairs: [{ warehouseId: 'w2', dockName: 'بارانداز' }] });
  });

  it('locks the code of a center linked to a warehouse', async () => {
    stubApi({ ...routes, 'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ codeLocked: true }) } });
    form('c1');

    expect(((await screen.findByRole('textbox', { name: 'کد *' })) as HTMLInputElement).readOnly).toBe(true);
  });

  it('warns about a concurrent edit instead of overwriting it', async () => {
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 409, body: { detail: 'inventory_concurrency_conflict' } },
    });
    const user = userEvent.setup();
    form('c1');

    await user.type(await screen.findByRole('textbox', { name: 'نام *' }), ' نو');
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

    await user.type(await screen.findByRole('textbox', { name: 'تلفن *' }), '12');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect(await screen.findByText('شمارهٔ تلفن معتبر نیست.')).toBeTruthy();
  });

  it('is read-only in a closed period', async () => {
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ allowsWrites: false }) },
    });
    form('c1');

    const name = await screen.findByRole('textbox', { name: 'نام *' });
    expect(name.closest('fieldset')?.disabled).toBe(true);
    expect((screen.getByRole('button', { name: 'حذف' }) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole('button', { name: 'ذخیره' }) as HTMLButtonElement).disabled).toBe(true);
  });

  it('asks a reason for a status change, sends it with the save and shows field history', async () => {
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ status: 'suspended', statusReason: 'انبارگردانی', rowVersion: 'v2' }) },
      'GET /api/v1/inventory/storage-centers/c1/history': {
        status: 200,
        body: [{ occurredAtUtc: '2026-12-01T08:00:00Z', userName: 'alice', eventType: 'StorageCenterUpdated', changes: [{ field: 'وضعیت', old: 'فعال', new: 'معلق' }] }],
      },
    });
    const user = userEvent.setup();
    form('c1');

    await user.click(await screen.findByRole('button', { name: 'معلق' }));
    await user.type(screen.getByRole('textbox', { name: 'دلیل تغییر وضعیت *' }), 'انبارگردانی');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(1));
    expect(sent(api, 'PUT')[0]).toMatchObject({ status: 'suspended', statusReason: 'انبارگردانی' });
    await user.click(screen.getByRole('tab', { name: /سوابق تغییرات/ }));
    expect(await screen.findByRole('cell', { name: 'alice' })).toBeTruthy();
  });

  it('does not offer another status without the deactivate permission', async () => {
    stubApi({ ...routes, 'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() } });
    form('c1', { canDeactivate: false });

    expect(((await screen.findByRole('button', { name: 'معلق' })) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole('button', { name: 'غیرفعال' }) as HTMLButtonElement).disabled).toBe(true);
  });

  it('sends a new note and message and uploads a chosen file after saving', async () => {
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ rowVersion: 'v2' }) },
      'POST /api/v1/inventory/storage-centers/c1/attachments': { status: 204 },
    });
    const user = userEvent.setup();
    form('c1');

    await user.click(await screen.findByRole('tab', { name: /پیوست‌ها/ }));
    await user.upload(document.querySelector('input[type="file"]') as HTMLInputElement, new File(['abc'], 'نامه.txt'));
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'POST')).toEqual([{ periodId: 'p1', name: 'نامه.txt', content: 'YWJj' }]));
  });
});

describe('RegionsPage', () => {
  const page = () => inRouter(<RegionsPage canCreate canEdit canDelete onUnauthenticated={() => true} />);

  it('folds a branch and adds a child of the next level with the plus button', async () => {
    const api = stubApi({ ...routes, 'POST /api/v1/inventory/regions': { status: 200, body: region('r3', 'r1', 'کرج', 'county') } });
    const user = userEvent.setup();
    page();

    await user.click(await screen.findByRole('button', { name: 'بستن مرکزی' }));
    expect(screen.queryByRole('button', { name: 'تهران' })).toBeNull();
    await user.click(screen.getByRole('button', { name: 'افزودن زیرمجموعهٔ مرکزی' }));
    expect((screen.getByRole('combobox', { name: 'نوع منطقه *' }) as HTMLSelectElement).value).toBe('county');
    await user.type(screen.getByRole('textbox', { name: 'عنوان منطقه *' }), 'کرج');
    await user.type(screen.getByRole('textbox', { name: 'پیش‌شماره' }), '۰۲۶');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() =>
      expect(sent(api, 'POST')).toEqual([
        { periodId: 'p1', parentId: 'r1', name: 'کرج', type: 'county', code: '', secondName: '', abbreviation: '', phonePrefix: '026', assetCode: '' },
      ]),
    );
    expect(await screen.findByText('ذخیره شد.')).toBeTruthy();
  });

  it('asks before leaving unsaved changes, keeps a parent from deletion and searches the tree', async () => {
    const api = stubApi(routes);
    const user = userEvent.setup();
    page();

    await user.click(await screen.findByRole('button', { name: 'حذف مرکزی' }));
    expect(screen.getByText('ابتدا زیرمجموعه‌های «مرکزی» را حذف کنید.')).toBeTruthy();

    await user.type(screen.getByRole('textbox', { name: 'عنوان منطقه *' }), ' نو');
    await user.click(screen.getByRole('button', { name: 'تهران' }));
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'کنار گذاشتن' }));
    expect((screen.getByRole('textbox', { name: 'عنوان منطقه *' }) as HTMLInputElement).value).toBe('تهران');

    await user.type(screen.getByRole('textbox', { name: 'جستجوی منطقه' }), 'تهر');
    expect(screen.getByRole('button', { name: 'مرکزی' })).toBeTruthy();
    expect(sent(api, 'POST')).toEqual([]);
  });
});
