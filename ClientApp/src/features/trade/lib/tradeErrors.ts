import { ApiError } from '@/api/client';
import { TradeContractError } from '../api/tradeTypes';
import type { PartyFieldKey } from './partyValidation';
import type { ProductFieldKey } from './productValidation';
import { tradeTexts } from './tradeLabels';

/** The fields of the import case forms (S3-2); the list search and the item change dialog share the mapping. */
export type ImportCaseFieldKey =
  | 'caseNumber'
  | 'productIds'
  | 'productId'
  | 'reason'
  | 'replacesImportCaseId'
  | 'replacementReason'
  | 'replacementEvidenceReference'
  | 'search';

/**
 * What a failed Trade request means for the page. The 409s differ only by the machine code in the
 * ProblemDetails `detail` (exposed as `ApiError.problemCode`), so each one gets its own Persian
 * message here; the raw server text is never shown. Nothing here ever includes a submitted value.
 */
export type TradeFailureKind =
  | 'validation'
  | 'duplicate-code'
  | 'concurrency'
  | 'period-read-only'
  | 'context-required'
  | 'module-unavailable'
  | 'forbidden'
  | 'too-large'
  | 'invalid-body'
  | 'not-found'
  | 'network'
  | 'generic';

export type TradeFailure<K extends string = PartyFieldKey> = {
  kind: TradeFailureKind;
  message: string;
  /** Messages for the fields of the form (400 validation, and the duplicate code on `code`). */
  fieldErrors: Partial<Record<K, string>>;
  status: number | null;
};

/** What differs between the Trade forms: the form's fields and the texts/codes that name the record. */
type FailureSubject<K extends string> = {
  fieldKeys: readonly K[];
  /** Indexed field names (a line of a list form) that are kept besides `fieldKeys`. */
  fieldKeyPattern?: RegExp;
  duplicateProblemCode: string;
  duplicateMessage: string;
  /** The field the duplicate error lands on; `null` when the duplicate is not about one field. */
  duplicateFieldKey: K | null;
  concurrencyMessage: string;
  notFoundMessage: string;
  /** Further machine codes of this form with their own Persian message (never the server's text). */
  extraProblemMessages?: Readonly<Record<string, string>>;
};

const partyFieldKeys: readonly PartyFieldKey[] = ['code', 'legalName', 'displayName', 'legalIdentifier', 'countryCode', 'roles'];

export type ProfileFieldKey =
  | 'maxItemsPerCase'
  | 'maxItemsPerProforma'
  | 'maxCurrentProformasPerCase'
  | 'maxCurrentOrderRegistrationsPerCase'
  | 'allowedIncoterms'
  | 'profileVersion';

export const profileMessages = {
  duplicateVersion: 'نسخهٔ دیگری از پروفایل همین حالا منتشر شده است. اطلاعات تازه را بارگذاری کنید و دوباره منتشر کنید.',
  notFound: 'پروفایلی برای این شرکت هنوز منتشر نشده است.',
} as const;

const profileFieldKeys: readonly ProfileFieldKey[] = [
  'maxItemsPerCase',
  'maxItemsPerProforma',
  'maxCurrentProformasPerCase',
  'maxCurrentOrderRegistrationsPerCase',
  'allowedIncoterms',
  'profileVersion',
];

export const tradeMessages = {
  duplicateCode: 'این کد پیش‌تر برای طرف‌حساب دیگری ثبت شده است. کد دیگری وارد کنید.',
  concurrency:
    'این طرف‌حساب در فاصلهٔ باز بودن فرم توسط کاربر دیگری تغییر کرده است. اطلاعات تازه را بارگذاری کنید و تغییرات را دوباره اعمال کنید.',
  periodReadOnly: tradeTexts.readOnlyBody,
  contextRequired: tradeTexts.contextRequiredBody,
  moduleUnavailable: tradeTexts.moduleUnavailableTitle,
  forbidden: 'شما مجوز انجام این عملیات را ندارید.',
  notFound: 'طرف‌حساب پیدا نشد یا به آن دسترسی ندارید.',
  tooLarge: 'حجم اطلاعات ارسالی بیش از حد مجاز است. مقادیر را کوتاه‌تر کنید و دوباره تلاش کنید.',
  invalidBody: 'درخواست قابل پردازش نبود. صفحه را بررسی کنید و دوباره تلاش کنید.',
  validation: 'برخی فیلدها نامعتبرند. خطاها را بررسی و اصلاح کنید.',
  generic: 'عملیات انجام نشد. لطفاً دوباره تلاش کنید.',
} as const;

export const productMessages = {
  duplicateCode: 'این کد پیش‌تر برای کالای دیگری ثبت شده است. کد دیگری وارد کنید.',
  concurrency:
    'این کالا در فاصلهٔ باز بودن فرم توسط کاربر دیگری تغییر کرده است. اطلاعات تازه را بارگذاری کنید و تغییرات را دوباره اعمال کنید.',
  notFound: 'کالا پیدا نشد یا به آن دسترسی ندارید.',
} as const;

const partySubject: FailureSubject<PartyFieldKey> = {
  fieldKeys: partyFieldKeys,
  duplicateProblemCode: 'trade_party_code_duplicate',
  duplicateMessage: tradeMessages.duplicateCode,
  duplicateFieldKey: 'code',
  concurrencyMessage: tradeMessages.concurrency,
  notFoundMessage: tradeMessages.notFound,
};

const productSubject: FailureSubject<ProductFieldKey> = {
  fieldKeys: ['code', 'name', 'productGroupCode', 'hsCode', 'baseUnitCode'],
  duplicateProblemCode: 'trade_product_code_duplicate',
  duplicateMessage: productMessages.duplicateCode,
  duplicateFieldKey: 'code',
  concurrencyMessage: productMessages.concurrency,
  notFoundMessage: productMessages.notFound,
};

export const importCaseMessages = {
  duplicateNumber: 'این شمارهٔ پرونده پیش‌تر در همین شرکت ثبت شده است. شمارهٔ دیگری انتخاب کنید.',
  locked: 'کالاهای این پرونده پس از ثبت‌سفارش قفل شده‌اند و قابل تغییر نیستند.',
  profileUnavailable:
    'این شرکت هنوز نسخهٔ فعال پروفایل فعالیت بازرگانی ندارد؛ ابتدا تنظیمات بازرگانی را منتشر کنید.',
  concurrency:
    'این پرونده در فاصلهٔ باز بودن صفحه توسط کاربر دیگری تغییر کرده است. اطلاعات تازه را بارگذاری کنید.',
  notFound: 'پرونده پیدا نشد یا به آن دسترسی ندارید.',
} as const;

const importCaseFieldKeys: readonly ImportCaseFieldKey[] = [
  'caseNumber',
  'productIds',
  'productId',
  'reason',
  'replacesImportCaseId',
  'replacementReason',
  'replacementEvidenceReference',
  'search',
];

const importCaseSubject: FailureSubject<ImportCaseFieldKey> = {
  fieldKeys: importCaseFieldKeys,
  duplicateProblemCode: 'trade_import_case_number_duplicate',
  duplicateMessage: importCaseMessages.duplicateNumber,
  duplicateFieldKey: 'caseNumber',
  concurrencyMessage: importCaseMessages.concurrency,
  notFoundMessage: importCaseMessages.notFound,
  extraProblemMessages: {
    trade_items_locked: importCaseMessages.locked,
    trade_profile_unavailable: importCaseMessages.profileUnavailable,
  },
};

const profileSubject: FailureSubject<ProfileFieldKey> = {
  fieldKeys: profileFieldKeys,
  duplicateProblemCode: 'trade_profile_version_duplicate',
  duplicateMessage: profileMessages.duplicateVersion,
  duplicateFieldKey: null,
  concurrencyMessage: profileMessages.duplicateVersion,
  notFoundMessage: profileMessages.notFound,
};

function pickFieldErrors<K extends string>(
  error: ApiError,
  fieldKeys: readonly K[],
  pattern?: RegExp,
): Partial<Record<K, string>> {
  const result: Partial<Record<K, string>> = {};
  const indexed = Object.keys(error.fieldErrors ?? {}).filter((key) => pattern?.test(key)) as K[];
  for (const key of [...fieldKeys, ...indexed]) {
    const first = error.fieldErrors?.[key]?.[0];
    if (first) result[key] = first;
  }
  return result;
}

export function mapTradeFailure(cause: unknown): TradeFailure {
  return mapFailure(cause, partySubject);
}

export function mapProductFailure(cause: unknown): TradeFailure<ProductFieldKey> {
  return mapFailure(cause, productSubject);
}

export function mapProfileFailure(cause: unknown): TradeFailure<ProfileFieldKey> {
  return mapFailure(cause, profileSubject);
}

export function mapImportCaseFailure(cause: unknown): TradeFailure<ImportCaseFieldKey> {
  return mapFailure(cause, importCaseSubject);
}

function mapFailure<K extends string>(cause: unknown, subject: FailureSubject<K>): TradeFailure<K> {
  if (cause instanceof ApiError) {
    const base = { fieldErrors: {} as Partial<Record<K, string>>, status: cause.status };
    switch (cause.status) {
      case 413:
        return { kind: 'too-large', message: tradeMessages.tooLarge, ...base };
      case 400: {
        if (cause.problemCode === 'trade_invalid_request_body') return { kind: 'invalid-body', message: tradeMessages.invalidBody, ...base };
        const fieldErrors = pickFieldErrors(cause, subject.fieldKeys, subject.fieldKeyPattern);
        // A 400 without a known field is a malformed request or an invalid anti-forgery token: show the server's text.
        return Object.keys(fieldErrors).length > 0
          ? { kind: 'validation', message: tradeMessages.validation, fieldErrors, status: 400 }
          : { kind: 'generic', message: cause.message, ...base };
      }
      case 403:
        return cause.problemCode === 'trade_module_unavailable'
          ? { kind: 'module-unavailable', message: tradeMessages.moduleUnavailable, ...base }
          : { kind: 'forbidden', message: tradeMessages.forbidden, ...base };
      case 404:
        return { kind: 'not-found', message: subject.notFoundMessage, ...base };
      case 409:
        switch (cause.problemCode) {
          case subject.duplicateProblemCode:
            return {
              kind: 'duplicate-code',
              message: subject.duplicateMessage,
              fieldErrors: (subject.duplicateFieldKey !== null
                ? { [subject.duplicateFieldKey]: subject.duplicateMessage }
                : {}) as Partial<Record<K, string>>,
              status: 409,
            };
          case 'trade_concurrency_conflict':
            return { kind: 'concurrency', message: subject.concurrencyMessage, ...base };
          // Defensive: Party writes are allowed in a closed period now, but another gate may still answer this.
          case 'trade_period_read_only':
            return { kind: 'period-read-only', message: tradeMessages.periodReadOnly, ...base };
          case 'trade_context_required':
            return { kind: 'context-required', message: tradeMessages.contextRequired, ...base };
          default: {
            const extraMessage = subject.extraProblemMessages?.[cause.problemCode ?? ''];
            return { kind: 'generic', message: extraMessage ?? tradeMessages.generic, ...base };
          }
        }
      default:
        return { kind: 'generic', message: cause.message, ...base };
    }
  }
  if (cause instanceof TradeContractError) {
    return { kind: 'generic', message: 'پاسخ سرور قابل‌فهم نبود. لطفاً دوباره تلاش کنید.', fieldErrors: {}, status: null };
  }
  return { kind: 'network', message: tradeTexts.networkError, fieldErrors: {}, status: null };
}

/** The kinds that mean "the module is not usable here at all" (a friendly state instead of an error box). */
export function isModuleBlocked(failure: TradeFailure<string> | null): boolean {
  return failure?.kind === 'module-unavailable' || failure?.kind === 'context-required';
}

/**
 * True when the cause is a plain API 403: a page may still be usable without this one read
 * (for example the profile cap or the product picker, whose permissions the import-case
 * endpoints themselves never require). The caller decides which degradation is honest.
 */
export function isForbiddenFailure(cause: unknown): boolean {
  return cause instanceof ApiError && cause.status === 403;
}

/** The fields of the Proforma forms (create, draft edit, new Revision, validity change). */
export type ProformaFieldKey =
  | 'importCaseId'
  | 'proformaNumber'
  | 'sellerPartyId'
  | 'validUntil'
  | 'currencyCode'
  | 'incotermCode'
  | 'lines'
  | 'finalAmount'
  | 'stages'
  | 'changeReason'
  | 'validityChangeReason'
  | 'reason'
  | 'rowVersion'
  | 'status'
  | 'search'
  | `lines[${number}].${'productId' | 'quantity' | 'unitPrice' | 'unitCode'}`;

export const proformaMessages = {
  duplicateNumber: 'این شمارهٔ پیش‌فاکتور پیش‌تر در همین شرکت ثبت شده است. شمارهٔ دیگری انتخاب کنید.',
  profileUnavailable:
    'نسخهٔ پروفایل این پرونده در دسترس نیست؛ تغییر ثبت نشد. ابتدا تنظیمات بازرگانی را بررسی کنید.',
  capReached: 'تعداد پیش‌فاکتورهای جاری این پرونده به سقف مجاز رسیده است.',
  capUnavailable: 'سقف پیش‌فاکتورهای این پرونده قابل بررسی نبود یا پرونده هم‌اکنون در حال تغییر است؛ تغییر ثبت نشد. دوباره تلاش کنید.',
  concurrency:
    'این پیش‌فاکتور در فاصلهٔ باز بودن صفحه توسط کاربر دیگری تغییر کرده است. اطلاعات تازه را بارگذاری کنید.',
  notFound: 'پیش‌فاکتور پیدا نشد یا به آن دسترسی ندارید.',
} as const;

const proformaFieldKeys: readonly ProformaFieldKey[] = [
  'importCaseId',
  'proformaNumber',
  'sellerPartyId',
  'validUntil',
  'currencyCode',
  'incotermCode',
  'lines',
  'finalAmount',
  'stages',
  'changeReason',
  'validityChangeReason',
  'reason',
  'rowVersion',
  'status',
  'search',
];

const proformaSubject: FailureSubject<ProformaFieldKey> = {
  fieldKeys: proformaFieldKeys,
  fieldKeyPattern: /^lines\[\d+\]\.(productId|quantity|unitPrice|unitCode)$/,
  duplicateProblemCode: 'trade_proforma_number_duplicate',
  duplicateMessage: proformaMessages.duplicateNumber,
  duplicateFieldKey: 'proformaNumber',
  concurrencyMessage: proformaMessages.concurrency,
  notFoundMessage: proformaMessages.notFound,
  extraProblemMessages: {
    trade_profile_unavailable: proformaMessages.profileUnavailable,
    trade_proforma_cap_reached: proformaMessages.capReached,
    trade_proforma_cap_unavailable: proformaMessages.capUnavailable,
  },
};

export function mapProformaFailure(cause: unknown): TradeFailure<ProformaFieldKey> {
  return mapFailure(cause, proformaSubject);
}
