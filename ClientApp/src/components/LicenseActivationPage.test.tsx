import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { LicenseActivationPage } from './LicenseActivationPage';

// Multi-step async flows (status → antiforgery → POST) can exceed the 1000 ms default under CI load; assertions are unchanged.
beforeAll(() => { configure({ asyncUtilTimeout: 5000 }); });

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body?: unknown, status = 200) {
        return {
                ok: status >= 200 && status < 300,
                status,
                json: async () => body,
        };
}

/**
 * The page fetches its anti-forgery token asynchronously on mount; submitting before the token state is set
 * produces "token not ready" (a real race that only shows under slow CI). Wait for the token request and flush
 * the resulting state update before the test clicks submit.
 */
async function antiforgeryReady(fetchMock: ReturnType<typeof vi.fn>) {
        await waitFor(() => expect(fetchMock.mock.calls.some((call) => String(call[0]) === '/api/v1/provisioning/enrollment/antiforgery')).toBe(true));
        await act(async () => { await new Promise((resolve) => setTimeout(resolve, 0)); });
}

const unlicensedStatus = { state: 'unlicensed', deploymentMode: 'dedicated', status: null, errorCode: null, license: null };
const activeStatus = {
        state: 'active',
        deploymentMode: 'dedicated',
        status: 'Active',
        errorCode: null,
        license: { licenseId: 'license-1', sequence: 2, productCode: 'finance', expiresAtUtc: '2027-03-20T00:00:00Z', maxCompanies: 3, subsystems: ['finance'] },
};

const pastedLabel = 'محتوای بسته مجوز';
const activateButton = () => screen.getByRole('button', { name: 'فعال‌سازی مجوز' }) as HTMLButtonElement;

type Routes = {
        status?: () => unknown | Promise<unknown>;
        import?: (init: RequestInit) => unknown | Promise<unknown>;
};

/** A fetch mock for the page: the anonymous first-activation surface is closed (404), the rest is routed per test. */
function mockFetch(routes: Routes = {}) {
        const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
                const url = String(input);
                if (url === '/api/v1/licensing/activation/state') return response(null, 404);
                if (url === '/api/v1/licensing/status') return (routes.status ? routes.status() : response(unlicensedStatus));
                if (url === '/api/v1/provisioning/enrollment/antiforgery') return response({ headerName: 'X-XSRF-TOKEN', requestToken: 'csrf-activation' });
                if (url === '/api/v1/licensing/import' && init?.method === 'POST') {
                        if (!routes.import) throw new Error('import must not be called in this test');
                        return routes.import(init);
                }
                throw new Error(`Unexpected request: ${url}`);
        });
        vi.stubGlobal('fetch', fetchMock);
        return fetchMock;
}

const importCalls = (fetchMock: ReturnType<typeof vi.fn>) => fetchMock.mock.calls.filter(([url]) => String(url) === '/api/v1/licensing/import');
const fileInput = (container: HTMLElement) => container.querySelector('input[type="file"]') as HTMLInputElement;

async function pasteEnvelope(value: string) {
        const box = await screen.findByLabelText(pastedLabel);
        fireEvent.change(box, { target: { value } });
        return box as HTMLTextAreaElement;
}

describe('License activation page', { timeout: 20000 }, () => {
        it('shows the reference design texts and the no-license state with its guidance', async () => {
                mockFetch();
                render(<LicenseActivationPage />);

                expect(await screen.findByRole('heading', { level: 1, name: 'فعال‌سازی مجوز فرانو' })).toBeTruthy();
                expect(screen.getByText('برای استفاده کامل از امکانات نرم‌افزار، ابتدا مجوز خود را فعال کنید.')).toBeTruthy();
                expect(await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' })).toBeTruthy();
                expect(screen.getByText('مجوز معتبری برای این نصب شناسایی نشده است. برای فعال‌سازی، فایل مجوز صادرشده را ارائه کنید.')).toBeTruthy();
                expect(screen.getByText('فاقد مجوز معتبر')).toBeTruthy();
                expect(screen.getByText('غیرفعال')).toBeTruthy();
                expect(screen.getByText('اختصاصی')).toBeTruthy();
                expect(screen.getByRole('button', { name: 'به‌روزرسانی وضعیت' })).toBeTruthy();
                expect(screen.getByText('فایل مجوز را انتخاب کنید')).toBeTruthy();
                expect(screen.getByText('یا')).toBeTruthy();
                expect(screen.getByRole('heading', { level: 2, name: 'فعال‌سازی مجوز' })).toBeTruthy();
                expect(screen.getByText('فایل مجوز صادرشده از طرف شرکت فرانو را انتخاب کنید یا محتوای آن را در کادر زیر وارد نمایید.')).toBeTruthy();
                expect(screen.getByRole('heading', { level: 2, name: 'امنیت و آرامش خاطر' })).toBeTruthy();
                expect(screen.getByText('اعتبارسنجی خودکار')).toBeTruthy();
                expect(screen.getByText('فعال‌سازی سریع')).toBeTruthy();
                expect(screen.getByText('پشتیبانی مطمئن')).toBeTruthy();
        });

        it('does not claim "no license" before the status has been read', async () => {
                let release: ((value: unknown) => void) | undefined;
                mockFetch({ status: () => new Promise((resolve) => { release = resolve; }) });
                render(<LicenseActivationPage />);

                expect(await screen.findByRole('heading', { level: 2, name: 'در حال دریافت وضعیت مجوز...' })).toBeTruthy();
                expect(screen.queryByRole('heading', { level: 2, name: 'مجوز فعال نیست' })).toBeNull();
                // The page renders before its effects run; release only after the status request has installed the resolver.
                await waitFor(() => expect(release).toBeDefined());
                release?.(response(activeStatus));
                expect(await screen.findByRole('heading', { level: 2, name: 'مجوز با موفقیت فعال شد' })).toBeTruthy();
        });

        it('never shows internal status codes or technical wording', async () => {
                mockFetch({ status: () => response({ ...unlicensedStatus, errorCode: 'license_missing' }) });
                const { container } = render(<LicenseActivationPage />);

                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });
                expect(screen.getByText('مجوز یافت نشد')).toBeTruthy();
                const text = container.textContent ?? '';
                for (const term of ['license_missing', 'No file chosen', 'fail-closed', 'revocation-aware', 'Installation Identity', 'PKCS#11', 'Signing Provider', 'Infrastructure', 'Exception', 'Endpoint']) {
                        expect(text).not.toContain(term);
                }
                expect(text).not.toMatch(/\b[a-z]+_[a-z_]+\b/);
        });

        it('offers the gate-admitted operator sign-in from the header of the import fallback', async () => {
                mockFetch();
                render(<LicenseActivationPage />);

                const login = await screen.findByRole('link', { name: 'ورود با حساب اپراتور نصب' });
                // The exact gate-admitted recovery destination (D-142): while the installation has no
                // usable license this ReturnUrl is the only one the gate lets through, the page refuses
                // every non-operator account, and the link itself opens no anonymous API path.
                expect(login.getAttribute('href')).toBe('/Account/Login?ReturnUrl=%2Flicensing%2Factivation');
                expect(within(screen.getByRole('banner')).getByRole('link', { name: 'ورود با حساب اپراتور نصب' })).toBeTruthy();
        });

        it('imports a pasted signed envelope, posts it with the antiforgery token and refreshes the status', async () => {
                const postedBodies: unknown[] = [];
                let statusPayload: unknown = unlicensedStatus;
                const fetchMock = mockFetch({
                        status: () => response(statusPayload),
                        import: (init) => {
                                postedBodies.push(JSON.parse(String(init.body)));
                                expect((init.headers as Record<string, string>)['X-XSRF-TOKEN']).toBe('csrf-activation');
                                statusPayload = activeStatus;
                                return response({ alreadyInstalled: false, status: 'Active' });
                        },
                });

                render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1,"signatureBase64":"sig"}');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());

                expect(await screen.findByText('عملیات فعال‌سازی با موفقیت انجام شد.')).toBeTruthy();
                expect(postedBodies).toEqual([{ envelopeJson: '{"formatVersion":1,"signatureBase64":"sig"}' }]);
                // The status refresh turns the panel into the success state with the license facts in Persian.
                expect(await screen.findByRole('heading', { level: 2, name: 'مجوز با موفقیت فعال شد' })).toBeTruthy();
                expect(screen.getByText('دارای مجوز معتبر')).toBeTruthy();
                expect(screen.getByText('سقف شرکت‌ها')).toBeTruthy();
                expect(screen.getByText('تاریخ انقضا')).toBeTruthy();
                expect(screen.queryByText('finance')).toBeNull();
        });

        it('selects a JSON file, shows its name and size, and imports its content', async () => {
                const postedBodies: unknown[] = [];
                const fetchMock = mockFetch({
                        import: (init) => { postedBodies.push(JSON.parse(String(init.body))); return response({ alreadyInstalled: false, status: 'Active' }); },
                });

                const { container } = render(<LicenseActivationPage />);
                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });
                const content = '{"formatVersion":1,"signatureBase64":"from-file"}';
                fireEvent.change(fileInput(container), { target: { files: [new File([content], 'my-license.json', { type: 'application/json' })] } });

                expect(await screen.findByText('my-license.json')).toBeTruthy();
                expect(await screen.findByText('فایل آماده فعال‌سازی است.')).toBeTruthy();
                await antiforgeryReady(fetchMock);
                await waitFor(() => expect(activateButton().disabled).toBe(false));
                fireEvent.click(activateButton());

                expect(await screen.findByText('عملیات فعال‌سازی با موفقیت انجام شد.')).toBeTruthy();
                expect(postedBodies).toEqual([{ envelopeJson: content }]);
                // The chosen file is cleared after a successful import.
                await waitFor(() => expect(screen.queryByText('my-license.json')).toBeNull());
        });

        it('removes the chosen file and lets the customer pick a replacement', async () => {
                const fetchMock = mockFetch();
                const { container } = render(<LicenseActivationPage />);
                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });

                fireEvent.change(fileInput(container), { target: { files: [new File(['{"a":1}'], 'first.json', { type: 'application/json' })] } });
                expect(await screen.findByText('first.json')).toBeTruthy();
                await waitFor(() => expect(activateButton().disabled).toBe(false));

                fireEvent.click(screen.getByRole('button', { name: 'حذف فایل' }));
                expect(screen.queryByText('first.json')).toBeNull();
                // Nothing is left to submit: pressing the button explains what is missing and sends nothing.
                fireEvent.click(activateButton());
                expect(await screen.findByText('ابتدا فایل مجوز را انتخاب کنید یا محتوای آن را وارد کنید.')).toBeTruthy();
                expect(importCalls(fetchMock)).toHaveLength(0);

                fireEvent.change(fileInput(container), { target: { files: [new File(['{"b":2}'], 'second.json', { type: 'application/json' })] } });
                expect(await screen.findByText('second.json')).toBeTruthy();
                expect(screen.getByRole('button', { name: 'تغییر فایل' })).toBeTruthy();
        });

        it('replaces a chosen file when the package content is typed instead', async () => {
                const postedBodies: unknown[] = [];
                const fetchMock = mockFetch({
                        import: (init) => { postedBodies.push(JSON.parse(String(init.body))); return response({ alreadyInstalled: false, status: 'Active' }); },
                });
                const { container } = render(<LicenseActivationPage />);
                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });
                fireEvent.change(fileInput(container), { target: { files: [new File(['{"fromFile":true}'], 'old.json', { type: 'application/json' })] } });
                expect(await screen.findByText('old.json')).toBeTruthy();

                await pasteEnvelope('{"fromPaste":true}');
                expect(screen.queryByText('old.json')).toBeNull();
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());
                expect(await screen.findByText('عملیات فعال‌سازی با موفقیت انجام شد.')).toBeTruthy();
                expect(postedBodies).toEqual([{ envelopeJson: '{"fromPaste":true}' }]);
        });

        it('rejects a non-JSON file locally, near the file field, without any network POST', async () => {
                const fetchMock = mockFetch();
                const { container } = render(<LicenseActivationPage />);
                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });
                fireEvent.change(fileInput(container), { target: { files: [new File(['this is not json'], 'broken.json', { type: 'application/json' })] } });

                const alert = await screen.findByText('فایل انتخاب‌شده معتبر نیست. لطفاً فایل مجوز صحیح را انتخاب کنید.');
                expect(alert.closest('[data-testid="license-dropzone"]')).toBeTruthy();
                expect(importCalls(fetchMock)).toHaveLength(0);
        });

        it('explains what is missing when the button is pressed with no file and no content', async () => {
                const fetchMock = mockFetch();
                render(<LicenseActivationPage />);
                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });
                await antiforgeryReady(fetchMock);

                expect(activateButton().disabled).toBe(false);
                fireEvent.click(activateButton());
                expect(await screen.findByText('ابتدا فایل مجوز را انتخاب کنید یا محتوای آن را وارد کنید.')).toBeTruthy();
                expect(importCalls(fetchMock)).toHaveLength(0);
        });

        it('explains a missing security token and sends no import request', async () => {
                const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
                        const url = String(input);
                        if (url === '/api/v1/licensing/activation/state') return response(null, 404);
                        if (url === '/api/v1/licensing/status') return response(unlicensedStatus);
                        if (url === '/api/v1/provisioning/enrollment/antiforgery') return response(null, 503);
                        throw new Error(`Unexpected request: ${url}`);
                });
                vi.stubGlobal('fetch', fetchMock);
                render(<LicenseActivationPage />);
                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });
                await antiforgeryReady(fetchMock);
                fireEvent.change(screen.getByLabelText('محتوای بسته مجوز'), { target: { value: '{"a":1}' } });
                fireEvent.click(activateButton());
                expect(await screen.findByText('نشست امن صفحه آماده نیست. صفحه را دوباره بارگذاری کنید.')).toBeTruthy();
                expect(importCalls(fetchMock)).toHaveLength(0);
        });

        it('keeps the operator sign-in link next to the dashboard link when the license is active', async () => {
                mockFetch({ status: () => response({ state: 'active', deploymentMode: 'dedicated', license: null }) });
                render(<LicenseActivationPage />);
                await screen.findByRole('heading', { level: 2, name: 'مجوز با موفقیت فعال شد' });
                const banner = within(screen.getByRole('banner'));
                expect(banner.getByRole('link', { name: 'داشبورد' }).getAttribute('href')).toBe('/app/');
                expect(banner.getByRole('link', { name: 'ورود با حساب اپراتور نصب' }).getAttribute('href')).toBe('/Account/Login?ReturnUrl=%2Flicensing%2Factivation');
                // The import stays infrastructure-only, and the page keeps saying so in every state.
                expect(screen.getByText(/فعال‌سازی مجوز فقط با حساب زیرساخت/)).toBeTruthy();
        });

        it('maps a downgrade conflict to its Persian guidance', async () => {
                const fetchMock = mockFetch({
                        status: () => response(activeStatus),
                        import: () => response({ detail: 'license_sequence_replay_or_downgrade', title: 'فعال‌سازی مجوز انجام نشد.' }, 409),
                });
                render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1}');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());

                expect(await screen.findByText(/قدیمی‌تر یا تکراری نسبت به مجوز نصب‌شده/)).toBeTruthy();
        });

        it('maps an unavailable security service to a customer-safe message', async () => {
                const fetchMock = mockFetch({ import: () => response({ detail: 'license_audit_unavailable', title: 'فعال‌سازی مجوز انجام نشد.' }, 503) });
                const { container } = render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1}');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());

                expect(await screen.findByText(/ثبت گزارش امنیتی فعلاً ممکن نیست/)).toBeTruthy();
                expect(container.textContent).not.toMatch(/fail-closed|Audit/);
        });

        it('maps an authorization failure to the no-access message', async () => {
                const fetchMock = mockFetch({ import: () => response({ title: 'Forbidden' }, 403) });
                const { container } = render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1}');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());

                expect(await screen.findByText('برای انجام این عملیات، دسترسی لازم را ندارید.')).toBeTruthy();
                expect(container.textContent).not.toContain('Infrastructure');
                expect(container.textContent).not.toContain('Forbidden');
        });

        it('never shows the raw server answer of an unexpected failure', async () => {
                const fetchMock = mockFetch({ import: () => response({ title: 'System.InvalidOperationException: boom', detail: 'some_unmapped_server_code' }, 500) });
                const { container } = render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1}');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());

                expect(await screen.findByText('فعال‌سازی مجوز انجام نشد. فایل مجوز را بررسی کنید و دوباره تلاش کنید.')).toBeTruthy();
                expect(container.textContent).not.toContain('InvalidOperationException');
                expect(container.textContent).not.toContain('some_unmapped_server_code');
        });

        it('shows the connection failure message when the network request fails', async () => {
                const fetchMock = mockFetch({ import: () => { throw new TypeError('network down'); } });
                render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1}');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());

                expect(await screen.findByText('ارتباط با سرور برقرار نشد. لطفاً دوباره تلاش کنید.')).toBeTruthy();
                // The failed attempt leaves the button usable again.
                await waitFor(() => expect(activateButton().disabled).toBe(false));
        });

        it('shows the loading state while activating and sends exactly one POST even when clicked repeatedly', async () => {
                let resolveImport: ((value: Response) => void) | undefined;
                const fetchMock = mockFetch({ import: () => new Promise((resolve) => { resolveImport = resolve as (value: Response) => void; }) });
                render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1}');

                const submit = activateButton();
                // The anti-forgery token must be fetched and its state update flushed before clicking,
                // otherwise the handler can still see an empty request token and bail on the "token not
                // ready" guard (a real race that only surfaces under slow CI), so it never sets busy.
                await antiforgeryReady(fetchMock);
                fireEvent.click(submit);
                fireEvent.click(submit);
                fireEvent.click(submit);
                // The handler disables the button synchronously, but React commits that re-render in a
                // microtask; wait for it instead of reading the DOM state synchronously.
                await waitFor(() => expect(submit.disabled).toBe(true));
                expect(await screen.findByRole('heading', { level: 2, name: 'در حال بررسی و فعال‌سازی مجوز...' })).toBeTruthy();

                resolveImport?.(response({ alreadyInstalled: false, status: 'Active' }) as unknown as Response);
                expect(await screen.findByText('عملیات فعال‌سازی با موفقیت انجام شد.')).toBeTruthy();
                expect(importCalls(fetchMock)).toHaveLength(1);
        });

        it('rejects an oversized file locally without any network POST', async () => {
                const fetchMock = mockFetch();
                const { container } = render(<LicenseActivationPage />);
                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });
                fireEvent.change(fileInput(container), { target: { files: [new File(['x'.repeat(300_001)], 'huge.json', { type: 'application/json' })] } });

                expect(await screen.findByText('حجم فایل بیش از حد مجاز است. لطفاً فایل مجوز صحیح را انتخاب کنید.')).toBeTruthy();
                expect(importCalls(fetchMock)).toHaveLength(0);
        });

        it('degrades to an unknown state with a retry when the status response is not usable', async () => {
                let fail = true;
                const fetchMock = mockFetch({ status: () => (fail ? response(null, 500) : response(activeStatus)) });
                render(<LicenseActivationPage />);

                expect(await screen.findByText('دریافت وضعیت مجوز انجام نشد. لطفاً دوباره تلاش کنید.')).toBeTruthy();
                expect(screen.getByRole('heading', { level: 2, name: 'وضعیت مجوز نامشخص است' })).toBeTruthy();
                expect(screen.queryByRole('heading', { level: 2, name: 'مجوز فعال نیست' })).toBeNull();

                // The status refresh button keeps working and recovers the page.
                fail = false;
                fireEvent.click(screen.getByRole('button', { name: 'به‌روزرسانی وضعیت' }));
                expect(await screen.findByRole('heading', { level: 2, name: 'مجوز با موفقیت فعال شد' })).toBeTruthy();
                expect(fetchMock.mock.calls.filter(([url]) => String(url) === '/api/v1/licensing/status')).toHaveLength(2);
        });

        it('never reports a missing license while the status is unknown, and recovers on retry', async () => {
                let fail = true;
                mockFetch({ status: () => (fail ? response(null, 500) : response(unlicensedStatus)) });
                render(<LicenseActivationPage />);

                await screen.findByText('دریافت وضعیت مجوز انجام نشد. لطفاً دوباره تلاش کنید.');
                const panel = within(screen.getByRole('region', { name: 'وضعیت مجوز' }));
                expect(panel.getByText('وضعیت مجوز مشخص نیست')).toBeTruthy();
                expect(panel.queryByText('مجوز یافت نشد')).toBeNull();
                expect(panel.queryByText('غیرفعال')).toBeNull();
                expect(panel.queryByRole('heading', { level: 2, name: 'مجوز فعال نیست' })).toBeNull();

                // A confirmed unlicensed answer is the only thing that may say the license is missing.
                fail = false;
                fireEvent.click(screen.getByRole('button', { name: 'به‌روزرسانی وضعیت' }));
                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });
                expect(within(screen.getByRole('region', { name: 'وضعیت مجوز' })).getByText('مجوز یافت نشد')).toBeTruthy();
        });

        it('does not claim a missing license while the status is still being checked', async () => {
                let release: (value: unknown) => void = () => undefined;
                const fetchMock = mockFetch({ status: () => new Promise((resolve) => { release = resolve; }) });
                render(<LicenseActivationPage />);

                const panel = within(await screen.findByRole('region', { name: 'وضعیت مجوز' }));
                expect(panel.queryByText('مجوز یافت نشد')).toBeNull();
                // The fallback page renders before its effects run; wait until the status request has
                // actually installed the deferred resolver before releasing it.
                await waitFor(() => expect(fetchMock.mock.calls.some(([url]) => String(url) === '/api/v1/licensing/status')).toBe(true));
                release(response(unlicensedStatus));
                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });
        });

        describe('license details by state', () => {
                const note = 'جزئیات مجوز فقط برای حساب زیرساخت نمایش داده می‌شود.';

                it('shows the returned summary of an active license without the access note', async () => {
                        mockFetch({ status: () => response({ state: 'active', deploymentMode: 'dedicated', license: { maxCompanies: 3, subsystems: ['a', 'b'], expiresAtUtc: '2030-01-01T00:00:00Z' } }) });
                        render(<LicenseActivationPage />);
                        await screen.findByRole('heading', { level: 2, name: 'مجوز با موفقیت فعال شد' });
                        expect(screen.getByText('۳')).toBeTruthy();
                        expect(screen.getByText('تعداد زیرسیستم‌های مجاز')).toBeTruthy();
                        expect(screen.queryByText(note)).toBeNull();
                });

                it('shows the returned summary of a restricted license without the access note', async () => {
                        mockFetch({ status: () => response({ state: 'restricted', deploymentMode: 'dedicated', license: { maxCompanies: 5, subsystems: ['a'], expiresAtUtc: '2030-01-01T00:00:00Z' } }) });
                        render(<LicenseActivationPage />);
                        await screen.findByRole('heading', { level: 2, name: 'مجوز محدود شده است' });
                        expect(screen.getByText('سقف شرکت‌ها')).toBeTruthy();
                        expect(screen.getByText('۵')).toBeTruthy();
                        expect(screen.getByText('تعداد زیرسیستم‌های مجاز')).toBeTruthy();
                        expect(screen.queryByText(note)).toBeNull();
                });

                it('shows the access note only when the server returned no license at all', async () => {
                        mockFetch({ status: () => response({ state: 'restricted', deploymentMode: 'dedicated', license: null }) });
                        render(<LicenseActivationPage />);
                        await screen.findByRole('heading', { level: 2, name: 'مجوز محدود شده است' });
                        expect(screen.getByText(note)).toBeTruthy();
                        expect(screen.queryByText('سقف شرکت‌ها')).toBeNull();
                });

                it('does not mistake a returned license with empty optional fields for a missing summary', async () => {
                        mockFetch({ status: () => response({ state: 'restricted', deploymentMode: 'dedicated', license: { subsystems: [] } }) });
                        render(<LicenseActivationPage />);
                        await screen.findByRole('heading', { level: 2, name: 'مجوز محدود شده است' });
                        expect(screen.queryByText(note)).toBeNull();
                        expect(screen.queryByText('سقف شرکت‌ها')).toBeNull();
                });

                it('never prints license identifiers or subsystem codes', async () => {
                        mockFetch({ status: () => response({ state: 'restricted', deploymentMode: 'dedicated', license: { licenseId: 'LIC-SECRET-1', productCode: 'prod_internal', subsystems: ['trade_core'], maxCompanies: 1 } }) });
                        const { container } = render(<LicenseActivationPage />);
                        await screen.findByRole('heading', { level: 2, name: 'مجوز محدود شده است' });
                        for (const hidden of ['LIC-SECRET-1', 'prod_internal', 'trade_core']) expect(container.textContent).not.toContain(hidden);
                });

                it('shows no summary and no note for an unlicensed installation', async () => {
                        mockFetch();
                        render(<LicenseActivationPage />);
                        await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });
                        expect(screen.queryByText(note)).toBeNull();
                });
        });

        it('shows the connection message when the status request itself fails', async () => {
                mockFetch({ status: () => { throw new TypeError('offline'); } });
                render(<LicenseActivationPage />);

                expect(await screen.findByText('ارتباط با سرور برقرار نشد. لطفاً دوباره تلاش کنید.')).toBeTruthy();
        });

        it('renders the page right-to-left with Persian headings', async () => {
                mockFetch();
                const { container } = render(<LicenseActivationPage />);

                expect(container.firstElementChild?.getAttribute('dir')).toBe('rtl');
                expect(await screen.findByRole('heading', { level: 1, name: 'فعال‌سازی مجوز فرانو' })).toBeTruthy();
                expect(screen.getByRole('main')).toBeTruthy();
        });

        it('does not render the native file control text and keeps the Persian button keyboard-reachable', async () => {
                mockFetch();
                const { container } = render(<LicenseActivationPage />);
                await screen.findByRole('heading', { level: 2, name: 'مجوز فعال نیست' });

                expect(container.textContent).not.toMatch(/No file chosen|Choose File|Browse/i);
                expect(fileInput(container).tabIndex).toBe(-1);
                const choose = screen.getByRole('button', { name: 'انتخاب فایل' });
                choose.focus();
                expect(document.activeElement).toBe(choose);
                expect(screen.getByText(/فرمت مجاز: JSON/)).toBeTruthy();
        });

        it('fetches the antiforgery token from the always-allowed provisioning route', async () => {
                const fetchMock = mockFetch({ import: () => response({ alreadyInstalled: false, status: 'Active' }) });
                render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1}');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());

                expect(await screen.findByText('عملیات فعال‌سازی با موفقیت انجام شد.')).toBeTruthy();
                // The generic token route is denied by the runtime gate in recovery states; the page must never call it.
                expect(fetchMock.mock.calls.filter(([url]) => String(url) === '/api/v1/antiforgery/token')).toHaveLength(0);
        });

        it('ignores a stale status response that finishes after a newer refresh', async () => {
                let resolveFirstStatus: ((value: unknown) => void) | undefined;
                let statusCalls = 0;
                const fetchMock = mockFetch({
                        status: () => {
                                statusCalls += 1;
                                // The initial status call stays pending until the import has finished.
                                if (statusCalls === 1) return new Promise((resolve) => { resolveFirstStatus = resolve; });
                                return response(activeStatus);
                        },
                        import: () => response({ alreadyInstalled: false, status: 'Active' }),
                });
                render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1}');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());
                expect(await screen.findByText('عملیات فعال‌سازی با موفقیت انجام شد.')).toBeTruthy();
                expect(await screen.findByRole('heading', { level: 2, name: 'مجوز با موفقیت فعال شد' })).toBeTruthy();

                // The pre-import status response (unlicensed) arrives now and must not overwrite the newer state.
                resolveFirstStatus?.(response(unlicensedStatus));
                await act(async () => { await new Promise((resolve) => setTimeout(resolve, 20)); });
                expect(screen.getByRole('heading', { level: 2, name: 'مجوز با موفقیت فعال شد' })).toBeTruthy();
        });

        it('validates pasted non-JSON content locally, near the content box, without any network POST', async () => {
                const fetchMock = mockFetch();
                render(<LicenseActivationPage />);
                await pasteEnvelope('this is not json');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());

                const message = await screen.findByText('محتوای واردشده معتبر نیست. لطفاً بسته مجوز را کامل و بدون تغییر وارد کنید.');
                expect(message.closest('form')).toBeTruthy();
                expect(importCalls(fetchMock)).toHaveLength(0);
        });

        it('invalidates the previous envelope when a malformed replacement file is selected', async () => {
                const fetchMock = mockFetch();
                const { container } = render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1,"signatureBase64":"sig"}');

                fireEvent.change(fileInput(container), { target: { files: [new File(['this is not json'], 'broken.json', { type: 'application/json' })] } });

                expect(await screen.findByText('فایل انتخاب‌شده معتبر نیست. لطفاً فایل مجوز صحیح را انتخاب کنید.')).toBeTruthy();
                // The earlier pasted envelope is gone: nothing can be submitted.
                fireEvent.click(activateButton());
                expect(await screen.findByText('ابتدا فایل مجوز را انتخاب کنید یا محتوای آن را وارد کنید.')).toBeTruthy();
                expect(importCalls(fetchMock)).toHaveLength(0);
        });

        it('keeps the file button and the content box disabled while an import is in flight', async () => {
                let resolveImport: ((value: Response) => void) | undefined;
                const fetchMock = mockFetch({ import: () => new Promise((resolve) => { resolveImport = resolve as (value: Response) => void; }) });
                render(<LicenseActivationPage />);
                const box = await pasteEnvelope('{"formatVersion":1}');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());

                await waitFor(() => expect(box.disabled).toBe(true));
                expect((screen.getByRole('button', { name: 'انتخاب فایل' }) as HTMLButtonElement).disabled).toBe(true);
                resolveImport?.(response({ alreadyInstalled: false, status: 'Active' }) as unknown as Response);
                await waitFor(() => expect(box.disabled).toBe(false));
        });

        it('clears the form after a successful import so a new envelope can be entered', async () => {
                let resolveImport: ((value: Response) => void) | undefined;
                const fetchMock = mockFetch({ import: () => new Promise((resolve) => { resolveImport = resolve as (value: Response) => void; }) });
                render(<LicenseActivationPage />);
                await pasteEnvelope('{"first":1}');
                await antiforgeryReady(fetchMock);
                const submit = activateButton();
                fireEvent.click(submit);
                await waitFor(() => expect(submit.disabled).toBe(true));

                resolveImport?.(response({ alreadyInstalled: false, status: 'Active' }) as unknown as Response);
                expect(await screen.findByText('عملیات فعال‌سازی با موفقیت انجام شد.')).toBeTruthy();
                // After the import the form is cleared and ready for a new envelope.
                expect((screen.getByLabelText(pastedLabel) as HTMLTextAreaElement).value).toBe('');
        });

        it('says the license was already installed instead of reporting a new activation', async () => {
                const fetchMock = mockFetch({ import: () => response({ alreadyInstalled: true, status: 'Active' }) });
                render(<LicenseActivationPage />);
                await pasteEnvelope('{"formatVersion":1}');
                await antiforgeryReady(fetchMock);
                fireEvent.click(activateButton());

                expect(await screen.findByText('این مجوز از قبل روی این نصب فعال است و تغییری لازم نبود.')).toBeTruthy();
        });
});

describe('activation without operator sign-in', () => {
        it('keeps the operator screen for a non-local browser and shows the local-only guidance', async () => {
                vi.stubGlobal('fetch', vi.fn(async () => response({ localClient: false })));
                render(<LicenseActivationPage />);

                // The anonymous flow never opens remotely, but the operator screen (status panel, sign-in
                // link and import form) stays reachable, with the local-only guidance note next to the card.
                expect(await screen.findByText('فعال‌سازی بدون ورود فقط روی خود سرور انجام می‌شود؛ مرورگر را روی همان سرور باز کنید.')).toBeTruthy();
                expect(screen.getByRole('button', { name: 'فعال‌سازی مجوز' })).toBeTruthy();
                expect(screen.getByRole('link', { name: 'ورود با حساب اپراتور نصب' })).toBeTruthy();
        });

        it('does not open the anonymous first-activation flow for a non-local browser even in the unlicensed window', async () => {
                vi.stubGlobal('fetch', vi.fn(async () => response({ phase: 'unlicensed', localClient: false })));
                render(<LicenseActivationPage />);

                expect(await screen.findByRole('button', { name: 'فعال‌سازی مجوز' })).toBeTruthy();
                expect(await screen.findByText('فعال‌سازی بدون ورود فقط روی خود سرور انجام می‌شود؛ مرورگر را روی همان سرور باز کنید.')).toBeTruthy();
        });

        it('says that anonymous activation is closed when the surface answers 404 on an unlicensed install', async () => {
                mockFetch();
                render(<LicenseActivationPage />);

                // The exact closed-activation guidance, not just any note.
                expect(await screen.findByText('فعال‌سازی بدون ورود روی این سرور باز نیست (خاموش است یا مهلت آن تمام شده). از نصب‌کننده بخواهید آن را باز کند.')).toBeTruthy();
        });

        it('keeps that note away from an already active install', async () => {
                mockFetch({ status: () => response(activeStatus) });
                render(<LicenseActivationPage />);

                await screen.findByRole('button', { name: 'فعال‌سازی مجوز' });
                await screen.findByText('تعداد زیرسیستم‌های مجاز');
                expect(screen.queryByRole('note')).toBeNull();
        });
});
