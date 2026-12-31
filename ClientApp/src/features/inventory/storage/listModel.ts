import { statusLabel, type CenterRow } from './api';
import { fa, latinDigits, normalizedName } from './formModel';

export type ColumnSpec = Record<string, { label: string; width: number }>;

export type ColumnId = 'name' | 'code' | 'status' | 'region' | 'phone' | 'mod' | 'gate';
export const columns: Record<ColumnId, { label: string; width: number }> = {
  name: { label: 'عنوان', width: 2.2 },
  code: { label: 'شماره', width: 0.8 },
  status: { label: 'وضعیت', width: 1.35 },
  region: { label: 'بخش', width: 1.2 },
  phone: { label: 'تلفن', width: 1.2 },
  mod: { label: 'آخرین تغییر', width: 1.1 },
  gate: { label: 'جایگاه پیش‌فرض', width: 1.4 },
};
export const columnIds = Object.keys(columns) as ColumnId[];

export type ListRow = Record<ColumnId, string> & { id: string; source: CenterRow };
export function listRows(items: readonly CenterRow[], regionPaths: ReadonlyMap<string, string>, date: (iso: string) => string): ListRow[] {
  return items.map((item) => ({
    id: item.id,
    source: item,
    name: item.name,
    code: fa(item.code),
    status: statusLabel[item.status],
    region: regionPaths.get(item.regionId ?? '') ?? '—',
    phone: item.phone ? fa(item.phone) : '—',
    mod: date(item.updatedAtUtc),
    gate: item.defaultDock || '—',
  }));
}

/** Persian text with either digit set and either form of ی and ک compares equal. */
export const fold = (value: string) => normalizedName(latinDigits(value)).toLocaleLowerCase('fa');

export const operators = [
  ['has', 'شامل'],
  ['not', 'بدون'],
  ['start', 'شروع با'],
  ['end', 'مختوم به'],
  ['eq', 'مساوی با'],
  ['ne', 'نامساوی با'],
  ['gt', 'بزرگتر از'],
  ['lt', 'کوچکتر از'],
  ['ge', 'بزرگتر یا مساوی'],
  ['le', 'کوچکتر یا مساوی'],
  ['empty', 'تهی'],
  ['full', 'پر'],
] as const;
export type Operator = (typeof operators)[number][0];
export const operatorLabel = (id: Operator) => operators.find(([key]) => key === id)?.[1] ?? '';
export const needsNoValue = (op: Operator) => op === 'empty' || op === 'full';

const compare = (a: string, b: string) => a.localeCompare(b, 'fa', { numeric: true });

export function matches(value: string, op: Operator, query: string): boolean {
  if (op === 'empty') return !value || value === '—';
  if (op === 'full') return !!value && value !== '—';
  const a = fold(value);
  const b = fold(query);
  if (!b) return true;
  const order = compare(a, b);
  return {
    has: a.includes(b),
    not: !a.includes(b),
    start: a.startsWith(b),
    end: a.endsWith(b),
    eq: a === b,
    ne: a !== b,
    gt: order > 0,
    lt: order < 0,
    ge: order >= 0,
    le: order <= 0,
  }[op];
}

export const views = [
  ['all', 'فهرست مرکز نگهداری کالاها'],
  ['active', 'فهرست مرکز نگهداری‌های فعال'],
  ['gate', 'فهرست مرکز نگهداری با جایگاه ارسال و دریافت پیش‌فرض'],
  ['both', 'فهرست مرکز نگهداری‌های فعال و معلق'],
] as const;
export type ViewId = (typeof views)[number][0];

export const inView = (row: ListRow, view: ViewId) =>
  view === 'active'
    ? row.source.status === 'active'
    : view === 'both'
      ? row.source.status !== 'inactive'
      : view === 'gate'
        ? row.source.defaultDock !== ''
        : true;

export type Condition<C extends string = string> = { id: number; field: C; op: Operator; value: string };
export type ColumnFilter = { op?: Operator; value?: string };
export type Filtering = {
  logic: 'and' | 'or';
  conditions: Condition[];
  columnFilters: Partial<Record<string, ColumnFilter>>;
};

export const liveConditions = (conditions: readonly Condition[]) => conditions.filter((c) => c.value.trim() || needsNoValue(c.op));
export const columnDefaultOp = (id: string): Operator => (id === 'status' ? 'eq' : 'has');

const cellOf = (row: object, id: string) => String((row as Record<string, unknown>)[id] ?? '');

export function applyFilters<R extends object>(rows: readonly R[], { logic, conditions, columnFilters }: Filtering): R[] {
  const live = liveConditions(conditions);
  return rows.filter((row) => {
    if (live.length > 0 && !live[logic === 'and' ? 'every' : 'some']((c) => matches(cellOf(row, c.field), c.op, c.value))) return false;
    return (Object.entries(columnFilters) as [string, ColumnFilter][]).every(([id, filter]) =>
      matches(cellOf(row, id), filter.op ?? columnDefaultOp(id), filter.value ?? ''),
    );
  });
}

export function sortRows<R extends object>(rows: readonly R[], group: readonly string[], sort: { id: string; dir: 1 | -1 }): R[] {
  return [...rows].sort((a, b) => {
    for (const id of group) {
      const order = compare(fold(cellOf(a, id)), fold(cellOf(b, id)));
      if (order) return order;
    }
    return sort.dir * compare(fold(cellOf(a, sort.id)), fold(cellOf(b, sort.id)));
  });
}

export type Layout = { name: string; order: string[]; hidden: string[] };
export type SavedFilter = { name: string; logic: 'and' | 'or'; conditions: Condition[] };
export type Preferences = { order: string[]; hidden: string[]; layouts: Layout[]; filters: SavedFilter[] };

export const defaultPreferences = (ids: readonly string[] = columnIds, hidden: readonly string[] = ['gate']): Preferences => ({
  order: [...ids],
  hidden: [...hidden],
  layouts: [],
  filters: [],
});

const named = <T extends { name: string }>(value: unknown, read: (item: T) => T): T[] =>
  Array.isArray(value) ? (value as T[]).filter((item) => typeof item?.name === 'string').map(read) : [];

/** Column layout and saved filters of this browser only; they hold no business records. */
export function loadPreferences(key: string, ids: readonly string[] = columnIds, hidden: readonly string[] = ['gate']): Preferences {
  const isColumn = (value: unknown): value is string => typeof value === 'string' && ids.includes(value);
  const columnList = (value: unknown) => (Array.isArray(value) ? value.filter(isColumn) : []);
  // A stored order may miss columns added later, or name one that is gone.
  const fullOrder = (value: unknown) => [...new Set([...columnList(value), ...ids])];
  try {
    const stored = JSON.parse(window.localStorage.getItem(key) ?? 'null') as Partial<Preferences> | null;
    if (!stored) return defaultPreferences(ids, hidden);
    return {
      order: fullOrder(stored.order),
      hidden: columnList(stored.hidden),
      layouts: named<Layout>(stored.layouts, (l) => ({ name: l.name, order: fullOrder(l.order), hidden: columnList(l.hidden) })),
      filters: named<SavedFilter>(stored.filters, (f) => ({
        name: f.name,
        logic: f.logic === 'or' ? 'or' : 'and',
        conditions: (Array.isArray(f.conditions) ? f.conditions : []).filter(
          (c) => isColumn(c?.field) && typeof c.value === 'string' && operators.some(([id]) => id === c.op),
        ),
      })),
    };
  } catch {
    return defaultPreferences(ids, hidden);
  }
}

/**
 * The preferences for this user. The browser keeps one copy per company, so the column order and hidden columns
 * another user left there are not taken over; saved views and filters stay as they are.
 */
export function loadUserPreferences(key: string, user: string, ids?: readonly string[], hidden?: readonly string[]): Preferences {
  const stored = loadPreferences(key, ids, hidden);
  try {
    const owner = window.localStorage.getItem(`${key}.owner`);
    window.localStorage.setItem(`${key}.owner`, user);
    if (owner === null || owner === user) return stored;
  } catch {
    return stored;
  }
  const fresh = defaultPreferences(ids, hidden);
  const next = { ...stored, order: fresh.order, hidden: fresh.hidden };
  savePreferences(key, next);
  return next;
}

export function savePreferences(key: string, preferences: Preferences): void {
  try {
    window.localStorage.setItem(key, JSON.stringify(preferences));
  } catch {
    // A full or blocked storage only loses the remembered layout.
  }
}

/** CSV that spreadsheet programs open as Persian text; a cell never starts a formula. */
export function toCsv(header: readonly string[], rows: readonly (readonly string[])[]): string {
  const cell = (value: string) => `"${(/^[=+\-@\t\r]/.test(value) ? `'${value}` : value).replace(/"/g, '""')}"`;
  return `\uFEFF${[header, ...rows].map((row) => row.map(cell).join(',')).join('\r\n')}`;
}

export function downloadCsv(name: string, csv: string): void {
  const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  link.click();
  URL.revokeObjectURL(url);
}
