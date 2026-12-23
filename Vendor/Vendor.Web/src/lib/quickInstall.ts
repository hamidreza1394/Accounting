/**
 * «نصب سریع»: the existing audited Vendor endpoints run in order with one click. Every confirmed step
 * keeps its record id, so a retry continues from the failed step. Only the license create is
 * idempotent: if an answer is lost in transit the operator is told to check the list first.
 */
import { commonStatusMessage, errorCodeOf, getJson, readErrorBody, sendJson } from './vendorApi';
import { isoDateToUtcInstant } from './jalali';

export type QuickInstallInput = {
  customerType: 'Individual' | 'Legal';
  name: string;
  nationalNumber: string;
  mobile: string;
  subsystems: string[];
  deploymentType: 'Dedicated' | 'Cloud';
  validFrom: string;
  validUntil: string;
  support: { startsAt: string; endsAt: string } | null;
};

export type QuickInstallProgress = {
  customerId?: string;
  contractId?: string;
  installationId?: string;
  licenseId?: string;
  issued?: boolean;
  envelopeJson?: string;
};

export class QuickInstallError extends Error {
  constructor(readonly step: string, message: string) {
    super(message);
  }
}

const FIELD_LABELS: Record<string, string> = {
  nationalCode: 'کد ملی', nationalId: 'شناسه ملی', mobile: 'موبایل', legalName: 'نام',
  maxCompanies: 'سقف شرکت', productCode: 'محصول', installationCode: 'کد نصب',
};

const CODE_MESSAGES: Record<string, string> = {
  invalid_customer: 'مشخصات مشتری معتبر نیست؛ نام، کد/شناسه ملی و موبایل را بررسی کنید.',
  customer_national_code_exists: 'این کد ملی قبلاً برای مشتری دیگری ثبت شده است.',
  customer_national_id_exists: 'این شناسه ملی قبلاً برای مشتری دیگری ثبت شده است.',
  invalid_contract: 'تاریخ‌های قرارداد پشتیبانی معتبر نیست.',
  contract_number_exists: 'شماره قرارداد تکراری است.',
  invalid_installation: 'اطلاعات نصب معتبر نیست.',
  invalid_license: 'اطلاعات لایسنس معتبر نیست.',
  installation_license_exists: 'برای این نصب قبلاً لایسنس تعریف شده است؛ لایسنس تکراری ساخته نشد.',
  trade_requires_company_scope: 'زیرسیستم واردات بازرگانی در این مسیر قابل فروش نیست.',
  license_term_invalid: 'بازهٔ اعتبار لایسنس معتبر نیست؛ پایان باید پس از شروع باشد.',
  license_envelope_not_currently_valid: 'اعتبار لایسنس هنوز شروع نشده یا پایان یافته است.',
  license_envelope_signing_key_untrusted: 'کلید امضای این لایسنس در Trust سرور Vendor معتبر نیست.',
  license_envelope_missing: 'فایل امضاشدهٔ این لایسنس در سرور پیدا نشد.',
  approval_already_pending: 'صدور این لایسنس نیمه‌کاره مانده است؛ دوباره دکمه را بزنید.',
  approval_resource_stale: 'لایسنس در این فاصله تغییر کرده است؛ از صفحهٔ لایسنس‌ها وضعیت آن را بررسی کنید.',
  idempotency_key_mismatch: 'برای این نصب قبلاً لایسنسی با مشخصات دیگر ثبت شده است.',
  license_envelope_not_ready: 'فایل قفل هنوز آماده نیست؛ صدور کامل نشده است.',
};

export function quickInstallMessage(status: number, code: string, field?: unknown): string {
  const known = CODE_MESSAGES[code] ?? commonStatusMessage(status) ?? 'سرور درخواست را نپذیرفت.';
  const where = typeof field === 'string' ? ` (فیلد: ${FIELD_LABELS[field] ?? field})` : '';
  return `${known}${where}${code ? ` [کد خطا: ${code}]` : ` [HTTP ${status}]`}`;
}

async function step<T>(name: string, action: () => Promise<T>): Promise<T> {
  try {
    return await action();
  } catch (reason) {
    const body = (reason as { body?: { field?: unknown } }).body;
    const status = (reason as { status?: number }).status;
    const code = (reason as { code?: string }).code ?? '';
    const message = reason instanceof TypeError
      ? 'ارتباط با سرور Vendor قطع شد. ممکن است رکورد این مرحله ثبت شده باشد؛ پیش از تکرار، فهرست مربوط را بررسی کنید.'
      : status && body?.field ? quickInstallMessage(status, code, body.field) : (reason as Error).message;
    throw new QuickInstallError(name, message);
  }
}

const post = <T>(url: string, payload: unknown) =>
  sendJson<T>(url, 'POST', payload, (status, code) => quickInstallMessage(status, code));

const fail = (status: number, code: string) => quickInstallMessage(status, code);

function created(value: { id?: unknown }): string {
  if (typeof value?.id !== 'string') throw new Error('سرور شناسهٔ رکورد ثبت‌شده را برنگرداند.');
  return value.id;
}

/** Issues a draft license: the signed-in operator's request is approved automatically (D-109). */
export async function issueLicense(licenseId: string): Promise<void> {
  const license = await getJson<{ status: string; rowVersion: string }>(`/api/vendor/licenses/${licenseId}`, fail);
  if (license.status === 'Issued') return;
  const pending = await getJson<{ status?: string; id?: string; rowVersion?: string }>(
    `/api/vendor/approvals/pending/license/${licenseId}`, fail);
  const approval = pending.status === 'Pending'
    ? pending
    : await post<{ id?: string; rowVersion?: string }>(
      `/api/vendor/licenses/${licenseId}/approval-request`, { action: 'issue', rowVersion: license.rowVersion });
  await post(`/api/vendor/approvals/${created(approval)}/decision`,
    { decision: 'Approved', rowVersion: approval.rowVersion, comment: 'تأیید خودکار صدور توسط همان اپراتور مجاز' });
}

async function exportEnvelope(licenseId: string): Promise<string> {
  const response = await fetch(`/api/vendor/licenses/${licenseId}/envelope/export`, {
    credentials: 'same-origin', cache: 'no-store',
  });
  if (!response.ok) {
    const code = errorCodeOf(await readErrorBody(response));
    throw new Error(quickInstallMessage(response.status, code));
  }
  return response.text();
}

export async function runQuickInstall(
  input: QuickInstallInput,
  progress: QuickInstallProgress,
  onProgress: (next: QuickInstallProgress) => void,
): Promise<void> {
  const save = (patch: QuickInstallProgress) => {
    Object.assign(progress, patch);
    onProgress({ ...progress });
  };
  const name = input.name.trim();

  if (!progress.customerId) {
    const id = await step('ثبت مشتری', async () => created(await post('/api/vendor/customers/', {
      legalName: name,
      customerType: input.customerType,
      [input.customerType === 'Legal' ? 'nationalId' : 'nationalCode']: input.nationalNumber.trim() || null,
      mobile: input.mobile.trim() || null,
    })));
    save({ customerId: id });
  }

  if (input.support && !progress.contractId) {
    const support = input.support;
    const id = await step('ثبت قرارداد پشتیبانی', async () => created(await post('/api/vendor/contracts/', {
      customerId: progress.customerId,
      contractNumber: `SUP-${input.support!.startsAt.replaceAll('-', '')}-1`,
      startsAtUtc: isoDateToUtcInstant(support.startsAt),
      endsAtUtc: isoDateToUtcInstant(support.endsAt),
      currencyCode: 'IRR',
      contractType: 'Support',
      title: 'قرارداد پشتیبانی',
    })));
    save({ contractId: id });
  }

  if (!progress.installationId) {
    const id = await step('ثبت نصب', async () => created(await post('/api/vendor/installations/', {
      customerId: progress.customerId,
      name: `نصب ${name}`.slice(0, 200),
      environment: 'Production',
      deploymentType: input.deploymentType,
    })));
    save({ installationId: id });
  }

  if (!progress.licenseId) {
    const id = await step('ثبت لایسنس', async () => {
      const defaults = await getJson<{ resolvedProductCode?: string; products?: { code: string }[] }>(
        `/api/vendor/license-defaults?customerId=${progress.customerId}`, fail);
      const productCode = defaults.resolvedProductCode ?? defaults.products?.[0]?.code;
      return created(await post('/api/vendor/licenses/', {
        customerId: progress.customerId,
        contractId: progress.contractId ?? null,
        installationId: progress.installationId,
        idempotencyKey: `quick-${progress.installationId}`,
        productCode,
        licenseKind: input.validUntil ? 'term' : 'perpetual',
        maxCompanies: 1,
        subsystems: input.subsystems,
        validFromUtc: isoDateToUtcInstant(input.validFrom),
        validUntilUtc: input.validUntil ? isoDateToUtcInstant(input.validUntil) : null,
      }));
    });
    save({ licenseId: id });
  }

  if (!progress.issued) {
    await step('صدور قفل', () => issueLicense(progress.licenseId!));
    save({ issued: true });
  }

  save({ envelopeJson: await step('دریافت فایل قفل', () => exportEnvelope(progress.licenseId!)) });
}
