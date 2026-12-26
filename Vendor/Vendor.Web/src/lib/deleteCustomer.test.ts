import { afterEach, describe, expect, it, vi } from 'vitest';
import { confirmAndDeleteCustomer } from './deleteCustomer';
import { confirmLockInstallation } from './confirmInstallation';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status });

describe('confirmAndDeleteCustomer (D-169 archive)', () => {
  afterEach(() => { vi.unstubAllGlobals(); vi.restoreAllMocks(); });

  it('sends nothing when the operator cancels', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    vi.spyOn(window, 'confirm').mockReturnValue(false);
    expect(await confirmAndDeleteCustomer('c1', 'آزمون', 'v')).toBeNull();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('explains the archive: records are kept, a confirmed installation refuses, it cannot be undone', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false);
    await confirmAndDeleteCustomer('c1', 'آزمون', 'v');
    expect(confirm.mock.calls[0]![0]).toContain('حفظ می‌شود');
    expect(confirm.mock.calls[0]![0]).toContain('نصب قفل');
    expect(confirm.mock.calls[0]![0]).toContain('برگشت ندارد');
  });

  it('reports the permanent confirmation refusal', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : json({ error: 'customer_has_confirmed_installation' }, 409)));
    const result = await confirmAndDeleteCustomer('c1', 'آزمون', 'v');
    expect(result).toMatchObject({ deleted: false });
    expect(result?.message).toContain('نصب قفل این مشتری تأیید شده است');
  });

  it.each(['customer_already_archived', 'stale_row_version'])('explains itself for %s', async error => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : json({ error }, 409)));
    const result = await confirmAndDeleteCustomer('c1', 'آزمون', 'v');
    expect(result).toMatchObject({ deleted: false });
    expect(result?.message).not.toContain('کد');
  });

  it('distinguishes permission and missing-customer refusals', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : new Response('', { status: 403 })));
    expect(await confirmAndDeleteCustomer('c1', 'آزمون', 'v')).toMatchObject({ deleted: false });
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : new Response('', { status: 404 })));
    const notFound = await confirmAndDeleteCustomer('c1', 'آزمون', 'v');
    expect(notFound?.message).toContain('پیدا نشد');
  });

  it('succeeds with the archive message', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : new Response(null, { status: 204 })));
    const result = await confirmAndDeleteCustomer('c1', 'آزمون', 'v');
    expect(result).toMatchObject({ deleted: true });
    expect(result?.message).toContain('از فهرست مشتریان فعال حذف شد');
  });

  it('does not claim the customer was archived when the answer is lost', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) => {
      if (url === '/api/auth/antiforgery') return json({ requestToken: 't' });
      throw new TypeError('Failed to fetch');
    }));
    expect(await confirmAndDeleteCustomer('c1', 'آزمون', 'v')).toMatchObject({ deleted: false, unknown: true });
  });

  it('treats a server failure after send as an unknown outcome', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : json({ error: 'boom' }, 503)));
    expect(await confirmAndDeleteCustomer('c1', 'آزمون', 'v')).toMatchObject({ deleted: false, unknown: true });
  });
});

describe('confirmLockInstallation (D-169)', () => {
  afterEach(() => { vi.unstubAllGlobals(); vi.restoreAllMocks(); });

  it('sends nothing when the operator cancels', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    vi.spyOn(window, 'confirm').mockReturnValue(false);
    expect(await confirmLockInstallation('c1', 'آزمون', 'v')).toBeNull();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('warns that the confirmation is permanent and removes the removal option', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false);
    await confirmLockInstallation('c1', 'آزمون', 'v');
    expect(confirm.mock.calls[0]![0]).toContain('برگشت ندارد');
    expect(confirm.mock.calls[0]![0]).toContain('حذف');
  });

  it('records the confirmation and states that it is permanent', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : json({ confirmed: true }, 200)));
    const result = await confirmLockInstallation('c1', 'آزمون', 'v');
    expect(result).toMatchObject({ confirmed: true });
    expect(result?.message).toContain('تأیید شد');
    expect(result?.message).toContain('برای همیشه');
  });

  it('refuses without validated evidence and never pretends otherwise', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : json({ error: 'installation_evidence_missing' }, 409)));
    const result = await confirmLockInstallation('c1', 'آزمون', 'v');
    expect(result).toMatchObject({ confirmed: false });
    expect(result?.message).toContain('مدرک نصب');
  });

  it('explains the archived-customer and stale-version refusals', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : json({ error: 'customer_archived' }, 409)));
    expect(await confirmLockInstallation('c1', 'آزمون', 'v')).toMatchObject({ confirmed: false });
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : json({ error: 'stale_row_version' }, 409)));
    const stale = await confirmLockInstallation('c1', 'آزمون', 'v');
    expect(stale?.message).toContain('تازه‌سازی');
  });

  it('names the missing permission', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : new Response('', { status: 403 })));
    const result = await confirmLockInstallation('c1', 'آزمون', 'v');
    expect(result?.message).toContain('مدیریت نصب');
  });

  it('does not claim a confirmation when the answer is lost', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) => {
      if (url === '/api/auth/antiforgery') return json({ requestToken: 't' });
      throw new TypeError('Failed to fetch');
    }));
    expect(await confirmLockInstallation('c1', 'آزمون', 'v')).toMatchObject({ confirmed: false, unknown: true });
  });
});
