import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { LicenseActivationPage } from './LicenseActivationPage';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body?: unknown, status = 200) {
	return { ok: status >= 200 && status < 300, status, json: async () => body };
}

const pristine = { phase: 'unlicensed', deploymentMode: 'dedicated', localClient: true, installationConfigured: true, softwareKeyConsentRequired: false, cloudBlocked: false };
const antiforgery = { headerName: 'X-XSRF-TOKEN', requestToken: 'csrf-1' };
const allowed = new Set([
	'/api/v1/licensing/activation/state',
	'/api/v1/provisioning/enrollment/antiforgery',
	'/api/v1/licensing/activation',
	'/api/v1/provisioning/enrollment/complete',
]);

function stubFetch(handler: (url: string, init?: RequestInit) => unknown, calls: string[] = []) {
	vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
		const url = String(input);
		calls.push(url);
		const result = handler(url, init);
		if (result === undefined) throw new Error(`Unexpected request: ${url}`);
		return result;
	}));
	return calls;
}

describe('First activation flow (anonymous)', () => {
	it('uses only anonymous endpoints (no session/profile bootstrap) and shows the upload form', async () => {
		const calls = stubFetch((url) => {
			if (url === '/api/v1/licensing/activation/state') return response(pristine);
			if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
		});
		render(<LicenseActivationPage />);
		expect(await screen.findByRole('heading', { level: 2, name: 'فعال‌سازی مجوز' })).toBeTruthy();
		for (const url of calls) expect(allowed.has(url)).toBe(true);
	});

	it('activates, sets the admin password and then offers the login page', async () => {
		const posted: Record<string, unknown> = {};
		stubFetch((url, init) => {
			if (url === '/api/v1/licensing/activation/state') return response(pristine);
			if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
			if (url === '/api/v1/licensing/activation' && init?.method === 'POST') {
				posted.activation = JSON.parse(String(init.body));
				expect((init.headers as Record<string, string>)['X-XSRF-TOKEN']).toBe('csrf-1');
				return response({ alreadyActivated: false, companies: [{ companyReference: 'c1', companyName: 'شرکت نمونه', initialAdminUserName: 'admin.one', enrollmentToken: 'T'.repeat(43) }] });
			}
			if (url === '/api/v1/provisioning/enrollment/complete' && init?.method === 'POST') {
				posted.complete = JSON.parse(String(init.body));
				return response(undefined, 204);
			}
		});
		render(<LicenseActivationPage />);
		const paste = await screen.findByLabelText('محتوای بسته مجوز');
		fireEvent.change(paste, { target: { value: '{"formatVersion":1}' } });
		await waitFor(() => expect((screen.getByRole('button', { name: 'فعال‌سازی مجوز' }) as HTMLButtonElement).disabled).toBe(false));
		fireEvent.click(screen.getByRole('button', { name: 'فعال‌سازی مجوز' }));

		expect(await screen.findByText('مجوز فعال شد')).toBeTruthy();
		expect(posted.activation).toEqual({ bundleJson: '{"formatVersion":1}', confirmSoftwareProviderRisk: false });
		expect(screen.queryByText('رفتن به صفحه ورود')).toBeNull();

		// Built at run time so no credential-shaped literal is committed.
		const password = ['Aa1', '!', Math.random().toString(36).slice(2, 12), 'zQ'].join('');
		fireEvent.change(screen.getByLabelText(/گذرواژه جدید/), { target: { value: password } });
		fireEvent.change(screen.getByLabelText('تکرار گذرواژه'), { target: { value: password } });
		fireEvent.click(screen.getByRole('button', { name: 'تعیین گذرواژه مدیر' }));

		const login = await screen.findByText('رفتن به صفحه ورود');
		expect(login.getAttribute('href')).toBe('/Account/Login');
		expect(posted.complete).toEqual({ username: 'admin.one', enrollmentToken: 'T'.repeat(43), newPassword: password });
	});

	it('maps a server error code to Persian guidance without echoing details', async () => {
		stubFetch((url, init) => {
			if (url === '/api/v1/licensing/activation/state') return response(pristine);
			if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
			if (url === '/api/v1/licensing/activation' && init?.method === 'POST') return response({ detail: 'offline_revocation_unavailable' }, 503);
		});
		render(<LicenseActivationPage />);
		const paste = await screen.findByLabelText('محتوای بسته مجوز');
		fireEvent.change(paste, { target: { value: '{"a":1}' } });
		await waitFor(() => expect((screen.getByRole('button', { name: 'فعال‌سازی مجوز' }) as HTMLButtonElement).disabled).toBe(false));
		fireEvent.click(screen.getByRole('button', { name: 'فعال‌سازی مجوز' }));
		expect(await screen.findByText(/وضعیت ابطال آفلاین در دسترس نیست/)).toBeTruthy();
	});

	it('never shows raw 5xx body text for first activation', async () => {
		stubFetch((url, init) => {
			if (url === '/api/v1/licensing/activation/state') return response(pristine);
			if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
			if (url === '/api/v1/licensing/activation' && init?.method === 'POST') {
				return response({ detail: 'offline_revocation_unavailable', title: 'SqlException: Login failed for user sa' }, 503);
			}
		});
		render(<LicenseActivationPage />);
		const paste = await screen.findByLabelText('محتوای بسته مجوز');
		fireEvent.change(paste, { target: { value: '{"a":1}' } });
		await waitFor(() => expect((screen.getByRole('button', { name: 'فعال‌سازی مجوز' }) as HTMLButtonElement).disabled).toBe(false));
		fireEvent.click(screen.getByRole('button', { name: 'فعال‌سازی مجوز' }));
		expect(await screen.findByText(/وضعیت ابطال آفلاین در دسترس نیست/)).toBeTruthy();
		expect(screen.queryByText(/SqlException/)).toBeNull();
		expect(screen.queryByText(/Login failed/)).toBeNull();
	});

	it('rejects non-JSON locally without any activation POST', async () => {
		const calls = stubFetch((url) => {
			if (url === '/api/v1/licensing/activation/state') return response(pristine);
			if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
		});
		render(<LicenseActivationPage />);
		const paste = await screen.findByLabelText('محتوای بسته مجوز');
		fireEvent.change(paste, { target: { value: 'not json' } });
		await waitFor(() => expect((screen.getByRole('button', { name: 'فعال‌سازی مجوز' }) as HTMLButtonElement).disabled).toBe(false));
		fireEvent.click(screen.getByRole('button', { name: 'فعال‌سازی مجوز' }));
		expect(await screen.findByText(/فایل فعال‌سازی معتبر نیست/)).toBeTruthy();
		expect(calls).not.toContain('/api/v1/licensing/activation');
	});

	it('explains what is missing when nothing is chosen and sends nothing', async () => {
		const calls = stubFetch((url) => {
			if (url === '/api/v1/licensing/activation/state') return response(pristine);
			if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
		});
		render(<LicenseActivationPage />);
		await screen.findByLabelText('محتوای بسته مجوز');
		await waitFor(() => expect((screen.getByRole('button', { name: 'فعال‌سازی مجوز' }) as HTMLButtonElement).disabled).toBe(false));
		fireEvent.click(screen.getByRole('button', { name: 'فعال‌سازی مجوز' }));
		expect(await screen.findByText('ابتدا فایل فعال‌سازی را انتخاب کنید یا محتوای آن را وارد کنید.')).toBeTruthy();
		expect(calls).not.toContain('/api/v1/licensing/activation');
	});

	it('shows only Persian customer text on the first activation page', async () => {
		stubFetch((url) => {
			if (url === '/api/v1/licensing/activation/state') return response({ ...pristine, softwareKeyConsentRequired: true });
			if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
		});
		const { container } = render(<LicenseActivationPage />);
		await screen.findByLabelText('محتوای بسته مجوز');
		expect(screen.getByRole('checkbox')).toBeTruthy();
		const text = container.textContent ?? '';
		for (const banned of ['No file chosen', 'license_missing', 'fail-closed', 'revocation-aware', 'Installation Identity', 'PKCS', 'Signing Provider', 'TPM', 'localhost']) {
			expect(text).not.toContain(banned);
		}
	});

	it('rejects a chosen file that is not JSON before any activation request', async () => {
		const calls = stubFetch((url) => {
			if (url === '/api/v1/licensing/activation/state') return response(pristine);
			if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
		});
		const { container } = render(<LicenseActivationPage />);
		await screen.findByLabelText('محتوای بسته مجوز');
		const input = container.querySelector('input[type=file]') as HTMLInputElement;
		fireEvent.change(input, { target: { files: [new File(['hello'], 'broken.json', { type: 'application/json' })] } });
		expect(await screen.findByText(/فایل فعال‌سازی معتبر نیست/)).toBeTruthy();
		expect(screen.queryByText('broken.json')).toBeNull();
		expect(calls).not.toContain('/api/v1/licensing/activation');
	});

	it('explains a missing security token in Persian and sends no activation request', async () => {
		const calls = stubFetch((url) => {
			if (url === '/api/v1/licensing/activation/state') return response(pristine);
			if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(undefined, 503);
		});
		render(<LicenseActivationPage />);
		const paste = await screen.findByLabelText('محتوای بسته مجوز');
		fireEvent.change(paste, { target: { value: '{"a":1}' } });
		fireEvent.click(screen.getByRole('button', { name: 'فعال‌سازی مجوز' }));
		expect(await screen.findByText(/توکن امنیتی صفحه نامعتبر است/)).toBeTruthy();
		expect(calls).not.toContain('/api/v1/licensing/activation');
	});

	it('tells a non-local browser to open the page on the server', async () => {
		stubFetch((url) => { if (url === '/api/v1/licensing/activation/state') return response({ ...pristine, localClient: false }); });
		render(<LicenseActivationPage />);
		expect(await screen.findByText(/فعال‌سازی فقط روی خود سرور انجام می‌شود/)).toBeTruthy();
	});

	it('shows the controlled blocked message for Cloud', async () => {
		stubFetch((url) => { if (url === '/api/v1/licensing/activation/state') return response({ ...pristine, cloudBlocked: true, deploymentMode: 'cloud' }); });
		render(<LicenseActivationPage />);
		expect(await screen.findByText(/فعال‌سازی نصب ابری هنوز در دسترس نیست/)).toBeTruthy();
	});

	it('falls back to the Infrastructure screen when the feature is off (404)', async () => {
		stubFetch((url) => {
			if (url === '/api/v1/licensing/activation/state') return response(undefined, 404);
			if (url === '/api/v1/licensing/status') return response({ state: 'active', deploymentMode: 'dedicated', license: null });
			if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
		});
		render(<LicenseActivationPage />);
		expect(await screen.findByRole('heading', { level: 1, name: 'فعال‌سازی مجوز فرانو' })).toBeTruthy();
		expect(await screen.findByText(/جزئیات مجوز فقط برای حساب زیرساخت/)).toBeTruthy();
	});
});
