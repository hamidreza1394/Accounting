import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi, type RouteHandler } from '@/test/api';
import { suggestCode } from '../goods/dialogs';
import { blankGoods, consistent, GoodsForm } from '../goods/GoodsForm';
import { GoodsPage } from '../goods/GoodsPage';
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
  status: 'active', statusReason: '', updatedAtUtc: '2026-12-01T08:00:00Z', rowVersion: 'v1',
};
const data = {
  periodId: 'p1', allowsWrites: true, settingsSaved: true, serialEnabled: true, manualCodeAllowed: false, items: [item],
  units: [{ id: 'u1', title: 'عدد', isActive: true }, { id: 'u2', title: 'بسته', isActive: false }], taxIds: [], attributes: [],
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
        { id: 'v1', code: '01', title: 'سفید', isActive: true, isGroup: false },
        { id: 'v2', code: '02', title: 'مشکی', isActive: true, isGroup: false },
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
