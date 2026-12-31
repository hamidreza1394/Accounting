import { act, cleanup, fireEvent, render, renderHook, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { WorkspaceTabsProvider } from '@/components/shell/WorkspaceTabs';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { TabList } from '../storage/formParts';
import { requestFormTab, useFormTab } from '../warehouse/formTab';
import { storageChanged, useStorageChanges } from '../storage/changes';
import { printScope, requestPrint, scopePrintRequests } from '../../print/printModel';
import { BulkAddDialog, parseCodeRows } from '../warehouse/BulkAddDialog';
import { EditGrid } from '../storage/EditGrid';
import { ExtraTool } from '../storage/Toolbar';
import { ItemsTab } from '../warehouse/ItemsTab';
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

/** Lists inside a record are read only until «ویرایش» opens the section on screen. */
async function unlock() {
  const button = screen.queryByRole('button', { name: 'ویرایش این بخش', pressed: false });
  if (button) await userEvent.click(button);
}

describe('WarehousesPage', () => {
  const page = async () => {
    stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/warehouses': { status: 200, body: list },
      'GET /api/v1/inventory/warehouses/options': { status: 200, body: options },
    });
    inRouter(<WarehousesPage companyId="c1" {...rights} />);
    await screen.findByRole('table');
  };

  it('shows each command with its key in the tooltip', async () => {
    await page();

    // Icon-only buttons: the name and keys are in our own bubble, not a native title that would show a second one.
    const tip = (name: string) => screen.getByRole('button', { name }).querySelector('.tip');
    expect(tip('خروجی Excel')?.textContent).toBe('خروجی ExcelAlt+X');
    expect(tip('جدید')?.textContent).toBe('جدیدAlt+N');
    expect(screen.getByRole('button', { name: 'جدید' }).getAttribute('title')).toBeNull();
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

  it('keeps the shortcuts in the single-page layout, where no pane has a key', async () => {
    api();
    inRouter(
      <WorkspaceTabsProvider workspaceTabs={false}>
        <WarehouseForm warehouseId={null} {...rights} />
      </WorkspaceTabsProvider>,
    );
    const name = await screen.findByLabelText(/^عنوان انبار/);

    fireEvent.keyDown(name, { code: 'KeyS', ctrlKey: true });

    expect((await screen.findByRole('alert')).textContent).toContain('عنوان انبار');
  });

  it('gives each open form its own field ids', async () => {
    api();
    inRouter(
      <>
        <WarehouseForm warehouseId={null} {...rights} />
        <WarehouseForm warehouseId={null} {...rights} />
      </>,
    );

    await waitFor(() => expect(screen.getAllByLabelText('کد')).toHaveLength(2));
    const [first, second] = screen.getAllByLabelText('کد');
    expect(first!.id).not.toBe(second!.id);
  });

  it('moves the focus to the tab its number selects', async () => {
    api();
    inRouter(<WarehouseForm warehouseId={null} {...rights} />);
    await screen.findByLabelText(/^عنوان انبار/);
    screen.getByRole('tab', { selected: true }).focus();

    press('Digit3', { altKey: true });

    expect(screen.getByRole('tab', { selected: true })).toHaveFocus();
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
  it('reaches the form opened next, and leaves a form already open where it is', () => {
    const open = renderHook(() => useFormTab('w1'));

    act(() => requestFormTab('w1', 'items'));
    expect(open.result.current[0]).toBe('main');
    expect(renderHook(() => useFormTab('w1')).result.current[0]).toBe('items');
    expect(renderHook(() => useFormTab('w1')).result.current[0]).toBe('main');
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

  it('keeps the punctuation of a location', () => {
    expect(parseCodeRows('1001\tسالن الف، قفسه ۲\n1002,سالن ب، قفسه ۱\n1003;"راهرو ""۳""، بالا"\n1004,الف,,')).toEqual([
      { code: '1001', location: 'سالن الف، قفسه ۲' },
      { code: '1002', location: 'سالن ب، قفسه ۱' },
      { code: '1003', location: 'راهرو "۳"، بالا' },
      { code: '1004', location: 'الف' },
    ]);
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
  await unlock();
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
      [`POST ${base}`]: { status: 200, body: detail({ code: '03' }) },
      [`GET ${base}/w1`]: { status: 200, body: detail({ rowVersion: 'v3', name: 'انبار تغییرکرده' }) },
      [`PUT ${base}/w1`]: { status: 409, body: { detail: 'inventory_concurrency_conflict' } },
      [`POST ${base}/w1/attachments`]: { status: 429, body: {} },
    });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId={null} {...rights} />);

    await user.type(await screen.findByLabelText(/^عنوان انبار/), 'انبار مواد');
    await user.selectOptions(screen.getByRole('combobox', { name: /مرکز نگهداری کالا/ }), 'c1');
    // A half-typed note keeps the new form on screen after the save.
    await user.click(screen.getByRole('tab', { name: /یادداشت‌ها/ }));
    await unlock();
    await user.type(Array.from(document.querySelectorAll<HTMLInputElement>('[role="tabpanel"] fieldset input')).find((input) => !input.closest('[hidden]'))!, 'نیمه‌کاره');
    await user.click(save());
    expect(await screen.findByText(/^ذخیره شد/)).toBeTruthy();
    // Files can be attached once the record exists.
    await attach(user);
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
    await unlock();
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

  it('drops a preview answered for codes that have changed meanwhile', async () => {
    let answer: (response: Response) => void = () => undefined;
    stubApi(dialogRoutes);
    const answered = vi.mocked(fetch).getMockImplementation()!;
    vi.stubGlobal('fetch', (input: string, init?: RequestInit) =>
      input === `${base}/items` ? new Promise<Response>((resolve) => (answer = resolve)) : answered(input, init));
    const user = userEvent.setup();
    open();
    await screen.findByLabelText('محل در انبار قطعات');
    await user.click(screen.getByRole('tab', { name: /ورود کدها/ }));
    await user.type(screen.getByLabelText('کدهای کالا'), '1001');
    await user.click(screen.getByRole('button', { name: 'پیش‌نمایش' }));
    await user.type(screen.getByLabelText('کدهای کالا'), '2');

    await act(async () => answer(new Response(JSON.stringify({ added: 2, skipped: 0, unknownCodes: [] }), { status: 200, headers: { 'Content-Type': 'application/json' } })));

    await waitFor(() => expect((screen.getByRole('button', { name: 'ثبت' }) as HTMLButtonElement).disabled).toBe(false));
    expect(screen.queryByText(/آمادهٔ ثبت است/)).toBeNull();
  });

  it('hands an unknown result to the opener when the only write is not answered', async () => {
    stubApi(dialogRoutes);
    const answered = vi.mocked(fetch).getMockImplementation()!;
    vi.stubGlobal('fetch', (input: string, init?: RequestInit) =>
      input === `${base}/items` ? Promise.reject(new TypeError('offline')) : answered(input, init));
    const user = userEvent.setup();
    const { onClose, onDone } = open();
    await screen.findByLabelText('محل در انبار قطعات');

    await user.click(screen.getByRole('button', { name: 'ثبت' }));
    await screen.findByRole('alert');
    await user.click(screen.getByRole('button', { name: 'انصراف' }));

    expect(onDone).toHaveBeenCalledWith(expect.stringContaining('نتیجهٔ ذخیره مشخص نیست'));
    expect(onClose).not.toHaveBeenCalled();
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
    expect(screen.getByRole('dialog')).toHaveFocus();
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });

    expect(onClose).not.toHaveBeenCalled();
    expect((screen.getByRole('button', { name: 'بستن' }) as HTMLButtonElement).disabled).toBe(true);
    expect((screen.getByRole('button', { name: 'انصراف' }) as HTMLButtonElement).disabled).toBe(true);
  });
});

const item = (overrides: Record<string, unknown> = {}) => ({
  productId: 'i1', code: '1001', name: 'پیچ', group: '', location: '-', minQuantity: null, maxQuantity: null, otherWarehouses: [], ...overrides,
});
const openItems = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(await screen.findByRole('tab', { name: /جانمایی/ }));
  await unlock();
};

describe('WarehouseForm items', () => {
  const show = (items: unknown[], put: unknown = { status: 200, body: detail() }) => {
    const api = stubApi({
      ...formRoutes,
      [`GET ${base}/w1`]: { status: 200, body: detail({ items }) },
      [`PUT ${base}/w1`]: put as { status: number },
    });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId="w1" {...rights} />);
    return { api, user };
  };

  it('moves to a place called «-» and, apart from it, to no place', async () => {
    const { user } = show([item(), item({ productId: 'i2', name: 'مهره', location: '' })]);
    await openItems(user);
    const move = () => screen.getByRole('combobox', { name: 'انتقال به محل دیگر' });

    await user.click(screen.getByRole('checkbox', { name: 'مهره' }));
    await user.selectOptions(move(), 'at:-');
    expect(screen.getByRole('button', { name: /^-/ }).textContent).toContain('۲');
    await user.selectOptions(move(), 'none');
    expect(screen.getByRole('button', { name: /^-/ }).textContent).toContain('۱');
  });

  it('keeps the place badge aligned with a row while its location is being edited', async () => {
    const { user } = show([item({ location: 'الف' }), item({ productId: 'i2', name: 'مهره', location: 'ب' })]);
    await openItems(user);
    const place = (name: RegExp) => user.click(screen.getByRole('button', { name }));
    const badge = (name: RegExp) => screen.getByRole('button', { name }).textContent;

    await place(/^الف\s*[۰-۹]/);
    await user.click(screen.getByText('پیچ'));
    const location = screen.getByRole('textbox', { name: 'محل پیچ' });
    await user.clear(location);
    await user.type(location, 'ب');

    // The row remains visible in «الف» until the editor is left, so its badge counts it too.
    expect(badge(/^الف\s*[۰-۹]/)).toContain('۱');
    await user.tab();
    expect(badge(/^الف\s*[۰-۹]/)).toContain('۰');
  });

  it('lists its unfinished row in every place and refuses a second one', async () => {
    const { user } = show([item({ location: 'الف' }), item({ productId: 'i2', name: 'مهره', location: 'ب' })]);
    await openItems(user);
    const place = (name: RegExp) => user.click(screen.getByRole('button', { name }));
    const add = () => screen.getByRole('button', { name: /^افزودن کالا —/ }) as HTMLButtonElement;
    const blanks = () => screen.queryAllByRole('textbox', { name: 'محل ردیف جدید' }) as HTMLInputElement[];
    await place(/^الف\s*[۰-۹]/);
    await user.click(add());

    // One unfinished row is enough, so a second blank row is refused while it blocks saving.
    expect(add().getAttribute('aria-disabled')).toBe('true');
    await user.click(add());
    expect(blanks()).toHaveLength(1);
    await place(/^ب\s*[۰-۹]/);
    expect(blanks()).toHaveLength(1);
    await place(/^همهٔ کالاهای انبار/);
    expect(blanks()).toHaveLength(1);

    // Removing it frees the command again.
    await place(/^ب\s*[۰-۹]/);
    await user.click(blanks()[0]!);
    await user.click(screen.getByRole('button', { name: 'حذف ردیف انتخاب‌شده' }));
    expect(blanks()).toHaveLength(0);
    expect(add().getAttribute('aria-disabled')).toBeNull();
  });

  it('keeps the selection on the unfinished row after its place changes', async () => {
    const { user } = show([item({ location: 'الف' })]);
    await openItems(user);
    const place = (name: RegExp) => user.click(screen.getByRole('button', { name }));
    const blanks = () => screen.queryAllByRole('textbox', { name: 'محل ردیف جدید' }) as HTMLInputElement[];
    await user.click(screen.getByRole('button', { name: 'افزودن محل' }));
    await user.type(screen.getByLabelText('نام محل'), 'ب{Enter}');
    await place(/^الف\s*[۰-۹]/);
    await user.click(screen.getByRole('button', { name: /^افزودن کالا —/ }));
    expect(blanks().map((input) => input.value)).toEqual(['الف']);

    await user.clear(blanks()[0]!);
    await user.type(blanks()[0]!, 'ج');
    await user.tab();

    // The row stays on screen because it blocks saving, so the selection stays on it and the command removes that row.
    expect(blanks().map((input) => input.value)).toEqual(['ج']);
    await user.click(screen.getByRole('button', { name: 'حذف ردیف انتخاب‌شده' }));
    expect(blanks()).toHaveLength(0);
    expect(screen.getByRole('checkbox', { name: 'پیچ' })).toBeTruthy();
  });

  it('never hides an unfinished row of another place, so the row that blocks saving can be found', async () => {
    const { api, user } = show([item({ location: 'الف' })]);
    // A change of its own, so removing the unfinished row leaves something to save.
    await user.type(await screen.findByLabelText(/^عنوان انبار/), ' دیگر');
    await openItems(user);
    const place = (name: RegExp) => user.click(screen.getByRole('button', { name }));
    const warnings = () => screen.queryAllByRole('img', { name: 'کالا الزامی است.' });
    const badge = (name: RegExp) => screen.getByRole('button', { name }).textContent;
    await place(/^الف\s*[۰-۹]/);
    await user.click(screen.getByRole('button', { name: /^افزودن کالا —/ }));

    // The new row belongs to «الف»; the badge counts what the place shows, and every view lists the row.
    expect(warnings()).toHaveLength(1);
    expect(badge(/^الف\s*[۰-۹]/)).toContain('۲');
    expect((screen.getByRole('textbox', { name: 'محل ردیف جدید' }) as HTMLInputElement).value).toBe('الف');

    // Saving names the row it refuses, and the row itself is on screen to be completed or removed.
    await user.click(save());
    expect((await screen.findByRole('alert')).textContent).toContain('ردیف ناقص');
    expect(sent(api, 'PUT')).toHaveLength(0);
    await place(/^همهٔ کالاهای انبار/);
    expect(warnings()).toHaveLength(1);
    await place(/^الف\s*[۰-۹]/);
    expect(warnings()).toHaveLength(1);
    await user.click(screen.getByRole('textbox', { name: 'محل ردیف جدید' }));
    await user.click(screen.getByRole('button', { name: 'حذف ردیف انتخاب‌شده' }));
    expect(warnings()).toHaveLength(0);

    // Removing it lets the same save through.
    await user.click(save());
    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(1));
  });

  it('selects and clears only the rows the search shows', async () => {
    const { user } = show([item(), item({ productId: 'i2', code: '1002', name: 'مهره' })]);
    await openItems(user);
    await user.click(screen.getByRole('checkbox', { name: 'مهره' }));
    await user.click(screen.getByRole('button', { name: /^جستجو در/ }));
    await user.type(screen.getByLabelText('عبارت جستجو'), 'پیچ');
    const all = screen.getByRole('checkbox', { name: 'انتخاب همهٔ کالاها' }) as HTMLInputElement;

    await user.click(all);
    expect(all.checked).toBe(true);
    await user.click(all);
    expect(all.checked).toBe(false);

    await user.clear(screen.getByLabelText('عبارت جستجو'));
    expect((screen.getByRole('checkbox', { name: 'مهره' }) as HTMLInputElement).checked).toBe(true);
  });

  it('never removes a selected row that the search hides', async () => {
    const { user } = show([item(), item({ productId: 'i2', code: '1002', name: 'مهره' })]);
    await openItems(user);
    await user.click(screen.getByRole('checkbox', { name: 'انتخاب همهٔ کالاها' }));
    await user.click(screen.getByRole('button', { name: /^جستجو در/ }));
    await user.type(screen.getByLabelText('عبارت جستجو'), 'پیچ');

    await user.click(screen.getByRole('button', { name: 'برداشتن' }));
    await user.clear(screen.getByLabelText('عبارت جستجو'));

    expect(screen.queryByRole('checkbox', { name: 'پیچ' })).toBeNull();
    expect(screen.getByRole('checkbox', { name: 'مهره' })).toBeTruthy();
  });

  it('locks an open place editor while the warehouse is being saved', async () => {
    const { user } = show([item()]);
    await openItems(user);
    await user.click(screen.getByRole('button', { name: 'افزودن محل' }));
    vi.stubGlobal('fetch', () => new Promise<Response>(() => undefined));
    await user.type(screen.getByLabelText('نام محل'), 'قفسه');
    await user.click(screen.getByRole('checkbox', { name: 'پیچ' }));
    await user.selectOptions(screen.getByRole('combobox', { name: 'انتقال به محل دیگر' }), 'none');

    await user.click(save());

    expect((screen.getByLabelText('نام محل') as HTMLInputElement).disabled).toBe(true);
    expect((screen.getByRole('button', { name: 'ثبت محل' }) as HTMLButtonElement).disabled).toBe(true);
  });

  it('says that a product is hidden and still sends the item back', async () => {
    const { api, user } = show([item({ code: '', name: '' })]);
    await openItems(user);
    expect(screen.getByText('کالا (بدون مجوز مشاهده)')).toBeTruthy();

    await user.click(screen.getByRole('checkbox', { name: 'کالا (بدون مجوز مشاهده)' }));
    await user.selectOptions(screen.getByRole('combobox', { name: 'انتقال به محل دیگر' }), 'none');
    await user.click(save());

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(1));
    expect(sent(api, 'PUT')[0].items).toEqual([{ productId: 'i1', location: '', minQuantity: null, maxQuantity: null }]);
  });
});

describe('WarehouseForm item rows', () => {
  const show = () => {
    const api = stubApi({
      ...formRoutes,
      [`POST ${base}/items-catalog`]: { status: 200, body: { items: [{ id: 'i9', code: '9001', name: 'واشر', group: '' }], total: 1 } },
      [`GET ${base}/w1`]: { status: 200, body: detail({ items: [] }) },
      [`PUT ${base}/w1`]: { status: 200, body: detail() },
    });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId="w1" {...rights} />);
    return { api, user };
  };

  it('adds an item inside the grid and sends it with the warehouse', async () => {
    const { api, user } = show();
    await openItems(user);
    await user.click(screen.getByRole('button', { name: /^افزودن کالا —/ }));
    expect(screen.getByRole('img', { name: 'کالا الزامی است.' })).toBeTruthy();
    await user.click(save());
    expect(await screen.findByText(/اطلاعات لیست کامل نمی\u200cباشند/)).toBeTruthy();
    expect(sent(api, 'PUT')).toHaveLength(0);

    await openItems(user);
    await user.click(screen.getByRole('combobox', { name: 'انتخاب کالا' }));
    await user.click(await screen.findByRole('option', { name: /واشر/ }));
    await user.click(save());

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(1));
    expect(sent(api, 'PUT')[0].items).toEqual([{ productId: 'i9', location: '', minQuantity: null, maxQuantity: null }]);
  });

  it('removes the selected row with the delete button', async () => {
    const { user } = show();
    await openItems(user);
    await user.click(screen.getByRole('button', { name: /^افزودن کالا —/ }));
    await user.click(screen.getByRole('button', { name: 'حذف ردیف انتخاب‌شده' }));
    expect(screen.queryByRole('img', { name: 'کالا الزامی است.' })).toBeNull();
  });
});

describe('WarehouseForm saving', () => {
  it('saves a stored warehouse that has no center', async () => {
    const api = stubApi({
      ...formRoutes,
      [`GET ${base}/w1`]: { status: 200, body: detail({ storageCenterId: null }) },
      [`PUT ${base}/w1`]: { status: 200, body: detail({ storageCenterId: null, name: 'تازه' }) },
    });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId="w1" {...rights} />);

    await user.type(await screen.findByLabelText(/^عنوان انبار/), ' دو');
    await user.click(save());

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(1));
  });

  it('takes the whole fresh record when files fail after the save', async () => {
    let reads = 0;
    const api = stubApi({
      ...formRoutes,
      [`GET ${base}/w1`]: () => ({ status: 200, body: detail((reads += 1) === 1 ? {} : { rowVersion: 'v9', name: 'تغییر دیگران' }) }),
      [`PUT ${base}/w1`]: { status: 200, body: detail({ rowVersion: 'v2' }) },
      [`POST ${base}/w1/attachments`]: { status: 429, body: {} },
    });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId="w1" {...rights} />);

    await attach(user);
    await user.click(save());
    expect(await screen.findByRole('heading', { name: 'تغییر دیگران' })).toBeTruthy();
    await user.click(save());

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(2));
    expect(sent(api, 'PUT')[1]).toMatchObject({ rowVersion: 'v9', name: 'تغییر دیگران' });
  });

  it('drops a half-typed note when «ذخیره و جدید» starts another warehouse', async () => {
    stubApi({ ...formRoutes, [`POST ${base}`]: { status: 200, body: detail({ code: '03' }) } });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId={null} {...rights} />);
    await user.type(await screen.findByLabelText(/^عنوان انبار/), 'انبار مواد');
    await user.selectOptions(screen.getByRole('combobox', { name: /مرکز نگهداری کالا/ }), 'c1');
    await user.click(screen.getByRole('tab', { name: /یادداشت‌ها/ }));
    await unlock();
    const chat = () => Array.from(document.querySelectorAll<HTMLInputElement>('[role="tabpanel"] fieldset input, [role="tabpanel"] fieldset textarea')).find((field) => !field.closest('[hidden]'))!;
    await user.type(chat(), 'یادداشت نیمه‌کاره');

    await user.click(screen.getByRole('button', { name: 'ذخیره و جدید' }));
    // Nothing is sent or dropped before the user decides.
    await user.click(await screen.findByRole('button', { name: 'دور ریختن و ادامه' }));
    expect(await screen.findByText('ذخیره شد.')).toBeTruthy();
    await user.click(screen.getByRole('tab', { name: /یادداشت‌ها/ }));
    await unlock();

    expect(chat().value).toBe('');
  });
});

describe('print requests', () => {
  it('are forgotten when the company or period changes, and kept otherwise', () => {
    scopePrintRequests('a:1');
    requestPrint({ kind: 'warehouses', ids: ['w1'], layoutId: null, recordId: null });
    scopePrintRequests('a:1');
    expect(printScope('warehouses').ids).toEqual(['w1']);

    scopePrintRequests('b:1');
    expect(printScope('warehouses').ids).toBeNull();
  });

  it('forgets the tax-ids request when the company or period changes, and keeps it otherwise', () => {
    scopePrintRequests('a:1');
    requestPrint({ kind: 'tax-ids', ids: ['t1'], layoutId: 'card', recordId: 't1' });
    scopePrintRequests('a:1');
    expect(printScope('tax-ids').ids).toEqual(['t1']);

    scopePrintRequests('b:1');
    expect(printScope('tax-ids').ids).toBeNull();
  });
});

describe('exporting a long filtered list', () => {
  it('names the few left out instead of exporting everything', async () => {
    const many = Array.from({ length: 103 }, (_, index) => row(`w${index}`, String(index), index < 2 ? `کنار ${index}` : `انبار ${index}`));
    stubApi({
      ...antiforgeryRoute,
      [`GET ${base}`]: { status: 200, body: { ...list, items: many } },
      [`GET ${base}/options`]: { status: 200, body: options },
    });
    const clicked = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      addresses.push(this.getAttribute('href') ?? '');
    });
    const addresses: string[] = [];
    const user = userEvent.setup();
    inRouter(<WarehousesPage companyId="c1" {...rights} />);
    await screen.findByRole('table');

    await user.type(screen.getByLabelText('جستجوی سریع'), 'انبار ');
    press('KeyX', { altKey: true });

    await waitFor(() => expect(addresses).toEqual([`${base}/export?except=w0&except=w1`]));
    clicked.mockRestore();
  });

  it('names the rows of a short list even when none is left out', async () => {
    stubApi({
      ...antiforgeryRoute,
      [`GET ${base}`]: { status: 200, body: list },
      [`GET ${base}/options`]: { status: 200, body: options },
    });
    const addresses: string[] = [];
    const clicked = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      addresses.push(this.getAttribute('href') ?? '');
    });
    inRouter(<WarehousesPage companyId="c1" {...rights} />);
    await screen.findByRole('table');

    press('KeyX', { altKey: true });

    await waitFor(() => expect(addresses).toEqual([`${base}/export?id=w1&id=w2`]));
    clicked.mockRestore();
  });
});

describe('ItemsTab on a read-only warehouse', () => {
  it('adds, removes and picks nothing', async () => {
    const change = vi.fn();
    const item = { key: 'w1', productId: 'p1', code: '001', name: 'کالای آزمایشی', group: '', location: '', minQuantity: '', maxQuantity: '', otherWarehouses: [] };
    render(<ItemsTab items={[item]} change={change} readOnly openBulk={() => undefined} print={() => undefined} notify={() => undefined} canChooseProducts />);

    expect(screen.getByRole('button', { name: /^افزودن کالا —/ })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('button', { name: 'حذف ردیف انتخاب‌شده' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('checkbox', { name: 'انتخاب همهٔ کالاها' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: /کالای آزمایشی/ })).toBeDisabled();
    expect(screen.queryByRole('combobox', { name: 'انتخاب کالا' })).toBeNull();
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: /^افزودن کالا —/ }));
    await user.click(screen.getByRole('button', { name: 'حذف ردیف انتخاب‌شده' }));
    expect(change).not.toHaveBeenCalled();
  });
});

describe('ItemsTab search and its columns', () => {
  it('returns the search to all columns when the searched column is hidden', async () => {
    const item = { key: 'w1', productId: 'p1', code: '001', name: 'کالای آزمایشی', group: '', location: 'الف', minQuantity: '', maxQuantity: '', otherWarehouses: [] };
    const user = userEvent.setup();
    render(<ItemsTab items={[item]} change={() => undefined} readOnly={false} openBulk={() => undefined} print={() => undefined} notify={() => undefined} canChooseProducts />);

    await user.click(screen.getByRole('button', { name: 'جستجو در کالاهای انبار' }));
    await user.type(screen.getByLabelText('عبارت جستجو'), 'الف');
    await user.selectOptions(screen.getByLabelText('ستون جستجو'), 'محل');
    expect(screen.getByRole('cell', { name: '001' })).toBeTruthy();

    // Hiding the column the search is on must not hide every completed row with it.
    await user.click(screen.getByRole('button', { name: 'ستون‌ها' }));
    await user.click(screen.getByRole('checkbox', { name: 'محل' }));

    expect(screen.getByRole('cell', { name: '001' })).toBeTruthy();
    expect(screen.queryByText('ردیفی با این جستجو پیدا نشد.')).toBeNull();
  });
});

describe('an unavailable toolbar command', () => {
  it('still takes the keyboard focus to show its name, and runs nothing', async () => {
    const run = vi.fn();
    render(<ExtraTool label="فرمان آزمایشی" disabled onClick={run} />);
    const user = userEvent.setup();

    await user.tab();
    const button = screen.getByRole('button', { name: 'فرمان آزمایشی' });
    expect(button).toHaveFocus();
    expect(button).toHaveAttribute('aria-disabled', 'true');
    await user.keyboard('{Enter}');
    await user.click(button);
    expect(run).not.toHaveBeenCalled();
  });
});

describe('grid buttons without captions', () => {
  it('give the reason of a refused command to screen readers', () => {
    render(<EditGrid label="جدول" noun="ردیف" rows={[]} columns={[]} empty="" addRefusal="برای افزودن مجوز لازم است." onAdd={() => undefined} onRemove={() => undefined} />);

    expect(screen.getByRole('button', { name: /^افزودن ردیف/ })).toHaveAccessibleDescription('برای افزودن مجوز لازم است.');
    expect(screen.getByRole('button', { name: /^افزودن ردیف/ })).toHaveAttribute('aria-disabled', 'true');
  });

  it('run nothing after a long press, so the name can be read, and close on Escape', () => {
    const add = vi.fn();
    render(<EditGrid label="جدول" noun="ردیف" rows={[]} columns={[]} empty="" onAdd={add} onRemove={() => undefined} />);
    const button = screen.getByRole('button', { name: /^افزودن ردیف/ });
    const at = (type: string, time: number) => {
      const event = new MouseEvent(type, { bubbles: true, cancelable: true, detail: 1 });
      Object.defineProperties(event, { pointerType: { value: 'touch' }, timeStamp: { value: time } });
      fireEvent(button, event);
    };

    at('pointerdown', 0);
    at('click', 800);
    expect(add).not.toHaveBeenCalled();
    at('pointerdown', 1000);
    at('click', 1100);
    expect(add).toHaveBeenCalledTimes(1);

    // A keyboard activation after an abandoned touch is not mistaken for a long press.
    at('pointerdown', 2000);
    fireEvent.click(button, { detail: 0 });
    expect(add).toHaveBeenCalledTimes(2);

    button.focus();
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(button).toHaveAttribute('data-tip-off');
  });
});

describe('a suggested code taken by someone else', () => {
  it('leaves the code to the server and says which one was stored', async () => {
    const api = stubApi({ ...formRoutes, [`POST ${base}`]: { status: 200, body: detail({ code: '04' }) } });
    const user = userEvent.setup();
    inRouter(<WarehouseForm warehouseId={null} {...rights} />);
    await user.type(await screen.findByLabelText(/^عنوان انبار/), 'انبار مواد');
    await user.selectOptions(screen.getByRole('combobox', { name: /مرکز نگهداری کالا/ }), 'c1');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect(await screen.findByText(/کد ۰۳ را هم‌زمان کاربر دیگری گرفته بود؛ کد ۰۴ ثبت شد/)).toBeTruthy();
    expect(sent(api, 'POST')[0]).toMatchObject({ code: '' });
  });
});
