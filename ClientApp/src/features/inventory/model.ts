/**
 * Inventory coding settings (D-155): the shape of `/api/v1/inventory/settings` and the rules shown while typing.
 * The server validates everything again; these checks only give earlier feedback.
 */
export type CodeKind = 'numeric' | 'alpha' | 'alphanumeric';

export type Layer = { key: string; id: string | null; title: string; kind: CodeKind; length: number };
export type AttributeValue = { key: string; id: string | null; title: string; code: string };
export type Attribute = {
  key: string;
  id: string | null;
  title: string;
  kind: CodeKind;
  length: number;
  isTree: boolean;
  values: AttributeValue[];
  levels: Layer[];
};
export type Rules = {
  allowManualCode: boolean;
  uniqueName: boolean;
  uniqueLatinName: boolean;
  allowRenameWithTransactions: boolean;
  lastLayerOnly: boolean;
};
export type CodingSettings = {
  separator: string;
  autoCode: boolean;
  itemSerial: { enabled: boolean; kind: CodeKind; length: number };
  warehouseCodeLength: number;
  storageCenterCodeLength: number;
  rules: Rules;
  layers: Layer[];
  attributes: Attribute[];
};
export type SettingsSnapshot = {
  settings: CodingSettings;
  saved: boolean;
  rowVersion: string | null;
  copiedFromPeriodTitle: string | null;
  /** Version of the copied settings; sent with the first save so a stale copy is refused. */
  copiedFromRowVersion: string | null;
  /** Items exist: layers, item serial and separator are frozen. */
  locked: boolean;
  /** Attributes used by an item variant; only these are frozen. */
  lockedAttributeIds: string[];
  allowsWrites: boolean;
  periodTitle: string;
  /** The fiscal period the form was read for; a save is refused if the active one has changed. */
  periodId: string;
};

export const limits = {
  layers: 10,
  layerLength: 6,
  attributes: 10,
  attributeLength: 20,
  treeLevels: 10,
  values: 200,
  title: 100,
  serialMin: 3,
  serialMax: 6,
  locationLength: 6,
} as const;

export const kindLabel: Record<CodeKind, string> = { numeric: 'عددی', alpha: 'متنی', alphanumeric: 'ترکیبی' };

let keySeed = 0;
export const newKey = (): string => `row-${(keySeed += 1).toString(36)}`;

const persianDigits = '۰۱۲۳۴۵۶۷۸۹';
const arabicDigits = '٠١٢٣٤٥٦٧٨٩';

export const normalizeCode = (value: string): string =>
  value
    .replace(/[۰-۹]/g, (digit) => String(persianDigits.indexOf(digit)))
    .replace(/[٠-٩]/g, (digit) => String(arabicDigits.indexOf(digit)))
    .trim()
    .toUpperCase();

/** True when another row of the same list has the same title or code. */
export const duplicated = (all: string[], value: string): boolean =>
  normalizeTitle(value) !== '' && all.filter((other) => normalizeTitle(other) === normalizeTitle(value)).length > 1;

/** One letter at a time, like the server's ordinal comparison: `toUpperCase` alone would turn ß into SS. */
const upperOrdinal = (value: string): string =>
  Array.from(value, (letter) => (letter.toUpperCase().length === letter.length ? letter.toUpperCase() : letter)).join('');

const normalizeTitle = (value: string): string => upperOrdinal(value.trim().replace(/ي/g, 'ی').replace(/ك/g, 'ک'));

export const faNumber = (value: number): string => value.toLocaleString('fa-IR');

export const capacity = (length: number, kind: CodeKind): string =>
  faNumber(kind === 'alpha' ? 26 ** length : kind === 'alphanumeric' ? 36 ** length : 10 ** length - 1);

export function sampleCode(length: number, kind: CodeKind, index = 1): string {
  if (kind === 'alpha') return 'ABCDEFGHIJKLMNOPQRSTUVWXYZ'.slice(0, length);
  if (kind === 'alphanumeric') return 'A' + (length > 1 ? String(index).padStart(length - 1, '0') : '');
  return String(index).padStart(length, '0');
}

export const levelSum = (levels: readonly Layer[]): number => levels.reduce((total, level) => total + level.length, 0);

/** Persian reason why a value code is not acceptable, or an empty string. */
export function codeError(code: string, kind: CodeKind, length: number): string {
  const value = normalizeCode(code);
  if (!value) return 'کد وارد نشده است.';
  if (/[؀-ۿ]/.test(value)) return 'حرف فارسی در کد مجاز نیست.';
  if (kind === 'numeric' && /[^0-9]/.test(value)) return 'کد این ویژگی باید فقط عدد باشد.';
  if (kind === 'alpha' && /[^A-Z]/.test(value)) return 'کد این ویژگی باید فقط حرف انگلیسی باشد.';
  if (/[^0-9A-Z]/.test(value)) return 'کد فقط می‌تواند حرف انگلیسی و عدد باشد.';
  if (value.length > length) return `طول کد «${value}» از ${faNumber(length)} بیشتر است.`;
  return '';
}

function duplicates(titles: readonly string[]): boolean {
  const used = titles.map(normalizeTitle).filter(Boolean);
  return new Set(used).size !== used.length;
}

export function attributeErrors(attribute: Attribute, index: number): string[] {
  const errors: string[] = [];
  const name = attribute.title.trim() ? `ویژگی «${attribute.title.trim()}»` : `ویژگی ${faNumber(index + 1)}`;
  if (!attribute.title.trim()) errors.push(`عنوان ${name} خالی است.`);

  if (attribute.isTree) {
    if (attribute.levels.length === 0) errors.push(`${name}: ساختار درختی هنوز لایه‌ای ندارد.`);
    attribute.levels.forEach((level, i) => {
      if (!level.title.trim()) errors.push(`${name}: لایه درختی ${faNumber(i + 1)} عنوان ندارد.`);
    });
    const sum = levelSum(attribute.levels);
    if (sum > attribute.length) {
      errors.push(`${name}: مجموع طول لایه‌ها (${faNumber(sum)}) از طول کد (${faNumber(attribute.length)}) بیشتر است.`);
    }
    if (duplicates(attribute.levels.map((level) => level.title))) errors.push(`${name}: عنوان لایه تکراری است.`);
    return errors;
  }

  const codes = new Set<string>();
  attribute.values.forEach((value, i) => {
    if (!value.title.trim()) errors.push(`${name}: مقدار ${faNumber(i + 1)} عنوان ندارد.`);
    const error = codeError(value.code, attribute.kind, attribute.length);
    if (error) errors.push(`${name}، مقدار ${faNumber(i + 1)}: ${error}`);
    else if (codes.has(normalizeCode(value.code))) errors.push(`${name}: کد «${normalizeCode(value.code)}» تکراری است.`);
    codes.add(normalizeCode(value.code));
  });
  if (duplicates(attribute.values.map((value) => value.title))) errors.push(`${name}: عنوان مقدار تکراری است.`);
  return errors;
}

export function settingsErrors(settings: CodingSettings): string[] {
  const errors: string[] = [];
  settings.layers.forEach((layer, i) => {
    if (!layer.title.trim()) errors.push(`عنوان لایه کدینگ ${faNumber(i + 1)} خالی است.`);
  });
  if (duplicates(settings.layers.map((layer) => layer.title))) errors.push('عنوان لایه‌های کدینگ تکراری است.');
  if (duplicates(settings.attributes.map((attribute) => attribute.title))) errors.push('عنوان ویژگی‌ها تکراری است.');
  settings.attributes.forEach((attribute, i) => errors.push(...attributeErrors(attribute, i)));
  return errors;
}
