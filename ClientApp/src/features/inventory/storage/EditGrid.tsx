import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { Icon } from './icons';
import { Tip } from './Toolbar';
import { fold } from './listModel';

export type GridFind = { text: string; column: string } | null;

export type EditColumn<T> = {
  /** Replaces the text of the header cell; `head` still names the column. */
  header?: ReactNode;
  head: string;
  width: string;
  view: (row: T, readOnly: boolean) => ReactNode;
  /** The editor of an open row; `undefined` keeps the read-only content. */
  edit?: (row: T) => ReactNode;
  /** What «جستجو» looks at; a column without it is not offered. */
  text?: (row: T) => string;
  /** Why this value cannot be stored yet. */
  problem?: (row: T) => string | null;
};

export type EditGridProps<T> = {
  label: string;
  /** What one row is, for the name of the add button. */
  noun: string;
  columns: EditColumn<T>[];
  rows: T[];
  empty: string;
  onAdd: () => void;
  onRemove: (row: T) => void;
  /** Why no row can be added at all. */
  addRefusal?: string | null;
  /** Given together when the owner also needs the search (an export of what is on screen). */
  find?: GridFind;
  onFind?: (find: GridFind) => void;
  /** Why the selected row cannot be removed. */
  removeRefusal?: (row: T) => string | null;
  /** Names a row, so the selection stays with it when other rows leave the grid. */
  rowKey?: (row: T) => string;
  /** The grid is shown but nothing in it changes: no editor opens, and nothing is added or removed. */
  readOnly?: boolean;
};

const unfinishedRow = <T,>(columns: EditColumn<T>[], row: T) => columns.some((column) => column.problem?.(row));

/** Does the row stay on screen under this search? An unfinished row is never hidden. */
export function matchesFind<T>(columns: EditColumn<T>[], row: T, find: GridFind): boolean {
  const query = fold(find?.text ?? '');
  return (
    !query ||
    unfinishedRow(columns, row) ||
    columns.some((column) => (!find?.column || column.head === find.column) && column.text && fold(column.text(row)).includes(query))
  );
}

/**
 * The in-form list: rows are added, edited, searched and removed inside the grid. The rows belong
 * to the form's draft, so an unfinished one survives a tab switch and blocks save and close.
 */
export function EditGrid<T>({ label, noun, columns, rows, empty, onAdd, onRemove, addRefusal = null, removeRefusal, rowKey, readOnly = false, ...search }: EditGridProps<T>) {
  const addTip = useId();
  const removeTip = useId();
  const [selected, setSelected] = useState<number | null>(null);
  const [selectedKey, setSelectedKey] = useState<string | null>(null);
  /** `null` while the search box is closed. */
  const [ownFind, setOwnFind] = useState<GridFind>(null);
  const find = search.find === undefined ? ownFind : search.find;
  const setFind = search.onFind ?? setOwnFind;
  const body = useRef<HTMLTableSectionElement>(null);
  const focusNew = useRef(false);

  const unfinished = (row: T) => unfinishedRow(columns, row);
  const shown = rows.map((row, index) => ({ row, index })).filter(({ row }) => matchesFind(columns, row, find));
  // A named row is followed by its name; an unnamed one (still being filled) by its place.
  const isSelected = (entry: { row: T; index: number }) =>
    selectedKey ? rowKey?.(entry.row) === selectedKey : entry.index === selected;
  const current = shown.find(isSelected);
  const select = (row: T, index: number) => {
    setSelected(index);
    setSelectedKey(rowKey?.(row) || null);
  };
  const refusal = current ? (removeRefusal?.(current.row) ?? null) : null;
  const pending = rows.some(unfinished);
  const incomplete = rows.find(unfinished);
  const problemText = incomplete ? columns.map((column) => column.problem?.(incomplete)).find(Boolean) : null;

  useEffect(() => {
    if (!focusNew.current) return;
    focusNew.current = false;
    body.current?.querySelector<HTMLElement>('tr[data-selected] input, tr[data-selected] select')?.focus();
  }, [rows.length]);

  return (
    <div className="eg">
      <div className="eg-scroll">
        <table aria-label={label} className="w-full table-fixed border-collapse text-xs">
          <colgroup>
            {columns.map((column) => (
              <col key={column.head} className={column.width} />
            ))}
          </colgroup>
          <thead>
            <tr>
              {columns.map((column) => (
                <th key={column.head} scope="col" className="th">
                  {column.header ?? column.head}
                </th>
              ))}
            </tr>
          </thead>
          <tbody ref={body}>
            {shown.map(({ row, index }) => {
              // A row that is open is being edited; a read-only grid shows the same values as text.
              const open = !readOnly && (isSelected({ row, index }) || unfinished(row));
              return (
                <tr
                  key={index}
                  className="row"
                  tabIndex={readOnly ? -1 : 0}
                  data-selected={isSelected({ row, index }) || undefined}
                  aria-current={isSelected({ row, index }) || undefined}
                  onClick={readOnly ? undefined : () => select(row, index)}
                  onFocus={readOnly ? undefined : () => select(row, index)}
                >
                  {columns.map((column) => {
                    const editor = open ? column.edit?.(row) : undefined;
                    const problem = column.problem?.(row);
                    return (
                      <td key={column.head} className="td">
                        <div className="flex items-center gap-1.5">
                          <div className="min-w-0 flex-1">{editor ?? column.view(row, readOnly)}</div>
                          {problem ? (
                            <span role="img" aria-label={problem} title={problem} className="shrink-0 text-[var(--sc-warn)]">
                              <Icon name="warning" size={16} stroke={2} />
                            </span>
                          ) : null}
                        </div>
                      </td>
                    );
                  })}
                </tr>
              );
            })}
          </tbody>
        </table>
        {shown.length === 0 ? <div className="empty">{rows.length === 0 ? empty : 'ردیفی با این جستجو پیدا نشد.'}</div> : null}
      </div>
      {problemText ? <p className="m-0 text-xs text-[var(--sc-warn)]">ردیف ناقص: {problemText}</p> : null}
      {find ? (
        <div className="eg-find" role="search">
          <Icon name="search" size={15} />
          <span>جستجوی</span>
          <input className="in" aria-label="عبارت جستجو" autoFocus value={find.text} onChange={(event) => setFind({ ...find, text: event.target.value })} />
          <span>در</span>
          <select className="in" aria-label="ستون جستجو" value={find.column} onChange={(event) => setFind({ ...find, column: event.target.value })}>
            <option value="">همه ستون‌ها</option>
            {columns
              .filter((column) => column.text)
              .map((column) => (
                <option key={column.head}>{column.head}</option>
              ))}
          </select>
          <button type="button" className="tb" aria-label="بستن جستجو" title="بستن جستجو" onClick={() => setFind(null)}>
            <Icon name="x" size={15} />
          </button>
        </div>
      ) : null}
      <div className="eg-bar">
        <button
          type="button"
          className="tb tbx-sm eg-add eg-new"
          // The visible words come first in the name too, so «ردیف جدید» can be spoken to activate it.
          aria-label={`افزودن ${noun} — ردیف جدید`}
          aria-describedby={addTip}
          // Not `disabled`: the button stays reachable by keyboard and touch, so the reason can be read.
          aria-disabled={pending || addRefusal !== null || readOnly || undefined}
          onClick={() => {
            if (pending || addRefusal !== null || readOnly) return;
            focusNew.current = true;
            setFind(null);
            setSelected(rows.length);
            setSelectedKey(null);
            onAdd();
          }}
        >
          <Icon name="plus" stroke={2.5} />
          <span aria-hidden="true">ردیف جدید</span>
          <Tip id={addTip} text={addRefusal ?? (readOnly ? 'این فرم اکنون تغییر نمی‌کند' : pending ? 'اول ردیف ناقص را کامل یا حذف کنید' : `افزودن ${noun}`)} />
        </button>
        <button
          type="button"
          className="tb tbx-sm eg-del"
          aria-label="حذف ردیف انتخاب‌شده"
          aria-describedby={removeTip}
          aria-disabled={!current || refusal !== null || readOnly || undefined}
          onClick={() => {
            if (!current || refusal !== null || readOnly) return;
            onRemove(current.row);
            setSelected(null);
            setSelectedKey(null);
          }}
        >
          <Icon name="minus" stroke={2.5} />
          <Tip id={removeTip} text={refusal ?? (readOnly ? 'این فرم اکنون تغییر نمی‌کند' : 'حذف ردیف انتخاب‌شده')} />
        </button>
        <button
          type="button"
          className="tb tbx-sm"
          aria-label={`جستجو در ${label}`}
          aria-expanded={find !== null}
          onClick={() => setFind(find ? null : { text: '', column: '' })}
        >
          <Icon name="search" />
          <Tip text="جستجو در ردیف‌ها" />
        </button>
        <span className="eg-count">{rows.length.toLocaleString('fa-IR')} ردیف</span>
      </div>
    </div>
  );
}
