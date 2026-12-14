import type { CountryRef, PartyRole, UnitRef } from '../api/tradeTypes';
import type { ComboboxOption } from '@/components/ui/SearchableCombobox';

// Persian UI texts of the Trade Party slice. The API sends only the enum names; the labels live
// here (UI-02: no i18n library yet, so the feature keeps its texts in one neighbouring module).

export const partyRoleLabel: Record<PartyRole, string> = {
  Importer: 'واردکننده',
  Seller: 'فروشنده',
  FxBroker: 'کارگزار ارز',
  Carrier: 'حمل‌کننده',
  Bank: 'بانک',
  Beneficiary: 'ذی‌نفع',
  Inspector: 'بازرس',
  VesselAgent: 'نمایندهٔ کشتیرانی',
  LivestockSupport: 'پشتیبان دام',
};

export function roleLabel(role: string): string {
  return (partyRoleLabel as Record<string, string>)[role] ?? role;
}

/** Display name of a party: the display name when there is one, otherwise the legal name. */
export function partyTitle(party: { legalName: string; displayName: string | null }): string {
  return party.displayName && party.displayName.trim() !== '' ? party.displayName : party.legalName;
}

/** Combobox options of the country list, sorted by Persian name (the server orders by ISO code). */
export function countryOptions(countries: readonly CountryRef[]): ComboboxOption[] {
  return [...countries]
    .sort((left, right) => left.nameFa.localeCompare(right.nameFa, 'fa'))
    .map((country) => ({ value: country.code, code: country.code, label: country.nameFa, description: country.nameEn }));
}

export const tradeTexts = {
  moduleUnavailableTitle: 'ماژول بازرگانی در دسترس نیست',
  moduleUnavailableBody:
    'ماژول بازرگانی برای شرکت جاری فعال نشده است. برای فعال‌سازی با مدیر سیستم یا پشتیبانی فرانو تماس بگیرید.',
  contextRequiredBody: 'شرکت یا دورهٔ مالی کاری معتبر نیست. زمینهٔ کاری را دوباره انتخاب کنید.',
  forbiddenTitle: 'دسترسی ندارید',
  forbiddenBody: 'شما مجوز این بخش از ماژول بازرگانی را ندارید. برای دریافت مجوز با مدیر شرکت تماس بگیرید.',
  readOnlyBody: 'دورهٔ مالی جاری فقط‌خواندنی است؛ ثبت و ویرایش طرف‌حساب ممکن نیست.',
  capabilitiesError: 'دریافت دسترسی‌های ماژول بازرگانی انجام نشد؛ تا آن زمان دسترسی به این صفحه داده نمی‌شود.',
  loadingAccess: 'در حال بررسی دسترسی به ماژول بازرگانی…',
  networkError: 'ارتباط با سرور برقرار نشد. اتصال خود را بررسی کنید و دوباره تلاش کنید.',
  developmentBypassTitle: 'حالت توسعه — بدون کنترل مجوز تجاری',
  developmentBypassBody:
    'برنامه در محیط توسعه و بدون کنترل مجوز تجاری برای ماژول بازرگانی خارجی اجرا می‌شود. ' +
    'احراز هویت، مجوزهای نقش و کنترل مالکیت داده‌ها همچنان اعمال می‌شود؛ پس از تکمیل Licensing این حالت برداشته می‌شود.',
} as const;

/** Combobox options of the unit list, sorted by Persian name (the server orders by code). */
export function unitOptions(units: readonly UnitRef[]): ComboboxOption[] {
  return [...units]
    .sort((left, right) => left.nameFa.localeCompare(right.nameFa, 'fa'))
    .map((unit) => ({ value: unit.code, code: unit.code, label: unit.nameFa, description: unit.nameEn }));
}

// Persian UI texts of the Proforma slice (S3-3). The API sends the enum names; the labels live here.

import type { ProformaStatus } from '../api/tradeTypes';

export const proformaStatusLabel: Record<ProformaStatus, string> = {
  Draft: 'پیش‌نویس',
  Finalized: 'نهایی‌شده',
};

export const proformaStatusTone: Record<ProformaStatus, 'active' | 'inactive'> = {
  Draft: 'inactive',
  Finalized: 'active',
};

/** The reference payment methods of `TradeReferenceData`, in catalog order. */
export const paymentMethodLabels: Record<string, string> = {
  TT: 'پرداخت پیش‌کرایه',
  LC: 'اعتبار اسنادی',
  DP: 'مستندات پس از پرداخت',
  DA: 'مستندات در برابر پذیرش',
  OPEN_ACCOUNT: 'حساب باز',
};

export function paymentMethodLabel(code: string): string {
  return paymentMethodLabels[code] ?? code;
}

/** The names of `ProformaValidityFilter`, in enum order. */
export const proformaValidityLabels: Record<'All' | 'Current' | 'Expired', string> = {
  All: 'همه',
  Current: 'جاری',
  Expired: 'منقضی',
};

export const proformaLabels = {
  proformaNumber: 'شمارهٔ پیش‌فاکتور',
  importCase: 'پروندهٔ واردات',
  seller: 'فروشنده',
  validUntil: 'تاریخ اعتبار',
  currency: 'ارز',
  incoterm: 'Incoterm',
  lines: 'کالاهای پیش‌فاکتور',
  finalAmount: 'مبلغ نهایی',
  stages: 'برنامهٔ پرداخت',
  changeReason: 'دلیل تغییر',
  reason: 'دلیل',
  product: 'کالا',
  quantity: 'مقدار',
  unitPrice: 'فیٔ واحد',
  productName: 'نام کالا',
  hsCode: 'کد تعرفه',
  lineNumber: 'ردیف',
  stageNumber: 'مرحله',
  percent: 'درصد',
  amount: 'مبلغ',
  method: 'روش پرداخت',
  revision: 'نسخه',
  revisions: 'نسخه‌ها',
  history: 'تاریخچهٔ نسخه‌ها',
  compare: 'مقایسهٔ نسخه‌ها',
  fromRevision: 'نسخهٔ مبدأ',
  toRevision: 'نسخهٔ مقصد',
  currentRevision: 'نسخهٔ جاری',
  status: 'وضعیت',
  createdAt: 'تاریخ ایجاد',
  updatedAt: 'آخرین تغییر',
  finalizedAt: 'تاریخ نهایی‌شدن',
  sellerParty: 'فروشنده',
  maxItems: 'سقف کالا',
} as const;

/** Non-grouped Persian digits, for row/sequence numbers that must line up. */
export function fa(value: number): string {
  return new Intl.NumberFormat('fa-IR', { useGrouping: false }).format(value);
}
