/**
 * Small same-origin helpers for the Vendor control-plane API (D-012): cookie session, a fresh
 * antiforgery token per mutation and stable error codes. No token or response body is persisted.
 */

export const GET_INIT: RequestInit = {
  credentials: 'same-origin',
  cache: 'no-store',
  headers: { Accept: 'application/json' },
};

export type ApiErrorBody = { error?: string; message?: string; [key: string]: unknown };

/** An API failure that carries only the HTTP status, the stable error code and the parsed body. */
export class VendorApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly body: ApiErrorBody;

  constructor(status: number, code: string, body: ApiErrorBody, message: string) {
    super(message);
    this.name = 'VendorApiError';
    this.status = status;
    this.code = code;
    this.body = body;
  }
}

/** Shared Persian messages for transport-level statuses; `null` means "use the caller's mapping". */
export function commonStatusMessage(status: number): string | null {
  if (status === 401) return 'نشست شما معتبر نیست یا پایان یافته است؛ دوباره وارد شوید.';
  if (status === 403) return 'حساب شما مجوز لازم برای این عملیات را ندارد.';
  if (status === 429) return 'تعداد درخواست‌ها زیاد است؛ کمی بعد دوباره تلاش کنید.';
  if (status === 503) return 'سامانه موقتاً در دسترس نیست؛ اگر پیام به‌روزرسانی دیتابیس بالای صفحه نمایش داده شده، ابتدا آن را انجام دهید.';
  if (status >= 500) return 'خطای داخلی سامانه رخ داد. جزئیات حساس نمایش داده نمی‌شود.';
  return null;
}

export async function readErrorBody(response: Response): Promise<ApiErrorBody> {
  try {
    const body = await response.json() as unknown;
    return body && typeof body === 'object' ? body as ApiErrorBody : {};
  } catch {
    // Keep the public error generic when the response is not JSON.
    return {};
  }
}

export function errorCodeOf(body: ApiErrorBody): string {
  return typeof body.error === 'string' ? body.error : typeof body.message === 'string' ? body.message : '';
}

export async function fetchAntiforgeryToken(): Promise<string> {
  const response = await fetch('/api/auth/antiforgery', { credentials: 'same-origin', cache: 'no-store' });
  if (!response.ok) {
    throw new VendorApiError(response.status, '', {}, commonStatusMessage(response.status) ?? 'دریافت توکن امنیتی ناموفق بود.');
  }
  const body = await response.json() as { requestToken?: string };
  if (!body.requestToken) throw new VendorApiError(0, 'missing_token', {}, 'توکن امنیتی در پاسخ سرور وجود ندارد.');
  return body.requestToken;
}

/**
 * Sends a JSON mutation with a fresh antiforgery token. `messageFor` maps a failed status/code to a
 * Persian message; the raw server text is never shown.
 */
export async function sendJson<T>(
  url: string,
  method: 'POST' | 'PUT',
  payload: unknown,
  messageFor: (status: number, code: string) => string,
): Promise<T> {
  const token = await fetchAntiforgeryToken();
  const response = await fetch(url, {
    method,
    credentials: 'same-origin',
    cache: 'no-store',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
    body: JSON.stringify(payload),
  });
  if (!response.ok) {
    const body = await readErrorBody(response);
    const code = errorCodeOf(body);
    throw new VendorApiError(response.status, code, body, messageFor(response.status, code));
  }
  try {
    return await response.json() as T;
  } catch {
    return {} as T;
  }
}

export async function getJson<T>(url: string, messageFor: (status: number, code: string) => string): Promise<T> {
  const response = await fetch(url, GET_INIT);
  if (!response.ok) {
    const body = await readErrorBody(response);
    const code = errorCodeOf(body);
    throw new VendorApiError(response.status, code, body, messageFor(response.status, code));
  }
  return await response.json() as T;
}

/** Reads `{ id, rowVersion }` from a mutation response without trusting anything else in it. */
export async function savedRecordFrom(response: Response): Promise<SavedRecord | undefined> {
  try {
    const body = await response.json() as { id?: unknown; rowVersion?: unknown };
    if (body && typeof body.id === 'string') {
      return { id: body.id, ...(typeof body.rowVersion === 'string' ? { rowVersion: body.rowVersion } : {}) };
    }
  } catch {
    // A successful response without a JSON body is still a success; the caller just has no id.
  }
  return undefined;
}

export type SavedRecord = { id: string; rowVersion?: string };

export type PageResponse<T> = {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
};

export function isPageResponse<T>(value: unknown): value is PageResponse<T> {
  const page = value as PageResponse<T> | null;
  return Boolean(page) && Array.isArray(page!.items) && typeof page!.totalCount === 'number';
}
