import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi, type RouteHandler } from '@/test/api';
import { GoodsImportPage } from '../goods/GoodsImportPage';
import { componentNeed } from '../goods/bom';
import { suggestCode } from '../goods/dialogs';
import { goodsGaps } from '../goods/gaps';
import { blankGoods, consistent, GoodsForm } from '../goods/GoodsForm';
import { GoodsAttachments, GoodsImages } from '../goods/files';
import { GoodsPage, inGoodsView } from '../goods/GoodsPage';
import { GoodsTreePage } from '../goods/GoodsTreePage';

const group = {
  id: 'g1', parentId: null, level: 0, code: '01', title: 'لوازم اداری', latinTitle: '', isLastLayer: true, isActive: true, rowVersion: 'gv1',
};
const groups = {
  periodId: 'p1', allowsWrites: true, settingsSaved: true, separator: '-',
  layers: [{ title: 'گروه اصلی', kind: 'numeric', length: 2 }], groups: [group],
};
const item = {
  ...blankGoods('g1'), id: 'i1', code: '01-001', serial: '001', title: 'کیف اداری', unitId: 'u1', natureId: 'n1', canBuy: true,
  valueClassId: null, taxId: null, taxGroupId: null, makerId: null, length: null, width: null, height: null, weight: 2,
  status: 'active', statusReason: '', variants: { attributes: [], combinations: [] },
  stock: { units: [], warehouses: [], factors: [], policy: null, barcodes: [], patterns: [], substitutes: [], reorders: [], notes: [], formulas: [] }, updatedAtUtc: '2026-12-01T08:00:00Z', rowVersion: 'v1',
};
const data = {
  periodId: 'p1', allowsWrites: true, settingsSaved: true, serialEnabled: true, manualCodeAllowed: false, items: [item],
  attributes: [{ id: 'a1', title: 'رنگ', values: [
    { id: 'w', parentId: null, code: '01', title: 'سفید', isActive: true, isGroup: false },
    { id: 'b', parentId: null, code: '02', title: 'مشکی', isActive: true, isGroup: false },
  ] }],
  units: [{ id: 'u1', title: 'عدد', isActive: true }, { id: 'u2', title: 'بسته', isActive: false }], taxIds: [], warehouses: [{ id: 'w1', title: '10 - انبار مرکزی', isActive: true, center: 'مرکز تهران' }],
};
const lookups = { items: [{ id: 'n1', kind: 'nature', title: 'کالای تجاری', isActive: true, rowVersion: '' }] };
const reads = {
  ...antiforgeryRoute,
  'GET /api/v1/inventory/goods': { status: 200, body: data },
  'GET /api/v1/inventory/goods-groups': { status: 200, body: groups },
  'GET /api/v1/inventory/goods-lookups': { status: 200, body: lookups },
  'GET /api/v1/inventory/goods/i1/history': { status: 200, body: [] },
};
const rights = { canCreate: true, canEdit: true, canDeactivate: true, canDelete: true, onUnauthenticated: () => true };
const inRouter = (node: React.ReactNode) => render(<RouterProvider routes={[]}>{node}</RouterProvider>);

afterEach(() => {
  cleanup();
  resetFormsForTests();
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

describe('goods choices', () => {
  it('clears what cannot be true together', () => {
    const service = consistent({ ...blankGoods(), kind: 'service', canMake: true, hasSerialNumbers: true, hasExpiryDate: true });
    expect([service.canMake, service.hasSerialNumbers, service.hasExpiryDate]).toEqual([false, false, false]);
    expect(consistent({ ...blankGoods(), reserveLevel: 'none', reservesByFactor: true }).reservesByFactor).toBe(false);
  });
});

describe('GoodsPage', () => {
  it('lists items with their group and unit names', async () => {
    stubApi(reads);
    inRouter(<GoodsPage companyId="c1" {...rights} />);

    expect(await screen.findByRole('button', { name: 'کیف اداری' })).toBeTruthy();
    expect(screen.getByText('لوازم اداری')).toBeTruthy();
    expect(screen.getByText('عدد')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'درخت کالا' })).toBeTruthy();
  });
});

describe('GoodsForm', () => {
  it('shows only the branch it was opened for', async () => {
    window.history.replaceState(null, '', '/app/inventory/goods?group=other');
    stubApi(reads);
    inRouter(<GoodsPage canCreate companyId="c1" onUnauthenticated={() => true} />);
    expect(await screen.findByText('در این شاخه کالایی نیست.')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'نمایش همهٔ کالاها' })).toBeTruthy();
    window.history.replaceState(null, '', '/app/');
  });

  it('lists the unfinished branches and makes one the last layer', async () => {
    let sent: unknown;
    const open_ = { ...group, id: 'g9', code: '09', title: 'ناتمام', isLastLayer: false };
    stubApi({
      ...reads,
      // Read again after the write, which finishes the branch.
      'GET /api/v1/inventory/goods-groups': () => ({ status: 200, body: sent ? groups : { ...groups, layers: [...groups.layers, { title: 'طبقه', kind: 'numeric', length: 2 }], groups: [group, open_] } }),
      'PUT /api/v1/inventory/goods-groups/g9': ({ body }) => {
        sent = body;
        return { status: 200, body: groups };
      },
    });
    inRouter(<GoodsTreePage {...rights} />);
    await userEvent.click(await screen.findByRole('button', { name: 'شاخه‌های ناتمام (۱)' }));
    await userEvent.click(screen.getByRole('button', { name: 'لایهٔ آخر شود' }));

    await waitFor(() => expect(sent).toMatchObject({ code: '09', isLastLayer: true }));
    expect(await screen.findByText('همهٔ شاخه‌های فعال کالا دارند.')).toBeTruthy();
  });

  it('says what a saved item still lacks', () => {
    const saved = { ...item, canSell: true } as unknown as Parameters<typeof goodsGaps>[0];
    expect(goodsGaps(saved)).toEqual(['بارکد ندارد', 'شناسه مالیاتی ندارد', 'به انباری وصل نیست']);
  });

  it('names what is missing and sends nothing', async () => {
    const calls = stubApi(reads);
    inRouter(<GoodsForm goodsId={null} {...rights} />);
    await userEvent.click(await screen.findByRole('button', { name: 'ذخیره' }));

    expect((await screen.findByRole('alert')).textContent).toContain('عنوان');
    expect(calls.mock.calls.every(([, init]) => (init?.method ?? 'GET') === 'GET')).toBe(true);
  });

  it('saves an edited item with empty links and measures as null', async () => {
    let sent: Record<string, unknown> | undefined;
    stubApi({
      ...reads,
      'PUT /api/v1/inventory/goods/i1': ({ body }) => {
        sent = body as Record<string, unknown>;
        return { status: 200, body: { ...data, items: [{ ...item, title: 'کیف چرمی', rowVersion: 'v2' }] } };
      },
    });
    inRouter(<GoodsForm goodsId="i1" {...rights} />);
    const title = await screen.findByLabelText('عنوان');
    // Goods titles differ from group titles: the server keeps 200 characters for them.
    expect(title.getAttribute('maxlength')).toBe('200');
    await userEvent.clear(title);
    await userEvent.type(title, 'کیف چرمی');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent).toMatchObject({ periodId: 'p1', id: null, rowVersion: 'v1', title: 'کیف چرمی', groupId: 'g1', taxId: null, length: null, weight: 2 }));
    expect(await screen.findByText('ذخیره شد.')).toBeTruthy();
  });

  it('edits attribute values and persists the generated combination', async () => {
    let sent: Record<string, unknown> | undefined;
    const attributeData = {
      ...data,
      attributes: [{ id: 'a1', title: 'رنگ', values: [
        { id: 'v1', parentId: null, code: '01', title: 'سفید', isActive: true, isGroup: false },
        { id: 'v2', parentId: null, code: '02', title: 'مشکی', isActive: true, isGroup: false },
      ] }],
    };
    stubApi({
      ...reads,
      'GET /api/v1/inventory/goods': { status: 200, body: attributeData },
      'PUT /api/v1/inventory/goods/i1': ({ body }) => {
        sent = body as Record<string, unknown>;
        return { status: 200, body: { ...attributeData, items: [{ ...item, variants: sent['variants'], rowVersion: 'v2' }] } };
      },
    });
    inRouter(<GoodsForm goodsId="i1" {...rights} />);
    await userEvent.click(await screen.findByRole('button', { name: '+ رنگ' }));
    await userEvent.click(screen.getByLabelText(/سفید/));
    await userEvent.clear(screen.getByLabelText('عنوان'));
    await userEvent.type(screen.getByLabelText('عنوان'), 'کیف جدید');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    await waitFor(() => expect(sent?.['variants']).toMatchObject({
      attributes: [{ attributeId: 'a1', values: ['v1'] }],
      combinations: [],
    }));
  });

  it('does not let an inactive unit be chosen', async () => {
    stubApi(reads);
    inRouter(<GoodsForm goodsId="i1" {...rights} />);
    await userEvent.click(await screen.findByRole('button', { name: 'فهرست واحد سنجش اصلی' }));

    expect(screen.queryByRole('option', { name: /بسته/ })).toBeNull();
    await userEvent.click(screen.getByRole('button', { name: 'غیرفعال‌ها' }));
    const off = screen.getByRole('option', { name: /بسته/ });
    expect(off.getAttribute('aria-disabled')).toBe('true');
    await userEvent.click(off);
    expect((screen.getByRole('combobox', { name: 'واحد سنجش اصلی' }) as HTMLInputElement).getAttribute('aria-expanded')).toBe('true');
  });

  it('is read only in a closed period', async () => {
    stubApi({ ...reads, 'GET /api/v1/inventory/goods': { status: 200, body: { ...data, allowsWrites: false } } });
    inRouter(<GoodsForm goodsId="i1" {...rights} />);

    expect(await screen.findByLabelText('عنوان')).toHaveAttribute('readonly');
  });
});

describe('GoodsTreePage', () => {
  it('shows groups with their items and defines a new root group', async () => {
    let sent: unknown;
    let current = groups;
    stubApi({
      ...reads,
      // The tree reads again after a write, so the stored list must hold the new group.
      'GET /api/v1/inventory/goods-groups': () => ({ status: 200, body: current }),
      'POST /api/v1/inventory/goods-groups': ({ body }) => {
        sent = body;
        current = { ...groups, groups: [group, { ...group, id: 'g2', code: '02', title: 'خدمات' }] };
        return { status: 200, body: current };
      },
    });
    inRouter(<GoodsTreePage {...rights} />);
    const tree = await screen.findByRole('treegrid', { name: 'درخت کالا' });
    expect(within(tree).getByText('کیف اداری')).toBeTruthy();

    await userEvent.click(screen.getByRole('button', { name: 'گروه اصلی جدید' }));
    await userEvent.type(screen.getByLabelText('عنوان'), 'خدمات');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent).toMatchObject({ periodId: 'p1', parentId: null, code: '02', title: 'خدمات', isLastLayer: true }));
    expect(await within(tree).findByText('خدمات')).toBeTruthy();
  });
});

describe('goods group levels', () => {
  const layers = [
    { title: 'گروه اصلی', kind: 'numeric', length: 2 },
    { title: 'زیرگروه', kind: 'numeric', length: 4 },
  ];
  const root = { id: 'g0', parentId: null, level: 0, code: '01', title: 'لوازم اداری', latinTitle: '', isLastLayer: false, isActive: true, rowVersion: 'r1' };

  it('suggests codes in the layer the server numbers from zero', () => {
    const data = { periodId: 'p1', allowsWrites: true, settingsSaved: true, separator: '-', layers, groups: [root] };
    expect(suggestCode(data, null, 0)).toBe('02');
    // A child of a root sits in the second layer, so it takes that layer's four characters.
    expect(suggestCode(data, 'g0', 1)).toBe('0001');
  });

  it('maps the tree rows onto layers and depths without the one-level shift', async () => {
    const child = { id: 'g2', parentId: 'g0', level: 1, code: '0101', title: 'کتاب', latinTitle: '', isLastLayer: true, isActive: true, rowVersion: 'r2' };
    stubApi({
      ...reads,
      'GET /api/v1/inventory/goods': { status: 200, body: { ...data, items: [] } },
      'GET /api/v1/inventory/goods-groups': { status: 200, body: { periodId: 'p1', allowsWrites: true, settingsSaved: true, separator: '-', layers, groups: [root, child] } },
    });
    inRouter(<GoodsTreePage {...rights} />);
    const tree = await screen.findByRole('treegrid', { name: 'درخت کالا' });
    expect(within(tree).getByText('لوازم اداری').closest('tr')!.getAttribute('aria-level')).toBe('1');
    const childRow = within(tree).getByText('کتاب').closest('tr')!;
    expect(childRow.getAttribute('aria-level')).toBe('2');
    // A child of a root shows the second coding layer, not an empty title.
    expect(childRow.textContent).toContain('زیرگروه');
  });
});

describe('goods group dialog', () => {
  it('adopts a committed create whose response was lost instead of creating twice', async () => {
    let posts = 0;
    let saved: Record<string, unknown> | null = null;
    const routes: Record<string, RouteHandler> = {
      ...reads,
      'GET /api/v1/inventory/goods': { status: 200, body: { ...data, items: [] } },
      'GET /api/v1/inventory/goods-groups': () => ({ status: 200, body: saved ? { ...groups, groups: [saved] } : groups }),
      'POST /api/v1/inventory/goods-groups': ({ body: sentBody }) => {
        posts += 1;
        const sent = sentBody as Record<string, unknown>;
        // The create is committed but its response is lost: the retry would repeat it, so the stored
        // group answers only after this failure, under the very id the form proposed. No PUT route is
        // registered: the recovery must adopt the stored group, never write the stale draft onto it.
        saved = { ...group, id: sent['id'] as string, code: sent['code'] as string, title: sent['title'] as string, rowVersion: 'sv1' };
        return { status: 409, body: { title: 'نسخهٔ رکورد' } };
      },
    };
    stubApi(routes);
    inRouter(<GoodsTreePage {...rights} />);
    const tree = await screen.findByRole('treegrid', { name: 'درخت کالا' });
    await userEvent.click(screen.getByRole('button', { name: 'گروه اصلی جدید' }));
    // The server refuses a group title above 100 characters, so the input never offers more.
    expect(screen.getByLabelText('عنوان').getAttribute('maxlength')).toBe('100');
    await userEvent.type(screen.getByLabelText('عنوان'), 'خدمات');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    // One create, no update: the stored group is adopted exactly as the server keeps it.
    expect(posts).toBe(1);
    expect(await within(tree).findByText('خدمات')).toBeTruthy();
  });

  it('writes what the user typed after a failed recovery onto the stored group', async () => {
    let posts = 0;
    let put: Record<string, unknown> | undefined;
    let saved: Record<string, unknown> | null = null;
    let recoveryBlocked = false;
    const routes: Record<string, RouteHandler> = {
      ...reads,
      'GET /api/v1/inventory/goods': { status: 200, body: { ...data, items: [] } },
      'GET /api/v1/inventory/goods-groups': () => {
        if (recoveryBlocked) return { status: 500, body: { title: 'بارگیری نشد' } };
        return { status: 200, body: saved ? { ...groups, groups: [saved] } : groups };
      },
      'POST /api/v1/inventory/goods-groups': ({ body: sentBody }) => {
        posts += 1;
        const sent = sentBody as Record<string, unknown>;
        // Only the first attempt stores anything: a 409 retry changes nothing on the server, so the
        // stored group keeps the first title and the second attempt's title can only reach it by an update.
        if (posts === 1) {
          saved = { ...group, id: sent['id'] as string, code: sent['code'] as string, title: sent['title'] as string, rowVersion: 'sv1' };
          routes['PUT /api/v1/inventory/goods-groups/' + sent['id']] = ({ body: putBody }) => {
            put = putBody as Record<string, unknown>;
            saved = { ...saved!, title: (putBody as Record<string, unknown>)['title'] as string, rowVersion: 'sv2' };
            return { status: 200, body: { ...groups, groups: [saved] } };
          };
        }
        return { status: 409, body: { title: 'نسخهٔ رکورد' } };
      },
    };
    stubApi(routes);
    inRouter(<GoodsTreePage {...rights} />);
    const tree = await screen.findByRole('treegrid', { name: 'درخت کالا' });
    await userEvent.click(screen.getByRole('button', { name: 'گروه اصلی جدید' }));
    await userEvent.type(screen.getByLabelText('عنوان'), 'خدمات');
    // The recovery read fails once, so the dialog stays open with the typed title.
    recoveryBlocked = true;
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect(posts).toBe(1);
    expect(screen.getByRole('alert')).toBeTruthy();
    // The user retitles the draft and saves again: the newer typing is an update on the stored group.
    recoveryBlocked = false;
    await userEvent.clear(screen.getByLabelText('عنوان'));
    await userEvent.type(screen.getByLabelText('عنوان'), 'خدمات۲');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect(posts).toBe(2);
    await waitFor(() => expect(put).toMatchObject({ periodId: 'p1', code: '02', title: 'خدمات۲', rowVersion: 'sv1' }));
    expect(await within(tree).findByText('خدمات۲')).toBeTruthy();
  });
});

describe('goods stock details', () => {
  const saving = (keep: (body: Record<string, unknown>) => void) => ({
    ...reads,
    'PUT /api/v1/inventory/goods/i1': ({ body }: { body?: unknown }) => {
      keep(body as Record<string, unknown>);
      return { status: 200, body: { ...data, items: [{ ...item, rowVersion: 'v2' }] } };
    },
  });

  it('sends a warehouse, the changed policy and the factor of a chosen attribute', async () => {
    let sent: Record<string, unknown> | undefined;
    stubApi(saving((body) => (sent = body)));
    inRouter(<GoodsForm goodsId="i1" {...rights} />);
    await userEvent.click(await screen.findByRole('button', { name: '+ رنگ' }));
    await userEvent.click(screen.getByRole('tab', { name: 'انبار' }));
    await userEvent.click(screen.getByRole('button', { name: '+ ردیف انبار کالا' }));
    await userEvent.click(screen.getByRole('button', { name: 'فهرست انبار ۱' }));
    await userEvent.click(screen.getByRole('option', { name: /انبار مرکزی/ }));
    expect(screen.getByText('مرکز تهران')).toBeTruthy();
    await userEvent.click(within(screen.getByRole('group', { name: 'موجودی منفی' })).getByRole('button', { name: 'هشدار' }));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent).toMatchObject({
      stock: {
        warehouses: [{ warehouseId: 'w1', status: 0 }],
        factors: [{ factorId: 'a1', priority: 1 }],
        policy: { negative: 1, expired: 2, level: 1 },
      },
    }));
  });

  it('makes a valid default barcode and sends it with the item', async () => {
    let sent: unknown;
    stubApi({
      ...reads,
      'PUT /api/v1/inventory/goods/i1': ({ body }) => {
        sent = body;
        return { status: 200, body: { ...data, items: [{ ...item, rowVersion: 'v2' }] } };
      },
    });
    inRouter(<GoodsForm goodsId="i1" {...rights} />);
    await userEvent.click(await screen.findByRole('tab', { name: 'بارکد' }));
    await userEvent.click(screen.getByRole('button', { name: 'ساخت بارکد' }));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent).toMatchObject({
      stock: { barcodes: [{ unitId: null, isDefault: true, isActive: true, combination: null, code: expect.stringMatching(/^626\d{10}$/) }] },
    }));
    const { code } = (sent as { stock: { barcodes: { code: string }[] } }).stock.barcodes[0]!;
    const sum = [...code].reduce((total, digit, index) => total + Number(digit) * (index % 2 ? 3 : 1), 0);
    expect(sum % 10).toBe(0);
  });

  it('saves a new barcode pattern and gives it to the item', async () => {
    let pattern: unknown;
    let item_: unknown;
    stubApi({
      ...reads,
      'POST /api/v1/inventory/goods-lookups': ({ body }) => {
        pattern = body;
        const sent = body as { id: string };
        return { status: 200, body: { items: [{ id: sent.id, kind: 'barcode-pattern', title: 'داخلی', isActive: true, rowVersion: 'v1', pattern: { code: '001', once: false, note: '', parts: [], values: [] } }] } };
      },
      'PUT /api/v1/inventory/goods/i1': ({ body }) => {
        item_ = body;
        return { status: 200, body: { ...data, items: [{ ...item, rowVersion: 'v2' }] } };
      },
    });
    inRouter(<GoodsForm goodsId="i1" {...rights} />);
    await userEvent.click(await screen.findByRole('tab', { name: 'بارکد' }));
    await userEvent.click(screen.getByRole('button', { name: '+ الگوی بارکد' }));
    await userEvent.click(screen.getByRole('button', { name: 'فهرست الگوی بارکد ۱' }));
    await userEvent.click(within(screen.getByRole('listbox', { name: 'الگوی بارکد ۱' }).parentElement!).getByRole('button', { name: 'جدید' }));
    const editor = screen.getByRole('region', { name: 'الگوی بارکد جدید' });
    await userEvent.type(within(editor).getByLabelText('نام الگو'), 'داخلی');
    await userEvent.click(within(editor).getByRole('button', { name: '+ مقداردهی' }));
    await userEvent.click(within(editor).getByRole('button', { name: 'ذخیرهٔ الگو' }));
    expect(within(editor).getByRole('alert').textContent).toContain('نوع');
    expect(pattern).toBeUndefined();
    await userEvent.click(within(editor).getByRole('button', { name: 'حذف مقداردهی ۱' }));
    await userEvent.click(within(editor).getByRole('button', { name: 'ذخیرهٔ الگو' }));
    await waitFor(() => expect(pattern).toMatchObject({ kind: 'barcode-pattern', title: 'داخلی', pattern: { code: '001', parts: [] } }));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(item_).toMatchObject({ stock: { patterns: [(pattern as { id: string }).id] } }));
  });

  it('lists the items of a saved barcode pattern', async () => {
    const used = { ...item, stock: { ...item.stock, patterns: ['bp1'] } };
    stubApi({
      ...reads,
      'GET /api/v1/inventory/goods': { status: 200, body: { ...data, items: [used] } },
      'GET /api/v1/inventory/goods-lookups': { status: 200, body: { items: [...lookups.items, { id: 'bp1', kind: 'barcode-pattern', title: 'داخلی', isActive: true, rowVersion: 'v1', pattern: { code: '001', once: false, note: '', parts: [], values: [] } }] } },
    });
    inRouter(<GoodsForm goodsId="i1" {...rights} />);
    await userEvent.click(await screen.findByRole('tab', { name: 'بارکد' }));
    await userEvent.click(screen.getByRole('button', { name: 'ویرایش الگوی بارکد ۱' }));
    await userEvent.click(within(screen.getByRole('region', { name: 'ویرایش الگوی بارکد' })).getByRole('button', { name: 'کالاهای این الگو' }));

    expect(await screen.findByRole('button', { name: 'کیف اداری' })).toBeTruthy();
  });

  it('sends a pinned note and keeps an unfinished substitute back', async () => {
    let sent: unknown;
    stubApi({
      ...reads,
      'PUT /api/v1/inventory/goods/i1': ({ body }) => {
        sent = body;
        return { status: 200, body: { ...data, items: [{ ...item, rowVersion: 'v2' }] } };
      },
    });
    inRouter(<GoodsForm goodsId="i1" {...rights} />);
    await userEvent.click(await screen.findByRole('tab', { name: 'کالاهای جایگزین' }));
    await userEvent.click(screen.getByRole('button', { name: '+ کالای جایگزین' }));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect((await screen.findByRole('alert')).textContent).toContain('ناقص');
    expect(sent).toBeUndefined();

    await userEvent.click(screen.getByRole('button', { name: 'حذف جایگزین ۱' }));
    await userEvent.click(screen.getByRole('tab', { name: 'یادداشت‌ها' }));
    await userEvent.click(screen.getByRole('button', { name: '+ یادداشت' }));
    await userEvent.type(screen.getByLabelText('عنوان یادداشت ۱'), 'بسته‌بندی');
    await userEvent.click(screen.getByLabelText('سنجاق یادداشت ۱'));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent).toMatchObject({ stock: { substitutes: [], notes: [{ title: 'بسته‌بندی', text: '', pinned: true }] } }));
  });

  it('adds a formula and waits until it is complete', async () => {
    const calls = stubApi(reads);
    inRouter(<GoodsForm goodsId="i1" {...rights} />);
    await userEvent.click(await screen.findByRole('tab', { name: 'اجزای کالا' }));
    await userEvent.click(screen.getByRole('button', { name: '+ فرمول' }));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    expect((await screen.findByRole('alert')).textContent).toContain('عنوان هر فرمول');
    expect(calls.mock.calls.every(([, init]) => (init?.method ?? 'GET') === 'GET')).toBe(true);

    const formula = { code: '1', title: 'اصلی', base: '2', note: '', items: [] };
    expect(componentNeed(formula, { goodsId: 'x', quantity: '3', unitId: '', waste: '10' }, '4')).toBe('۶٫۶');
  });

  it('keeps an unfinished row from being sent', async () => {
    const calls = stubApi(reads);
    inRouter(<GoodsForm goodsId="i1" {...rights} />);
    await userEvent.click(await screen.findByRole('tab', { name: 'واحدهای فرعی' }));
    await userEvent.click(screen.getByRole('button', { name: '+ ردیف واحد فرعی' }));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect((await screen.findByRole('alert')).textContent).toContain('ناقص');
    expect(calls.mock.calls.every(([, init]) => (init?.method ?? 'GET') === 'GET')).toBe(true);
  });
});

describe('right-click menus', () => {
  it('opens the actions of a list row at the pointer and closes with Escape', async () => {
    stubApi(reads);
    inRouter(<GoodsPage companyId="c1" {...rights} />);
    const name = await screen.findByRole('button', { name: 'کیف اداری' });
    fireEvent.contextMenu(name, { clientX: 200, clientY: 200 });

    const menu = screen.getByRole('menu', { name: 'کیف اداری' });
    expect(within(menu).getByRole('menuitem', { name: 'کالای جدید در همین گروه' })).toBeTruthy();
    expect(within(menu).getByRole('menuitem', { name: 'رونوشت کد و عنوان' })).toBeTruthy();
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('menu', { name: 'کیف اداری' })).toBeNull();
  });

  it('offers a group of the tree only what it can take', async () => {
    stubApi(reads);
    inRouter(<GoodsTreePage {...rights} />);
    const tree = await screen.findByRole('treegrid', { name: 'درخت کالا' });
    fireEvent.contextMenu(within(tree).getByText('لوازم اداری'), { clientX: 100, clientY: 100 });

    const menu = screen.getByRole('menu', { name: 'لوازم اداری' });
    expect(within(menu).getByRole('menuitem', { name: 'کالای جدید' })).toBeTruthy();
    // A group that already holds an item takes no subgroup and is not deleted.
    expect(within(menu).queryByRole('menuitem', { name: 'زیرگروه جدید' })).toBeNull();
    expect(within(menu).queryByRole('menuitem', { name: 'حذف' })).toBeNull();
  });
});

describe('bulk subgroups', () => {
  it('saves one group per line with its own code', async () => {
    const empty = { ...groups, groups: [{ ...group, isLastLayer: false }], layers: [...groups.layers, { title: 'زیرگروه', kind: 'numeric', length: 2 }] };
    const saved: unknown[] = [];
    stubApi({
      ...reads,
      'GET /api/v1/inventory/goods': { status: 200, body: { ...data, items: [] } },
      'GET /api/v1/inventory/goods-groups': { status: 200, body: empty },
      'POST /api/v1/inventory/goods-groups': ({ body }) => {
        saved.push(body);
        return { status: 200, body: empty };
      },
    });
    inRouter(<GoodsTreePage {...rights} />);
    const tree = await screen.findByRole('treegrid', { name: 'درخت کالا' });
    fireEvent.contextMenu(within(tree).getByText('لوازم اداری'), { clientX: 100, clientY: 100 });
    await userEvent.click(screen.getByRole('menuitem', { name: 'ساخت گروهی زیرگروه‌ها' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'عنوان‌ها' }), 'قلم{Enter}{Enter}کاغذ');
    await userEvent.click(screen.getByRole('button', { name: 'ساخت ۲ مورد' }));

    await waitFor(() => expect(screen.queryByRole('textbox', { name: 'عنوان‌ها' })).toBeNull());
    expect(saved).toMatchObject([{ parentId: 'g1', title: 'قلم' }, { parentId: 'g1', title: 'کاغذ' }]);
  });

  it('explains that a layer without automatic codes is built one by one', async () => {
    const manual = { ...groups, groups: [{ ...group, isLastLayer: false }], layers: [...groups.layers, { title: 'زیرگروه', kind: 'alpha', length: 2 }] };
    stubApi({ ...reads, 'GET /api/v1/inventory/goods': { status: 200, body: { ...data, items: [] } }, 'GET /api/v1/inventory/goods-groups': { status: 200, body: manual } });
    inRouter(<GoodsTreePage {...rights} />);
    const tree = await screen.findByRole('treegrid', { name: 'درخت کالا' });
    fireEvent.contextMenu(within(tree).getByText('لوازم اداری'), { clientX: 100, clientY: 100 });
    await userEvent.click(screen.getByRole('menuitem', { name: 'ساخت گروهی زیرگروه‌ها' }));

    expect(screen.getByRole('alert').textContent).toContain('کد خودکار ساخته نمی‌شود');
  });
});

describe('goods pictures and attachments', () => {
  const stored = [
    { id: 'p1', name: 'front.jpg', size: 10, isImage: true, isPrimary: true, combination: '' },
    { id: 'p2', name: 'back.jpg', size: 10, isImage: true, isPrimary: false, combination: '' },
    { id: 'f1', name: 'manual.txt', size: 2048, isImage: false, isPrimary: false, combination: '' },
  ];
  const routes = () => ({ ...reads, 'GET /api/v1/inventory/goods/i1/files': { status: 200, body: stored } });
  const props = { goodsId: 'i1', periodId: 'period', canEdit: true, onUnauthenticated: () => true };

  it('makes another picture the main one', async () => {
    const calls: string[] = [];
    stubApi({
      ...routes(),
      'POST /api/v1/inventory/goods/i1/files/p2/primary': ({ url }) => {
        calls.push(url);
        return { status: 200, body: {} };
      },
    });
    render(<GoodsImages {...props} attributes={[]} variants={{ attributes: [], combinations: [] }} />);
    await userEvent.click(await screen.findByRole('button', { name: 'تصویر ۲' }));
    await userEvent.click(screen.getByRole('button', { name: 'تصویر اصلی شود' }));
    await waitFor(() => expect(calls).toHaveLength(1));
  });

  it('sends a chosen attachment as its bytes', async () => {
    const sent: unknown[] = [];
    stubApi({
      ...routes(),
      'POST /api/v1/inventory/goods/i1/files': ({ body }) => {
        sent.push(body);
        return { status: 200, body: {} };
      },
    });
    render(<GoodsAttachments {...props} />);
    expect(await screen.findByRole('link', { name: 'manual.txt' })).toBeTruthy();
    await userEvent.upload(screen.getByLabelText('افزودن پیوست'), new File(['ab'], 'note.txt', { type: 'text/plain' }));
    await waitFor(() => expect(sent).toMatchObject([{ periodId: 'period', name: 'note.txt', content: btoa('ab'), isImage: false, combination: [] }]));
  });
});

describe('goods Excel import', () => {
  it('checks every row first and creates only the chosen good ones', async () => {
    const sent: { preview?: boolean; skip?: number[] }[] = [];
    stubApi({
      ...antiforgeryRoute,
      'POST /api/v1/inventory/goods/import': ({ body }) => {
        const request = body as { preview?: boolean; skip?: number[] };
        sent.push(request);
        return {
          status: 200,
          body: request.preview
            ? { rows: [
                { line: 2, group: '01', title: 'پیچ', unit: 'عدد', problem: null },
                { line: 3, group: '99', title: 'مهره', unit: 'عدد', problem: 'گروه کالا با این کد پیدا نشد.' },
                { line: 4, group: '01', title: 'واشر', unit: 'عدد', problem: null },
              ] }
            : {},
        };
      },
    });
    const user = userEvent.setup();
    render(<GoodsImportPage periodId="p1" canCreate onUnauthenticated={() => false} />);

    await user.upload(screen.getByLabelText('انتخاب فایل Excel'), new File(['x'], 'goods.xlsx'));
    expect(await screen.findByText('گروه کالا با این کد پیدا نشد.')).toBeTruthy();
    expect((screen.getByLabelText('ورود ردیف ۳') as HTMLInputElement).disabled).toBe(true);
    await user.click(screen.getByLabelText('ورود ردیف ۴'));
    await user.click(screen.getByRole('button', { name: 'ورود ۱ کالا' }));

    expect(await screen.findByText('۱ کالا وارد شد.')).toBeTruthy();
    expect(sent.map((request) => request.preview)).toEqual([true, false]);
    expect(sent[1]!.skip).toEqual([3, 4]);
  });
});

describe('goods list reports', () => {
  it('picks the items each report asks for', () => {
    const item = { ...blankGoods(), status: 'suspended', stock: blankGoods().stock } as unknown as Parameters<typeof inGoodsView>[0];
    expect(['off', 'nobar', 'notax'].every((view) => inGoodsView(item, view))).toBe(true);
    expect(['active', 'factor', 'service', 'fx'].some((view) => inGoodsView(item, view))).toBe(false);
  });
});

describe('goods menu links and sale stop', () => {
  it('links a list row to its tabs and stops the sales of the item', async () => {
    const sent: unknown[] = [];
    stubApi({
      ...reads,
      'GET /api/v1/inventory/goods': { status: 200, body: { ...data, items: [{ ...item, canSell: true }] } },
      'POST /api/v1/inventory/goods/sale-stop': ({ body }) => {
        sent.push(body);
        return { status: 200, body: data };
      },
    });
    inRouter(<GoodsPage companyId="c1" {...rights} />);
    fireEvent.contextMenu(await screen.findByRole('button', { name: 'کیف اداری' }), { clientX: 200, clientY: 200 });
    const menu = screen.getByRole('menu', { name: 'کیف اداری' });
    for (const label of ['ارتباط‌ها', 'تاریخچه و سوابق', 'پیوست‌ها']) expect(within(menu).getByRole('menuitem', { name: label })).toBeTruthy();
    await userEvent.click(within(menu).getByRole('menuitem', { name: 'توقف فروش…' }));

    const dialog = await screen.findByRole('alertdialog');
    await within(dialog).findByText(/۱ کالا قابل فروش است/);
    await userEvent.click(within(dialog).getByRole('button', { name: 'توقف فروش' }));
    expect((await within(dialog).findByRole('alert')).textContent).toContain('دلیل');
    expect(sent).toEqual([]);
    await userEvent.click(within(dialog).getByRole('button', { name: 'مشکل کیفی' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'توقف فروش' }));
    await waitFor(() => expect(sent).toEqual([{ periodId: 'p1', goodsIds: ['i1'], on: true, reason: 'مشکل کیفی', until: null }]));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
  });

  it('offers no stop without the right to change the status', async () => {
    stubApi({ ...reads, 'GET /api/v1/inventory/goods': { status: 200, body: { ...data, items: [{ ...item, canSell: true }] } } });
    inRouter(<GoodsPage companyId="c1" {...rights} canDeactivate={false} />);
    fireEvent.contextMenu(await screen.findByRole('button', { name: 'کیف اداری' }), { clientX: 200, clientY: 200 });
    const menu = screen.getByRole('menu', { name: 'کیف اداری' });
    expect(within(menu).queryByRole('menuitem', { name: 'توقف فروش…' })).toBeNull();
    expect(within(menu).getByRole('menuitem', { name: 'پیوست‌ها' })).toBeTruthy();
  });
});
