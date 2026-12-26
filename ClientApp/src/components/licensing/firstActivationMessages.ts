/**
 * Customer-facing copy of the anonymous first activation (FirstActivationFlow, D-142 / Issue #929).
 *
 * One module for every sentence of the feature (UI-02: no scattered literals in the component; a
 * central translation key store is a separate, approved decision and this module is the migration
 * unit for it). Every string is Persian and written for the customer: no internal status code,
 * class name, endpoint name or backend detail is ever shown. Stable server error codes are mapped
 * to these sentences; an unmapped code is replaced by a generic sentence and never echoed.
 * Nothing here makes a security decision: the server stays the authority.
 */

/** Server error codes of the activation endpoints, mapped to one customer sentence each. */
export const activationErrorMessages: Record<string, string> = {
	activation_local_only: 'فعال‌سازی فقط روی خود سرور انجام می‌شود؛ مرورگر را روی همان سرور باز کنید.',
	activation_bootstrap_required: 'اعتبار محلی فعال‌سازی پذیرفته نشد؛ محتوای فایل توکن فعال‌سازی را عیناً وارد کنید.',
	activation_closed: 'فعال‌سازی این نصب پیش‌تر انجام شده و دیگر از این مسیر ممکن نیست؛ با حساب مدیر وارد شوید.',
	activation_busy: 'فعال‌سازی دیگری در جریان است؛ چند لحظه بعد دوباره تلاش کنید.',
	activation_file_is_lock: 'این «فایل قفل» است و به‌تنهایی کافی نیست؛ این صفحه «فایل راه‌اندازی کامل» می‌خواهد. آن را از فروشنده بگیرید.',
	activation_file_is_setup: 'این «فایل راه‌اندازی شرکت» است و به‌تنهایی کافی نیست؛ این صفحه «فایل راه‌اندازی کامل» می‌خواهد. آن را از فروشنده بگیرید.',
	activation_bundle_invalid: 'فایل فعال‌سازی معتبر نیست؛ فایل صادرشده را عیناً و کامل انتخاب کنید.',
	activation_binding_mismatch: 'اجزای فایل فعال‌سازی با هم یا با این نصب سازگار نیستند؛ فایل صحیح این نصب را دریافت کنید.',
	activation_snapshot_older_than_license: 'فهرست ابطال داخل فایل قدیمی‌تر از مجوز است؛ فایل جدید دریافت کنید.',
	activation_individual_scope_not_supported: 'مجوز شخص حقیقی هنوز در این نسخه پشتیبانی نمی‌شود؛ چیزی ذخیره نشد.',
	activation_cloud_blocked: 'فعال‌سازی نصب ابری هنوز در دسترس نیست و منتظر تصمیم هویت نصب است.',
	activation_payload_too_large: 'حجم فایل بیش از حد مجاز است (حداکثر یک مگابایت).',
	activation_antiforgery_invalid: 'توکن امنیتی صفحه نامعتبر است؛ صفحه را تازه‌سازی کنید.',
	activation_rate_limited: 'تعداد تلاش‌ها بیش از حد مجاز است؛ یک دقیقه بعد دوباره تلاش کنید.',
	activation_administrator_required: 'برای این فایل باید مشخصات مدیر سامانه را وارد کنید.',
	activation_administrator_invalid: 'نام کاربری یا ایمیل مدیر پذیرفته نشد؛ مقدار دیگری وارد کنید.',
	activation_password_policy: 'گذرواژه ضعیف است؛ گذرواژه‌ای طولانی‌تر و غیرمتداول انتخاب کنید.',
	signature_invalid: 'امضای مجوز معتبر نیست؛ فایل دست‌کاری شده یا برای این محیط نیست.',
	payload_not_canonical: 'محتوای مجوز دست‌کاری شده است؛ فایل صادرشده را عیناً انتخاب کنید.',
	kid_unknown: 'کلید امضای مجوز در این نصب مورد اعتماد نیست.',
	kid_retired: 'کلید امضای این مجوز از رده خارج شده است؛ از فروشنده فایل جدید بخواهید.',
	evaluation_invalid: 'مجوز برای این نصب یا این زمان معتبر نیست؛ ساعت سرور و فایل دریافتی را بررسی کنید.',
	provisioning_signature_invalid: 'امضای فایل معتبر نیست؛ فایل دست‌کاری شده است.',
	provisioning_trusted_key_unknown: 'فایل با کلیدی امضا شده که این نصب به آن اعتماد ندارد.',
	provisioning_package_expired: 'مهلت استفاده از این فایل گذشته است؛ از فروشنده فایل جدید بخواهید.',
	provisioning_package_not_yet_valid: 'ساعت سرور از زمان صدور فایل عقب‌تر است؛ تاریخ و ساعت سرور را تنظیم کنید و دوباره تلاش کنید.',
	provisioning_customer_mismatch: 'این فایل برای مشتری دیگری صادر شده است.',
	provisioning_installation_mismatch: 'این فایل برای نصب دیگری صادر شده است.',
	offline_revocation_signature_invalid: 'امضای فهرست ابطال داخل فایل معتبر نیست؛ فایل دست‌کاری شده است.',
	offline_revocation_key_unknown: 'فهرست ابطال با کلیدی امضا شده که این نصب به آن اعتماد ندارد.',
	offline_revocation_payload_invalid: 'فهرست ابطال داخل فایل منقضی یا نامعتبر است؛ ساعت سرور را بررسی کنید و در صورت نیاز فایل جدید بخواهید.',
	provisioning_license_unavailable: 'بررسی مجوز موقتاً ممکن نشد؛ دوباره با همین فایل تلاش کنید.',
	provisioning_acknowledgement_signer_unavailable: 'سرویس امضای سرور موقتاً آماده نیست؛ دوباره با همین فایل تلاش کنید.',
	provisioning_apply_busy: 'سرور مشغول است؛ چند لحظه بعد دوباره تلاش کنید.',
	license_import_busy: 'سرور مشغول است؛ چند لحظه بعد دوباره تلاش کنید.',
	installation_identity_enrollment_busy: 'سرور مشغول است؛ چند لحظه بعد دوباره تلاش کنید.',
	installation_binding_unavailable: 'ذخیرهٔ شناسهٔ نصب روی سرور ممکن نشد؛ دسترسی پوشهٔ داده را بررسی کنید و دوباره تلاش کنید.',
	installation_binding_missing: 'این سرور پیش‌تر وضعیت ابطال دریافت کرده اما شناسهٔ نصب آن در دسترس نیست؛ فایل شناسهٔ نصب را بازگردانید یا با پشتیبانی تماس بگیرید. چیزی ذخیره نشد.',
	offline_revocation_unavailable: 'وضعیت ابطال آفلاین در دسترس نیست؛ فعال‌سازی ایمن انجام نمی‌شود. با پشتیبانی تماس بگیرید.',
	installation_not_configured: 'شناسه نصب روی سرور پیکربندی نشده است؛ با نصب‌کننده تماس بگیرید.',
	installation_identity_key_unavailable: 'کلید هویت نصب روی سرور آماده نیست؛ با نصب‌کننده تماس بگیرید.',
	software_provider_explicit_consent_required: 'تراشهٔ امنیتی (TPM) این سرور قابل استفاده نیست؛ چیزی ذخیره نشد. برای ادامه، توضیح خطر کلید نرم‌افزاری را بخوانید، آن را بپذیرید و دوباره دکمهٔ فعال‌سازی را بزنید.',
	license_revoked: 'این مجوز ابطال شده است.',
	license_sequence_replay_or_downgrade: 'این مجوز قدیمی‌تر یا تکراری است.',
	license_id_change_requires_reactivation: 'مجوز دیگری روی این نصب ثبت شده است.',
	license_audit_unavailable: 'ثبت گزارش امنیتی ممکن نیست؛ فعال‌سازی فعلاً انجام نمی‌شود.',
};

/** Sentences for a response without a mapped code, by HTTP status. */
export const activationStatusFallbacks = {
	notFound: 'فعال‌سازی نخست در این نصب فعال نیست.',
	serviceUnavailable: 'سرویس‌های امنیتی نصب در دسترس نیستند؛ فعال‌سازی ایمن انجام نشد و بعداً تلاش کنید.',
	generic: 'فعال‌سازی انجام نشد؛ فایل و وضعیت نصب را بررسی کنید. جزئیات مجوز عمداً نمایش داده نمی‌شود.',
} as const;

export function activationErrorMessage(status: number, code?: string): string {
	const mapped = code ? activationErrorMessages[code] : undefined;
	if (mapped) return mapped;
	if (status === 404) return activationStatusFallbacks.notFound;
	if (status === 429) return activationErrorMessages.activation_rate_limited ?? activationStatusFallbacks.generic;
	if (status === 503) return activationStatusFallbacks.serviceUnavailable;
	return activationStatusFallbacks.generic;
}

/** Everything the first activation page says that is not a server error code. */
export const firstActivationText = {
	shellTitle: 'فعال‌سازی نخست فرانو',
	shellSubtitle: 'برای استفاده کامل از امکانات نرم‌افزار، ابتدا مجوز خود را فعال کنید.',
	intro: 'فایل فعال‌سازی صادرشده برای این نصب را انتخاب کنید یا محتوای آن را در کادر زیر وارد نمایید. نیازی به ورود نیست.',
	introBootstrapPending: ' این نصب پیش‌تر مجوز گرفته و منتظر تعیین گذرواژه مدیر است.',
	nothingSelected: 'ابتدا فایل فعال‌سازی را انتخاب کنید یا محتوای آن را وارد کنید.',
	passwordMismatch: 'تکرار گذرواژه با گذرواژه یکسان نیست.',
	administratorIncomplete: 'نام کاربری، ایمیل و گذرواژهٔ مدیر را وارد کنید.',
	securityTokenMissing: 'توکن امنیتی آماده نیست؛ صفحه را تازه‌سازی کنید.',
	issuedForCompany: (companyName: string) => ['این فایل برای شرکت ', companyName, ' صادر شده است.'] as const,
	administratorLegend: 'مدیر سامانه را تعریف کنید',
	userNameLabel: 'نام کاربری',
	emailLabel: 'ایمیل',
	passwordLabel: (hint: string) => `گذرواژه (${hint})`,
	passwordFieldName: 'گذرواژه',
	confirmationLabel: 'تکرار گذرواژه',
	softwareKeyExplanation:
		'کلید سخت‌افزاری داخل تراشهٔ امنیتی می‌ماند و از سرور خارج نمی‌شود. کلید نرم‌افزاری در ویندوز نگهداری می‌شود: ' +
		'مدیر سرور یا کسی که نسخهٔ کامل آن را کپی کند می‌تواند از آن سوءاستفاده کند. اگر TPM را می‌توان فعال کرد، ابتدا آن را فعال کنید.',
	softwareKeyConsent: 'می‌پذیرم که کلید این نصب نرم‌افزاری است و امنیت کمتری از کلید سخت‌افزاری دارد (این تأیید در گزارش امنیتی ثبت می‌شود).',
	resultAlreadyActivated: 'این نصب قبلاً فعال شده است',
	resultActivated: 'مجوز فعال شد',
	resultLoginWithTyped: 'اکنون با نام کاربری و گذرواژه‌ای که تعیین کردید وارد شوید.',
	resultSetPasswords: 'برای ورود، گذرواژهٔ مدیر هر شرکت را همین‌جا تعیین کنید؛ توکن فقط یک‌بار و در همین صفحه معتبر است.',
	resultNoToken: 'توکن جدیدی صادر نشد. اگر گذرواژه تعیین نشده، اپراتور نصب با حساب زیرساخت توکن را دوباره صادر می‌کند.',
	passwordSet: (companyName: string) => ['گذرواژه مدیر «', companyName, '» تعیین شد.'] as const,
	goToLogin: 'رفتن به صفحه ورود',
	referenceLabel: 'شناسهٔ پیگیری: ',
	referenceSuffix: ' — برای پشتیبانی.',
} as const;

/**
 * D-171: the one-time local bootstrap credential gate. A loopback request cannot be told apart
 * from a same-host port forwarder, so the server hands activation only to callers that also present
 * the content of a locally created token file (same trust pattern as the first-run database setup
 * token). The operator reads that file on the server console; its content never travels anywhere
 * except this same-origin page.
 */
export const bootstrapGateText = {
	title: 'اعتبارسنجی دسترسی محلی',
	intro:
		'برای شروع فعال‌سازی، محتوای فایل توکن فعال‌سازی را روی همین سرور باز کنید و عیناً این‌جا وارد کنید: ' +
		'فایل «activation-bootstrap-token.txt» به‌طور پیش‌فرض در پوشهٔ دادهٔ لایسنس سرور است ' +
		'(همان «Licensing:DataDirectory»، به‌طور پیش‌فرض ProgramData\\Faranou\\Customer، کنار installation-binding.json). ' +
		'اگر اپراتور نصب نشانی دیگری را در «Licensing:FirstActivation:BootstrapTokenDirectory» تنظیم کرده باشد، فایل همان‌جاست. ' +
		'این توکن فقط برای همین فعال‌سازی است و پس از اتمام باطل می‌شود.',
	inputLabel: 'محتوای فایل توکن فعال‌سازی',
	inputPlaceholder: 'محتوای کامل فایل را عیناً این‌جا بچسبانید',
	missing: 'محتوای فایل توکن فعال‌سازی را وارد کنید.',
	submit: 'بررسی توکن و ادامه',
	busy: 'در حال بررسی…',
	operatorHint: 'نصب شما کامل شده است و فقط می‌خواهید وارد شوید یا مجوز را با حساب اپراتور بارگذاری کنید؟ این صفحه نیازی به توکن ندارد:',
	operatorAction: 'ورود با حساب اپراتور نصب',
} as const;

/** The password form of an older file that returned an enrollment token. */
export const adminPasswordFormText = {
	formLabel: (companyName: string) => `مدیر ${companyName}`,
	companyLabel: 'شرکت: ',
	administratorUserNameLabel: ' — نام کاربری مدیر: ',
	newPasswordLabel: (hint: string) => `گذرواژه جدید (${hint})`,
	newPasswordFieldName: 'گذرواژه جدید',
	confirmationLabel: 'تکرار گذرواژه',
	tokenExpired: 'توکن منقضی شده است؛ با اپراتور نصب (حساب زیرساخت) برای صدور مجدد تماس بگیرید.',
	failed: 'تعیین گذرواژه انجام نشد؛ سیاست گذرواژه را بررسی کنید.',
	submitting: 'در حال ثبت…',
	submit: 'تعیین گذرواژه مدیر',
} as const;
