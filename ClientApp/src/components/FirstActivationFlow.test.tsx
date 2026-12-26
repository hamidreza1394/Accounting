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
        '/api/v1/licensing/activation/inspect',
        '/api/v1/provisioning/enrollment/complete',
]);

function stubFetch(handler: (url: string, init?: RequestInit) => unknown, calls: string[] = []) {
        vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
                const url = String(input);
                calls.push(url);
                // Unless a test says otherwise the file is an older one, which needs no administrator.
                const result = handler(url, init) ??
                        (url === '/api/v1/licensing/activation/inspect' ? response({ companyName: 'شرکت نمونه', requiresAdministrator: false }) : undefined);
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
                fireEvent.change(screen.getByLabelText(/^گذرواژه جدید/), { target: { value: password } });
                fireEvent.change(screen.getByLabelText(/^تکرار گذرواژه/), { target: { value: password } });
                fireEvent.click(screen.getByRole('button', { name: 'تعیین گذرواژه مدیر' }));

                const login = await screen.findByText('رفتن به صفحه ورود');
                expect(login.getAttribute('href')).toBe('/Account/Login');
                expect(posted.complete).toEqual({ username: 'admin.one', enrollmentToken: 'T'.repeat(43), newPassword: password });
        });

        it('asks for the administrator of a new file and activates without any token step', async () => {
                let posted: { administrator?: unknown } = {};
                const calls = stubFetch((url, init) => {
                        if (url === '/api/v1/licensing/activation/state') return response(pristine);
                        if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
                        if (url === '/api/v1/licensing/activation/inspect') return response({ companyName: 'شرکت آزمایشی', requiresAdministrator: true });
                        if (url === '/api/v1/licensing/activation' && init?.method === 'POST') {
                                posted = JSON.parse(String(init.body));
                                return response({ alreadyActivated: false, companies: [{ companyReference: 'c1', companyName: 'شرکت آزمایشی', initialAdminUserName: 'local.admin' }] });
                        }
                });
                const { container } = render(<LicenseActivationPage />);
                await screen.findByLabelText('محتوای بسته مجوز');
                const input = container.querySelector('input[type=file]') as HTMLInputElement;
                fireEvent.change(input, { target: { files: [new File(['{"a":1}'], 'activation.json', { type: 'application/json' })] } });
                expect(await screen.findByText('شرکت آزمایشی')).toBeTruthy();
                expect(calls).not.toContain('/api/v1/licensing/activation');

                const password = ['Aa1', '!', Math.random().toString(36).slice(2, 12), 'zQ'].join('');
                fireEvent.change(screen.getByLabelText(/^نام کاربری/), { target: { value: 'local.admin' } });
                fireEvent.change(screen.getByLabelText(/^ایمیل/), { target: { value: 'local.admin@example.test' } });
                fireEvent.change(screen.getByLabelText(/^گذرواژه/), { target: { value: password } });
                fireEvent.change(screen.getByLabelText(/^تکرار گذرواژه/), { target: { value: `${password}x` } });
                const button = screen.getByRole('button', { name: 'فعال‌سازی مجوز' });
                fireEvent.click(button);
                expect(await screen.findByText(/تکرار گذرواژه با گذرواژه یکسان نیست/)).toBeTruthy();
                expect(calls).not.toContain('/api/v1/licensing/activation');

                fireEvent.change(screen.getByLabelText(/^تکرار گذرواژه/), { target: { value: password } });
                await waitFor(() => expect((button as HTMLButtonElement).disabled).toBe(false));
                fireEvent.click(button);

                const login = await screen.findByText('رفتن به صفحه ورود');
                expect(login.getAttribute('href')).toBe('/Account/Login');
                expect(posted.administrator).toEqual({ userName: 'local.admin', email: 'local.admin@example.test', password });
                expect(screen.queryByRole('button', { name: 'تعیین گذرواژه مدیر' })).toBeNull();
                expect(calls).not.toContain('/api/v1/provisioning/enrollment/complete');
        });

        it.each([
                ['provisioning_package_expired', /مهلت استفاده از این فایل گذشته است/],
                ['provisioning_package_not_yet_valid', /ساعت سرور از زمان صدور فایل عقب‌تر است/],
                ['provisioning_installation_mismatch', /برای نصب دیگری صادر شده است/],
                ['provisioning_trusted_key_unknown', /به آن اعتماد ندارد/],
                ['provisioning_signature_invalid', /دست‌کاری شده است/],
        ])('explains an inspection refusal %s and sends no activation', async (code, message) => {
                const calls = stubFetch((url) => {
                        if (url === '/api/v1/licensing/activation/state') return response(pristine);
                        if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
                        if (url === '/api/v1/licensing/activation/inspect') return response({ detail: code }, 400);
                });
                render(<LicenseActivationPage />);
                const paste = await screen.findByLabelText('محتوای بسته مجوز');
                fireEvent.change(paste, { target: { value: '{"a":1}' } });
                fireEvent.click(screen.getByRole('button', { name: 'فعال‌سازی مجوز' }));
                expect(await screen.findByText(message)).toBeTruthy();
                expect(calls).not.toContain('/api/v1/licensing/activation');
        });

        it('shows the software-key risk only when the server asks, and resubmits with the consent', async () => {
                const posted: { confirmSoftwareProviderRisk?: boolean }[] = [];
                stubFetch((url, init) => {
                        if (url === '/api/v1/licensing/activation/state') return response(pristine);
                        if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
                        if (url === '/api/v1/licensing/activation/inspect') return response({ companyName: 'شرکت آزمایشی', requiresAdministrator: false });
                        if (url === '/api/v1/licensing/activation' && init?.method === 'POST') {
                                posted.push(JSON.parse(String(init.body)));
                                return posted.length === 1
                                        ? response({ detail: 'software_provider_explicit_consent_required' }, 400)
                                        : response({ alreadyActivated: false, companies: [] });
                        }
                });
                render(<LicenseActivationPage />);
                const paste = await screen.findByLabelText('محتوای بسته مجوز');
                fireEvent.change(paste, { target: { value: '{"a":1}' } });
                expect(screen.queryByRole('checkbox')).toBeNull();
                const button = screen.getByRole('button', { name: 'فعال‌سازی مجوز' });
                fireEvent.click(button);

                const checkbox = await screen.findByRole('checkbox');
                expect(screen.getByText(/کلید سخت‌افزاری داخل تراشهٔ امنیتی می‌ماند/)).toBeTruthy();
                fireEvent.click(checkbox);
                await waitFor(() => expect((button as HTMLButtonElement).disabled).toBe(false));
                fireEvent.click(button);

                expect(await screen.findByText('رفتن به صفحه ورود')).toBeTruthy();
                expect(posted.map((body) => body.confirmSoftwareProviderRisk)).toEqual([false, true]);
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
                // The anonymous one-file activation is server-only; the operator screen stays reachable with
                // the scoped local-only guidance next to it.
                expect(await screen.findByText(/فعال‌سازی بدون ورود فقط روی خود سرور انجام می‌شود/)).toBeTruthy();
                expect(screen.getByRole('button', { name: 'فعال‌سازی مجوز' })).toBeTruthy();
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

describe('the local bootstrap credential gate (D-171)', () => {
        const required = { ok: false, status: 403, json: async () => ({ detail: 'activation_bootstrap_required' }) };

        it('still offers the operator sign-in and import path it does not protect', async () => {
                stubFetch((url) => {
                        if (url === '/api/v1/licensing/activation/state') return required;
                });
                render(<LicenseActivationPage />);

                expect(await screen.findByRole('form', { name: 'اعتبارسنجی دسترسی محلی' })).toBeTruthy();
                // Neither the operator sign-in nor the authenticated import needs the anonymous flow.
                const link = screen.getByRole('link', { name: 'ورود با حساب اپراتور نصب' });
                expect(link.getAttribute('href')).toBe('/Account/Login?ReturnUrl=%2Flicensing%2Factivation');
        });

        it('names the configured token directory instead of promising one fixed path', async () => {
                stubFetch((url) => {
                        if (url === '/api/v1/licensing/activation/state') return required;
                });
                render(<LicenseActivationPage />);

                expect(await screen.findByText(/Licensing:FirstActivation:BootstrapTokenDirectory/)).toBeTruthy();
                expect(await screen.findByText(/Licensing:DataDirectory/)).toBeTruthy();
        });
});

describe('a Vendor file that is only a part of the activation', () => {
        it.each([
                ['lock', { kid: 'k', algorithm: 'a', payloadJson: '{}', signatureBase64: 's' }, /«فایل قفل»/],
                ['company setup', { keyId: 'k', algorithm: 'a', payloadJson: '{}', signatureBase64: 's' }, /«فایل راه‌اندازی شرکت»/],
        ])('names the %s file and sends nothing', async (_name, content, expected) => {
                const calls = stubFetch((url) => {
                        if (url === '/api/v1/licensing/activation/state') return response(pristine);
                        if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(antiforgery);
                });
                const { container } = render(<LicenseActivationPage />);
                await screen.findByRole('heading', { level: 2, name: 'فعال‌سازی مجوز' });
                const input = container.querySelector('input[type="file"]') as HTMLInputElement;
                fireEvent.change(input, { target: { files: [new File([JSON.stringify(content)], 'file.json', { type: 'application/json' })] } });

                expect(await screen.findByText(expected)).toBeTruthy();
                expect(calls).not.toContain('/api/v1/licensing/activation/inspect');
        });
});
