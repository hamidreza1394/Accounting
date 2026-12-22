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
  onPreLoginPostResponse?: (path: string, body: Record<string, unknown>) => unknown;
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
      if (overrides.onPreLoginPostResponse) {
        const custom = overrides.onPreLoginPostResponse(path, (parsedBody ?? {}) as Record<string, unknown>);
        if (custom !== undefined) {
          return custom;
        }
      }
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
  function defaultDiagnoseBody(marker: string) {
    return {
      stages: [
        { stage: 'network', status: 'succeeded', code: 'network_ok', message: marker },
        { stage: 'authentication', status: 'succeeded', code: 'auth_ok', message: 'احراز هویت SQL موفق بود.' },
        { stage: 'database_access', status: 'succeeded', code: 'db_ok', message: 'دسترسی به دیتابیس تأیید شد.' },
        { stage: 'schema_permissions', status: 'succeeded', code: 'schema_ok', message: 'بررسی مجوزها انجام شد.', ddlCapable: false },
      ],
      schema: { state: 'Current', appliedCount: 10, pendingCount: 0, reviewRequiredCount: 0 },
    };
  }

  async function openRecoveryWizard() {
    await submitCredentials();
    fireEvent.click(await screen.findByRole('button', { name: 'باز کردن ویزارد بازیابی اتصال دیتابیس' }));
    await screen.findByRole('heading', { level: 1, name: 'بازیابی اتصال دیتابیس' });
    await waitFor(() => expect(screen.queryByText(/در حال باز کردن ویزارد/)).toBeNull());
    await new Promise(resolve => setTimeout(resolve, 20));
  }

  async function diagnoseTarget(targetServer: string, targetDb: string) {
    const diagsBefore = recoveryPostCount('/diagnose');
    setValue('diag-server', targetServer);
    setValue('diag-database', targetDb);
    setValue('diag-username', 'vendor_rt');
    fireEvent.click(screen.getByRole('button', { name: 'اجرای عیب‌یابی چهارمرحله‌ای' }));
    await waitFor(() => expect(recoveryPostCount('/diagnose')).toBe(diagsBefore + 1));
    await waitFor(() => expect(screen.getByRole('button', { name: 'اجرای عیب‌یابی چهارمرحله‌ای' })).toBeEnabled());
  }

  function ensureChecked(id: string) {
    if (!inputById(id).checked) clickCheckbox(id);
  }

  function recoveryPostCount(path: string) {
    const calls = (globalThis.fetch as unknown as { mock: { calls: unknown[][] } }).mock.calls;
    return calls.filter(c => String(c[0]) === `/api/system/database-recovery${path}` && (c[1] as RequestInit | undefined)?.method === 'POST').length;
  }

  async function saveRuntimeAndExpect(message: string) {
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: ثبت اتصال Runtime' }));
    ensureChecked('confirm-save-runtime');
    const savesBefore = recoveryPostCount('/connection/save');
    fireEvent.click(screen.getByRole('button', { name: 'ذخیرهٔ اتصال Runtime' }));
    await waitFor(() => expect(recoveryPostCount('/connection/save')).toBe(savesBefore + 1));
    await screen.findByText(message);
    await waitFor(() => expect(screen.getByRole('button', { name: 'ذخیرهٔ اتصال Runtime' })).toBeEnabled());
  }

  async function diagnoseAndSave(targetServer: string, targetDb: string, expectedSaveMessage: string) {
    await diagnoseTarget(targetServer, targetDb);
    await saveRuntimeAndExpect(expectedSaveMessage);
    await waitFor(() => expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'true'));
  }

  async function prepareOnce(expectedPrepareMessage: string) {
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    const prepButton = screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' });
    expect(prepButton).toBeEnabled();
    const prepsBefore = recoveryPostCount('/migration-identity/prepare');
    fireEvent.click(prepButton);
    await waitFor(() => expect(recoveryPostCount('/migration-identity/prepare')).toBe(prepsBefore + 1));
    await screen.findByText(expectedPrepareMessage);
    await waitFor(() => expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'true'));
  }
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
    let mockRevision = 0;

    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: mockRevision >= 1,
        hasSavedMigrationConnection: mockRevision >= 2,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: mockRevision,
      }),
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
          mockRevision = 1;
          return { status: 200, body: { success: true, auditRecorded: false, localAuditRecorded: true, message: 'اتصال ذخیره شد و گزارش محلی در فایل .audit ثبت گردید.', revision: mockRevision } };
        }
        if (path === '/migration-identity/prepare') {
          mockRevision = 2;
          return { status: 200, body: { success: true, message: 'هویت Migration آماده شد.', revision: mockRevision } };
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
      expectedRevision: 1,
    });

    expect(seenPosts[2]?.body.expectedRevision).toBe(1);

    // Step 4: disabled without checkbox (backup checkbox optional client-side; server enforces Mode=Confirm), posts NEW committed revision + matching target
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));
    const applyButton = screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' });
    expect(applyButton).toBeDisabled();
    clickCheckbox('confirm-apply-migrations');
    clickCheckbox('confirm-backup-migrations');
    expect(applyButton).toBeEnabled();
    fireEvent.click(applyButton);
    await screen.findByText('Migrationها اعمال شدند.');
    expect(seenPosts[3]?.path).toBe('/migrations/apply');
    expect(seenPosts[3]?.body).toEqual({
      server: 'localhost',
      database: 'FaranouVendor',
      confirmApplyMigrations: true,
      backupAcknowledged: true,
      expectedRevision: 2,
    });
    expect(seenPosts[3]?.body.expectedRevision).not.toBe(0);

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
          return { status: 200, body: { success: true, auditRecorded: true, localAuditRecorded: false, message: 'اتصال Runtime ذخیره شد.', revision: 2 } };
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

  it('never binds the store revision from /status to uncommitted inputs for another target even after Diagnose (B)', async () => {
    const prepPosts: Record<string, unknown>[] = [];
    const applyPosts: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: true,
        hasSavedMigrationConnection: true,
        updatedAtUtc: '2026-12-20T10:00:00Z',
        readable: true,
        storeUnreadable: false,
        revision: 7,
      }),
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') {
          return { status: 200, body: defaultDiagnoseBody('تشخیص مقصد A برای آزمون') };
        }
        if (path === '/migration-identity/prepare') {
          prepPosts.push(body);
          return { status: 200, body: { success: true, message: 'نباید اجرا شود', revision: 8 } };
        }
        if (path === '/migrations/apply') {
          applyPosts.push(body);
          return { status: 200, body: { outcome: 'Applied', migrations: [], errorCode: null, auditRecorded: true, message: 'نباید اجرا شود' } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });
    await openRecoveryWizard();

    await diagnoseTarget('sql-target-a.example', 'VendorA');
    await screen.findByText('تشخیص مقصد A برای آزمون');
    await waitFor(() => expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false'));

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: ثبت اتصال Runtime' }));
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    const prepButton = screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' });
    expect(prepButton).toBeDisabled();
    fireEvent.click(prepButton);
    expect(prepPosts).toHaveLength(0);

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));
    ensureChecked('confirm-apply-migrations');
    const applyButton = screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' });
    expect(applyButton).toBeDisabled();
    fireEvent.click(applyButton);
    expect(applyPosts).toHaveLength(0);
  });

  it('invalidates diagnosis, snapshot and prior confirmations when Server or Database changes after review (B)', async () => {
    let storeRevision = 0;
    const prepPosts: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: storeRevision >= 1,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('نشان-عیب‌یابی-مقصد-الف') };
        if (path === '/connection/save') {
          storeRevision += 1;
          return { status: 200, body: { success: true, auditRecorded: true, localAuditRecorded: true, message: 'ذخیرهٔ مقصد الف انجام شد.', revision: storeRevision } };
        }
        if (path === '/migration-identity/prepare') {
          prepPosts.push(body);
          return { status: 200, body: { success: true, message: 'نباید آماده شود', revision: storeRevision } };
        }
        return { status: 400, body: { userMessage: 'ندارد' } };
      },
    });
    await openRecoveryWizard();

    setValue('diag-server', 'sql-a.example');
    setValue('diag-database', 'DbA');
    setValue('diag-username', 'rt_user');
    fireEvent.click(screen.getByRole('button', { name: 'اجرای عیب‌یابی چهارمرحله‌ای' }));
    await screen.findByText('نشان-عیب‌یابی-مقصد-الف');

    // Change Database right after Diagnose invalidates diagnosis immediately.
    setValue('diag-database', 'DbB');
    expect(screen.queryByText('نشان-عیب‌یابی-مقصد-الف')).toBeNull();
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');

    // Back to target A and Save so a real snapshot exists, then change Server in Step 2.
    await diagnoseTarget('sql-a.example', 'DbA');
    await screen.findByText('نشان-عیب‌یابی-مقصد-الف');

    await saveRuntimeAndExpect('ذخیرهٔ مقصد الف انجام شد.');
    await waitFor(() => expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'true'));

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    expect(screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' })).toBeEnabled();

    // Change target Server in Step 2 form -> invalidates snapshot + confirmation; Prepare stays disabled even if re-checked.
    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به گام ۲' }));
    setValue('save-server', 'sql-other.example');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    expect(inputById('confirm-prepare-migration').checked).toBe(false);
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    ensureChecked('confirm-prepare-migration');
    const prepAfter = screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' });
    expect(prepAfter).toBeDisabled();
    fireEvent.click(prepAfter);
    expect(prepPosts).toHaveLength(0);
  });

  it('rejects applying on a new target after Prepare in the browser and executes zero Apply requests (B)', async () => {
    let storeRevision = 0;
    const prepBodies: Record<string, unknown>[] = [];
    const applyBodies: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: storeRevision >= 1,
        hasSavedMigrationConnection: storeRevision >= 2,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('عیب‌یابی-مقصد-A-موفق') };
        if (path === '/connection/save') {
          storeRevision += 1;
          return { status: 200, body: { success: true, message: 'Runtime A ذخیره شد.', revision: storeRevision } };
        }
        if (path === '/migration-identity/prepare') {
          prepBodies.push(body);
          storeRevision += 1;
          return { status: 200, body: { success: true, message: 'هویت Migration A آماده شد.', revision: storeRevision } };
        }
        if (path === '/migrations/apply') {
          applyBodies.push(body);
          return { status: 200, body: { outcome: 'Applied', migrations: ['m1'], errorCode: null, auditRecorded: true, message: 'DDL اجرا شد!' } };
        }
        return { status: 400, body: { userMessage: 'ندارد' } };
      },
    });
    await openRecoveryWizard();
    await diagnoseAndSave('sql-a.example', 'DbOriginal', 'Runtime A ذخیره شد.');
    await prepareOnce('هویت Migration A آماده شد.');
    expect(prepBodies).toHaveLength(1);
    expect(prepBodies[0]).toMatchObject({ server: 'sql-a.example', database: 'DbOriginal', expectedRevision: 1 });

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));
    ensureChecked('confirm-apply-migrations');
    ensureChecked('confirm-backup-migrations');
    expect(inputById('confirm-backup-migrations').checked).toBe(true);
    expect(screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' })).toBeEnabled();

    // Between Prepare and Apply the user switches target database in Step 3.
    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به گام ۳' }));
    setValue('prep-database', 'DbTamperedOther');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));

    expect(inputById('confirm-backup-migrations').checked).toBe(false); // stale backup acknowledgement cleared for new target
    expect(inputById('confirm-apply-migrations').checked).toBe(false);
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    ensureChecked('confirm-apply-migrations');
    const applyAfter = screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' });
    expect(applyAfter).toBeDisabled();
    fireEvent.click(applyAfter);
    expect(applyBodies).toHaveLength(0);
  });

  it('invalidates prior confirmations when refresh sees another writer revision and never adopts it later (B)', async () => {
    let statusRevision = 1;
    const prepBodies: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: true,
        hasSavedMigrationConnection: statusRevision >= 2,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: statusRevision,
      }),
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص-برای-مقصد-اول-الف') };
        if (path === '/connection/save') {
          return { status: 200, body: { success: true, message: 'ذخیرهٔ A انجام شد.', revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          prepBodies.push(body);
          return { status: 200, body: { success: true, message: 'نباید انجام شود', revision: 100 } };
        }
        return { status: 400, body: { userMessage: 'ندارد' } };
      },
    });
    await openRecoveryWizard();
    await diagnoseAndSave('sql-a.example', 'DbA', 'ذخیرهٔ A انجام شد.');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'true');

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    expect(screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' })).toBeEnabled();

    // Another writer (wizard for database B) changed store revision to 42; user clicks تازه‌سازی وضعیت.
    statusRevision = 42;
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت (/status)' }));
    await screen.findByTestId('status-refresh-alert');

    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    expect(inputById('confirm-prepare-migration').checked).toBe(false);
    expect(screen.getByTestId('status-refresh-alert').textContent).toContain('42');
    expect(screen.getByTestId('status-refresh-alert').textContent).toContain('1');

    // Even a second successful refresh (still revision 42) and re-checking confirmation must NOT silently bind 42.
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت (/status)' }));
    await waitFor(() => expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false'));
    ensureChecked('confirm-prepare-migration');
    const prepBtn = screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' });
    expect(prepBtn).toBeDisabled();
    fireEvent.click(prepBtn);
    expect(prepBodies).toHaveLength(0);
  });

  it('keeps dependent ops disabled after failed /status following Save and recovers via GET-only refresh (F)', async () => {
    let statusFailureMode: 'none' | 'http500' = 'none';
    let storeRevision = 0;
    let statusGetCount = 0;
    const prepBodies: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => {
        statusGetCount += 1;
        if (statusFailureMode === 'http500') {
          return jsonResponse({ userMessage: 'خطای موقت خواندن پرونده وضعیت' }, 500);
        }
        return jsonResponse({
          hasSavedConnection: storeRevision >= 1,
          hasSavedMigrationConnection: storeRevision >= 2,
          updatedAtUtc: null,
          readable: true,
          storeUnreadable: false,
          revision: storeRevision,
        });
      },
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('عیب‌یابی برای F پس از ذخیره') };
        if (path === '/connection/save') {
          storeRevision = 4;
          statusFailureMode = 'http500';
          return { status: 200, body: { success: true, message: 'ذخیرهٔ Runtime برای سناریوی F موفق بود.', revision: 4 } };
        }
        if (path === '/migration-identity/prepare') {
          prepBodies.push(body);
          storeRevision = 5;
          return { status: 200, body: { success: true, message: 'هویت بعد از بازیابی آماده شد.', revision: 5 } };
        }
        return { status: 400, body: { userMessage: 'ندارد' } };
      },
    });
    await openRecoveryWizard();
    await diagnoseTarget('sql-a.example', 'DbA');
    await screen.findByText('عیب‌یابی برای F پس از ذخیره');

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: ثبت اتصال Runtime' }));
    ensureChecked('confirm-save-runtime');
    fireEvent.click(screen.getByRole('button', { name: 'ذخیرهٔ اتصال Runtime' }));

    await screen.findByText('ذخیرهٔ Runtime برای سناریوی F موفق بود.');
    await screen.findByTestId('status-refresh-alert');
    expect(screen.getByTestId('status-refresh-alert').textContent).toContain('/status');
    expect(screen.getByTestId('status-refresh-alert').textContent).toContain('ذخیره');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    await waitFor(() => expect(statusGetCount).toBeGreaterThanOrEqual(2));
    const statusGetsBeforeFirstRetry = statusGetCount;

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    const prepBtn = screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' });
    expect(prepBtn).toBeDisabled();
    fireEvent.click(prepBtn);
    expect(prepBodies).toHaveLength(0);

    // Retry 1: still failing -> no POSTs and still disabled.
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت (/status)' }));
    await waitFor(() => expect(statusGetCount).toBeGreaterThanOrEqual(statusGetsBeforeFirstRetry + 1));
    expect(prepBodies).toHaveLength(0);
    expect(prepBtn).toBeDisabled();

    // Retry 2: succeeds with matching revision 4 -> re-enables without resending Save POST.
    statusFailureMode = 'none';
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت (/status)' }));
    await waitFor(() => expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'true'));
    expect(screen.queryByTestId('status-refresh-alert')).toBeNull();
    expect(prepBodies).toHaveLength(0); // nothing mutating replayed by refresh

    expect(prepBtn).toBeEnabled();
    fireEvent.click(prepBtn);
    await screen.findByText('هویت بعد از بازیابی آماده شد.');
    expect(prepBodies).toHaveLength(1);
    expect(prepBodies[0]).toMatchObject({ server: 'sql-a.example', database: 'DbA', expectedRevision: 4 });
  });

  it('keeps Apply disabled after transport failure of /status following Prepare and retries /status only (F)', async () => {
    let throwOnStatus = false;
    let statusGets = 0;
    const prepBodies: Record<string, unknown>[] = [];
    const applyBodies: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => {
        statusGets += 1;
        if (throwOnStatus) throw new Error('Simulated transport drop on /status');
        return jsonResponse({
          hasSavedConnection: true,
          hasSavedMigrationConnection: prepBodies.length >= 1,
          updatedAtUtc: null,
          readable: true,
          storeUnreadable: false,
          revision: prepBodies.length >= 1 ? 2 : 1,
        });
      },
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('عیب‌یابی F بعد از Prepare') };
        if (path === '/connection/save') {
          return { status: 200, body: { success: true, message: 'ذخیره گام ۲ در F موفق بود.', revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          prepBodies.push(body);
          throwOnStatus = true;
          return { status: 200, body: { success: true, message: 'آماده‌سازی Migration در F انجام شد.', revision: 2 } };
        }
        if (path === '/migrations/apply') {
          applyBodies.push(body);
          return { status: 200, body: { outcome: 'Applied', migrations: ['x'], errorCode: null, auditRecorded: true, message: 'اعمال درست با نسخه جدید انجام شد' } };
        }
        return { status: 400, body: { userMessage: 'ندارد' } };
      },
    });
    await openRecoveryWizard();
    await diagnoseAndSave('sql-a.example', 'DbA', 'ذخیره گام ۲ در F موفق بود.');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    fireEvent.click(screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' }));
    await screen.findByText('آماده‌سازی Migration در F انجام شد.');
    expect(prepBodies).toHaveLength(1);
    expect(prepBodies[0]?.expectedRevision).toBe(1);

    await screen.findByTestId('status-refresh-alert');
    expect(screen.getByTestId('status-refresh-alert').textContent).toContain('آماده‌سازی');
    expect(screen.getByTestId('status-refresh-alert').textContent).toContain('/status');

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));
    ensureChecked('confirm-apply-migrations');
    ensureChecked('confirm-backup-migrations');
    const applyBtn = screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' });
    expect(applyBtn).toBeDisabled();
    fireEvent.click(applyBtn);
    expect(applyBodies).toHaveLength(0);

    // Retry 1 still fails (transport error) -> no POST, no stale revision sent.
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت (/status)' }));
    await waitFor(() => expect(statusGets).toBeGreaterThanOrEqual(4));
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    expect(applyBodies).toHaveLength(0);
    expect(prepBodies).toHaveLength(1);

    // Now /status recovers with revision 2 (our own committed Prepare revision); GET only, no mutating replay.
    throwOnStatus = false;
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت (/status)' }));
    await waitFor(() => expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'true'));
    expect(prepBodies).toHaveLength(1);
    expect(applyBodies).toHaveLength(0);

    expect(applyBtn).toBeEnabled();
    fireEvent.click(applyBtn);
    await screen.findByText('اعمال درست با نسخه جدید انجام شد');
    expect(applyBodies).toHaveLength(1);
    expect(applyBodies[0]).toMatchObject({
      server: 'sql-a.example',
      database: 'DbA',
      confirmApplyMigrations: true,
      expectedRevision: 2,
    });
  });

  it('does not bind a newer store revision from a recovered /status retry until target is reviewed and saved again (F)', async () => {
    let failNextStatus = false;
    let storeRevision = 1;
    const prepBodies: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => {
        if (failNextStatus) return jsonResponse({ userMessage: 'status down' }, 503);
        return jsonResponse({
          hasSavedConnection: true,
          hasSavedMigrationConnection: false,
          updatedAtUtc: null,
          readable: true,
          storeUnreadable: false,
          revision: storeRevision,
        });
      },
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص تکراری برای بازبینی مقصد') };
        if (path === '/connection/save') {
          storeRevision += 1;
          if (storeRevision === 2) failNextStatus = true;
          return { status: 200, body: { success: true, message: 'ذخیره Runtime با نسخه جدید', revision: storeRevision } };
        }
        if (path === '/migration-identity/prepare') {
          prepBodies.push(body);
          return { status: 200, body: { success: true, message: 'آماده‌سازی بعد از مرور تازه انجام شد', revision: storeRevision } };
        }
        return { status: 400, body: { userMessage: 'ندارد' } };
      },
    });
    await openRecoveryWizard();
    await diagnoseTarget('sql-a.example', 'DbA');
    await saveRuntimeAndExpect('ذخیره Runtime با نسخه جدید'); // rev becomes 2, post-save /status 503 fails.

    await screen.findByTestId('status-refresh-alert');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');

    // Store revision is now 9 from someone else; retry succeeds with rev 9 (!= own commit 2).
    failNextStatus = false;
    storeRevision = 9;
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت (/status)' }));
    await waitFor(() => expect(screen.getByTestId('status-refresh-alert').textContent ?? '').toContain('9'));
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    const prepBtn = screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' });
    expect(prepBtn).toBeDisabled();
    fireEvent.click(prepBtn);
    expect(prepBodies).toHaveLength(0);

    // Proper path: review (Diagnose) target A again + Save target A -> binds own committed revision (10), not 9.
    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به گام ۲' }));
    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به گام ۱' }));
    await diagnoseTarget('sql-a.example', 'DbA');
    await screen.findByText('تشخیص تکراری برای بازبینی مقصد');
    await saveRuntimeAndExpect('ذخیره Runtime با نسخه جدید');
    await waitFor(() => expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'true'));

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    const prepFresh = screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' });
    expect(prepFresh).toBeEnabled();
    fireEvent.click(prepFresh);
    await screen.findByText('آماده‌سازی بعد از مرور تازه انجام شد');
    expect(prepBodies).toHaveLength(1);
    expect(prepBodies[0]).toMatchObject({ expectedRevision: 10, server: 'sql-a.example', database: 'DbA' });
  });

  it('handles 409 conflict on Apply without blind retry, clears snapshot and requires renewed review (F)', async () => {
    let storeRevision = 1;
    const applyBodies: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: true,
        hasSavedMigrationConnection: storeRevision >= 2,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص برای 409 اعمال') };
        if (path === '/connection/save') {
          storeRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیره برای تست 409 اعمال', revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          storeRevision = 2;
          return { status: 200, body: { success: true, message: 'آماده‌سازی برای تست 409 اعمال', revision: 2 } };
        }
        if (path === '/migrations/apply') {
          applyBodies.push(body);
          storeRevision = 7; // another writer moved store to 7 concurrently
          return {
            status: 409,
            body: {
              title: 'تعارض نسخه',
              status: 409,
              detail: 'revision_conflict',
              errorCode: 'config_invalid',
              category: 'Recovery',
              severity: 'Warning',
              userMessage: 'نسخهٔ مخزن بازیابی با درخواست شما هماهنگ نیست.',
              suggestedAction: 'وضعیت را تازه کنید.',
              correlationId: 'corr-409-apply',
              isRetryable: false,
              timestamp: '2026-12-20T00:00:00Z',
              source: 'Vendor',
            },
          };
        }
        return { status: 400, body: { userMessage: 'ندارد' } };
      },
    });
    await openRecoveryWizard();
    await diagnoseAndSave('sql-a.example', 'DbA', 'ذخیره برای تست 409 اعمال');
    await prepareOnce('آماده‌سازی برای تست 409 اعمال');

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));
    ensureChecked('confirm-apply-migrations');
    const applyBtn = screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' });
    expect(applyBtn).toBeEnabled();
    fireEvent.click(applyBtn);

    await screen.findByTestId('status-refresh-alert');
    expect(applyBodies).toHaveLength(1);
    expect(applyBodies[0]).toMatchObject({ server: 'sql-a.example', database: 'DbA', expectedRevision: 2 });
    expect(screen.getByTestId('status-refresh-alert').textContent).toContain('هیچ DDL اجرا نشد');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    expect(inputById('confirm-apply-migrations').checked).toBe(false);

    await new Promise(resolve => setTimeout(resolve, 40));
    expect(applyBodies).toHaveLength(1);

    // Refreshing /status reads rev 7 via GET only; must not silently adopt 7 or resend Apply.
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت (/status)' }));
    await screen.findByText(/وضعیت از .*status خوانده شد/);
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    ensureChecked('confirm-apply-migrations');
    expect(applyBtn).toBeDisabled();
    fireEvent.click(applyBtn);
    expect(applyBodies).toHaveLength(1);
  });

  const RECONCILE_409_MESSAGE = 'هویت Migration ممکن است در SQL ساخته یا تغییر داده شده باشد ولی ذخیرهٔ مخزن رد شد؛ طبق پیام هم‌ترازی سرور عمل کنید.';

  it('handles 409 conflict on Prepare by invalidating stale revision and keeping ops disabled (F)', async () => {
    let storeRevision = 1;
    const prepBodies: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: true,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص برای 409 آماده‌سازی') };
        if (path === '/connection/save') {
          storeRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیره برای تست 409 آماده‌سازی', revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          prepBodies.push(body);
          return {
            status: 409,
            body: {
              status: 409,
              errorCode: 'config_invalid',
              userMessage: RECONCILE_409_MESSAGE,
            },
          };
        }
        return { status: 400, body: { userMessage: 'ندارد' } };
      },
    });
    await openRecoveryWizard();
    await diagnoseAndSave('sql-a.example', 'DbA', 'ذخیره برای تست 409 آماده‌سازی');

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    const prepBtn = screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' });
    expect(prepBtn).toBeEnabled();
    fireEvent.click(prepBtn);

    await screen.findByText(RECONCILE_409_MESSAGE);
    expect(prepBodies).toHaveLength(1);
    expect(prepBodies[0]).toMatchObject({ expectedRevision: 1, server: 'sql-a.example', database: 'DbA' });
    await screen.findByTestId('status-refresh-alert');
    expect(screen.getByTestId('status-refresh-alert').textContent).toContain('409');
    expect(screen.getByTestId('status-refresh-alert').textContent).toContain('پیام سرور');
    expect(screen.getByTestId('status-refresh-alert').textContent).not.toContain('هیچ تغییری');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    expect(inputById('confirm-prepare-migration').checked).toBe(false);

    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت (/status)' }));
    await new Promise(resolve => setTimeout(resolve, 30));
    expect(prepBtn).toBeDisabled();
    fireEvent.click(prepBtn);
    expect(prepBodies).toHaveLength(1);
  });

  it('scopes the never-stored-on-disk statement to the temporary DBA password and explains encrypted Runtime/Migration storage', async () => {
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
    });
    await openRecoveryWizard();

    const note = screen.getByTestId('step1-password-storage-note').textContent ?? '';
    expect(note).toContain('گذرواژهٔ موقت DBA');
    expect(note).toContain('Data Protection');
    expect(note).toContain('connection-settings.dat');
    expect(note).toContain('اتصال Runtime');
    expect(note).toContain('اتصال Migration');
    expect(note).toContain('localStorage');
    expect(document.body.textContent).not.toContain('گذرواژه‌ها فقط در حافظهٔ مرورگر و حافظهٔ همین پروسهٔ در حال اجرای سرور می‌مانند و روی دیسک');
  });

  it('treats omitted restartTargetUnchanged in Apply response as unchanged (backward compatible)', async () => {
    let storeRevision = 0;
    const applyBodies: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: storeRevision >= 1,
        hasSavedMigrationConnection: storeRevision >= 2,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص برای تست پیش‌فرض Restart') };
        if (path === '/connection/save') {
          storeRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیرهٔ Runtime پیش‌فرض انجام شد.', revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          storeRevision = 2;
          return { status: 200, body: { success: true, message: 'آماده‌سازی Migration پیش‌فرض انجام شد.', revision: 2 } };
        }
        if (path === '/migrations/apply') {
          applyBodies.push({});
          return { status: 200, body: { outcome: 'Applied', migrations: ['m1'], errorCode: null, auditRecorded: true, message: 'Migrationهای مقصد مرورشده اعمال شدند و مقصد ثابت مانده است.' } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });
    await openRecoveryWizard();
    await diagnoseAndSave('sql-a.example', 'DbReviewedOnly', 'ذخیرهٔ Runtime پیش‌فرض انجام شد.');
    await prepareOnce('آماده‌سازی Migration پیش‌فرض انجام شد.');

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));
    ensureChecked('confirm-apply-migrations');
    fireEvent.click(screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' }));

    await screen.findByText('Migrationهای مقصد مرورشده اعمال شدند و مقصد ثابت مانده است.');
    expect(applyBodies).toHaveLength(1);
    expect(screen.queryByTestId('restart-target-changed-warning')).toBeNull();
  });

  it('shows restart-target-changed warning naming the new restart destination instead of ready-to-restart success when Runtime changed during Apply', async () => {
    let storeRevision = 0;
    const applyBodies: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: true,
        hasSavedMigrationConnection: storeRevision >= 2,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص برای تغییر مقصد Restart') };
        if (path === '/connection/save') {
          storeRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیرهٔ مقصد اول برای Restart انجام شد.', revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          storeRevision = 2;
          return { status: 200, body: { success: true, message: 'هویت Migration برای مقصد اول آماده شد.', revision: 2 } };
        }
        if (path === '/migrations/apply') {
          applyBodies.push(body);
          storeRevision = 3;
          return {
            status: 200,
            body: {
              outcome: 'Applied',
              migrations: ['20261208000000_VendorV3SubjectEntitlements'],
              errorCode: null,
              auditRecorded: true,
              localAuditRecorded: false,
              restartTargetUnchanged: false,
              currentRevision: 3,
              restartTargetServer: 'sql-b.example',
              restartTargetDatabase: 'DbConcurrentNew',
              message: 'Migrationهای مجاز روی مقصد تأییدشده اعمال شدند. هشدار: مقصد فعلی برای Restart دیتابیس DbConcurrentNew روی sql-b.example است که توسط این Apply آماده نشده است.'
            },
          };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });
    await openRecoveryWizard();
    await diagnoseAndSave('sql-a.example', 'DbOriginalReviewed', 'ذخیرهٔ مقصد اول برای Restart انجام شد.');
    await prepareOnce('هویت Migration برای مقصد اول آماده شد.');

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));
    ensureChecked('confirm-apply-migrations');
    fireEvent.click(screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' }));

    const warning = await screen.findByTestId('restart-target-changed-warning');
    expect(warning.textContent).toContain('DbConcurrentNew');
    expect(warning.textContent).toContain('sql-b.example');
    expect(warning.textContent).toContain('تأیید نمی‌کند');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    expect(inputById('confirm-apply-migrations').checked).toBe(false);
    expect(applyBodies).toEqual([{
      server: 'sql-a.example',
      database: 'DbOriginalReviewed',
      confirmApplyMigrations: true,
      backupAcknowledged: false,
      expectedRevision: 2,
    }]);
    expect(screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' })).toBeDisabled();
  });

  it('removes the Windows setup-auth option and always sends SQL DBA auth with a clear required note (thread #27)', async () => {
    let storeRevision = 0;
    const prepBodies: Record<string, unknown>[] = [];
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: storeRevision >= 1,
        hasSavedMigrationConnection: storeRevision >= 2,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path, body) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('عیب‌یابی SQL برای تست احراز هویت موفق بود') };
        if (path === '/connection/save') {
          storeRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیرهٔ Runtime برای تست SQL auth انجام شد.', revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          prepBodies.push(body);
          storeRevision = 2;
          return { status: 200, body: { success: true, message: 'هویت Migration با SQL DBA آماده شد.', revision: 2 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('localhost', 'VendorDb', 'ذخیرهٔ Runtime برای تست SQL auth انجام شد.');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));

    expect(document.getElementById('prep-use-windows-auth')).toBeNull();
    expect(screen.queryByLabelText(/احراز هویت یکپارچه ویندوز/)).toBeNull();
    expect(document.body.textContent).not.toContain('اتصال موقت مدیریتی به master با احراز هویت یکپارچه ویندوز');

    expect(inputById('prep-setup-user')).toBeEnabled();
    expect(inputById('prep-setup-password')).toBeEnabled();
    const note = screen.getByTestId('sql-setup-auth-required-note');
    expect(note.textContent).toContain('SQL');
    expect(note.textContent).toContain('DBA');
    expect(note.textContent).toContain('گذرواژه');
    expect(note.textContent).toMatch(/ویندوز/);

    setValue('prep-setup-user', 'sql_dba_setup');
    setValue('prep-setup-password', 'dba-setup-password-strong-123!');
    ensureChecked('confirm-prepare-migration');
    fireEvent.click(screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' }));

    await waitFor(() => expect(prepBodies).toHaveLength(1));
    expect(prepBodies[0]).toMatchObject({
      server: 'localhost',
      database: 'VendorDb',
      setupUserName: 'sql_dba_setup',
      setupPassword: 'dba-setup-password-strong-123!',
      useWindowsSetupAuth: false,
      confirmPrepareMigrationIdentity: true,
    });
    expect(prepBodies[0]!['useWindowsSetupAuth']).toBe(false);
  });

  it('gives database-status --use-recovery-target bound to reviewed target and explains Production DataProtection requirement (B7)', async () => {
    let storeRevision = 0;
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: storeRevision >= 1,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('عیب‌یابی مقصد handoff') };
        if (path === '/connection/save') {
          storeRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیرهٔ Runtime برای handoff انجام شد.', revision: 1 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('localhost', 'VendorRecHandoffDb', 'ذخیرهٔ Runtime برای handoff انجام شد.');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));

    const command = await screen.findByTestId('db-status-handoff-command');
    expect(command.textContent?.trim()).toBe(
      'dotnet run --project Vendor/Vendor.Host -- database-status --use-recovery-target --expect-server=localhost --expect-database=VendorRecHandoffDb',
    );
    const note = screen.getByTestId('db-status-handoff-note');
    expect(note.textContent).toContain('VendorDb');
    expect(note.textContent).toContain('DataProtection:KeysDirectory');
    expect(note.textContent).toContain('مسیر کامل');
  });

  it('reports unknown outcome and requires reconciliation when Runtime save response is lost in transport (CR body save minor)', async () => {
    let storeRevision = 0;
    let saveCalls = 0;
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: storeRevision >= 1,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('عیب‌یابی برای تست قطع پاسخ ذخیره') };
        if (path === '/connection/save') {
          saveCalls += 1;
          if (saveCalls === 2) throw new Error('simulated lost HTTP response after server-side write');
          storeRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیرهٔ اول موفق شد.', revision: 1 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('localhost', 'DbSaveLost', 'ذخیرهٔ اول موفق شد.');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'true');

    ensureChecked('confirm-save-runtime');
    fireEvent.click(screen.getByRole('button', { name: 'ذخیرهٔ اتصال Runtime' }));

    const warn = await screen.findByText(/نتیجهٔ ذخیرهٔ اتصال Runtime مشخص نیست/);
    expect(warn.textContent).toContain('VendorDb');
    expect(warn.textContent).toContain('مقصد');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
  });

  it('invalidates snapshot and warns about possible SQL side effects when Prepare request is interrupted', async () => {
    let storeRevision = 0;
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: storeRevision >= 1,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('عیب‌یابی برای تست قطع Prepare') };
        if (path === '/connection/save') {
          storeRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیرهٔ Runtime برای تست قطع Prepare انجام شد.', revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          throw new Error('simulated client disconnect after SQL login work');
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('localhost', 'DbPrepLost', 'ذخیرهٔ Runtime برای تست قطع Prepare انجام شد.');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    setValue('prep-setup-user', 'dba_setup');
    setValue('prep-setup-password', 'dba-setup-pass-12345');
    ensureChecked('confirm-prepare-migration');
    fireEvent.click(screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' }));

    const warn = await screen.findByText(/ممکن است انجام شده باشند/);
    expect(warn.textContent).toContain('SQL');
    expect(warn.textContent).toContain('DBA');
    expect(warn.textContent).toContain('DbPrepLost');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    expect(inputById('confirm-prepare-migration').checked).toBe(false);
  });

  it('shell-quotes reviewed target values containing backslash or space in handoff command', async () => {
    let storeRevision = 0;
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: storeRevision >= 1,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: storeRevision,
      }),
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('عیب‌یابی برای تست گیومه‌گذاری') };
        if (path === '/connection/save') {
          storeRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیرهٔ مقصد با فاصله و بک‌اسلش انجام شد.', revision: 1 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('localhost\\SQLEXPRESS', 'Vendor Db', 'ذخیرهٔ مقصد با فاصله و بک‌اسلش انجام شد.');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));

    const command = await screen.findByTestId('db-status-handoff-command');
    expect(command.textContent).toContain('--use-recovery-target');
    expect(command.textContent).toContain("--expect-server='localhost\\SQLEXPRESS'");
    expect(command.textContent).toContain("--expect-database='Vendor Db'");
  });

  function brokenJsonResponse(status = 500) {
    return {
      ok: false,
      status,
      headers: { get: () => 'application/json; charset=utf-8' },
      json: async () => {
        throw new TypeError('Response body stream aborted mid-read');
      },
    };
  }

  function setupForBodyAndFeedbackTests() {
    let statusRevision = 0;
    const saveMsg = 'ذخیرهٔ مقصد الف برای تست جدید کامل شد.';
    const prepMsg = 'آماده‌سازی هویت Migration مقصد الف با موفقیت ثبت شد.';
    const applyMsg = 'Migrationهای مجاز فقط روی مقصد الف اعمال شدند.';
    return {
      saveMsg,
      prepMsg,
      applyMsg,
      options: {
        password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
        status: () => jsonResponse({
          hasSavedConnection: statusRevision >= 1,
          hasSavedMigrationConnection: statusRevision >= 2,
          updatedAtUtc: null,
          readable: true,
          storeUnreadable: false,
          revision: statusRevision,
        }),
      } as Overrides,
      bumpSave() { statusRevision = 1; },
      bumpPrep() { statusRevision = 2; },
      saveMsgRef: saveMsg,
      prepMsgRef: prepMsg,
      applyMsgRef: applyMsg,
    };
  }

  it('propagates Prepare response body-read failure into uncertain SQL-effects handling and invalidates snapshot (#50)', async () => {
    let statusRevision = 0;
    let prepareCalls = 0;
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: statusRevision >= 1,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: statusRevision,
      }),
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص برای #50 Prepare') };
        if (path === '/connection/save') {
          statusRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیرهٔ اولیه 50 موفق بود.', revision: 1 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
      onPreLoginPostResponse: (path) => {
        if (path === '/migration-identity/prepare') {
          prepareCalls += 1;
          return brokenJsonResponse(500);
        }
        return undefined;
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('sql-body50.example', 'DbBody50', 'ذخیرهٔ اولیه 50 موفق بود.');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    setValue('prep-setup-user', 'sa_admin_50');
    setValue('prep-setup-password', 'Setup-Admin-Pw-50!');
    ensureChecked('confirm-prepare-migration');
    const prepBtn = screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' });
    expect(prepBtn).toBeEnabled();
    fireEvent.click(prepBtn);

    const alertNode = await screen.findByText(/تغییرهای SQL ممکن است انجام شده باشند/);
    expect(alertNode.textContent).toContain('DbBody50');
    await waitFor(() => expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false'));
    expect(inputById('confirm-prepare-migration').checked).toBe(false);
    expect(prepareCalls).toBe(1);
  });

  it('propagates Save response body-read failure into uncertain-outcome handling instead of generic not-saved (#50)', async () => {
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: false,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: 0,
      }),
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص برای Save50') };
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
      onPreLoginPostResponse: (path) => {
        if (path === '/connection/save') {
          return brokenJsonResponse(500);
        }
        return undefined;
      },
    });

    await openRecoveryWizard();
    await diagnoseTarget('sql-save50.example', 'DbSave50');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: ثبت اتصال Runtime' }));
    ensureChecked('confirm-save-runtime');
    const saveBtn = screen.getByRole('button', { name: 'ذخیرهٔ اتصال Runtime' });
    expect(saveBtn).toBeEnabled();
    fireEvent.click(saveBtn);

    await screen.findByText(/نتیجهٔ ذخیرهٔ اتصال Runtime مشخص نیست/);
    await waitFor(() => expect(inputById('confirm-save-runtime').checked).toBe(false));
    expect(recoveryPostCount('/connection/save')).toBe(1);
  });

  it('clears previous Save success feedback when Server changes on Step 2 (#51 save)', async () => {
    const { options, bumpSave, saveMsgRef } = setupForBodyAndFeedbackTests();
    await renderSignIn({
      ...options,
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص #51 save') };
        if (path === '/connection/save') {
          bumpSave();
          return { status: 200, body: { success: true, message: saveMsgRef, revision: 1 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('sql-a51.example', 'DbA51', saveMsgRef);
    expect(screen.getByText(saveMsgRef)).toBeInTheDocument();

    setValue('save-server', 'other-server-51.example');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    expect(screen.queryByText(saveMsgRef)).toBeNull();
  });

  it('clears previous Prepare success feedback when Database changes on Step 3 (#51 prepare)', async () => {
    const { options, bumpSave, bumpPrep, saveMsgRef, prepMsgRef } = setupForBodyAndFeedbackTests();
    await renderSignIn({
      ...options,
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص #51 prepare') };
        if (path === '/connection/save') {
          bumpSave();
          return { status: 200, body: { success: true, message: saveMsgRef, revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          bumpPrep();
          return { status: 200, body: { success: true, message: prepMsgRef, revision: 2 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('sql-a51p.example', 'DbA51P', saveMsgRef);
    await prepareOnce(prepMsgRef);
    expect(screen.getByText(prepMsgRef)).toBeInTheDocument();

    setValue('prep-database', 'OtherDb51');
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    expect(screen.queryByText(prepMsgRef)).toBeNull();
  });

  it('clears previous Apply feedback when target changes after Apply and user returns to Step 4 (#51 apply)', async () => {
    const { options, bumpSave, bumpPrep, saveMsgRef, prepMsgRef, applyMsgRef } = setupForBodyAndFeedbackTests();
    await renderSignIn({
      ...options,
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص #51 apply') };
        if (path === '/connection/save') {
          bumpSave();
          return { status: 200, body: { success: true, message: saveMsgRef, revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          bumpPrep();
          return { status: 200, body: { success: true, message: prepMsgRef, revision: 2 } };
        }
        if (path === '/migrations/apply') {
          return { status: 200, body: { outcome: 'Applied', migrations: ['20261208000000_VendorV3SubjectEntitlements'], errorCode: null, auditRecorded: true, message: applyMsgRef } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('sql-a51a.example', 'DbA51A', saveMsgRef);
    await prepareOnce(prepMsgRef);

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));
    ensureChecked('confirm-backup-migrations');
    ensureChecked('confirm-apply-migrations');
    fireEvent.click(screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' }));
    await screen.findByText(applyMsgRef);
    await waitFor(() => expect(screen.getByRole('button', { name: 'اعمال Migrationهای مجاز' })).toBeEnabled());

    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به گام ۳' }));
    setValue('prep-server', 'changed-after-apply51.example');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: اعمال Migration' }));

    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');
    expect(screen.queryByText(applyMsgRef)).toBeNull();
  });

  it('clears DBA password after successful Prepare so retry requires re-entry', async () => {
    const { options, bumpSave, bumpPrep, saveMsgRef, prepMsgRef } = setupForBodyAndFeedbackTests();
    await renderSignIn({
      ...options,
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص برای تست پاک شدن رمز DBA') };
        if (path === '/connection/save') {
          bumpSave();
          return { status: 200, body: { success: true, message: saveMsgRef, revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          bumpPrep();
          return { status: 200, body: { success: true, message: prepMsgRef, revision: 2 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('sql-dbaclear.example', 'DbDbaClear', saveMsgRef);
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    setValue('prep-setup-user', 'dba_temp_admin');
    setValue('prep-setup-password', 'temp-dba-pw-example-1');
    ensureChecked('confirm-prepare-migration');
    fireEvent.click(screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' }));
    await screen.findByText(prepMsgRef);

    expect(inputById('prep-setup-password').value).toBe('');
  });

  it('clears DBA password after failed Prepare refusal so retry requires re-entry', async () => {
    const { options, bumpSave, saveMsgRef } = setupForBodyAndFeedbackTests();
    await renderSignIn({
      ...options,
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body: defaultDiagnoseBody('تشخیص برای تست رد شدن DBA') };
        if (path === '/connection/save') {
          bumpSave();
          return { status: 200, body: { success: true, message: saveMsgRef, revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          return { status: 400, body: { userMessage: 'پیام تست رد آماده‌سازی برای DBA' } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('sql-dbaclearfail.example', 'DbDbaClearFail', saveMsgRef);
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    setValue('prep-setup-user', 'dba_temp_admin');
    setValue('prep-setup-password', 'temp-dba-pw-example-2');
    ensureChecked('confirm-prepare-migration');
    fireEvent.click(screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' }));
    await screen.findByText('پیام تست رد آماده‌سازی برای DBA');

    expect(inputById('prep-setup-password').value).toBe('');
  });

  it('does not mark unreadable HTTP 200 diagnosis body as reviewed or allow Prepare after Save', async () => {
    let statusRevision = 0;
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: statusRevision >= 1,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: statusRevision,
      }),
      onPreLoginPost: (path) => {
        if (path === '/connection/save') {
          statusRevision = 1;
          return { status: 200, body: { success: true, message: 'ذخیره Runtime تست پاسخ خراب عیب‌یابی', revision: 1 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
      onPreLoginPostResponse: (path) => {
        if (path === '/diagnose') {
          return {
            ok: true,
            status: 200,
            headers: { get: () => 'application/json; charset=utf-8' },
            json: async () => {
              throw new TypeError('unreadable diagnosis json body');
            },
          };
        }
        return undefined;
      },
    });

    await openRecoveryWizard();
    await diagnoseTarget('sql-unread.example', 'DbUnread');

    await screen.findByText(/بدنهٔ پاسخ عیب‌یابی خوانا یا معتبر نبود/);

    await saveRuntimeAndExpect('ذخیره Runtime تست پاسخ خراب عیب‌یابی');
    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    expect(screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' })).toBeDisabled();
  });

  it.each([
    { label: 'null item [null]', stages: [null] },
    { label: 'primitive string item ["network"]', stages: ['network'] },
    { label: 'object missing stage [{}]', stages: [{}] },
    { label: 'empty stage string [{stage:""}]', stages: [{ stage: '', status: 'succeeded' }] },
    { label: 'whitespace stage string [{stage:"   "}]', stages: [{ stage: '   ', status: 'succeeded' }] },
    { label: 'nested array item [[]]', stages: [[]] },
    { label: 'unknown stage name [{stage:"bogus"}]', stages: [{ stage: 'bogus', status: 'succeeded' }] },
    { label: 'empty stages array []', stages: [] },
    {
      label: 'single known stage without stages 2-4 [{stage:"network"}]',
      stages: [{ stage: 'network', status: 'succeeded', code: 'network_ok', message: 'فقط مرحلهٔ اول گزارش شده است.' }],
    },
    {
      label: 'four duplicate network items without remaining stages',
      stages: [
        { stage: 'network', status: 'succeeded', code: 'network_ok', message: 'کپی اول' },
        { stage: 'network', status: 'succeeded', code: 'network_ok', message: 'کپی دوم' },
        { stage: 'network', status: 'succeeded', code: 'network_ok', message: 'کپی سوم' },
        { stage: 'network', status: 'succeeded', code: 'network_ok', message: 'کپی چهارم' },
      ],
    },
  ])('rejects malformed HTTP 200 diagnosis stages ($label) without recording diagnosis or enabling Prepare after Save', async ({ stages }) => {
    let statusRevision = 0;
    const saveMsg = 'ذخیره Runtime تست مراحل نامعتبر انجام شد.';
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: statusRevision >= 1,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: statusRevision,
      }),
      onPreLoginPost: (path) => {
        if (path === '/diagnose') {
          return { status: 200, body: { stages, schema: defaultDiagnoseBody('schema تست').schema } };
        }
        if (path === '/connection/save') {
          statusRevision = 1;
          return { status: 200, body: { success: true, message: saveMsg, revision: 1 } };
        }
        if (path === '/migration-identity/prepare') {
          statusRevision = 2;
          return { status: 200, body: { success: true, message: 'نباید اجرا شود', revision: 2 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseTarget('sql-badstages.example', 'DbBadStages');

    expect(await screen.findByText(/بدنهٔ پاسخ عیب‌یابی خوانا یا معتبر نبود/)).toBeTruthy();

    await saveRuntimeAndExpect(saveMsg);
    expect(screen.getByTestId('reviewed-snapshot-state')).toHaveAttribute('data-valid', 'false');

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    expect(screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' })).toBeDisabled();
    expect(recoveryPostCount('/migration-identity/prepare')).toBe(0);
  });

  it.each([
    { label: 'all-succeeded default four stages', body: defaultDiagnoseBody('عیب‌یابی معتبر چهارمرحله‌ای') },
    {
      label: 'failed and not_reached stages with null schema',
      body: {
        stages: [
          { stage: 'network', status: 'succeeded', code: 'network_ok', message: 'ارتباط شبکه برقرار است.' },
          { stage: 'authentication', status: 'failed', code: 'sql_login_failed', message: 'احراز هویت SQL ناموفق بود.' },
          { stage: 'database_access', status: 'not_reached', code: 'stage_skipped', message: 'تا رفع خطا اجرا نمی‌شود.' },
          { stage: 'schema_permissions', status: 'not_reached', code: 'stage_skipped', message: 'پس از دسترسی بررسی می‌شود.' },
        ],
        schema: null,
      },
    },
  ])('still accepts valid HTTP 200 four-stage diagnosis bodies ($label) and enables Prepare after matching Save', async ({ body }) => {
    let statusRevision = 0;
    const saveMsg = 'ذخیره Runtime تست مراحل معتبر انجام شد.';
    await renderSignIn({
      password: () => jsonResponse(STRUCTURED_DB_FAILURE, 503),
      status: () => jsonResponse({
        hasSavedConnection: statusRevision >= 1,
        hasSavedMigrationConnection: false,
        updatedAtUtc: null,
        readable: true,
        storeUnreadable: false,
        revision: statusRevision,
      }),
      onPreLoginPost: (path) => {
        if (path === '/diagnose') return { status: 200, body };
        if (path === '/connection/save') {
          statusRevision = 1;
          return { status: 200, body: { success: true, message: saveMsg, revision: 1 } };
        }
        return { status: 400, body: { userMessage: 'غیرمنتظره' } };
      },
    });

    await openRecoveryWizard();
    await diagnoseAndSave('sql-validstages.example', 'DbValidStages', saveMsg);
    expect(screen.queryByText(/بدنهٔ پاسخ عیب‌یابی خوانا یا معتبر نبود/)).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'گام بعد: هویت Migration' }));
    ensureChecked('confirm-prepare-migration');
    expect(screen.getByRole('button', { name: 'آماده‌سازی هویت Migration' })).toBeEnabled();
  });
});
