/**
 * Customer-facing copy of the license activation page (/licensing/activation).
 *
 * Every string here is Persian and written for the customer: no internal status codes, class
 * names, endpoint names or backend details are ever shown. Stable server codes are mapped to
 * these sentences; a code that is not mapped is replaced by a generic sentence and never echoed.
 * Nothing in this module makes a security decision: the server stays the authority.
 */

export const activationStatusMessages = {
        activating: 'در حال بررسی و فعال‌سازی مجوز...',
        invalidFile: 'فایل انتخاب‌شده معتبر نیست. لطفاً فایل مجوز صحیح را انتخاب کنید.',
        invalidContent: 'محتوای واردشده معتبر نیست. لطفاً بسته مجوز را کامل و بدون تغییر وارد کنید.',
        connection: 'ارتباط با سرور برقرار نشد. لطفاً دوباره تلاش کنید.',
        noAccess: 'برای انجام این عملیات، دسترسی لازم را ندارید.',
        securityUnavailable: 'سرویس‌های امنیتی نصب فعلاً در دسترس نیستند و مجوز فعال نشد. کمی بعد دوباره تلاش کنید.',
        generic: 'فعال‌سازی مجوز انجام نشد. فایل مجوز را بررسی کنید و دوباره تلاش کنید.',
        statusLoadFailed: 'دریافت وضعیت مجوز انجام نشد. لطفاً دوباره تلاش کنید.',
        fileTooLarge: 'حجم فایل بیش از حد مجاز است. لطفاً فایل مجوز صحیح را انتخاب کنید.',
        contentTooLarge: 'حجم محتوای واردشده بیش از حد مجاز است. لطفاً بسته مجوز صحیح را وارد کنید.',
        nothingSelected: 'ابتدا فایل مجوز را انتخاب کنید یا محتوای آن را وارد کنید.',
        securityTokenMissing: 'نشست امن صفحه آماده نیست. صفحه را دوباره بارگذاری کنید.',
        alreadyInstalled: 'این مجوز از قبل روی این نصب فعال است و تغییری لازم نبود.',
        activated: 'عملیات فعال‌سازی با موفقیت انجام شد.',
} as const;

/**
 * Page-frame and guidance copy of /licensing/activation (UI-02: colocated feature text module, no
 * hardcoded strings in the component). Everything stays customer-facing Persian; technical details
 * belong to the server logs, never to these sentences.
 */
export const licenseActivationPageTexts = {
        pageTitle: 'فعال‌سازی مجوز فرانو',
        pageSubtitle: 'برای استفاده کامل از امکانات نرم‌افزار، ابتدا مجوز خود را فعال کنید.',
        cardIntro: 'فایل مجوز صادرشده از طرف شرکت فرانو را انتخاب کنید یا محتوای آن را در کادر زیر وارد نمایید.',
        /** Shown when the anonymous first-activation surface is off (404) on a not-yet-active install. */
        anonymousClosedNote: 'فعال‌سازی بدون ورود روی این سرور باز نیست (خاموش است یا مهلت آن تمام شده). از نصب‌کننده بخواهید آن را باز کند.',
        /** Shown to a non-local browser: the ANONYMOUS first activation runs only on the server itself,
            while the operator screen (authenticated import) stays usable from anywhere. */
        remoteActivationNote: 'فعال‌سازی بدون ورود فقط روی خود سرور انجام می‌شود؛ مرورگر را روی همان سرور باز کنید.',
        operatorNote: 'فعال‌سازی مجوز فقط با حساب زیرساخت (اپراتور نصب) انجام می‌شود؛ در صورت نیاز از پیوند ورود بالای صفحه استفاده کنید.',
} as const;

export type LicenseTone = 'success' | 'warning' | 'danger' | 'danger-soft' | 'progress';

export type LicenseStateView = {
        tone: LicenseTone;
        title: string;
        description: string;
        /** «وضعیت مجوز» tile value. */
        licenseStatusLabel: string;
        /** «وضعیت فعال‌سازی» tile value. */
        activationLabel: string;
        /** Whether the license is in force (drives the tile icons and the tile colour). */
        ok: boolean;
};

const views: Record<'active' | 'restricted' | 'invalid' | 'unlicensed', LicenseStateView> = {
        active: {
                tone: 'success',
                title: 'مجوز با موفقیت فعال شد',
                description: 'مجوز این نصب معتبر است و همه امکانات نرم‌افزار در دسترس است.',
                licenseStatusLabel: 'دارای مجوز معتبر',
                activationLabel: 'فعال',
                ok: true,
        },
        restricted: {
                tone: 'warning',
                title: 'مجوز محدود شده است',
                description: 'مجوز این نصب محدودیت دارد و برخی امکانات در دسترس نیست. برای رفع محدودیت، فایل مجوز جدید را ارائه کنید.',
                licenseStatusLabel: 'مجوز محدود',
                activationLabel: 'محدود',
                ok: false,
        },
        invalid: {
                tone: 'danger',
                title: 'مجوز نامعتبر است',
                description: 'مجوز موجود برای این نصب معتبر نیست. فایل مجوز صحیح را ارائه کنید یا با پشتیبانی تماس بگیرید.',
                licenseStatusLabel: 'مجوز نامعتبر',
                activationLabel: 'غیرفعال',
                ok: false,
        },
        unlicensed: {
                tone: 'danger-soft',
                title: 'مجوز فعال نیست',
                description: 'مجوز معتبری برای این نصب شناسایی نشده است. برای فعال‌سازی، فایل مجوز صادرشده را ارائه کنید.',
                licenseStatusLabel: 'فاقد مجوز معتبر',
                activationLabel: 'غیرفعال',
                ok: false,
        },
};

/** Shown until the first status answer arrives, so an active installation never flashes «مجوز فعال نیست». */
export const statusCheckingView: LicenseStateView = {
        tone: 'progress',
        title: 'در حال دریافت وضعیت مجوز...',
        description: 'لطفاً چند لحظه صبر کنید.',
        licenseStatusLabel: 'در حال بررسی',
        activationLabel: 'در حال بررسی',
        ok: false,
};

/** Shown when the status could not be read: the state is unknown, not "unlicensed". */
export const statusUnknownView: LicenseStateView = {
        tone: 'warning',
        title: 'وضعیت مجوز نامشخص است',
        description: 'وضعیت مجوز دریافت نشد. با زدن «به‌روزرسانی وضعیت» دوباره تلاش کنید.',
        licenseStatusLabel: 'نامشخص',
        activationLabel: 'نامشخص',
        ok: false,
};

/** The view of a server license state. An unknown or missing state is treated as unlicensed (never echoed). */
export function licenseStateView(state: string | undefined | null, activating = false): LicenseStateView {
        if (activating) {
                return {
                        tone: 'progress',
                        title: activationStatusMessages.activating,
                        description: 'لطفاً تا پایان بررسی منتظر بمانید و صفحه را نبندید.',
                        licenseStatusLabel: 'در حال بررسی',
                        activationLabel: 'در حال فعال‌سازی',
                        ok: false,
                };
        }
        if (state === 'active' || state === 'restricted' || state === 'invalid') return views[state];
        return views.unlicensed;
}

const reasonLabels: Record<string, string> = {
        license_missing: 'مجوز یافت نشد',
        license_required: 'مجوز یافت نشد',
        license_revoked: 'مجوز ابطال شده است',
        license_cloud_expired: 'مجوز منقضی شده است',
        license_restricted: 'دسترسی محدود شده است',
        license_state_unavailable: 'وضعیت مجوز در دسترس نیست',
        license_status_policy_unapproved: 'وضعیت مجوز در دسترس نیست',
};

/** Codes that all mean "the license content cannot be trusted". */
const invalidContentCodePattern = /^(signature_|kid_|payload_|license_validation_failed|license_invalid|license_kind_changed|license_id_changed|installation_id_invalid)/;

/** The reason shown when the status itself is not known (not loaded yet, or the request failed). */
export const unknownStatusReason = 'وضعیت مجوز مشخص نیست';

/**
 * The Persian reason for the current status. The internal code is mapped and never shown.
 * "License missing" is reserved for a confirmed unlicensed state or an explicit server code:
 * an absent state means the status is unknown, which proves nothing about the license.
 */
export function statusReasonLabel(code: string | undefined | null, state?: string | null): string {
        if (code) {
                const reason = reasonLabels[code];
                if (reason) return reason;
                if (invalidContentCodePattern.test(code)) return 'مجوز معتبر نیست';
                return 'نیاز به بررسی';
        }
        switch (state) {
                case 'unlicensed': return reasonLabels.license_missing ?? unknownStatusReason;
                case 'invalid': return 'مجوز معتبر نیست';
                case 'restricted': return reasonLabels.license_restricted ?? unknownStatusReason;
                case 'active': return 'مجوز معتبر است';
                default: return unknownStatusReason;
        }
}

export function deploymentLabel(mode: string | undefined | null): string {
        if (mode === 'dedicated') return 'اختصاصی';
        if (mode === 'cloud') return 'اشتراکی';
        return 'نامشخص';
}

/** Stable server error codes of the import endpoint, mapped to Persian guidance without technical terms. */
const importErrorMessages: Record<string, string> = {
        license_import_busy: 'عملیات فعال‌سازی دیگری روی این نصب در جریان است. چند لحظه بعد دوباره تلاش کنید.',
        license_import_conflict: 'این مجوز با وضعیت فعلی نصب تعارض دارد. فایل مجوز صحیح را ارائه کنید.',
        license_import_concurrency_conflict: 'هم‌زمان با فعال‌سازی، تغییر دیگری ثبت شد. دوباره تلاش کنید.',
        license_sequence_replay_or_downgrade: 'این فایل مجوز قدیمی‌تر یا تکراری نسبت به مجوز نصب‌شده است. فایل مجوز جدیدتر را ارائه کنید.',
        license_id_change_requires_reactivation: 'مجوز دیگری روی این نصب ثبت شده است. فعال‌سازی مجدد باید طبق روال رسمی انجام شود.',
        installation_identity_changed_reactivation_required: 'مشخصات این نصب تغییر کرده است. فعال‌سازی مجدد لازم است.',
        license_audit_unavailable: 'ثبت گزارش امنیتی فعلاً ممکن نیست و مجوز فعال نشد. کمی بعد دوباره تلاش کنید.',
        installation_identity_proof_unavailable: 'تأیید مشخصات نصب فعلاً ممکن نیست و مجوز فعال نشد. کمی بعد دوباره تلاش کنید.',
        offline_revocation_unavailable: 'بررسی وضعیت ابطال مجوز فعلاً ممکن نیست و مجوز فعال نشد. کمی بعد دوباره تلاش کنید.',
        envelope_invalid: activationStatusMessages.invalidFile,
};

/** The Persian message of a failed import. The raw server answer is never shown. */
export function importErrorMessage(status: number, code?: string): string {
        if (status === 401 || status === 403) return activationStatusMessages.noAccess;
        const mapped = code ? importErrorMessages[code] : undefined;
        if (mapped) return mapped;
        if (status === 503) return activationStatusMessages.securityUnavailable;
        if (status === 409) return importErrorMessages.license_import_conflict ?? activationStatusMessages.generic;
        if (status === 400 || status === 413 || status === 422) return activationStatusMessages.invalidFile;
        return activationStatusMessages.generic;
}
