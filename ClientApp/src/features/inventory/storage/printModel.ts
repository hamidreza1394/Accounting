import { getJson, sendJson } from '@/api/client';
import type { CenterStatus } from './api';
import { fa, latinDigits } from './formModel';

export type ElementType = 'text' | 'sign' | 'stamp' | 'image' | 'line' | 'rect' | 'qr' | 'bar' | 'field';
export const elementTypes: Record<ElementType, { label: string; glyph: string }> = {
  text: { label: 'متن', glyph: 'T' },
  sign: { label: 'امضا', glyph: '✎' },
  stamp: { label: 'مهر', glyph: '◎' },
  image: { label: 'تصویر', glyph: '▣' },
  line: { label: 'خط', glyph: '―' },
  rect: { label: 'کادر', glyph: '▭' },
  qr: { label: 'QR', glyph: '▦' },
  bar: { label: 'بارکد', glyph: '║' },
  field: { label: 'فیلد', glyph: '{ }' },
};
export const fieldKinds = { company: 'نام شرکت', date: 'تاریخ', user: 'نام کاربر', count: 'تعداد رکورد', period: 'دورهٔ مالی' } as const;
export type FieldKind = keyof typeof fieldKinds;

/**
 * The picture formats the server keeps. A picker, a stored template of this browser and the server must agree on
 * them, or a layout that the designer accepted is refused whole when it is saved.
 */
export const pictureTypes = ['image/png', 'image/jpeg', 'image/gif', 'image/webp'] as const;
/** What the two picture inputs of the designer accept. */
export const pictureAccept = pictureTypes.join(',');
const picturePrefixes = pictureTypes.map((type) => `data:${type};base64,`);

/** Empty, or a picture the server keeps; an SVG, a bitmap of another format or a remote address never is. */
export const isStoredPicture = (value: unknown): value is string =>
  typeof value === 'string' && (value === '' || picturePrefixes.some((prefix) => value.startsWith(prefix)));

export type PrintElement = {
  id: number;
  type: ElementType;
  text: string;
  x: number;
  y: number;
  w: number;
  fs: number;
  align: 'right' | 'center' | 'left';
  color: string;
  lock: boolean;
  bold?: boolean;
  src?: string;
  field?: FieldKind;
};

export type PrintColumn = string;
export type CardSection = string;
export type CardData = { code: string; sections: Partial<Record<CardSection, [string, string][]>> };
export type PrintKindId = 'centers' | 'warehouses' | 'units' | 'tax-ids' | 'attributes' | 'goods' | 'goods-relations' | 'goods-currencies';

/** Everything the one print designer needs to know about a kind of record. Must be a stable object. */
export type PrintProfile = {
  kind: PrintKindId;
  /** «مرکز» in «تک‌مرکز». */
  noun: string;
  listRoute: string;
  columns: Record<PrintColumn, string>;
  sections: Record<CardSection, string>;
  sortOptions: readonly (readonly [string, string])[];
  groupOptions: readonly (readonly [string, string])[];
  signatures: readonly [string, string];
  standardStore: () => PrintStore;
  loadRecords: (signal: AbortSignal) => Promise<PrintCells[]>;
  loadCard: (id: string, signal: AbortSignal) => Promise<CardData>;
  errors: (reason: unknown, writing: boolean) => string[];
};

export const inks = [
  ['#142f47', 'سرمه‌ای'],
  ['#1d6a70', 'سبزآبی'],
  ['#8a6116', 'طلایی'],
  ['#b3372f', 'قرمز'],
  ['#22384b', 'تیره'],
] as const;

export type PrintDoc = {
  kind: 'list' | 'card';
  theme: 'formal' | 'minimal' | 'color';
  title: string;
  size: 'A4' | 'A5';
  orient: 'p' | 'l';
  margin: number;
  font: number;
  rowH: number;
  accent: string;
  watermark: string;
  footer: string;
  logo: boolean;
  company: boolean;
  date: boolean;
  user: boolean;
  pageNo: boolean;
  total: boolean;
  zebra: boolean;
  borders: boolean;
  rowNo: boolean;
  statuses: Record<CenterStatus, boolean>;
  sortBy: string;
  groupBy: string;
  mark: boolean;
  summary: boolean;
  bw: boolean;
  sec: Record<CardSection, boolean>;
  cols: { id: PrintColumn; on: boolean; w: number }[];
  extras: PrintElement[];
};

export type PrintLayout = { id: string; name: string; doc: PrintDoc };
export type PrintStore = { layouts: PrintLayout[]; defaultId: string; logo: string };

const signature = (id: number, text: string, x: number): PrintElement => ({ id, type: 'sign', text, x, y: 660, w: 150, fs: 11, align: 'center', color: '#142f47', lock: false });

/** The standard list layout of a profile: its title, its columns as [id, shown, width] and two signatures. */
export const baseDoc = (
  title: string,
  cols: readonly (readonly [string, boolean, number])[],
  sections: readonly string[],
  signatures: readonly [string, string],
): PrintDoc => ({
  kind: 'list',
  theme: 'formal',
  title,
  size: 'A4',
  orient: 'p',
  margin: 10,
  font: 11,
  rowH: 28,
  accent: '#142f47',
  watermark: '',
  footer: '',
  logo: true,
  company: true,
  date: true,
  user: true,
  pageNo: true,
  total: true,
  zebra: true,
  borders: true,
  rowNo: true,
  statuses: { active: true, suspended: true, inactive: false },
  sortBy: 'code',
  groupBy: '',
  mark: true,
  summary: true,
  bw: false,
  sec: Object.fromEntries(sections.map((id) => [id, true])),
  cols: cols.map(([id, on, w]) => ({ id, on, w })),
  extras: [signature(1, signatures[0], 380), signature(2, signatures[1], 70)],
});

export const onlyColumns = (doc: PrintDoc, ids: readonly string[]): PrintDoc => ({ ...doc, cols: doc.cols.map((c) => ({ ...c, on: ids.includes(c.id) })) });

/** The profile's own standard list layout: the first one of its standard store. */
export const standardDoc = (profile: PrintProfile): PrintDoc => structuredClone(profile.standardStore().layouts[0]!.doc);

const isNumber = (value: unknown): value is number => typeof value === 'number' && Number.isFinite(value);
const isElementType = (value: unknown): value is ElementType => typeof value === 'string' && Object.hasOwn(elementTypes, value);
const isFieldKind = (value: unknown): value is FieldKind => typeof value === 'string' && Object.hasOwn(fieldKinds, value);

/** A stored element, kept only while every field the designer draws with has the type it is read as. */
function readElement(value: unknown, id: number): PrintElement | null {
  if (typeof value !== 'object' || value === null) return null;
  const stored = value as Partial<Record<keyof PrintElement, unknown>>;
  if (!isElementType(stored.type) || !isNumber(stored.x) || !isNumber(stored.y) || !isNumber(stored.w)) return null;
  const element: PrintElement = {
    id,
    type: stored.type,
    text: typeof stored.text === 'string' ? stored.text.slice(0, 300) : '',
    x: stored.x,
    y: stored.y,
    w: stored.w,
    fs: isNumber(stored.fs) ? stored.fs : 12,
    align: stored.align === 'center' || stored.align === 'left' ? stored.align : 'right',
    color: typeof stored.color === 'string' ? stored.color.slice(0, 32) : '#142f47',
    lock: stored.lock === true,
  };
  if (isStoredPicture(stored.src) && stored.src !== '') element.src = stored.src;
  if (isFieldKind(stored.field)) element.field = stored.field;
  if (stored.bold === true) element.bold = true;
  return element;
}

/** The columns of a stored layout that this print still has, followed by the standard ones it lost. */
function readColumns(value: unknown, base: PrintDoc['cols'], profile: PrintProfile): PrintDoc['cols'] {
  const kept: PrintDoc['cols'] = [];
  for (const column of Array.isArray(value) ? value : []) {
    if (typeof column !== 'object' || column === null) continue;
    const stored = column as { id?: unknown; on?: unknown; w?: unknown };
    if (typeof stored.id !== 'string' || !Object.hasOwn(profile.columns, stored.id) || kept.some((c) => c.id === stored.id)) continue;
    kept.push({
      id: stored.id,
      on: stored.on !== false,
      w: isNumber(stored.w) ? Math.min(6, Math.max(1, Math.round(stored.w))) : 2,
    });
  }
  return [...kept, ...base.filter((c) => !kept.some((k) => k.id === c.id))];
}

/** The flags of a stored map, taken one by one; a value of another type never reaches the designer. */
const readFlags = (value: unknown): Record<string, boolean> =>
  typeof value === 'object' && value !== null && !Array.isArray(value)
    ? Object.fromEntries(Object.entries(value).filter(([, flag]) => typeof flag === 'boolean'))
    : {};

/** A stored layout may predate a setting; anything missing or of another type keeps its standard value. */
function readDoc(value: unknown, profile: PrintProfile): PrintDoc {
  const base = standardDoc(profile);
  if (typeof value !== 'object' || value === null) return base;
  const stored = value as Partial<Record<keyof PrintDoc, unknown>>;
  const doc = { ...base } as Record<string, unknown>;
  for (const [key, standard] of Object.entries(base)) {
    const next = stored[key as keyof PrintDoc];
    if (next !== undefined && typeof next === typeof standard && Array.isArray(next) === Array.isArray(standard)) doc[key] = next;
  }
  const result = doc as PrintDoc;
  result.statuses = { ...base.statuses, ...readFlags(result.statuses) } as PrintDoc['statuses'];
  result.sec = { ...base.sec, ...readFlags(result.sec) } as PrintDoc['sec'];
  // A stored value outside what the designer can draw would break pagination or sorting, so it keeps the standard one.
  result.margin = Math.max(0, result.margin);
  result.font = Math.max(1, result.font);
  result.rowH = Math.max(1, result.rowH);
  const allowed = (value: string, options: readonly (readonly [string, string])[], fallback: string) =>
    value === '' || options.some(([key]) => key === value) ? value : fallback;
  result.sortBy = allowed(result.sortBy, profile.sortOptions, base.sortBy) || base.sortBy;
  result.groupBy = allowed(result.groupBy, profile.groupOptions, base.groupBy);
  result.cols = readColumns(result.cols, base.cols, profile);
  // The elements are read one field at a time, so a stored one the designer cannot draw is left out, not thrown on.
  const extras: unknown[] = Array.isArray(result.extras) ? result.extras : [];
  result.extras = extras
    .map((element, index) => readElement(element, index + 1))
    .filter((element): element is PrintElement => element !== null);
  return result;
}

/** A stored set of layouts, checked field by field; `null` when it holds none that can be used. */
function readStore(value: unknown, profile: PrintProfile): PrintStore | null {
  if (typeof value !== 'object' || value === null) return null;
  const stored = value as { layouts?: unknown; defaultId?: unknown; logo?: unknown };
  if (!Array.isArray(stored.layouts)) return null;
  const layouts: PrintLayout[] = [];
  for (const entry of stored.layouts) {
    if (typeof entry !== 'object' || entry === null) continue;
    const layout = entry as { id?: unknown; name?: unknown; doc?: unknown };
    if (typeof layout.id !== 'string' || layout.id.length === 0 || layout.id.length > 50) continue;
    if (typeof layout.name !== 'string' || layout.name.trim() === '') continue;
    if (layouts.some((kept) => kept.id === layout.id)) continue;
    layouts.push({ id: layout.id, name: layout.name.slice(0, 100), doc: readDoc(layout.doc, profile) });
  }
  if (layouts.length === 0) return null;
  return {
    layouts,
    defaultId: layouts.some((layout) => layout.id === stored.defaultId) ? String(stored.defaultId) : layouts[0]!.id,
    logo: isStoredPicture(stored.logo) ? stored.logo : '',
  };
}

/** How many pictures of a stored set the server refuses: an older template may hold an SVG or another bitmap. */
function unreadablePictures(value: unknown): number {
  if (typeof value !== 'object' || value === null) return 0;
  const stored = value as { logo?: unknown; layouts?: unknown };
  let count = typeof stored.logo === 'string' && stored.logo !== '' && !isStoredPicture(stored.logo) ? 1 : 0;
  for (const layout of Array.isArray(stored.layouts) ? stored.layouts : []) {
    const extras = (layout as { doc?: { extras?: unknown } } | null)?.doc?.extras;
    if (!Array.isArray(extras)) continue;
    for (const element of extras) {
      const source = (element as { src?: unknown } | null)?.src;
      if (typeof source === 'string' && source !== '' && !isStoredPicture(source)) count += 1;
    }
  }
  return count;
}

/** Layouts that an earlier version kept in this browser only. */
function browserStore(key: string, profile: PrintProfile): { store: PrintStore | null; pictures: number } {
  try {
    const value: unknown = JSON.parse(window.localStorage.getItem(`${key}:print`) ?? 'null');
    return { store: readStore(value, profile), pictures: unreadablePictures(value) };
  } catch {
    return { store: null, pictures: 0 };
  }
}

const templatePaths: Record<PrintKindId, string> = {
  centers: '/inventory/storage-centers/print-templates',
  warehouses: '/inventory/warehouses/print-templates',
  units: '/inventory/units/print-templates',
  'tax-ids': '/inventory/tax-ids/print-templates',
  attributes: '/inventory/attributes/print-templates',
  goods: '/inventory/goods/print-templates',
  'goods-relations': '/inventory/goods-relations/print-templates',
  'goods-currencies': '/inventory/goods-currencies/print-templates',
};

/** The layouts of a company, the version to save over, and what the browser had to leave out of them. */
export type SharedPrintStore = {
  store: PrintStore;
  rowVersion: string | null;
  /** `unshared` marks layouts found only in this browser. */
  unshared: boolean;
  /** Pictures of an older template that the server does not keep; the user is told to place them again. */
  unreadablePictures: number;
};

/** The page was opened in one company and the server now answers for another: nothing may be stored from here. */
export class PrintContextChangedError extends Error {
  constructor() {
    super('شرکت فعال تغییر کرده است؛ این صفحه را ببندید و از نو باز کنید.');
    this.name = 'PrintContextChangedError';
  }
}

const readVersion = (value: unknown): string | null => (typeof value === 'string' ? value : null);

/**
 * Reads the company's layouts. The answer names the company it belongs to: a work context that another browser tab
 * changed never lets one company's layouts be drawn, and later saved, under another.
 */
export async function loadSharedPrintStore(
  key: string,
  profile: PrintProfile,
  companyId: string,
  signal?: AbortSignal,
): Promise<SharedPrintStore> {
  const body = (await getJson(templatePaths[profile.kind], signal)) as
    | { companyId?: unknown; content?: unknown; rowVersion?: unknown }
    | null;
  if (body?.companyId !== companyId) throw new PrintContextChangedError();
  const saved = readStore(body?.content, profile);
  const local = saved ? null : browserStore(key, profile);
  return {
    store: saved ?? local?.store ?? profile.standardStore(),
    rowVersion: readVersion(body?.rowVersion),
    unshared: local?.store != null,
    unreadablePictures: unreadablePictures(body?.content) + (local?.pictures ?? 0),
  };
}

/** Saves the layouts of the company they were read in; returns the new version. */
export async function saveSharedPrintStore(
  profile: PrintProfile,
  store: PrintStore,
  rowVersion: string | null,
  companyId: string,
): Promise<string | null> {
  const response = await sendJson('PUT', templatePaths[profile.kind], { content: store, rowVersion, companyId });
  const body = (await response.json()) as { rowVersion?: unknown };
  return readVersion(body.rowVersion);
}

/** What a list asked to print: its filtered rows, a layout and a picked record. In memory only. */
export type PrintRequest = {
  kind: PrintKindId;
  ids: string[] | null;
  layoutId: string | null;
  recordId: string | null;
  /** The group heading of each row, when the list was grouped; the paper then keeps the list's own order. */
  groups?: Readonly<Record<string, string>>;
};
/** The designer's «group by» value that follows the grouping of the list. */
export const listGrouping = '@list';
export const emptyRequest = (kind: PrintKindId): PrintRequest => ({ kind, ids: null, layoutId: null, recordId: null });
const requests: Partial<Record<PrintKindId, PrintRequest>> = {};
/** The same object until a new request of that kind arrives, so it can back an external store. */
const idle: Partial<Record<PrintKindId, PrintRequest>> = {};
export const printScope = (kind: PrintKindId): PrintRequest => requests[kind] ?? (idle[kind] ??= emptyRequest(kind));
const printListeners = new Set<() => void>();
let requestContext = '';
/** Rows chosen in one company and fiscal period never filter the print of another. */
export function scopePrintRequests(context: string): void {
  if (context === requestContext) return;
  requestContext = context;
  delete requests.centers;
  delete requests.warehouses;
  delete requests.units;
  delete requests.goods;
  delete requests['goods-relations'];
  delete requests['goods-currencies'];
}
/** A new object per request, so a designer tab that is already open sees it. */
export function requestPrint(next: PrintRequest): void {
  requests[next.kind] = next;
  for (const listener of [...printListeners]) listener();
}
export function subscribePrint(listener: () => void): () => void {
  printListeners.add(listener);
  return () => void printListeners.delete(listener);
}

/** Page size in points. */
export function pageSize(doc: PrintDoc): { width: number; height: number } {
  const [a, b] = doc.size === 'A4' ? [595, 842] : [420, 595];
  return doc.orient === 'p' ? { width: a, height: b } : { width: b, height: a };
}

/** A printed record: its cells by column id, already in display form. */
export type PrintCells = { id: string; statusId: CenterStatus; code: string; name: string; status: string; [column: string]: string };
export type PrintLine = { group: string } | (PrintCells & { row: string });

const rank: Record<CenterStatus, number> = { active: 0, suspended: 1, inactive: 2 };
// A stored sort or group key that names no column yields no text, never an object that would throw here.
const text = (value: unknown) => (typeof value === 'string' ? value : '');
const compare = (a: unknown, b: unknown) => latinDigits(text(a)).localeCompare(latinDigits(text(b)), 'fa', { numeric: true });

export function printLines(
  cells: readonly PrintCells[],
  doc: PrintDoc,
  fromList?: { ids: readonly string[]; groups: Readonly<Record<string, string>> },
): { lines: PrintLine[]; records: PrintCells[] } {
  if (fromList) return listLines(cells, doc, fromList);
  const records = cells
    .filter((r) => doc.statuses[r.statusId])
    .sort((a, b) => {
      const grouped = doc.groupBy === 'status' ? rank[a.statusId] - rank[b.statusId] : doc.groupBy ? compare(a[doc.groupBy], b[doc.groupBy]) : 0;
      return grouped || compare(a[doc.sortBy], b[doc.sortBy]);
    });
  const lines: PrintLine[] = [];
  records.forEach((record, index) => {
    const by = doc.groupBy;
    if (by && (index === 0 || records[index - 1]![by] !== record[by])) {
      lines.push({ group: `${text(record[by])}  (${fa(records.filter((x) => x[by] === record[by]).length)} مورد)` });
    }
    lines.push({ ...record, row: fa(index + 1) });
  });
  return { lines, records };
}

/** The rows in the order of the list, under the headings the list showed. */
function listLines(
  cells: readonly PrintCells[],
  doc: PrintDoc,
  { ids, groups }: { ids: readonly string[]; groups: Readonly<Record<string, string>> },
): { lines: PrintLine[]; records: PrintCells[] } {
  const position = new Map(ids.map((id, index) => [id, index]));
  const records = cells.filter((r) => doc.statuses[r.statusId]).sort((a, b) => (position.get(a.id) ?? 0) - (position.get(b.id) ?? 0));
  const counts = new Map<string, number>();
  for (const record of records) counts.set(groups[record.id] ?? '', (counts.get(groups[record.id] ?? '') ?? 0) + 1);
  const lines: PrintLine[] = [];
  records.forEach((record, index) => {
    const group = groups[record.id] ?? '';
    if (index === 0 || (groups[records[index - 1]!.id] ?? '') !== group) lines.push({ group: `${group}  (${fa(counts.get(group)!)} مورد)` });
    lines.push({ ...record, row: fa(index + 1) });
  });
  return { lines, records };
}

export function printPages(lines: readonly PrintLine[], doc: PrintDoc): PrintLine[][] {
  const rowH = Math.max(1, doc.rowH);
  const perPage = Math.max(1, Math.floor((pageSize(doc).height - Math.round(doc.margin * 2.83) * 2 - 150) / rowH) - 1);
  const pages = Array.from({ length: Math.max(1, Math.ceil(lines.length / perPage)) }, (_, i) => lines.slice(i * perPage, (i + 1) * perPage));
  // The total and the status summary sit under the last sheet's rows; they move on if those leave no room.
  const below = (doc.total ? doc.font * 1.7 + 6 : 0) + (doc.summary ? doc.font * 1.7 + 18 : 0);
  if (pages[pages.length - 1]!.length > perPage - Math.ceil(below / rowH)) pages.push([]);
  return doc.kind === 'card' ? [[]] : pages;
}
