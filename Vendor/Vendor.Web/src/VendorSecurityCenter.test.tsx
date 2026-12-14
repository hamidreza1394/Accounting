import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { VendorSecurityCenter } from './VendorSecurityCenter';

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function jsonResponse(body: unknown, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
    text: async () => JSON.stringify(body),
  };
}

describe('VendorSecurityCenter (Multi-Authenticator, Passkey & Secret Hygiene)', () => {
  it('masks TOTP enrollment secrets by default, reveals only on click, auto-hides after 15s, and never writes Web Storage', async () => {
    const setItemSpy = vi.spyOn(Storage.prototype, 'setItem');
    const onProfileChanged = vi.fn().mockResolvedValue(undefined);

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/authenticators' && (!init || !init.method || init.method === 'GET')) {
        return Promise.resolve(
          jsonResponse({
            devices: [
              {
                id: 'dev-1',
                deviceName: 'گوشی اصلی',
                isEnabled: true,
                createdAtUtc: '2026-12-01T08:00:00Z',
                lastUsedAtUtc: '2026-12-02T09:30:00Z',
                rowVersion: 'AQIDBAUGBwg=',
              },
            ],
            maxDevices: 8,
          }),
        );
      }
      if (url === '/api/auth/passkeys') {
        return Promise.resolve(jsonResponse({ passkeys: [] }));
      }
      if (url === '/api/auth/antiforgery') {
        return Promise.resolve(jsonResponse({ requestToken: 'csrf-sec-1' }));
      }
      if (url === '/api/auth/authenticators/setup' && init?.method === 'POST') {
        return Promise.resolve(
          jsonResponse({
            pendingId: 'pending-2',
            deviceName: 'آیفون پشتیبان',
            sharedKey: 'JBSWY3DPEHPK3PXP',
            authenticatorUri:
              'otpauth://totp/Faranou%20Vendor:admin?secret=JBSWY3DPEHPK3PXP&issuer=Faranou%20Vendor&digits=6',
            expiresInSeconds: 600,
          }),
        );
      }
      if (url === '/api/auth/authenticators/confirm' && init?.method === 'POST') {
        return Promise.resolve(
          jsonResponse({
            enabled: true,
            device: {
              id: 'dev-2',
              deviceName: 'آیفون پشتیبان',
              isEnabled: true,
              createdAtUtc: '2026-12-02T12:00:00Z',
              lastUsedAtUtc: '2026-12-02T12:00:00Z',
              rowVersion: 'BwgBAgMEBQY=',
            },
          }),
        );
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    render(
      <VendorSecurityCenter
        userName="central.admin"
        email="admin@faranou.example"
        recoveryCodesLeft={8}
        onProfileChanged={onProfileChanged}
      />,
    );

    expect(await screen.findByText('گوشی اصلی')).toBeInTheDocument();

    // When only 1 factor exists, the delete button is disabled to protect the last MFA factor
    const singleDeleteBtn = screen.getByRole('button', { name: 'حذف گوشی اصلی' });
    expect(singleDeleteBtn).toBeDisabled();

    // Start adding second phone
    fireEvent.click(screen.getByRole('button', { name: /افزودن گوشی جدید/ }));
    fireEvent.change(await screen.findByLabelText(/نام دستگاه/), {
      target: { value: 'آیفون پشتیبان' },
    });
    fireEvent.click(screen.getByRole('button', { name: /ادامه و نمایش رمزینه QR/ }));

    // QR is shown, secret is masked by default
    expect(await screen.findByRole('img', { name: /رمزینه QR/ })).toBeInTheDocument();
    expect(screen.getByText('•••• •••• •••• ••••')).toBeInTheDocument();
    expect(screen.queryByText('JBSWY3DPEHPK3PXP')).not.toBeInTheDocument();

    // Switch to fake timers to verify 15-second auto-hide after explicit user reveal
    vi.useFakeTimers();
    // Keep the click and its queued React commit in the same fake-timer act. On loaded Windows
    // workers, asserting between the click and that commit could observe the still-masked secret.
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: /نمایش موقت کلید احراز هویت/ }));
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(screen.getByText('JBSWY3DPEHPK3PXP')).toBeInTheDocument();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(15_000);
    });
    expect(screen.queryByText('JBSWY3DPEHPK3PXP')).not.toBeInTheDocument();
    expect(screen.getByText('•••• •••• •••• ••••')).toBeInTheDocument();
    vi.useRealTimers();

    // Confirm with Persian digits
    fireEvent.change(screen.getByLabelText(/کد شش‌رقمی تولیدشده روی همین گوشی/), {
      target: { value: '۱۲۳۴۵۶' },
    });
    fireEvent.click(screen.getByRole('button', { name: /تأیید و فعال‌سازی دستگاه/ }));

    expect(
      await screen.findByText(/برنامه احراز هویت «آیفون پشتیبان» با کلید مستقل فعال شد/),
    ).toBeInTheDocument();
    expect(onProfileChanged).toHaveBeenCalled();
    expect(setItemSpy).not.toHaveBeenCalled();
  });

  it('renames and independently deletes one phone without affecting other active devices or passkeys', async () => {
    let devices = [
      {
        id: 'dev-1',
        deviceName: 'گوشی سامسونگ',
        isEnabled: true,
        createdAtUtc: '2026-12-01T08:00:00Z',
        lastUsedAtUtc: '2026-12-02T09:00:00Z',
        rowVersion: 'AQIDBAUGBwg=',
      },
      {
        id: 'dev-2',
        deviceName: 'گوشی شیائومی پشتیبان',
        isEnabled: true,
        createdAtUtc: '2026-12-01T10:00:00Z',
        lastUsedAtUtc: null,
        rowVersion: 'CQoLDA0ODxA=',
      },
    ];

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/authenticators' && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse({ devices, maxDevices: 8 }));
      }
      if (url === '/api/auth/passkeys') {
        return Promise.resolve(
          jsonResponse({
            passkeys: [
              {
                credentialId: 'Y3JlZC0x',
                name: 'YubiKey 5C',
                createdAtUtc: '2026-12-01T11:00:00Z',
                isBackedUp: false,
                isBackupEligible: false,
                isUserVerified: true,
                transports: ['usb'],
              },
            ],
          }),
        );
      }
      if (url === '/api/auth/antiforgery') {
        return Promise.resolve(jsonResponse({ requestToken: 'csrf-2' }));
      }
      if (url === '/api/auth/authenticators/dev-2/rename' && init?.method === 'POST') {
        const body = JSON.parse(String(init.body)) as { deviceName: string };
        devices = devices.map(d => (d.id === 'dev-2' ? { ...d, deviceName: body.deviceName } : d));
        return Promise.resolve(jsonResponse({ renamed: true }));
      }
      if (url.startsWith('/api/auth/authenticators/dev-1') && init?.method === 'DELETE') {
        devices = devices.filter(d => d.id !== 'dev-1');
        return Promise.resolve(jsonResponse({ removed: true }));
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    render(
      <VendorSecurityCenter
        userName="central.admin"
        email="admin@faranou.example"
        recoveryCodesLeft={6}
        onProfileChanged={vi.fn().mockResolvedValue(undefined)}
      />,
    );

    expect(await screen.findByText('گوشی سامسونگ')).toBeInTheDocument();
    expect(screen.getByText('گوشی شیائومی پشتیبان')).toBeInTheDocument();
    expect(screen.getByText('YubiKey 5C')).toBeInTheDocument();

    // Rename second phone
    fireEvent.click(screen.getByRole('button', { name: 'تغییر نام گوشی شیائومی پشتیبان' }));
    const renameInput = await screen.findByLabelText(/نام جدید دستگاه/);
    fireEvent.change(renameInput, { target: { value: 'گوشی دوم دفتر' } });
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره نام جدید' }));
    expect(await screen.findByText('گوشی دوم دفتر')).toBeInTheDocument();

    // Delete first phone independently
    fireEvent.click(screen.getByRole('button', { name: 'حذف گوشی سامسونگ' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.click(within(dialog).getByRole('button', { name: /بله، این دستگاه حذف شود/ }));

    expect(
      await screen.findByText(/دستگاه «گوشی سامسونگ» حذف شد؛ سایر گوشی‌های ثبت‌شده بدون تغییر فعال هستند/),
    ).toBeInTheDocument();
    expect(screen.queryByText('گوشی سامسونگ')).not.toBeInTheDocument();
    expect(screen.getByText('گوشی دوم دفتر')).toBeInTheDocument();
    expect(screen.getByText('YubiKey 5C')).toBeInTheDocument();
  });
});
