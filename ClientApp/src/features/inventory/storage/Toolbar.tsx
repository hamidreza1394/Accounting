import type { ReactNode } from 'react';
import { shortcutKeys, type ShortcutId } from './shortcuts';
import sprite from './toolbar.svg?no-inline';

/** The approved buttons of every list and form. Their order and icons are decided here and nowhere else. */
const tools = {
  new: { icon: 'new', label: 'جدید', shortcut: 'new' },
  edit: { icon: 'edit', label: 'ویرایش', shortcut: 'edit' },
  save: { icon: 'save', label: 'ذخیره', shortcut: 'save' },
  delete: { icon: 'delete', label: 'حذف', shortcut: 'delete' },
  copy: { icon: 'copy', label: 'رونوشت', shortcut: 'copy' },
  print: { icon: 'print', label: 'چاپ', shortcut: 'print' },
  reload: { icon: 'reload', label: 'بارگذاری مجدد', shortcut: 'reload' },
  changes: { icon: 'bell', label: 'اعلان تغییرات', shortcut: 'changes' },
  active: { icon: 'active', label: 'فعال', shortcut: 'statusActive' },
  suspended: { icon: 'suspend', label: 'معلق', shortcut: 'statusSuspended' },
  inactive: { icon: 'inactive', label: 'غیرفعال', shortcut: 'statusInactive' },
  advancedFilter: { icon: 'filter', label: 'فیلتر پیشرفته', shortcut: 'advancedFilter' },
  filterRow: { icon: 'filterrow', label: 'ردیف فیلتر', shortcut: 'filterRow' },
  columns: { icon: 'columns', label: 'ستون‌ها', shortcut: 'columns' },
  groups: { icon: 'groups', label: 'گروه‌ها', shortcut: 'groups' },
  dense: { icon: 'dense', label: 'نمای فشرده', shortcut: 'dense' },
  cards: { icon: 'cards', label: 'نمای کارتی', shortcut: 'cards' },
  selectAll: { icon: 'selectall', label: 'انتخاب همه', shortcut: 'selectAll' },
  count: { icon: 'count', label: 'تعداد رکوردها', shortcut: 'count' },
  import: { icon: 'import', label: 'دریافت از Excel', shortcut: 'import' },
  export: { icon: 'export', label: 'خروجی Excel', shortcut: 'export' },
  design: { icon: 'design', label: 'طراحی چاپ', shortcut: 'designPrint' },
  saveNew: { icon: 'savenew', label: 'ذخیره و جدید', shortcut: 'saveNew' },
  saveClose: { icon: 'saveclose', label: 'ذخیره و بستن', shortcut: 'saveClose' },
  back: { icon: 'back', label: 'بازگشت به فهرست', shortcut: 'open' },
  help: { icon: 'help', label: 'راهنما', shortcut: 'help' },
} as const satisfies Record<string, { icon: string; label: string; shortcut: ShortcutId }>;

export type ToolId = keyof typeof tools;

/** `null` draws a separator. «راهنما» is always last. */
const layouts: Record<'list' | 'form', (ToolId | null)[]> = {
  list: ['new', 'edit', 'delete', 'copy', 'print', 'reload', 'changes', null, 'active', 'suspended', 'inactive', null,
    'advancedFilter', 'filterRow', 'columns', 'groups', 'dense', 'cards', 'selectAll', 'count', null, 'import', 'export', 'design'],
  form: ['new', 'save', 'delete', 'copy', 'print', 'reload', 'changes', null, 'saveNew', 'saveClose', 'back'],
};

export type ToolAction = {
  run: () => void;
  disabled?: boolean;
  pressed?: boolean;
  /** Overrides the common name, e.g. «مشاهده» where editing is not allowed. */
  label?: string;
};

/**
 * The name of an icon button and its keys, shown on hover, keyboard focus or a long press. Hidden from the
 * accessibility tree: the button already carries the same words in `aria-label` and `aria-keyshortcuts`.
 */
export function Tip({ text, keys, id }: { text: string; keys?: string; id?: string }) {
  return (
    <span className="tip" id={id} aria-hidden="true">
      {text}
      {keys ? <kbd dir="ltr">{keys}</kbd> : null}
    </span>
  );
}

/**
 * The one toolbar of the screen. A button the screen cannot use now stays in its place, greyed,
 * so the position of every command is the same everywhere.
 */
export function Toolbar({
  kind,
  label,
  actions,
  extra,
}: {
  kind: keyof typeof layouts;
  label: string;
  actions: Partial<Record<ToolId, ToolAction>>;
  /** Commands only this screen has; they sit before «راهنما». */
  extra?: ReactNode;
}) {
  const button = (id: ToolId) => {
    const tool = tools[id];
    const action = actions[id];
    const name = action?.label ?? tool.label;
    return (
      <button
        key={id}
        type="button"
        className="tbx"
        aria-label={name}
        data-shortcut={tool.shortcut}
        aria-keyshortcuts={shortcutKeys[tool.shortcut]}
        data-hint={shortcutKeys[tool.shortcut]?.replace('Shift+', '⇧').replace('+', '\n')}
        aria-pressed={action?.pressed}
        disabled={!action || action.disabled}
        onClick={action?.run}
      >
        <svg viewBox="0 0 24 24" width="28" height="28" aria-hidden="true">
          <use href={`${sprite}#${tool.icon}`} />
        </svg>
        <Tip text={name} keys={shortcutKeys[tool.shortcut]} />
      </button>
    );
  };
  return (
    <div className="toolbar" role="toolbar" aria-label={label}>
      {layouts[kind].map((id, index) => (id ? button(id) : <span key={`sep${index}`} className="tsep" />))}
      {extra}
      <span className="flex-1" />
      {button('help')}
    </div>
  );
}

/** A command only one screen has, drawn from the same sprite and named like the others. */
export function ExtraTool({ label, disabled, onClick }: { label: string; disabled: boolean; onClick: () => void }) {
  return (
    <button type="button" className="tbx" aria-label={label} disabled={disabled} onClick={onClick}>
      <svg viewBox="0 0 24 24" width="28" height="28" aria-hidden="true">
        <use href={`${sprite}#new`} />
      </svg>
      <Tip text={label} />
    </button>
  );
}
