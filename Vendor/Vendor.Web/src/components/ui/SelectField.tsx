import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { Check, ChevronDown } from 'lucide-react';
import { cn } from 'cn';

export type SelectOption = {
  value: string;
  label: string;
  /** Second, quieter line under the label (e.g. an installation code). */
  description?: string;
  disabled?: boolean;
};

type Props = {
  id: string;
  value: string;
  options: readonly SelectOption[];
  onChange: (value: string) => void;
  placeholder: string;
  disabled?: boolean;
  required?: boolean;
  'aria-invalid'?: boolean | undefined;
  'aria-describedby'?: string | undefined;
  /** Direction of option text; identifiers such as request ids read better LTR. */
  dir?: 'rtl' | 'ltr';
  onBlur?: () => void;
  /** Id of the visible field label; names the listbox. Falls back to the trigger. */
  labelId?: string;
  className?: string;
};

const TYPEAHEAD_RESET_MS = 600;

/**
 * Select-only combobox (WAI-ARIA APG pattern): focus stays on the trigger and the active option is
 * exposed through aria-activedescendant. No floating-ui; the list opens in place below the trigger.
 */
export function SelectField({
  id, value, options, onChange, placeholder, disabled = false, required = false, 'aria-invalid': invalid = false,
  'aria-describedby': describedBy, dir = 'rtl', onBlur, labelId, className,
}: Props) {
  const listId = useId();
  const optionIdPrefix = useId();
  const rootRef = useRef<HTMLDivElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const listRef = useRef<HTMLUListElement>(null);
  const typeahead = useRef({ text: '', at: 0 });
  /** True once the user changed the active option with the keyboard; hover or the initial default never counts. */
  const keyboardChose = useRef(false);
  const [open, setOpen] = useState(false);
  const [activeIndex, setActiveIndex] = useState(-1);
  const selected = options.find(option => option.value === value);
  const enabledIndexes = options.flatMap((option, index) => option.disabled ? [] : [index]);

  useEffect(() => {
    if (!open) return;
    function onPointerDown(event: PointerEvent) {
      if (rootRef.current && !rootRef.current.contains(event.target as Node)) setOpen(false);
    }
    document.addEventListener('pointerdown', onPointerDown);
    return () => document.removeEventListener('pointerdown', onPointerDown);
  }, [open]);

  useEffect(() => {
    if (!open || activeIndex < 0) return;
    const element = document.getElementById(`${optionIdPrefix}-${activeIndex}`);
    if (element && typeof element.scrollIntoView === 'function') element.scrollIntoView({ block: 'nearest' });
  }, [open, activeIndex, optionIdPrefix]);

  useEffect(() => { if (disabled) setOpen(false); }, [disabled]);

  function openList(preferred?: 'first' | 'last') {
    if (disabled || options.length === 0) return;
    const selectedIndex = options.findIndex(option => option.value === value && !option.disabled);
    const fallback = preferred === 'last' ? enabledIndexes.at(-1) : enabledIndexes[0];
    keyboardChose.current = false;
    setActiveIndex(selectedIndex >= 0 && !preferred ? selectedIndex : fallback ?? -1);
    setOpen(true);
  }

  function choose(index: number) {
    const option = options[index];
    if (!option || option.disabled) return;
    if (option.value !== value) onChange(option.value);
    setOpen(false);
    triggerRef.current?.focus();
  }

  function move(delta: 1 | -1) {
    if (enabledIndexes.length === 0) return;
    const position = enabledIndexes.indexOf(activeIndex);
    const next = position < 0
      ? (delta > 0 ? enabledIndexes[0] : enabledIndexes.at(-1))
      : enabledIndexes[Math.min(Math.max(position + delta, 0), enabledIndexes.length - 1)];
    if (next !== undefined) { keyboardChose.current = true; setActiveIndex(next); }
  }

  function findByTypeahead(key: string) {
    const now = Date.now();
    const state = typeahead.current;
    state.text = now - state.at > TYPEAHEAD_RESET_MS ? key : state.text + key;
    state.at = now;
    // Repeating one letter cycles through the options starting with it (APG).
    const repeated = state.text.length > 1 && [...state.text].every(char => char === key);
    const needle = (repeated ? key : state.text).toLocaleLowerCase('fa');
    const current = open ? activeIndex : options.findIndex(option => option.value === value);
    const start = repeated || state.text.length === 1 ? current + 1 : Math.max(current, 0);
    const ordered = [...enabledIndexes.filter(index => index >= start), ...enabledIndexes.filter(index => index < start)];
    return ordered.find(index => options[index]?.label.toLocaleLowerCase('fa').startsWith(needle));
  }

  function onKeyDown(event: KeyboardEvent<HTMLButtonElement>) {
    if (disabled) return;
    switch (event.key) {
      case 'ArrowDown':
        event.preventDefault();
        if (open) move(1); else openList();
        return;
      case 'ArrowUp':
        event.preventDefault();
        if (open) move(-1); else openList();
        return;
      case 'Home':
        if (!open) return;
        event.preventDefault();
        keyboardChose.current = true;
        setActiveIndex(enabledIndexes[0] ?? -1);
        return;
      case 'End':
        if (!open) return;
        event.preventDefault();
        keyboardChose.current = true;
        setActiveIndex(enabledIndexes.at(-1) ?? -1);
        return;
      case 'Enter':
      case ' ':
        event.preventDefault();
        if (open) choose(activeIndex); else openList();
        return;
      case 'Escape':
        if (!open) return;
        event.preventDefault();
        setOpen(false);
        return;
      case 'Tab':
        // APG select-only combobox: Tab commits the active option and lets focus move on (no preventDefault).
        // Only an option the user reached with the keyboard is committed; the default first option of an empty
        // select or an option under a resting pointer must not turn "nothing chosen" into a choice.
        if (open) {
          const active = options[activeIndex];
          if (keyboardChose.current && active && !active.disabled && active.value !== value) onChange(active.value);
          setOpen(false);
        }
        return;
      default:
        if (event.key.length === 1 && !event.ctrlKey && !event.metaKey && !event.altKey) {
          const match = findByTypeahead(event.key);
          if (match === undefined) return;
          if (open) { keyboardChose.current = true; setActiveIndex(match); }
          else if (options[match] && options[match].value !== value) onChange(options[match].value);
        }
    }
  }

  return <div ref={rootRef} className={cn('fn-select', className)}>
    <button ref={triggerRef} type="button" id={id} role="combobox"
      aria-haspopup="listbox" aria-expanded={open} aria-controls={listId}
      aria-activedescendant={open && activeIndex >= 0 ? `${optionIdPrefix}-${activeIndex}` : undefined}
      aria-required={required || undefined} aria-invalid={invalid || undefined}
      aria-describedby={describedBy} data-value={value}
      disabled={disabled} onClick={() => open ? setOpen(false) : openList()} onKeyDown={onKeyDown}
      onBlur={event => {
        if (rootRef.current?.contains(event.relatedTarget as Node | null)) return;
        onBlur?.();
      }}
      className={cn('fn-input fn-select-trigger', !selected && 'fn-select-trigger-empty')}>
      <span className="fn-select-value" dir={selected ? dir : undefined}>
        <span className="truncate">{selected ? selected.label : placeholder}</span>
        {selected?.description && <span className="fn-select-value-description">{selected.description}</span>}
      </span>
      <ChevronDown size={16} aria-hidden="true" className={cn('fn-select-chevron', open && 'rotate-180')} />
    </button>
    {/* The list stays mounted so aria-controls always resolves; it is hidden while closed. */}
    <ul ref={listRef} id={listId} role="listbox" aria-labelledby={labelId ?? id} hidden={!open} className="fn-select-list"
      onPointerDown={event => event.preventDefault()}>
      {options.map((option, index) => {
        const isSelected = option.value === value;
        return <li key={option.value} id={`${optionIdPrefix}-${index}`} role="option"
          aria-selected={isSelected} aria-disabled={option.disabled || undefined} dir={dir}
          data-active={index === activeIndex || undefined}
          onPointerMove={() => { if (!option.disabled && index !== activeIndex) { keyboardChose.current = false; setActiveIndex(index); } }}
          onPointerDown={event => event.preventDefault()}
          onClick={() => choose(index)}
          className="fn-select-option">
          <span className="min-w-0 flex-1">
            <span className="block truncate">{option.label}</span>
            {option.description && <span className="fn-select-option-description">{option.description}</span>}
          </span>
          {isSelected && <Check size={16} aria-hidden="true" className="shrink-0 text-primary" />}
        </li>;
      })}
    </ul>
  </div>;
}
