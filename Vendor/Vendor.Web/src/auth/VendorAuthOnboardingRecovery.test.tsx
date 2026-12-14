import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import axe from 'axe-core';
import { afterEach, describe, expect, it, vi } from 'vitest';
import App from '../App';

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

async function expectNoAxeViolations(container: HTMLElement) {
  const results = await axe.run(container, {
    rules: {
      // jsdom does not compute layout/canvas pixel colors; contrast is verified in CSS tokens & real browser checks.
      'color-contrast': { enabled: false },
    },
  });
  expect(results.violations).toEqual([]);
}

afterEach(() => {
  cleanup();
  window.localStorage.clear();
  window.sessionStorage.clear();
  window.history.replaceState(null, '', '/');
  vi.unstubAllGlobals();
});

describe('Vendor Login 9 States, Graphical Onboarding Wizard & Account Recovery', () => {
  it('passes axe-core WCAG accessibility checks on the redesigned RTL login screen', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url === '/api/auth/me') return Promise.resolve(jsonResponse({}, 401));
        if (url === '/api/bootstrap/status') {
          return Promise.resolve(
            jsonResponse({ requiresBootstrap: false, canBootstrap: false }),
          );
        }
        return Promise.resolve(jsonResponse({}, 404));
      }),
    );

    const { container } = render(<App />);
    expect(await screen.findByRole('heading', { name: 'به پنل مرکزی وارد شوید' })).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it('handles wrong password (401), locked account (423), rate-limit (429), and server error (500) states accurately', async () => {
    let attempt = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') return Promise.resolve(jsonResponse({}, 401));
      if (url === '/api/bootstrap/status') {
        return Promise.resolve(jsonResponse({ requiresBootstrap: false, canBootstrap: false }));
      }
      if (url === '/api/auth/antiforgery') {
        return Promise.resolve(jsonResponse({ requestToken: 'csrf-1' }));
      }
      if (url === '/api/auth/password') {
        attempt += 1;
        if (attempt === 1) return Promise.resolve(jsonResponse({}, 401));
        if (attempt === 2) {
          return Promise.resolve(
            jsonResponse(
              {
                errorCode: 'account_locked',
                error: 'به دلیل تلاش‌های ناموفق متوالی، حساب به مدت ۱۵ دقیقه مسدود شد.',
              },
              423,
            ),
          );
        }
        if (attempt === 3) return Promise.resolve(jsonResponse({}, 429));
        return Promise.resolve(jsonResponse({}, 503));
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const { container } = render(<App />);

    const userInput = await screen.findByLabelText(/نام کاربری یا ایمیل/);
    const passInput = screen.getByLabelText(/^رمز عبور/);
    const submitBtn = screen.getByRole('button', { name: /ادامه و تأیید هویت/ });

    // 1) Wrong password (401)
    fireEvent.change(userInput, { target: { value: 'central.admin' } });
    fireEvent.change(passInput, { target: { value: 'WrongPassword#123' } });
    fireEvent.click(submitBtn);
    expect(await screen.findByRole('alert')).toHaveTextContent('اعتبارنامه تأیید نشد');
    expect(container.querySelector('[data-login-state="wrong-credentials"]')).toBeTruthy();

    // 2) Locked account (423)
    fireEvent.change(passInput, { target: { value: 'WrongPassword#124' } });
    fireEvent.click(submitBtn);
    expect(await screen.findByRole('alert')).toHaveTextContent(' ۱۵ دقیقه مسدود');
    expect(container.querySelector('[data-login-state="account-disabled-or-locked"]')).toBeTruthy();

    // 3) Rate limited (429)
    fireEvent.change(passInput, { target: { value: 'WrongPassword#125' } });
    fireEvent.click(submitBtn);
    expect(await screen.findByRole('alert')).toHaveTextContent('محدودیت موقت تعداد تلاش‌ها');
    expect(container.querySelector('[data-login-state="rate-limited"]')).toBeTruthy();

    // 4) Server error (503)
    fireEvent.change(passInput, { target: { value: 'WrongPassword#126' } });
    fireEvent.click(submitBtn);
    expect(await screen.findByRole('alert')).toHaveTextContent('خطای سرور مرکزی');
    expect(container.querySelector('[data-login-state="network-or-server-error"]')).toBeTruthy();
  });

  it('completes the full 4-step Central Admin Onboarding Wizard with QR code, recovery codes, Persian digits, and zero Web Storage leakage', async () => {
    const recoveryCodes = [
      'ABCD-EFGH-23',
      'JKLM-NPQR-45',
      'STUV-WXYZ-67',
      '2345-6789-AB',
      'CDEF-GHJK-MN',
      'PQRS-TUVW-XY',
      'Z234-5678-9A',
      'BCDE-FGHJ-KM',
    ];

    let bootstrapCompleted = false;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        if (bootstrapCompleted) {
          return Promise.resolve(
            jsonResponse({
              userName: 'ali.ahmadi',
              email: 'ali.ahmadi@faranou.example',
              fullName: 'علی احمدی',
              totpEnabled: true,
              recoveryCodesLeft: 8,
              mustChangePassword: false,
              permissions: ['vendor.customers.read', 'vendor.customers.manage'],
            }),
          );
        }
        return Promise.resolve(jsonResponse({}, 401));
      }
      if (url === '/api/bootstrap/status') {
        return Promise.resolve(
          jsonResponse({
            requiresBootstrap: true,
            canBootstrap: true,
            requiresOperatorSecret: false,
            deploymentPosture: 'development-loopback',
            emailProviderConfigured: false,
          }),
        );
      }
      if (url === '/api/auth/antiforgery') {
        return Promise.resolve(jsonResponse({ requestToken: 'csrf-boot' }));
      }
      if (url === '/api/bootstrap/check-username') {
        return Promise.resolve(
          jsonResponse({
            valid: true,
            available: true,
          }),
        );
      }
      if (url === '/api/bootstrap/account' && init?.method === 'POST') {
        return Promise.resolve(
          jsonResponse({
            userName: 'ali.ahmadi',
            email: 'ali.ahmadi@faranou.example',
            fullName: 'علی احمدی',
            sharedKey: 'JBSWY3DPEHPK3PXP',
            authenticatorUri:
              'otpauth://totp/Faranou%20Vendor:ali.ahmadi?secret=JBSWY3DPEHPK3PXP&issuer=Faranou%20Vendor&digits=6',
            recoveryCodes,
            emailVerificationSupported: false,
          }),
        );
      }
      if (url === '/api/bootstrap/verify-mfa' && init?.method === 'POST') {
        const parsed = JSON.parse(String(init.body)) as { code: string };
        expect(parsed.code).toBe('654321');
        return Promise.resolve(jsonResponse({ mfaVerified: true }));
      }
      if (url === '/api/bootstrap/complete' && init?.method === 'POST') {
        bootstrapCompleted = true;
        return Promise.resolve(
          jsonResponse({
            userName: 'ali.ahmadi',
            email: 'ali.ahmadi@faranou.example',
            fullName: 'علی احمدی',
            role: 'Vendor.SuperAdmin',
            mfaEnabled: true,
            recoveryCodesRemaining: 8,
            stages: [
              { key: 'account', status: 'completed' },
              { key: 'role', status: 'completed' },
              { key: 'mfa', status: 'completed' },
              { key: 'audit', status: 'completed' },
            ],
          }),
        );
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const { container } = render(<App />);

    // Welcome screen
    expect(await screen.findByRole('heading', { name: 'به فرانو خوش آمدید' })).toBeInTheDocument();
    await expectNoAxeViolations(container);

    fireEvent.click(screen.getByRole('button', { name: /راه‌اندازی اولیه فرانو/ }));

    // Step 1: Account Creation
    expect(await screen.findByRole('heading', { name: 'تعریف حساب مدیر مرکزی' })).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/نام و نام خانوادگی/), {
      target: { value: 'علی احمدی' },
    });
    fireEvent.change(screen.getByLabelText(/نشانی ایمیل سازمانی/), {
      target: { value: 'ali.ahmadi@faranou.example' },
    });
    // Auto-suggested username from email prefix
    expect(screen.getByLabelText(/نام کاربری مدیر مرکزی/)).toHaveValue('ali.ahmadi');

    fireEvent.change(screen.getByLabelText(/گذرواژهٔ مدیر مرکزی/), {
      target: { value: 'Central-Vendor!2026#Safe' },
    });
    fireEvent.change(screen.getByLabelText(/تکرار گذرواژه/), {
      target: { value: 'Central-Vendor!2026#Safe' },
    });

    await expectNoAxeViolations(container);
    fireEvent.click(screen.getByRole('button', { name: /ذخیره و تنظیم MFA/ }));

    // Step 2: Mandatory MFA + SVG QR + 8 Recovery Codes
    expect(
      await screen.findByRole('heading', { name: 'تنظیم احراز هویت دومرحله‌ای (MFA)' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('img', { name: /رمزینه QR/ })).toBeInTheDocument();
    expect(screen.getByText('ABCD-EFGH-23')).toBeInTheDocument();

    // Enter Persian digits ۶۵۴۳۲۱ and try without saving recovery codes first
    fireEvent.change(screen.getByLabelText(/کد شش‌رقمی برنامه احراز هویت/), {
      target: { value: '۶۵۴۳۲۱' },
    });
    fireEvent.click(screen.getByRole('button', { name: /تأیید MFA و ایجاد نهایی حساب/ }));
    expect(
      await screen.findByText(/ذخیره‌سازی امن کدهای بازیابی یک‌بارمصرف را تأیید کنید/),
    ).toBeInTheDocument();

    // Confirm recovery code vault checkbox and proceed
    fireEvent.click(screen.getByRole('checkbox'));
    fireEvent.click(screen.getByRole('button', { name: /تأیید MFA و ایجاد نهایی حساب/ }));

    // Step 3 -> Step 4 Summary
    expect(
      await screen.findByText('راه‌اندازی اولیه فرانو با موفقیت تکمیل شد'),
    ).toBeInTheDocument();
    expect(screen.getByText(/Vendor\.SuperAdmin/)).toBeInTheDocument();

    // Zero secrets in Web Storage
    expect(window.localStorage.length).toBe(0);
    expect(window.sessionStorage.length).toBe(0);

    // Enter Control Plane directly!
    fireEvent.click(screen.getByRole('button', { name: /ورود به مرکز کنترل فرانو/ }));
    expect(await screen.findByRole('heading', { name: 'مرکز کنترل فرانو' })).toBeInTheDocument();
  });

  it('supports single-use MFA recovery code login when Authenticator device is unavailable', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        if (fetchMock.mock.calls.some(([u]) => String(u) === '/api/auth/recovery-code/verify')) {
          return Promise.resolve(
            jsonResponse({
              userName: 'central.admin',
              totpEnabled: true,
              recoveryCodesLeft: 7,
              mustChangePassword: false,
            }),
          );
        }
        return Promise.resolve(jsonResponse({}, 401));
      }
      if (url === '/api/bootstrap/status') {
        return Promise.resolve(jsonResponse({ requiresBootstrap: false, canBootstrap: false }));
      }
      if (url === '/api/auth/antiforgery') {
        return Promise.resolve(jsonResponse({ requestToken: 'csrf-rc' }));
      }
      if (url === '/api/auth/password') {
        return Promise.resolve(jsonResponse({ requiresSecondFactor: true, method: 'totp' }));
      }
      if (url === '/api/auth/recovery-code/verify' && init?.method === 'POST') {
        return Promise.resolve(
          jsonResponse({ authenticated: true, recoveryCodesLeft: 7 }),
        );
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    render(<App />);

    fireEvent.change(await screen.findByLabelText(/نام کاربری یا ایمیل/), {
      target: { value: 'central.admin' },
    });
    fireEvent.change(screen.getByLabelText(/^رمز عبور/), {
      target: { value: 'Central-Vendor!2026#Safe' },
    });
    fireEvent.click(screen.getByRole('button', { name: /ادامه و تأیید هویت/ }));

    fireEvent.click(await screen.findByRole('button', { name: 'استفاده از کد بازیابی یک‌بارمصرف' }));
    fireEvent.change(screen.getByLabelText(/کد بازیابی یک‌بارمصرف/), {
      target: { value: 'abcd-efgh-23' },
    });
    fireEvent.click(screen.getByRole('button', { name: /تأیید و ورود به پنل/ }));

    expect(await screen.findByRole('heading', { name: 'مرکز کنترل فرانو' })).toBeInTheDocument();
  });

  it('shows honest non-fake recovery guidance when email provider is unconfigured and handles #recovery=reset links cleanly', async () => {
    window.history.replaceState(
      null,
      '',
      '/#recovery=reset&uid=user-42&token=secure-one-time-token',
    );

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/me') return Promise.resolve(jsonResponse({}, 401));
      if (url === '/api/bootstrap/status') {
        return Promise.resolve(
          jsonResponse({
            requiresBootstrap: false,
            canBootstrap: false,
            emailProviderConfigured: false,
          }),
        );
      }
      if (url === '/api/auth/antiforgery') {
        return Promise.resolve(jsonResponse({ requestToken: 'csrf-reset' }));
      }
      if (url === '/api/auth/recovery/password/confirm' && init?.method === 'POST') {
        return Promise.resolve(jsonResponse({ completed: true, mfaRequiredOnSignIn: true }));
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    render(<App />);

    // URL hash should be scrubbed immediately to avoid token exposure in history
    await waitFor(() => expect(window.location.hash).toBe(''));
    expect(await screen.findByRole('heading', { name: 'تعیین گذرواژه جدید' })).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText(/^گذرواژه جدید/), {
      target: { value: 'Rotated-Vendor!2026#Safe' },
    });
    fireEvent.change(screen.getByLabelText(/تکرار گذرواژه جدید/), {
      target: { value: 'Rotated-Vendor!2026#Safe' },
    });
    fireEvent.click(screen.getByRole('button', { name: /ذخیره گذرواژه جدید/ }));

    expect(await screen.findByRole('heading', { name: 'به پنل مرکزی وارد شوید' })).toBeInTheDocument();
    expect(screen.getByText(/گذرواژه شما با موفقیت بازنشانی شد/)).toBeInTheDocument();

    // Open recovery screen when email is NOT configured -> honest warning, no fake email send button
    fireEvent.click(screen.getByRole('button', { name: 'فراموشی رمز یا نام کاربری؟' }));
    expect(
      await screen.findByText('سرویس ارسال ایمیل در این محیط پیکربندی نشده است'),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: /ارسال پیوند بازنشانی یک‌بارمصرف/ }),
    ).not.toBeInTheDocument();
  });
});
