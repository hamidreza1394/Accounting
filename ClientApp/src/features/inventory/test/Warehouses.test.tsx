import { act, cleanup, fireEvent, render, renderHook, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { TabList } from '../storage/formParts';
import { requestFormTab, useFormTab } from '../warehouse/formTab';
import { storageChanged, useStorageChanges } from '../storage/changes';
import { BulkAddDialog, parseCodeRows } from '../warehouse/BulkAddDialog';
import { WarehouseForm } from '../warehouse/WarehouseForm';
import { WarehousesPage } from '../warehouse/WarehousesPage';

const row = (id: string, code: string, name: string) => ({
  id, code, name, status: 'active', statusReason: '', type: 'raw', typeTitle: 'مواد اولیه', storageCenterId: null,
  centerName: '', itemCount: 0, externalCode: '', gln: '', startDate: null, updatedAtUtc: '2026-12-01T08:00:00Z', rowVersion: 'v1',
});
const list = { periodId: 'p1', allowsWrites: true, items: [row('w1', '01', 'انبار مواد'), row('w2', '02', 'انبار قطعات')] };
const options = {
  periodId: 'p1', allowsWrites: true, codeLength: 2, nextCode: '03', centers: [],
  types: [{ key: 'raw', title: 'مواد اولیه' }], canChooseProducts: true,
};
const rights = { canCreate: true, canEdit: true, canDeactivate: true, canDelete: true, onUnauthenticated: () => true };
const inRouter = (node: React.ReactNode) => render(<RouterProvider routes={[]}>{node}</RouterProvider>);
const press = (code: string, keys: { ctrlKey?: boolean; altKey?: boolean }) => fireEvent.keyDown(window, { code, ...keys });

afterEach(() => {
  cleanup();
  resetFormsForTests();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('WarehousesPage', () => {
  const page = async () => {
    stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/warehouses': { status: 200, body: list },
      'GET /api/v1/inventory/warehouses/options': { status: 200, body: options },
    });
    inRouter(<WarehousesPage {...rights} />);
    await screen.findByRole('table');
  };

  it('shows each command with its key in the tooltip', async () => {
    await page();

    expect(screen.getByRole('button', { name: 'خروجی Excel' }).getAttribute('title')).toBe('خروجی Excel (Alt+X)');
    expect(screen.getByRole('button', { name: 'جدید' }).getAttribute('title')).toBe('جدید (Alt+N)');
  });

  it('runs the toolbar by keyboard and deletes only a selected row', async () => {
    await page();

    press('KeyD', { ctrlKey: true });
    expect(screen.queryByRole('alertdialog')).toBeNull();

    press('KeyA', { altKey: true });
    press('KeyD', { ctrlKey: true });
    expect(await screen.findByRole('alertdialog')).toBeTruthy();
  });

  it('moves to the search box by keyboard', async () => {
    await page();

    press('Slash', { altKey: true });

    expect(screen.getByLabelText('جستجوی سریع')).toHaveFocus();
  });
});

describe('WarehouseForm', () => {
  const api = () =>
    stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/warehouses/options': { status: 200, body: options },
      'POST /api/v1/inventory/warehouses': { status: 409, body: { detail: 'storage_duplicate_code' } },
    });

  it('runs «ذخیره» with Ctrl+S, also from a field and with a Persian layout', async () => {
    api();
    inRouter(<WarehouseForm warehouseId={null} {...rights} />);
    const name = await screen.findByLabelText(/^عنوان انبار/);
    await userEvent.type(name, 'انبار تازه');
    expect(screen.queryByRole('alert')).toBeNull();

    fireEvent.keyDown(name, { key: 'س', code: 'KeyS', ctrlKey: true });

    // The centre is still missing, so saving answers with the form's own message.
    expect((await screen.findByRole('alert')).textContent).toContain('مرکز');
  });

  it('switches tabs with Alt and a number', async () => {
    api();
    inRouter(<WarehouseForm warehouseId={null} {...rights} />);
    await screen.findByLabelText(/^عنوان انبار/);

    press('Digit2', { altKey: true });

    expect(screen.getByRole('tab', { selected: true }).getAttribute('title')).toContain('Alt+2');
  });
});

describe('a tab asked for from the list', () => {
  it('reaches the open form of that warehouse only, and a form opened afterwards', () => {
    const open = renderHook(() => useFormTab('w1'));

    act(() => requestFormTab('w2', 'audit'));
    expect(open.result.current[0]).toBe('main');
    expect(renderHook(() => useFormTab('w2')).result.current[0]).toBe('audit');

    act(() => requestFormTab('w1', 'items'));
    expect(open.result.current[0]).toBe('items');
  });
});

describe('tabs inside a modal', () => {
  it('advertise no shortcut, because none runs while a dialog is open', () => {
    render(<TabList label="روش" items={[{ id: 'a', label: 'الف' }]} value="a" onSelect={() => undefined} noShortcuts />);
    expect(screen.getByRole('tab').getAttribute('title')).toBeNull();
    expect(screen.getByRole('tab').getAttribute('data-shortcut')).toBeNull();
  });
});

describe('parseCodeRows', () => {
  it('reads one code and place per line', () => {
    expect(parseCodeRows('1001\n1002\tقفسه الف')).toHaveLength(2);
  });
});

const detail = (overrides: Record<string, unknown> = {}) => ({
  periodId: 'p1', allowsWrites: true, id: 'w1', rowVersion: 'v1', code: '01', name: 'انبار مواد', status: 'active', statusReason: '',
  type: 'raw', storageCenterId: 'c1', gln: '', externalCode: '', startDate: null, stockControl: 'follow', negativeStock: 'follow',
  sellable: true, tafsiliCode: '', tafsiliTitle: '', inUse: false, items: [], notes: [], messages: [], attachments: [],
  createdAtUtc: '2026-12-01T08:00:00Z', updatedAtUtc: '2026-12-01T08:00:00Z', ...overrides,
});
const withCenter = { ...options, centers: [{ id: 'c1', code: '01', name: 'مرکز تهران', status: 'active' }] };
const base = '/api/v1/inventory/warehouses';
const formRoutes = { ...antiforgeryRoute, [`GET ${base}/options`]: { status: 200, body: withCenter } };
const sent = (mock: ReturnType<typeof stubApi>, method: string, part = '') =>
  mock.mock.calls
    .filter(([url, init]) => init?.method === method && url.includes(part))
    .map(([, init]) => JSON.parse(String(init?.body)));
const save = () => screen.getByRole('button', { name: 'ذخیره' });
const newer = () => screen.findByRole('button', { name: 'بارگذاری نسخهٔ تازه' });
const otherContext = /شرکت یا دوره مالی فعال تغییر کرده است/;
const attach = async (user: ReturnType<typeof userEvent.setup>, name = 'نامه.txt') => {
  await user.click(await screen.findByRole('tab', { name: /پیوست/ }));
  await user.upload(document.querySelector('input[type="file"]') as HTMLInputElement, new File(['abc'], name));
};

describe('WarehouseForm and the fiscal period of the page header', () => {
  it('refuses to open for another period instead of loading forever', async () => {
    stubApi({ ...formRoutes, [`GET ${base}/w1`]: { status: 200, body: detail() } });
    inRouter(<WarehouseForm warehouseId="w1" periodId="another-period" {...rights} />);

    expect(await screen.findByText(otherContext)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'ذخیره' })).toBeNull();
    expect(screen.queryByText('در حال دریافت انبار…')).toBeNull();
  });

  it('refuses a record that was read in another period than the options', async () => {
    stubApi({ ...formRoutes, [`GET ${base}/w1`]: { status: 200, body: detail({ periodId: 'p2' }) } });
    inRouter(<WarehouseForm warehouseId="w1" periodId="p1" {...rights} />);

    expect(await screen.findByText(otherContext)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'ذخیره' })).toBeNull();
  });

  it('never moves queued work to the period another browser tab switched to, also after loading the newer version', async () => {
    let switched = false;
    const api = stubApi({
      ...formRoutes,
      [`GET ${base}/options`]: () => ({ status: 200, body: { ...withCenter, periodId: switched ? 'p2' : 'p1' } }),
      [`GET ${base}/w1`]: { status: 200, body: detail() },
      [`PUT ${base}/w1`]: { status: 409, body: { detail: 'inventory_concurrency_conflict' } },
    });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId="w1" periodId="p1" {...rights} />);

    await attach(user);
    switched = true;
    storageChanged();
    expect(await screen.findByText(otherContext)).toBeTruthy();
    await user.click(save());
    await user.click(await newer());
    expect(await screen.findByText(otherContext)).toBeTruthy();
    await user.click(save());

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(2));
    expect(sent(api, 'PUT').map((body: { periodId: string }) => body.periodId)).toEqual(['p1', 'p1']);
  });
});

describe('WarehouseForm attachments and reloading', () => {
  const file = { id: 'a1', name: 'قدیمی.txt', size: 3 };

  it('keeps the files still waiting to be uploaded or removed when the newer version is loaded', async () => {
    let puts = 0;
    let reads = 0;
    const api = stubApi({
      ...formRoutes,
      [`GET ${base}/w1`]: () => ({ status: 200, body: detail({ attachments: [file], ...((reads += 1) > 1 ? { name: 'انبار تازه' } : {}) }) }),
      [`PUT ${base}/w1`]: () =>
        (puts += 1) === 1 ? { status: 409, body: { detail: 'inventory_concurrency_conflict' } } : { status: 200, body: detail({ attachments: [file] }) },
      [`POST ${base}/w1/attachments/a1/delete`]: { status: 204 },
      [`POST ${base}/w1/attachments`]: { status: 204 },
    });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId="w1" {...rights} />);

    await attach(user);
    await user.click(screen.getByRole('button', { name: 'حذف پیوست قدیمی.txt' }));
    await user.click(save());
    await user.click(await newer());
    expect(await screen.findByRole('heading', { name: 'انبار تازه' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'حذف پیوست نامه.txt' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'حذف پیوست قدیمی.txt' })).toBeNull();
    await user.click(save());

    await waitFor(() => expect(sent(api, 'POST', '/attachments')).toHaveLength(2));
    expect(sent(api, 'POST', '/a1/delete')).toEqual([{ periodId: 'p1' }]);
  });

  it('reads the already stored record of a new form instead of blanking it', async () => {
    const api = stubApi({
      ...formRoutes,
      [`POST ${base}`]: { status: 200, body: detail() },
      [`GET ${base}/w1`]: { status: 200, body: detail({ rowVersion: 'v3', name: 'انبار تغییرکرده' }) },
      [`PUT ${base}/w1`]: { status: 409, body: { detail: 'inventory_concurrency_conflict' } },
      [`POST ${base}/w1/attachments`]: { status: 429, body: {} },
    });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId={null} {...rights} />);

    await user.type(await screen.findByLabelText(/^عنوان انبار/), 'انبار مواد');
    await user.selectOptions(screen.getByRole('combobox', { name: /مرکز نگهداری کالا/ }), 'c1');
    await attach(user);
    await user.click(save());
    expect(await screen.findByText(/پیوست‌ها کامل ذخیره نشدند/)).toBeTruthy();
    await user.click(save());
    await user.click(await newer());

    expect(await screen.findByRole('heading', { name: 'انبار تغییرکرده' })).toBeTruthy();
    await user.click(save());
    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(2));
    expect(sent(api, 'PUT')[1]).toMatchObject({ rowVersion: 'v3', name: 'انبار تغییرکرده' });
  });

  it('sends a file again with the same upload id', async () => {
    let uploads = 0;
    const api = stubApi({
      ...formRoutes,
      [`GET ${base}/w1`]: { status: 200, body: detail() },
      [`PUT ${base}/w1`]: { status: 200, body: detail({ rowVersion: 'v2' }) },
      [`POST ${base}/w1/attachments`]: () => ((uploads += 1) === 1 ? { status: 429, body: {} } : { status: 204 }),
    });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId="w1" {...rights} />);

    await attach(user);
    await user.click(save());
    expect(await screen.findByText(/پیوست‌ها کامل ذخیره نشدند/)).toBeTruthy();
    await user.click(save());

    await waitFor(() => expect(sent(api, 'POST', '/attachments')).toHaveLength(2));
    const posts = sent(api, 'POST', '/attachments') as { uploadId: string }[];
    expect(posts[0]!.uploadId).toMatch(/^[0-9a-f-]{36}$/);
    expect(posts[1]!.uploadId).toBe(posts[0]!.uploadId);
  });

  it('takes a file that is already gone as removed, so later saves are not blocked', async () => {
    let reads = 0;
    stubApi({
      ...formRoutes,
      [`GET ${base}/w1`]: () => ({ status: 200, body: detail((reads += 1) === 1 ? { attachments: [file] } : {}) }),
      [`PUT ${base}/w1`]: { status: 200, body: detail({ attachments: [file], rowVersion: 'v2' }) },
      [`POST ${base}/w1/attachments/a1/delete`]: { status: 404, body: { detail: 'storage_not_found' } },
    });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId="w1" {...rights} />);

    await user.click(await screen.findByRole('tab', { name: /پیوست/ }));
    await user.click(screen.getByRole('button', { name: 'حذف پیوست قدیمی.txt' }));
    await user.click(save());

    expect(await screen.findByText('ذخیره شد.')).toBeTruthy();
    expect(screen.queryByText('تغییرات ذخیره نشده')).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
  });
});

describe('BulkAddDialog', () => {
  const product = { id: 'i1', code: '1001', name: 'پیچ', group: '' };
  const dialogRoutes = {
    ...antiforgeryRoute,
    [`GET ${base}`]: { status: 200, body: list },
    [`POST ${base}/items-catalog`]: { status: 200, body: { items: [product], total: 1 } },
  };
  const open = () => {
    const onClose = vi.fn();
    const onDone = vi.fn();
    inRouter(<BulkAddDialog periodId="p1" initial={['w1', 'w2']} products={[product]} onClose={onClose} onDone={onDone} />);
    return { onClose, onDone };
  };

  it('says that a part was written when a later warehouse group is refused, and reloads on close', async () => {
    let calls = 0;
    stubApi({
      ...dialogRoutes,
      [`POST ${base}/items`]: () =>
        (calls += 1) === 1 ? { status: 200, body: { added: 1, skipped: 0, unknownCodes: [] } } : { status: 409, body: {} },
    });
    const changed = vi.fn();
    renderHook(() => useStorageChanges(changed));
    const user = userEvent.setup();
    const { onClose, onDone } = open();

    // A second place makes a second request.
    await user.type(await screen.findByLabelText('محل در انبار قطعات'), 'قفسه');
    await user.click(screen.getByRole('button', { name: 'ثبت' }));

    expect((await screen.findByRole('alert')).textContent).toContain('فقط بخشی ثبت شد');
    expect(changed).toHaveBeenCalledTimes(1);
    await user.click(screen.getByRole('button', { name: 'انصراف' }));
    expect(onDone).toHaveBeenCalledWith(expect.stringContaining('فقط بخشی ثبت شد'));
    expect(onClose).not.toHaveBeenCalled();
  });

  it('keeps Shift+Tab inside while the dialog itself holds the focus', async () => {
    stubApi(dialogRoutes);
    open();
    await screen.findByLabelText('محل در انبار قطعات');
    const dialog = screen.getByRole('dialog');
    dialog.focus();

    expect(fireEvent.keyDown(dialog, { key: 'Tab', shiftKey: true })).toBe(false);

    expect(screen.getByRole('button', { name: 'انصراف' })).toHaveFocus();
  });

  it('stays open while a request is on its way', async () => {
    stubApi(dialogRoutes);
    const answered = vi.mocked(fetch).getMockImplementation()!;
    vi.stubGlobal('fetch', (input: string, init?: RequestInit) =>
      input === `${base}/items` ? new Promise<Response>(() => undefined) : answered(input, init));
    const user = userEvent.setup();
    const { onClose } = open();
    await screen.findByLabelText('محل در انبار قطعات');

    await user.click(screen.getByRole('button', { name: 'ثبت' }));
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });

    expect(onClose).not.toHaveBeenCalled();
    expect((screen.getByRole('button', { name: 'بستن' }) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole('button', { name: 'انصراف' }) as HTMLButtonElement).disabled).toBe(true);
  });
});
