import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import App from './App';

type RecordedCall = { url: string; method: string; headers: Record<string, string>; body: unknown };

function jsonResponse(body: unknown, status = 200, headers: Record<string, string> = {}) {
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: { get: (name: string) => headers[name] ?? headers[name.toLowerCase()] ?? null },
    json: async () => body,
    text: async () => JSON.stringify(body),
  };
}

type Overrides = {
  me?: () => unknown;
  bootstrapStatus?: () => unknown;
  password?: () => unknown;
  status?: () => unknown;
  onPreLoginPost?: (path: string, body: Record<string, unknown>) => { status: number; body: unknown };
};

function installRouter(overrides: Overrides = {}) {
  const calls: RecordedCall[] = [];
  const mock = vi.fn(async (input: unknown, init?: RequestInit) => {
    const url = typeof input === 'string' ? input : String((input as { url?: string })?.url ?? '');
    const method = (init?.method ?? 'GET').toUpperCase();
    const headers: Record<string, string> = {};
    if (init?.headers) {
      for (const [key, value] of Object.entries(init.headers as Record<string, string>)) {
        headers[key] = String(value);
      }
    }
    let parsedBody: unknown = null;
    if (typeof init?.body === 'string' && init.body.length > 0) {
      try {
        parsedBody = JSON.parse(init.body);
      } catch {
        parsedBody = null;
      }
    }
    calls.push({ url, method, headers, body: parsedBody });

    if (url === '/api/auth/me' || url.startsWith('/api/auth/me?')) {
      return overrides.me ? overrides.me() : jsonResponse({ userMessage: 'احراز هویت نشده‌اید.' }, 401);
    }
    if (url === '/api/bootstrap/status') {
      return overrides.bootstrapStatus
        ? overrides.bootstrapStatus()
        : jsonResponse({ requiresBootstrap: false, canBootstrap: false });
    }
    if (url === '/api/auth/antiforgery') {
      return jsonResponse({ requestToken: 'auth-csrf-token' });
    }
    if (url === '/api/auth/password') {
      return overrides.password
        ? overrides.password()
        : jsonResponse({ userMessage: 'نام کاربری یا رمز عبور نادرست است.' }, 401);
    }
    if (url === '/api/system/database-recovery/antiforgery') {
      return jsonResponse({ requestToken: 'recovery-csrf-token' });
    }
    if (url === '/api/system/database-recovery/status') {
      return overrides.status
        ? overrides.status()
        : jsonResponse({ hasSavedConnection: false, hasSavedMigrationConnection: false, updatedAtUtc: null, readable: true, storeUnreadable: false, revision: 0 });
    }
    if (url.startsWith('/api/system/database-recovery/') && method === 'POST') {
      const path = url.slice('/api/system/database-recovery'.length);
      if (overrides.onPreLoginPost) {
        const result = overrides.onPreLoginPost(path, (parsedBody ?? {}) as Record<string, unknown>);
        return jsonResponse(result.body, result.status);
      }
      if (path === '/diagnose') {
        return jsonResponse({
          stages: [
            { stage: 'network', status: 'succeeded', code: 'network_ok', message: 'ارتباط شبکه با SQL Server برقرار است.' },
            { stage: 'authentication', status: 'failed', code: 'sql_login_failed', message: 'نام کاربری یا گذرواژهٔ SQL پذیرفته نشد.' },
            { stage: 'database_access', status: 'not_reached', code: 'stage_skipped', message: 'تا رفع خطای احراز هویت اجرا نمی‌شود.' },
            { stage: 'schema_permissions', status: 'not_reached', code: 'stage_skipped', message: 'پس از دسترسی به دیتابیس بررسی می‌شود.' },
          ],
          schema: null,
        });
      }
      if (path === '/connection/save') {
        return jsonResponse({ success: true, auditRecorded: true, localAuditRecorded: false, message: 'اتصال Runtime کم‌اختیار با موفقیت رمزنگاری و ذخیره شد.' });
      }
      if (path === '/migration-identity/prepare') {
        return jsonResponse({ success: true, message: 'هویت Migration فقط برای همین دیتابیس آماده شد.' });
      }
      if (path === '/migrations/apply') {
        return jsonResponse({ outcome: 'Applied', migrations: ['20261208000000_VendorV3SubjectEntitlements'], errorCode: null, auditRecorded: true, message: 'Migrationهای مجاز با موفقیت اعمال شدند.' });
      }
    }
    throw new Error(`Unexpected fetch in test: ${method} ${url}`);
  });
  vi.stubGlobal('fetch', mock);
  return { mock, calls };
}

function inputById(id: string): HTMLInputElement {
  const element = document.getElementById(id);
  if (!(element instanceof HTMLInputElement)) throw new Error(`Missing input #${id}`);
  return element;
}

function setValue(id: string, value: string) {
  fireEvent.change(inputById(id), { target: { value } });
}

function clickCheckbox(id: string) {
  fireEvent.click(inputById(id));
}

async function renderSignIn(options: Overrides = {}) {
  const router = installRouter(options);
  render(<App />);
  await screen.findByRole('button', { name: /ادامه و تأیید هویت/ });
  return router;
}

async function submitCredentials(user = 'admin', pass = 'secret-admin-password') {
  setValue('username', user);
  setValue('password', pass);
  const form = inputById('username').closest('form');
  if (!form) throw new Error('Sign-in form not found');
  fireEvent.submit(form);
}

const STRUCTURED_DB_FAILURE = {
  errorCode: 'database_authentication_failed',
  userMessage: 'اتصال به دیتابیس به علت عدم تأیید اطلاعات ورود ناموفق است.',
  suggestedAction: 'اطلاعات اتصال Runtime را از طریق بازیابی محلی بررسی کنید.',
  correlationId: 'corr-1026-body',
};

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  window.history.replaceState(null, '', '/');
});

describe('Database failure panel and DatabaseRecoveryWizard (Issue #1026)', () => {
  it('shows curated code, Persian message, action and correlationId on real DB sign-in failure and opens the lazy wizard on click', async () => {
    const { calls } = await renderSignIn({
      password: () => jsonResponse({ ...STRUCTURED_DB_FAILURE, detail: 'SQL Server raw message must never appear' }, 503, { 'X-Correlation-Id': 'corr-1026-header' }),
    });

    await submitCredentials();

    await waitFor(() => expect(screen.getByText(STRUCTURED_DB_FAILURE.userMessage)).toBeInTheDocument());
    expect(screen.getByText('database_authentication_failed')).toBeInTheDocument();
    expect(screen.getByText(STRUCTURED_DB_FAILURE.suggestedAction)).toBeInTheDocument();
    expect(screen.getByText('corr-1026-body')).toBeInTheDocument();
    expect(screen.queryByText(/SQL Server raw message/)).not.toBeInTheDocument();
    expect(screen.queryByText('database_authentication_failed', { selector: 'p' })).toBeNull();

    // Sign-in flow must not have fired any extra probes against recovery endpoints.
    expect(calls.some(call => call.url.startsWith('/api/system/database-recovery'))).toBe(false);

    const beforeOpen = calls.length;
    fireEvent.click(screen.getByRole('button', { name: 'باز کردن ویزارد بازیابی اتصال دیتابیس' }));

    expect(await screen.findByRole('heading', { level: 1, name: 'بازیابی اتصال دیتابیس' })).toBeInTheDocument();
    expect(await screen.findByText(/ارتباط شبکه با SQL Server|گام ۱ — عیب‌یابی چهارمرحله‌ای/)).toBeInTheDocument();

    await waitFor(() => {
      const opened = calls.slice(beforeOpen);
      expect(opened.map(call => call.url).sort()).toEqual([
        '/api/system/database-recovery/antiforgery',
        '/api/system/database-recovery/status',
      ]);
      expect(opened.every(call => call.method === 'GET')).toBe(true);
    });
  });

  it('falls back to X-Correlation-Id header when body has no correlationId', async () => {
    await renderSignIn({
      password: () =>
        jsonResponse(
          {
            errorCode: 'database_network_timeout',
            userMessage: 'ارتباط با دیتابیس در مهلت مقرر برقرار نشد.',
            suggestedAction: 'سرویس SQL Server را بررسی کنید.',
          },
          503,
          { 'X-Correlation-Id': 'hdr-correlation-77' },
        ),
    });
    await submitCredentials();
    await screen.findByText('ارتباط با دیتابیس در مهلت مقرر برقرار نشد.');
    expect(screen.getByText('hdr-correlation-77')).toBeInTheDocument();
  });

  it('surfaces initial /api/auth/me structured DB failure without extra mount fetches', async () => {
    const { calls } = await renderSignIn({
      me: () =>
        jsonResponse(
          {
            errorCode: 'schema_state_unavailable',
            userMessage: 'وضعیت ساختار دیتابیس قابل خواندن نیست.',
            suggestedAction: 'از بازیابی محلی استفاده کنید.',
            correlationId: 'boot-me-corr',
          },
          503,
        ),
    });

    expect(await screen.findByText('وضعیت ساختار دیتابیس قابل خواندن نیست.')).toBeInTheDocument();
    expect(screen.getByText('schema_state_unavailable')).toBeInTheDocument();
    expect(calls.map(call => call.url).sort()).toEqual(['/api/auth/me', '/api/bootstrap/status']);
  });

  it('surfaces initial /api/bootstrap/status structured migration failure without extra fetches', async () => {
    const { calls } = await renderSignIn({
      bootstrapStatus: () =>
        jsonResponse(
          {
            code: 'migration_apply_failed',
            userMessage: 'اجرای به‌روزرسانی دیتابیس متوقف شده است.',
            suggestedAction: 'Migrationها را از مسیر بازیابی یا DBA بررسی کنید.',
          },
          503,
        ),
    });

    expect(await screen.findByText('اجرای به‌روزرسانی دیتابیس متوقف شده است.')).toBeInTheDocument();
    expect(screen.getByText('migration_apply_failed')).toBeInTheDocument();
    expect(calls.map(call => call.url).sort()).toEqual(['/api/auth/me', '/api/bootstrap/status']);
  });

  it('keeps legacy schema_update_required and schema_review_required InlineAlert behavior without showing codes', async () => {
    await renderSignIn({
      password: () =>
        jsonResponse(
          { error: 'schema_update_required', message: 'دیتابیس نیاز به به‌روزرسانی دارد.' },
          503,
        ),
    });
    await submitCredentials();

    await screen.findByText('دیتابیس آماده نیست');
    expect(screen.getByText('دیتابیس نیاز به به‌روزرسانی دارد.')).toBeInTheDocument();
    expect(screen.queryByText('schema_update_required')).toBeNull();
    expect(screen.queryByRole('button', { name: 'باز کردن ویزارد بازیابی اتصال دیتابیس' })).toBeNull();
  });

  it('keeps 12-key schema_review_required contract on legacy alert without rendering code', async () => {
    await renderSignIn({
      password: () =>
        jsonResponse(
          {
            title: 'ساختار دیتابیس نیاز به بازبینی دارد.',
            status: 503,
            detail: 'schema_review_required',
            errorCode: 'schema_review_required',
            category: 'SchemaMigration',
            severity: 'Critical',
            userMessage: 'یک یا چند Migration نیاز به بازبینی دستی مدیر دیتابیس دارد.',
            suggestedAction: 'با مدیر دیتابیس هماهنگ کنید.',
            correlationId: 'corr-review-1',
            isRetryable: false,
            timestamp: '2026-12-20T00:00:00Z',
            source: 'Vendor',
          },
          503,
        ),
    });
    await submitCredentials();

    await screen.findByText('دیتابیس آماده نیست');
    expect(screen.getByText('یک یا چند Migration نیاز به بازبینی دستی مدیر دیتابیس دارد.')).toBeInTheDocument();
    expect(screen.queryByText('schema_review_required')).toBeNull();
    expect(screen.queryByRole('button', { name: 'باز کردن ویزارد بازیابی اتصال دیتابیس' })).toBeNull();
  });

  it('enforces explicit confirmations, never stores passwords in browser storage and posts exact camelCase payloads', async () => {
    const storageSpy = vi.spyOn(Storage.prototype, 'setItem');
    const dbPass = 'DbRuntimePassword_1026!';
    const dbaPass = 'TempDbaPassword_1026!';
    const seenPosts: Array<{ path: string; body: Record<string, unknown>; headers: Record<string, string> }> = [];

    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      onPreLoginPost: (path, body) => {
        seenPosts.push({ path, body, headers: {} });
        if (path === '/diagnose') {
          return {
            status: 200,
            body: {
              stages: [
                { stage: 'network', status: 'succeeded', code: 'network_ok', message: 'شبکه سالم است.' },
                { stage: 'authentication', status: 'succeeded', code: 'auth_ok', message: 'احراز هویت SQL موفق بود.' },
                { stage: 'database_access', status: 'succeeded', code: 'db_ok', message: 'دسترسی به دیتابیس هدف تأیید شد.' },
                { stage: 'schema_permissions', status: 'failed', code: 'ddl_denied', message: 'حساب کم‌اختیار اجازهٔ DDL ندارد اما برای Runtime کافی است.', ddlCapable: false },
              ],
              schema: { state: 'UpdateRequired', appliedCount: 12, pendingCount: 2, reviewRequiredCount: 0 },
            },
          };
        }
        if (path === '/connection/save') {
          return { status: 200, body: { success: true, auditRecorded: false, localAuditRecorded: true, message: 'اتصال ذخیره شد و گزارش محلی در فایل .audit ثبت گردید.' } };
        }
        if (path === '/migration-identity/prepare') {
          return { status: 200, body: { success: true, message: 'هویت Migration آماده شد.' } };
        }
        if (path === '/migrations/apply') {
          return { status: 200, body: { outcome: 'Applied', migrations: ['m1', 'm2'], errorCode: null, auditRecorded: true, message: 'Migrationها اعمال شدند.' } };
        }
        return { status: 404, body: { userMessage: 'مسیر ناشناخته' } };
      },
    });

    await submitCredentials();
    fireEvent.click(await screen.findByRole('button', { name: 'باز کردن ویزارد بازیابی اتصال دیتابیس' }));
    await screen.findByRole('heading', { level: 1, name: 'بازیابی اتصال دیتابیس' });
    await waitFor(() => expect(screen.queryByText(/در حال باز کردن ویزارد/)).toBeNull());
    await new Promise(resolve => setTimeout(resolve, 20));

    // Step 1: challenge + connection diagnosis
    setValue('recovery-challenge', 'challenge-from-console-123');
    setValue('diag-server', 'localhost');
    setValue('diag-database', 'FaranouVendor');
    setValue('diag-username', 'vendor_rt');
    setValue('diag-password', dbPass);

    fireEvent.click(screen.getByRole('button', { name: 'اجرای عیب‌یابی چهارمرحله‌ای' }));
    await screen.findByText('شبکه سالم است.');
    expect(screen.getByText('حساب کم‌اختیار اجازهٔ DDL ندارد اما برای Runtime کافی است.')).toBeInTheDocument();
    expect(screen.getAllByText('موفق')).toHaveLength(3);
    expect(screen.getByText('ناموفق')).toBeInTheDocument();

    expect(seenPosts[0]?.path).toBe('/diagnose');
    expect(Object.keys(seenPosts[0]!.body).sort()).toEqual(['authMode', 'database', 'password', 'runtimeUserName', 'server', 'userName']);
    expect(seenPosts[0]?.body).toMatchObject({
      server: 'localhost',
      database: 'FaranouVendor',
      authMode: 'sql',
      userName: 'vendor_rt',
      password: dbPass,
    });

    // Step 2: disabled without checkbox, then sends confirmSave
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: ثبت اتصال Runtime' }));
    const saveButton = screen.getByRole('button', { name: 'ذخیرهٔ اتصال Runtime' });
    expect(saveButton).toBeDisabled();
    clickCheckbox('confirm-save-runtime');
    expect(saveButton).toBeEnabled();
    fireEvent.click(saveButton);
    await screen.findByText(/اتصال ذخیره شد و گزارش محلی/);
    expect(seenPosts[1]?.path).toBe('/connection/save');
    expect(Object.keys(seenPosts[1]!.body).sort()).toEqual(['authMode', 'confirmSave', 'database', 'password', 'replaceUnreadableStore', 'server', 'userName']);
    expect(seenPosts[1]?.body.confirmSave).toBe(true);

    // Step 3: disabled without checkbox
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    const prepButton = screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' });
    expect(prepButton).toBeDisabled();
    setValue('prep-setup-user', 'dba_admin');
    setValue('prep-setup-password', dbaPass);
    setValue('prep-migration-user', 'vendor_migrator');
    clickCheckbox('confirm-prepare-migration');
    expect(prepButton).toBeEnabled();
    fireEvent.click(prepButton);
    await screen.findByText('هویت Migration آماده شد.');
    expect(seenPosts[2]?.path).toBe('/migration-identity/prepare');
    expect(seenPosts[2]?.body).toMatchObject({
      server: 'localhost',
      database: 'FaranouVendor',
      setupUserName: 'dba_admin',
      setupPassword: dbaPass,
      useWindowsSetupAuth: false,
      migrationUserName: 'vendor_migrator',
      confirmPrepareMigrationIdentity: true,
    });

    // Step 4: disabled without checkbox (backup checkbox optional client-side; server enforces Mode=Confirm), posts explicit revision
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));
    const applyButton = screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' });
    expect(applyButton).toBeDisabled();
    clickCheckbox('confirm-apply-migrations');
    clickCheckbox('confirm-backup-migrations');
    expect(applyButton).toBeEnabled();
    fireEvent.click(applyButton);
    await screen.findByText('Migrationها اعمال شدند.');
    expect(seenPosts[3]?.path).toBe('/migrations/apply');
    expect(seenPosts[3]?.body).toEqual({ confirmApplyMigrations: true, backupAcknowledged: true, expectedRevision: 0 });

    // All POSTs carried CSRF + console challenge headers; none carried a URL link.
    expect(seenPosts.length).toBe(4);
    const rawFetchCalls = (globalThis.fetch as unknown as { mock: { calls: unknown[][] } }).mock.calls;
    for (const call of rawFetchCalls) {
      const url = String(call[0]);
      if (url.startsWith('/api/system/database-recovery/') && (call[1] as RequestInit | undefined)?.method === 'POST') {
        const headers = (call[1] as RequestInit).headers as Record<string, string>;
        expect(headers['X-CSRF-TOKEN']).toBe('recovery-csrf-token');
        expect(headers['X-Faranou-Setup-Challenge']).toBe('challenge-from-console-123');
      }
    }

    for (const stored of [window.localStorage, window.sessionStorage]) {
      const values = Object.keys(stored).map(key => `${key}=${stored.getItem(key) ?? ''}`).join('\n');
      expect(values).not.toContain(dbPass);
      expect(values).not.toContain(dbaPass);
      expect(values).not.toContain('challenge-from-console-123');
    }
    const storedValues = storageSpy.mock.calls.map(args => `${args[0]}=${args[1]}`).join('\n');
    expect(storedValues).not.toContain(dbPass);
    expect(storedValues).not.toContain(dbaPass);
    expect(storedValues).not.toContain('challenge-from-console-123');

    expect(document.querySelectorAll('a[href]')).toHaveLength(0);
    expect(document.body.textContent).not.toContain(dbPass);
    expect(document.body.textContent).not.toContain(dbaPass);
  });


  it('preserves initial session-check database failure when bootstrap status rejects (thread [7])', async () => {
    await renderSignIn({
      me: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      bootstrapStatus: () => {
        throw new Error('Simulated bootstrap transport failure');
      },
    });

    expect(await screen.findByText(STRUCTURED_DB_FAILURE.userMessage)).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'باز کردن ویزارد بازیابی اتصال دیتابیس' })).toBeInTheDocument();
  });

  it('clears dbFailure when passkey login starts and shows passkey alertInfo instead of stale DB panel (thread [8])', async () => {
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
    });
    await submitCredentials();
    await screen.findByText('دیتابیس یا اتصال آن آماده نیست');

    fireEvent.click(screen.getByRole('button', { name: /ورود با کلید عبور/ }));

    expect(await screen.findByText('ورود با کلید عبور انجام نشد')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText('دیتابیس یا اتصال آن آماده نیست')).toBeNull());
    expect(screen.queryByRole('button', { name: 'باز کردن ویزارد بازیابی اتصال دیتابیس' })).toBeNull();
  });

  it('clears previous diagnosis at start of retest and when server/database/credentials change (thread [9])', async () => {
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      onPreLoginPost: (path) => {
        if (path === '/diagnose') {
          return {
            status: 200,
            body: {
              stages: [
                { stage: 'network', status: 'succeeded', code: 'network_ok', message: 'نشان-نتیجه-تشخیص-فقط-برای-مقصد-اول' },
                { stage: 'authentication', status: 'failed', code: 'sql_login_failed', message: 'ورود ناموفق' },
                { stage: 'database_access', status: 'not_reached', code: 'stage_skipped', message: '—' },
                { stage: 'schema_permissions', status: 'not_reached', code: 'stage_skipped', message: '—' },
              ],
              schema: null,
            },
          };
        }
        return { status: 400, body: { userMessage: 'ندارد' } };
      },
    });

    await submitCredentials();
    fireEvent.click(await screen.findByRole('button', { name: 'باز کردن ویزارد بازیابی اتصال دیتابیس' }));
    await screen.findByRole('heading', { level: 1, name: 'بازیابی اتصال دیتابیس' });

    setValue('diag-database', 'FirstVendorDb');
    fireEvent.click(screen.getByRole('button', { name: 'اجرای عیب‌یابی چهارمرحله‌ای' }));
    await screen.findByText('نشان-نتیجه-تشخیص-فقط-برای-مقصد-اول');

    // Editing server invalidates the diagnosis results immediately.
    setValue('diag-server', 'localhost');
    setValue('diag-server', '127.0.0.1');
    expect(screen.queryByText('نشان-نتیجه-تشخیص-فقط-برای-مقصد-اول')).toBeNull();

    // Rerun, then change credentials -> old results disappear too.
    fireEvent.click(screen.getByRole('button', { name: 'اجرای عیب‌یابی چهارمرحله‌ای' }));
    await screen.findByText('نشان-نتیجه-تشخیص-فقط-برای-مقصد-اول');
    setValue('diag-username', 'another_user');
    expect(screen.queryByText('نشان-نتیجه-تشخیص-فقط-برای-مقصد-اول')).toBeNull();
  });

  it('reloads /status after runtime save and syncs both saved flags (thread [10])', async () => {
    let statusState = {
      hasSavedConnection: false,
      hasSavedMigrationConnection: true, // Existing migration for DB-A initially
      updatedAtUtc: null as string | null,
      readable: true,
      storeUnreadable: false,
      revision: 1,
    };
    let statusGets = 0;
    const { calls } = await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse(statusState),
      onPreLoginPost: (path) => {
        if (path === '/connection/save') {
          // Saving Runtime for a different DB-B removed old migration in store; /status reflects that truth.
          statusState = { ...statusState, hasSavedConnection: true, hasSavedMigrationConnection: false, revision: 2 };
          return { status: 200, body: { success: true, auditRecorded: true, localAuditRecorded: false, message: 'اتصال Runtime ذخیره شد.' } };
        }
        return { status: 404, body: { userMessage: 'ندارد' } };
      },
    });

    await submitCredentials();
    fireEvent.click(await screen.findByRole('button', { name: 'باز کردن ویزارد بازیابی اتصال دیتابیس' }));
    await screen.findByRole('heading', { level: 1, name: 'بازیابی اتصال دیتابیس' });
    await waitFor(() => expect(calls.filter(c => c.url.includes('/api/system/database-recovery/status')).length).toBe(1));

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: ثبت اتصال Runtime' }));
    clickCheckbox('confirm-save-runtime');
    fireEvent.click(screen.getByRole('button', { name: 'ذخیرهٔ اتصال Runtime' }));
    await screen.findByText('اتصال Runtime ذخیره شد.');

    await waitFor(() => {
      expect(calls.filter(c => c.url.includes('/api/system/database-recovery/status')).length).toBeGreaterThanOrEqual(2);
      statusGets = calls.filter(c => c.url.includes('/api/system/database-recovery/status')).length;
    });
    expect(statusGets).toBeGreaterThanOrEqual(2);

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));
    const summary = await screen.findByTestId('saved-status-summary');
    expect(summary.textContent).toContain('اتصال Runtime ذخیره شده');
    expect(summary.textContent).toContain('اتصال Migration ذخیره نشده است');
  });

  it('offers quarantine replacement only when storeUnreadable and gates save on its confirmation (thread [5] UI)', async () => {
    const seenSaves: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: false,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: false,
        storeUnreadable: true,
        revision: 0,
      }),
      onPreLoginPost: (path, body) => {
        if (path === '/connection/save') {
          seenSaves.push(body);
          return { status: 200, body: { success: true, auditRecorded: false, localAuditRecorded: true, message: 'قرنطینه و ذخیره انجام شد.' } };
        }
        return { status: 400, body: { userMessage: 'ندارد' } };
      },
    });

    await submitCredentials();
    fireEvent.click(await screen.findByRole('button', { name: 'باز کردن ویزارد بازیابی اتصال دیتابیس' }));
    await screen.findByRole('heading', { level: 1, name: 'بازیابی اتصال دیتابیس' });
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: ثبت اتصال Runtime' }));
    await waitFor(() => expect(document.getElementById('confirm-replace-unreadable')).not.toBeNull());
    const saveBtn = screen.getByRole('button', { name: 'ذخیرهٔ اتصال Runtime' });
    clickCheckbox('confirm-save-runtime');
    // Even with confirmSave checked, unreadable store requires the extra explicit quarantine checkbox on UI too.
    expect(saveBtn).toBeDisabled();
    clickCheckbox('confirm-replace-unreadable');
    expect(saveBtn).toBeEnabled();
    fireEvent.click(saveBtn);
    await screen.findByText('قرنطینه و ذخیره انجام شد.');
    expect(seenSaves).toHaveLength(1);
    expect(seenSaves[0]).toMatchObject({ confirmSave: true, replaceUnreadableStore: true });
  });
});
