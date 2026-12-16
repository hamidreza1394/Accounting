import { commonStatusMessage } from '@/lib/vendorApi';

/**
 * Client view of the Vendor customer setup contract (D-127, docs/VENDOR_CUSTOMER_SETUP.md §3).
 * Step completion comes ONLY from the server's `verifiedSteps`; nothing here infers completion.
 */

export type SetupStatus = 'InProgress' | 'Completed' | 'Cancelled';

export type SetupResponse = {
  id: string;
  customerId: string;
  status: SetupStatus | string;
  currentStep: number;
  contractSkipped: boolean;
  verifiedSteps: number[];
  contractId: string | null;
  licenseId: string | null;
  installationId: string | null;
  provisioningRequestId: string | null;
  softwareStatus: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  completedAtUtc: string | null;
  rowVersion: string;
};

export type SoftwareStatus = 'Ready' | 'InProgress' | 'AwaitingActivation' | 'Active' | 'Failed';
export type ProfileCompleteness = 'Basic' | 'Incomplete' | 'Complete';
export type SupportStatus = 'None' | 'Active' | 'Expired';

export type CustomerSummaryResponse = {
  customerId: string;
  softwareStatus: SoftwareStatus | string;
  profileCompleteness: ProfileCompleteness | string;
  missingProfileFields: string[];
  contractCount?: number;
  licenseCount?: number;
  installationCount?: number;
  provisioningRequestCount?: number;
  activationRequestCount?: number;
  nearestLicenseExpiryUtc: string | null;
  supportStatus: SupportStatus | string;
  warnings: string[];
  activeSetupId: string | null;
};

export type SetupStep = {
  step: number;
  title: string;
  description: string;
  critical: boolean;
};

export const SETUP_STEPS: readonly SetupStep[] = [
  { step: 1, title: 'مشتری', description: 'ثبت یا انتخاب مشتری با حداقل اطلاعات اجباری.', critical: true },
  { step: 2, title: 'قرارداد', description: 'اختیاری؛ می‌توانید بدون قرارداد ادامه دهید.', critical: false },
  { step: 3, title: 'محصول و مجوز', description: 'ثبت لایسنس پیش‌نویس با زیرسیستم‌ها و سقف شرکت.', critical: true },
  { step: 4, title: 'نصب', description: 'ثبت نصب و نوع استقرار؛ کد نصب خودکار ساخته می‌شود.', critical: true },
  { step: 5, title: 'بازبینی و صدور مجوز', description: 'همان اپراتور مجاز درخواست صدور را تأیید می‌کند؛ لایسنس فقط پس از امضای سرور صادرشده محسوب می‌شود.', critical: true },
  { step: 6, title: 'تنظیمات Provisioning', description: 'ثبت درخواست راه‌اندازی برای همین نصب.', critical: true },
  { step: 7, title: 'درخواست فعال‌سازی (بستهٔ امضاشده)', description: 'پس از تأیید و امضای سرور، بستهٔ امضاشده آمادهٔ تحویل است.', critical: true },
  { step: 8, title: 'نصب مجوز و اتمام', description: 'فایل پاسخ امضاشدهٔ مشتری باید با نتیجهٔ موفق ثبت شود.', critical: true },
];

export const CRITICAL_STEPS: readonly number[] = SETUP_STEPS.filter(item => item.critical).map(item => item.step);

export type SetupStage = {
  index: number;
  title: string;
  steps: readonly number[];
};

/**
 * Five concise operator-facing stages grouped strictly over the 8 server-verified D-127 steps.
 * Stage completion and progress percentage come exclusively from `verifiedSteps`.
 */
export const SETUP_STAGES: readonly SetupStage[] = [
  { index: 1, title: 'مشتری و قرارداد', steps: [1, 2] },
  { index: 2, title: 'محصول و نصب', steps: [3, 4] },
  { index: 3, title: 'بازبینی و صدور', steps: [5] },
  { index: 4, title: 'پیکربندی و فعال‌سازی', steps: [6, 7] },
  { index: 5, title: 'تأیید و تکمیل', steps: [8] },
];

export type StepVisualState = 'verified' | 'current' | 'needs-fix' | 'skipped' | 'remaining';

export function stepVisualStateOf(
  setup: Pick<SetupResponse, 'verifiedSteps' | 'currentStep' | 'contractSkipped'> | null | undefined,
  step: number,
  viewStep: number,
): StepVisualState {
  const verified = isStepVerified(setup, step);
  if (verified) return 'verified';
  const def = SETUP_STEPS.find(item => item.step === step);
  if (step === 2 && Boolean(setup?.contractSkipped)) return 'skipped';
  if (setup && def?.critical && step < setup.currentStep) return 'needs-fix';
  if (step === viewStep) return 'current';
  return 'remaining';
}

export function stageStateOf(
  stage: SetupStage,
  setup: Pick<SetupResponse, 'verifiedSteps' | 'currentStep' | 'contractSkipped'> | null | undefined,
  viewStep: number,
): StepVisualState {
  const criticalInStage = stage.steps.filter(step => CRITICAL_STEPS.includes(step));
  if (setup && criticalInStage.length > 0 && criticalInStage.every(step => isStepVerified(setup, step))) {
    return 'verified';
  }
  if (setup && criticalInStage.some(step => step < setup.currentStep && !isStepVerified(setup, step))) {
    return 'needs-fix';
  }
  if (stage.steps.includes(viewStep)) return 'current';
  return 'remaining';
}

/** First critical step strictly before `setup.currentStep` that is no longer verified in the server. */
export function firstUnverifiedCriticalStep(
  setup: Pick<SetupResponse, 'verifiedSteps' | 'currentStep' | 'status'> | null | undefined,
): number | null {
  if (!setup || setup.status !== 'InProgress') return null;
  for (const step of CRITICAL_STEPS) {
    if (step < setup.currentStep && !isStepVerified(setup, step)) return step;
  }
  return null;
}

/** Highest server-verified step number (or null if none verified yet). */
export function lastVerifiedStepOf(verifiedSteps: readonly number[] | null | undefined): SetupStep | null {
  if (!Array.isArray(verifiedSteps) || verifiedSteps.length === 0) return null;
  const max = Math.max(...verifiedSteps.filter(step => Number.isInteger(step) && step >= 1 && step <= 8));
  return Number.isFinite(max) ? (SETUP_STEPS.find(item => item.step === max) ?? null) : null;
}

/** Progress uses critical steps only (contract §3); only server-verified steps count. */
export function progressPercent(verifiedSteps: readonly number[]): number {
  const verified = CRITICAL_STEPS.filter(step => verifiedSteps.includes(step)).length;
  return Math.round((verified / CRITICAL_STEPS.length) * 100);
}

export function isStepVerified(setup: Pick<SetupResponse, 'verifiedSteps'> | null | undefined, step: number): boolean {
  return Boolean(setup && Array.isArray(setup.verifiedSteps) && setup.verifiedSteps.includes(step));
}

export const SETUP_STATUS_LABELS: Record<string, string> = {
  InProgress: 'در حال انجام',
  Completed: 'تکمیل‌شده',
  Cancelled: 'لغوشده',
};

export const SOFTWARE_STATUS_LABELS: Record<string, string> = {
  Ready: 'آماده راه‌اندازی',
  InProgress: 'در حال راه‌اندازی',
  AwaitingActivation: 'در انتظار فعال‌سازی',
  Active: 'فعال',
  Failed: 'دارای خطای راه‌اندازی',
};

export const PROFILE_COMPLETENESS_LABELS: Record<string, string> = {
  Basic: 'اطلاعات پایه ثبت شده',
  Incomplete: 'اطلاعات تکمیلی ناقص',
  Complete: 'پرونده تکمیل شده',
};

export const SUPPORT_STATUS_LABELS: Record<string, string> = {
  None: 'بدون اطلاعات پشتیبانی',
  Active: 'پشتیبانی فعال',
  Expired: 'پشتیبانی منقضی',
};

export const SUMMARY_WARNING_LABELS: Record<string, string> = {
  support_expired: 'پشتیبانی مجوز دائمی منقضی شده است (فقط هشدار؛ مانع کار نیست).',
  license_expiring_soon: 'اعتبار یک لایسنس مدت‌دار کمتر از ۳۰ روز دیگر پایان می‌یابد.',
  license_expired: 'اعتبار یک لایسنس پایان یافته است.',
  no_contract: 'برای این مشتری قراردادی ثبت نشده است (بدون قرارداد).',
  profile_incomplete: 'اطلاعات تکمیلی پرونده ناقص است.',
};

export function labelOf(map: Record<string, string>, value: unknown, fallback = 'نامشخص'): string {
  return typeof value === 'string' && map[value] ? map[value]! : fallback;
}

export const STALE_SETUP_MESSAGE =
  'راه‌اندازی هم‌زمان در جای دیگری تغییر کرده است؛ آخرین وضعیت از سرور دوباره بارگذاری شد. لطفاً اقدام خود را دوباره انجام دهید.';

export const STEP_NOT_SATISFIED_MESSAGE =
  'مرحلهٔ حیاتی قبلی هنوز در سرور تأیید نشده است؛ ابتدا آن مرحله را کامل کنید. وضعیت مراحل فقط از سوابق واقعی سرور محاسبه می‌شود.';

/**
 * Lists the critical steps up to `throughStep` that the server no longer reports as verified, e.g. when
 * a license stopped being Issued after the user had passed step 5. Uses only server `verifiedSteps`.
 */
export function unverifiedStepsMessage(verifiedSteps: readonly number[], throughStep = 8): string {
  const missing = SETUP_STEPS.filter(item => item.critical && item.step <= throughStep && !verifiedSteps.includes(item.step));
  if (missing.length === 0) return STEP_NOT_SATISFIED_MESSAGE;
  const names = missing.map(item => `${item.step.toLocaleString('fa-IR')}. ${item.title}`).join('، ');
  return `این مراحل اکنون در سرور تأیید نشده‌اند (ممکن است شواهد قبلی، مثلاً صدور لایسنس، دیگر برقرار نباشد): ${names}. آن‌ها را دوباره کامل کنید.`;
}

/** Persian messages for the setup API error codes in the contract (§3 API table). */
export function setupErrorMessage(status: number, code: string): string {
  if (code === 'setup_in_progress') return 'برای این مشتری یک راه‌اندازی باز وجود دارد؛ همان راه‌اندازی ادامه داده می‌شود.';
  if (code === 'customer_not_found') return 'مشتری انتخاب‌شده وجود ندارد یا در دسترس نیست.';
  if (code === 'invalid_setup_step') return 'شمارهٔ مرحله معتبر نیست.';
  if (code === 'setup_link_customer_mismatch') return 'رکورد انتخاب‌شده متعلق به همین مشتری نیست.';
  if (code === 'stale_row_version') return STALE_SETUP_MESSAGE;
  if (code === 'invalid_row_version') return 'نسخهٔ اطلاعات راه‌اندازی معتبر نیست؛ صفحه را تازه‌سازی کنید.';
  if (code === 'setup_not_in_progress') return 'این راه‌اندازی دیگر باز نیست (تکمیل یا لغو شده است) و قابل تغییر نیست.';
  if (code === 'setup_step_not_satisfied') return STEP_NOT_SATISFIED_MESSAGE;
  if (code === 'setup_provisioning_installation_mismatch') return 'درخواست راه‌اندازی متصل به نصب دیگری است؛ ابتدا نصب را اصلاح کنید.';
  if (code === 'setup_provisioning_license_mismatch') return 'درخواست راه‌اندازی برای لایسنس دیگری صادر شده است؛ لایسنس یا درخواست راه‌اندازی را اصلاح کنید.';
  if (code === 'invalid_setup_status') return 'فیلتر وضعیت راه‌اندازی معتبر نیست.';
  if (status === 404) return 'راه‌اندازی یا مشتری موردنظر یافت نشد.';
  return commonStatusMessage(status) ?? 'عملیات راه‌اندازی انجام نشد؛ دوباره تلاش کنید.';
}

/** Messages for the existing license issuance approval endpoint (`POST /api/vendor/licenses/{id}/approval-request`). */
export function issuanceRequestErrorMessage(status: number, code: string): string {
  if (code === 'approval_already_pending') return 'برای این لایسنس درخواست تأیید در انتظار وجود دارد؛ وضعیت را تازه‌سازی کنید تا همان درخواست ادامه یابد.';
  if (code === 'stale_row_version') return 'لایسنس تغییر کرده است؛ وضعیت را تازه‌سازی و دوباره تلاش کنید.';
  if (code === 'invalid_license_transition') return 'فقط لایسنس پیش‌نویس قابل درخواست صدور است.';
  if (code === 'invalid_license_approval_request') return 'درخواست صدور معتبر نیست؛ وضعیت را تازه‌سازی کنید.';
  if (status === 403) return 'حساب شما مجوز درخواست صدور لایسنس را ندارد.';
  if (status === 404) return 'لایسنس یافت نشد.';
  return commonStatusMessage(status) ?? 'ثبت درخواست صدور ناموفق بود.';
}
