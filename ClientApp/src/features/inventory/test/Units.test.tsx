import { cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { unitText } from '../unit/text';
import { codeBitmap, identityCheck, unitExportUrl } from '../unit/api';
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
      'PUT /api/v1/inventory/units/u1': { status: 409, body: { status: 409, detail: 'inventory_duplicate_unit' } },
    });
    inRouter(<UnitForm unitId="u1" {...rights} />);
    const name = await screen.findByLabelText(/^عنوان \*/);
    await waitFor(() => expect(name).toHaveValue('کیلوگرم'));

    expect(screen.getByRole('button', { name: 'ذخیره' })).toBeDisabled();
    await userEvent.type(name, ' صنعتی');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect((await screen.findByRole('alert')).textContent).toContain('همین عنوان');
    expect(name).toHaveValue('کیلوگرم صنعتی');
    const put = api.mock.calls.find(([url, init]) => url === '/api/v1/inventory/units/u1' && init?.method === 'PUT');
    expect(JSON.parse(String(put?.[1]?.body))).toMatchObject({ name: 'کیلوگرم صنعتی', rowVersion: 'v1' });
  });

  const openExisting = async (extra: Parameters<typeof stubApi>[0] = {}) => {
    stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/units/options': { status: 200, body: options },
      'GET /api/v1/inventory/units/u1': { status: 200, body: detail },
      'GET /api/v1/inventory/units/u1/history': { status: 200, body: [] },
      ...extra,
    });
    inRouter(<UnitForm unitId="u1" {...rights} />);
    const name = await screen.findByLabelText(/^عنوان \*/);
    await waitFor(() => expect(name).toHaveValue('کیلوگرم'));
    return name;
  };

  it('does not count spaces around the title as a change', async () => {
    const name = await openExisting();

    await userEvent.type(name, '  ');

    expect(screen.getByRole('button', { name: 'ذخیره' })).toBeDisabled();
  });

  it('keeps a typed but unsent message from being lost with the tab', async () => {
    await openExisting();
    const leaving = () => window.dispatchEvent(new Event('beforeunload', { cancelable: true }));
    expect(leaving()).toBe(true);

    await userEvent.click(screen.getByRole('tab', { name: /گفتگو/ }));
    await userEvent.type(screen.getByRole('textbox', { name: 'پیام' }), 'سلام');

    expect(leaving()).toBe(false);
  });

  it('does not adopt another period after «ذخیره و جدید»', async () => {
    let reads = 0;
    const api = stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/units/options': () => {
        reads += 1;
        return { status: 200, body: reads === 1 ? options : { ...options, periodId: 'p2' } };
      },
      'POST /api/v1/inventory/units': { status: 201, body: detail },
    });
    inRouter(<UnitForm unitId={null} {...rights} />);
    await userEvent.type(await screen.findByLabelText(/^عنوان \*/), 'کیلوگرم');
    await userEvent.selectOptions(screen.getByLabelText(/^بعد سنجش/), 'weight');

    await userEvent.click(screen.getByRole('button', { name: 'ذخیره و جدید' }));

    expect((await screen.findByRole('alert')).textContent).toContain('دوره');
    expect(screen.getByLabelText(/^عنوان \*/)).toHaveValue('کیلوگرم');
    expect(api.mock.calls.filter(([, init]) => init?.method === 'POST')).toHaveLength(1);
  });
});

describe('unit export', () => {
  it('names exactly the selected codes, however many, with the period they were read in', () => {
    expect(codeBitmap([1])).toBe('1.AQ');
    expect(codeBitmap([7, 3, 4])).toBe('3.Ew');
    // Every other code of 4,000: as spread as a selection gets, and still a short address.
    const sparse = Array.from({ length: 2000 }, (_, i) => i * 2 + 1);
    expect(codeBitmap(sparse).length).toBeLessThan(700);
    const rows = [{ id: 'b', code: 2 }, { id: 'a', code: 1 }];
    expect(unitExportUrl('p1', rows)).toMatch(/units\/export\?periodId=p1&codes=1\.Aw&check=[0-9a-f]{8}$/);
    // The server computes this over the ids in code order; another unit under the same code gives another value.
    expect(identityCheck(rows)).toBe(identityCheck([...rows].reverse()));
    expect(identityCheck([{ id: 'c', code: 1 }])).not.toBe(identityCheck([{ id: 'a', code: 1 }]));
    expect(identityCheck([{ id: 'a', code: 1 }])).toBe('e40c292c');
  });
});

describe('creating a unit when the answer is lost', () => {
  const fill = async () => {
    await userEvent.type(await screen.findByLabelText(/^عنوان \*/), 'کیلوگرم');
    await userEvent.selectOptions(screen.getByLabelText(/^بعد سنجش/), 'weight');
  };
  const sent = (api: ReturnType<typeof stubApi>) =>
    api.mock.calls.filter(([url, init]) => url === '/api/v1/inventory/units' && init?.method === 'POST').map(([, init]) => JSON.parse(String(init?.body)) as { createId: string });

  it('finds the stored record again instead of adding a second one', async () => {
    let createId = '';
    const api = stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/units/options': { status: 200, body: options },
      'POST /api/v1/inventory/units': ({ body }) => {
        createId = (body as { createId: string }).createId;
        throw new TypeError('network');
      },
    });
    inRouter(<UnitForm unitId={null} {...rights} />);
    await fill();
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    await screen.findByRole('alert');
    expect(createId).toMatch(/^[0-9a-f-]{36}$/);

    const found = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === `/api/v1/inventory/units/${createId}`
        ? new Response(JSON.stringify({ ...detail, id: createId }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        : api(input as string, init),
    );
    vi.stubGlobal('fetch', found);
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(found.mock.calls.some(([url]) => url === `/api/v1/inventory/units/${createId}`)).toBe(true));
    expect(found.mock.calls.filter(([, init]) => init?.method === 'POST')).toEqual([]);
    expect(sent(api)).toHaveLength(1);
  });

  it('keeps what someone else added to the stored record when the lost create is found', async () => {
    let createId = '';
    const api = stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/units/options': { status: 200, body: options },
      'POST /api/v1/inventory/units': ({ body }) => {
        createId = (body as { createId: string }).createId;
        throw new TypeError('network');
      },
    });
    inRouter(<UnitForm unitId={null} {...rights} />);
    await fill();
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    await screen.findByRole('alert');
    const theirs = { id: 'n1', title: 'یادداشت همکار', text: '', isPinned: false, author: 'همکار', createdAtUtc: '2026-12-01T08:00:00Z' };
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === `/api/v1/inventory/units/${createId}`
        ? new Response(JSON.stringify({ ...detail, id: createId, notes: [theirs] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        : api(input as string, init),
    ));
    await userEvent.type(screen.getByLabelText('عنوان اختصار'), 'kg');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    // The later edit stays to be saved, and the colleague's note is in the form that will save it.
    await waitFor(() => expect(screen.getByRole('tab', { name: /یادداشت و پیوست/ }).textContent).toContain('۱'));
    expect(screen.getByLabelText('عنوان اختصار')).toHaveValue('kg');
  });

  it('compares with the attempt that was stored, so a later change back is not lost', async () => {
    let createId = '';
    const api = stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/units/options': { status: 200, body: options },
      'POST /api/v1/inventory/units': ({ body }) => {
        createId = (body as { createId: string }).createId;
        throw new TypeError('network');
      },
    });
    let stored = false;
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) !== `/api/v1/inventory/units/${createId}` || !createId) return api(input as string, init);
      const body = stored ? { ...detail, id: createId, name: 'کیلو', shortName: '' } : { detail: 'storage_not_found' };
      return new Response(JSON.stringify(body), { status: stored ? 200 : 404, headers: { 'Content-Type': 'application/json' } });
    }));
    inRouter(<UnitForm unitId={null} {...rights} />);
    await fill();
    const save = () => userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    const name = () => screen.getByLabelText(/^عنوان \*/);
    await save();
    await screen.findByRole('alert');
    await userEvent.clear(name());
    await userEvent.type(name(), 'کیلو');
    await save();
    await waitFor(() => expect(sent(api)).toHaveLength(2));

    // The second attempt was stored; the title is then changed back to what the first one had.
    stored = true;
    await userEvent.clear(name());
    await userEvent.type(name(), 'کیلوگرم');
    await save();
    await screen.findByText(unitText.storedEarlier);
    expect(name()).toHaveValue('کیلوگرم');
    expect(sent(api)).toHaveLength(2);
  });

  it('asks before «ذخیره و بستن» drops an unsent message, and sends nothing until then', async () => {
    const api = stubApi({ ...antiforgeryRoute, 'GET /api/v1/inventory/units/options': { status: 200, body: options } });
    inRouter(<UnitForm unitId={null} {...rights} />);
    await fill();
    await userEvent.click(screen.getByRole('tab', { name: /گفتگو/ }));
    await userEvent.type(screen.getByRole('textbox', { name: 'پیام' }), 'سلام');

    await userEvent.click(screen.getByRole('button', { name: 'ذخیره و بستن' }));
    await userEvent.click(await screen.findByRole('button', { name: 'بازگشت به فرم' }));

    expect(screen.getByRole('textbox', { name: 'پیام' })).toHaveValue('سلام');
    expect(sent(api)).toHaveLength(0);
  });
});
