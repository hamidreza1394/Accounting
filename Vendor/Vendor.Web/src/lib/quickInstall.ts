/**
 * «نصب سریع»: the existing audited Vendor endpoints run in order with one click. Every confirmed step
 * keeps its record id, so a retry continues from the failed step. The license create is idempotent;
 * for the other creates a retry after a lost answer first looks for the record the server may have saved.
 */
import { commonStatusMessage, errorCodeOf, getJson, readErrorBody, sendJson } from './vendorApi';
import { isoDateToUtcInstant } from './jalali';
import { computeFiscalPeriodEnd, defaultFiscalPeriodStart, suggestFiscalPeriodTitle } from './fiscalPeriod';
import { SUBSYSTEM_CATALOG } from './subsystemCatalog';

export type QuickInstallInput = {
  customerType: 'Individual' | 'Legal';
  name: string;
  nationalNumber: string;
  mobile: string;
  subsystems: string[];
  deploymentType: 'Dedicated' | 'Cloud';
  /** Company capabilities of a Dedicated license; only those of a selected subsystem are sent. */
  features?: { code: string; type: 'enabled' | 'max_count'; enabled?: boolean; maxCount?: number }[];
  /** User ceiling of the company on a Dedicated license. */
  maxUsers: number;
  validFrom: string;
  validUntil: string;
  /** First administrator of the company the customer software creates. */
  adminUserName: string;
  adminEmail: string;
  support: { startsAt: string; endsAt: string } | null;
};

export type QuickInstallProgress = {
  customerId?: string;
  contractId?: string;
  installationId?: string;
  /** The one installation identifier the customer software is configured with. */
  installationCode?: string;
  licenseId?: string;
  /** Server-assigned reference of the company a Dedicated license entitles. */
  companyReference?: string;
  issued?: boolean;
  envelopeJson?: string;
  requestId?: string;
  /** The company request that may already be stored; it is replayed unchanged until the answer is known. */
  companyRequest?: Record<string, unknown>;
  provisioningId?: string;
  approval?: { id: string; rowVersion?: string };
  packageJson?: string;
  /** The create whose answer was lost; its retry looks for the saved record before posting again. */
  uncertain?: { step: string };
  /** Written to the customer notes, so a lost create answer can be matched to exactly this registration. */
  token?: string;
};

export const LICENSE_STEP = 'ثبت لایسنس';
export const COMPANY_STEP = 'تعریف خودکار شرکت';

/** Same rule as the customer software (Constants.RegularExpression.Username). */
const ADMIN_USER_NAME = /^[a-zA-Z0-9._@+-]{3,20}$/;

type Saved = { id: string; notes?: string | null };

/** Subsystems the first-run package can carry; the others are licensed but not set up by it. */
export const packageSubsystems = (codes: string[]) =>
  codes.filter(code => SUBSYSTEM_CATALOG.some(entry => entry.code === code && entry.provisionable));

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
  license_not_issuable: 'لایسنس قابل صدور نیست؛ مشتری و نصب باید فعال و لایسنس پیش‌نویس باشد.',
  license_envelope_missing: 'فایل امضاشدهٔ این لایسنس در سرور پیدا نشد.',
  approval_already_pending: 'صدور نیمه‌کاره مانده است؛ دوباره دکمه را بزنید.',
  activation_bundle_license_invalid: 'لایسنس برای ساخت فایل راه‌اندازی معتبر نیست.',
  activation_bundle_license_inactive: 'لایسنس صادرشده و فعال نیست.',
  activation_bundle_revocation_snapshot_missing: 'فهرست ابطال امضا نشد؛ کلید امضای ابطال و مدت اعتبار فهرست ابطال را روی سرور Vendor بررسی کنید.',
  activation_bundle_revocation_snapshot_stale: 'فهرست ابطال قدیمی است و امضای فهرست تازه ممکن نشد.',
  activation_bundle_companies_incomplete: 'بستهٔ معتبر همهٔ شرکت‌های این لایسنس پیدا نشد (ساخته نشده یا مهلت ۲۴ ساعته‌اش گذشته)؛ از صفحهٔ مشتریان «تنظیم راه‌اندازی نصب» را کامل کنید.',
  activation_bundle_package_not_ready: 'بستهٔ شرکت هنوز امضا نشده است.',
  activation_bundle_mode_not_supported: 'فایل راه‌اندازی کامل فقط برای نسخهٔ نصبی ساخته می‌شود.',
  provisioning_company_reference_mapping_required: 'صدور بستهٔ راه‌اندازی شرکت روی این سرور Vendor فعال نشده است.',
  installation_inactive: 'این نصب غیرفعال است؛ آن را فعال کنید و دوباره تلاش کنید.',
  setup_selection_changed: 'راه‌اندازی بازِ این مشتری نصب دیگری را انتخاب کرده است؛ آن را در «راه‌اندازی مشتری» بررسی کنید.',
  approval_resource_stale: 'لایسنس در این فاصله تغییر کرده است؛ از صفحهٔ لایسنس‌ها وضعیت آن را بررسی کنید.',
  idempotency_key_mismatch: 'برای این نصب قبلاً لایسنسی با مشخصات دیگر ثبت شده است.',
  license_envelope_not_ready: 'فایل قفل هنوز آماده نیست؛ صدور کامل نشده است.',
  invalid_provisioning_configuration: 'نام شرکت یا نام کاربری مدیر (۳ تا ۲۰ نویسهٔ لاتین، رقم و . _ @ + -) معتبر نیست.',
  invalid_provisioning_admin_email: 'ایمیل مدیر معتبر نیست.',
  invalid_provisioning_subsystems: 'زیرسیستم‌های انتخاب‌شده در بستهٔ راه‌اندازی قابل استفاده نیستند.',
  provisioning_request_id_conflict: 'درخواست راه‌اندازی قبلاً با مشخصات دیگری ثبت شده است؛ آن را در صفحهٔ «راه‌اندازی» ببینید.',
  provisioning_target_inactive: 'مشتری یا نصب فعال نیست.',
};

export function quickInstallMessage(status: number, code: string, field?: unknown): string {
  const known = CODE_MESSAGES[code] ?? commonStatusMessage(status) ?? 'سرور درخواست را نپذیرفت.';
  const where = typeof field === 'string' ? ` (فیلد: ${FIELD_LABELS[field] ?? field})` : '';
  return `${known}${where}`;
}

async function step<T>(name: string, action: () => Promise<T>): Promise<T> {
  try {
    return await action();
  } catch (reason) {
    const body = (reason as { body?: { field?: unknown } }).body;
    const status = (reason as { status?: number }).status;
    const code = (reason as { code?: string }).code ?? '';
    const message = reason instanceof TypeError
      ? 'ارتباط با سرور Vendor قطع شد. ممکن است رکورد این مرحله ثبت شده باشد؛ دوباره دکمه را بزنید تا رکورد ثبت‌شده پیدا شود یا ثبت تکرار شود.'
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
  if (pending.status === 'PendingElsewhere') {
    throw new Error('درخواست صدور این لایسنس را کاربر دیگری ثبت کرده و در انتظار تصمیم است؛ تا تعیین تکلیف آن در صفحهٔ تأییدها ادامه ندهید.');
  }
  const approval = pending.status === 'Pending'
    ? pending
    : await post<{ id?: string; rowVersion?: string }>(
      `/api/vendor/licenses/${licenseId}/approval-request`, { action: 'issue', rowVersion: license.rowVersion });
  await post(`/api/vendor/approvals/${created(approval)}/decision`,
    { decision: 'Approved', rowVersion: approval.rowVersion, comment: 'تأیید خودکار صدور توسط همان اپراتور مجاز' });
}

/** `sendJson` answers `{}` for an unreadable body, so a cut-off download must not count as a finished file. */
function signedFile(value: unknown): string {
  const file = (value ?? {}) as Record<string, unknown>;
  if (['keyId', 'algorithm', 'payloadJson', 'signatureBase64'].some(key => typeof file[key] !== 'string' || !file[key])) {
    throw new Error('فایل راه‌اندازی ناقص دریافت شد؛ دوباره دکمه را بزنید تا دریافت تکرار شود.');
  }
  return JSON.stringify(value, null, 2);
}

/** Company (named after the customer), fiscal year and first admin, signed for the customer software. */
async function setUpCompany(
  input: QuickInstallInput,
  progress: QuickInstallProgress,
  save: (patch: QuickInstallProgress) => void,
): Promise<void> {
  if (!progress.provisioningId) {
    // Kept before the request, so a lost answer is retried with the same content instead of a second company.
    if (!progress.companyRequest) {
      const start = defaultFiscalPeriodStart();
      const end = computeFiscalPeriodEnd(start) ?? '';
      const requestId = crypto.randomUUID();
      save({ requestId, companyRequest: {
        requestId,
        customerId: progress.customerId,
        installationId: progress.installationId,
        licenseId: progress.licenseId,
        companyName: input.name.trim(),
        companyType: 'independent',
        initialAdminUserName: input.adminUserName.trim(),
        initialAdminEmail: input.adminEmail.trim(),
        subsystems: packageSubsystems(input.subsystems),
        fiscalPeriodTitle: suggestFiscalPeriodTitle(start, end),
        fiscalPeriodStartDate: start,
        fiscalPeriodEndDate: end,
        parentCompanyReference: null,
        ...(progress.companyReference ? { companyReference: progress.companyReference } : {}),
      } });
    }
    try {
      const provisioningId = created(await post('/api/vendor/provisioning-requests/', progress.companyRequest));
      delete progress.uncertain;
      save({ provisioningId });
    } catch (reason) {
      const { status, code } = reason as { status?: number; code?: string };
      // The server checks the input before anything is stored, so this refusal always proves nothing was;
      // any other 4xx proves it only while no earlier answer was lost.
      const refused = code?.startsWith('invalid_provisioning_') ||
        (!progress.uncertain && status !== undefined && status >= 400 && status < 500);
      if (refused) {
        delete progress.uncertain;
        delete progress.companyRequest;
        save({});
      } else save({ uncertain: { step: COMPANY_STEP } });
      throw reason;
    }
  }

  const url = `/api/vendor/provisioning-requests/${progress.provisioningId}`;
  const request = await getJson<{ status: string; rowVersion: string }>(url, fail);
  if (request.status === 'AwaitingSigner') {
    if (!progress.approval) {
      // A request whose answer was lost is picked up again instead of failing as "already pending".
      const pending = await getJson<{ status?: string; id?: string; rowVersion?: string }>(
        `/api/vendor/approvals/pending/provisioning/${progress.provisioningId}`, fail);
      const approval = pending.status === 'Pending'
        ? pending
        : await post<{ id?: string; rowVersion?: string }>(`${url}/approval-request`, { rowVersion: request.rowVersion });
      save({ approval: { ...approval, id: created(approval) } });
    }
    await post(`/api/vendor/approvals/${progress.approval!.id}/decision`,
      { decision: 'Approved', rowVersion: progress.approval!.rowVersion, comment: 'تأیید خودکار صدور توسط همان اپراتور مجاز' });
  }
  save({ packageJson: signedFile(await post(`${url}/package/export`, {})) });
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

/** The registration token stored in the notes identifies the customer; a name could belong to someone else. */
async function customerByToken(token: string): Promise<string | undefined> {
  const pageOf = (page: number) => getJson<{ items: Saved[]; totalPages: number }>(
    `/api/vendor/customers/?page=${page}&pageSize=100`, fail);
  const idIn = (items: Saved[]) => items.find(item => item.notes?.includes(token))?.id;
  const first = await pageOf(1);
  // A new number is usually on the last page, but explicit numbers may sort after it.
  for (let page = first.totalPages; page > 1; page--) {
    const id = idIn((await pageOf(page)).items);
    if (id) return id;
  }
  return idIn(first.items);
}

/** This flow created the customer, so its only record of the given kind is the one being looked for. */
async function onlyRecordOf(resource: 'contracts' | 'installations', customerId: string): Promise<Saved | undefined> {
  const page = await getJson<{ items: Saved[] }>(
    `/api/vendor/${resource}/?customerId=${customerId}&page=1&pageSize=1`, fail);
  return page.items[0];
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
  // The customer software only signs in Latin user names; refuse before anything is created.
  // Checked on a resumed run too, until the name is stored in the company request.
  if (!progress.companyRequest && !progress.provisioningId && !ADMIN_USER_NAME.test(input.adminUserName.trim())) {
    throw new QuickInstallError('مدیر برنامهٔ مشتری',
      'نام کاربری مدیر باید ۳ تا ۲۰ نویسهٔ لاتین باشد (حروف انگلیسی، عدد و . _ - @ +)، مثلاً admin1.');
  }
  const createOnce = (label: string, find: () => Promise<string | undefined>, url: string, payload: unknown,
    onCreated?: (value: unknown) => void) =>
    step(label, async () => {
      if (progress.uncertain?.step === label) {
        const found = await find();
        if (found) { delete progress.uncertain; return found; }
      }
      try {
        const value = await post<{ id?: unknown }>(url, payload);
        const id = created(value);
        onCreated?.(value);
        delete progress.uncertain;
        return id;
      } catch (reason) {
        const status = (reason as { status?: number }).status;
        // Only a 4xx proves that nothing was stored; a lost or unreadable answer does not.
        if (status === undefined || status < 400 || status >= 500) save({ uncertain: { step: label } });
        else if (progress.uncertain) {
          // Not found and now refused outright: nothing was stored, so the input may be corrected.
          delete progress.uncertain;
          save({});
        }
        throw reason;
      }
    });

  if (!progress.customerId) {
    if (!progress.token) save({ token: crypto.randomUUID() });
    const token = progress.token!;
    const id = await createOnce('ثبت مشتری', () => customerByToken(token), '/api/vendor/customers/', {
      legalName: name,
      customerType: input.customerType,
      [input.customerType === 'Legal' ? 'nationalId' : 'nationalCode']: input.nationalNumber.trim() || null,
      mobile: input.mobile.trim() || null,
      notes: `نصب سریع؛ کد ثبت: ${token}`,
    });
    save({ customerId: id });
  }

  if (input.support && !progress.contractId) {
    const support = input.support;
    const id = await createOnce('ثبت قرارداد پشتیبانی', async () => (await onlyRecordOf('contracts', progress.customerId!))?.id, '/api/vendor/contracts/', {
      customerId: progress.customerId,
      contractNumber: `SUP-${input.support!.startsAt.replaceAll('-', '')}-1`,
      startsAtUtc: isoDateToUtcInstant(support.startsAt),
      endsAtUtc: isoDateToUtcInstant(support.endsAt),
      currencyCode: 'IRR',
      contractType: 'Support',
      title: 'قرارداد پشتیبانی',
    });
    save({ contractId: id });
  }

  if (!progress.installationId) {
    let installationCode = '';
    const keepCode = (value: unknown) => {
      installationCode = (value as { installationCode?: string } | undefined)?.installationCode ?? '';
    };
    const id = await createOnce('ثبت نصب', async () => {
      const record = await onlyRecordOf('installations', progress.customerId!);
      keepCode(record);
      return record?.id;
    }, '/api/vendor/installations/', {
      customerId: progress.customerId,
      name: `نصب ${name}`.slice(0, 200),
      environment: 'Production',
      deploymentType: input.deploymentType,
    }, keepCode);
    save({ installationId: id, installationCode });
  }

  if (!progress.licenseId) {
    const productCode = await step(LICENSE_STEP, async () => {
      const defaults = await getJson<{ resolvedProductCode?: string; products?: { code: string }[] }>(
        `/api/vendor/license-defaults?customerId=${progress.customerId}`, fail);
      return defaults.resolvedProductCode ?? defaults.products?.[0]?.code;
    });
    // The idempotency key replays a license whose answer was lost, so nothing has to be looked up.
    const id = await createOnce(LICENSE_STEP, async () => undefined, '/api/vendor/licenses/', {
        customerId: progress.customerId,
        contractId: progress.contractId ?? null,
        installationId: progress.installationId,
        idempotencyKey: `quick-${progress.installationId}`,
        productCode,
        licenseKind: input.validUntil ? 'term' : 'perpetual',
        maxCompanies: 1,
        // Dedicated: company-scoped, the only shape the single-file activation accepts.
        ...(input.deploymentType === 'Dedicated'
          ? { subsystems: [], companies: [{ descriptor: name, modules: input.subsystems, maxUsers: input.maxUsers,
              features: (input.features ?? []).filter(feature => input.subsystems.includes(feature.code.split('.')[0]!)) }] }
          : { subsystems: input.subsystems }),
        validFromUtc: isoDateToUtcInstant(input.validFrom),
        validUntilUtc: input.validUntil ? isoDateToUtcInstant(input.validUntil) : null,
    });
    save({ licenseId: id });
  }

  if (input.deploymentType === 'Dedicated' && !progress.companyReference) {
    const companyReference = await step(LICENSE_STEP, async () => {
      const license = await getJson<{ companies?: { companyReference?: string }[] | null }>(
        `/api/vendor/licenses/${progress.licenseId}`, fail);
      const reference = license.companies?.[0]?.companyReference;
      if (!reference) throw new Error('سرور شناسهٔ شرکتِ لایسنس را برنگرداند.');
      return reference;
    });
    save({ companyReference });
  }

  if (!progress.issued) {
    await step('صدور قفل', () => issueLicense(progress.licenseId!));
    save({ issued: true });
  }

  if (!progress.envelopeJson) {
    save({ envelopeJson: await step('دریافت فایل قفل', () => exportEnvelope(progress.licenseId!)) });
  }

  if (!progress.packageJson) {
    await step(COMPANY_STEP, () => setUpCompany(input, progress, save));
  }
}

/**
 * The one file the Customer activation page accepts: license, revocation list and company setup. Without ids the
 * server picks the latest valid setup package of every licensed company and refuses if one is missing.
 */
export async function exportActivationBundle(licenseId: string, ...provisioningIds: string[]): Promise<string> {
  const bundle = await sendJson<{ licenseEnvelopeJson?: string }>(
    `/api/vendor/licenses/${licenseId}/activation-bundle/export`, 'POST',
    provisioningIds.length ? { provisioningRequestIds: provisioningIds } : {},
    (status, code) => quickInstallMessage(status, code));
  if (!bundle.licenseEnvelopeJson) throw new Error('فایل راه‌اندازی کامل ناقص دریافت شد؛ دوباره تلاش کنید.');
  return JSON.stringify(bundle);
}

export type QuickInstallReadiness = { ready: boolean; temporary: boolean; problems: string[] };

/**
 * What this Vendor server still lacks for the single activation file. Null when that is unknown (network error, refused
 * or malformed answer); the caller must treat null as «not ready».
 */
export async function fetchQuickInstallReadiness(): Promise<QuickInstallReadiness | null> {
  try {
    const response = await fetch('/api/vendor/quick-install/readiness', { credentials: 'same-origin', cache: 'no-store' });
    if (!response.ok) return null;
    const body = await response.json() as Partial<QuickInstallReadiness> | null;
    if (!body || typeof body.ready !== 'boolean' || !Array.isArray(body.problems) ||
      !body.problems.every(problem => typeof problem === 'string')) return null;
    return { ready: body.ready && body.problems.length === 0, temporary: body.temporary === true, problems: body.problems };
  } catch {
    return null;
  }
}
