import { statusLabel, type CenterRow, type CenterStatus } from './api';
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

export type PrintColumn = 'code' | 'name' | 'region' | 'status' | 'phone' | 'address';
export const printColumnLabel: Record<PrintColumn, string> = { code: 'کد', name: 'نام مرکز', region: 'بخش', status: 'وضعیت', phone: 'تلفن', address: 'آدرس' };

export type CardSection = 'basic' | 'place' | 'docks' | 'links' | 'notes';
export const cardSections: Record<CardSection, string> = { basic: 'مشخصات', place: 'موقعیت و تماس', docks: 'جایگاه‌ها و انبارها', links: 'تفصیلی‌های مرتبط', notes: 'یادداشت‌ها' };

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
  sortBy: 'code' | 'name' | 'region';
  groupBy: '' | 'region' | 'status';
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

export const standardDoc = (): PrintDoc => ({
  kind: 'list',
  theme: 'formal',
  title: 'فهرست مراکز نگهداری کالا',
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
  sec: { basic: true, place: true, docks: true, links: true, notes: true },
  cols: (
    [
      ['code', true, 1],
      ['name', true, 4],
      ['region', true, 2],
      ['status', true, 2],
      ['phone', false, 2],
      ['address', false, 3],
    ] as const
  ).map(([id, on, w]) => ({ id, on, w })),
  extras: [signature(1, 'امضای انباردار', 380), signature(2, 'تأیید مدیر', 70)],
});

const only = (doc: PrintDoc, ids: PrintColumn[]): PrintDoc => ({ ...doc, cols: doc.cols.map((c) => ({ ...c, on: ids.includes(c.id) })) });

export const standardStore = (): PrintStore => ({
  defaultId: 't1',
  logo: '',
  layouts: [
    { id: 't1', name: 'فهرست کامل (رسمی)', doc: standardDoc() },
    { id: 't2', name: 'فهرست مختصر', doc: { ...only(standardDoc(), ['code', 'name']), theme: 'minimal', title: 'فهرست مختصر مراکز', extras: [] } },
    {
      id: 't3',
      name: 'اطلاعات تماس مراکز',
      doc: { ...only(standardDoc(), ['name', 'region', 'phone', 'address']), theme: 'color', accent: '#1d6a70', orient: 'l', title: 'اطلاعات تماس مراکز نگهداری', extras: [] },
    },
    { id: 'card', name: 'شناسنامهٔ مرکز', doc: { ...standardDoc(), kind: 'card', title: 'شناسنامهٔ مرکز نگهداری کالا' } },
  ],
});

/** A stored layout may predate a setting; anything missing or of another type keeps its standard value. */
function readDoc(value: unknown): PrintDoc {
  const base = standardDoc();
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
  result.cols = result.cols.filter((c) => c && Object.hasOwn(printColumnLabel, c.id));
  result.cols.push(...base.cols.filter((c) => !result.cols.some((x) => x.id === c.id)));
  result.extras = result.extras.filter((e) => e && Object.hasOwn(elementTypes, e.type) && Number.isFinite(e.x) && Number.isFinite(e.y) && Number.isFinite(e.w));
  return result;
}

/** Print layouts live in this browser; they hold presentation settings and chosen pictures, no records. */
export function loadPrintStore(key: string): PrintStore {
  try {
    const stored = JSON.parse(window.localStorage.getItem(`${key}:print`) ?? 'null') as Partial<PrintStore> | null;
    if (!stored || !Array.isArray(stored.layouts) || stored.layouts.length === 0) return standardStore();
    const layouts = stored.layouts
      .filter((l) => typeof l?.id === 'string' && typeof l.name === 'string')
      .map((l) => ({ id: l.id, name: l.name, doc: readDoc(l.doc) }));
    if (layouts.length === 0) return standardStore();
    return {
      layouts,
      defaultId: layouts.some((l) => l.id === stored.defaultId) ? String(stored.defaultId) : layouts[0]!.id,
      logo: typeof stored.logo === 'string' && stored.logo.startsWith('data:image/') ? stored.logo : '',
    };
  } catch {
    return standardStore();
  }
}

export function savePrintStore(key: string, store: PrintStore): boolean {
  try {
    window.localStorage.setItem(`${key}:print`, JSON.stringify(store));
    return true;
  } catch {
    return false;
  }
}

export const printLayouts = (key: string) => loadPrintStore(key);

/** What the list asked to print: its filtered rows, a layout and a picked center. In memory only. */
export type PrintRequest = { ids: string[] | null; layoutId: string | null; centerId: string | null };
export let printScope: PrintRequest = { ids: null, layoutId: null, centerId: null };
const printListeners = new Set<() => void>();
/** A new object per request, so a designer tab that is already open sees it. */
export function requestPrint(next: PrintRequest): void {
  printScope = next;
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

export type PrintCells = Record<PrintColumn, string> & { statusId: CenterStatus };
export type PrintLine = { group: string } | (PrintCells & { row: string });

const rank: Record<CenterStatus, number> = { active: 0, suspended: 1, inactive: 2 };
const compare = (a: string, b: string) => latinDigits(a).localeCompare(latinDigits(b), 'fa', { numeric: true });

export function printCells(items: readonly CenterRow[], regionPaths: ReadonlyMap<string, string>): PrintCells[] {
  return items.map((item) => ({
    statusId: item.status,
    code: fa(item.code),
    name: item.name,
    region: regionPaths.get(item.regionId ?? '') ?? '—',
    status: statusLabel[item.status],
    phone: item.phone ? fa(item.phone) : '—',
    address: item.address || '—',
  }));
}

export function printLines(cells: readonly PrintCells[], doc: PrintDoc): { lines: PrintLine[]; records: PrintCells[] } {
  const records = cells
    .filter((r) => doc.statuses[r.statusId])
    .sort((a, b) => {
      const grouped = doc.groupBy === 'status' ? rank[a.statusId] - rank[b.statusId] : doc.groupBy === 'region' ? compare(a.region, b.region) : 0;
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
  const perPage = Math.max(1, Math.floor((pageSize(doc).height - Math.round(doc.margin * 2.83) * 2 - 150) / doc.rowH) - 1);
  const pages = Array.from({ length: Math.max(1, Math.ceil(lines.length / perPage)) }, (_, i) => lines.slice(i * perPage, (i + 1) * perPage));
  // The total and the status summary sit under the last sheet's rows; they move on if those leave no room.
  const below = (doc.total ? doc.font * 1.7 + 6 : 0) + (doc.summary ? doc.font * 1.7 + 18 : 0);
  if (pages[pages.length - 1]!.length > perPage - Math.ceil(below / doc.rowH)) pages.push([]);
  return doc.kind === 'card' ? [[]] : pages;
}
