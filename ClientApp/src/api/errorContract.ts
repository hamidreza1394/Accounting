/**
 * The single frontend error contract for the customer (pre-sign-in / first-activation) pages.
 *
 * The backend emits a stable RFC 9457-style body ({ title, detail, errorCode, userMessage,
 * suggestedAction, correlationId, isRetryable, ... }). This module is the one place that reads
 * that body safely. Fixed rules:
 *  - 5xx bodies never surface raw text: the caller shows the page's static Persian message, and
 *    the stable code (`detail`/`errorCode`, snake_case only) may be read for Persian mapping —
 *    raw titles, `error` text or free text are never rendered for 5xx.
 *  - 4xx bodies surface only the stable fields: the snake_case code (never free text), the
 *    server-generated 32-hex correlation id (support reference), the retryable flag, and the
 *    Persian `userMessage`/`title` (safe catalog text) used as a fallback once the page's own
 *    code map has been consulted.
 *  - A fetch that fails before the server answered (network) is always a Persian connection
 *    message, never browser error text.
 *  - Nothing in this module authenticates, authorizes or makes any security decision.
 */

const STABLE_CODE_PATTERN = /^[a-z][a-z0-9_]{2,63}$/;
const CORRELATION_ID_PATTERN = /^[0-9a-f]{32}$/i;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function nonEmptyString(value: unknown): string | undefined {
  return typeof value === 'string' && value.trim() !== '' ? value.trim() : undefined;
}

function stableCode(record: Record<string, unknown>): string | undefined {
  for (const key of ['detail', 'errorCode'] as const) {
    const value = record[key];
    if (typeof value === 'string' && STABLE_CODE_PATTERN.test(value)) return value;
  }
  return undefined;
}

export interface ParsedCustomerError {
  /** HTTP status of the failed answer. */
  status: number;
  /** True for server errors (5xx): only the stable code is rendered, never raw body text. */
  isServerError: boolean;
  /** Stable snake_case code (`detail` or `errorCode`); undefined when absent or malformed. */
  code: string | undefined;
  /** Server-generated 32-hex correlation id, 4xx only; never caller-controlled. */
  correlationId: string | undefined;
  /** Server's retryable verdict, 4xx only; undefined when absent or not boolean. */
  isRetryable: boolean | undefined;
  /** Safe Persian text from the body (`userMessage` or `title`), 4xx only. */
  title: string | undefined;
}

/**
 * Reads the safe fields of a failed answer. Both 4xx and 5xx expose the stable code (pages map
 * it to Persian guidance); only 4xx exposes the correlation id, retryable flag and Persian body
 * title — those are neither raw nor internal, but they are not shown for 5xx either.
 */
export function parseCustomerError(status: number, body: unknown): ParsedCustomerError {
  const record = isRecord(body) ? body : undefined;
  const isServerError = status >= 500;
  const code = record ? stableCode(record) : undefined;

  if (isServerError) {
    return { status, isServerError, code, correlationId: undefined, isRetryable: undefined, title: undefined };
  }

  const correlationId = nonEmptyString(record?.['correlationId']);
  const retryable = record?.['isRetryable'];

  return {
    status,
    isServerError: false,
    code,
    correlationId: correlationId && CORRELATION_ID_PATTERN.test(correlationId) ? correlationId : undefined,
    isRetryable: typeof retryable === 'boolean' ? retryable : undefined,
    title: nonEmptyString(record?.['userMessage']) ?? nonEmptyString(record?.['title']),
  };
}

/** Whether the failure happened before the server answered (network/connection problem). */
export function isNetworkFailure(reason: unknown): boolean {
  return reason instanceof TypeError || !(reason instanceof Error);
}

/** The Persian connection message for a failed fetch; never the browser error text. */
export function connectionErrorMessage(reason: unknown, fallback = 'خطای ارتباط با سرور.'): string {
  return isNetworkFailure(reason) ? fallback : reason instanceof Error ? reason.message : fallback;
}
