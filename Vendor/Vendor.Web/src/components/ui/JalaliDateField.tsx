import { useEffect, useId, useRef, useState, type CSSProperties, type KeyboardEvent } from 'react';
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
 * A typed value that is not a real Jalali day, or is outside min/max, reports `''` to the parent (so a
 * required field cannot be submitted) and shows an inline Persian error next to the field.
 *
 * The popup is a small in-place disclosure (not a portal/floating library) to keep the lazy form chunk
 * light: Escape and an outside click close it and focus returns to the trigger; it opens upwards when
 * there is not enough room below.
 */
export type JalaliDateFieldProps = {
  value: string;
  onChange: (value: string) => void;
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

const FIRST_MONTH = new Date(1990, 0, 1);
const LAST_MONTH = new Date(2080, 11, 1);
const POPUP_HEIGHT_ESTIMATE = 400;

export function JalaliDateField({
  value,
  onChange,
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
  const editingRef = useRef(false);

  // Follow value changes made by the parent or the calendar, but never overwrite what is being typed.
  useEffect(() => {
    if (editingRef.current) return;
    setText(value ? formatJalaliNumeric(value) : '');
    if (value) setTypingError('');
  }, [value]);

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
    // Report a complete valid day immediately; anything else is "no valid date" for the parent.
    if (iso !== value) onChange(iso);
    if (!error) setTypingError('');
  }

  function onTextBlur() {
    editingRef.current = false;
    const { iso, error } = validateTyped(text);
    setTypingError(error);
    if (iso) setText(formatJalaliNumeric(iso));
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
    setMonth(selected ?? minDate ?? new Date());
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
    if (disabled) setOpen(false);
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
              onChange(localDateToIso(date));
              close(true);
            }}
          />
          <div className="fn-date-footer">
            <button type="button" className="fn-date-footer-btn" onClick={() => setMonth(today)}>
              <CalendarCheck className="size-3.5" aria-hidden="true" />
              برو به امروز
            </button>
            {selected ? <span className="fn-date-footer-value">{formatJalaliNumeric(value)}</span> : null}
          </div>
        </div>
      ) : null}
    </div>
  );
}
