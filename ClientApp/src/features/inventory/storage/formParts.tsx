import type { ReactNode } from 'react';
import { Icon, type IconName } from './icons';
import { shortcutKeys, withKeys, type ShortcutId } from './shortcuts';

/** A titled block of the main tab: heading and explanation beside a 12-column grid. */
export function Section({ title, note, children }: { title: string; note: string; children: ReactNode }) {
  return (
    <section className="fsec" aria-label={title}>
      <div>
        <h2>{title}</h2>
        <p>{note}</p>
      </div>
      {children}
    </section>
  );
}

export function TabList<T extends string>({
  label,
  items,
  value,
  onSelect,
  small,
  noShortcuts,
  idBase,
  pill,
}: {
  /** Ties each tab to the one panel `${idBase}-panel`. */
  idBase?: string;
  label: string;
  /** `dot` marks a section that already holds something. */
  items: { id: T; label: string; count?: number; icon?: IconName; dot?: boolean }[];
  /** The filled tabs of the goods form. */
  pill?: boolean;
  value: T;
  onSelect: (id: T) => void;
  small?: boolean;
  /** For tabs inside a modal, where the screen shortcuts are off. */
  noShortcuts?: boolean;
}) {
  return (
    <div role="tablist" aria-label={label} data-pill={pill || undefined} className="flex flex-wrap items-center border-b border-[var(--sc-line)] px-2.5">
      {items.map((item, index) => (
        <button
          key={item.id}
          type="button"
          role="tab"
          id={idBase && `${idBase}-tab-${item.id}`}
          aria-controls={idBase && `${idBase}-panel`}
          aria-selected={item.id === value}
          tabIndex={item.id === value ? 0 : -1}
          onKeyDown={(event) => {
            // Right to left: the left arrow goes forward.
            const step = { ArrowLeft: 1, ArrowRight: -1, Home: -index, End: items.length - 1 - index }[event.key];
            if (step === undefined) return;
            event.preventDefault();
            const next = (index + step + items.length) % items.length;
            onSelect(items[next]!.id);
            (event.currentTarget.parentElement?.children[next] as HTMLElement | undefined)?.focus();
          }}
          className={small ? 'tab small' : 'tab'}
          {...(small || noShortcuts || index > 8 ? {} : { 'data-shortcut': `tab${index + 1}`, title: `${item.label} (Alt+${index + 1})` })}
          onClick={() => onSelect(item.id)}
        >
          {item.icon ? <Icon name={item.icon} size={15} /> : null}
          {item.label}
          {item.dot ? <><span className="tabdot" aria-hidden="true" /><span className="sr-only">، دارای اطلاعات</span></> : null}
          {item.count === undefined ? null : <span className="n">{new Intl.NumberFormat('fa-IR').format(item.count)}</span>}
        </button>
      ))}
    </div>
  );
}

export type Column<T> = { head: string; width: string; cell: (row: T) => ReactNode };

/** The bordered table of the design. Column widths come from static classes, so no inline style is needed. */
export function GridTable<T>({ label, columns, rows, rowKey, empty }: { label: string; columns: Column<T>[]; rows: T[]; rowKey: (row: T) => string; empty: string }) {
  return (
    <div className="table scroll-x">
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
                {column.head}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr key={rowKey(row)} className="row">
              {columns.map((column) => (
                <td key={column.head} className="td">
                  {column.cell(row)}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
      {rows.length === 0 ? <div className="empty">{empty}</div> : null}
    </div>
  );
}

export function ToolButton({
  icon,
  label,
  onClick,
  disabled,
  tone,
  iconOnly,
  shortcut,
}: {
  icon: IconName;
  label: string;
  onClick: () => void;
  disabled?: boolean;
  tone?: 'main' | 'danger';
  iconOnly?: boolean;
  shortcut?: ShortcutId;
}) {
  return (
    <button
      type="button"
      className={tone === 'main' ? 'ib main-act' : tone === 'danger' ? 'ib danger' : 'ib'}
      title={withKeys(label, shortcut)}
      data-shortcut={shortcut}
      aria-keyshortcuts={shortcut ? shortcutKeys[shortcut] : undefined}
      aria-label={label}
      disabled={disabled}
      onClick={onClick}
    >
      <Icon name={icon} />
      {iconOnly ? null : label}
    </button>
  );
}
