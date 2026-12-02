import { useCallback, useEffect, useId, useRef, useState, type CSSProperties, type KeyboardEvent } from 'react';
import 'react-day-picker/style.css';
import { CalendarCheck, CalendarDays } from 'lucide-react';
import { cn } from 'cn';
import { JalaliDayPicker } from '@/components/ui/jalaliDayPicker';
import { formatJalaliLong, formatJalaliNumeric, isoToLocalDate, localDateToIso, parseJalaliInput } from '@/lib/jalali';

/**
 * Persian (Jalali) date field for Vendor forms, adapted from ClientApp `ui/JalaliDateField` (D-049, D-068).
 * The value is always a Gregorian ISO calendar date (`yyyy-MM-dd`) or `''`; the Jalali calendar is only
 * presentation. No time and no time zone are involved. Never use a native `<input type="date">` instead:
 * it shows the browser's Gregorian calendar.
 *
 * The day can be typed (`۱۴۰۵/۰۹/۱۰`, Persian or Latin digits) or picked from the calendar button.
 * A typed value that is not a real Jalali day, or is outside min/max, is kept as a local draft: the parent's
 * `onChange` is NOT called (it must never see `''` for text that is merely invalid, because parents treat `''`
 * as a deliberate clear). The draft state is reported through `onValidityChange(false)` so forms can block Save,
 * and an inline Persian error is shown. Emptying the input deliberately emits `''`.
 *
 * The popup is a small in-place disclosure (not a portal/floating library) to keep the lazy form chunk
 * light: Escape and an outside click close it and focus returns to the trigger; it opens upwards when
 * there is not enough room below.
 */
export type JalaliDateFieldProps = {
  value: string;
  onChange: (value: string) => void;
  /** `false` while the typed text is not a valid in-range day (draft only; `onChange` is not called). */
  onValidityChange?: ((valid: boolean) => void) | undefined;
  /** Earliest / latest selectable day (ISO); days outside are disabled. */
  min?: string | undefined;
  max?: string | undefined;
  placeholder?: string;
  disabled?: boolean;
  id?: string;
  'aria-describedby'?: string;
  'aria-invalid'?: boolean;
  /** Accessible name when there is no `<label htmlFor>` (compact rows such as the sales forms). */
  'aria-label'?: string;
  required?: boolean;
  className?: string;
};

const DEFAULT_FIRST_YEAR = 1990;
const LAST_MONTH = new Date(2080, 11, 1);
const LAST_ISO = '2080-12-31';
const POPUP_HEIGHT_ESTIMATE = 400;

/**
 * Tracks which date fields of a form hold invalid draft text. Use `bind('key')` as `onValidityChange` and
 * disable Save while `hasInvalidDate` is true.
 */
export function useDateFieldValidity() {
  const [invalid, setInvalid] = useState<ReadonlySet<string>>(() => new Set());
  const bind = useCallback((key: string) => (valid: boolean) => {
    setInvalid(previous => {
      if (valid !== previous.has(key)) return previous;
      const next = new Set(previous);
      if (valid) next.delete(key); else next.add(key);
      return next;
    });
  }, []);
  return { hasInvalidDate: invalid.size > 0, bind };
}

export function JalaliDateField({
  value,
  onChange,
  onValidityChange,
  min,
  max,
  placeholder = '۱۴۰۵/۰۱/۰۱',
  disabled = false,
  className,
  required,
  ...aria
}: JalaliDateFieldProps) {
  const [open, setOpen] = useState(false);
  const [openUpwards, setOpenUpwards] = useState(false);
  const wrapperRef = useRef<HTMLDivElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const titleId = useId();
  const valueId = useId();
  const popupId = useId();
  const errorId = useId();
  const selected = value ? isoToLocalDate(value) : undefined;
  const minDate = min ? isoToLocalDate(min) : undefined;
  const maxDate = max ? isoToLocalDate(max) : undefined;
  const [month, setMonth] = useState<Date>(() => selected ?? new Date());
  const [text, setText] = useState(() => (value ? formatJalaliNumeric(value) : ''));
  const [typingError, setTypingError] = useState('');
  const [draftInvalid, setDraftInvalid] = useState(false);
  const editingRef = useRef(false);
  const validityRef = useRef(onValidityChange);
  validityRef.current = onValidityChange;
  // The default calendar starts in 1990, but a `max` before it (e.g. a signing date) must stay selectable: widen the start.
  const firstYear = maxDate && maxDate.getFullYear() < DEFAULT_FIRST_YEAR ? maxDate.getFullYear() - 90 : DEFAULT_FIRST_YEAR;
  const FIRST_MONTH = new Date(firstYear, 0, 1);
  const FIRST_ISO = localDateToIso(FIRST_MONTH);
  const noSelectableDay = (max ? max < (min && min > FIRST_ISO ? min : FIRST_ISO) : false) || (min ? min > LAST_ISO : false);

  // Follow value changes made by the parent or the calendar, but never overwrite what is being typed.
  useEffect(() => {
    if (editingRef.current) return;
    setText(value ? formatJalaliNumeric(value) : '');
    setTypingError('');
    setDraftInvalid(false);
  }, [value]);

  useEffect(() => {
    validityRef.current?.(!draftInvalid);
  }, [draftInvalid]);

  // A field that disappears (or is re-keyed) must not leave its form blocked.
  useEffect(() => () => validityRef.current?.(true), []);

  function validateTyped(raw: string): { iso: string; error: string } {
    if (!raw.trim()) return { iso: '', error: '' };
    const parsed = parseJalaliInput(raw);
    if (!parsed.ok) {
      return {
        iso: '',
        error: parsed.reason === 'format'
          ? 'تاریخ را به شکل سال/ماه/روز وارد کنید؛ مثال: ۱۴۰۵/۰۹/۱۰'
          : 'این تاریخ در تقویم شمسی وجود ندارد.',
      };
    }
    if (min && parsed.iso < min) return { iso: '', error: `تاریخ نباید پیش از ${formatJalaliLong(min)} باشد.` };
    if (max && parsed.iso > max) return { iso: '', error: `تاریخ نباید پس از ${formatJalaliLong(max)} باشد.` };
    return { iso: parsed.iso, error: '' };
  }

  function onTextChange(raw: string) {
    editingRef.current = true;
    setText(raw);
    const { iso, error } = validateTyped(raw);
    // A complete valid day (or a deliberately emptied input) is reported at once; invalid text stays a local
    // draft so the parent never receives '' for it.
    setDraftInvalid(Boolean(error));
    if (!error) {
      setTypingError('');
      if (iso !== value) onChange(iso);
    }
  }

  function onTextBlur() {
    editingRef.current = false;
    const { iso, error } = validateTyped(text);
    setTypingError(error);
    setDraftInvalid(Boolean(error));
    if (iso) setText(formatJalaliNumeric(iso));
  }

  /** Keeps the calendar inside the selectable range: DayPicker misbehaves with a month outside start/end. */
  function clampMonth(date: Date): Date {
    const lower = minDate && minDate > FIRST_MONTH ? minDate : FIRST_MONTH;
    const upper = maxDate && maxDate < LAST_MONTH ? maxDate : LAST_MONTH;
    if (date < lower) return lower;
    if (date > upper) return upper;
    return date;
  }

  function close(returnFocus: boolean) {
    setOpen(false);
    if (returnFocus) triggerRef.current?.focus();
  }

  function toggle() {
    if (open) {
      close(false);
      return;
    }
    if (noSelectableDay) {
      setOpenUpwards(false);
      setOpen(true);
      return;
    }
    setMonth(clampMonth(selected ?? minDate ?? new Date()));
    const rect = triggerRef.current?.getBoundingClientRect();
    const spaceBelow = rect ? window.innerHeight - rect.bottom : POPUP_HEIGHT_ESTIMATE;
    setOpenUpwards(Boolean(rect) && spaceBelow < POPUP_HEIGHT_ESTIMATE && rect!.top > spaceBelow);
    setOpen(true);
  }

  useEffect(() => {
    if (!open) return undefined;
    function onPointerDown(event: PointerEvent) {
      if (wrapperRef.current && !wrapperRef.current.contains(event.target as Node)) setOpen(false);
    }
    document.addEventListener('pointerdown', onPointerDown);
    return () => document.removeEventListener('pointerdown', onPointerDown);
  }, [open]);

  useEffect(() => {
    if (!disabled) return;
    setOpen(false);
    // A disabled field cannot be corrected by the user, so an invalid draft left in it must not keep the form's
    // Save locked (e.g. the end date of a perpetual license, or a fiscal end date once its start is cleared).
    editingRef.current = false;
    setText(value ? formatJalaliNumeric(value) : '');
    setTypingError('');
    setDraftInvalid(false);
  }, [disabled]);

  function onPopupKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      close(true);
    }
  }

  const today = new Date();
  today.setHours(12, 0, 0, 0);

  return (
    <div ref={wrapperRef} className="fn-date-field">
      <div className={cn('fn-input fn-date-trigger', className)} data-slot="jalali-date-trigger">
        <input
          id={aria.id}
          aria-label={aria['aria-label']}
          type="text"
          inputMode="numeric"
          autoComplete="off"
          dir="ltr"
          disabled={disabled}
          value={text}
          placeholder={placeholder}
          onChange={event => onTextChange(event.target.value)}
          onBlur={onTextBlur}
          onKeyDown={event => {
            if (event.key === 'Enter') {
              event.preventDefault();
              onTextBlur();
            }
          }}
          aria-describedby={[valueId, typingError ? errorId : '', aria['aria-describedby']].filter(Boolean).join(' ')}
          aria-invalid={aria['aria-invalid'] || Boolean(typingError) || undefined}
          aria-required={required}
          className="fn-date-text min-w-0 flex-1 bg-transparent text-end outline-none"
        />
        <span id={valueId} className={cn('fn-date-numeric', !selected && 'sr-only')}>
          {selected ? formatJalaliLong(value) : 'تاریخی انتخاب نشده است'}
        </span>
        <button
          ref={triggerRef}
          type="button"
          disabled={disabled}
          onClick={toggle}
          aria-haspopup="dialog"
          aria-expanded={open}
          aria-controls={open ? popupId : undefined}
          aria-label="باز کردن تقویم شمسی"
          className="fn-date-calendar-btn"
        >
          <CalendarDays className="size-4 shrink-0" aria-hidden="true" />
        </button>
      </div>
      {typingError ? (
        <p id={errorId} className="fn-date-error" role="alert">{typingError}</p>
      ) : null}
      {open ? (
        <div
          id={popupId}
          role="dialog"
          aria-labelledby={titleId}
          dir="rtl"
          onKeyDown={onPopupKeyDown}
          className={cn('fn-date-popup', openUpwards && 'fn-date-popup-up')}
          style={{
            '--rdp-accent-color': 'var(--primary)',
            '--rdp-accent-background-color': 'var(--accent)',
            '--rdp-today-color': 'var(--gold-accent)',
          } as CSSProperties}
        >
          <h2 id={titleId} className="sr-only">انتخاب تاریخ شمسی</h2>
          {noSelectableDay ? (
            <p role="status" className="fn-date-error p-3 text-sm">
              در بازهٔ مجاز این فیلد هیچ روزی برای انتخاب وجود ندارد؛ تاریخ‌های مرتبط را بررسی کنید.
            </p>
          ) : (
          <JalaliDayPicker
            mode="single"
            captionLayout="dropdown"
            navLayout="around"
            showOutsideDays
            autoFocus
            month={month}
            onMonthChange={setMonth}
            {...(selected ? { selected } : {})}
            startMonth={minDate ?? FIRST_MONTH}
            endMonth={maxDate ?? LAST_MONTH}
            disabled={[...(minDate ? [{ before: minDate }] : []), ...(maxDate ? [{ after: maxDate }] : [])]}
            onSelect={date => {
              // Clicking the selected day again would clear it in DayPicker; keep the chosen value instead.
              // Ignore stale callbacks after the field has been disabled.
              if (disabled || !date) return;
              editingRef.current = false;
              setTypingError('');
              setDraftInvalid(false);
              const picked = localDateToIso(date);
              setText(formatJalaliNumeric(picked));
              onChange(picked);
              close(true);
            }}
          />
          )}
          <div className="fn-date-footer">
            {noSelectableDay ? null : <button type="button" className="fn-date-footer-btn" onClick={() => setMonth(clampMonth(today))}>
              <CalendarCheck className="size-3.5" aria-hidden="true" />
              برو به امروز
            </button>}
            {selected ? <span className="fn-date-footer-value">{formatJalaliNumeric(value)}</span> : null}
          </div>
        </div>
      ) : null}
    </div>
  );
}
