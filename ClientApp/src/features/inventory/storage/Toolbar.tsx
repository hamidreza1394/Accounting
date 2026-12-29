import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { Icon } from './icons';
import { shortcutKeys, type ShortcutId } from './shortcuts';
import sprite from './toolbar.svg?no-inline';

/** The approved buttons of every list and form. Their order and icons are decided here and nowhere else. */
const tools = {
  new: { icon: 'new', label: 'جدید', shortcut: 'new' },
  edit: { icon: 'edit', label: 'ویرایش', shortcut: 'edit' },
  open: { icon: 'open', label: 'باز کردن', shortcut: undefined },
  save: { icon: 'save', label: 'ذخیره', shortcut: 'save' },
  delete: { icon: 'delete', label: 'حذف', shortcut: 'delete' },
  copy: { icon: 'copy', label: 'کپی', shortcut: 'copy' },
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
  stats: { icon: 'stats', label: 'آمار وضعیت', shortcut: undefined },
  count: { icon: 'count', label: 'تعداد رکوردها', shortcut: 'count' },
  import: { icon: 'import', label: 'دریافت از Excel', shortcut: 'import' },
  export: { icon: 'export', label: 'خروجی Excel', shortcut: 'export' },
  design: { icon: 'design', label: 'طراحی چاپ', shortcut: 'designPrint' },
  saveNew: { icon: 'savenew', label: 'ذخیره و جدید', shortcut: 'saveNew' },
  saveClose: { icon: 'saveclose', label: 'ذخیره و بستن', shortcut: 'saveClose' },
  back: { icon: 'back', label: 'بازگشت به فهرست', shortcut: 'open' },
  help: { icon: 'help', label: 'راهنما', shortcut: 'help' },
} as const satisfies Record<string, { icon: string; label: string; shortcut: ShortcutId | undefined }>;

export type ToolId = keyof typeof tools;

/** The groups of the approved design, from the start of the row. «status» is a menu of the three states. */
const layouts: Record<'list' | 'form', (ToolId[] | 'status')[]> = {
  list: [['new', 'edit', 'delete', 'copy'], ['selectAll'], 'status', ['stats', 'count', 'advancedFilter', 'filterRow', 'groups', 'columns', 'dense', 'cards'],
    ['import', 'export', 'design', 'print', 'reload'], ['changes']],
  form: [['new', 'open'], ['save', 'saveNew', 'saveClose'], ['edit', 'delete', 'copy', 'print', 'reload', 'back'], 'status', ['changes']],
};

const statusTools = ['active', 'suspended', 'inactive'] as const;

export type ToolAction = {
  run: () => void;
  disabled?: boolean;
  pressed?: boolean;
  /** Why the command is off now; shown with its name. */
  reason?: string | undefined;
  /** Overrides the common name, e.g. «مشاهده» where editing is not allowed. */
  label?: string;
};

/** A touch held this long was to read the name, not to run the command. */
const holdToReadMs = 450;

/**
 * The name of an icon button and its keys, shown on hover, keyboard focus or a long press. Hidden from the
 * accessibility tree: the button already carries the same words in `aria-label` and `aria-keyshortcuts`, and a button
 * with a different text (why it is unavailable) points to it with `aria-describedby`. It listens on its button: a long
 * press and a click on the bubble run nothing, and Escape closes it until the pointer or focus comes back.
 */
export function Tip({ text, keys, id }: { text: string; keys?: string; id?: string }) {
  const own = useRef<HTMLSpanElement>(null);

  useEffect(() => {
    const tip = own.current;
    const button = tip?.parentElement;
    if (!tip || !button) return undefined;
    let touchedAt: number | null = null;
    const down = (event: PointerEvent) => {
      touchedAt = event.pointerType === 'touch' ? event.timeStamp : null;
    };
    const click = (event: MouseEvent) => {
      // `detail` is 0 for a keyboard or shortcut activation, which no earlier touch may block.
      const held = event.detail > 0 && touchedAt !== null && event.timeStamp - touchedAt >= holdToReadMs;
      touchedAt = null;
      if (!held && !tip.contains(event.target as Node)) return;
      event.preventDefault();
      event.stopPropagation();
    };
    const cancel = () => {
      touchedAt = null;
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key === 'Escape' && (button.matches(':hover') || document.activeElement === button)) button.dataset.tipOff = '';
    };
    const again = () => {
      delete button.dataset.tipOff;
    };
    button.addEventListener('pointerdown', down);
    button.addEventListener('pointercancel', cancel);
    button.addEventListener('click', click, true);
    button.addEventListener('pointerenter', again);
    button.addEventListener('focus', again);
    window.addEventListener('keydown', escape);
    return () => {
      button.removeEventListener('pointerdown', down);
      button.removeEventListener('pointercancel', cancel);
      button.removeEventListener('click', click, true);
      button.removeEventListener('pointerenter', again);
      button.removeEventListener('focus', again);
      window.removeEventListener('keydown', escape);
    };
  }, []);

  return (
    <span ref={own} className="tip" id={id} aria-hidden="true">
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
  const [statusOpen, setStatusOpen] = useState(false);
  const statusMenu = useRef<HTMLDivElement>(null);
  const statusTrigger = useRef<HTMLButtonElement>(null);
  const statusList = useId();
  const tipId = useId();
  /** Focus must not stay on a button of the menu that has just been hidden. */
  const returnFocus = () => {
    if (statusMenu.current?.contains(document.activeElement)) statusTrigger.current?.focus();
  };
  useEffect(() => {
    if (!statusOpen) return undefined;
    const close = (event: Event) => {
      if (event instanceof KeyboardEvent) {
        if (event.key !== 'Escape') return;
        returnFocus();
        setStatusOpen(false);
      } else if (!statusMenu.current?.contains(event.target as Node)) setStatusOpen(false);
    };
    window.addEventListener('pointerdown', close);
    window.addEventListener('keydown', close);
    return () => {
      window.removeEventListener('pointerdown', close);
      window.removeEventListener('keydown', close);
    };
  }, [statusOpen]);

  const button = (id: ToolId, inMenu = false) => {
    const tool = tools[id];
    const action = actions[id];
    const name = action?.label ?? tool.label;
    const keys = tool.shortcut ? shortcutKeys[tool.shortcut] : undefined;
    // `aria-disabled`, not `disabled`: the keyboard must still reach the button to read its name.
    const off = !action || action.disabled === true;
    const why = off ? action?.reason : undefined;
    return (
      <button
        key={id}
        type="button"
        className={inMenu ? 'tbx smi' : 'tbx'}
        aria-label={name}
        data-shortcut={tool.shortcut}
        aria-keyshortcuts={keys}
        data-hint={keys?.replace('Shift+', '⇧').replace('+', '\n')}
        aria-pressed={action?.pressed}
        aria-disabled={off || undefined}
        aria-describedby={why ? `${tipId}-${id}` : undefined}
        onClick={off ? undefined : () => {
          // A command of the status menu hides its own button, so focus goes back to the trigger first.
          if (inMenu) returnFocus();
          setStatusOpen(false);
          action.run();
        }}
      >
        <svg viewBox="0 0 24 24" width="28" height="28" aria-hidden="true">
          <use href={`${sprite}#${tool.icon}`} />
        </svg>
        {inMenu ? (
          <>
            <span aria-hidden="true">{name}</span>
            {why ? <small id={`${tipId}-${id}`} className="why">{why}</small> : null}
          </>
        ) : <Tip text={why ? `${name}: ${why}` : name} {...(keys ? { keys } : {})} {...(why ? { id: `${tipId}-${id}` } : {})} />}
      </button>
    );
  };
  // The state of the open record; a list, where rows may differ, names none.
  const current = statusTools.find((id) => actions[id]?.pressed);
  const noStatus = statusTools.every((id) => !actions[id] || (actions[id].disabled && !actions[id].pressed));
  const status = (
    <div key="status" className="tgroup smenu" ref={statusMenu}>
      <button
        ref={statusTrigger}
        type="button"
        className="sbtn"
        data-state={current}
        aria-haspopup="true"
        aria-expanded={statusOpen}
        aria-controls={statusList}
        aria-disabled={noStatus || undefined}
        onClick={() => setStatusOpen(!noStatus && !statusOpen)}
      >
        <svg viewBox="0 0 24 24" width="26" height="26" aria-hidden="true">
          <use href={`${sprite}#${current ? tools[current].icon : 'active'}`} />
        </svg>
        <span>
          وضعیت: <b>{current ? tools[current].label : '—'}</b>
        </span>
        <Icon name="chev" size={15} />
      </button>
      {/* Always in the page, so the keys of the three states work while the menu is shut. */}
      <div className="slist" id={statusList} role="group" aria-label="منوی وضعیت" data-open={statusOpen || undefined}>
        {statusTools.map((id) => button(id, true))}
      </div>
    </div>
  );
  return (
    <div className="toolbar" role="toolbar" aria-label={label}>
      {layouts[kind].map((group) => {
        // A record that is not stored yet has no state to change and nothing to be told about.
        if (kind === 'form' && !actions.active && (group === 'status' || group[0] === 'changes')) return null;
        if (group === 'status') return status;
        return (
          <div key={group[0]} className="tgroup">
            {group.map((id) => button(id))}
          </div>
        );
      })}
      {extra ? <div className="tgroup">{extra}</div> : null}
      <span className="flex-1" />
      <div className="tgroup">{button('help')}</div>
    </div>
  );
}

/** The three states of a stored record, as commands of its form. A new record offers none. */
export function statusActions<T extends 'active' | 'suspended' | 'inactive'>(input: {
  stored: boolean;
  current: T;
  locked: boolean;
  allowed: (value: T) => boolean;
  choose: (value: T) => void;
}): Partial<Record<ToolId, ToolAction>> {
  if (!input.stored) return {};
  return Object.fromEntries(
    statusTools.map((id) => [
      id,
      {
        run: () => input.choose(id as T),
        pressed: input.current === id,
        disabled: input.locked || input.current === id || !input.allowed(id as T),
        reason: input.current === id ? 'وضعیت فعلی است.' : undefined,
      },
    ]),
  );
}

/** A command only one screen has, drawn from the same sprite and named like the others. */
export function ExtraTool({ label, disabled, onClick }: { label: string; disabled: boolean; onClick: () => void }) {
  return (
    <button type="button" className="tbx" aria-label={label} aria-disabled={disabled || undefined} onClick={disabled ? undefined : onClick}>
      <svg viewBox="0 0 24 24" width="28" height="28" aria-hidden="true">
        <use href={`${sprite}#new`} />
      </svg>
      <Tip text={label} />
    </button>
  );
}
