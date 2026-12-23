import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { LicenseSubsystems } from './LicenseSubsystems';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status });
const license = { id: 'l1', number: 'LIC-1', rowVersion: 'r', subsystems: ['finance'] };

describe('LicenseSubsystems', () => {
  afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

  it('sends the chosen subsystems and offers the new lock file', async () => {
    const fetchMock = vi.fn(async (url: string, _init?: RequestInit) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetchMock);
    render(<LicenseSubsystems license={license} onClose={vi.fn()} />);
    fireEvent.click(screen.getByLabelText('فروش'));
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره و ساخت قفل جدید' }));
    expect(screen.getByRole('group', { name: 'تأیید تغییر زیرسیستم‌ها' })).toHaveTextContent('اضافه می‌شود: فروش');
    expect(fetchMock).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole('button', { name: 'تأیید و ساخت قفل جدید' }));

    expect(await screen.findByRole('button', { name: 'دریافت فایل قفل' })).toBeInTheDocument();
    const [url, init] = fetchMock.mock.calls[1]!;
    expect(url).toBe('/api/vendor/licenses/l1/subsystems');
    expect(JSON.parse(String(init?.body))).toEqual({ rowVersion: 'r', subsystems: ['finance', 'sales'] });
  });

  it('shows why the server refused', async () => {
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : json({ error: 'amendment_pending' }, 409)));
    render(<LicenseSubsystems license={license} onClose={vi.fn()} />);
    fireEvent.click(screen.getByLabelText('فروش'));
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره و ساخت قفل جدید' }));
    fireEvent.click(screen.getByRole('button', { name: 'تأیید و ساخت قفل جدید' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Amendment');
  });

  it('offers the stored lock without requiring another change', () => {
    render(<LicenseSubsystems license={license} onClose={vi.fn()} />);
    expect(screen.getByRole('button', { name: 'دریافت فایل قفل فعلی' })).toBeEnabled();
  });

  it('shows a code that is not sold here and saves only after it is removed', async () => {
    const fetchMock = vi.fn(async (url: string, _init?: RequestInit) =>
      url === '/api/auth/antiforgery' ? json({ requestToken: 't' }) : new Response(null, { status: 204 }));
    vi.stubGlobal('fetch', fetchMock);
    render(<LicenseSubsystems license={{ ...license, subsystems: ['finance', 'legacy_code'] }} onClose={vi.fn()} />);
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره و ساخت قفل جدید' }));
    expect(screen.getByRole('alert')).toHaveTextContent('پشتیبانی نمی‌شود');

    fireEvent.click(screen.getByLabelText(/legacy_code/));
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره و ساخت قفل جدید' }));
    fireEvent.click(screen.getByRole('button', { name: 'تأیید و ساخت قفل جدید' }));
    await screen.findByRole('button', { name: 'دریافت فایل قفل' });
    expect(JSON.parse(String(fetchMock.mock.calls[1]![1]?.body))).toEqual({ rowVersion: 'r', subsystems: ['finance'] });
  });
});
