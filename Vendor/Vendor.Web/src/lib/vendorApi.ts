/**
 * Small same-origin helpers for the Vendor control-plane API (D-012): cookie session, a fresh
 * antiforgery token per mutation and stable error codes. No token or response body is persisted.
 *
 * Error contract (Phase 5): the server answers unexpected failures with an RFC 9457-style body
 * (title/detail/errorCode/userMessage/suggestedAction/correlationId/isRetryable/timestamp/source).
 * Only safe, deliberately-curated fields are read here:
 *  - 5xx never renders raw server text: the inline page map is consulted first, and the contract
 *    body's own curated `userMessage` is used only when the page map returned nothing specific.
 *  - 4xx: the inline page map always wins (the page knows its own context); the contract body's
 *    safe fields (code, Persian userMessage, correlationId) are exposed for the page.
 * Never conflate network/database/auth/permission failures with a generic internal error: the
 * curated server fields are the honest Persian text, never a browser error string.
 */

export const GET_INIT: RequestInit = {
  credentials: 'same-origin',
  cache: 'no-store',
  headers: { Accept: 'application/json' },
};

export type ApiErrorBody = { error?: string; message?: string; errorCode?: string; userMessage?: string; title?: string; correlationId?: string; isRetryable?: boolean; suggestedAction?: string; [key: string]: unknown };

/** An API failure that carries only the HTTP status, the stable error code and the parsed body. */
export class VendorApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly body: ApiErrorBody;
  /** Server-generated 32-hex correlation id of the failure response, when present. */
  readonly correlationId: string | null;

  constructor(status: number, code: string, body: ApiErrorBody, message: string, correlationId?: string | null) {
    super(message);
    this.name = 'VendorApiError';
    this.status = status;
    this.code = code;
    this.body = body;
    this.correlationId = correlationId ?? null;
  }
}

const CORRELATION_ID_PATTERN = /^[0-9a-f]{32}$/i;

/** A server-generated 32-hex correlation id from a contract body, or null. */
export function correlationIdOf(body: ApiErrorBody | null | undefined): string | null {
  const id = body?.correlationId;
  return typeof id === 'string' && CORRELATION_ID_PATTERN.test(id) ? id : null;
}

/**
 * The stable, safe Persian message of a contract body (`userMessage`, then `title`, then the
 * Persian `message` of a catalog-style legacy body). Never the raw `error`/`code`.
 * Returns '' when absent.
 */
export function userMessageOf(body: ApiErrorBody | null | undefined): string {
  if (!body) return '';
  for (const key of ['userMessage', 'title', 'message'] as const) {
    const value = body[key];
    if (typeof value === 'string' && value.trim() !== '') return value;
  }
  // A legacy body that carries the Persian message inside `error` (as the auth-recovery
  // endpoints do) is only read when the value is plain text, never a stable code: a code is
  // snake_case by construction and must never be rendered as a message.
  const legacy = body.error;
  if (typeof legacy === 'string' && /^[a-z][a-z0-9_]{2,63}$/.test(legacy) === false && legacy.trim() !== '') {
    return legacy;
  }
  return '';
}

/** The stable snake_case code of the failed answer (`errorCode`, then legacy `error`). */
export function errorCodeOf(body: ApiErrorBody): string {
  if (typeof body.errorCode === 'string' && body.errorCode) return body.errorCode;
  if (typeof body.error === 'string') return body.error;
  if (typeof body.message === 'string') return body.message;
  return '';
}

/** Server codes that mean "the digital signer is not ready" (never a database problem). */
const SIGNING_UNAVAILABLE_CODES: ReadonlySet<string> = new Set([
  'license_issuance_unavailable',
  'license_amendment_issuance_unavailable',
  'provisioning_signing_unavailable',
  'signing_provider_unavailable',
  'offline_revocation_signing_unavailable',
  'operational_command_signing_unavailable',
  'operational_command_signing_trust_unavailable',
]);

export const SIGNING_UNAVAILABLE_MESSAGE =
  'امضای دیجیتال در سرور Vendor آماده نیست و عملیات انجام نشد. وضعیت امضا را در /health/signing و علت را در لاگ سرور Vendor بررسی کنید.';

/** Server codes that mean "the key of an existing signature is not in the Vendor trust list". */
const SIGNING_KEY_UNTRUSTED_CODES: ReadonlySet<string> = new Set([
  'amendment_signing_key_untrusted',
  'license_envelope_signing_key_untrusted',
  'provisioning_license_signing_key_untrusted',
  'activation_bundle_license_key_untrusted',
  'activation_bundle_package_key_untrusted',
  'activation_bundle_revocation_key_untrusted',
]);

export const SIGNING_KEY_UNTRUSTED_MESSAGE =
  'کلید امضای این سند در فهرست کلیدهای معتبر سرور Vendor نیست و عملیات انجام نشد. کلید عمومی آن را در تنظیمات Trust بررسی کنید.';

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
 * Persian message; for server errors the curated server message (never raw text) wins when present.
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
    const correlationId = correlationIdOf(body);
    const mapped = messageFor(response.status, code);
    // For server errors the curated body text (network/database/schema/…) is more honest than a
    // generic internal error; the page map still wins for detailed 4xx business contexts.
    const message = mappedFor(response.status, body, mapped);
    throw new VendorApiError(response.status, code, body, message, correlationId);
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
    const correlationId = correlationIdOf(body);
    const mapped = messageFor(response.status, code);
    const message = mappedFor(response.status, body, mapped);
    throw new VendorApiError(response.status, code, body, message, correlationId);
  }
  return await response.json() as T;
}

/**
 * Picks the Persian message for a failed answer. The page map wins for 4xx (it knows its own
 * context); for server errors the curated server message wins when present, so a database or
 * schema outage is never flattened into a generic internal error.
 */
function mappedFor(status: number, body: ApiErrorBody, mapped: string): string {
  // A signer outage is not a database outage: say exactly what failed and what to do.
  if (status === 503 && SIGNING_UNAVAILABLE_CODES.has(errorCodeOf(body))) return SIGNING_UNAVAILABLE_MESSAGE;
  if (status === 503 && SIGNING_KEY_UNTRUSTED_CODES.has(errorCodeOf(body))) return SIGNING_KEY_UNTRUSTED_MESSAGE;
  if (status >= 500) {
    const bodyMessage = userMessageOf(body);
    if (bodyMessage) return bodyMessage;
  }
  return mapped;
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
