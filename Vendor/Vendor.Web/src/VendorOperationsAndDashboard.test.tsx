import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { VendorLiveMetricsPanel } from './VendorLiveMetricsPanel';
import { VendorSecurityOperations } from './VendorSecurityOperations';
import { VendorSecurityCenter } from './VendorSecurityCenter';
import { VendorAccountRecovery } from './auth/VendorAccountRecovery';

function jsonResponse(body: unknown, status = 200): Response {
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: new Headers({ 'Content-Type': 'application/json' }),
    json: () => Promise.resolve(body),
    text: () => Promise.resolve(JSON.stringify(body)),
    blob: () => Promise.resolve(new Blob(['OccurredAtUtc,ActionCode\n'], { type: 'text/csv' })),
  } as Response;
}

describe('Vendor completion suite UI (Dashboard, Lockout, Audit, SMTP, Sessions & Recovery)', () => {
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it('renders live metrics from /api/vendor/metrics/overview, SVG charts, Dedicated/Cloud policy banner, and navigates on KPI click', async () => {
    const onNavigate = vi.fn();
    let failFirst = true;
    const fetchMock = vi.fn(() => {
      if (failFirst) {
        failFirst = false;
        return Promise.resolve(jsonResponse({ message: 'سرویس موقتاً در دسترس نیست.' }, 503));
      }
      return Promise.resolve(
        jsonResponse({
          generatedAtUtc: '2026-12-02T12:00:00Z',
          customersTotal: 14,
          customersActive: 12,
          installationsActive: 9,
          licensesIssued: 11,
          licensesDraft: 3,
          licensesExpiringSoon: 2,
          licensesExpired: 1,
          provisioningAwaitingSigner: 1,
          provisioningPendingDelivery: 2,
          provisioningConfirmed: 8,
          provisioningFailed: 1,
          amendmentsIssued: 2,
          amendmentsDelivered: 4,
          paymentsAwaitingDecision: 3,
          approvalsPending: 1,
          lastAuditEventAtUtc: '2026-12-02T11:55:00Z',
        }),
      );
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<VendorLiveMetricsPanel permissions={['vendor.customers.read']} onNavigate={onNavigate} />);

    // Error + Retry state
    expect(await screen.findByText('بارگذاری داشبورد عملیاتی ناموفق بود')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /تلاش مجدد/ }));

    // Live data rendered
    expect(await screen.findByTestId('vendor-live-metrics')).toBeInTheDocument();
    expect(screen.getByText(/تفکیک سیاست مجوز Dedicated و Cloud/)).toBeInTheDocument();
    expect(screen.getByRole('img', { name: 'نمودار حلقه‌ای وضعیت مجوزها' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /مشتریان فعال \/ کل/ }));
    expect(onNavigate).toHaveBeenCalledWith('customers');
  });

  it('disables every dashboard shortcut whose page the session cannot open', async () => {
    // A KPI tile and a pipeline row are navigation shortcuts: with only `vendor.customers.read`
    // they must not send the operator into the access-denied page of installations, licences, sales
    // or approvals.
    const onNavigate = vi.fn();
    const fetchMock = vi.fn(() => Promise.resolve(
      jsonResponse({
        generatedAtUtc: '2026-12-02T12:00:00Z',
        customersTotal: 14,
        customersActive: 12,
        installationsActive: 9,
        licensesIssued: 11,
        licensesDraft: 3,
        licensesExpiringSoon: 2,
        licensesExpired: 1,
        provisioningAwaitingSigner: 1,
        provisioningPendingDelivery: 2,
        provisioningConfirmed: 8,
        provisioningFailed: 1,
        amendmentsIssued: 2,
        amendmentsDelivered: 4,
        paymentsAwaitingDecision: 3,
        approvalsPending: 1,
        lastAuditEventAtUtc: '2026-12-02T11:55:00Z',
      }),
    ));
    vi.stubGlobal('fetch', fetchMock);

    render(<VendorLiveMetricsPanel permissions={['vendor.customers.read']} onNavigate={onNavigate} />);

    const customersTile = await screen.findByRole('button', { name: /مشتریان فعال \/ کل/ });
    expect(customersTile).toBeEnabled();
    expect(customersTile).not.toHaveAttribute('aria-disabled');

    for (const name of [/نصب‌های فعال مشتریان/, /مجوزهای صادرشده/, /صف اقدام فوری/]) {
      const tile = screen.getByRole('button', { name });
      expect(tile).toBeDisabled();
      expect(tile).toHaveAttribute('aria-disabled', 'true');
      fireEvent.click(tile);
    }

    // The pipeline rows follow the same rule (they are buttons to the same destinations).
    for (const name of [/راه‌اندازی تأییدشده/, /اصلاحیه‌های مجوز/, /پرداخت‌های در انتظار تأیید مالی/, /درخواست‌های منتظر تصمیم‌گیری/]) {
      expect(screen.getByRole('button', { name })).toBeDisabled();
    }

    // Only the permitted destination is navigable.
    fireEvent.click(customersTile);
    expect(onNavigate.mock.calls).toEqual([['customers']]);
  });

  it('manages account lockouts with mandatory unlock reason, verifies audit chain, tests SMTP, and shows truthful readiness', async () => {
    let unlocked = false;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';

      if (url === '/api/auth/antiforgery') {
        return Promise.resolve(jsonResponse({ requestToken: 'csrf-ops' }));
      }
      if (url.startsWith('/api/admin/security/lockouts') && method === 'GET') {
        return Promise.resolve(
          jsonResponse({
            summary: {
              currentlyLockedAccounts: unlocked ? 0 : 1,
              lockoutsLast24h: 2,
              lockoutsLast7d: 3,
              manualUnlocksLast30d: unlocked ? 1 : 0,
            },
            accounts: [
              {
                id: '00000000-0000-0000-0000-000000000099',
                userName: 'ops-admin',
                emailMasked: 'op***@faranou.ir',
                isEnabled: true,
                isLockedOut: !unlocked,
                lockoutEndUtc: unlocked ? null : '2026-12-02T14:00:00Z',
                remainingSeconds: unlocked ? 0 : 900,
                failedAttemptsCurrentWindow: unlocked ? 0 : 5,
                trueLockCount30d: 2,
                lastLockReason: 'password_failures',
                lastLockedAtUtc: '2026-12-02T13:45:00Z',
              },
            ],
            events: {
              items: [
                {
                  id: 'ev-1',
                  userId: '00000000-0000-0000-0000-000000000099',
                  userName: 'ops-admin',
                  reasonCode: 'password_failures',
                  authMethod: 'password',
                  failedAttemptCount: 5,
                  progressiveLevel: 2,
                  startedAtUtc: '2026-12-02T13:45:00Z',
                  endsAtUtc: '2026-12-02T14:15:00Z',
                  durationSeconds: 1800,
                  clientIpMasked: '203.0.113.0/24',
                  deviceSummary: 'Windows · Chrome',
                  status: unlocked ? 'Unlocked' : 'ActiveLock',
                  unlockedAtUtc: unlocked ? '2026-12-02T13:50:00Z' : null,
                  unlockedByAdmin: unlocked ? 'super-admin' : null,
                  unlockMethod: unlocked ? 'admin_manual' : null,
                  unlockReason: unlocked ? 'تأیید هویت تلفنی' : null,
                },
              ],
            },
          }),
        );
      }
      if (url.endsWith('/unlock') && method === 'POST') {
        unlocked = true;
        return Promise.resolve(jsonResponse({ unlocked: true }));
      }
      if (url.startsWith('/api/admin/audit/events')) {
        return Promise.resolve(
          jsonResponse({
            totalCount: 1,
            items: [
              {
                id: 'aud-1',
                occurredAtUtc: '2026-12-02T13:50:00Z',
                actorUserId: 'u-1',
                actorUserName: 'super-admin',
                actionCode: 'vendor.auth.account.unlocked',
                category: 'authentication',
                subjectType: 'VendorAdminUser',
                subjectId: '00000000-0000-0000-0000-000000000099',
                correlationId: 'corr-1',
                previousHashPrefix: '0000000000000000',
                eventHashPrefix: 'abcdef0123456789',
              },
            ],
          }),
        );
      }
      if (url === '/api/admin/audit/integrity') {
        return Promise.resolve(
          jsonResponse({
            verifiedAtUtc: '2026-12-02T13:51:00Z',
            isValid: true,
            eventCount: 42,
            headHashPrefix: 'abcdef0123456789',
            failureCode: null,
            checkpointSinkConfigured: false,
            lastCheckpointVerifiedAtUtc: null,
            lastCheckpointFailureType: null,
          }),
        );
      }
      if (url === '/api/admin/smtp' && method === 'GET') {
        return Promise.resolve(
          jsonResponse({
            environmentName: 'Production',
            allowPlaintextDevSmtp: false,
            effectiveSource: 'database',
            effectivelyEnabled: true,
            configuration: {
              enabled: true,
              smtpHost: 'smtp.faranou.example',
              smtpPort: 587,
              securityMode: 'StartTls',
              userName: 'mailer@faranou.example',
              hasSavedPassword: true,
              fromAddress: 'security@faranou.example',
              fromDisplayName: 'Faranou Security',
              timeoutSeconds: 15,
              rowVersion: 'AQIDBA==',
            },
            deliveryLogs: [],
          }),
        );
      }
      if (url === '/api/admin/smtp/test-connection' && method === 'POST') {
        return Promise.resolve(jsonResponse({ succeeded: true, durationMs: 48, errorCode: null }));
      }
      if (url === '/api/admin/system-readiness') {
        return Promise.resolve(
          jsonResponse({
            environmentName: 'Production',
            overallHealth: 'Degraded',
            subsystems: [
              {
                code: 'offline_revocation_signing',
                title: 'امضای ابطال آفلاین مجوز (#214 / D-055)',
                status: 'OperationalPending',
                mode: 'UnavailableFailClosed',
                summary: 'طبق سیاست D-055 نیازمند HSM واقعی است.',
              },
            ],
          }),
        );
      }
      return Promise.resolve(jsonResponse({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <VendorSecurityOperations
        permissions={['vendor.administrators.manage', 'vendor.audit.read']}
      />,
    );

    // Unlock locked admin account
    fireEvent.click(await screen.findByRole('button', { name: /بازگشایی قفل/ }));
    fireEvent.change(screen.getByLabelText(/دلیل بازگشایی قفل/), {
      target: { value: 'تأیید هویت تلفنی مدیر' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'تأیید و بازگشایی قفل' }));
    expect(await screen.findByText(/قفل حساب مدیر انتخاب‌شده با ثبت در زنجیره ممیزی باز شد/)).toBeInTheDocument();

    // Audit tab
    fireEvent.click(screen.getByRole('tab', { name: /گزارش‌های امنیتی و Audit/ }));
    expect(await screen.findByText(/یکپارچگی زنجیره رمزنگاری SHA-256 تأیید شد/)).toBeInTheDocument();
    expect(screen.getByText('vendor.auth.account.unlocked')).toBeInTheDocument();

    // SMTP tab
    fireEvent.click(screen.getByRole('tab', { name: /تنظیمات SMTP و اعلان‌ها/ }));
    expect(await screen.findByDisplayValue('smtp.faranou.example')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'تست اتصال سرور SMTP' }));
    expect(await screen.findByText(/اتصال به سرور SMTP و دست‌دهی امنیتی/)).toBeInTheDocument();

    // Readiness tab
    fireEvent.click(screen.getByRole('tab', { name: /آمادگی عملیاتی زیرساخت/ }));
    expect(await screen.findByText('OperationalPending')).toBeInTheDocument();
  });

  it('lists active server-side sessions, revokes other sessions, and supports 10-minute Email OTP recovery', async () => {
    let otherRevoked = false;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/auth/antiforgery') {
        return Promise.resolve(jsonResponse({ requestToken: 'csrf-sess' }));
      }
      if (url === '/api/auth/authenticators') {
        return Promise.resolve(jsonResponse({ maxDevices: 8, devices: [] }));
      }
      if (url === '/api/auth/passkeys') {
        return Promise.resolve(jsonResponse({ passkeys: [] }));
      }
      if (url === '/api/auth/sessions') {
        return Promise.resolve(
          jsonResponse({
            idleTimeoutMinutes: 30,
            items: [
              {
                id: 'sess-current',
                isCurrent: true,
                isActive: true,
                status: 'Active',
                authMethod: 'otp',
                clientIpMasked: '198.51.100.0/24',
                browserSummary: 'Windows · Edge',
                createdAtUtc: '2026-12-02T10:00:00Z',
                lastSeenAtUtc: '2026-12-02T10:15:00Z',
                expiresAtUtc: '2026-12-02T10:45:00Z',
                revokedAtUtc: null,
                revokeReason: null,
              },
              ...(otherRevoked
                ? []
                : [
                    {
                      id: 'sess-other',
                      isCurrent: false,
                      isActive: true,
                      status: 'Active',
                      authMethod: 'passkey',
                      clientIpMasked: '203.0.113.0/24',
                      browserSummary: 'macOS · Safari',
                      createdAtUtc: '2026-12-02T09:30:00Z',
                      lastSeenAtUtc: '2026-12-02T10:05:00Z',
                      expiresAtUtc: '2026-12-02T10:35:00Z',
                      revokedAtUtc: null,
                      revokeReason: null,
                    },
                  ]),
            ],
          }),
        );
      }
      if (url === '/api/auth/sessions/revoke-others' && method === 'POST') {
        otherRevoked = true;
        return Promise.resolve(jsonResponse({ revokedCount: 1 }));
      }
      if (url === '/api/auth/recovery/email-otp/request') {
        return Promise.resolve(jsonResponse({ accepted: true, expiresInMinutes: 10 }));
      }
      if (url === '/api/auth/recovery/email-otp/complete') {
        return Promise.resolve(jsonResponse({ reset: true, mfaStillRequired: true }));
      }
      return Promise.resolve(jsonResponse({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    const { unmount } = render(
      <VendorSecurityCenter
        userName="vendor-admin"
        onProfileChanged={() => Promise.resolve()}
      />,
    );

    expect(await screen.findByText('macOS · Safari')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'خروج از همه نشست‌های دیگر' }));
    await waitFor(() => {
      expect(screen.queryByText('macOS · Safari')).not.toBeInTheDocument();
    });
    unmount();

    const onResetSuccess = vi.fn();
    render(
      <VendorAccountRecovery
        initialTab="email-otp"
        initialEmailConfigured={true}
        fetchCsrfToken={() => Promise.resolve('csrf-rec')}
        onBackToSignIn={() => {}}
        onPasswordResetSuccess={onResetSuccess}
      />,
    );

    fireEvent.change(screen.getByLabelText(/نشانی ایمیل ثبت‌شده مدیر/), {
      target: { value: 'admin@faranou.example' },
    });
    fireEvent.click(screen.getByRole('button', { name: /دریافت کد یک‌بارمصرف ۱۰ دقیقه‌ای/ }));
    expect(await screen.findByLabelText(/کد شش‌رقمی یک‌بارمصرف ایمیل/)).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText(/کد شش‌رقمی یک‌بارمصرف ایمیل/), {
      target: { value: '654321' },
    });
    fireEvent.change(screen.getByLabelText(/^گذرواژه جدید/), {
      target: { value: 'New-Strong#Vendor2026!' },
    });
    fireEvent.change(screen.getByLabelText(/تکرار گذرواژه جدید/), {
      target: { value: 'New-Strong#Vendor2026!' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'تأیید کد و ذخیره گذرواژه جدید' }));

    await waitFor(() => {
      expect(onResetSuccess).toHaveBeenCalledTimes(1);
    });
  });

  it('keeps the email recovery form available on a transient 503 instead of treating it as email-unconfigured', async () => {
    const fetchMock = vi.fn(() =>
      Promise.resolve(jsonResponse({
        errorCode: 'database_unavailable',
        userMessage: 'دسترسی به دیتابیس برقرار نشد.',
      }, 503)),
    );
    vi.stubGlobal('fetch', fetchMock);

    render(
      <VendorAccountRecovery
        initialTab="email-otp"
        initialEmailConfigured={true}
        fetchCsrfToken={() => Promise.resolve('csrf-rec')}
        onBackToSignIn={() => {}}
        onPasswordResetSuccess={() => {}}
      />,
    );

    fireEvent.change(screen.getByLabelText(/نشانی ایمیل ثبت‌شده مدیر/), {
      target: { value: 'admin@faranou.example' },
    });
    fireEvent.click(screen.getByRole('button', { name: /دریافت کد یک‌بارمصرف ۱۰ دقیقه‌ای/ }));

    // The curated server message is shown, and the form stays available so the user can retry.
    expect(await screen.findByText('دسترسی به دیتابیس برقرار نشد.')).toBeInTheDocument();
    expect(screen.getByLabelText(/نشانی ایمیل ثبت‌شده مدیر/)).toBeInTheDocument();
  });

  it('disables the email recovery form only on an explicit email_provider_unconfigured 503', async () => {
    const fetchMock = vi.fn(() =>
      Promise.resolve(jsonResponse({
        errorCode: 'email_provider_unconfigured',
        error: 'سرویس ارسال ایمیل در این محیط پیکربندی نشده است.',
      }, 503)),
    );
    vi.stubGlobal('fetch', fetchMock);

    render(
      <VendorAccountRecovery
        initialTab="email-otp"
        initialEmailConfigured={true}
        fetchCsrfToken={() => Promise.resolve('csrf-rec')}
        onBackToSignIn={() => {}}
        onPasswordResetSuccess={() => {}}
      />,
    );

    fireEvent.change(screen.getByLabelText(/نشانی ایمیل ثبت‌شده مدیر/), {
      target: { value: 'admin@faranou.example' },
    });
    fireEvent.click(screen.getByRole('button', { name: /دریافت کد یک‌بارمصرف ۱۰ دقیقه‌ای/ }));

    // The explicit email-unconfigured answer removes the form; the warning replaces the form.
    await waitFor(() => {
      expect(screen.queryByLabelText(/نشانی ایمیل ثبت‌شده مدیر/)).not.toBeInTheDocument();
    });
    expect(screen.getAllByText(/سرویس ارسال ایمیل در این محیط پیکربندی نشده است/).length).toBeGreaterThan(0);
  });
});
