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

/** Lists inside a record are read only until «ویرایش» opens the section on screen. */
async function unlock() {
  const button = screen.queryByRole('button', { name: 'ویرایش این بخش', pressed: false });
  if (button) await userEvent.click(button);
}

describe('UnitsPage', () => {
  it('lists the units with the shared toolbar', async () => {
    stubApi({ ...antiforgeryRoute, 'GET /api/v1/inventory/units': { status: 200, body: list } });
    inRouter(<UnitsPage companyId="c1" {...rights} />);

    expect(await screen.findByRole('button', { name: 'کیلوگرم' })).toBeTruthy();
    expect(screen.getByRole('toolbar', { name: 'ابزار فهرست' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'جدید' })).not.toHaveAttribute('aria-disabled');
    expect(screen.getByRole('button', { name: 'حذف' })).toHaveAttribute('aria-disabled', 'true');
  });
});

describe('UnitForm for a user who may only create', () => {
  it('opens with the form metadata and needs nothing the view permission grants', async () => {
    stubApi({ ...antiforgeryRoute, 'GET /api/v1/inventory/units/options': { status: 200, body: options } });
    inRouter(<UnitForm unitId={null} canCreate canEdit={false} canDeactivate={false} canDelete={false} onUnauthenticated={() => true} />);
    await screen.findByLabelText(/^عنوان$/);

    // The next code comes from the options answer alone: no unit, note, message or file is read for it.
    expect(screen.getByText((_, element) => element?.tagName === 'SPAN' && element.textContent?.trim() === 'کد ۲')).toBeTruthy();
    expect(screen.getByRole('button', { name: 'ذخیره' })).not.toHaveAttribute('aria-disabled');
    expect(screen.getByRole('button', { name: 'حذف' })).toHaveAttribute('aria-disabled', 'true');
  });
});

describe('UnitForm', () => {
  it('keeps «جدید» off on a new unit and names the missing fields', async () => {
    stubApi({ ...antiforgeryRoute, 'GET /api/v1/inventory/units/options': { status: 200, body: options } });
    inRouter(<UnitForm unitId={null} {...rights} />);
    await screen.findByLabelText(/^عنوان$/);

    expect(screen.getByRole('button', { name: 'جدید' })).toHaveAttribute('aria-disabled', 'true');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    expect((await screen.findByRole('alert')).textContent).toContain('عنوان، بعد سنجش');
  });

  it('names the missing reason of a unit that is not active before sending it', async () => {
    stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/units/options': { status: 200, body: options },
      'GET /api/v1/inventory/units/u1': { status: 200, body: detail },
      'GET /api/v1/inventory/units/u1/history': { status: 200, body: [] },
    });
    inRouter(<UnitForm unitId="u1" {...rights} />);
    await screen.findByLabelText(/^عنوان$/);

    await userEvent.click(screen.getByRole('button', { name: 'غیرفعال' }));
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
    const name = await screen.findByLabelText(/^عنوان$/);
    await waitFor(() => expect(name).toHaveValue('کیلوگرم'));

    expect(screen.queryByText(unitText.unsaved)).toBeNull();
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
    const name = await screen.findByLabelText(/^عنوان$/);
    await waitFor(() => expect(name).toHaveValue('کیلوگرم'));
    return name;
  };

  it('does not count spaces around the title as a change', async () => {
    const name = await openExisting();

    await userEvent.type(name, '  ');

    expect(screen.queryByText(unitText.unsaved)).toBeNull();
  });

  it('keeps a typed but unsent message from being lost with the tab', async () => {
    await openExisting();
    const leaving = () => window.dispatchEvent(new Event('beforeunload', { cancelable: true }));
    expect(leaving()).toBe(true);

    await userEvent.click(screen.getByRole('tab', { name: /مکالمات/ }));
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
    await userEvent.type(await screen.findByLabelText(/^عنوان$/), 'کیلوگرم');
    await userEvent.selectOptions(screen.getByLabelText(/^بعد سنجش/), 'weight');

    await userEvent.click(screen.getByRole('button', { name: 'ذخیره و جدید' }));

    expect((await screen.findByRole('alert')).textContent).toContain('دوره');
    expect(screen.getByLabelText(/^عنوان$/)).toHaveValue('کیلوگرم');
    expect(api.mock.calls.filter(([, init]) => init?.method === 'POST')).toHaveLength(1);
  });
});

describe('UnitForm copy', () => {
  it('shows why a copy did not load instead of staying on the loading state', async () => {
    const address = window.location.href;
    window.history.pushState(null, '', '/app/inventory/units/new?from=u2');
    try {
      stubApi({
        ...antiforgeryRoute,
        'GET /api/v1/inventory/units/options': { status: 200, body: options },
        'GET /api/v1/inventory/units/u2': { status: 500, body: { status: 500, detail: 'inventory_unit_failed' } },
      });
      inRouter(<UnitForm unitId={null} {...rights} />);

      expect(await screen.findByRole('button', { name: 'تلاش دوباره' })).toBeTruthy();
      expect(screen.getByRole('alert').textContent).not.toBe('');
      expect(screen.queryByText(unitText.loading)).toBeNull();
    } finally {
      // The next test renders a form at the address it expects.
      window.history.pushState(null, '', address);
    }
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
    await userEvent.type(await screen.findByLabelText(/^عنوان$/), 'کیلوگرم');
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
    await waitFor(() => expect(screen.getByRole('tab', { name: /یادداشت‌ها/ }).textContent).toContain('۱'));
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
    const name = () => screen.getByLabelText(/^عنوان$/);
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

  it('asks before «ذخیره و بستن» drops an unsent note, and sends nothing until then', async () => {
    const api = stubApi({ ...antiforgeryRoute, 'GET /api/v1/inventory/units/options': { status: 200, body: options } });
    inRouter(<UnitForm unitId={null} {...rights} />);
    await fill();
    await userEvent.click(screen.getByRole('tab', { name: /یادداشت‌ها/ }));
    await unlock();
    await userEvent.type(screen.getByRole('textbox', { name: 'متن یادداشت' }), 'سلام');

    await userEvent.click(screen.getByRole('button', { name: 'ذخیره و بستن' }));
    await userEvent.click(await screen.findByRole('button', { name: 'بازگشت به فرم' }));

    expect(screen.getByRole('textbox', { name: 'متن یادداشت' })).toHaveValue('سلام');
    expect(sent(api)).toHaveLength(0);
  });
});

describe('attachments after a lost answer', () => {
  const withFile = { ...detail, attachments: [{ id: 'a1', name: 'report.pdf', size: 12 }] };
  const routes = (extra: Parameters<typeof stubApi>[0]) => ({
    ...antiforgeryRoute,
    'GET /api/v1/inventory/units/options': { status: 200, body: options },
    'GET /api/v1/inventory/units/u1/history': { status: 200, body: [] },
    ...extra,
  });

  it('stops blocking the form for a removal the server has already applied', async () => {
    const api = stubApi(routes({
      'GET /api/v1/inventory/units/u1': { status: 200, body: withFile },
      'PUT /api/v1/inventory/units/u1': { status: 200, body: withFile },
      // The file is gone on the server, but this answer never arrives.
      'POST /api/v1/inventory/units/u1/attachments/a1/delete': { status: 500, body: {} },
    }));
    let reads = 0;
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      // The record read after the failed removal no longer holds the file.
      if (String(input) === '/api/v1/inventory/units/u1' && (init?.method ?? 'GET') === 'GET') {
        reads += 1;
        if (reads > 1) return new Response(JSON.stringify(detail), { status: 200, headers: { 'Content-Type': 'application/json' } });
      }
      return api(input as string, init);
    }));
    inRouter(<UnitForm unitId="u1" {...rights} />);
    await waitFor(() => expect(screen.queryByText(unitText.unsaved)).toBeNull());
    await userEvent.click(screen.getByRole('tab', { name: /پیوست‌ها/ }));
    await unlock();
    await userEvent.click(await screen.findByRole('button', { name: 'حذف پیوست report.pdf' }));

    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    // The removal is reported as incomplete, but the pending id is dropped once the record no longer lists it.
    expect((await screen.findByRole('alert')).textContent).toContain(unitText.filesIncomplete);
    await waitFor(() => expect(screen.queryByText(unitText.unsaved)).toBeNull());
    expect(screen.queryByText(unitText.unsaved)).toBeNull();
  });

  it('does not send the removal of a file again after the answer was lost', async () => {
    const api = stubApi(routes({
      'GET /api/v1/inventory/units/u1': { status: 200, body: withFile },
      'PUT /api/v1/inventory/units/u1': { status: 200, body: withFile },
      'POST /api/v1/inventory/units/u1/attachments/a1/delete': { status: 500, body: {} },
    }));
    let reads = 0;
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === '/api/v1/inventory/units/u1' && (init?.method ?? 'GET') === 'GET') {
        reads += 1;
        if (reads > 1) return new Response(JSON.stringify(detail), { status: 200, headers: { 'Content-Type': 'application/json' } });
      }
      return api(input as string, init);
    }));
    inRouter(<UnitForm unitId="u1" {...rights} />);
    await waitFor(() => expect(screen.queryByText(unitText.unsaved)).toBeNull());
    await userEvent.click(screen.getByRole('tab', { name: /پیوست‌ها/ }));
    await unlock();
    await userEvent.click(await screen.findByRole('button', { name: 'حذف پیوست report.pdf' }));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    await screen.findByRole('alert');

    const removals = () => api.mock.calls.filter(([url]) => String(url) === '/api/v1/inventory/units/u1/attachments/a1/delete');
    expect(removals()).toHaveLength(1);

    // A later save of another change does not repeat it.
    await userEvent.click(screen.getByRole('tab', { name: /اطلاعات اصلی/ }));
    await userEvent.type(screen.getByLabelText('عنوان اختصار'), 'kg');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    await waitFor(() => expect(removals()).toHaveLength(1));
  });
});

describe('recovering a create whose attempts differ only in their messages', () => {
  it('recovers against the note that was actually sent, so it is stored once', async () => {
    let createId = '';
    let posts = 0;
    const api = stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/units/options': { status: 200, body: options },
      'POST /api/v1/inventory/units': ({ body }) => {
        createId = (body as { createId: string }).createId;
        posts += 1;
        throw new TypeError('network');
      },
    });
    // Nothing is stored until the second attempt commits, without answering.
    let stored = false;
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) !== `/api/v1/inventory/units/${createId}` || !createId) return api(input as string, init);
      const body = stored
        ? { ...detail, id: createId, notes: [{ id: 'n1', title: 'بدون عنوان', text: 'سلام', isPinned: false, author: 'کاربر', createdAtUtc: '2026-12-01T08:00:00Z' }] }
        : { detail: 'storage_not_found' };
      return new Response(JSON.stringify(body), { status: stored ? 200 : 404, headers: { 'Content-Type': 'application/json' } });
    }));
    inRouter(<UnitForm unitId={null} {...rights} />);
    await userEvent.type(await screen.findByLabelText(/^عنوان$/), 'کیلوگرم');
    await userEvent.selectOptions(screen.getByLabelText(/^بعد سنجش/), 'weight');
    const save = () => userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    // The first attempt carries no note and its answer is lost.
    await save();
    await screen.findByRole('alert');
    await userEvent.click(screen.getByRole('tab', { name: /یادداشت‌ها/ }));
    await unlock();
    await userEvent.type(screen.getByRole('textbox', { name: 'متن یادداشت' }), 'سلام');
    await userEvent.click(screen.getByRole('button', { name: 'افزودن یادداشت' }));
    // The second attempt carries it, and its answer is lost too.
    await save();
    await waitFor(() => expect(posts).toBe(2));

    // The stored record is the second attempt: its note is the one already sent, not one typed later.
    stored = true;
    await save();

    await waitFor(() => expect(screen.queryByText(unitText.storedEarlier)).toBeNull());
    expect(posts).toBe(2);
    expect(screen.getAllByText('سلام')).toHaveLength(1);
  });

  it('keeps edits made after an unanswered first attempt when a retry finds its late create', async () => {
    let createId = '';
    let posts = 0;
    let lookups = 0;
    const api = stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/units/options': { status: 200, body: options },
      'POST /api/v1/inventory/units': ({ body }) => {
        createId = (body as { createId: string }).createId;
        posts += 1;
        if (posts === 1) throw new TypeError('network');
        return { status: 409, body: { detail: 'inventory_unit_already_created' } };
      },
    });
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === `/api/v1/inventory/units/${createId}` && (init?.method ?? 'GET') === 'GET') {
        lookups += 1;
        // The first attempt has committed, but its record is not visible to the retry's preflight read yet.
        if (lookups === 1) return new Response(JSON.stringify({ detail: 'storage_not_found' }), { status: 404 });
        return new Response(JSON.stringify({ ...detail, id: createId, shortName: '' }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      }
      return api(input as string, init);
    }));

    inRouter(<UnitForm unitId={null} {...rights} />);
    await userEvent.type(await screen.findByLabelText(/^عنوان$/), 'کیلوگرم');
    await userEvent.selectOptions(screen.getByLabelText(/^بعد سنجش/), 'weight');
    const save = () => userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    await save();
    await screen.findByRole('alert');

    await userEvent.type(screen.getByLabelText('عنوان اختصار'), 'kg');
    await save();

    await waitFor(() => expect(posts).toBe(2));
    expect((screen.getByLabelText('عنوان اختصار') as HTMLInputElement).value).toBe('kg');
    expect(screen.getByText(unitText.storedEarlier)).toBeTruthy();
  });

  it('lets a user who may only create finish once the server confirms the create', async () => {
    let createId = '';
    const api = stubApi({
      ...antiforgeryRoute,
      'GET /api/v1/inventory/units/options': { status: 200, body: options },
      'POST /api/v1/inventory/units': ({ body }) => {
        if (!createId) {
          createId = (body as { createId: string }).createId;
          throw new TypeError('network');
        }
        // The record is stored under this create id; reading it is refused to this user.
        return { status: 409, body: { detail: 'inventory_unit_already_created' } };
      },
    });
    inRouter(<UnitForm unitId={null} {...rights} />);
    await userEvent.type(await screen.findByLabelText(/^عنوان$/), 'کیلوگرم');
    await userEvent.selectOptions(screen.getByLabelText(/^بعد سنجش/), 'weight');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    await screen.findByRole('alert');

    // From here the user can create but never read: the lookup answers 403.
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === `/api/v1/inventory/units/${createId}`
        ? new Response(JSON.stringify({ detail: 'unit_view_required' }), { status: 403, headers: { 'Content-Type': 'application/json' } })
        : api(input as string, init)));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    // The server's own answer proves the record is stored; the form lets it go and opens blank
    // instead of looping on a refusal the retry can never pass. Nothing is sent twice.
    await waitFor(() => expect(screen.getByRole('status').textContent).toContain('ثبت شده است'));
    expect((screen.getByLabelText(/^عنوان$/) as HTMLInputElement).value).toBe('');
    expect(api.mock.calls.filter(([, init]) => init?.method === 'POST')).toHaveLength(2);
  });

  it('keeps a field a colleague set on a note the user renamed during recovery', async () => {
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
    await userEvent.type(await screen.findByLabelText(/^عنوان$/), 'کیلوگرم');
    await userEvent.selectOptions(screen.getByLabelText(/^بعد سنجش/), 'weight');
    await userEvent.click(screen.getByRole('tab', { name: /یادداشت‌ها/ }));
    await unlock();
    await userEvent.type(await screen.findByLabelText('عنوان یادداشت'), 'یادداشت اول');
    await userEvent.click(screen.getByRole('button', { name: 'افزودن یادداشت' }));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));
    await screen.findByRole('alert');

    // A colleague pinned the stored note while the answer was lost; the user only renames it.
    const theirs = { id: 'n1', title: 'یادداشت اول', text: '', isPinned: true, author: 'همکار', createdAtUtc: '2026-12-01T08:00:00Z' };
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === `/api/v1/inventory/units/${createId}`
        ? new Response(JSON.stringify({ ...detail, id: createId, notes: [theirs] }), { status: 200, headers: { 'Content-Type': 'application/json' } })
        : api(input as string, init)));
    await userEvent.click(screen.getByRole('button', { name: 'ویرایش یادداشت یادداشت اول' }));
    await userEvent.clear(screen.getByLabelText('عنوان یادداشت'));
    await userEvent.type(screen.getByLabelText('عنوان یادداشت'), 'یادداشت دوم');
    await userEvent.click(screen.getByRole('button', { name: 'ثبت تغییر یادداشت' }));
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    // Recovery keeps the pin: only the title the user really changed is written onto the stored note.
    await waitFor(() => expect(screen.getByRole('button', { name: 'برداشتن سنجاق' })).toBeTruthy());
    expect(screen.getByRole('button', { name: 'برداشتن سنجاق' }).getAttribute('aria-pressed')).toBe('true');
  });
});

describe('exporting a long selection', () => {
  it('names more than a hundred codes exactly, and never the codes around them', () => {
    const codes = Array.from({ length: 150 }, (_, i) => i * 3 + 5);
    const [first, bits] = codeBitmap(codes).split('.');
    expect(first).toBe('5');
    expect(bits!.length).toBeLessThan(80);

    const raw = atob(bits!.replace(/-/g, '+').replace(/_/g, '/'));
    const decoded: number[] = [];
    for (let index = 0; index < raw.length; index += 1) {
      for (let bit = 0; bit < 8; bit += 1) {
        if ((raw.charCodeAt(index) & (1 << bit)) !== 0) decoded.push(Number(first) + index * 8 + bit);
      }
    }
    expect(decoded).toEqual(codes);
  });
});
