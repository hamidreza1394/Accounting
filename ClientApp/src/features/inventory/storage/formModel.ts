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

/** Told when someone else stored the suggested code first. */
export const reassignedCode = (suggested: string, stored: string) =>
  `ذخیره شد. کد ${fa(suggested)} را هم‌زمان کاربر دیگری گرفته بود؛ کد ${fa(stored)} ثبت شد.`;

/** The suffix a copied record's title takes. */
export const copySuffix = ' (کپی)';

/**
 * «کپی» must not push a valid title over the server's limit, so the source is shortened first; a pair of surrogates
 * (an emoji, say) is never split in half.
 */
export function copiedName(name: string, maxLength: number): string {
  const kept = name.slice(0, Math.max(0, maxLength - copySuffix.length)).replace(/[\uD800-\uDBFF]$/, '').trimEnd();
  return `${kept}${copySuffix}`;
}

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

/** Why a dock row of the in-form list cannot be stored yet. */
export function dockProblem(draft: CenterDraft, dock: CenterDraft['docks'][number]): string | null {
  const name = dock.name.trim();
  if (!name) return 'نام جایگاه الزامی است.';
  return draft.docks.some((other) => other !== dock && other.name.trim() === name) ? 'نام جایگاه تکراری است.' : null;
}

export function pairProblem(draft: CenterDraft, pair: CenterDraft['dockPairs'][number]): string | null {
  const same = (other: typeof pair) => other !== pair && other.warehouseId === pair.warehouseId && other.dockName === pair.dockName;
  return pair.warehouseId && pair.dockName && draft.dockPairs.some(same) ? 'این اتصال تکراری است.' : null;
}

/** The titles of the in-form lists that still hold an unfinished row; save and tab close wait for them. */
export function incompleteLists(draft: CenterDraft): string[] {
  return [
    draft.docks.some((dock) => dockProblem(draft, dock)) && 'جایگاه ارسال و دریافت',
    draft.warehouseIds.includes('') && 'انبار',
    draft.dockPairs.some((pair) => !pair.warehouseId || !pair.dockName || pairProblem(draft, pair)) && 'جایگاه–انبار',
  ].filter((title): title is string => Boolean(title));
}
