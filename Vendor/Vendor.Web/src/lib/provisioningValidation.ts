import { validateFiscalPeriod } from '@/lib/fiscalPeriod';
import { toPersianDigits } from '@/lib/persian';

/**
 * Client-side checks of the provisioning form. They mirror — and are never stricter than — the server
 * rules (`VendorProvisioningRequestRules`, `CustomerProvisioningPackageValidator`) so the user sees the
 * problem next to the field before submitting. The server remains the only authority.
 */

/**
 * Which edits make the provisioning form "unsaved". Text fields are only marked `touched` on blur, so
 * the typed values count as well; the company type and a hand-edited fiscal title count too because
 * their controls never call `markTouched`. Subsystems do NOT count on their own: the form fills them
 * from the selected license, and a user change is already recorded in the touched map.
 */
export type ProvisioningDraftEdit = {
  touched: Readonly<Record<string, boolean>>;
  companyName: string;
  adminUserName: string;
  adminEmail: string;
  parentCompanyReference: string;
  companyType: string;
  fiscalTitleEdited: boolean;
};

export function isProvisioningDraftDirty(edit: ProvisioningDraftEdit): boolean {
  return Object.keys(edit.touched).length > 0 ||
    edit.companyName.trim() !== '' ||
    edit.adminUserName.trim() !== '' ||
    edit.adminEmail.trim() !== '' ||
    edit.parentCompanyReference.trim() !== '' ||
    edit.companyType !== 'independent' ||
    edit.fiscalTitleEdited;
}

export type ProvisioningDraft = {
  installationId: string;
  licenseId: string;
  companyName: string;
  companyType: string;
  parentCompanyReference: string;
  fiscalPeriodTitle: string;
  fiscalPeriodStartDate: string;
  fiscalPeriodEndDate: string;
  adminUserName: string;
  adminEmail: string;
  subsystems: readonly string[];
};

export type ProvisioningField =
  | 'installationId'
  | 'licenseId'
  | 'subsystems'
  | 'companyName'
  | 'companyType'
  | 'parentCompanyReference'
  | 'fiscalPeriodTitle'
  | 'fiscalPeriodStartDate'
  | 'fiscalPeriodEndDate'
  | 'adminUserName'
  | 'adminEmail';

export type ProvisioningErrors = Partial<Record<ProvisioningField, string>>;

/** Display order of the fields, used for the "missing items" summary. */
export const PROVISIONING_FIELD_ORDER: readonly ProvisioningField[] = [
  'installationId',
  'licenseId',
  'subsystems',
  'companyName',
  'companyType',
  'parentCompanyReference',
  'fiscalPeriodTitle',
  'fiscalPeriodStartDate',
  'fiscalPeriodEndDate',
  'adminUserName',
  'adminEmail',
];

export const PROVISIONING_FIELD_LABELS: Record<ProvisioningField, string> = {
  installationId: 'نصب مقصد',
  licenseId: 'لایسنس',
  subsystems: 'زیرسیستم‌های مجاز',
  companyName: 'نام شرکت',
  companyType: 'نوع شرکت',
  parentCompanyReference: 'شرکت مادر',
  fiscalPeriodTitle: 'عنوان دوره مالی',
  fiscalPeriodStartDate: 'تاریخ شروع دوره مالی',
  fiscalPeriodEndDate: 'تاریخ پایان دوره مالی',
  adminUserName: 'نام کاربری مدیر اولیه',
  adminEmail: 'ایمیل مدیر اولیه',
};

export const COMPANY_TYPES = ['independent', 'parent', 'subsidiary'] as const;
export const COMPANY_NAME_MAX_LENGTH = 200;
export const ADMIN_USERNAME_MIN_LENGTH = 3;
/**
 * The server's single rule (Constants.RegularExpression.Username, mirrored by
 * VendorProvisioningRequestRules): 3–20 characters of [a-zA-Z0-9._@+-]. A wider client limit only
 * produced a request the server refuses after the operator filled the whole form.
 */
export const ADMIN_USERNAME_MAX_LENGTH = 20;
/** The same stated shape, so no field accepts something the server rejects. */
export const ADMIN_USERNAME_SHAPE = /^[a-zA-Z0-9._@+-]{3,20}$/;
export const ADMIN_EMAIL_MAX_LENGTH = 254;

// eslint-disable-next-line no-control-regex
const CONTROL_CHARS = /[\u0000-\u001f\u007f-\u009f]/;
// Intentionally loose: the server (MailAddress) is the authority and accepts dot-less intranet domains.
export const EMAIL_SHAPE = /^(?:"(?:[^"\\]|\\.)+"|[^\s"@]+)@[^\s@]+$/;

export function validateProvisioningDraft(draft: ProvisioningDraft): ProvisioningErrors {
  const errors: ProvisioningErrors = {};

  if (!draft.installationId) errors.installationId = 'یک نصب فعال برای مقصد انتخاب کنید.';
  if (!draft.licenseId) errors.licenseId = 'یک لایسنس معتبر انتخاب کنید.';
  else if (draft.subsystems.length === 0) errors.subsystems = 'دست‌کم یک زیرسیستم مجاز را انتخاب کنید.';

  const companyName = draft.companyName.trim();
  if (!companyName) errors.companyName = 'نام شرکت را وارد کنید.';
  else if (companyName.length > COMPANY_NAME_MAX_LENGTH) errors.companyName = `نام شرکت حداکثر ${toPersianDigits(COMPANY_NAME_MAX_LENGTH)} نویسه است.`;
  else if (CONTROL_CHARS.test(companyName)) errors.companyName = 'نام شرکت نویسهٔ نامعتبر دارد.';

  if (!(COMPANY_TYPES as readonly string[]).includes(draft.companyType)) errors.companyType = 'نوع شرکت را انتخاب کنید.';
  if (draft.companyType === 'subsidiary' && !draft.parentCompanyReference.trim()) {
    errors.parentCompanyReference = 'برای شرکت تابعه، شرکت مادر را انتخاب کنید.';
  }

  const fiscal = validateFiscalPeriod(draft.fiscalPeriodTitle, draft.fiscalPeriodStartDate, draft.fiscalPeriodEndDate);
  if (fiscal.title) errors.fiscalPeriodTitle = fiscal.title;
  if (fiscal.start) errors.fiscalPeriodStartDate = fiscal.start;
  if (fiscal.end) errors.fiscalPeriodEndDate = fiscal.end;

  const userName = draft.adminUserName.trim();
  if (!userName) errors.adminUserName = 'نام کاربری مدیر اولیه را وارد کنید.';
  else if (userName.length < ADMIN_USERNAME_MIN_LENGTH || userName.length > ADMIN_USERNAME_MAX_LENGTH) {
    errors.adminUserName = `نام کاربری باید بین ${toPersianDigits(ADMIN_USERNAME_MIN_LENGTH)} تا ${toPersianDigits(ADMIN_USERNAME_MAX_LENGTH)} نویسه باشد.`;
  } else if (CONTROL_CHARS.test(userName) || !ADMIN_USERNAME_SHAPE.test(userName)) {
    errors.adminUserName = 'نام کاربری فقط می‌تواند شامل حروف لاتین، رقم و نویسه‌های . _ @ + - باشد.';
  }

  const email = draft.adminEmail.trim();
  if (!email) errors.adminEmail = 'ایمیل مدیر اولیه را وارد کنید.';
  else if (email.length > ADMIN_EMAIL_MAX_LENGTH || !EMAIL_SHAPE.test(email)) errors.adminEmail = 'نشانی ایمیل معتبر نیست؛ مثل name@example.com وارد کنید.';

  return errors;
}

export function orderedErrorFields(errors: ProvisioningErrors): ProvisioningField[] {
  return PROVISIONING_FIELD_ORDER.filter(field => Boolean(errors[field]));
}
