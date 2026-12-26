import { afterEach, describe, expect, it, vi } from 'vitest';
import { confirmAndDeleteCustomer } from './deleteCustomer';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status });

describe('confirmAndDeleteCustomer', () => {
  afterEach(() => { vi.unstubAllGlobals(); vi.restoreAllMocks(); });

  it('sends nothing when the operator cancels', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    vi.spyOn(window, 'confirm').mockReturnValue(false);
    expect(await confirmAndDeleteCustomer('c1', 'آزمون', 'v')).toBeNull();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('says that unfinished records go too and that it cannot be undone', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false);
    await confirmAndDeleteCustomer('c1', 'آزمون', 'v');
    expect(confirm.mock.calls[0]![0]).toMatch(/قفل‌های صادرشده، قراردادهای امضانشده/);
    expect(confirm.mock.calls[0]![0]).toContain('برگشت ندارد');
  });

  it.each(['customer_has_revocation_record', 'customer_has_payments'])('points to deactivation for %s', async error => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : json({ error }, 409)));
    const result = await confirmAndDeleteCustomer('c1', 'آزمون', 'v');
    expect(result).toMatchObject({ deleted: false });
    expect(result?.message).toContain('«غیرفعال‌کردن مشتری»');
  });

  it('does not claim the customer was kept when the answer is lost', async () => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
    vi.stubGlobal('fetch', vi.fn(async (url: string) => {
      if (url === '/api/auth/antiforgery') return json({ requestToken: 't' });
      throw new TypeError('Failed to fetch');
    }));
    expect(await confirmAndDeleteCustomer('c1', 'آزمون', 'v')).toMatchObject({ deleted: false, unknown: true });
  });
});
