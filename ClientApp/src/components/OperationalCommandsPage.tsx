import { useCallback, useEffect, useState, type ChangeEvent, type FormEvent } from 'react';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { Badge } from '@/components/ui/Badge';
import { apiGetRaw, apiPostJson } from '@/api/client';

type AntiforgeryResponse = { headerName?: string; requestToken?: string };

type ActiveCompanyLock = {
	companyId?: string | null;
	companyReference: string;
	commandId: string;
	sequence: number;
	reasonCode: string;
	appliedAtUtc: string;
};

type OperationalControlSnapshot = {
	installationId?: string | null;
	installationLocked: boolean;
	companyLocked: boolean;
	isLocked: boolean;
	lockScope?: string | null;
	activeLockCommandId?: string | null;
	activeLockSequence?: number | null;
	activeLockReasonCode?: string | null;
	lockedAtUtc?: string | null;
	activeCompanyLocks: ActiveCompanyLock[];
};

type CustomerCommandInboxItem = {
	commandId: string;
	installationId: string;
	customerReference: string;
	companyReference?: string | null;
	sequence: number;
	action: 'lock' | 'unlock';
	reasonCode: string;
	reasonNote?: string | null;
	referenceDocument?: string | null;
	state: string;
	issuedAtUtc: string;
	expiresAtUtc: string;
	receivedAtUtc: string;
	appliedAtUtc?: string | null;
	processingMilliseconds?: number | null;
	executionErrorCode?: string | null;
	acknowledgementId?: string | null;
	acknowledgementResult?: string | null;
	acknowledgementSigningKeyId?: string | null;
	hasSignedAcknowledgement: boolean;
};

type VendorCommandsStatusResponse = {
	enabled: boolean;
	executeCommands: boolean;
	deploymentMode: string;
	operationalControl: OperationalControlSnapshot;
	commands: CustomerCommandInboxItem[];
};

type ApplyCommandResponse = {
	applied?: boolean;
	replayed?: boolean;
	state?: string | null;
	acknowledgement?: Record<string, unknown> | null;
	detail?: string;
	title?: string;
};

const MaximumEnvelopeChars = 200_000;

const STATE_LABELS: Record<string, { label: string; tone: 'success' | 'warning' | 'neutral' | 'danger' }> = {
	Applied: { label: 'اجراشده (Applied)', tone: 'success' },
	Validated: { label: 'ثبت‌شده (در انتظار اجرا)', tone: 'warning' },
	Failed: { label: 'خطای اجرا (قابل تلاش مجدد)', tone: 'danger' },
	Expired: { label: 'منقضی', tone: 'danger' },
	Superseded: { label: 'جایگزین‌شده', tone: 'neutral' },
};

const ERROR_MESSAGES: Record<string, string> = {
	vendor_command_consumer_not_configured: 'مصرف فرمان عملیاتی برای این نصب فعال نیست.',
	vendor_command_envelope_invalid: 'ساختار پاکت JSON فرمان معتبر نیست.',
	vendor_command_signature_invalid: 'امضای دیجیتال فرمان فروشنده نامعتبر است و رد شد.',
	vendor_command_trusted_key_invalid: 'کلید امضای فروشنده در Trust Store این نصب معتبر نیست.',
	vendor_command_payload_invalid: 'محتوای فرمان معتبر نیست.',
	vendor_command_payload_noncanonical: 'قالب استاندارد JSON فرمان رعایت نشده است.',
	vendor_command_expired: 'مهلت اعتبار این فرمان به پایان رسیده است.',
	vendor_command_sequence_invalid: 'شماره ترتیب (Sequence) فرمان از آخرین فرمان ثبت‌شده قدیمی‌تر یا تکراری است.',
	vendor_command_replay_detected: 'تکرار Nonce فرمان شناسایی و مسدود شد.',
	vendor_command_binding_mismatch: 'فرمان با شناسه مشتری، نصب، شرکت یا لایسنس این سامانه مطابقت ندارد.',
	vendor_command_apply_failed: 'اجرای فرمان با خطای موقت مواجه شد؛ می‌توانید دوباره تلاش کنید.',
	vendor_command_consumer_busy: 'فرمان دیگری در حال پردازش است؛ چند لحظه بعد دوباره تلاش کنید.',
};

function formatDateFa(value?: string | null): string {
	if (!value) return '—';
	const d = new Date(value);
	if (Number.isNaN(d.getTime())) return value;
	return new Intl.DateTimeFormat('fa-IR', {
		dateStyle: 'medium',
		timeStyle: 'short',
	}).format(d);
}

function downloadJsonObject(filename: string, payload: unknown) {
	const blob = new Blob([JSON.stringify(payload, null, 2)], { type: 'application/json;charset=utf-8' });
	const url = URL.createObjectURL(blob);
	const anchor = document.createElement('a');
	anchor.href = url;
	anchor.download = filename;
	document.body.appendChild(anchor);
	anchor.click();
	anchor.remove();
	URL.revokeObjectURL(url);
}

export function OperationalCommandsPage() {
	const [status, setStatus] = useState<VendorCommandsStatusResponse | null>(null);
	const [loading, setLoading] = useState(true);
	const [loadError, setLoadError] = useState('');
	const [authRequired, setAuthRequired] = useState(false);

	const [envelopeText, setEnvelopeText] = useState('');
	const [submitting, setSubmitting] = useState(false);
	const [applyError, setApplyError] = useState('');
	const [applyNotice, setApplyNotice] = useState('');
	const [latestAck, setLatestAck] = useState<Record<string, unknown> | null>(null);

	const loadStatus = useCallback(async () => {
		setLoading(true);
		setLoadError('');
		setAuthRequired(false);
		try {
			const result = await apiGetRaw('/licensing/vendor-commands/status');
			if (result.status === 401 || result.status === 403) {
				setAuthRequired(true);
				setLoadError('مشاهده و اعمال فرمان‌های عملیاتی فقط با حساب زیرساخت (Infrastructure) مجاز است.');
				setStatus(null);
				return;
			}
			if (!result.ok || !result.body || typeof result.body !== 'object') {
				setLoadError('دریافت وضعیت فرمان‌های عملیاتی نصب ناموفق بود.');
				setStatus(null);
				return;
			}
			setStatus(result.body as VendorCommandsStatusResponse);
		} catch {
			setLoadError('خطای ارتباط با سرور هنگام دریافت وضعیت فرمان‌های عملیاتی.');
			setStatus(null);
		} finally {
			setLoading(false);
		}
	}, []);

	useEffect(() => {
		void loadStatus();
	}, [loadStatus]);

	const handleFileSelected = async (event: ChangeEvent<HTMLInputElement>) => {
		const file = event.target.files?.[0];
		if (!file) return;
		const text = await file.text();
		if (text.length > MaximumEnvelopeChars) {
			setApplyError('حجم فایل فرمان بیش از حد مجاز است.');
			return;
		}
		setEnvelopeText(text);
		setApplyError('');
	};

	const handleApplySubmit = async (event: FormEvent) => {
		event.preventDefault();
		setApplyError('');
		setApplyNotice('');
		setLatestAck(null);

		const trimmed = envelopeText.trim();
		if (!trimmed) {
			setApplyError('فایل یا متن JSON پاکت فرمان امضاشده را وارد کنید.');
			return;
		}
		if (trimmed.length > MaximumEnvelopeChars) {
			setApplyError('حجم پاکت فرمان بیش از حد مجاز است.');
			return;
		}

		let parsedEnvelope: unknown;
		try {
			parsedEnvelope = JSON.parse(trimmed);
		} catch {
			setApplyError('متن واردشده یک ساختار JSON معتبر نیست.');
			return;
		}

		setSubmitting(true);
		try {
			const csrfResp = await apiGetRaw('/provisioning/enrollment/antiforgery');
			const csrf = (csrfResp.body ?? {}) as AntiforgeryResponse;
			if (!csrfResp.ok || !csrf.headerName || !csrf.requestToken) {
				setApplyError('دریافت نشانه امنیتی فرم از سرور ناموفق بود.');
				return;
			}

			const response = await apiPostJson('/licensing/vendor-commands/apply', parsedEnvelope, {
				headerName: csrf.headerName,
				requestToken: csrf.requestToken,
			});
			const body = (response.body && typeof response.body === 'object' ? response.body : {}) as ApplyCommandResponse;

			if (!response.ok) {
				const code = body.detail;
				setApplyError((code && ERROR_MESSAGES[code]) || body.title || 'فرمان عملیاتی پذیرفته نشد.');
				if (body.acknowledgement) {
					setLatestAck(body.acknowledgement);
				}
				await loadStatus();
				return;
			}

			setEnvelopeText('');
			if (body.acknowledgement) {
				setLatestAck(body.acknowledgement);
			}
			if (body.applied) {
				setApplyNotice(
					body.replayed
						? 'این فرمان قبلاً روی این نصب اعمال شده بود و رسید امضاشده آن آماده دریافت است.'
						: 'فرمان امضاشده فروشنده با موفقیت روی این نصب راستی‌آزمایی و اعمال شد.',
				);
			} else {
				setApplyNotice(
					body.replayed
						? 'این فرمان قبلاً ثبت شده بود.'
						: 'فرمان امضاشده فروشنده با موفقیت راستی‌آزمایی و ثبت شد.',
				);
			}
			await loadStatus();
		} catch {
			setApplyError('خطای ارتباط با سرور هنگام ارسال فرمان عملیاتی.');
		} finally {
			setSubmitting(false);
		}
	};

	const control = status?.operationalControl;

	return (
		<main className="min-h-screen bg-sand p-4 sm:p-6" dir="rtl">
			<div className="mx-auto max-w-5xl space-y-5">
				<header className="flex flex-wrap items-start justify-between gap-3">
					<div>
						<h1 className="text-xl font-extrabold text-slate-900">
							فرمان‌های عملیاتی امضاشده فروشنده
						</h1>
						<p className="mt-1 text-sm text-slate-600">
							دریافت، راستی‌آزمایی رمزنگاری‌شده در سرور، مشاهده وضعیت قفل/رفع قفل نصب و دانلود رسید امضاشده (ACK v2) برای ارسال آفلاین به فروشنده.
						</p>
					</div>
					<Button type="button" variant="outline" onClick={() => void loadStatus()} disabled={loading}>
						{loading ? 'در حال تازه‌سازی…' : 'تازه‌سازی وضعیت'}
					</Button>
				</header>

				{loadError ? (
					<Alert tone="error">
						<div className="flex flex-wrap items-center justify-between gap-3">
							<span>{loadError}</span>
							{authRequired ? (
								<a
									href="/Account/Login?ReturnUrl=%2Flicensing%2Foperational-commands"
									className="inline-flex items-center rounded-md border border-red-300 bg-white px-3 py-1.5 text-xs font-semibold text-red-700 hover:bg-red-50"
								>
									ورود اپراتور زیرساخت برای بازیابی
								</a>
							) : null}
						</div>
					</Alert>
				) : null}

				{status ? (
					<>
						{/* Operational Control Status Card */}
						<Card>
							<CardHeader>
								<CardTitle>وضعیت کنترلی فعلی نصب</CardTitle>
								<CardDescription>
									تمام تصمیم‌های قفل و رفع قفل صرفاً بر اساس فرمان‌های امضاشده معتبر در سرور اعمال می‌شوند؛ داده‌های حسابداری هرگز حذف نمی‌شوند (D-026) و تغییر سخت‌افزار به‌تنهایی موجب قفل نمی‌شود (D-099).
								</CardDescription>
							</CardHeader>
							<CardContent className="space-y-3 text-sm">
								<div className="flex flex-wrap items-center gap-2">
									<Badge tone={control?.isLocked ? 'danger' : 'success'}>
										{control?.isLocked ? 'قفل عملیاتی فعال' : 'نصب فعال (بدون قفل عملیاتی)'}
									</Badge>
									<Badge tone={status.enabled ? 'success' : 'neutral'}>
										{status.enabled ? 'کانال فرمان فعال' : 'کانال فرمان غیرفعال'}
									</Badge>
									<Badge tone={status.executeCommands ? 'success' : 'warning'}>
										{status.executeCommands ? 'اجرای واقعی فعال (Stage 2/3)' : 'حالت ثبت فقط (Stage 1)'}
									</Badge>
									<Badge tone="neutral">
										حالت استقرار: {status.deploymentMode?.toLowerCase() === 'cloud' ? 'ابری (D-098)' : 'اختصاصی (D-026)'}
									</Badge>
								</div>

								{control?.installationLocked ? (
									<Alert tone="warning">
										قفل عملیاتی در سطح کل نصب فعال است · شناسه فرمان: <code dir="ltr">{control.activeLockCommandId}</code> · دلیل:{' '}
										<code dir="ltr">{control.activeLockReasonCode}</code> · مسیر دریافت فرمان رفع قفل همچنان باز است.
									</Alert>
								) : null}

								{(control?.activeCompanyLocks?.length ?? 0) > 0 ? (
									<div className="rounded-lg border border-amber-200 bg-amber-50 p-3 text-xs">
										<div className="font-bold text-amber-900">شرکت‌های دارای قفل عملیاتی فعال:</div>
										<ul className="mt-1 space-y-1">
											{control!.activeCompanyLocks.map((lock) => (
												<li key={lock.commandId}>
													شرکت <code dir="ltr">{lock.companyReference}</code> · ترتیب #{lock.sequence} · دلیل:{' '}
													<code dir="ltr">{lock.reasonCode}</code>
												</li>
											))}
										</ul>
									</div>
								) : null}
							</CardContent>
						</Card>

						{/* Import Signed Vendor Command Card */}
						<Card>
							<CardHeader>
								<CardTitle>وارد کردن و اعمال فرمان امضاشده فروشنده</CardTitle>
								<CardDescription>
									فایل JSON امضاشده دانلودشده از پنل فروشنده را انتخاب یا جای‌گذاری کنید. راستی‌آزمایی امضا، ترتیب، Nonce و انطباق شناسه به صورت کامل در سرور انجام می‌شود.
								</CardDescription>
							</CardHeader>
							<CardContent>
								<form onSubmit={handleApplySubmit} className="space-y-3">
									{applyError ? (
										<Alert tone="error">{applyError}</Alert>
									) : null}
									{applyNotice ? (
										<Alert tone="info">{applyNotice}</Alert>
									) : null}

									<div>
										<label htmlFor="customer-opcmd-file" className="mb-1 block text-xs font-bold text-slate-700">
											انتخاب فایل فرمان (.json)
										</label>
										<input
											id="customer-opcmd-file"
											type="file"
											accept=".json,application/json"
											onChange={handleFileSelected}
											className="block w-full text-xs text-slate-700"
											disabled={submitting || !status.enabled}
										/>
									</div>

									<div>
										<label htmlFor="customer-opcmd-json" className="mb-1 block text-xs font-bold text-slate-700">
											متن پاکت امضاشده (Envelope JSON)
										</label>
										<textarea
											id="customer-opcmd-json"
											value={envelopeText}
											onChange={(e) => setEnvelopeText(e.target.value)}
											rows={5}
											dir="ltr"
											disabled={submitting || !status.enabled}
											placeholder='{"formatVersion":1,"keyId":"...","algorithm":"ECDSA-P256-SHA256","payloadJson":"...","signatureBase64":"..."}'
											className="w-full rounded-lg border border-slate-300 bg-white p-2.5 font-mono text-xs text-slate-900"
										/>
									</div>

									<div className="flex flex-wrap items-center gap-2">
										<Button type="submit" disabled={submitting || !status.enabled || !envelopeText.trim()}>
											{submitting ? 'در حال راستی‌آزمایی و اجرا…' : 'راستی‌آزمایی و اعمال فرمان'}
										</Button>
										{latestAck ? (
											<Button
												type="button"
												variant="outline"
												onClick={() => downloadJsonObject('vendor-command-ack.json', latestAck)}
											>
												دانلود رسید امضاشده (ACK JSON)
											</Button>
										) : null}
									</div>
								</form>
							</CardContent>
						</Card>

						{/* Inbox History Table */}
						<Card>
							<CardHeader>
								<CardTitle>تاریخچه فرمان‌های دریافتی این نصب</CardTitle>
								<CardDescription>
									گزارش غیرقابل‌تغییر فرمان‌های دریافت‌شده و رسیدهای امضاشده تولیدی برای ارسال به فروشنده.
								</CardDescription>
							</CardHeader>
							<CardContent>
								{status.commands.length === 0 ? (
									<p className="text-sm text-slate-500">هنوز هیچ فرمان عملیاتی برای این نصب ثبت نشده است.</p>
								) : (
									<div className="overflow-x-auto">
										<table className="w-full text-right text-xs">
											<thead>
												<tr className="border-b border-slate-200 text-slate-600">
													<th className="px-2 py-2">ترتیب / شناسه</th>
													<th className="px-2 py-2">نوع / دامنه</th>
													<th className="px-2 py-2">وضعیت</th>
													<th className="px-2 py-2">زمان دریافت / اجرا</th>
													<th className="px-2 py-2">رسید امضاشده (ACK)</th>
												</tr>
											</thead>
											<tbody>
												{status.commands.map((cmd) => {
													const meta = STATE_LABELS[cmd.state] ?? { label: cmd.state, tone: 'neutral' as const };
													return (
														<tr key={cmd.commandId} className="border-b border-slate-100 last:border-0">
															<td className="px-2 py-2">
																<div className="font-bold">#{cmd.sequence}</div>
																<div className="font-mono text-[11px] text-slate-500" dir="ltr">
																	{cmd.commandId.slice(0, 8)}
																</div>
															</td>
															<td className="px-2 py-2">
																<div className="font-semibold">
																	{cmd.action === 'lock' ? 'قفل (Lock)' : 'رفع قفل (Unlock)'}
																</div>
																<div className="text-[11px] text-slate-500">
																	{cmd.companyReference ? `شرکت: ${cmd.companyReference}` : 'کل نصب'}
																</div>
															</td>
															<td className="px-2 py-2">
																<Badge tone={meta.tone}>{meta.label}</Badge>
																{cmd.processingMilliseconds != null ? (
																	<div className="mt-1 text-[11px] text-slate-500">
																		زمان اجرا: {cmd.processingMilliseconds} ms
																	</div>
																) : null}
															</td>
															<td className="px-2 py-2 text-slate-600">
																<div>دریافت: {formatDateFa(cmd.receivedAtUtc)}</div>
																{cmd.appliedAtUtc ? <div>اجرا: {formatDateFa(cmd.appliedAtUtc)}</div> : null}
															</td>
															<td className="px-2 py-2">
																{cmd.hasSignedAcknowledgement ? (
																	<a
																		href={`/api/v1/licensing/vendor-commands/${encodeURIComponent(cmd.commandId)}/acknowledgement`}
																		className="inline-flex items-center rounded-md border border-slate-300 bg-white px-2.5 py-1 text-xs font-semibold text-slate-800 hover:bg-slate-50"
																	>
																		دانلود رسید ({cmd.acknowledgementResult ?? 'ACK'})
																	</a>
																) : (
																	<span className="text-slate-400">ندارد</span>
																)}
															</td>
														</tr>
													);
												})}
											</tbody>
										</table>
									</div>
								)}
							</CardContent>
						</Card>
					</>
				) : null}
			</div>
		</main>
	);
}
