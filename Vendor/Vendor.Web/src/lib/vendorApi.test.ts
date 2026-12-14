import { describe, it, expect, vi, afterEach } from 'vitest';
import {
  correlationIdOf,
  errorCodeOf,
  getJson,
  sendJson,
  userMessageOf,
} from './vendorApi';

function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('errorCodeOf', () => {
  it('prefers the contract errorCode over legacy fields', () => {
    expect(errorCodeOf({ errorCode: 'schema_update_required', error: 'stale_row_version', message: 'irrelevant' })).toBe('schema_update_required');
  });

  it('falls back to error, then message, then empty', () => {
    expect(errorCodeOf({ error: 'stale_row_version' })).toBe('stale_row_version');
    expect(errorCodeOf({ message: 'fallback_code' })).toBe('fallback_code');
    expect(errorCodeOf({})).toBe('');
  });
});

describe('userMessageOf', () => {
  it('prefers the curated userMessage of the contract body', () => {
    expect(userMessageOf({ userMessage: 'پیام خطای کنترل‌شده.', title: 'هرچیزی', message: 'هرچیزی دیگر' })).toBe('پیام خطای کنترل‌شده.');
  });

  it('falls back to title, then Persian message', () => {
    expect(userMessageOf({ title: 'عنوان خطای کنترل‌شده.' })).toBe('عنوان خطای کنترل‌شده.');
    expect(userMessageOf({ message: 'پیام خطای کنترل‌شده.' })).toBe('پیام خطای کنترل‌شده.');
  });

  it('never returns a stable code as a message', () => {
    // A code is snake_case by construction; a legacy body that carries the Persian message
    // in `error` is only read when it is plain text.
    expect(userMessageOf({ error: 'schema_update_required' })).toBe('');
    expect(userMessageOf({ error: 'دست‌نیاز به بازبینی.' })).toBe('دست‌نیاز به بازبینی.');
  });

  it('never returns empty text', () => {
    expect(userMessageOf(null)).toBe('');
    expect(userMessageOf({ error: '   ' })).toBe('');
  });
});

describe('correlationIdOf', () => {
  it('accepts only a 32-hex id', () => {
    expect(correlationIdOf({ correlationId: 'a'.repeat(32) })).toBe('a'.repeat(32));
    expect(correlationIdOf({ correlationId: 'b'.repeat(16) })).toBeNull();
    expect(correlationIdOf({ correlationId: 'not-hex-at-all!' })).toBeNull();
    expect(correlationIdOf({ correlationId: 12345 as unknown as string })).toBeNull();
    expect(correlationIdOf({})).toBeNull();
  });
});

describe('getJson error contract', () => {
  it('surfaces a 5xx contract body as the honest Persian curated message', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse(503, {
      errorCode: 'database_unavailable',
      userMessage: 'دسترسی به دیتابیس برقرار نشد.',
      correlationId: 'c'.repeat(32),
    })));
    await expect(getJson('/api/vendor/x', () => 'خطای داخلی سامانه رخ داد.')).rejects.toMatchObject({
      name: 'VendorApiError',
      status: 503,
      code: 'database_unavailable',
      message: 'دسترسی به دیتابیس برقرار نشد.',
      correlationId: 'c'.repeat(32),
    });
  });

  it('never raw-shows a 5xx body text even when the page fallback differs', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse(500, {
      errorCode: 'internal_error',
      userMessage: 'خطای غیرمنتظره‌ای در سرور رخ داد.',
      correlationId: 'd'.repeat(32),
    })));
    await expect(getJson('/api/vendor/x', () => 'خطای داخلی سامانه رخ داد.')).rejects.toMatchObject({
      message: 'خطای غیرمنتظره‌ای در سرور رخ داد.',
    });
  });

  it('keeps the page map for 4xx business contexts', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse(409, {
      errorCode: 'stale_row_version',
      error: 'stale_row_version',
    })));
    await expect(getJson('/api/vendor/x', () => 'اطلاعات تغییر کرده است؛ دوباره تلاش کنید.')).rejects.toMatchObject({
      name: 'VendorApiError',
      status: 409,
      code: 'stale_row_version',
      message: 'اطلاعات تغییر کرده است؛ دوباره تلاش کنید.',
    });
  });

  it('prefers errorCode over the legacy error field for 4xx', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(jsonResponse(409, {
      errorCode: 'customer_number_exists',
      error: 'invalid_customer',
      message: 'ارسال نامعتبر است.',
    })));
    await expect(getJson('/api/vendor/x', (_status, code) => `کد: ${code}`)).rejects.toMatchObject({
      code: 'customer_number_exists',
      message: 'کد: customer_number_exists',
    });
  });
});

describe('sendJson error contract', () => {
  it('throws a curated VendorApiError on a 5xx mutation failure', async () => {
    let call = 0;
    vi.stubGlobal('fetch', vi.fn().mockImplementation(async () => {
      call += 1;
      if (call === 1) return jsonResponse(200, { requestToken: 'token' });
      return jsonResponse(503, {
        errorCode: 'schema_update_required',
        userMessage: 'ساختار دیتابیس قدیمی است.',
        correlationId: 'e'.repeat(32),
      });
    }));
    const promise = sendJson('/api/vendor/x', 'POST', {}, (status, code) => `وضعیت: ${status}/${code}`);
    await expect(promise).rejects.toMatchObject({
      name: 'VendorApiError',
      status: 503,
      code: 'schema_update_required',
      message: 'ساختار دیتابیس قدیمی است.',
      correlationId: 'e'.repeat(32),
    });
  });
});
