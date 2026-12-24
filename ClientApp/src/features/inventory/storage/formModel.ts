import type { CenterDetail, CenterDraft, CenterStatus } from './api';

export const fa = (value: string | number) => String(value).replace(/[0-9]/g, (digit) => '۰۱۲۳۴۵۶۷۸۹'[Number(digit)] ?? digit);
export const latinDigits = (value: string) => value.replace(/[۰-۹٠-٩]/g, (digit) => String(digit.charCodeAt(0) & 0xf));
export const normalizedName = (value: string) => value.replace(/ي/g, 'ی').replace(/ك/g, 'ک').replace(/\s+/g, ' ').trim();

export const blankDraft = (code: string): CenterDraft => ({
  code,
  name: '',
  status: 'active',
  statusReason: '',
  regionId: null,
  keeperName: '',
  phone: '',
  postalCode: '',
  address: '',
  tafsiliCode: '',
  tafsiliTitle: '',
  tafsiliSecondTitle: '',
  tafsiliClassification: '',
  tafsiliParentCode: '',
  tafsiliCurrency: '',
  warehouseIds: [],
  docks: [],
  dockPairs: [],
  notes: [],
  messages: [],
});

export function draftOf(detail: CenterDetail): CenterDraft {
  const blank = blankDraft('');
  return Object.fromEntries(Object.keys(blank).map((key) => [key, detail[key as keyof CenterDraft]])) as CenterDraft;
}

/** What the form must have before it can be saved, in the order of the design. */
const required = [
  ['code', 'کد'],
  ['name', 'نام'],
  ['regionId', 'بخش'],
  ['phone', 'تلفن'],
  ['address', 'آدرس'],
] as const;
export const requiredTotal = required.length;
export const missingFields = (draft: CenterDraft): string[] =>
  required.filter(([key]) => !(draft[key] ?? '').trim()).map(([, label]) => label);

export const statusChoices: { value: CenterStatus; label: string; icon: 'check' | 'pause' | 'ban' }[] = [
  { value: 'active', label: 'فعال', icon: 'check' },
  { value: 'suspended', label: 'معلق', icon: 'pause' },
  { value: 'inactive', label: 'غیرفعال', icon: 'ban' },
];

/** The next free code of the configured length, or null when none is left. */
export function nextCode(taken: readonly string[], length: number): string | null {
  const used = new Set(taken.map(Number));
  const limit = 10 ** length - 1;
  const after = Math.max(0, ...used) + 1;
  for (let value = after <= limit ? after : 1; value <= limit; value += 1) {
    if (!used.has(value)) return String(value).padStart(length, '0');
  }
  return null;
}

export const phoneMessage = (phone: string) =>
  phone && !/^0\d{2,3}-?\d{5,8}$/.test(latinDigits(phone).replace(/\s/g, ''))
    ? 'تلفن را با پیش‌شماره بنویسید، مثل 021-22001000.'
    : '';
export const postalMessage = (postal: string) =>
  postal && !/^\d{10}$/.test(latinDigits(postal).replace(/[-\s]/g, '')) ? 'کد پستی باید ۱۰ رقم باشد.' : '';
