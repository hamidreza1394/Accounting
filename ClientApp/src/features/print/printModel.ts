import { getJson, sendJson } from '@/api/client';
import type { CenterStatus } from '../inventory/storage/api';
import { fa, latinDigits } from '../inventory/storage/formModel';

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
export type PrintKindId = 'centers' | 'warehouses' | 'units';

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
  result.statuses = { ...base.statuses, ...result.statuses };
  result.sec = { ...base.sec, ...result.sec };
  result.cols = result.cols.filter((c) => c && Object.hasOwn(profile.columns, c.id));
  result.cols.push(...base.cols.filter((c) => !result.cols.some((x) => x.id === c.id)));
  result.extras = result.extras.filter((e) => e && Object.hasOwn(elementTypes, e.type) && Number.isFinite(e.x) && Number.isFinite(e.y) && Number.isFinite(e.w));
  return result;
}

/** A stored set of layouts, checked field by field; `null` when it holds none that can be used. */
function readStore(value: unknown, profile: PrintProfile): PrintStore | null {
  const stored = value as Partial<PrintStore> | null;
  if (!stored || !Array.isArray(stored.layouts)) return null;
  const layouts = stored.layouts
    .filter((l) => typeof l?.id === 'string' && typeof l.name === 'string')
    .map((l) => ({ id: l.id, name: l.name, doc: readDoc(l.doc, profile) }));
  if (layouts.length === 0) return null;
  return {
    layouts,
    defaultId: layouts.some((l) => l.id === stored.defaultId) ? String(stored.defaultId) : layouts[0]!.id,
    logo: typeof stored.logo === 'string' && stored.logo.startsWith('data:image/') ? stored.logo : '',
  };
}

/** Layouts that an earlier version kept in this browser only. */
function browserStore(key: string, profile: PrintProfile): PrintStore | null {
  try {
    return readStore(JSON.parse(window.localStorage.getItem(`${key}:print`) ?? 'null'), profile);
  } catch {
    return null;
  }
}

const templatePaths: Record<PrintKindId, string> = {
  centers: '/inventory/storage-centers/print-templates',
  warehouses: '/inventory/warehouses/print-templates',
  units: '/inventory/units/print-templates',
};

/** The company's layouts and the version to save over; `unshared` marks layouts found only in this browser. */
export type SharedPrintStore = { store: PrintStore; rowVersion: string | null; unshared: boolean };

const readVersion = (value: unknown): string | null => (typeof value === 'string' ? value : null);

export async function loadSharedPrintStore(key: string, profile: PrintProfile, signal?: AbortSignal): Promise<SharedPrintStore> {
  const body = (await getJson(templatePaths[profile.kind], signal)) as { content?: unknown; rowVersion?: unknown } | null;
  const saved = readStore(body?.content, profile);
  const local = saved ? null : browserStore(key, profile);
  return { store: saved ?? local ?? profile.standardStore(), rowVersion: readVersion(body?.rowVersion), unshared: local !== null };
}

/** Saves the layouts for the whole company; returns the new version. */
export async function saveSharedPrintStore(profile: PrintProfile, store: PrintStore, rowVersion: string | null): Promise<string | null> {
  const response = await sendJson('PUT', templatePaths[profile.kind], { content: store, rowVersion });
  const body = (await response.json()) as { rowVersion?: unknown };
  return readVersion(body.rowVersion);
}

/** What a list asked to print: its filtered rows, a layout and a picked record. In memory only. */
export type PrintRequest = { kind: PrintKindId; ids: string[] | null; layoutId: string | null; recordId: string | null; action?: 'new' | 'copy' | undefined };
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

/** An element placed for a portrait A4 sheet stays on a shorter or narrower one (landscape, A5). */
export function placed(element: PrintElement, doc: PrintDoc): { x: number; y: number; w: number } {
  const { width, height } = pageSize(doc);
  const w = Math.min(element.w, width);
  const tall = element.type === 'stamp' || element.type === 'qr' ? 84 : element.type === 'sign' || element.type === 'rect' || element.type === 'bar' ? 64 : element.type === 'image' ? 80 : 28;
  return { x: Math.max(0, Math.min(element.x, width - w)), y: Math.max(0, Math.min(element.y, height - tall - 24)), w };
}

/** A printed record: its cells by column id, already in display form. */
export type PrintCells = { id: string; statusId: CenterStatus; code: string; name: string; status: string; [column: string]: string };
export type PrintLine = { group: string } | (PrintCells & { row: string });

const rank: Record<CenterStatus, number> = { active: 0, suspended: 1, inactive: 2 };
const compare = (a = '', b = '') => latinDigits(a).localeCompare(latinDigits(b), 'fa', { numeric: true });

export function printLines(cells: readonly PrintCells[], doc: PrintDoc): { lines: PrintLine[]; records: PrintCells[] } {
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
      lines.push({ group: `${record[by]}  (${fa(records.filter((x) => x[by] === record[by]).length)} مورد)` });
    }
    lines.push({ ...record, row: fa(index + 1) });
  });
  return { lines, records };
}

export function printPages(lines: readonly PrintLine[], doc: PrintDoc): PrintLine[][] {
  const { height } = pageSize(doc);
  const margin = Math.round(doc.margin * 2.83);
  const whole = Math.floor((height - margin * 2 - 150) / doc.rowH) - 1;
  // Signatures and stamps near the bottom are drawn on every sheet, so on every sheet the rows end above them.
  const marks = doc.extras
    .filter((e) => e.type === 'sign' || e.type === 'stamp')
    .map((e) => placed(e, doc).y)
    .filter((y) => y > height / 2);
  const above = marks.length ? Math.floor((Math.min(...marks) - margin - 80) / doc.rowH) - 1 : whole;
  const perPage = Math.max(1, Math.min(whole, above));
  const pages = Array.from({ length: Math.max(1, Math.ceil(lines.length / perPage)) }, (_, i) => lines.slice(i * perPage, (i + 1) * perPage));
  // The total and the status summary sit under the last sheet's rows; they move on if those leave no room.
  const below = (doc.total ? doc.font * 1.7 + 6 : 0) + (doc.summary ? doc.font * 1.7 + 18 : 0);
  const free = Math.max(0, perPage - Math.ceil(below / doc.rowH));
  if (pages[pages.length - 1]!.length > free) pages.push([]);
  return doc.kind === 'card' ? [[]] : pages;
}
