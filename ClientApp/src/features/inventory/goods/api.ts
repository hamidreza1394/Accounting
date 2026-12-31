import { ApiError, getJson, sendJson, apiUrl } from '@/api/client';
import { ContractError } from '../api';
import { parseHistory, storageErrors, type CenterStatus, type HistoryEntry } from '../storage/api';
import { latinNumber } from '../taxid/api';

const path = '/inventory/goods';
const groupPath = '/inventory/goods-groups';
const lookupPath = '/inventory/goods-lookups';
export const goodsRoute = '/inventory/goods';
export const goodsTreeRoute = '/inventory/goods/tree';

export const valuations = [
  ['average', 'میانگین'],
  ['fifo', 'اولین صادره از اولین وارده (FIFO)'],
  ['specific', 'شناسایی ویژه'],
  ['standard', 'استاندارد'],
] as const;
export const reserveLevels = [
  ['warehouse', 'انبار'],
  ['center', 'مرکز نگهداری'],
  ['none', 'رزرو ندارد'],
] as const;
export const goodsTypes = [
  ['canBuy', 'خریدنی'],
  ['canSell', 'قابل فروش'],
  ['canMake', 'ساختنی'],
  ['isNonStock', 'غیرموجودی'],
] as const;
export const goodsFlags = [
  ['hasSerialNumbers', 'دارای سریال'],
  ['hasExpiryDate', 'تاریخ مصرف'],
  ['reservesByFactor', 'رزرو بر اساس عامل'],
  ['holdsOnReceipt', 'معلق در اسناد ورودی'],
  ['holdsOnIssue', 'معلق در اسناد خروجی'],
] as const;
export const measures = [
  ['length', 'طول'],
  ['width', 'عرض'],
  ['height', 'ارتفاع'],
  ['weight', 'وزن'],
] as const;

export type GoodsSwitch = (typeof goodsTypes)[number][0] | (typeof goodsFlags)[number][0];
const textKeys = [
  'serial', 'title', 'latinTitle', 'externalCode', 'technicalNumber', 'kind', 'valuation', 'reserveLevel', 'taxTitle',
  'technicalSpec', 'otherSpec', 'extra1', 'extra2', 'description',
] as const;
const linkKeys = ['groupId', 'unitId', 'natureId', 'valueClassId', 'taxId', 'taxGroupId', 'makerId'] as const;

/** What the user edits. An unset link or measure is an empty text. */
export type GoodsDraft = Record<(typeof textKeys)[number] | (typeof linkKeys)[number] | (typeof measures)[number][0], string> &
  Record<GoodsSwitch, boolean> & { variants: Variants; stock: Stock };
/** Numbers are kept as typed text until they are sent. */
export const unitNumbers = ['factor', 'tolerance', 'weight', 'length', 'width', 'height'] as const;
export type SubUnit = { unitId: string; isDefault: boolean } & Record<(typeof unitNumbers)[number], string>;
export type StockWarehouse = { warehouseId: string; status: number };
export type StockFactor = { factorId: string; priority: string; affectsPrice: boolean; inStocktaking: boolean; optionalInDraft: boolean };
/** Rules and level are the server's numbers: 0 allow, 1 warn, 2 block; 0 company, 1 warehouse, 2 warehouse and combination. */
export type StockPolicy = { negative: number; belowMinimum: number; aboveMaximum: number; expired: number; level: number; checkBackdated: boolean };
/** An empty unit is the item's main unit; a null combination is the item itself. */
export type Barcode = { code: string; unitId: string; isDefault: boolean; isActive: boolean; combination: string[] | null };
export type Stock = { units: SubUnit[]; warehouses: StockWarehouse[]; factors: StockFactor[]; policy: StockPolicy | null; barcodes: Barcode[]; patterns: string[];
  substitutes: Substitute[]; reorders: Reorder[]; notes: GoodsNote[]; formulas: Formula[]; currency: Currencies | null; saleStop: SaleStop | null; combinationTaxes: CombinationTaxes | null; subsidiary: Subsidiary | null; groupings: string[];
};
export type Subsidiary = { code: string; title: string };
/** An empty date lasts until it is lifted by hand; no combinations means the whole item. */
export type SaleStop = { on: boolean; reason: string; until: string; combinations: string[][] };
export type CurrencyRow = { currencyId: string; isDefault: boolean; isActive: boolean; warehouse: boolean; sale: boolean };
/** Null rows follow the item's own currencies. */
export type CombinationCurrency = { combination: string[]; isActive: boolean; rows: CurrencyRow[] | null };
export type Currencies = { enabled: boolean; perCombination: boolean; rows: CurrencyRow[]; combinations: CombinationCurrency[] };
/** An empty unit is the component's main unit. */
export type Component = { goodsId: string; quantity: string; unitId: string; waste: string };
export type Formula = { code: string; title: string; base: string; note: string; items: Component[] };
export type Substitute = { goodsId: string; priority: string; ratio: string; reverse: boolean; combination?: string[] | null };
export const reorderNumbers = [
  ['safety', 'ذخیرهٔ احتیاطی'], ['minimum', 'حداقل موجودی'], ['maximum', 'حداکثر موجودی'], ['point', 'نقطهٔ سفارش'],
  ['economicQuantity', 'مقدار اقتصادی سفارش'], ['orderable', 'مقدار قابل سفارش'], ['leadDays', 'زمان پیشرو (روز)'], ['monthlyUse', 'متوسط مصرف ماهانه'],
] as const;
export const reorderTexts = [
  ['planCode', 'کد برنامه‌ریزی'], ['peakFrom', 'شروع دورهٔ پرمصرف'], ['peakTo', 'پایان دورهٔ پرمصرف'], ['previousCode', 'کد قبلی'], ['note', 'توضیحات'],
] as const;
export type Reorder = { centerId: string } & Record<(typeof reorderNumbers)[number][0] | (typeof reorderTexts)[number][0], string>;
export type GoodsNote = { title: string; text: string; pinned: boolean };
export const maxBarcodes = 500;
/** The same value ids in any order give the same key; empty for the item itself. */
export const combinationKey = (values: readonly string[] | null) => (values ? [...values].sort().join(',') : '');
const barcodeText = (code: string) => latinNumber(code).trim();

/** An EAN-13 with Iran's 626 prefix and a correct check digit. */
export function newBarcode(random: () => number = Math.random): string {
  const body = `626${String(Math.floor(random() * 1e9)).padStart(9, '0')}`;
  const sum = [...body].reduce((total, digit, index) => total + Number(digit) * (index % 2 ? 3 : 1), 0);
  return body + ((10 - (sum % 10)) % 10);
}
export const defaultPolicy: StockPolicy = { negative: 2, belowMinimum: 1, aboveMaximum: 1, expired: 2, level: 1, checkBackdated: true };
export type WarehouseOption = Option & { center: string };
/** `status` is the server's number: 0 active, 1 suspended, 2 inactive. A combination not listed is active with the item's unit. */
export type Combination = { values: string[]; status: number; unitId: string | null };
export type Variants = { attributes: { attributeId: string; values: string[] }[]; combinations: Combination[] };
export type AttributeValue = { id: string; parentId: string | null; code: string; title: string; isActive: boolean; isGroup: boolean };
export type AttributeOption = { id: string; title: string; values: AttributeValue[] };
export const maxCombinations = 200;
export const combinationStatuses = [{ id: '0', title: 'فعال' }, { id: '1', title: 'معلق' }, { id: '2', title: 'غیرفعال' }];
export type Goods = GoodsDraft & {
  id: string;
  code: string;
  status: CenterStatus;
  statusReason: string;
  updatedAtUtc: string;
  rowVersion: string;
};
export type Option = { id: string; title: string; isActive: boolean };
export type GoodsData = {
  periodId: string;
  allowsWrites: boolean;
  settingsSaved: boolean;
  serialEnabled: boolean;
  manualCodeAllowed: boolean;
  items: Goods[];
  units: Option[];
  taxIds: Option[];
  attributes: AttributeOption[];
  warehouses: WarehouseOption[];
  centers: Option[];
  taxDetails: TaxDetail[];
};
/** `kind` is the server's number, the position in the tax identifier kinds; dates are ISO or empty. */
export type TaxDetail = { id: string; vatRate: number; kind: number; effectiveOn: string; expiresOn: string };
/** Switched off, the item's identifier counts for every combination. */
export type CombinationTaxes = { enabled: boolean; rows: { combination: string[]; taxId: string }[] };
export type GoodsGroup = {
  id: string;
  parentId: string | null;
  level: number;
  code: string;
  title: string;
  latinTitle: string;
  isLastLayer: boolean;
  isActive: boolean;
  rowVersion: string;
};
export type GoodsLayer = { title: string; kind: string; length: number };
export type GroupData = {
  periodId: string;
  allowsWrites: boolean;
  settingsSaved: boolean;
  separator: string;
  layers: GoodsLayer[];
  groups: GoodsGroup[];
};
export type LookupKind = 'nature' | 'tax-group' | 'value-class' | 'maker' | 'control-factor' | 'barcode-pattern' | 'currency' | 'grouping';
export type Lookup = Option & { kind: LookupKind; rowVersion: string; pattern: BarcodePattern | null };

export const patternKinds = [
  { id: 'spec', title: 'مشخصه کالا' }, { id: 'attr', title: 'ویژگی کالا' }, { id: 'desc', title: 'مقادیر توصیفی' }, { id: 'other', title: 'سایر' },
];
export const patternSpecs = ['کد کالا', 'طول', 'عرض', 'وزن', 'ارتفاع', 'مشخصه فنی', 'سایر مشخصات'].map((title) => ({ id: title, title }));
export const patternModes = ['یکی از مقادیر', 'مساوی', 'مشابه'].map((title) => ({ id: title, title }));
const ordinals = ['۱', '۲', '۳', '۴', '۵'];
export const documentValues = [
  ...ordinals.map((n) => `عامل کنترل موجودی ${n}`),
  'مقدار (صحیح)', 'مقدار (اعشار)', 'توضیحات', 'مقدار به واحد دوم (صحیح)', 'مقدار به واحد دوم (اعشار)',
  'مقدار به واحد فرعی اول (صحیح)', 'مقدار به واحد فرعی اول (اعشار)', 'مقدار به واحد فرعی دوم (صحیح)', 'مقدار به واحد فرعی دوم (اعشار)',
  ...ordinals.map((n) => `فیلد اختیاری ${n}`),
].map((title) => ({ id: title, title }));
export type PatternPart = { length: string; kind: string; spec: string; attributeId: string; mode: string; text: string };
export type PatternValue = { type: string; from: string; to: string };
export type BarcodePattern = { code: string; once: boolean; note: string; parts: PatternPart[]; values: PatternValue[] };
export const maxPatternRows = 40;

const wholeNumber = (value: string) => {
  const number = Number(latinNumber(value));
  return value.trim() !== '' && Number.isInteger(number) ? number : null;
};
export const patternLength = (parts: readonly PatternPart[]) => parts.reduce((total, part) => total + (wholeNumber(part.length) ?? 0), 0);

/** The same rules the server keeps, told before anything is sent. */
export function patternProblem({ code, parts, values }: BarcodePattern): string | null {
  if (!code.trim()) return '«کد الگو» را وارد کنید.';
  if (parts.some((part) => { const length = wholeNumber(part.length); return length === null || length < 1 || length > 100; })) {
    return 'طول هر جزء الگو بین ۱ تا ۱۰۰ است.';
  }
  if (parts.some((part) => (part.kind === 'spec' && !part.spec) || (part.kind === 'attr' && !part.attributeId)
    || (part.kind === 'desc' && (!part.mode || !part.text.trim())))) return 'اجزای الگو کامل نیست.';
  const total = patternLength(parts);
  let taken = 0;
  for (const row of [...values].sort((a, b) => (wholeNumber(a.from) ?? 0) - (wholeNumber(b.from) ?? 0))) {
    const from = wholeNumber(row.from);
    const to = wholeNumber(row.to);
    if (!row.type) return 'در مقداردهی اسناد، «نوع» را انتخاب کنید.';
    if (from === null || to === null || from < 1 || to < from) return '«از رقم» از ۱ شروع می‌شود و «تا رقم» کمتر از آن نیست.';
    if (total > 0 && to > total) return '«تا رقم» از طول کل الگو بیشتر است.';
    if (from <= taken) return 'بازهٔ رقم‌ها در مقداردهی اسناد هم‌پوشانی دارد.';
    taken = to;
  }
  return null;
}

const patternBody = (pattern: BarcodePattern) => ({
  ...pattern,
  code: latinNumber(pattern.code).trim(),
  parts: pattern.parts.map((part) => ({ ...part, length: wholeNumber(part.length) ?? 0, attributeId: part.attributeId || null })),
  values: pattern.values.map((row) => ({ type: row.type, from: wholeNumber(row.from) ?? 0, to: wholeNumber(row.to) ?? 0 })),
});

type Json = Record<string, unknown>;
function record(value: unknown): Json {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new ContractError();
  return value as Json;
}
function list(value: unknown): unknown[] {
  if (!Array.isArray(value)) throw new ContractError();
  return value;
}
function text(value: unknown): string {
  if (typeof value !== 'string') throw new ContractError();
  return value;
}
function flag(value: unknown): boolean {
  if (typeof value !== 'boolean') throw new ContractError();
  return value;
}
function count(value: unknown): number {
  if (typeof value !== 'number') throw new ContractError();
  return value;
}
const link = (value: unknown) => (value === null ? '' : text(value));
const measure = (value: unknown) => (value === null ? '' : String(count(value)));

function parseStatus(value: unknown): CenterStatus {
  if (value !== 'active' && value !== 'suspended' && value !== 'inactive') throw new ContractError();
  return value;
}

function parseVariants(value: unknown): Variants {
  const body = record(value);
  return {
    attributes: list(body['attributes']).map((entry) => {
      const chosen = record(entry);
      return { attributeId: text(chosen['attributeId']), values: list(chosen['values']).map(text) };
    }),
    combinations: list(body['combinations']).map((entry) => {
      const combination = record(entry);
      const status = count(combination['status']);
      if (![0, 1, 2].includes(status)) throw new ContractError();
      return { values: list(combination['values']).map(text), status, unitId: link(combination['unitId']) || null };
    }),
  };
}

function parseStock(value: unknown): Stock {
  const body = record(value);
  const policy = body['policy'] === null ? null : record(body['policy']);
  return {
    units: list(body['units']).map((entry) => {
      const unit = record(entry);
      const row = { unitId: text(unit['unitId']), isDefault: flag(unit['isDefault']) } as SubUnit;
      for (const key of unitNumbers) row[key] = measure(unit[key]);
      return row;
    }),
    warehouses: list(body['warehouses']).map((entry) => {
      const row = record(entry);
      return { warehouseId: text(row['warehouseId']), status: count(row['status']) };
    }),
    factors: list(body['factors']).map((entry) => {
      const row = record(entry);
      return {
        factorId: text(row['factorId']),
        priority: String(count(row['priority'])),
        affectsPrice: flag(row['affectsPrice']),
        inStocktaking: flag(row['inStocktaking']),
        optionalInDraft: flag(row['optionalInDraft']),
      };
    }),
    barcodes: list(body['barcodes'] ?? []).map((entry) => {
      const row = record(entry);
      return {
        code: text(row['code']),
        unitId: link(row['unitId'] ?? null),
        isDefault: flag(row['isDefault']),
        isActive: flag(row['isActive']),
        combination: row['combination'] ? list(row['combination']).map(text) : null,
      };
    }),
    patterns: list(body['patterns'] ?? []).map(text),
    substitutes: list(body['substitutes'] ?? []).map((entry) => {
      const row = record(entry);
      return { goodsId: text(row['goodsId']), priority: String(count(row['priority'])), ratio: String(count(row['ratio'])), reverse: flag(row['reverse']), ...(row['combination'] ? { combination: list(row['combination']).map(text) } : {}) };
    }),
    reorders: list(body['reorders'] ?? []).map((entry) => {
      const source = record(entry);
      const row = { centerId: text(source['centerId']) } as Reorder;
      for (const [key] of reorderNumbers) row[key] = measure(source[key] ?? null);
      for (const [key] of reorderTexts) row[key] = link(source[key] ?? null);
      return row;
    }),
    currency: body['currency'] ? parseCurrencies(record(body['currency'])) : null,
    saleStop: body['saleStop'] ? parseSaleStop(record(body['saleStop'])) : null,
    combinationTaxes: body['combinationTaxes'] ? parseCombinationTaxes(record(body['combinationTaxes'])) : null,
    groupings: list(body['groupings'] ?? []).map(text),
    subsidiary: body['subsidiary'] ? { code: text(record(body['subsidiary'])['code']), title: text(record(body['subsidiary'])['title']) } : null,
    formulas: list(body['formulas'] ?? []).map((entry) => {
      const row = record(entry);
      return {
        code: text(row['code']), title: text(row['title']), base: String(count(row['base'])), note: link(row['note'] ?? null),
        items: list(row['items']).map((value) => {
          const part = record(value);
          return { goodsId: text(part['goodsId']), quantity: String(count(part['quantity'])), unitId: link(part['unitId'] ?? null), waste: measure(part['waste'] ?? null) };
        }),
      };
    }),
    notes: list(body['notes'] ?? []).map((entry) => {
      const row = record(entry);
      return { title: text(row['title']), text: link(row['text'] ?? null), pinned: flag(row['pinned']) };
    }),
    policy: policy && {
      negative: count(policy['negative']),
      belowMinimum: count(policy['belowMinimum']),
      aboveMaximum: count(policy['aboveMaximum']),
      expired: count(policy['expired']),
      level: count(policy['level']),
      checkBackdated: flag(policy['checkBackdated']),
    },
  };
}

const parseAttribute = (value: unknown): AttributeOption => {
  const option = record(value);
  return {
    id: text(option['id']),
    title: text(option['title']),
    values: list(option['values']).map((entry) => {
      const item = record(entry);
      return {
        id: text(item['id']),
        parentId: item['parentId'] === null ? null : text(item['parentId']),
        code: text(item['code']),
        title: text(item['title']),
        isActive: flag(item['isActive']),
        isGroup: flag(item['isGroup']),
      };
    }),
  };
};

function parseGoods(value: unknown): Goods {
  const item = record(value);
  const draft = {} as GoodsDraft;
  for (const key of textKeys) draft[key] = text(item[key]);
  for (const key of linkKeys) draft[key] = link(item[key]);
  for (const [key] of measures) draft[key] = measure(item[key]);
  for (const [key] of [...goodsTypes, ...goodsFlags]) draft[key] = flag(item[key]);
  return {
    ...draft,
    variants: parseVariants(item['variants']),
    stock: parseStock(item['stock']),
    id: text(item['id']),
    code: text(item['code']),
    status: parseStatus(item['status']),
    statusReason: text(item['statusReason']),
    updatedAtUtc: text(item['updatedAtUtc']),
    rowVersion: text(item['rowVersion']),
  };
}

const parseOption = (value: unknown): Option => {
  const item = record(value);
  return { id: text(item['id']), title: text(item['title']), isActive: flag(item['isActive']) };
};

function parseData(value: unknown): GoodsData {
  const body = record(value);
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    settingsSaved: flag(body['settingsSaved']),
    serialEnabled: flag(body['serialEnabled']),
    manualCodeAllowed: flag(body['manualCodeAllowed']),
    items: list(body['items']).map(parseGoods),
    units: list(body['units']).map(parseOption),
    taxIds: list(body['taxIds']).map(parseOption),
    attributes: list(body['attributes']).map(parseAttribute),
    warehouses: list(body['warehouses']).map((entry) => ({ ...parseOption(entry), center: text(record(entry)['center']) })),
    centers: list(body['centers'] ?? []).map(parseOption),
    taxDetails: list(body['taxDetails'] ?? []).map((entry) => {
      const row = record(entry);
      return { id: text(row['id']), vatRate: count(row['vatRate']), kind: count(row['kind']), effectiveOn: link(row['effectiveOn'] ?? null), expiresOn: link(row['expiresOn'] ?? null) };
    }),
  };
}

function parseGroups(value: unknown): GroupData {
  const body = record(value);
  return {
    periodId: text(body['periodId']),
    allowsWrites: flag(body['allowsWrites']),
    settingsSaved: flag(body['settingsSaved']),
    separator: text(body['separator']),
    layers: list(body['layers']).map((entry) => {
      const layer = record(entry);
      return { title: text(layer['title']), kind: text(layer['kind']), length: count(layer['length']) };
    }),
    groups: list(body['groups']).map((entry) => {
      const group = record(entry);
      return {
        id: text(group['id']),
        parentId: group['parentId'] === null ? null : text(group['parentId']),
        level: count(group['level']),
        code: text(group['code']),
        title: text(group['title']),
        latinTitle: text(group['latinTitle']),
        isLastLayer: flag(group['isLastLayer']),
        isActive: flag(group['isActive']),
        rowVersion: text(group['rowVersion']),
      };
    }),
  };
}

function parsePattern(value: unknown): BarcodePattern {
  const body = record(value);
  const optional = (entry: unknown) => (entry === null || entry === undefined ? '' : text(entry));
  return {
    code: text(body['code']),
    once: flag(body['once']),
    note: optional(body['note']),
    parts: list(body['parts']).map((entry) => {
      const part = record(entry);
      return {
        length: String(count(part['length'])), kind: text(part['kind']), spec: optional(part['spec']),
        attributeId: optional(part['attributeId']), mode: optional(part['mode']), text: optional(part['text']),
      };
    }),
    values: list(body['values']).map((entry) => {
      const row = record(entry);
      return { type: text(row['type']), from: String(count(row['from'])), to: String(count(row['to'])) };
    }),
  };
}

function parseLookups(value: unknown): Lookup[] {
  return list(record(value)['items']).map((entry) => {
    const item = record(entry);
    const kind = text(item['kind']);
    if (kind !== 'nature' && kind !== 'tax-group' && kind !== 'value-class' && kind !== 'maker' && kind !== 'control-factor' && kind !== 'barcode-pattern' && kind !== 'currency' && kind !== 'grouping') {
      throw new ContractError();
    }
    return { ...parseOption(entry), kind, rowVersion: text(item['rowVersion']), pattern: item['pattern'] ? parsePattern(item['pattern']) : null };
  });
}

const one = (base: string, id: string) => `${base}/${encodeURIComponent(id)}`;

export const loadGoods = async (signal?: AbortSignal) => parseData(await getJson(path, signal));
export const loadStatusHistory = async (id: string, signal?: AbortSignal): Promise<HistoryEntry[]> =>
  parseHistory(await getJson(`${one(path, id)}/status-history`, signal));
export const loadMessages = async (id: string, signal?: AbortSignal): Promise<HistoryEntry[]> =>
  parseHistory(await getJson(`${one(path, id)}/messages`, signal));
export const sendMessage = async (id: string, periodId: string, message: string): Promise<HistoryEntry[]> =>
  parseHistory(await (await sendJson('POST', `${one(path, id)}/messages`, { periodId, text: message })).json());
export const loadGroups = async (signal?: AbortSignal) => parseGroups(await getJson(groupPath, signal));
export const loadLookups = async (signal?: AbortSignal) => parseLookups(await getJson(lookupPath, signal));
export const loadGoodsHistory = async (id: string, signal?: AbortSignal): Promise<HistoryEntry[]> =>
  parseHistory(await getJson(`${one(path, id)}/history`, signal));

const orNull = (value: string) => value || null;
const numberOrNull = (value: string) => (value.trim() === '' ? null : Number(latinNumber(value)));

function stockBody({ units, warehouses, factors, policy, barcodes, patterns, substitutes, reorders, notes, formulas, currency, saleStop, combinationTaxes, subsidiary, groupings }: Stock) {
  return {
    combinationTaxes,
    subsidiary,
    groupings,
    currency,
    saleStop: saleStop ? { ...saleStop, until: saleStop.until || null } : null,
    formulas: formulas.map((formula) => ({
      ...formula,
      base: numberOrNull(formula.base) ?? 0,
      items: formula.items.map((row) => ({ goodsId: row.goodsId, quantity: numberOrNull(row.quantity) ?? 0, unitId: orNull(row.unitId), waste: numberOrNull(row.waste) })),
    })),
    substitutes: substitutes.map((row) => ({ ...row, priority: numberOrNull(row.priority) ?? 0, ratio: numberOrNull(row.ratio) ?? 0 })),
    reorders: reorders.map((row) => ({ ...row, ...Object.fromEntries(reorderNumbers.map(([key]) => [key, numberOrNull(row[key])])) })),
    notes,
    patterns: patterns.filter(Boolean),
    barcodes: barcodes.map((row) => ({ ...row, code: barcodeText(row.code), unitId: orNull(row.unitId) })),
    units: units.map((row) => ({
      ...row,
      ...Object.fromEntries(unitNumbers.map((key) => [key, numberOrNull(row[key])])),
      factor: numberOrNull(row.factor) ?? 0,
    })),
    warehouses,
    factors: factors.map((row) => ({ ...row, priority: numberOrNull(row.priority) ?? 0 })),
    policy,
  };
}

/** What the server cannot read at all is caught here: a row without its record, or a text where a number belongs. */
export function stockProblem({ units, warehouses, factors, barcodes, substitutes, reorders, notes, formulas, saleStop }: Stock): string | null {
  if (saleStop?.on && !saleStop.reason.trim()) return 'دلیل توقف فروش را بنویسید.';
  if (formulas.some((formula) => !formula.code.trim() || !formula.title.trim())) return 'کد و عنوان هر فرمول اجزا را وارد کنید.';
  const positive = (value: string) => Number(latinNumber(value)) > 0;
  if (formulas.some((formula) => !positive(formula.base) || formula.items.some((row) => !row.goodsId || !positive(row.quantity)
    || (row.waste.trim() !== '' && !(Number(latinNumber(row.waste)) >= 0))))) {
    return 'در اجزای کالا، مقدار مبنا، کالای هر ردیف و مقدار آن را کامل کنید.';
  }
  if (substitutes.some((row) => !row.goodsId) || reorders.some((row) => !row.centerId) || notes.some((row) => !row.title.trim())) {
    return 'ردیف‌های ناقصِ کالای جایگزین، سفارش‌گذاری یا یادداشت را کامل یا حذف کنید.';
  }
  const numbers = [
    ...substitutes.flatMap((row) => [row.priority, row.ratio]),
    ...reorders.flatMap((row) => reorderNumbers.map(([key]) => row[key])),
  ];
  if (numbers.some((value) => value.trim() !== '' && !Number.isFinite(Number(latinNumber(value))))) {
    return 'در جایگزین‌ها و سفارش‌گذاری فقط عدد بنویسید.';
  }
  if (substitutes.some((row) => !(Number(latinNumber(row.ratio)) > 0) || !Number.isInteger(Number(latinNumber(row.priority))))) {
    return 'اولویت جایگزین عدد صحیح و نسبت مقداری بزرگ‌تر از صفر است.';
  }
  if (reorders.some((row) => row.leadDays.trim() !== '' && !Number.isInteger(Number(latinNumber(row.leadDays))))) return 'زمان پیشرو عدد صحیح روز است.';

  const codes = barcodes.map((row) => barcodeText(row.code));
  if (codes.some((code) => !/^(?![\s\S]*["\\])[!-~]{1,64}$/.test(code))) return 'بارکد ۱ تا ۶۴ نویسهٔ لاتین بدون فاصله است.';
  if (new Set(codes.map((code) => code.toLowerCase())).size !== codes.length) return 'بارکد در همین کالا تکراری است.';
  if (units.some((row) => !row.unitId) || warehouses.some((row) => !row.warehouseId) || factors.some((row) => !row.factorId))
    return 'ردیف‌های ناقصِ واحد، انبار یا عامل را کامل یا حذف کنید.';
  const typed = [...units.flatMap((row) => unitNumbers.map((key) => row[key])), ...factors.map((row) => row.priority)];
  if (typed.some((value) => value.trim() !== '' && !Number.isFinite(Number(latinNumber(value))))) return 'در واحدها و عامل‌ها فقط عدد بنویسید.';
  if (units.some((row) => !(Number(latinNumber(row.factor)) > 0))) return 'ضریب واحد فرعی را بزرگ‌تر از صفر بنویسید.';
  if (factors.some((row) => !Number.isInteger(Number(latinNumber(row.priority))) || !(Number(latinNumber(row.priority)) >= 1 && Number(latinNumber(row.priority)) <= 999))) {
    return 'اولویت عامل عدد صحیح ۱ تا ۹۹۹ است.';
  }
  return null;
}

/** `id` null creates the item under `createId`, so a repeated create cannot make a second one. */
export async function saveGoods(id: string | null, periodId: string, rowVersion: string | null, draft: GoodsDraft, createId: string): Promise<GoodsData> {
  const body: Json = { periodId, id: id ? null : createId, rowVersion };
  for (const key of textKeys) body[key] = draft[key];
  for (const key of linkKeys) body[key] = orNull(draft[key]);
  for (const [key] of measures) body[key] = numberOrNull(draft[key]);
  for (const [key] of [...goodsTypes, ...goodsFlags]) body[key] = draft[key];
  body['variants'] = draft.variants;
  body['stock'] = stockBody(draft.stock);
  return parseData(await (await sendJson(id ? 'PUT' : 'POST', id ? one(path, id) : path, body)).json());
}

export async function changeGoodsStatus(id: string, periodId: string, rowVersion: string, status: CenterStatus, reason: string): Promise<GoodsData> {
  return parseData(await (await sendJson('POST', `${one(path, id)}/status`, { periodId, rowVersion, status, reason })).json());
}

export async function deleteGoods(id: string, periodId: string, rowVersion: string): Promise<void> {
  await sendJson('POST', `${one(path, id)}/delete`, { periodId, rowVersion });
}

export type GroupDraft = { code: string; title: string; latinTitle: string; isLastLayer: boolean };

export async function saveGroup(
  id: string | null,
  periodId: string,
  rowVersion: string | null,
  parentId: string | null,
  draft: GroupDraft,
  createId: string,
): Promise<GroupData> {
  const body = { periodId, id: id ? null : createId, parentId, rowVersion, ...draft };
  return parseGroups(await (await sendJson(id ? 'PUT' : 'POST', id ? one(groupPath, id) : groupPath, body)).json());
}

export async function changeGroupStatus(id: string, periodId: string, rowVersion: string, isActive: boolean): Promise<GroupData> {
  return parseGroups(await (await sendJson('POST', `${one(groupPath, id)}/status`, { periodId, rowVersion, isActive })).json());
}

export async function deleteGroup(id: string, periodId: string, rowVersion: string): Promise<GroupData> {
  return parseGroups(await (await sendJson('POST', `${one(groupPath, id)}/delete`, { periodId, rowVersion })).json());
}

export async function saveLookup(
  id: string | null,
  periodId: string,
  rowVersion: string,
  { pattern, ...value }: { kind: LookupKind; title: string; isActive: boolean; pattern?: BarcodePattern },
  createId: string,
): Promise<Lookup[]> {
  const body = { periodId, id: id ? null : createId, rowVersion, ...value, ...(pattern ? { pattern: patternBody(pattern) } : {}) };
  return parseLookups(await (await sendJson(id ? 'PUT' : 'POST', id ? one(lookupPath, id) : lookupPath, body)).json());
}

/** The group and its ancestors, root first. */
/** One lookup per loaded list, shared by every row and tree node that asks for a path. */
const groupsById = new WeakMap<readonly GoodsGroup[], ReadonlyMap<string, GoodsGroup>>();

export function groupChain(groups: readonly GoodsGroup[], id: string): GoodsGroup[] {
  let byId = groupsById.get(groups);
  if (!byId) groupsById.set(groups, (byId = new Map(groups.map((group) => [group.id, group]))));
  const chain: GoodsGroup[] = [];
  for (let group = byId.get(id); group; group = group.parentId ? byId.get(group.parentId) : undefined) chain.unshift(group);
  return chain;
}

export const groupPathText = (groups: readonly GoodsGroup[], id: string) =>
  groupChain(groups, id).map((group) => group.title).join(' ‹ ');
export const groupCode = (data: Pick<GroupData, 'groups' | 'separator'>, id: string) =>
  groupChain(data.groups, id).map((group) => group.code).join(data.separator);

export function goodsErrors(reason: unknown, writing: boolean): string[] {
  if (reason instanceof ApiError) {
    const validation = reason.fieldErrors?.['goods'] ?? reason.fieldErrors?.['goodsGroup'];
    if (validation) return validation;
    // The server names the record that is in the way, so its own words are shown.
    if (reason.problemCode?.startsWith('inventory_goods_')) return [reason.message];
  }
  return storageErrors(reason, writing);
}

export type GoodsImportRow = { line: number; group: string; title: string; unit: string; problem: string };

export const goodsTemplateUrl = () => apiUrl('/inventory/goods/import-template');

/** Every row of the sheet is tried on the server and nothing is kept. */
export async function checkGoodsImport(periodId: string, content: string): Promise<GoodsImportRow[]> {
  const response = await sendJson('POST', '/inventory/goods/import', { periodId, content, preview: true });
  const rows = ((await response.json()) as { rows?: unknown }).rows;
  if (!Array.isArray(rows)) throw new ApiError(500, 'invalid_response');
  return rows.map((entry) => {
    const row = entry as Partial<GoodsImportRow>;
    if (typeof row.line !== 'number') throw new ApiError(500, 'invalid_response');
    return {
      line: row.line, group: row.group ?? '', title: row.title ?? '', unit: row.unit ?? '', problem: row.problem ?? '',
    };
  });
}

export async function importGoods(periodId: string, content: string, skip: readonly number[]): Promise<void> {
  await sendJson('POST', '/inventory/goods/import', { periodId, content, preview: false, skip });
}

function parseCurrencies(body: Record<string, unknown>): Currencies {
  const rows = (value: unknown) => list(value).map((entry) => {
    const row = record(entry);
    return { currencyId: text(row['currencyId']), isDefault: flag(row['isDefault']), isActive: flag(row['isActive']), warehouse: flag(row['warehouse']), sale: flag(row['sale']) };
  });
  return {
    enabled: flag(body['enabled']),
    perCombination: flag(body['perCombination']),
    rows: rows(body['rows']),
    combinations: list(body['combinations']).map((entry) => {
      const row = record(entry);
      return { combination: list(row['combination']).map(text), isActive: flag(row['isActive']), rows: row['rows'] ? rows(row['rows']) : null };
    }),
  };
}

function parseSaleStop(body: Record<string, unknown>): SaleStop {
  return {
    on: flag(body['on']),
    reason: text(body['reason']),
    until: link(body['until'] ?? null),
    combinations: list(body['combinations'] ?? []).map((entry) => list(entry).map(text)),
  };
}

/** A stop whose last day has passed no longer applies. `today` is an ISO date. */
export const saleStopped = (stop: SaleStop | null, today: string) => Boolean(stop?.on && (!stop.until || stop.until >= today));

function parseCombinationTaxes(body: Record<string, unknown>): CombinationTaxes {
  return {
    enabled: flag(body['enabled']),
    rows: list(body['rows']).map((entry) => {
      const row = record(entry);
      return { combination: list(row['combination']).map(text), taxId: text(row['taxId']) };
    }),
  };
}

/** One stop for the whole of each item; null lifts the stop. */
export async function changeSaleStop(periodId: string, goodsIds: readonly string[], stop: { reason: string; until: string } | null): Promise<void> {
  await sendJson('POST', '/inventory/goods/sale-stop', {
    periodId, goodsIds, on: stop !== null, reason: stop?.reason ?? '', until: stop?.until || null,
  });
}

export async function allocateWarehouses(periodId: string, goodsIds: readonly string[], warehouseIds: readonly string[]): Promise<void> {
  await sendJson('POST', '/inventory/goods/allocate-warehouses', { periodId, goodsIds, warehouseIds });
}
