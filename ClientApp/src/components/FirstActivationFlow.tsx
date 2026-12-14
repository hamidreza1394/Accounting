import { useEffect, useRef, useState, type ChangeEvent, type FormEvent } from 'react';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { apiGetRaw, apiPostJson } from '@/api/client';
import { connectionErrorMessage, parseCustomerError } from '@/api/errorContract';
import { passwordMaxLength, passwordMinHint, passwordMinLength } from '@/lib/passwordPolicy';

/**
 * Anonymous first activation (D-142, Issue #929). It talks ONLY to the four anonymous endpoints
 * (activation state, anti-forgery token, activation, enrollment/complete): no session, profile or
 * permission request is made, so nothing here can 401-loop. The enrollment token lives in component
 * state only (never URL, storage or logs).
 */
export type ActivationState = {
	phase?: 'unlicensed' | 'bootstrap_pending' | 'completed' | 'recovery_required';
	deploymentMode?: string;
	localClient?: boolean;
	installationConfigured?: boolean;
	softwareKeyConsentRequired?: boolean;
	cloudBlocked?: boolean;
};

type ActivatedCompany = {
	companyReference: string;
	companyName: string;
	initialAdminUserName: string;
	enrollmentToken?: string | null;
};

type ActivationResponse = { alreadyActivated?: boolean; companies?: ActivatedCompany[] };

/** Mirrors the server cap (1 MiB body); checking client-side avoids a pointless upload. */
const MaximumBundleChars = 1_000_000;

export const activationErrorMessages: Record<string, string> = {
	activation_local_only: 'فعال‌سازی فقط روی خود سرور انجام می‌شود؛ مرورگر را روی همان سرور باز کنید (localhost).',
	activation_closed: 'فعال‌سازی این نصب پیش‌تر انجام شده و دیگر از این مسیر ممکن نیست؛ با حساب مدیر وارد شوید.',
	activation_busy: 'فعال‌سازی دیگری در جریان است؛ چند لحظه بعد دوباره تلاش کنید.',
	activation_bundle_invalid: 'فایل فعال‌سازی معتبر نیست؛ فایل صادرشده را عیناً و کامل انتخاب کنید.',
	activation_binding_mismatch: 'اجزای فایل فعال‌سازی با هم یا با این نصب سازگار نیستند؛ فایل صحیح این نصب را دریافت کنید.',
	activation_snapshot_older_than_license: 'فهرست ابطال داخل فایل قدیمی‌تر از مجوز است؛ فایل جدید دریافت کنید.',
	activation_individual_scope_not_supported: 'مجوز شخص حقیقی هنوز در این نسخه پشتیبانی نمی‌شود؛ چیزی ذخیره نشد.',
	activation_cloud_blocked: 'فعال‌سازی نصب ابری هنوز در دسترس نیست و منتظر تصمیم هویت نصب است.',
	activation_payload_too_large: 'حجم فایل بیش از حد مجاز است (حداکثر یک مگابایت).',
	activation_antiforgery_invalid: 'توکن امنیتی صفحه نامعتبر است؛ صفحه را تازه‌سازی کنید.',
	activation_rate_limited: 'تعداد تلاش‌ها بیش از حد مجاز است؛ یک دقیقه بعد دوباره تلاش کنید.',
	signature_invalid: 'امضای مجوز معتبر نیست؛ فایل دست‌کاری شده یا برای این محیط نیست.',
	kid_unknown: 'کلید امضای مجوز در این نصب مورد اعتماد نیست.',
	offline_revocation_unavailable: 'وضعیت ابطال آفلاین در دسترس نیست؛ فعال‌سازی ایمن انجام نمی‌شود. با پشتیبانی تماس بگیرید.',
	installation_not_configured: 'شناسه نصب روی سرور پیکربندی نشده است؛ با نصب‌کننده تماس بگیرید.',
	installation_identity_key_unavailable: 'کلید هویت نصب روی سرور آماده نیست؛ با نصب‌کننده تماس بگیرید.',
	software_provider_explicit_consent_required: 'برای کلید نرم‌افزاری باید ریسک را صریحاً تأیید کنید.',
	license_revoked: 'این مجوز ابطال شده است.',
	license_sequence_replay_or_downgrade: 'این مجوز قدیمی‌تر یا تکراری است.',
	license_id_change_requires_reactivation: 'مجوز دیگری روی این نصب ثبت شده است.',
	license_audit_unavailable: 'ثبت گزارش امنیتی ممکن نیست؛ فعال‌سازی فعلاً انجام نمی‌شود.',
};

function m(key: string): string {
	return activationErrorMessages[key] ?? '';
}

export function activationErrorMessage(status: number, code?: string): string {
	if (code && activationErrorMessages[code]) return activationErrorMessages[code];
	if (status === 404) return 'فعال‌سازی نخست در این نصب فعال نیست.';
	if (status === 429) return m('activation_rate_limited');
	if (status === 503) return 'سرویس‌های امنیتی نصب در دسترس نیستند؛ فعال‌سازی ایمن انجام نشد و بعداً تلاش کنید.';
	return 'فعال‌سازی انجام نشد؛ فایل و وضعیت نصب را بررسی کنید. جزئیات مجوز عمداً نمایش داده نمی‌شود.';
}

type Antiforgery = { headerName: string; requestToken: string };

async function loadAntiforgery(): Promise<Antiforgery | null> {
	const result = await apiGetRaw('/provisioning/enrollment/antiforgery');
	if (!result.ok) return null;
	const body = (result.body ?? {}) as { headerName?: string; requestToken?: string };
	return body.requestToken ? { headerName: body.headerName ?? 'X-XSRF-TOKEN', requestToken: body.requestToken } : null;
}

function AdminPasswordForm({ company, onDone }: { company: ActivatedCompany; onDone: () => void }) {
	const [password, setPassword] = useState('');
	const [confirmation, setConfirmation] = useState('');
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState('');
	const [reference, setReference] = useState('');

	async function submit(event: FormEvent<HTMLFormElement>) {
		event.preventDefault();
		if (busy) return;
		if (password !== confirmation) {
			setError('تکرار گذرواژه با گذرواژه یکسان نیست.');
			return;
		}
		setBusy(true);
		setError('');
		setReference('');
		try {
			const antiforgery = await loadAntiforgery();
			if (!antiforgery) throw new Error('توکن امنیتی آماده نیست؛ صفحه را تازه‌سازی کنید.');
			const response = await apiPostJson(
				'/provisioning/enrollment/complete',
				{ username: company.initialAdminUserName, enrollmentToken: company.enrollmentToken, newPassword: password },
				antiforgery,
			);
			if (!response.ok) {
				const parsed = parseCustomerError(response.status, response.body);
				setReference(parsed.correlationId ?? '');
				if (response.status === 410) throw new Error('توکن منقضی شده است؛ با اپراتور نصب (حساب زیرساخت) برای صدور مجدد تماس بگیرید.');
				if (response.status === 429) throw new Error(m('activation_rate_limited'));
				throw new Error('تعیین گذرواژه انجام نشد؛ سیاست گذرواژه را بررسی کنید.');
			}
			setPassword('');
			setConfirmation('');
			onDone();
		} catch (reason) {
			setError(connectionErrorMessage(reason));
		} finally {
			setBusy(false);
		}
	}

	return (
		<form className="flex flex-col gap-3" onSubmit={submit} aria-label={`مدیر ${company.companyName}`}>
			<p className="text-sm">
				شرکت: <strong>{company.companyName}</strong> — نام کاربری مدیر: <code dir="ltr">{company.initialAdminUserName}</code>
			</p>
			<label htmlFor={`pw-${company.companyReference}`} className="text-sm font-medium">گذرواژه جدید ({passwordMinHint})</label>
			<input id={`pw-${company.companyReference}`} type="password" required minLength={passwordMinLength}
				maxLength={passwordMaxLength} autoComplete="new-password" value={password}
				onChange={(event) => setPassword(event.target.value)}
				className="h-10 rounded-md border border-input bg-background px-3 text-sm" />
			<label htmlFor={`pc-${company.companyReference}`} className="text-sm font-medium">تکرار گذرواژه</label>
			<input id={`pc-${company.companyReference}`} type="password" required minLength={passwordMinLength}
				maxLength={passwordMaxLength} autoComplete="new-password" value={confirmation}
				onChange={(event) => setConfirmation(event.target.value)}
				className="h-10 rounded-md border border-input bg-background px-3 text-sm" />
			{error && <Alert tone="error">{error}</Alert>}
			{reference && (
				<p className="text-xs text-muted-foreground">شناسهٔ پیگیری: <code dir="ltr" className="break-all">{reference}</code> — برای پشتیبانی.</p>
			)}
			<Button type="submit" disabled={busy}>{busy ? 'در حال ثبت…' : 'تعیین گذرواژه مدیر'}</Button>
		</form>
	);
}

export function FirstActivationFlow({ state }: { state: ActivationState }) {
	const [bundle, setBundle] = useState('');
	const [fileName, setFileName] = useState('');
	const [consent, setConsent] = useState(false);
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState('');
	const [reference, setReference] = useState('');
	const [result, setResult] = useState<ActivationResponse | null>(null);
	const [doneCompanies, setDoneCompanies] = useState<string[]>([]);
	const revision = useRef(0);
	const [antiforgeryReady, setAntiforgeryReady] = useState(false);

	useEffect(() => {
		let cancelled = false;
		loadAntiforgery().then((token) => { if (!cancelled) setAntiforgeryReady(token !== null); }).catch(() => undefined);
		return () => { cancelled = true; };
	}, []);

	async function readFile(event: ChangeEvent<HTMLInputElement>) {
		setError('');
		const current = ++revision.current;
		setBundle('');
		setFileName('');
		const file = event.target.files?.[0];
		if (!file) return;
		if (file.size > MaximumBundleChars) {
			setError(m('activation_payload_too_large'));
			event.target.value = '';
			return;
		}
		const text = await file.text();
		if (current !== revision.current) return;
		setBundle(text);
		setFileName(file.name);
	}

	async function submit(event: FormEvent<HTMLFormElement>) {
		event.preventDefault();
		if (busy) return;
		const trimmed = bundle.trim();
		if (!trimmed) { setError('ابتدا فایل فعال‌سازی را انتخاب کنید.'); return; }
		if (trimmed.length > MaximumBundleChars) { setError(m('activation_payload_too_large')); return; }
		try { JSON.parse(trimmed); } catch { setError(m('activation_bundle_invalid')); return; }
		setBusy(true);
		setError('');
		setReference('');
		try {
			const antiforgery = await loadAntiforgery();
			if (!antiforgery) throw new Error(m('activation_antiforgery_invalid'));
			const response = await apiPostJson(
				'/licensing/activation',
				{ bundleJson: trimmed, confirmSoftwareProviderRisk: consent },
				antiforgery,
			);
			if (!response.ok) {
				const parsed = parseCustomerError(response.status, response.body);
				setReference(parsed.correlationId ?? '');
				throw new Error(activationErrorMessage(response.status, parsed.code));
			}
			setResult((response.body ?? {}) as ActivationResponse);
			setBundle('');
			setFileName('');
		} catch (reason) {
			setError(connectionErrorMessage(reason));
		} finally {
			setBusy(false);
		}
	}

	if (state.cloudBlocked)
		return <Alert tone="error">{m('activation_cloud_blocked')}</Alert>;
	if (state.installationConfigured === false)
		return <Alert tone="error">{m('installation_not_configured')}</Alert>;
	if (state.localClient === false)
		return <Alert tone="error">{m('activation_local_only')}</Alert>;

	const tokenCompanies = (result?.companies ?? []).filter((company) => company.enrollmentToken);
	const allDone = result !== null && tokenCompanies.every((company) => doneCompanies.includes(company.companyReference));

	return (
		<main className="mx-auto flex min-h-screen w-full max-w-3xl flex-col gap-6 p-4 sm:p-6" dir="rtl">
			<h1 className="text-2xl font-bold">فعال‌سازی نخست فرانو</h1>

			{result === null ? (
				<Card>
					<CardHeader>
						<CardTitle>بارگذاری فایل فعال‌سازی</CardTitle>
						<CardDescription>
							فایل صادرشده برای این نصب را انتخاب کنید. نیازی به ورود نیست و این مرحله هیچ نشست یا دسترسی مدیریتی نمی‌سازد.
							{state.phase === 'bootstrap_pending' && ' این نصب پیش‌تر مجوز گرفته و منتظر تعیین گذرواژه مدیر است.'}
						</CardDescription>
					</CardHeader>
					<CardContent>
						<form className="flex flex-col gap-4" onSubmit={submit}>
							<label htmlFor="activation-file" className="text-sm font-medium">فایل فعال‌سازی (.json)</label>
							<input id="activation-file" type="file" accept=".json,application/json" disabled={busy}
								onChange={(event) => void readFile(event)}
								className="rounded-md border border-input bg-background p-2 text-sm" />
							{fileName && <p className="text-sm text-muted-foreground">فایل انتخاب‌شده: <code dir="ltr">{fileName}</code></p>}
							<label htmlFor="activation-paste" className="text-sm font-medium">یا محتوا را اینجا بچسبانید</label>
							<textarea id="activation-paste" dir="ltr" rows={5} value={bundle} disabled={busy}
								onChange={(event) => { ++revision.current; setBundle(event.target.value); setFileName(''); }}
								className="rounded-md border border-input bg-background p-2 font-mono text-xs" />
							{state.softwareKeyConsentRequired && (
								<label className="flex items-start gap-2 text-sm">
									<input type="checkbox" checked={consent} onChange={(event) => setConsent(event.target.checked)} />
									<span>می‌پذیرم کلید هویت این نصب نرم‌افزاری است و امنیت کمتری از TPM دارد (ثبت در گزارش امنیتی).</span>
								</label>
							)}
							{error && <Alert tone="error">{error}</Alert>}
							{reference && (
								<p className="text-xs text-muted-foreground">شناسهٔ پیگیری: <code dir="ltr" className="break-all">{reference}</code> — برای پشتیبانی.</p>
							)}
							<Button type="submit" disabled={busy || !antiforgeryReady || !bundle.trim()}>
								{busy ? 'در حال فعال‌سازی…' : 'فعال‌سازی'}
							</Button>
						</form>
					</CardContent>
				</Card>
			) : (
				<Card>
					<CardHeader>
						<CardTitle>{result.alreadyActivated ? 'این نصب قبلاً فعال شده است' : 'مجوز فعال شد'}</CardTitle>
						<CardDescription>
							{tokenCompanies.length > 0
								? 'برای ورود، گذرواژهٔ مدیر هر شرکت را همین‌جا تعیین کنید؛ توکن فقط یک‌بار و در همین صفحه معتبر است.'
								: 'توکن جدیدی صادر نشد. اگر گذرواژه تعیین نشده، اپراتور نصب با حساب زیرساخت توکن را دوباره صادر می‌کند.'}
						</CardDescription>
					</CardHeader>
					<CardContent className="flex flex-col gap-6">
						{tokenCompanies.map((company) => (
							doneCompanies.includes(company.companyReference)
								? <Alert key={company.companyReference} tone="info">گذرواژه مدیر «{company.companyName}» تعیین شد.</Alert>
								: <AdminPasswordForm key={company.companyReference} company={company}
									onDone={() => setDoneCompanies((current) => [...current, company.companyReference])} />
						))}
						{(allDone || tokenCompanies.length === 0) && (
							<a className="inline-flex h-10 items-center justify-center rounded-md bg-primary px-4 text-sm font-medium text-primary-foreground"
								href="/Account/Login">رفتن به صفحه ورود</a>
						)}
					</CardContent>
				</Card>
			)}
		</main>
	);
}
