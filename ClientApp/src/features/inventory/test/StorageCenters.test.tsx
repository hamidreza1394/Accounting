import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import type { Region } from '../storage/api';
import { storageChanged } from '../storage/changes';
import { regionTree } from '../storage/regionTree';
import { RegionsPage } from '../storage/RegionsPage';
import { StorageCenterForm } from '../storage/StorageCenterForm';
import { StorageCentersPage } from '../storage/StorageCentersPage';
import { AppRouteDataContext, type AppRouteData } from '@/components/AppRoutes';
import { PrintDesigner } from '../../print/PrintDesigner';
import { code128, qrCode } from '../storage/codes';
import { contextChangedMessage } from '../storage/api';
import { copiedName } from '../storage/formModel';
import { centersPrint } from '../storage/centersPrint';
import { emptyRequest, printLines, requestPrint } from '../../print/printModel';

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
    { id: 'c1', code: '01', name: 'مرکز تهران', status: 'active', regionId: 'r2', keeperName: 'علي کریمی', phone: '', warehouseCount: 2, updatedAtUtc: '2026-12-01T08:00:00Z', statusReason: '', defaultDock: 'درب اصلی', rowVersion: 'v1', address: 'خیابان آزمون' },
    { id: 'c2', code: '02', name: 'مرکز شیراز', status: 'inactive', regionId: null, keeperName: '', phone: '', warehouseCount: 0, updatedAtUtc: '2026-12-01T08:00:00Z', statusReason: 'تعطیلی مرکز', defaultDock: '', rowVersion: 'v7', address: '' },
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

/** Lists inside a record are read only until «ویرایش» opens the section on screen. */
async function unlock() {
  const button = screen.queryByRole('button', { name: 'ویرایش این بخش', pressed: false });
  if (button) await userEvent.click(button);
}

describe('regionTree', () => {
  it('orders children under their parent and names the full path', () => {
    expect(regionTree([...regions].reverse()).map((node) => [node.path, node.depth])).toEqual([
      ['مرکزی', 0],
      ['مرکزی / تهران', 1],
    ]);
  });
});

describe('codes', () => {
  // Scannability of both symbologies was checked with an external decoder; these pin the shapes.
  it('draws a QR of the smallest fitting version and a Code 128 with its checksum', () => {
    expect(qrCode('01')?.length).toBe(21);
    expect(qrCode('x'.repeat(200))).toBeNull();
    expect(code128('01')?.length).toBe(6 + 2 * 6 + 6 + 7);
    expect(code128('متن')).toBeNull();
  });
});

describe('printLines from a grouped list', () => {
  it('keeps the order of the list, heads each group with its count and honours the status filter', () => {
    const cell = (id: string, statusId: 'active' | 'inactive') => ({ id, statusId, code: id, name: id, status: statusId });
    const doc = { ...centersPrint.standardStore().layouts[0]!.doc, statuses: { active: true, suspended: true, inactive: false } };
    const { lines } = printLines([cell('a', 'active'), cell('b', 'active'), cell('c', 'inactive'), cell('d', 'active')], doc, {
      ids: ['d', 'c', 'a', 'b'],
      groups: { d: 'الف', c: 'الف', a: 'ب', b: 'ب' },
    });
    expect(lines.map((line) => ('group' in line ? line.group : line.id))).toEqual(['الف  (۱ مورد)', 'd', 'ب  (۲ مورد)', 'a', 'b']);
  });
});

describe('copiedName', () => {
  it('keeps «کپی» inside the server limit and never splits a surrogate pair', () => {
    const long = 'م'.repeat(200);
    expect(copiedName(long, 200)).toHaveLength(200);
    expect(copiedName(long, 200).endsWith(' (کپی)')).toBe(true);

    const emoji = `${'م'.repeat(195)}😀`;
    // The half cut by the limit is dropped, so the stored title stays a valid string.
    expect(copiedName(emoji, 200).endsWith(' (کپی)')).toBe(true);
    expect(copiedName(emoji, 200)).not.toContain('\uD83D (کپی)');
  });
});

describe('StorageCentersPage', () => {
  const page = async (props: Partial<Parameters<typeof StorageCentersPage>[0]> = {}) => {
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      'POST /api/v1/inventory/storage-centers/c1/status': { status: 200, body: {} },
      'POST /api/v1/inventory/storage-centers/c2/delete': { status: 409, body: { detail: 'storage_center_in_use' } },
    });
    inRouter(<StorageCentersPage companyId="c1" canCreate canDeactivate canDelete onUnauthenticated={() => true} {...props} />);
    await screen.findByRole('table');
    return api;
  };
  const rowNames = () => screen.queryAllByRole('button', { name: /^مرکز (تهران|شیراز)$/ }).map((b) => b.textContent);
  afterEach(() => window.localStorage.clear());

  it('shows the status in words with its reason and filters by segment, search and column', async () => {
    await page();
    expect(rowNames()).toEqual(['مرکز شیراز', 'مرکز تهران']);
    expect(screen.getByText('تعطیلی مرکز')).toBeTruthy();
    await userEvent.click(screen.getByRole('button', { name: 'آمار وضعیت' }));
    const segments = () => within(screen.getByRole('group', { name: 'وضعیت' }));
    await userEvent.click(segments().getByRole('button', { name: /^غیرفعال/ }));
    expect(rowNames()).toEqual(['مرکز شیراز']);
    await userEvent.click(segments().getByRole('button', { name: /^همه/ }));
    await userEvent.type(screen.getByLabelText('جستجوی سریع'), 'تهران');
    expect(rowNames()).toEqual(['مرکز تهران']);
    await userEvent.clear(screen.getByLabelText('جستجوی سریع'));
    await userEvent.type(screen.getByLabelText('فیلتر عنوان'), 'شيراز');
    expect(rowNames()).toEqual(['مرکز شیراز']);
  });

  it('prints what the list showed when the dialog opened, though the list reloads under it', async () => {
    // The dialog reads its records once, at opening; its scopes are the snapshot of that moment, so a
    // reload that lands while it is open never puts ids in the scope that its records do not have.
    let reads = 0;
    const grown = { ...list, items: [...list.items, { id: 'c3', code: '03', name: 'مرکز اصفهان', status: 'active', regionId: 'r2', keeperName: '', phone: '', warehouseCount: 0, updatedAtUtc: '2026-12-02T08:00:00Z', statusReason: '', defaultDock: '', rowVersion: 'v9', address: '' }] };
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': () => ({ status: 200, body: (reads += 1) === 1 ? list : grown }),
      'GET /api/v1/inventory/storage-centers/print-templates': { status: 200, body: { companyId: 'c1', content: null, rowVersion: null } },
      'POST /api/v1/inventory/storage-centers/c1/status': { status: 200, body: {} },
    });
    inRouter(<StorageCentersPage companyId="c1" canCreate canDeactivate canDelete onUnauthenticated={() => true} />);
    await screen.findByRole('table');
    await userEvent.click(screen.getByRole('button', { name: 'چاپ' }));
    const dialog = await screen.findByRole('dialog', { name: 'چاپ' });
    // While the dialog is open another tab's import lands: the list reloads and grows by one row.
    act(() => storageChanged());
    await waitFor(() => expect(api.mock.calls.filter(([url]) => String(url) === '/api/v1/inventory/storage-centers').length).toBeGreaterThanOrEqual(3));
    // The scope stays the snapshot of the opening moment, so the new row is not printed (the standard
    // layout also hides the inactive one, hence the count).
    await waitFor(() => expect(dialog.querySelector('.paper-total')?.textContent).toBe('تعداد کل: ۱'));
    expect(within(dialog).getByText('مرکز تهران')).toBeTruthy();
    expect(within(dialog).queryByText('مرکز اصفهان')).toBeNull();
  });

  it('remembers the chosen columns in this browser', async () => {
    await page({ storageKey: 'test:list' });
    await userEvent.click(screen.getByRole('button', { name: 'ستون‌ها' }));
    await userEvent.click(screen.getByLabelText('تلفن', { selector: 'input[type="checkbox"]' }));
    await userEvent.click(screen.getByLabelText('جایگاه پیش‌فرض', { selector: 'input[type="checkbox"]' }));
    expect(JSON.parse(window.localStorage.getItem('test:list') ?? '{}').hidden).toEqual(['phone']);
    expect(screen.getByText('درب اصلی')).toBeTruthy();
  });

  const layoutRoute = '/api/v1/inventory/storage-centers/list-layout';
  const headers = () => screen.getAllByRole('columnheader').map((header) => header.textContent ?? '');

  it('applies the column layout the server kept for this user and sends a later change back', async () => {
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      [`GET ${layoutRoute}`]: { status: 200, body: { companyId: 'c1', layout: { order: ['code', 'name', 'gone'], hidden: ['phone'] } } },
      [`PUT ${layoutRoute}`]: { status: 200, body: {} },
    });
    inRouter(<StorageCentersPage companyId="c1" storageKey="test:list" canCreate onUnauthenticated={() => true} />);
    await screen.findByRole('table');
    await waitFor(() => expect(headers()[1]).toContain('شماره'));
    expect(headers().some((text) => text.includes('تلفن'))).toBe(false);
    expect(sent(api, 'PUT')).toEqual([]);

    await userEvent.click(screen.getByRole('button', { name: 'ستون‌ها' }));
    await userEvent.click(screen.getByLabelText('تلفن', { selector: 'input[type="checkbox"]' }));
    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(1), { timeout: 3000 });
    const [body] = sent(api, 'PUT');
    expect(body.companyId).toBe('c1');
    expect(body.order.slice(0, 2)).toEqual(['code', 'name']);
    expect(body.order).not.toContain('gone');
    expect(body.hidden).toEqual([]);
  });

  it('sends a change still waiting when the list closes and says when the server did not keep it', async () => {
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      [`GET ${layoutRoute}`]: { status: 200, body: { companyId: 'c1', layout: null } },
      [`PUT ${layoutRoute}`]: { status: 500, body: {} },
    });
    inRouter(<StorageCentersPage companyId="c1" storageKey="test:list" canCreate onUnauthenticated={() => true} />);
    await screen.findByRole('table');
    await userEvent.click(screen.getByRole('button', { name: 'ستون‌ها' }));
    await userEvent.click(screen.getByLabelText('تلفن', { selector: 'input[type="checkbox"]' }));
    await screen.findByText(/در سرور ذخیره نشد/, undefined, { timeout: 3000 });

    await userEvent.click(screen.getByLabelText('تلفن', { selector: 'input[type="checkbox"]' }));
    cleanup();
    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(2));
  });

  it('exports and prints a grouped list under its headings', async () => {
    await page();
    let saved: Blob | undefined;
    vi.spyOn(URL, 'createObjectURL').mockImplementation((blob) => {
      saved = blob as Blob;
      return 'blob:test';
    });
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
    const header = screen.getAllByRole('columnheader').find((node) => node.textContent?.includes('وضعیت'))!;
    fireEvent.dragStart(header);
    fireEvent.drop(screen.getByText('برای گروه‌بندی، سرستون را به اینجا بکشید').parentElement!);
    await userEvent.click(screen.getByRole('button', { name: 'خروجی Excel' }));
    await screen.findByText(/با گروه‌بندی/);
    const text = await new Promise<string>((done) => {
      const reader = new FileReader();
      reader.onload = () => done(String(reader.result));
      reader.readAsText(saved!);
    });
    expect(text).toContain('وضعیت: غیرفعال (۱ مورد)');
    expect(text).toContain('وضعیت: فعال (۱ مورد)');
    vi.restoreAllMocks();
  });

  it('keeps a change the server refused and sends it again instead of taking the older stored one', async () => {
    window.localStorage.setItem('test:list.unsent:', JSON.stringify({ order: ['code', 'name'], hidden: ['phone'] }));
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      [`GET ${layoutRoute}`]: { status: 200, body: { companyId: 'c1', layout: { order: ['name', 'code'], hidden: [] } } },
      [`PUT ${layoutRoute}`]: { status: 200, body: {} },
    });
    inRouter(<StorageCentersPage companyId="c1" storageKey="test:list" canCreate onUnauthenticated={() => true} />);
    await screen.findByRole('table');
    await waitFor(() => expect(sent(api, 'PUT')).toEqual([{ order: ['code', 'name'], hidden: ['phone'], companyId: 'c1' }]));
    await waitFor(() => expect(window.localStorage.getItem('test:list.unsent:')).toBeNull());
  });

  it('asks a reason before suspending from the list and sends it with the row version', async () => {
    const api = await page();
    await userEvent.click(screen.getByRole('button', { name: 'عملیات مرکز تهران' }));
    await userEvent.click(screen.getByRole('menuitem', { name: 'معلق کردن' }));
    const dialog = screen.getByRole('dialog', { name: 'معلق کردن' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'ثبت' }));
    expect(within(dialog).getByText(/دلیل را بنویسید/)).toBeTruthy();
    await userEvent.click(within(dialog).getByRole('button', { name: 'انبارگردانی' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'ثبت' }));
    await waitFor(() => expect(sent(api, 'POST')).toEqual([{ periodId: 'p1', rowVersion: 'v1', status: 'suspended', reason: 'انبارگردانی' }]));
  });

  it('confirms a deletion and reports the refusal of the server instead of removing the row', async () => {
    await page();
    await userEvent.click(screen.getByLabelText('انتخاب مرکز شیراز'));
    await userEvent.click(screen.getByLabelText('انتخاب مرکز تهران'));
    await userEvent.click(within(screen.getByRole('toolbar', { name: 'ابزار فهرست' })).getByRole('button', { name: 'حذف' }));
    await userEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'حذف' }));
    expect(await screen.findByText(/مرکز شیراز: مرکز دارای انبار/)).toBeTruthy();
    expect(rowNames()).toContain('مرکز شیراز');
  });

  it('keeps every command in its place and sends a single delete to the record tab', async () => {
    await page({ canEdit: true });
    const toolbar = screen.getByRole('toolbar', { name: 'ابزار فهرست' });
    const names = () => within(toolbar).getAllByRole('button').map((button) => button.getAttribute('aria-label'));
    const before = names();
    // The groups of the approved design: record commands, then selection, then the state menu.
    expect(before.slice(0, 5)).toEqual(['جدید', 'ویرایش', 'حذف', 'کپی', 'انتخاب همه']);
    expect(within(toolbar).getByRole('button', { name: 'ویرایش' })).toHaveAttribute('aria-disabled', 'true');

    await userEvent.click(screen.getByLabelText('انتخاب مرکز شیراز'));
    expect(names()).toEqual(before);
    await userEvent.click(within(toolbar).getByRole('button', { name: 'حذف' }));
    expect(window.location.href).toMatch(/storage-centers\/c2\?delete$/);
  });

  it('acts only on the checked rows that a filter leaves visible', async () => {
    await page();
    await userEvent.click(screen.getByLabelText('انتخاب مرکز شیراز'));
    await userEvent.click(screen.getByLabelText('انتخاب مرکز تهران'));
    await userEvent.type(screen.getByLabelText('جستجوی سریع'), 'تهران');
    expect(screen.getByText('۱ انتخاب‌شده')).toBeTruthy();
  });

  it('offers no write in a closed period and hides status and delete without permission', async () => {
    stubApi({ ...routes, 'GET /api/v1/inventory/storage-centers': { status: 200, body: { ...list, allowsWrites: false } } });
    inRouter(<StorageCentersPage companyId="c1" canCreate canDeactivate canDelete onUnauthenticated={() => true} />);
    await screen.findByRole('table');
    expect(screen.getByRole('button', { name: 'جدید' })).toHaveAttribute('aria-disabled', 'true');
    await userEvent.click(screen.getByRole('button', { name: 'عملیات مرکز تهران' }));
    expect(screen.queryByRole('menuitem', { name: 'حذف' })).toBeNull();
    expect(screen.queryByRole('menuitem', { name: 'معلق کردن' })).toBeNull();
    expect(screen.queryByRole('menuitem', { name: 'کپی' })).toBeNull();
  });

  it('offers viewing instead of editing without the edit permission', async () => {
    await page({ canDelete: false });
    await userEvent.click(screen.getByRole('button', { name: 'عملیات مرکز تهران' }));
    expect(screen.getByRole('menuitem', { name: 'مشاهده' })).toBeTruthy();
    expect(screen.queryByRole('menuitem', { name: 'ویرایش' })).toBeNull();
  });
});

describe('PrintDesigner', () => {
  let api: ReturnType<typeof stubApi>;
  const designer = async () => {
    api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      'GET /api/v1/inventory/storage-centers/print-templates': { status: 200, body: { companyId: 'c1', content: null, rowVersion: null } },
      'PUT /api/v1/inventory/storage-centers/print-templates': { status: 200, body: { companyId: 'c1', content: null, rowVersion: 'AAAAAAAAB9E=' } },
    });
    inRouter(
      <PrintDesigner
        companyId="c1"
        canEdit
        companyName="شرکت آزمون"
        periodTitle="۱۴۰۵"
        userName="کاربر آزمون"
        storageKey="test:list"
        onUnauthenticated={() => true}
      />,
    );
    await screen.findByRole('heading', { name: 'طراحی چاپ' });
  };
  /** The designer over a template store that the test can change between the reads. */
  const refreshableDesigner = async () => {
    let content: unknown = null;
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      'GET /api/v1/inventory/storage-centers/print-templates': () => ({ status: 200, body: { companyId: 'c1', content, rowVersion: 'AAAAAAAAB1E=' } }),
      'PUT /api/v1/inventory/storage-centers/print-templates': { status: 200, body: { companyId: 'c1', content: null, rowVersion: 'AAAAAAAAB9E=' } },
    });
    inRouter(
      <PrintDesigner
        companyId="c1"
        canEdit
        companyName="شرکت آزمون"
        periodTitle="۱۴۰۵"
        userName="کاربر آزمون"
        storageKey="test:copy"
        onUnauthenticated={() => true}
      />,
    );
    await screen.findByRole('heading', { name: 'طراحی چاپ' });
    return { api, setContent: (next: unknown) => (content = next) };
  };
  afterEach(() => window.localStorage.clear());

  it('copies the layout the dialog asked for once it has reached this tab, within the name limit', async () => {
    const { setContent } = await refreshableDesigner();
    // Another browser saved the layout while this tab was open; the dialog asks for a copy of exactly it.
    const long = 'ط'.repeat(95);
    setContent({ layouts: [{ id: 'new-one', name: long, doc: { title: 'قالب تازه' } }], defaultId: 'new-one', logo: '' });
    act(() => requestPrint({ kind: 'centers', ids: null, layoutId: 'new-one', recordId: null, action: 'copy' }));
    // The copy is made of the requested layout — never of the one that happened to be open here —
    // and its name stays inside the 100 characters the server accepts.
    const copy = await screen.findByRole('option', { name: copiedName(long, 100) });
    expect((copy.textContent ?? '').length).toBe(100);
    expect(screen.queryByRole('option', { name: 'فهرست کامل (رسمی) (کپی)' })).toBeNull();
  });

  it('keeps the rows of another period out of the designer, even across a retry', async () => {
    const session = { username: 'h', fullName: 'h', accountKind: 'User', isAdministrator: false };
    const context = { company: { id: 'c1', name: 'شرکت آزمون', nationalId: null, roleName: 'م' }, fiscalPeriod: { id: 'p1', title: '۱۴۰۵', startDate: '', endDate: '', status: 'Open', isSelectable: true, accessMode: 'readWrite' } };
    const routeData = { session, context, access: {}, refreshAccess: () => undefined, refreshContext: async () => true, onUnauthenticated: (): boolean => false } as unknown as AppRouteData;
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: { ...list, periodId: 'p2' } },
      'GET /api/v1/inventory/storage-centers/print-templates': { status: 200, body: { companyId: 'c1', content: null, rowVersion: null } },
    });
    inRouter(
      <AppRouteDataContext.Provider value={routeData}>
        <PrintDesigner companyId="c1" canEdit companyName="شرکت آزمون" periodTitle="۱۴۰۵" userName="کاربر آزمون" storageKey="test:period" onUnauthenticated={() => true} />
      </AppRouteDataContext.Provider>,
    );
    // The templates pass their company check, but the records name another period: the editor is
    // replaced whole and no row of the other company reaches the screen.
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toContain('شرکت فعال تغییر کرده است');
    expect(screen.queryByText('مرکز تهران')).toBeNull();
    // A retry answers with the same foreign period: it stays blocked, with no row shown between reads.
    await userEvent.click(within(alert).getByRole('button', { name: 'تلاش دوباره' }));
    expect(await screen.findByRole('alert')).toBeTruthy();
    expect(screen.queryByText('مرکز تهران')).toBeNull();
  });

  it('says so when unsaved work keeps the requested copy from reaching this tab', async () => {
    const { setContent } = await refreshableDesigner();
    await userEvent.click(screen.getByRole('tab', { name: 'صفحه' }));
    await userEvent.type(screen.getByLabelText('عنوان چاپ'), 'تازه');
    setContent({ layouts: [{ id: 'absent', name: 'چاپ دیگر', doc: { title: 'چاپ دیگر' } }], defaultId: 'absent', logo: '' });
    act(() => requestPrint({ kind: 'centers', ids: null, layoutId: 'absent', recordId: null, action: 'copy' }));
    expect(await screen.findByText(/برای کپی قالب درخواستی/)).toBeTruthy();
    expect(screen.queryByRole('option', { name: /کپی/ })).toBeNull();
  });

  it('prints real centers, adds a movable text and keeps the layout when saved', async () => {
    await designer();
    expect(screen.getByText('مرکز تهران')).toBeTruthy();
    expect(screen.queryByText('مرکز شیراز')).toBeNull();
    await userEvent.click(screen.getByRole('tab', { name: 'افزودن' }));
    await userEvent.click(screen.getByRole('button', { name: /متن$/ }));
    const item = screen.getByRole('button', { name: /متن دلخواه؛/ });
    const left = item.style.left;
    item.focus();
    await userEvent.keyboard('{ArrowLeft}');
    expect(screen.getByRole('button', { name: /متن دلخواه؛/ }).style.left).not.toBe(left);
    await userEvent.click(screen.getByRole('button', { name: 'ذخیرهٔ قالب' }));
    await screen.findByText('قالب‌ها برای همهٔ کاربران شرکت ذخیره شد.');
    const put = api.mock.calls.find(([, init]) => init?.method === 'PUT')!;
    expect(String(put[1]!.body)).toContain('متن دلخواه');
  });

  it('offers no shared save to a reader, while previewing and printing stay open', async () => {
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      'GET /api/v1/inventory/storage-centers/print-templates': { status: 200, body: { companyId: 'c1', content: null, rowVersion: null } },
    });
    inRouter(
      <PrintDesigner
        companyId="c1"
        canEdit={false}
        companyName="شرکت آزمون"
        periodTitle="۱۴۰۵"
        userName="کاربر آزمون"
        storageKey="test:list"
        onUnauthenticated={() => true}
      />,
    );
    await screen.findByRole('heading', { name: 'طراحی چاپ' });
    expect(screen.queryByRole('button', { name: 'ذخیرهٔ قالب' })).toBeNull();
    expect(screen.getByText('ذخیرهٔ قالب مجوز ویرایش می‌خواهد.')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'چاپ' })).toBeTruthy();
  });

  it('prints the headings of a grouped list on the paper, not only in the preview', async () => {
    requestPrint({ kind: 'centers', ids: ['c1'], layoutId: null, recordId: null, groups: { c1: 'بخش: تهران' } });
    await designer();
    await userEvent.click(screen.getByRole('button', { name: 'خروجی PDF' }));
    await waitFor(() => expect(document.querySelector('.print-root')?.textContent).toContain('بخش: تهران  (۱ مورد)'));
    requestPrint(emptyRequest('centers'));
  });

  it('refuses layouts that answer for another company instead of drawing them', async () => {
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      'GET /api/v1/inventory/storage-centers/print-templates': { status: 200, body: { companyId: 'other', content: null, rowVersion: null } },
    });
    inRouter(
      <PrintDesigner
        companyId="c1"
        canEdit
        companyName="شرکت آزمون"
        periodTitle="۱۴۰۵"
        userName="کاربر آزمون"
        storageKey="test:list"
        onUnauthenticated={() => true}
      />,
    );
    expect(await screen.findByText(/شرکت فعال تغییر کرده است/)).toBeTruthy();
    expect(screen.queryByRole('heading', { name: 'طراحی چاپ' })).toBeNull();
  });

  it('reads a broken browser template without breaking, and saves only what the server keeps', async () => {
    window.localStorage.setItem(
      'test:list:print',
      JSON.stringify({
        defaultId: 'a',
        logo: 'data:image/svg+xml;base64,AAAA',
        layouts: [
          {
            id: 'a',
            name: 'چاپ قدیمی',
            doc: {
              title: 'چاپ قدیمی',
              // Values an older store may hold: a key of the prototype chain, and a row of no height that divides by zero.
              sortBy: '__proto__',
              groupBy: 'constructor',
              margin: 122.3,
              rowH: 0,
              extras: [
                { id: 1, type: { toString: null }, x: 10, y: 10, w: 100 },
                { id: 2, type: 'text', text: 'متن سالم', x: 20, y: 20, w: 120 },
                { id: 3, type: 'image', src: 'data:image/bmp;base64,AAAA', x: 30, y: 30, w: 60 },
              ],
            },
          },
        ],
      }),
    );
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      'GET /api/v1/inventory/storage-centers/print-templates': { status: 200, body: { companyId: 'c1', content: null, rowVersion: null } },
      'PUT /api/v1/inventory/storage-centers/print-templates': { status: 200, body: { companyId: 'c1', content: null, rowVersion: 'AAAAAAAAB9E=' } },
    });
    inRouter(
      <PrintDesigner
        companyId="c1"
        canEdit
        companyName="شرکت آزمون"
        periodTitle="۱۴۰۵"
        userName="کاربر آزمون"
        storageKey="test:list"
        onUnauthenticated={() => true}
      />,
    );

    // The stored element of an unknown type and the two pictures of an unsupported format are left out, not thrown on.
    await screen.findByRole('heading', { name: 'طراحی چاپ' });
    expect(screen.getByText(/کنار گذاشته شد/)).toBeTruthy();

    await userEvent.click(screen.getByRole('button', { name: 'ذخیرهٔ قالب' }));
    await waitFor(() => expect(api.mock.calls.some(([, init]) => init?.method === 'PUT')).toBe(true));
    const put = sent(api, 'PUT')[0] as {
      companyId: string;
      content: { logo: string; layouts: { doc: { sortBy: string; groupBy: string; rowH: number; margin: number; extras: { type: string; src?: string }[] } }[] };
    };
    expect(put.companyId).toBe('c1');
    expect(put.content.logo).toBe('');
    const extras = put.content.layouts[0]!.doc.extras;
    expect(extras.map((element) => element.type)).toEqual(['text', 'image']);
    expect(extras.every((element) => element.src === undefined)).toBe(true);
    // The sort and the group name one of this print's own columns again, and the geometry can be paginated.
    const doc = put.content.layouts[0]!.doc;
    expect(doc.sortBy).toBe('code');
    expect(doc.groupBy).toBe('');
    expect(doc.rowH).toBeGreaterThanOrEqual(1);
  });

  it('manages several layouts and prints the chosen ones', async () => {
    const print = vi.fn();
    vi.stubGlobal('print', print);
    await designer();
    await userEvent.click(screen.getByRole('button', { name: '＋ چاپ جدید' }));
    expect(screen.getAllByRole('option', { name: /چاپ جدید/ }).length).toBe(1);
    await userEvent.click(screen.getByRole('button', { name: 'چاپ' }));
    const dialog = screen.getByRole('dialog', { name: 'تنظیمات چاپ' });
    await userEvent.click(within(dialog).getByLabelText('فهرست مختصر'));
    await userEvent.click(within(dialog).getByRole('button', { name: 'چاپ' }));
    await waitFor(() => expect(print).toHaveBeenCalled());
    expect(document.querySelectorAll('body > .print-root .paper').length).toBe(2);
  });

  it('reads the company layouts again when a print asks for a layout this tab has not read', async () => {
    const layout = (id: string, name: string) => ({ id, name, doc: { title: name, extras: [] } });
    let reads = 0;
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      'GET /api/v1/inventory/storage-centers/print-templates': () => {
        reads += 1;
        // The second read carries a layout that another user saved after this tab opened; the first one stays.
        const layouts = reads === 1 ? [layout('a', 'چاپ اول')] : [layout('a', 'چاپ اول'), layout('b', 'چاپ تازه')];
        return { status: 200, body: { companyId: 'c1', content: { defaultId: 'a', logo: '', layouts }, rowVersion: 'v1' } };
      },
    });
    inRouter(
      <PrintDesigner companyId="c1" canEdit companyName="شرکت آزمون" periodTitle="۱۴۰۵" userName="کاربر آزمون" storageKey="test:list" onUnauthenticated={() => true} />,
    );
    const first = await screen.findByRole('button', { name: 'چاپ اول' });
    expect(first).toHaveAttribute('aria-pressed', 'true');

    try {
      act(() => requestPrint({ kind: 'centers', ids: null, layoutId: 'b', recordId: null }));

      // The layouts are read again, and the one the print asked for is the one on screen.
      expect(await screen.findByRole('button', { name: 'چاپ تازه' })).toHaveAttribute('aria-pressed', 'true');
      expect(reads).toBe(2);
    } finally {
      // A request is remembered for the whole page, so the designer does not carry it into another test.
      requestPrint(emptyRequest('centers'));
    }
  });

  it('keeps the editor and its unsaved layouts when a background refresh fails', async () => {
    let reads = 0;
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      'GET /api/v1/inventory/storage-centers/print-templates': () => {
        reads += 1;
        return reads === 1
          ? { status: 200, body: { companyId: 'c1', content: { defaultId: 'a', logo: '', layouts: [{ id: 'a', name: 'چاپ اول', doc: { extras: [] } }] }, rowVersion: 'v1' } }
          : { status: 500, body: { status: 500, detail: 'server_error' } };
      },
    });
    inRouter(
      <PrintDesigner companyId="c1" canEdit companyName="شرکت آزمون" periodTitle="۱۴۰۵" userName="کاربر آزمون" storageKey="test:list" onUnauthenticated={() => true} />,
    );
    await screen.findByRole('button', { name: 'چاپ اول' });

    try {
      act(() => requestPrint({ kind: 'centers', ids: null, layoutId: 'b', recordId: null }));

      // The failure is said, but the page that holds the unsaved layouts stays where it is.
      expect((await screen.findByRole('alert')).textContent).toContain('خطای غیرمنتظره');
      expect(screen.getByRole('heading', { name: 'طراحی چاپ' })).toBeTruthy();
      expect(screen.getByRole('button', { name: 'ذخیرهٔ قالب' })).toBeTruthy();
    } finally {
      requestPrint(emptyRequest('centers'));
    }
  });

  it('leaves no page of the old company on screen when the work context moved', async () => {
    let reads = 0;
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers': { status: 200, body: list },
      'GET /api/v1/inventory/storage-centers/print-templates': () => {
        reads += 1;
        // The same tab now answers for another company; nothing of the first one may be printed from here.
        return {
          status: 200,
          body: { companyId: reads === 1 ? 'c1' : 'c2', content: { defaultId: 'a', logo: '', layouts: [{ id: 'a', name: 'چاپ اول', doc: { extras: [] } }] }, rowVersion: 'v1' },
        };
      },
    });
    inRouter(
      <PrintDesigner companyId="c1" canEdit companyName="شرکت آزمون" periodTitle="۱۴۰۵" userName="کاربر آزمون" storageKey="test:list" onUnauthenticated={() => true} />,
    );
    await screen.findByRole('button', { name: 'چاپ اول' });

    try {
      act(() => requestPrint({ kind: 'centers', ids: null, layoutId: 'b', recordId: null }));

      // The editor is replaced: the readings on screen belong to another company.
      expect((await screen.findByRole('alert')).textContent).toMatch(/شرکت فعال تغییر کرده است/);
      expect(screen.queryByRole('heading', { name: 'طراحی چاپ' })).toBeNull();
    } finally {
      requestPrint(emptyRequest('centers'));
    }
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

    const code = (await screen.findByRole('textbox', { name: 'کد' })) as HTMLInputElement;
    expect(code.value).toBe('01');
    await user.type(screen.getByRole('textbox', { name: 'نام' }), 'مرکز تهران');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(await screen.findByText(/برای ذخیره این موارد را پر کنید/)).toBeTruthy();
    expect(sent(api, 'POST')).toHaveLength(0);

    await user.click(screen.getByRole('combobox', { name: 'بخش' }));
  await user.click(screen.getByRole('option', { name: 'تهران' }));
    await user.type(screen.getByRole('textbox', { name: 'تلفن' }), '021-88123456');
    await user.type(screen.getByRole('textbox', { name: 'آدرس' }), 'خیابان آزمون');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'POST')).toHaveLength(1));
    // The suggestion was not touched, so the server picks the code; the answer of this mock is '01', as suggested.
    expect(sent(api, 'POST')[0]).toMatchObject({ periodId: 'p1', rowVersion: null, code: '', name: 'مرکز تهران', regionId: 'r2', warehouseIds: [], status: 'active' });
  });

  it('sends a code the user typed, even when it is the suggested one', async () => {
    const api = stubApi({
      ...routes,
      'POST /api/v1/inventory/storage-centers': { status: 200, body: detail() },
    });
    const user = userEvent.setup();
    form(null);

    const code = (await screen.findByRole('textbox', { name: 'کد' })) as HTMLInputElement;
    expect(code.value).toBe('01');
    await user.clear(code);
    await user.type(code, '01');
    await user.type(screen.getByRole('textbox', { name: 'نام' }), 'مرکز تهران');
    await user.click(screen.getByRole('combobox', { name: 'بخش' }));
    await user.click(screen.getByRole('option', { name: 'تهران' }));
    await user.type(screen.getByRole('textbox', { name: 'تلفن' }), '021-88123456');
    await user.type(screen.getByRole('textbox', { name: 'آدرس' }), 'خیابان آزمون');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    // The user asked for this code, so a suggestion refresh must not send it as «automatic» (an empty code).
    await waitFor(() => expect(sent(api, 'POST')).toHaveLength(1));
    expect(sent(api, 'POST')[0]).toMatchObject({ code: '01' });
  });

  it('refuses a copy whose source is in another period', async () => {
    const address = window.location.href;
    window.history.pushState(null, '', '/app/inventory/storage-centers/new?from=c2');
    try {
      stubApi({
        ...routes,
        'GET /api/v1/inventory/storage-centers/c2': { status: 200, body: detail({ id: 'c2', periodId: 'p2' }) },
      });
      form(null);

      expect(await screen.findByText(contextChangedMessage)).toBeTruthy();
      expect(screen.queryByRole('textbox', { name: 'نام' })).toBeNull();
    } finally {
      // The next test renders a form at the address it expects.
      window.history.pushState(null, '', address);
    }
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

    await screen.findByRole('button', { name: 'ویرایش این بخش' });
    await unlock();
    await user.click(await screen.findByRole('button', { name: /^افزودن جایگاه/ }));
    await user.type(screen.getByRole('textbox', { name: 'نام جایگاه' }), 'بارانداز');
    await user.click(screen.getByRole('tab', { name: /^انبار(?!\s*و)/ }));
    await unlock();
    await user.click(screen.getByRole('button', { name: /^افزودن انبار/ }));
    expect((screen.getByRole('option', { name: /انبار مواد/ }) as HTMLOptionElement).disabled).toBe(true);
    await user.selectOptions(screen.getByRole('combobox', { name: 'انبار برای اتصال' }), 'w2');
    await user.click(screen.getByRole('tab', { name: /جایگاه–انبار/ }));
    await unlock();
    await user.click(screen.getByRole('button', { name: /^افزودن اتصال/ }));
    await user.selectOptions(screen.getByRole('combobox', { name: 'انبار' }), 'w2');
    await user.selectOptions(screen.getByRole('combobox', { name: 'جایگاه' }), 'بارانداز');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(1));
    expect(sent(api, 'PUT')[0]).toMatchObject({ warehouseIds: ['w2'], dockPairs: [{ warehouseId: 'w2', dockName: 'بارانداز' }] });
  });

  it('marks an added row as required, refuses to save it and drops it with the delete button', async () => {
    const api = stubApi({ ...routes, 'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() } });
    const user = userEvent.setup();
    form('c1');

    await screen.findByRole('button', { name: 'ویرایش این بخش' });
    await unlock();
    await user.click(await screen.findByRole('button', { name: /^افزودن جایگاه/ }));
    expect(screen.getByRole('img', { name: /نام جایگاه.*الزامی/ })).toBeTruthy();
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(await screen.findByText(/اطلاعات لیست کامل نمی\u200cباشند/)).toBeTruthy();
    expect(sent(api, 'PUT')).toHaveLength(0);

    await user.click(screen.getByRole('button', { name: 'حذف ردیف انتخاب‌شده' }));
    expect(screen.queryByRole('img', { name: /الزامی/ })).toBeNull();
    expect(screen.queryByRole('textbox', { name: 'نام جایگاه' })).toBeNull();
  });

  it('searches the rows of a list in one column or all of them', async () => {
    const dock = (id: string, name: string) => ({ id, name, isActive: true, isDefault: false });
    stubApi({ ...routes, 'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ docks: [dock('d1', 'بارانداز شمالی'), dock('d2', 'درب جنوبی')] }) } });
    const user = userEvent.setup();
    form('c1');

    await screen.findByRole('button', { name: 'ویرایش این بخش' });
    await unlock();
    await user.click(await screen.findByRole('button', { name: 'جستجو در جایگاه‌ها' }));
    await user.type(screen.getByRole('textbox', { name: 'عبارت جستجو' }), 'جنوبی');
    const grid = screen.getByRole('table', { name: 'جایگاه‌ها' });
    expect(within(grid).queryByText('بارانداز شمالی')).toBeNull();
    expect(within(grid).getByText('درب جنوبی')).toBeTruthy();
    await user.selectOptions(screen.getByRole('combobox', { name: 'ستون جستجو' }), 'وضعیت');
    expect(within(grid).queryByText('درب جنوبی')).toBeNull();
    await user.click(screen.getByRole('button', { name: 'بستن جستجو' }));
    expect(within(grid).getByText('بارانداز شمالی')).toBeTruthy();
  });

  it('locks the code of a center linked to a warehouse', async () => {
    stubApi({ ...routes, 'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ codeLocked: true }) } });
    form('c1');

    expect(((await screen.findByRole('textbox', { name: 'کد' })) as HTMLInputElement).readOnly).toBe(true);
  });

  it('lists the warehouses of the saved center under the related processes', async () => {
    stubApi({ ...routes, 'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ warehouseIds: ['w1'] }) } });
    form('c1');

    await userEvent.click(await screen.findByRole('tab', { name: 'فرآیندهای مرتبط' }));
    const table = screen.getByRole('table', { name: 'انبارهای مرتبط' });
    expect(within(table).getByText('انبار مواد')).toBeTruthy();
    expect(within(table).getByRole('button', { name: 'باز کردن انبار انبار مواد' })).toBeTruthy();
  });

  it('can open a related warehouse from a closed period', async () => {
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ warehouseIds: ['w1'], allowsWrites: false }) },
    });
    form('c1');

    await userEvent.click(await screen.findByRole('tab', { name: 'فرآیندهای مرتبط' }));
    expect((screen.getByRole('button', { name: 'باز کردن انبار انبار مواد' }) as HTMLButtonElement).closest('fieldset:disabled')).toBeNull();
  });

  it('warns about a concurrent edit instead of overwriting it', async () => {
    stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 409, body: { detail: 'inventory_concurrency_conflict' } },
    });
    const user = userEvent.setup();
    form('c1');

    await user.type(await screen.findByRole('textbox', { name: 'نام' }), ' نو');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect(await screen.findByRole('button', { name: 'بارگذاری نسخهٔ تازه' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'ذخیره' })).toHaveAttribute('aria-disabled', 'true');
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

    const name = await screen.findByRole('textbox', { name: 'نام' });
    expect(name.closest('fieldset')?.disabled).toBe(true);
    expect(screen.getByRole('button', { name: 'حذف' })).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('button', { name: 'ذخیره' })).toHaveAttribute('aria-disabled', 'true');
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
    await user.type(screen.getByRole('textbox', { name: 'دلیل تغییر وضعیت' }), 'انبارگردانی');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(1));
    expect(sent(api, 'PUT')[0]).toMatchObject({ status: 'suspended', statusReason: 'انبارگردانی' });
    await user.click(screen.getByRole('tab', { name: /سوابق تغییرات/ }));
    expect(await screen.findByRole('cell', { name: 'alice' })).toBeTruthy();
  });

  it('does not offer another status without the deactivate permission', async () => {
    stubApi({ ...routes, 'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() } });
    form('c1', { canDeactivate: false });

    expect((await screen.findByRole('button', { name: 'معلق' }))).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('button', { name: 'غیرفعال' })).toHaveAttribute('aria-disabled', 'true');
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
    await unlock();
    await user.upload(document.querySelector('input[type="file"]') as HTMLInputElement, new File(['abc'], 'نامه.txt'));
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'POST')).toEqual([{ periodId: 'p1', uploadId: expect.stringMatching(/^[0-9a-f-]{36}$/), name: 'نامه.txt', content: 'YWJj' }]));
  });
});

describe('StorageCenterForm after a failed upload', () => {
  it('updates the stored record on the next save and does not send its messages twice', async () => {
    const stored = detail({ rowVersion: 'v2', messages: [{ id: 'm1', text: 'سلام', author: 'کاربر', createdAtUtc: '2026-12-01T08:00:00Z' }] });
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 200, body: stored },
      'POST /api/v1/inventory/storage-centers/c1/attachments': { status: 429, body: {} },
    });
    const user = userEvent.setup();
    form('c1');

    await user.click(await screen.findByRole('tab', { name: /پیوست‌ها/ }));
    await unlock();
    await user.upload(document.querySelector('input[type="file"]') as HTMLInputElement, new File(['abc'], 'نامه.txt'));
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(await screen.findByText(/پیوست‌ها کامل ذخیره نشدند/)).toBeTruthy();
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'PUT').length).toBe(2));
    expect(sent(api, 'PUT')[1]).toMatchObject({ rowVersion: 'v2', messages: [] });
  });
});

describe('StorageCenterForm attachments and new records', () => {
  it('does not upload again a file whose upload succeeded although the answer was lost', async () => {
    let stored = false;
    const api: ReturnType<typeof stubApi> = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': () => ({
        status: 200,
        body: detail(stored ? { rowVersion: 'v2', attachments: [{ id: (sent(api, 'POST')[0] as { uploadId: string }).uploadId, name: 'نامه.txt', size: 3 }] } : {}),
      }),
      'PUT /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ rowVersion: 'v2' }) },
      'POST /api/v1/inventory/storage-centers/c1/attachments': () => {
        stored = true;
        return { status: 500, body: {} };
      },
    });
    const user = userEvent.setup();
    form('c1');

    await user.click(await screen.findByRole('tab', { name: /پیوست‌ها/ }));
    await unlock();
    await user.upload(document.querySelector('input[type="file"]') as HTMLInputElement, new File(['abc'], 'نامه.txt'));
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(await screen.findByText(/پیوست‌ها کامل ذخیره نشدند/)).toBeTruthy();

    expect(screen.getByRole('tab', { name: /پیوست‌ها/ }).textContent).toContain('۱');
    expect(sent(api, 'POST')).toHaveLength(1);
    await waitFor(() => expect(screen.queryByText('تغییرات ذخیره نشده')).toBeNull());
  });

  it('keeps a refused file that has the name and size of one just uploaded', async () => {
    let uploads = 0;
    const api: ReturnType<typeof stubApi> = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': () => ({
        status: 200,
        body: detail(uploads > 0 ? { rowVersion: 'v2', attachments: [{ id: (sent(api, 'POST')[0] as { uploadId: string }).uploadId, name: 'نامه.txt', size: 3 }] } : {}),
      }),
      'PUT /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ rowVersion: 'v2' }) },
      'POST /api/v1/inventory/storage-centers/c1/attachments': () => ((uploads += 1) === 1 ? { status: 204 } : { status: 429, body: {} }),
    });
    const user = userEvent.setup();
    form('c1');

    await user.click(await screen.findByRole('tab', { name: /پیوست‌ها/ }));
    await unlock();
    await user.upload(document.querySelector('input[type="file"]') as HTMLInputElement, [new File(['abc'], 'نامه.txt'), new File(['xyz'], 'نامه.txt')]);
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(await screen.findByText(/پیوست‌ها کامل ذخیره نشدند/)).toBeTruthy();

    // One stored and one still waiting, so saving stays possible.
    await waitFor(() => expect(screen.getByRole('tab', { name: /پیوست‌ها/ }).textContent).toContain('۲'));
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    // The refused file is the one sent again, under the same id.
    await waitFor(() => expect(sent(api, 'POST')).toHaveLength(3));
    const posts = sent(api, 'POST') as { uploadId: string; content: string }[];
    expect(posts[2]).toMatchObject({ uploadId: posts[1]!.uploadId, content: 'eHl6' });
  });

  it('shows only the tabs a record that is not stored yet can fill in', async () => {
    stubApi(routes);
    form(null);

    await screen.findByRole('textbox', { name: 'نام' });
    expect(within(screen.getByRole('tablist', { name: 'بخش‌های فرم' })).getAllByRole('tab').map((tab) => tab.textContent)).toEqual(['اطلاعات اصلی', 'یادداشت‌ها', 'تفصیلی‌های مرتبط']);
  });
});

describe('StorageCenterForm resumed after a version conflict or a context change', () => {
  const attach = async (user: ReturnType<typeof userEvent.setup>) => {
    await user.click(await screen.findByRole('tab', { name: /پیوست‌ها/ }));
    await unlock();
    await user.upload(document.querySelector('input[type="file"]') as HTMLInputElement, new File(['abc'], 'نامه.txt'));
  };
  const save = () => screen.getByRole('button', { name: 'ذخیره' });

  it('refuses to open for another period than the page header shows', async () => {
    stubApi(routes);
    inRouter(<StorageCenterForm centerId={null} periodId="another-period" {...rights} />);

    expect(await screen.findByText(/دورهٔ مالی|دوره/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'ذخیره' })).toBeNull();
  });

  it('keeps the files that still wait when the newer version is loaded', async () => {
    let uploads = 0;
    let puts = 0;
    let reads = 0;
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/c1': () => ({ status: 200, body: detail((reads += 1) === 1 ? {} : { rowVersion: 'v3', name: 'مرکز تازه' }) }),
      'PUT /api/v1/inventory/storage-centers/c1': () =>
        (puts += 1) === 2 ? { status: 409, body: { detail: 'inventory_concurrency_conflict' } } : { status: 200, body: detail({ rowVersion: 'v2' }) },
      'POST /api/v1/inventory/storage-centers/c1/attachments': () => ((uploads += 1) === 1 ? { status: 429, body: {} } : { status: 204 }),
    });
    const user = userEvent.setup();
    form('c1');

    await attach(user);
    await user.click(save());
    expect(await screen.findByText(/پیوست‌ها کامل ذخیره نشدند/)).toBeTruthy();
    await user.click(save());
    await user.click(await screen.findByRole('button', { name: 'بارگذاری نسخهٔ تازه' }));
    expect(await screen.findByRole('heading', { name: 'مرکز تازه' })).toBeTruthy();
    await user.click(save());

    await waitFor(() => expect(sent(api, 'POST')).toHaveLength(2));
    const posts = sent(api, 'POST') as { uploadId: string }[];
    expect(posts[1]!.uploadId).toBe(posts[0]!.uploadId);
  });

  it('reloads the already stored record of a new form instead of blanking it', async () => {
    const api = stubApi({
      ...routes,
      'POST /api/v1/inventory/storage-centers': { status: 200, body: detail() },
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail({ rowVersion: 'v3', name: 'مرکز تغییرکرده' }) },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 409, body: { detail: 'inventory_concurrency_conflict' } },
      'POST /api/v1/inventory/storage-centers/c1/attachments': { status: 429, body: {} },
    });
    const user = userEvent.setup();
    form(null);

    await user.type(await screen.findByRole('textbox', { name: 'نام' }), 'مرکز تهران');
    await user.click(screen.getByRole('combobox', { name: 'بخش' }));
  await user.click(screen.getByRole('option', { name: 'تهران' }));
    await user.type(screen.getByRole('textbox', { name: 'تلفن' }), '021-88123456');
    await user.type(screen.getByRole('textbox', { name: 'آدرس' }), 'خیابان آزمون');
    // A half-typed note keeps the new form on screen after the save.
    await user.click(screen.getByRole('tab', { name: /یادداشت‌ها/ }));
    await unlock();
    await user.type(Array.from(document.querySelectorAll<HTMLInputElement>('[role="tabpanel"] fieldset input')).find((input) => !input.closest('[hidden]'))!, 'نیمه‌کاره');
    await user.click(save());
    expect(await screen.findByText(/^ذخیره شد/)).toBeTruthy();
    // Files can be attached once the record exists.
    await attach(user);
    await user.click(save());
    await user.click(await screen.findByRole('button', { name: 'بارگذاری نسخهٔ تازه' }));

    expect(await screen.findByRole('heading', { name: 'مرکز تغییرکرده' })).toBeTruthy();
    expect(screen.getByRole('tab', { name: /پیوست‌ها/ }).textContent).toContain('۱');
    await user.click(save());
    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(2));
    expect(sent(api, 'PUT')[1]).toMatchObject({ rowVersion: 'v3', name: 'مرکز تغییرکرده' });
  });

  it('never moves queued work to the period another browser tab switched to', async () => {
    let switched = false;
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/options': () => ({ status: 200, body: options(switched ? { periodId: 'p2' } : {}) }),
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 409, body: { detail: 'inventory_context_changed' } },
    });
    const user = userEvent.setup();
    form('c1');

    await attach(user);
    switched = true;
    storageChanged();
    expect(await screen.findByText(/شرکت یا دوره مالی فعال تغییر کرده است/)).toBeTruthy();
    await user.click(save());

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(1));
    expect(sent(api, 'PUT')[0]).toMatchObject({ periodId: 'p1' });
    expect(sent(api, 'POST')).toHaveLength(0);
  });

  it('does not adopt another period when the newer version is loaded', async () => {
    let switched = false;
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/options': () => ({ status: 200, body: options(switched ? { periodId: 'p2' } : {}) }),
      'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() },
      'PUT /api/v1/inventory/storage-centers/c1': { status: 409, body: { detail: 'inventory_concurrency_conflict' } },
    });
    const user = userEvent.setup();
    form('c1');

    await attach(user);
    await user.click(save());
    switched = true;
    await user.click(await screen.findByRole('button', { name: 'بارگذاری نسخهٔ تازه' }));
    expect(await screen.findByText(/شرکت یا دوره مالی فعال تغییر کرده است/)).toBeTruthy();
    await user.click(save());

    await waitFor(() => expect(sent(api, 'PUT')).toHaveLength(2));
    expect(sent(api, 'PUT')[1]).toMatchObject({ periodId: 'p1' });
  });

  it('closes the file picker for a user who may not edit', async () => {
    stubApi({ ...routes, 'GET /api/v1/inventory/storage-centers/c1': { status: 200, body: detail() } });
    const user = userEvent.setup();
    form('c1', { canEdit: false });

    await user.click(await screen.findByRole('tab', { name: /پیوست‌ها/ }));
    await unlock();

    expect((document.querySelector('input[type="file"]') as HTMLInputElement).disabled).toBe(true);
    expect(screen.getByText('برای افزودن پیوست، مجوز ویرایش مرکز نگهداری لازم است.')).toBeTruthy();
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

  it('never sends a newer row version with the fields of an older one', async () => {
    let regionsNow = regions;
    const api = stubApi({
      ...routes,
      'GET /api/v1/inventory/storage-centers/options': () => ({ status: 200, body: options({ regions: regionsNow }) }),
      'PUT /api/v1/inventory/regions/r1': () => {
        regionsNow = [{ ...regions[0]!, name: 'نام دیگری', rowVersion: 'v9' }, regions[1]!];
        return { status: 409, body: { detail: 'inventory_concurrency_conflict' } };
      },
    });
    const user = userEvent.setup();
    page();

    await user.type(await screen.findByRole('textbox', { name: 'عنوان منطقه *' }), ' نو');
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(await screen.findByRole('button', { name: 'بارگذاری نسخهٔ تازه' })).toBeTruthy();
    await user.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent(api, 'PUT').length).toBe(2));
    expect((sent(api, 'PUT')[1] as { rowVersion: string }).rowVersion).toBe(regions[0]!.rowVersion);
  });

  it('lets a refused deletion be acknowledged', async () => {
    stubApi({ ...routes, 'POST /api/v1/inventory/regions/r2/delete': { status: 409, body: { detail: 'storage_region_in_use' } } });
    const user = userEvent.setup();
    page();

    await user.click(await screen.findByRole('button', { name: 'حذف تهران' }));
    await user.click(screen.getByRole('button', { name: 'حذف' }));
    await user.click(await screen.findByRole('button', { name: 'متوجه شدم' }));

    expect(screen.queryByRole('alert')).toBeNull();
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
