import { useRef, useState, type ChangeEvent, type FormEvent } from 'react';
import { ActivationShell } from '@/components/licensing/ActivationShell';
import { ActivationCard } from '@/components/licensing/ActivationCard';
import { SecurityAssuranceCard } from '@/components/licensing/SecurityAssuranceCard';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { FormField, Input } from '@/components/ui/FormField';
import { PasswordInput } from '@/components/ui/PasswordInput';
import { apiGetRaw, apiPostJson } from '@/api/client';
import { connectionErrorMessage, parseCustomerError } from '@/api/errorContract';
import { passwordMaxLength, passwordMinHint, passwordMinLength } from '@/lib/passwordPolicy';
import {
	activationErrorMessage,
	activationErrorMessages,
	adminPasswordFormText as adminText,
	firstActivationText as text,
} from '@/components/licensing/firstActivationMessages';

export { activationErrorMessage, activationErrorMessages };

/** D-173: every first-activation call must present the one-time local bootstrap credential. */
export const activationBootstrapHeader = 'X-Activation-Bootstrap';

/**
 * Anonymous first activation (D-142, Issue #929). It talks ONLY to the anonymous endpoints
 * (activation state, anti-forgery token, inspect, activation, enrollment/complete): no session, profile
 * or permission request is made, so nothing here can 401-loop. Passwords and the enrollment token of
 * older files live in component state only (never URL, storage or logs).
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

/** What the server says about a file before anything is written; bound to the exact text it checked. */
type Inspection = { bundle: string; companyName: string; requiresAdministrator: boolean };

const emptyAdministrator = { userName: '', email: '', password: '', confirmation: '' };

/** Mirrors the server cap (1 MiB body); checking client-side avoids a pointless upload. */
const MaximumBundleChars = 1_000_000;

function m(key: string): string {
	return activationErrorMessages[key] ?? '';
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
			setError(text.passwordMismatch);
			return;
		}
		setBusy(true);
		setError('');
		setReference('');
		try {
			const antiforgery = await loadAntiforgery();
			if (!antiforgery) throw new Error(text.securityTokenMissing);
			const response = await apiPostJson(
				'/provisioning/enrollment/complete',
				{ username: company.initialAdminUserName, enrollmentToken: company.enrollmentToken, newPassword: password },
				antiforgery,
			);
			if (!response.ok) {
				const parsed = parseCustomerError(response.status, response.body);
				setReference(parsed.correlationId ?? '');
				if (response.status === 410) throw new Error(adminText.tokenExpired);
				if (response.status === 429) throw new Error(m('activation_rate_limited'));
				throw new Error(adminText.failed);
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
		<form className="flex flex-col gap-3" onSubmit={submit} aria-label={adminText.formLabel(company.companyName)}>
			<p className="text-sm">
				{adminText.companyLabel}<strong>{company.companyName}</strong>{adminText.administratorUserNameLabel}<code dir="ltr">{company.initialAdminUserName}</code>
			</p>
			<FormField label={adminText.newPasswordLabel(passwordMinHint)} required>
				<PasswordInput id={`pw-${company.companyReference}`} fieldName={adminText.newPasswordFieldName} required
					minLength={passwordMinLength} maxLength={passwordMaxLength} autoComplete="new-password" value={password}
					disabled={busy} onChange={(event) => setPassword(event.target.value)} />
			</FormField>
			<FormField label={adminText.confirmationLabel} required>
				<PasswordInput id={`pc-${company.companyReference}`} fieldName={adminText.confirmationLabel} required
					minLength={passwordMinLength} maxLength={passwordMaxLength} autoComplete="new-password" value={confirmation}
					disabled={busy} onChange={(event) => setConfirmation(event.target.value)} />
			</FormField>
			{error && <Alert tone="error">{error}</Alert>}
			{reference && (
				<p className="text-xs text-muted-foreground">{text.referenceLabel}<code dir="ltr" className="break-all">{reference}</code>{text.referenceSuffix}</p>
			)}
			<Button type="submit" disabled={busy}>{busy ? adminText.submitting : adminText.submit}</Button>
		</form>
	);
}

/** Names the two other Vendor downloads, so the customer learns which file is missing instead of "invalid file". */
function wrongFileCode(value: unknown): string | null {
	if (!value || typeof value !== 'object' || 'licenseEnvelopeJson' in value) return null;
	if (!('payloadJson' in value)) return null;
	// Both are signed envelopes: the lock names its key "kid", the company setup package "keyId".
	if ('kid' in value) return 'activation_file_is_lock';
	return 'keyId' in value ? 'activation_file_is_setup' : null;
}

/** A blocked installation or a wrong browser: one calm message inside the same page frame. */
function BlockedNotice({ message }: { message: string }) {
	return (
		<ActivationShell title={text.shellTitle} subtitle={text.shellSubtitle}>
			<div role="alert" className="rounded-[1.75rem] border border-lic-red-line bg-white p-6 text-base font-semibold leading-8 text-lic-red shadow-[0_12px_40px_rgb(8_52_130/0.12)]">
				{message}
			</div>
		</ActivationShell>
	);
}

export function FirstActivationFlow({ state, bootstrapToken }: { state: ActivationState; bootstrapToken?: string }) {
	const [bundle, setBundle] = useState('');
	const [fileName, setFileName] = useState('');
	const [fileSize, setFileSize] = useState<number | null>(null);
	const [reading, setReading] = useState(false);
	const [fileError, setFileError] = useState('');
	const [consent, setConsent] = useState(false);
	const [consentRequested, setConsentRequested] = useState(false);
	const [busy, setBusy] = useState(false);
	const [error, setError] = useState('');
	const [reference, setReference] = useState('');
	const [result, setResult] = useState<ActivationResponse | null>(null);
	const [doneCompanies, setDoneCompanies] = useState<string[]>([]);
	const [inspection, setInspection] = useState<Inspection | null>(null);
	const [administrator, setAdministrator] = useState(emptyAdministrator);
	const revision = useRef(0);

	function resetSelection() {
		++revision.current;
		discardSelection();
		setReading(false);
		setError('');
		setReference('');
		setConsent(false);
	}

	/**
	 * Drops the picked file and everything derived from it without touching the revision counter or
	 * the displayed error: a refusal that invalidates the selection (a consumed bootstrap credential)
	 * must still be readable, and the caller's in-flight read must still recognise itself.
	 */
	function discardSelection() {
		setBundle('');
		setFileName('');
		setFileSize(null);
		setFileError('');
		setInspection(null);
		setAdministrator(emptyAdministrator);
		setConsentRequested(false);
	}

	async function post(path: string, body: unknown) {
		const antiforgery = await loadAntiforgery();
		if (!antiforgery) throw new Error(m('activation_antiforgery_invalid'));
		// D-173: the one-time local bootstrap credential travels in its own header; the server
		// refuses the call without it, so a stale page (credential already consumed) answers with a
		// clear message instead of any installation detail.
		const response = await apiPostJson(path, body, antiforgery,
			bootstrapToken ? { [activationBootstrapHeader]: bootstrapToken } : undefined);
		if (!response.ok) {
			const parsed = parseCustomerError(response.status, response.body);
			setReference(parsed.correlationId ?? '');
			if (parsed.code === 'software_provider_explicit_consent_required') setConsentRequested(true);
			// The consumed/lost local credential invalidates the picked file, but the operator still
			// has to see why: clear the selection without discarding the message below.
			if (parsed.code === 'activation_bootstrap_required' || parsed.code === 'activation_closed') discardSelection();
			throw new Error(activationErrorMessage(response.status, parsed.code));
		}
		return response.body;
	}

	async function inspect(text: string): Promise<Inspection> {
		const body = ((await post('/licensing/activation/inspect', { bundleJson: text })) ?? {}) as Partial<Inspection>;
		return { bundle: text, companyName: body.companyName ?? '', requiresAdministrator: body.requiresAdministrator === true };
	}

	async function chooseFile(file: File | null) {
		// A new choice always invalidates the previous one, so a bad replacement can never leave
		// the earlier file eligible for submission.
		resetSelection();
		const current = revision.current;
		if (!file) return;
		if (file.size > MaximumBundleChars) {
			setFileError(m('activation_payload_too_large'));
			return;
		}
		setFileName(file.name);
		setFileSize(file.size);
		setReading(true);
		let text: string;
		try {
			text = await file.text();
		} catch {
			if (current !== revision.current) return;
			setReading(false);
			setFileName('');
			setFileSize(null);
			setFileError(m('activation_bundle_invalid'));
			return;
		}
		if (current !== revision.current) return;
		if (text.length > MaximumBundleChars) {
			setReading(false);
			setFileName('');
			setFileSize(null);
			setFileError(m('activation_payload_too_large'));
			return;
		}
		let parsed: unknown;
		try {
			parsed = JSON.parse(text);
		} catch {
			// Only a local readability check; the server remains the authority on the content.
			setReading(false);
			setFileName('');
			setFileSize(null);
			setFileError(m('activation_bundle_invalid'));
			return;
		}
		const wrongFile = wrongFileCode(parsed);
		if (wrongFile) {
			setReading(false);
			setFileName('');
			setFileSize(null);
			setFileError(m(wrongFile));
			return;
		}
		setBundle(text);
		try {
			const checked = await inspect(text.trim());
			if (current === revision.current) setInspection(checked);
		} catch (reason) {
			if (current === revision.current) setError(connectionErrorMessage(reason));
		} finally {
			if (current === revision.current) setReading(false);
		}
	}

	function changePaste(value: string) {
		resetSelection();
		setBundle(value);
	}

	async function submit(event: FormEvent<HTMLFormElement>) {
		event.preventDefault();
		if (busy || reading) return;
		const trimmed = bundle.trim();
		if (!trimmed) { setError(text.nothingSelected); return; }
		if (trimmed.length > MaximumBundleChars) { setError(m('activation_payload_too_large')); return; }
		try { JSON.parse(trimmed); } catch { setError(m('activation_bundle_invalid')); return; }
		setBusy(true);
		setError('');
		setReference('');
		try {
			let checked = inspection?.bundle === trimmed ? inspection : null;
			if (checked === null) {
				checked = await inspect(trimmed);
				setInspection(checked);
				// The administrator fields appear now; the next click activates.
				if (checked.requiresAdministrator) return;
			}
			let typed: { userName: string; email: string; password: string } | undefined;
			if (checked.requiresAdministrator) {
				const { userName, email, password, confirmation } = administrator;
				if (!userName.trim() || !email.trim() || !password) throw new Error(text.administratorIncomplete);
				if (password.length < passwordMinLength) throw new Error(m('activation_password_policy'));
				if (password !== confirmation) throw new Error(text.passwordMismatch);
				typed = { userName: userName.trim(), email: email.trim(), password };
			}
			const body = await post('/licensing/activation', {
				bundleJson: trimmed,
				confirmSoftwareProviderRisk: consent,
				...(typed ? { administrator: typed } : {}),
			});
			setResult((body ?? {}) as ActivationResponse);
			setBundle('');
			setFileName('');
			setFileSize(null);
			setAdministrator(emptyAdministrator);
		} catch (reason) {
			setError(connectionErrorMessage(reason));
		} finally {
			setBusy(false);
		}
	}

	if (state.cloudBlocked) return <BlockedNotice message={m('activation_cloud_blocked')} />;
	if (state.installationConfigured === false) return <BlockedNotice message={m('installation_not_configured')} />;
	if (state.localClient === false) return <BlockedNotice message={m('activation_local_only')} />;

	const tokenCompanies = (result?.companies ?? []).filter((company) => company.enrollmentToken);
	const askConsent = state.softwareKeyConsentRequired === true || consentRequested;
	const chosePassword = inspection?.requiresAdministrator === true;
	const setAdministratorValue = (key: keyof typeof emptyAdministrator) => (event: ChangeEvent<HTMLInputElement>) =>
		setAdministrator((current) => ({ ...current, [key]: event.target.value }));
	const allDone = result !== null && tokenCompanies.every((company) => doneCompanies.includes(company.companyReference));

	return (
		<ActivationShell title={text.shellTitle} subtitle={text.shellSubtitle}>
			{result === null ? (
				<div className="grid items-start gap-6 lg:grid-cols-[minmax(0,1fr)_18.5rem]">
					<ActivationCard
						intro={`${text.intro}${state.phase === 'bootstrap_pending' ? text.introBootstrapPending : ''}`}
						onSubmit={(event) => void submit(event)}
						file={{
							fileName,
							fileSize,
							reading,
							error: fileError,
							disabled: busy,
							onFileChosen: (file) => void chooseFile(file),
							onClear: resetSelection,
						}}
						paste={{ value: fileName ? '' : bundle, onChange: changePaste, error: '', disabled: busy }}
						busy={busy}
						submitDisabled={reading}
						formError={error}
						reference={reference}
						extra={askConsent || inspection ? (
							<div className="flex flex-col gap-3">
								{inspection && (() => {
									const [before, companyName, after] = text.issuedForCompany(inspection.companyName);
									return <p className="text-sm leading-7">{before}<strong>{companyName}</strong>{after}</p>;
								})()}
								{inspection?.requiresAdministrator && (
									<fieldset className="flex flex-col gap-3">
										<legend className="mb-2 text-sm font-bold">{text.administratorLegend}</legend>
										<FormField label={text.userNameLabel} required>
											<Input id="first-admin-userName" type="text" autoComplete="username" dir="ltr" maxLength={20}
												value={administrator.userName} disabled={busy} onChange={setAdministratorValue('userName')} />
										</FormField>
										<FormField label={text.emailLabel} required>
											<Input id="first-admin-email" type="email" autoComplete="email" dir="ltr" maxLength={256}
												value={administrator.email} disabled={busy} onChange={setAdministratorValue('email')} />
										</FormField>
										<FormField label={text.passwordLabel(passwordMinHint)} required>
											<PasswordInput id="first-admin-password" fieldName={text.passwordFieldName} autoComplete="new-password"
												maxLength={passwordMaxLength} value={administrator.password} disabled={busy}
												onChange={setAdministratorValue('password')} />
										</FormField>
										<FormField label={text.confirmationLabel} required>
											<PasswordInput id="first-admin-confirmation" fieldName={text.confirmationLabel} autoComplete="new-password"
												maxLength={passwordMaxLength} value={administrator.confirmation} disabled={busy}
												onChange={setAdministratorValue('confirmation')} />
										</FormField>
									</fieldset>
								)}
								{consentRequested && (
									<p className="text-sm leading-7">{text.softwareKeyExplanation}</p>
								)}
								{askConsent && (
									<label className="flex items-start gap-2 text-sm leading-7">
										<input type="checkbox" className="mt-2 size-4" checked={consent} onChange={(event) => setConsent(event.target.checked)} />
										<span>{text.softwareKeyConsent}</span>
									</label>
								)}
							</div>
						) : undefined}
					/>
					<SecurityAssuranceCard />
				</div>
			) : (
				<section aria-labelledby="first-activation-result" className="flex flex-col gap-5 rounded-[1.75rem] border border-white bg-white p-6 shadow-[0_12px_40px_rgb(8_52_130/0.14)] sm:p-8">
					<div>
						<h2 id="first-activation-result" className="text-2xl font-extrabold text-lic-green">
							{result.alreadyActivated ? text.resultAlreadyActivated : text.resultActivated}
						</h2>
						<p className="mt-2 text-base leading-8 text-sub">
							{chosePassword
								? text.resultLoginWithTyped
								: tokenCompanies.length > 0
								? text.resultSetPasswords
								: text.resultNoToken}
						</p>
					</div>
					{tokenCompanies.map((company) => (
						doneCompanies.includes(company.companyReference)
							? <Alert key={company.companyReference} tone="info">{text.passwordSet(company.companyName).join('')}</Alert>
							: <AdminPasswordForm key={company.companyReference} company={company}
								onDone={() => setDoneCompanies((current) => [...current, company.companyReference])} />
					))}
					{(allDone || tokenCompanies.length === 0) && (
						<a className="inline-flex h-12 items-center justify-center rounded-2xl bg-lic-blue px-6 text-base font-extrabold text-white focus-visible:outline-none focus-visible:ring-4 focus-visible:ring-lic-navy/35"
							href="/Account/Login">{text.goToLogin}</a>
					)}
				</section>
			)}
		</ActivationShell>
	);
}
