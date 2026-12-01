import { normalizeAsciiDigits } from '@/lib/persian';

/**
 * Client-side mirror of the Vendor customer profile rules (D-127, docs/VENDOR_CUSTOMER_SETUP.md §2).
 * The server stays authoritative; these checks only give early inline Persian feedback.
 */

export type CustomerType = 'Legal' | 'Individual';

export const CUSTOMER_TYPE_LABELS: Record<CustomerType, string> = {
  Legal: 'حقوقی',
  Individual: 'حقیقی',
};

export function customerTypeLabel(value: unknown): string {
  return value === 'Legal' || value === 'Individual' ? CUSTOMER_TYPE_LABELS[value] : 'نامشخص';
}

export type CustomerProfileFields = {
  nationalId: string;
  registrationNumber: string;
  economicCode: string;
  nationalCode: string;
  contactName: string;
  contactTitle: string;
  phone: string;
  mobile: string;
  email: string;
  financeEmail: string;
  supportEmail: string;
  country: string;
  province: string;
  city: string;
  address: string;
  postalCode: string;
  sitePhone: string;
  notes: string;
  referralSource: string;
};

export type CustomerProfileField = keyof CustomerProfileFields;

export const EMPTY_PROFILE: CustomerProfileFields = {
  nationalId: '', registrationNumber: '', economicCode: '', nationalCode: '',
  contactName: '', contactTitle: '', phone: '', mobile: '', email: '', financeEmail: '', supportEmail: '',
  country: '', province: '', city: '', address: '', postalCode: '', sitePhone: '',
  notes: '', referralSource: '',
};

export const PROFILE_FIELD_LABELS: Record<CustomerProfileField | 'customerType' | 'customerNumber' | 'legalName' | 'displayName' | 'phoneOrMobile', string> = {
  customerType: 'نوع مشتری',
  customerNumber: 'شماره مشتری',
  legalName: 'نام',
  displayName: 'نام نمایشی',
  nationalId: 'شناسهٔ ملی',
  registrationNumber: 'شمارهٔ ثبت',
  economicCode: 'کد اقتصادی',
  nationalCode: 'کد ملی',
  contactName: 'نام رابط',
  contactTitle: 'سمت رابط',
  phone: 'تلفن',
  mobile: 'موبایل',
  phoneOrMobile: 'تلفن یا موبایل',
  email: 'ایمیل',
  financeEmail: 'ایمیل مالی',
  supportEmail: 'ایمیل پشتیبانی',
  country: 'کشور',
  province: 'استان',
  city: 'شهر',
  address: 'نشانی',
  postalCode: 'کد پستی',
  sitePhone: 'تلفن محل نصب',
  notes: 'یادداشت',
  referralSource: 'نحوهٔ آشنایی',
};

/** Fields whose value is a number-like identifier; Persian/Arabic digits are converted before sending. */
export const DIGIT_FIELDS: ReadonlySet<CustomerProfileField> = new Set<CustomerProfileField>([
  'nationalId', 'registrationNumber', 'economicCode', 'nationalCode', 'phone', 'mobile', 'postalCode', 'sitePhone',
]);

export const LEGAL_ONLY_FIELDS: readonly CustomerProfileField[] = ['nationalId', 'registrationNumber', 'economicCode'];
export const INDIVIDUAL_ONLY_FIELDS: readonly CustomerProfileField[] = ['nationalCode'];

/** Trim and convert Persian/Arabic digits; empty becomes `null` (the server stores NULL as well). */
export function cleanValue(value: string, digits = false): string | null {
  const trimmed = (digits ? normalizeAsciiDigits(value) : value).trim();
  return trimmed.length === 0 ? null : trimmed;
}

/** Iranian 10-digit national code with check digit; uniform digits are rejected (same as the server). */
export function isValidIranianNationalCode(value: string): boolean {
  if (!/^\d{10}$/.test(value) || /^(\d)\1{9}$/.test(value)) return false;
  let sum = 0;
  for (let index = 0; index < 9; index++) sum += Number(value[index]) * (10 - index);
  const remainder = sum % 11;
  const check = Number(value[9]);
  return remainder < 2 ? check === remainder : check === 11 - remainder;
}

const EMAIL_PATTERN = /^[^\s@]+@[^\s@]+$/;
const PHONE_PATTERN = /^[0-9+\-() ]+$/;

/**
 * Validates the optional profile for the chosen type. Type-mismatched identifiers are never sent, so
 * they are not validated here either.
 */
export function validateProfile(profile: CustomerProfileFields, type: CustomerType | ''): Partial<Record<CustomerProfileField, string>> {
  const errors: Partial<Record<CustomerProfileField, string>> = {};
  const value = (field: CustomerProfileField) => cleanValue(profile[field], DIGIT_FIELDS.has(field));

  if (type === 'Legal') {
    const nationalId = value('nationalId');
    if (nationalId && !/^\d{11}$/.test(nationalId)) errors.nationalId = 'شناسهٔ ملی باید ۱۱ رقم باشد.';
    const registration = value('registrationNumber');
    if (registration && registration.length > 32) errors.registrationNumber = 'شمارهٔ ثبت حداکثر ۳۲ نویسه است.';
    const economic = value('economicCode');
    if (economic && !/^\d{1,16}$/.test(economic)) errors.economicCode = 'کد اقتصادی فقط رقم و حداکثر ۱۶ رقم است.';
  }
  if (type === 'Individual') {
    const nationalCode = value('nationalCode');
    if (nationalCode && !/^\d{10}$/.test(nationalCode)) errors.nationalCode = 'کد ملی باید ۱۰ رقم باشد.';
    else if (nationalCode && !isValidIranianNationalCode(nationalCode)) errors.nationalCode = 'کد ملی معتبر نیست؛ رقم کنترل آن را بررسی کنید.';
  }
  for (const field of ['phone', 'mobile', 'sitePhone'] as const) {
    const phone = value(field);
    if (phone && (phone.length > 32 || !/\d/.test(phone) || !PHONE_PATTERN.test(phone))) {
      errors[field] = 'شماره فقط می‌تواند رقم، فاصله، + ، - و پرانتز داشته باشد.';
    }
  }
  for (const field of ['email', 'financeEmail', 'supportEmail'] as const) {
    const email = value(field);
    if (email && (email.length > 254 || !EMAIL_PATTERN.test(email))) errors[field] = 'نشانی ایمیل معتبر نیست؛ مثال: name@example.com';
  }
  const postal = value('postalCode');
  if (postal && !/^\d{10}$/.test(postal)) errors.postalCode = 'کد پستی باید ۱۰ رقم باشد.';
  return errors;
}

/** Persian message for a server `invalid_customer` `{ field, reason }` pair (values are never echoed). */
export function serverFieldMessage(field: string, reason: string): string {
  const label = PROFILE_FIELD_LABELS[field as keyof typeof PROFILE_FIELD_LABELS] ?? 'این فیلد';
  if (reason === 'required') return `${label} الزامی است.`;
  if (reason === 'too_long') return `${label} بیش از اندازهٔ مجاز است.`;
  if (reason === 'checksum') return `${label} معتبر نیست؛ رقم کنترل آن را بررسی کنید.`;
  if (reason === 'customer_type_mismatch') return `${label} با نوع مشتری انتخاب‌شده سازگار نیست.`;
  if (reason === 'reserved_number_pattern') return `${label} با الگوی شماره‌گذاری خودکار و بیش از ۶ رقم مجاز نیست؛ خالی بگذارید تا خودکار ساخته شود.`;
  return `${label} معتبر نیست.`;
}
