import { describe, expect, it } from 'vitest';
import {
  connectionErrorMessage,
  isNetworkFailure,
  parseCustomerError,
} from './errorContract';

describe('parseCustomerError', () => {
  it('reads only the stable fields from a 4xx body', () => {
    const parsed = parseCustomerError(400, {
      detail: 'enrollment_invalid',
      title: 'فعال‌سازی حساب مدیر انجام نشد.',
      correlationId: 'ffffffffffffffffffffffffffffffff',
      isRetryable: false,
    });
    expect(parsed.code).toBe('enrollment_invalid');
    expect(parsed.isServerError).toBe(false);
    expect(parsed.correlationId).toBe('ffffffffffffffffffffffffffffffff');
    expect(parsed.isRetryable).toBe(false);
    expect(parsed.title).toBe('فعال‌سازی حساب مدیر انجام نشد.');
  });

  it('never surfaces free text as a machine code', () => {
    const parsed = parseCustomerError(400, { detail: 'SqlException: Login failed for user sa' });
    expect(parsed.code).toBeUndefined();
  });

  it('accepts the snake_case errorCode as a stable code', () => {
    const parsed = parseCustomerError(409, { errorCode: 'license_import_busy' });
    expect(parsed.code).toBe('license_import_busy');
  });

  it('ignores caller-controlled correlation ids', () => {
    const parsed = parseCustomerError(400, { correlationId: '../../etc/passwd' });
    expect(parsed.correlationId).toBeUndefined();
  });

  it('rejects a non-boolean retryable verdict', () => {
    const parsed = parseCustomerError(400, { isRetryable: 'yes' });
    expect(parsed.isRetryable).toBeUndefined();
  });

  it('reads only the stable code for 5xx and never the raw body', () => {
    const parsed = parseCustomerError(503, {
      detail: 'offline_revocation_unavailable',
      title: 'SqlException: Login failed for user sa',
      correlationId: 'ffffffffffffffffffffffffffffffff',
      isRetryable: true,
    });
    expect(parsed.isServerError).toBe(true);
    expect(parsed.code).toBe('offline_revocation_unavailable');
    expect(parsed.code).not.toContain('SqlException');
    expect(parsed.correlationId).toBeUndefined();
    expect(parsed.isRetryable).toBeUndefined();
    expect(parsed.title).toBeUndefined();
  });

  it('never reads the body of a 5xx when there is no stable code', () => {
    const parsed = parseCustomerError(500, { title: 'raw server text' });
    expect(parsed.isServerError).toBe(true);
    expect(parsed.code).toBeUndefined();
    expect(parsed.correlationId).toBeUndefined();
  });

  it('handles a missing or non-object body', () => {
    expect(parseCustomerError(400, undefined).code).toBeUndefined();
    expect(parseCustomerError(400, 'not json').code).toBeUndefined();
    expect(parseCustomerError(500, undefined).isServerError).toBe(true);
  });
});

describe('connection failure handling', () => {
  it('detects fetch failures as browser-level TypeErrors', () => {
    expect(isNetworkFailure(new TypeError('Failed to fetch'))).toBe(true);
    expect(isNetworkFailure(undefined)).toBe(true);
    expect(isNetworkFailure(new Error('real server error'))).toBe(false);
  });

  it('always renders a Persian connection message, never browser text', () => {
    expect(connectionErrorMessage(new TypeError('Failed to fetch'))).toBe('خطای ارتباط با سرور.');
    expect(connectionErrorMessage(undefined)).toBe('خطای ارتباط با سرور.');
  });

  it('keeps a deliberate Persian message from a thrown server error', () => {
    expect(connectionErrorMessage(new Error('فعال‌سازی حساب انجام نشد؛ خطای سمت سرور.')))
      .toBe('فعال‌سازی حساب انجام نشد؛ خطای سمت سرور.');
  });
});
